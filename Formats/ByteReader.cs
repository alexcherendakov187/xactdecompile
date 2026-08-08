using System.Text;

namespace XactDecompile.Formats;

public sealed class XactFormatException : Exception
{
    public XactFormatException(string message) : base(message) { }
}

/// <summary>Raised for structures that are recognised but not yet decoded.</summary>
public sealed class XactUnsupportedException : Exception
{
    public XactUnsupportedException(string message) : base(message) { }
}

internal static class ByteReader
{
    /// <summary>Reads a fixed-width, NUL-padded name field.</summary>
    public static string ReadFixedName(byte[] d, int offset, int length, string path)
    {
        if (offset < 0 || offset + length > d.Length)
            throw new XactFormatException($"{path}: name field at {offset} runs past end of file");
        int end = offset;
        int limit = offset + length;
        while (end < limit && d[end] != 0) end++;
        return Encoding.ASCII.GetString(d, offset, end - offset);
    }

    /// <summary>Reads <paramref name="count"/> consecutive NUL-terminated strings.</summary>
    public static List<string> ReadStringTable(byte[] d, int offset, int count, string label, string path)
    {
        var list = new List<string>(count);
        int o = offset;
        for (int i = 0; i < count; i++)
        {
            if (o < 0 || o >= d.Length)
                throw new XactFormatException($"{path}: {label} table runs past end of file at {o}");
            int end = Array.IndexOf(d, (byte)0, o);
            if (end < 0)
                throw new XactFormatException($"{path}: {label} {i} is not NUL-terminated");
            list.Add(Encoding.ASCII.GetString(d, o, end - o));
            o = end + 1;
        }
        return list;
    }
}
