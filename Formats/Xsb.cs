namespace XactDecompile.Formats;

public sealed class XsbSound
{
    public int Index;
    public int Offset;
    public byte Flags;
    public ushort Category;
    public byte VolumeByte;
    public short Pitch;
    public byte Priority;
    public ushort Size;
    public bool HasTracks;          // flags bit 0: the sound carries track/event data
    public byte TrackCount;
    public ushort WaveIndex;
    public byte WaveBankIndex;
}

public sealed class XsbVariationEntry
{
    public uint SoundOffset;
    public int SoundIndex = -1;
    public byte WeightMin;
    public byte WeightMax;
}

/// <summary>
/// Kind of entry a variation table holds. Values are documented in the XACT
/// project file reference under "Variation Table Type".
/// </summary>
public enum VariationTableType
{
    Wave = 0,
    Sound = 1,
    Clip = 2,
    Interactive = 3,
    CompactWave = 4,
}

public sealed class XsbVariationTable
{
    public uint Offset;
    public ushort Count;
    public ushort Flags;
    public VariationTableType TableType;
    public List<XsbVariationEntry> Entries = new();
}

public sealed class XsbCue
{
    public int Index;
    public string Name = "";
    public bool IsComplex;
    public byte Flags;
    public int SoundIndex = -1;
    public XsbVariationTable? Variation;
    public uint TransitionOffset;
    public byte InstanceLimit;
    public ushort FadeIn;
    public ushort FadeOut;
    public byte InstanceFlags;
}

/// <summary>
/// Reader for XACT sound banks (SDBK).
/// Sound records are walked using their own size field, and the walk is rejected
/// unless it lands exactly on the start of the following region.
/// </summary>
public sealed class Xsb
{
    public const uint Signature = 0x4B424453; // 'SDBK'
    public const uint NoOffset = 0xFFFFFFFF;

    private const int OffToolVersion = 4, OffFormatVersion = 6, OffCrc = 8, OffBuildTime = 10;
    private const int OffPlatform = 0x12, OffNumSimpleCues = 0x13, OffNumComplexCues = 0x15;
    private const int OffNumHashBuckets = 0x19, OffNumWaveBanks = 0x1B, OffNumSounds = 0x1C;
    private const int OffCueNameTableLen = 0x1E;
    private const int OffSimpleCues = 0x22, OffComplexCues = 0x26, OffCueNames = 0x2A;
    private const int OffUnknown2E = 0x2E, OffVariations = 0x32, OffUnknown36 = 0x36;
    private const int OffWaveBankNames = 0x3A, OffCueNameHash = 0x3E;
    private const int OffCueNameHashValues = 0x42, OffSounds = 0x46;
    private const int OffBankName = 0x4A;
    private const int NameLength = 64;

    private const int SimpleCueSize = 5;
    private const int ComplexCueSize = 15;
    private const int MinSoundSize = 12;
    private const byte SoundFlagHasTracks = 0x01;
    private const int VariationTypeShift = 3;
    private const int VariationTypeMask = 0x7;

    public string Path = "";
    public string Name = "";
    public ushort ToolVersion, FormatVersion, Crc;
    public long BuildTime;
    public byte Platform;
    public int NumSimpleCues, NumComplexCues, NumSounds, NumHashBuckets;
    public List<string> WaveBankNames = new();
    public List<XsbSound> Sounds = new();
    public List<XsbCue> Cues = new();
    public int NumCues => NumSimpleCues + NumComplexCues;

