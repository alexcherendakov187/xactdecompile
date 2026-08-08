namespace XactDecompile.Formats;

/// <summary>
/// Reader for XACT global settings files (XGSF).
/// Counts and table offsets are taken from the header; the parse is rejected
/// unless the string tables yield exactly the declared number of entries.
/// </summary>
public sealed class Xgs
{
    public const uint Signature = 0x46534758; // 'XGSF'

    // header field offsets
    private const int OffToolVersion = 4;
    private const int OffFormatVersion = 6;
    private const int OffCrc = 8;
    private const int OffBuildTime = 10;
    private const int OffNumCategories = 0x13;
    private const int OffNumVariables = 0x15;
    private const int OffCategoryNameTable = 0x39;
    private const int OffVariableNameTable = 0x3D;

    public string Path { get; private init; } = "";
    public ushort ToolVersion { get; private init; }
    public ushort FormatVersion { get; private init; }
    public ushort Crc { get; private init; }
    public long BuildTime { get; private init; }
    public IReadOnlyList<string> Categories { get; private init; } = Array.Empty<string>();
    public IReadOnlyList<string> Variables { get; private init; } = Array.Empty<string>();

    public static Xgs Load(string path)
    {
        byte[] d = File.ReadAllBytes(path);
        if (d.Length < 0x41)
            throw new XactFormatException($"{path}: too short to be an XGS file ({d.Length} bytes)");
        if (BitConverter.ToUInt32(d, 0) != Signature)
            throw new XactFormatException($"{path}: not an XGSF global settings file");

        int nCat = BitConverter.ToUInt16(d, OffNumCategories);
        int nVar = BitConverter.ToUInt16(d, OffNumVariables);
        uint catOff = BitConverter.ToUInt32(d, OffCategoryNameTable);
        uint varOff = BitConverter.ToUInt32(d, OffVariableNameTable);

        var cats = ByteReader.ReadStringTable(d, (int)catOff, nCat, "category name", path);
        var vars = ByteReader.ReadStringTable(d, (int)varOff, nVar, "variable name", path);

        return new Xgs
        {
            Path = path,
            ToolVersion = BitConverter.ToUInt16(d, OffToolVersion),
            FormatVersion = BitConverter.ToUInt16(d, OffFormatVersion),
            Crc = BitConverter.ToUInt16(d, OffCrc),
            BuildTime = BitConverter.ToInt64(d, OffBuildTime),
            Categories = cats,
            Variables = vars,
        };
    }
}
