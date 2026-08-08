namespace XactDecompile.Formats;

/// <summary>Values of WAVEBANKMINIWAVEFORMAT.wFormatTag (xact3wb.h).</summary>
public enum WaveFormatTag
{
    Pcm = 0,
    Xma = 1,
    Adpcm = 2,
    Wma = 3,
}

public sealed class XwbEntry
{
    public int Index;
    public string? Name;                 // only present if the bank stores entry names
    public byte Flags;
    public uint Duration;                // in samples
    public WaveFormatTag Tag;
    public int Channels;
    public int SampleRate;
    public int BlockAlignRaw;            // packed field, see BlockAlignBytes
    public int BitsPerSampleRaw;
    public uint PlayOffset;
    public uint PlayLength;
    public uint LoopStart;
    public uint LoopLength;
    public byte[] Data = Array.Empty<byte>();

    /// <summary>xact3wb.h WAVEBANKMINIWAVEFORMAT::BlockAlign()</summary>
    public int BlockAlignBytes => Tag switch
    {
        WaveFormatTag.Pcm => BlockAlignRaw,
        WaveFormatTag.Adpcm => (BlockAlignRaw + Xwb.AdpcmBlockAlignConversionOffset) * Channels,
        _ => 0,
    };

    /// <summary>MSADPCM samples per block for this entry's block layout.</summary>
    public int AdpcmSamplesPerBlock => ((BlockAlignBytes / Channels) - 6) * 2;

    public int BitsPerSample => Tag switch
    {
        WaveFormatTag.Adpcm => 4,
        WaveFormatTag.Pcm => BitsPerSampleRaw == 1 ? 16 : 8,
        _ => 16,
    };
}

/// <summary>
/// Reader for XACT wave banks (WBND). Structure follows the official DirectX SDK
/// header xact3wb.h (WAVEBANKHEADER / WAVEBANKDATA / WAVEBANKENTRY).
/// </summary>
public sealed class Xwb
{
    public const uint Signature = 0x444E4257; // 'WBND'
    public const int AdpcmBlockAlignConversionOffset = 22;

    public const uint TypeStreaming = 0x00000001;
    public const uint FlagsEntryNames = 0x00010000;
    public const uint FlagsCompact = 0x00020000;
    public const uint FlagsSeekTables = 0x00080000;

    private const int SegmentCount = 5;
    private const int SegBankData = 0, SegEntryMetaData = 1, SegEntryNames = 3, SegEntryWaveData = 4;
    private const int BankNameLength = 64;

    public string Path = "";
    public string Name = "";
    public uint Version, HeaderVersion, Flags, Alignment;
    public long BuildTime;
    public bool HasEntryNames;
    public bool IsStreaming => (Flags & TypeStreaming) != 0;
    public bool HasSeekTables => (Flags & FlagsSeekTables) != 0;
    public List<XwbEntry> Entries = new();

    public static Xwb Load(string path)
    {
        byte[] d = File.ReadAllBytes(path);
        if (d.Length < 52)
            throw new XactFormatException($"{path}: too short to be an XWB file ({d.Length} bytes)");
        if (BitConverter.ToUInt32(d, 0) != Signature)
            throw new XactFormatException($"{path}: not a WBND wave bank");

        var b = new Xwb
        {
            Path = path,
            Version = BitConverter.ToUInt32(d, 4),
            HeaderVersion = BitConverter.ToUInt32(d, 8),
        };

        var segOff = new int[SegmentCount];
        var segLen = new int[SegmentCount];
        for (int i = 0; i < SegmentCount; i++)
        {
            segOff[i] = (int)BitConverter.ToUInt32(d, 12 + 8 * i);
            segLen[i] = (int)BitConverter.ToUInt32(d, 12 + 8 * i + 4);
        }

        int bd = segOff[SegBankData];
        b.Flags = BitConverter.ToUInt32(d, bd);
        int entryCount = (int)BitConverter.ToUInt32(d, bd + 4);
        b.Name = ByteReader.ReadFixedName(d, bd + 8, BankNameLength, path);
        int metaSize = (int)BitConverter.ToUInt32(d, bd + 72);
        int nameSize = (int)BitConverter.ToUInt32(d, bd + 76);
        b.Alignment = BitConverter.ToUInt32(d, bd + 80);
        b.BuildTime = BitConverter.ToInt64(d, bd + 88);

        if ((b.Flags & FlagsCompact) != 0)
            throw new XactUnsupportedException(
                $"{path}: compact wave bank (flags=0x{b.Flags:X8}); WAVEBANKENTRYCOMPACT " +
                $"metadata is not decoded by this tool");

        List<string>? names = null;
        if (segLen[SegEntryNames] > 0 && nameSize > 0)
        {
            names = new List<string>(entryCount);
            for (int i = 0; i < entryCount; i++)
                names.Add(ByteReader.ReadFixedName(
                    d, segOff[SegEntryNames] + i * nameSize, nameSize, path));
        }
        b.HasEntryNames = names != null;

        int mo = segOff[SegEntryMetaData];
        int wd = segOff[SegEntryWaveData];
        for (int i = 0; i < entryCount; i++)
        {
            int p = mo + i * metaSize;
            if (p + 24 > d.Length)
                throw new XactFormatException($"{path}: entry {i} metadata runs past end of file");
            uint flagsAndDuration = BitConverter.ToUInt32(d, p);
            uint fmt = BitConverter.ToUInt32(d, p + 4);
            var e = new XwbEntry
            {
                Index = i,
                Name = names?[i],
                Flags = (byte)(flagsAndDuration & 0xF),
                Duration = flagsAndDuration >> 4,
                Tag = (WaveFormatTag)(fmt & 0x3),
                Channels = (int)((fmt >> 2) & 0x7),
                SampleRate = (int)((fmt >> 5) & 0x3FFFF),
                BlockAlignRaw = (int)((fmt >> 23) & 0xFF),
                BitsPerSampleRaw = (int)((fmt >> 31) & 0x1),
                PlayOffset = BitConverter.ToUInt32(d, p + 8),
                PlayLength = BitConverter.ToUInt32(d, p + 12),
                LoopStart = BitConverter.ToUInt32(d, p + 16),
                LoopLength = BitConverter.ToUInt32(d, p + 20),
            };
            long start = wd + e.PlayOffset;
            if (start + e.PlayLength > d.Length)
                throw new XactFormatException($"{path}: entry {i} wave data runs past end of file");
            e.Data = new byte[e.PlayLength];
            Array.Copy(d, start, e.Data, 0, e.PlayLength);
            b.Entries.Add(e);
        }
        return b;
    }

    /// <summary>Name to use for an entry: the stored one when present, else a stable synthetic one.</summary>
    public string EntryName(int index) =>
        Entries[index].Name is { Length: > 0 } n ? n : $"{Name}_{index:D4}";
}
