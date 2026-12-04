using System.Buffers.Binary;
using System.Text;

namespace MediaFileOrganizer.Tests;

internal static class SyntheticExifFixture
{
    // Metadata-only TIFF/JPEG containers: no pixels, personal media, codecs, or external tools.
    public static byte[] Tiff(
        string? original = "2024:02:29 23:59:58",
        string? offset = "+09:00",
        string? digitized = null,
        string? digitizedOffset = null,
        bool bigEndian = false)
    {
        List<(ushort Tag, string Value)> tags = [];
        if (original is not null) tags.Add((0x9003, original));
        if (digitized is not null) tags.Add((0x9004, digitized));
        if (offset is not null) tags.Add((0x9011, offset));
        if (digitizedOffset is not null) tags.Add((0x9012, digitizedOffset));
        tags.Sort((left, right) => left.Tag.CompareTo(right.Tag));

        using MemoryStream stream = new();
        stream.Write(bigEndian ? "MM"u8 : "II"u8);
        Write16(stream, 42, bigEndian);
        Write32(stream, 8, bigEndian);
        Write16(stream, 1, bigEndian);
        Write16(stream, 0x8769, bigEndian);
        Write16(stream, 4, bigEndian);
        Write32(stream, 1, bigEndian);
        Write32(stream, 26, bigEndian);
        Write32(stream, 0, bigEndian);
        Write16(stream, checked((ushort)tags.Count), bigEndian);
        uint dataOffset = checked((uint)(26 + 2 + tags.Count * 12 + 4));
        using MemoryStream values = new();
        foreach ((ushort tag, string value) in tags)
        {
            byte[] data = Encoding.ASCII.GetBytes(value + '\0');
            Write16(stream, tag, bigEndian);
            Write16(stream, 2, bigEndian);
            Write32(stream, checked((uint)data.Length), bigEndian);
            if (data.Length <= 4)
            {
                stream.Write(data);
                stream.Write(new byte[4 - data.Length]);
            }
            else
            {
                Write32(stream, dataOffset + checked((uint)values.Length), bigEndian);
                values.Write(data);
            }
        }

        Write32(stream, 0, bigEndian);
        values.Position = 0;
        values.CopyTo(stream);
        return stream.ToArray();
    }

    public static byte[] Jpeg(params byte[][] tiffBlocks)
    {
        using MemoryStream stream = new();
        stream.Write([0xff, 0xd8]);
        foreach (byte[] tiff in tiffBlocks)
        {
            stream.Write([0xff, 0xe1]);
            Write16(stream, checked((ushort)(tiff.Length + 8)), bigEndian: true);
            stream.Write("Exif\0\0"u8);
            stream.Write(tiff);
        }

        stream.Write([0xff, 0xd9]);
        return stream.ToArray();
    }

    private static void Write16(Stream stream, ushort value, bool bigEndian)
    {
        Span<byte> bytes = stackalloc byte[2];
        if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        else BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void Write32(Stream stream, uint value, bool bigEndian)
    {
        Span<byte> bytes = stackalloc byte[4];
        if (bigEndian) BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        else BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }
}