    public static Xsb Load(string path)
    {
        byte[] d = File.ReadAllBytes(path);
        if (d.Length < OffBankName + NameLength)
            throw new XactFormatException($"{path}: too short to be an XSB file ({d.Length} bytes)");
        if (BitConverter.ToUInt32(d, 0) != Signature)
            throw new XactFormatException($"{path}: not an SDBK sound bank");

        var b = new Xsb
        {
            Path = path,
            ToolVersion = BitConverter.ToUInt16(d, OffToolVersion),
            FormatVersion = BitConverter.ToUInt16(d, OffFormatVersion),
            Crc = BitConverter.ToUInt16(d, OffCrc),
            BuildTime = BitConverter.ToInt64(d, OffBuildTime),
            Platform = d[OffPlatform],
            NumSimpleCues = BitConverter.ToUInt16(d, OffNumSimpleCues),
            NumComplexCues = BitConverter.ToUInt16(d, OffNumComplexCues),
            NumHashBuckets = BitConverter.ToUInt16(d, OffNumHashBuckets),
            NumSounds = BitConverter.ToUInt16(d, OffNumSounds),
        };
        b.Name = ByteReader.ReadFixedName(d, OffBankName, NameLength, path);

        int cueNameTableLen = BitConverter.ToUInt16(d, OffCueNameTableLen);
        int numWaveBanks = d[OffNumWaveBanks];
        uint simpleCuesOff = BitConverter.ToUInt32(d, OffSimpleCues);
        uint complexCuesOff = BitConverter.ToUInt32(d, OffComplexCues);
        uint cueNamesOff = BitConverter.ToUInt32(d, OffCueNames);
        uint variationsOff = BitConverter.ToUInt32(d, OffVariations);
        uint waveBankNamesOff = BitConverter.ToUInt32(d, OffWaveBankNames);
        uint hashOff = BitConverter.ToUInt32(d, OffCueNameHash);
        uint soundsOff = BitConverter.ToUInt32(d, OffSounds);
        _ = BitConverter.ToUInt32(d, OffUnknown2E);
        _ = BitConverter.ToUInt32(d, OffUnknown36);
        _ = BitConverter.ToUInt32(d, OffCueNameHashValues);

        for (int i = 0; i < numWaveBanks; i++)
            b.WaveBankNames.Add(ByteReader.ReadFixedName(
                d, (int)waveBankNamesOff + i * NameLength, NameLength, path));

        // ---- sounds: walk by the self-describing size field ----
        var soundIndexByOffset = new Dictionary<uint, int>();
        int o = (int)soundsOff;
        for (int i = 0; i < b.NumSounds; i++)
        {
            if (o + MinSoundSize > d.Length)
                throw new XactFormatException($"{path}: sound {i} runs past end of file");
            var s = new XsbSound
            {
                Index = i,
                Offset = o,
                Flags = d[o],
                Category = BitConverter.ToUInt16(d, o + 1),
                VolumeByte = d[o + 3],
                Pitch = BitConverter.ToInt16(d, o + 4),
                Priority = d[o + 6],
                Size = BitConverter.ToUInt16(d, o + 7),
            };
            if (s.Size < MinSoundSize)
                throw new XactFormatException(
                    $"{path}: sound {i} declares an implausible size of {s.Size} bytes");
            s.HasTracks = (s.Flags & SoundFlagHasTracks) != 0;
            if (s.HasTracks)
                s.TrackCount = d[o + 9];
            else
            {
                s.WaveIndex = BitConverter.ToUInt16(d, o + 9);
                s.WaveBankIndex = d[o + 11];
            }
            b.Sounds.Add(s);
            soundIndexByOffset[(uint)o] = i;
            o += s.Size;
        }

        int expectedEnd = MinPositive(new[] { simpleCuesOff, complexCuesOff, variationsOff,
                                              hashOff, cueNamesOff }, (uint)soundsOff);
        if (expectedEnd >= 0 && o != expectedEnd)
            throw new XactFormatException(
                $"{path}: sound table walk ended at {o} but the next region starts at {expectedEnd}");

        // ---- cue names (index order: simple cues first, then complex) ----
        var names = ByteReader.ReadStringTable(d, (int)cueNamesOff, b.NumCues, "cue name", path);

        // ---- cues ----
        for (int i = 0; i < b.NumSimpleCues; i++)
        {
            int co = (int)simpleCuesOff + i * SimpleCueSize;
            uint soundOff = BitConverter.ToUInt32(d, co + 1);
            var c = new XsbCue
            {
                Index = i,
                Name = names[i],
                IsComplex = false,
                Flags = d[co],
                SoundIndex = soundIndexByOffset.TryGetValue(soundOff, out int si) ? si : -1,
            };
            if (c.SoundIndex < 0)
                throw new XactFormatException(
                    $"{path}: simple cue '{c.Name}' points at {soundOff}, which is not a sound record");
            b.Cues.Add(c);
        }
        for (int j = 0; j < b.NumComplexCues; j++)
        {
            int co = (int)complexCuesOff + j * ComplexCueSize;
            int i = b.NumSimpleCues + j;
            uint ptr = BitConverter.ToUInt32(d, co + 1);
            var c = new XsbCue
            {
                Index = i,
                Name = names[i],
                IsComplex = true,
                Flags = d[co],
                TransitionOffset = BitConverter.ToUInt32(d, co + 5),
                InstanceLimit = d[co + 9],
                FadeIn = BitConverter.ToUInt16(d, co + 10),
                FadeOut = BitConverter.ToUInt16(d, co + 12),
                InstanceFlags = d[co + 14],
            };
            if (soundIndexByOffset.TryGetValue(ptr, out int si2))
                c.SoundIndex = si2;
            else
                c.Variation = ReadVariationTable(d, (int)ptr, soundIndexByOffset, path, c.Name);
            b.Cues.Add(c);
        }
        return b;
    }

    private static XsbVariationTable ReadVariationTable(
        byte[] d, int off, Dictionary<uint, int> soundIndexByOffset, string path, string cueName)
    {
        if (off < 0 || off + 8 > d.Length)
            throw new XactFormatException(
                $"{path}: cue '{cueName}' points at {off}, which is neither a sound nor a variation table");
        var t = new XsbVariationTable
        {
            Offset = (uint)off,
            Count = BitConverter.ToUInt16(d, off),
            Flags = BitConverter.ToUInt16(d, off + 2),
        };
        // the entry kind is carried in bits 3-5 of the table flags
        t.TableType = (VariationTableType)((t.Flags >> VariationTypeShift) & VariationTypeMask);
        if (t.TableType != VariationTableType.Sound)
            throw new XactUnsupportedException(
                $"{path}: cue '{cueName}' uses a {t.TableType} variation table " +
                $"(flags=0x{t.Flags:X4}); only Sound variation tables are decoded, " +
                $"so no approximation is emitted");
        for (int i = 0; i < t.Count; i++)
        {
            int eo = off + 8 + i * 6;
            if (eo + 6 > d.Length)
                throw new XactFormatException(
                    $"{path}: variation table for cue '{cueName}' runs past end of file");
            uint so = BitConverter.ToUInt32(d, eo);
            var e = new XsbVariationEntry
            {
                SoundOffset = so,
                WeightMin = d[eo + 4],
                WeightMax = d[eo + 5],
            };
            if (!soundIndexByOffset.TryGetValue(so, out int si))
                throw new XactFormatException(
                    $"{path}: variation entry {i} of cue '{cueName}' points at {so}, not a sound record");
            e.SoundIndex = si;
            t.Entries.Add(e);
        }
        return t;
    }

    private static int MinPositive(uint[] candidates, uint after)
    {
        long best = -1;
        foreach (uint c in candidates)
        {
            if (c == NoOffset || c <= after) continue;
            if (best < 0 || c < best) best = c;
        }
        return (int)best;
    }
}
