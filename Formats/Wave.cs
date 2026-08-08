using System.Text;

namespace XactDecompile.Formats;

/// <summary>RIFF/WAVE writing and MS-ADPCM decoding.</summary>
public static class Wave
{
    private const ushort WaveFormatPcm = 1;
    private const ushort WaveFormatAdpcm = 2;

    /// <summary>MS-ADPCM predictor coefficient pairs (fixed by the format).</summary>
    private static readonly short[,] Coefficients =
    {
        { 256, 0 }, { 512, -256 }, { 0, 0 }, { 192, 64 },
        { 240, 0 }, { 460, -208 }, { 392, -232 },
    };

    private static readonly int[] AdaptationTable =
    {
        230, 230, 230, 230, 307, 409, 512, 614,
        768, 614, 512, 409, 307, 230, 230, 230,
    };

    private const int CoefficientScale = 256;
    private const int MinDelta = 16;

    // ---------------------------------------------------------------- writing

    /// <summary>Wraps the stored payload in a container without re-encoding it.</summary>
    public static byte[] BuildNativeWav(XwbEntry e)
    {
        return e.Tag switch
        {
            WaveFormatTag.Pcm => BuildPcmWav(e.Data, e.Channels, e.SampleRate, e.BitsPerSample),
            WaveFormatTag.Adpcm => BuildAdpcmWav(e),
            _ => throw new XactUnsupportedException(
                $"entry {e.Index} is {e.Tag}; only PCM and ADPCM containers are implemented"),
        };
    }

    /// <summary>Produces a 16-bit PCM wav, decoding ADPCM when necessary.</summary>
    public static byte[] BuildDecodedPcmWav(XwbEntry e)
    {
        switch (e.Tag)
        {
            case WaveFormatTag.Pcm:
                return BuildPcmWav(e.Data, e.Channels, e.SampleRate, e.BitsPerSample);
            case WaveFormatTag.Adpcm:
                short[] samples = DecodeAdpcm(e);
                var bytes = new byte[samples.Length * 2];
                Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
                return BuildPcmWav(bytes, e.Channels, e.SampleRate, 16);
            default:
                throw new XactUnsupportedException(
                    $"entry {e.Index} is {e.Tag}; decoding is not implemented");
        }
    }

    public static byte[] BuildPcmWav(byte[] data, int channels, int sampleRate, int bitsPerSample)
    {
        int blockAlign = channels * bitsPerSample / 8;
        var fmt = new MemoryStream();
        var fw = new BinaryWriter(fmt);
        fw.Write(WaveFormatPcm);
        fw.Write((ushort)channels);
        fw.Write(sampleRate);
        fw.Write(sampleRate * blockAlign);
        fw.Write((ushort)blockAlign);
        fw.Write((ushort)bitsPerSample);
        return Assemble(fmt.ToArray(), data, null);
    }

    private static byte[] BuildAdpcmWav(XwbEntry e)
    {
        int blockAlign = e.BlockAlignBytes;
        int samplesPerBlock = e.AdpcmSamplesPerBlock;
        var ext = new MemoryStream();
        var ew = new BinaryWriter(ext);
        ew.Write((ushort)samplesPerBlock);
        ew.Write((ushort)(Coefficients.GetLength(0)));
        for (int i = 0; i < Coefficients.GetLength(0); i++)
        {
            ew.Write(Coefficients[i, 0]);
            ew.Write(Coefficients[i, 1]);
        }
        byte[] extra = ext.ToArray();

        var fmt = new MemoryStream();
        var fw = new BinaryWriter(fmt);
        fw.Write(WaveFormatAdpcm);
        fw.Write((ushort)e.Channels);
        fw.Write(e.SampleRate);
        fw.Write(samplesPerBlock > 0 ? e.SampleRate * blockAlign / samplesPerBlock : 0);
        fw.Write((ushort)blockAlign);
        fw.Write((ushort)4);
        fw.Write((ushort)extra.Length);
        fw.Write(extra);

        int blocks = blockAlign > 0 ? e.Data.Length / blockAlign : 0;
        return Assemble(fmt.ToArray(), e.Data, blocks * samplesPerBlock);
    }

