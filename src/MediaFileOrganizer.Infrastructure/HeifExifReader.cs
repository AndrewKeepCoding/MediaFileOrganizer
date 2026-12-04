using MetadataExtractor.Formats.Tiff;

namespace MediaFileOrganizer.Infrastructure;

internal sealed class HeifExifReader(IsoBoxReader reader)
{
    public IReadOnlyList<MetadataExtractor.Directory> Read()
    {
        IReadOnlyList<IsoBox> roots = reader.ReadBoxes(0, reader.Length);
        BigEndianData brand = new(reader.Bytes(IsoBoxReader.Required(roots, "ftyp"), 4096));
        uint major = (uint)brand.Unsigned(4);
        brand.Take(4);
        HashSet<uint> brands = [major];
        while (brand.Remaining > 0) brands.Add((uint)brand.Unsigned(4));
        if (!new[] { "heic", "heix", "hevc", "hevx", "mif1", "msf1" }.Any(value => brands.Contains(IsoBoxReader.Code(value))))
        {
            throw new InvalidDataException("Not a supported HEIF container.");
        }

        IsoBox meta = IsoBoxReader.Required(roots, "meta");
        BigEndianData metaHeader = new(reader.Bytes(meta.Start, 4));
        if (metaHeader.FullBoxVersion() != 0) throw new InvalidDataException("Unsupported HEIF metadata version.");
        IReadOnlyList<IsoBox> children = reader.ReadBoxes(meta.Start + 4, meta.End);
        BigEndianData primary = new(reader.Bytes(IsoBoxReader.Required(children, "pitm"), 16));
        int primaryVersion = primary.FullBoxVersion();
        ulong primaryId = primary.Unsigned(primaryVersion switch { 0 => 2, 1 => 4, _ => throw new InvalidDataException("Unsupported primary item version.") });
        primary.RequireEnd();

        HashSet<ulong> exifIds = ReadExifItemIds(IsoBoxReader.Required(children, "iinf"));
        if (exifIds.Count == 0) return Array.Empty<MetadataExtractor.Directory>();
        IsoBox references = IsoBoxReader.Required(children, "iref");
        BigEndianData referenceHeader = new(reader.Bytes(references.Start, 4));
        int referenceVersion = referenceHeader.FullBoxVersion();
        int idSize = referenceVersion switch { 0 => 2, 1 => 4, _ => throw new InvalidDataException("Unsupported item reference version.") };
        HashSet<ulong> selected = [];
        foreach (IsoBox reference in reader.ReadBoxes(references.Start + 4, references.End).Where(box => box.Is("cdsc")))
        {
            BigEndianData data = new(reader.Bytes(reference));
            ulong from = data.Unsigned(idSize);
            int count = data.Count(2);
            for (int index = 0; index < count; index++)
            {
                ulong to = data.Unsigned(idSize);
                if (to == primaryId && exifIds.Contains(from)) selected.Add(from);
            }

            data.RequireEnd();
        }

        if (selected.Count == 0) return Array.Empty<MetadataExtractor.Directory>();
        return ReadExtents(children, roots, selected);
    }

    private HashSet<ulong> ReadExifItemIds(IsoBox info)
    {
        BigEndianData header = new(reader.Bytes(info.Start, checked((int)Math.Min(8, info.End - info.Start))));
        int version = header.FullBoxVersion();
        int countSize = version switch { 0 => 2, 1 => 4, _ => throw new InvalidDataException("Unsupported item information version.") };
        int count = header.Count(countSize);
        IReadOnlyList<IsoBox> entries = reader.ReadBoxes(info.Start + 4 + countSize, info.End);
        if (count != entries.Count) throw new InvalidDataException("Incorrect item information count.");
        HashSet<ulong> ids = [];
        HashSet<ulong> exif = [];
        foreach (IsoBox entry in entries)
        {
            if (!entry.Is("infe")) throw new InvalidDataException("Invalid item information entry.");
            BigEndianData data = new(reader.Bytes(entry));
            int entryVersion = data.FullBoxVersion();
            ulong id = data.Unsigned(entryVersion switch { 2 => 2, 3 => 4, _ => throw new InvalidDataException("Unsupported item entry version.") });
            if (!ids.Add(id)) throw new InvalidDataException("Duplicate item identifier.");
            ulong protection = data.Unsigned(2);
            if (data.Unsigned(4) == IsoBoxReader.Code("Exif"))
            {
                if (protection != 0) throw new InvalidDataException("Protected EXIF items are not supported.");
                exif.Add(id);
            }
        }

        return exif;
    }

