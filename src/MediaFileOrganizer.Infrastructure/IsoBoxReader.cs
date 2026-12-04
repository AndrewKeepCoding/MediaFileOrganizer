using System.Buffers.Binary;
using System.Text;

namespace MediaFileOrganizer.Infrastructure;

internal sealed record IsoBox(uint Type, long Start, long End)
{
    public bool Is(string type) => Type == IsoBoxReader.Code(type);
}

internal sealed class IsoBoxReader(Stream stream, CancellationToken cancellationToken)
{
    internal const int MaximumPayload = 16 * 1024 * 1024;
    internal const int MaximumEntries = 4096;
    private int boxesRead;
    private long payloadBytesRead;

    public long Length => stream.Length;

    public IReadOnlyList<IsoBox> ReadBoxes(long start, long end)
    {
        if (start < 0 || end < start || end > Length) throw new InvalidDataException("Invalid container bounds.");
        List<IsoBox> boxes = [];
        Span<byte> header = stackalloc byte[16];
        while (start < end)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++boxesRead > 10000 || end - start < 8) throw new InvalidDataException("Invalid or excessive box headers.");
            stream.Position = start;
            stream.ReadExactly(header[..8]);
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            int headerSize = 8;
            if (size == 1)
            {
                if (end - start < 16) throw new InvalidDataException("Truncated extended box header.");
                stream.ReadExactly(header[8..]);
                size = BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
                headerSize = 16;
            }
            else if (size == 0)
            {
                if (end != Length) throw new InvalidDataException("A to-end box must extend to the end of the file.");
                size = (ulong)(end - start);
            }

            if (size < (ulong)headerSize || size > (ulong)(end - start)) throw new InvalidDataException("Box extends outside its container.");
            long next = start + (long)size;
            boxes.Add(new(type, start + headerSize, next));
            start = next;
        }

        return boxes;
    }

    public byte[] Bytes(IsoBox box, int maximum = MaximumPayload)
    {
        long length = box.End - box.Start;
        if (length > maximum) throw new InvalidDataException("Metadata payload exceeds the supported limit.");
        return Bytes(box.Start, checked((int)length));
    }

    public byte[] Bytes(long start, int length)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (start < 0 || length < 0 || length > MaximumPayload || start > Length - length
            || (payloadBytesRead += length) > 2L * MaximumPayload)
        {
            throw new InvalidDataException("Invalid or excessive metadata payload.");
        }

        byte[] bytes = new byte[length];
        stream.Position = start;
        stream.ReadExactly(bytes);
        return bytes;
    }

    public static IsoBox? Optional(IReadOnlyList<IsoBox> boxes, string type)
    {
        IsoBox[] matches = boxes.Where(box => box.Is(type)).ToArray();
        if (matches.Length > 1) throw new InvalidDataException("Duplicate structural metadata boxes.");
        return matches.SingleOrDefault();
    }

    public static IsoBox Required(IReadOnlyList<IsoBox> boxes, string type) =>
        Optional(boxes, type) ?? throw new InvalidDataException("Required metadata box is absent.");

    public static uint Code(string type) => BinaryPrimitives.ReadUInt32BigEndian(Encoding.Latin1.GetBytes(type));
}

internal ref struct BigEndianData(ReadOnlySpan<byte> bytes)
{
    private ReadOnlySpan<byte> remaining = bytes;
    public int Remaining => remaining.Length;

    public ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || count > remaining.Length) throw new InvalidDataException("Truncated metadata value.");
        ReadOnlySpan<byte> value = remaining[..count];
        remaining = remaining[count..];
        return value;
    }

    public ulong Unsigned(int size) => size switch
    {
        0 => 0,
        1 => Take(1)[0],
        2 => BinaryPrimitives.ReadUInt16BigEndian(Take(2)),
        4 => BinaryPrimitives.ReadUInt32BigEndian(Take(4)),
        8 => BinaryPrimitives.ReadUInt64BigEndian(Take(8)),
        _ => throw new InvalidDataException("Unsupported integer width.")
    };

    public int FullBoxVersion() => (int)(Unsigned(4) >> 24);

    public int Count(int size)
    {
        ulong value = Unsigned(size);
        if (value > IsoBoxReader.MaximumEntries) throw new InvalidDataException("Excessive metadata entries.");
        return (int)value;
    }

    public void RequireEnd()
    {
        if (Remaining != 0) throw new InvalidDataException("Unexpected trailing metadata bytes.");
    }
}