    private static byte[] Assemble(byte[] fmtChunk, byte[] data, int? factSamples)
    {
        var body = new MemoryStream();
        var w = new BinaryWriter(body);
        w.Write(Encoding.ASCII.GetBytes("fmt "));
        w.Write(fmtChunk.Length);
        w.Write(fmtChunk);
        if (factSamples.HasValue)
        {
            w.Write(Encoding.ASCII.GetBytes("fact"));
            w.Write(4);
            w.Write(factSamples.Value);
        }
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(data.Length);
        w.Write(data);
        if ((data.Length & 1) != 0) w.Write((byte)0);

        var all = new MemoryStream();
        var aw = new BinaryWriter(all);
        aw.Write(Encoding.ASCII.GetBytes("RIFF"));
        aw.Write((int)(4 + body.Length));
        aw.Write(Encoding.ASCII.GetBytes("WAVE"));
        aw.Write(body.ToArray());
        return all.ToArray();
    }

    // --------------------------------------------------------------- decoding

    private sealed class ChannelState
    {
        public int Predictor;
        public int Delta;
        public int Sample1;
        public int Sample2;
        public short Coeff1;
        public short Coeff2;
    }

    /// <summary>Decodes MS-ADPCM to interleaved 16-bit samples.</summary>
    public static short[] DecodeAdpcm(XwbEntry e)
    {
        int channels = e.Channels;
        int blockAlign = e.BlockAlignBytes;
        int samplesPerBlock = e.AdpcmSamplesPerBlock;
        if (channels < 1 || blockAlign <= 0 || samplesPerBlock <= 2)
            throw new XactFormatException(
                $"entry {e.Index}: implausible ADPCM layout (channels={channels}, " +
                $"blockAlign={blockAlign}, samplesPerBlock={samplesPerBlock})");

        int headerSize = 7 * channels;
        int blocks = e.Data.Length / blockAlign;
        var outSamples = new short[blocks * samplesPerBlock * channels];
        var st = new ChannelState[channels];
        for (int i = 0; i < channels; i++) st[i] = new ChannelState();

        int outPos = 0;
        for (int blk = 0; blk < blocks; blk++)
        {
            int p = blk * blockAlign;
            if (p + headerSize > e.Data.Length) break;

            for (int c = 0; c < channels; c++)
            {
                int pred = e.Data[p + c];
                if (pred >= Coefficients.GetLength(0))
                    throw new XactFormatException(
                        $"entry {e.Index}, block {blk}: predictor index {pred} is out of range");
                st[c].Predictor = pred;
                st[c].Coeff1 = Coefficients[pred, 0];
                st[c].Coeff2 = Coefficients[pred, 1];
            }
            int q = p + channels;
            for (int c = 0; c < channels; c++, q += 2) st[c].Delta = BitConverter.ToInt16(e.Data, q);
            for (int c = 0; c < channels; c++, q += 2) st[c].Sample1 = BitConverter.ToInt16(e.Data, q);
            for (int c = 0; c < channels; c++, q += 2) st[c].Sample2 = BitConverter.ToInt16(e.Data, q);

            // the two seed samples are emitted before any nibble is expanded
            for (int c = 0; c < channels; c++) outSamples[outPos++] = (short)st[c].Sample2;
            for (int c = 0; c < channels; c++) outSamples[outPos++] = (short)st[c].Sample1;

            int remaining = (samplesPerBlock - 2) * channels;
            int nibblePos = p + headerSize;
            int ch = 0;
            while (remaining > 0 && nibblePos < p + blockAlign && nibblePos < e.Data.Length)
            {
                byte bt = e.Data[nibblePos++];
                outSamples[outPos++] = ExpandNibble(st[ch], bt >> 4);
                ch = (ch + 1) % channels;
                remaining--;
                if (remaining == 0) break;
                outSamples[outPos++] = ExpandNibble(st[ch], bt & 0x0F);
                ch = (ch + 1) % channels;
                remaining--;
            }
        }
        if (outPos != outSamples.Length) Array.Resize(ref outSamples, outPos);
        return outSamples;
    }

    private static short ExpandNibble(ChannelState c, int nibble)
    {
        int signed = (nibble & 0x08) != 0 ? nibble - 0x10 : nibble;
        int predictor = (c.Sample1 * c.Coeff1 + c.Sample2 * c.Coeff2) / CoefficientScale;
        predictor += signed * c.Delta;
        if (predictor > short.MaxValue) predictor = short.MaxValue;
        else if (predictor < short.MinValue) predictor = short.MinValue;

        c.Sample2 = c.Sample1;
        c.Sample1 = predictor;
        c.Delta = AdaptationTable[nibble] * c.Delta / CoefficientScale;
        if (c.Delta < MinDelta) c.Delta = MinDelta;
        return (short)predictor;
    }
}
