using System.Buffers.Binary;
using System.Text;

namespace dsstats.decode.Discovery;

// Only read local LinkInfo paths. Never execute, resolve or activate a shell link.
internal static class Sc2ShortcutReader
{
    public static string? ReadTarget(string file)
    {
        using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length is < 0x4c or > 1024 * 1024) return null;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var data = bytes.AsSpan();
        if (ReadInt(data, 0) != 0x4c) return null;
        int flags = ReadInt(data, 0x14);
        if ((flags & 2) == 0) return null;
        int start = 0x4c;
        if ((flags & 1) != 0)
        {
            if (data.Length < start + 2) return null;
            start += 2 + BinaryPrimitives.ReadUInt16LittleEndian(data[start..]);
        }
        if (start > data.Length - 0x1c) return null;
        int length = ReadInt(data, start);
        if (length < 0x1c || length > data.Length - start) return null;
        var info = data.Slice(start, length);
        int header = ReadInt(info, 4);
        if (header < 0x1c || header > length || (ReadInt(info, 8) & 1) == 0) return null;
        bool unicode = header >= 0x24 && ReadInt(info, 0x1c) != 0;
        var path = ReadString(info, ReadInt(info, unicode ? 0x1c : 0x10), unicode);
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || path.StartsWith('\\')) return null;
        var suffix = ReadString(info, ReadInt(info, unicode ? 0x20 : 0x18), unicode);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Join(path, suffix)));
    }

    private static int ReadInt(ReadOnlySpan<byte> data, int offset)
        => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

    private static string? ReadString(ReadOnlySpan<byte> data, int offset, bool unicode)
    {
        if (offset <= 0 || offset >= data.Length) return null;
        var value = data[offset..];
        if (!unicode)
        {
            int end = value.IndexOf((byte)0);
            return end < 0 ? null : Encoding.Latin1.GetString(value[..end]);
        }
        for (int i = 0; i + 1 < value.Length; i += 2)
            if (value[i] == 0 && value[i + 1] == 0)
                return Encoding.Unicode.GetString(value[..i]);
        return null;
    }
}
