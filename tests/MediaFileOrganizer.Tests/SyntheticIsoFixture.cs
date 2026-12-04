using System.Buffers.Binary;
using System.Text;

namespace MediaFileOrganizer.Tests;

internal static class SyntheticIsoFixture
{
    public static byte[] Box(string type, params byte[][] payloads) => Box(Code(type), payloads);

    public static byte[] Box(uint type, params byte[][] payloads)
    {
        byte[] payload = Join(payloads);
        return Join(U32(checked((uint)payload.Length + 8)), U32(type), payload);
    }

    public static byte[] ExtendedBox(string type, byte[] payload) => Join(U32(1), U32(Code(type)), U64((ulong)payload.Length + 16), payload);

    public static byte[] Full(byte version, params byte[][] bytes) => Join([version, 0, 0, 0], Join(bytes));

    public static byte[] Movie(string? creationDate = null, ulong? seconds = null, byte version = 0,
        bool quickTimeMeta = false, bool underUserData = false, bool extended = false)
    {
        List<byte[]> children = [];
        if (seconds is { } value) children.Add(MovieHeader(value, version));
        if (creationDate is not null)
        {
            byte[] metadata = CreationMetadata(creationDate, quickTimeMeta);
            children.Add(underUserData ? Box("udta", metadata) : metadata);
        }

        byte[] payload = Join(children.ToArray());
        return Join(FileType("qt  "), extended ? ExtendedBox("moov", payload) : Box("moov", payload), Box("mdat", new byte[8]));
    }

    public static byte[] MovieHeader(ulong seconds, byte version)
    {
        byte[] data = new byte[version == 1 ? 112 : 100];
        data[0] = version;
        if (version == 1)
        {
            BinaryPrimitives.WriteUInt64BigEndian(data.AsSpan(4), seconds);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20), 1000);
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), checked((uint)seconds));
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12), 1000);
        }

        return Box("mvhd", data);
    }

    public static byte[] CreationMetadata(string value, bool quickTimeMeta = false, bool reverseOrder = false, uint dataType = 1)
    {
        byte[] key = Encoding.UTF8.GetBytes("com.apple.quicktime.creationdate");
        byte[] keys = Box("keys", Full(0, U32(1), Box("mdta", key)));
        byte[] items = Box("ilst", Box(1, Box("data", U32(dataType), U32(0), Encoding.UTF8.GetBytes(value))));
        byte[] children = reverseOrder ? Join(items, keys) : Join(keys, items);
        return Box("meta", quickTimeMeta ? children : Full(0, children));
    }

    public static byte[] Heif(byte[]? tiff = null, bool idat = false, bool splitExtents = false,
        bool wideIds = false, bool primaryAssociation = true, uint exifOffset = 0, ushort externalReference = 0, ushort? constructionMethod = null)
    {
        tiff ??= SyntheticExifFixture.Tiff();
        byte[] exif = Join(U32(exifOffset), new byte[checked((int)exifOffset)], tiff);
        uint primary = wideIds ? 70000U : 1U;
        uint exifId = primary + 1;
        byte[] Id(uint value) => wideIds ? U32(value) : U16(checked((ushort)value));
        byte[] info = Box("iinf", Full(0, U16(2),
            Box("infe", Full(wideIds ? (byte)3 : (byte)2, Id(primary), U16(0), "hvc1\0"u8.ToArray())),
            Box("infe", Full(wideIds ? (byte)3 : (byte)2, Id(exifId), U16(0), "Exif\0"u8.ToArray()))));
        byte[] pitm = Box("pitm", Full(wideIds ? (byte)1 : (byte)0, Id(primary)));
        byte[] iref = Box("iref", Full(wideIds ? (byte)1 : (byte)0,
            Box("cdsc", Id(exifId), U16(1), Id(primaryAssociation ? primary : primary + 10))));
        byte version = wideIds ? (byte)2 : idat || constructionMethod is not null ? (byte)1 : (byte)0;
        ushort method = constructionMethod ?? (idat ? (ushort)1 : (ushort)0);
        byte[] Meta(uint offset)
        {
            int split = splitExtents ? exif.Length / 2 : exif.Length;
            byte[] extents = Join(U32(offset), U32((uint)split));
            if (splitExtents) extents = Join(extents, U32(offset + (uint)split), U32((uint)(exif.Length - split)));
            byte[] locations = Box("iloc", Full(version, [0x44, 0], wideIds ? U32(1) : U16(1), Id(exifId),
                version == 0 ? [] : U16(method), U16(externalReference), U16(splitExtents ? (ushort)2 : (ushort)1), extents));
            return Box("meta", Full(0, pitm, info, iref, locations, idat ? Box("idat", exif) : []));
        }

        byte[] ftyp = FileType("heic");
        byte[] meta = Meta(0);
        if (!idat) meta = Meta(checked((uint)(ftyp.Length + meta.Length + 8)));
        return Join(ftyp, meta, Box("mdat", idat ? [] : exif));
    }

    public static byte[] FileType(string brand) => Box("ftyp", Encoding.ASCII.GetBytes(brand), U32(0), Encoding.ASCII.GetBytes(brand));
    public static uint Code(string type) => BinaryPrimitives.ReadUInt32BigEndian(Encoding.Latin1.GetBytes(type));

    public static byte[] U16(ushort value)
    {
        byte[] data = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(data, value);
        return data;
    }

    public static byte[] U32(uint value)
    {
        byte[] data = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(data, value);
        return data;
    }

    public static byte[] U64(ulong value)
    {
        byte[] data = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(data, value);
        return data;
    }

    public static byte[] Join(params byte[][] arrays)
    {
        using MemoryStream stream = new();
        foreach (byte[] array in arrays) stream.Write(array);
        return stream.ToArray();
    }
}