    private IReadOnlyList<MetadataExtractor.Directory> ReadExtents(IReadOnlyList<IsoBox> children, IReadOnlyList<IsoBox> roots, HashSet<ulong> selected)
    {
        BigEndianData locations = new(reader.Bytes(IsoBoxReader.Required(children, "iloc")));
        int version = locations.FullBoxVersion();
        if (version > 2) throw new InvalidDataException("Unsupported item location version.");
        int sizes = (int)locations.Unsigned(2);
        int offsetSize = (sizes >> 12) & 15;
        int lengthSize = (sizes >> 8) & 15;
        int baseSize = (sizes >> 4) & 15;
        int indexSize = version == 0 ? 0 : sizes & 15;
        if (new[] { offsetSize, lengthSize, baseSize, indexSize }.Any(size => size is not (0 or 4 or 8)))
        {
            throw new InvalidDataException("Unsupported HEIF pointer width.");
        }

        int count = locations.Count(version == 2 ? 4 : 2);
        HashSet<ulong> seen = [];
        List<MetadataExtractor.Directory> directories = [];
        for (int item = 0; item < count; item++)
        {
            ulong id = locations.Unsigned(version == 2 ? 4 : 2);
            if (!seen.Add(id)) throw new InvalidDataException("Duplicate item location.");
            ulong method = version == 0 ? 0 : locations.Unsigned(2) & 15;
            ulong dataReference = locations.Unsigned(2);
            ulong baseOffset = locations.Unsigned(baseSize);
            int extentCount = locations.Count(2);
            using MemoryStream payload = new();
            for (int extent = 0; extent < extentCount; extent++)
            {
                locations.Unsigned(indexSize);
                ulong offset = checked(baseOffset + locations.Unsigned(offsetSize));
                ulong length = locations.Unsigned(lengthSize);
                if (!selected.Contains(id)) continue;
                if (method > 1 || dataReference != 0 || length == 0 || length > (ulong)(IsoBoxReader.MaximumPayload - payload.Length))
                {
                    throw new InvalidDataException("Unsupported or excessive EXIF extent.");
                }

                IsoBox? idat = method == 1 ? IsoBoxReader.Required(children, "idat") : null;
                long start = checked((long)offset + (idat?.Start ?? 0));
                long end = checked(start + (long)length);
                bool contained = idat is not null ? end <= idat.End
                    : roots.Any(box => box.Is("mdat") && start >= box.Start && end <= box.End);
                if (!contained) throw new InvalidDataException("EXIF extent is outside its data container.");
                payload.Write(reader.Bytes(start, (int)length));
            }

            if (!selected.Contains(id)) continue;
            byte[] bytes = payload.ToArray();
            BigEndianData prefix = new(bytes);
            int tiffStart = checked(4 + (int)prefix.Unsigned(4));
            if (tiffStart > bytes.Length - 8) throw new InvalidDataException("Invalid HEIF EXIF offset.");
            using MemoryStream tiff = new(bytes, tiffStart, bytes.Length - tiffStart, writable: false);
            directories.AddRange(TiffMetadataReader.ReadMetadata(tiff));
        }

        locations.RequireEnd();
        if (!selected.IsSubsetOf(seen)) throw new InvalidDataException("EXIF location is missing.");
        return directories;
    }
}
