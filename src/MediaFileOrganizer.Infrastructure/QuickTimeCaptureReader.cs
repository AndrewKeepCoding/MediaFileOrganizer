using System.Globalization;
using System.Text;
using MediaFileOrganizer.Core;

namespace MediaFileOrganizer.Infrastructure;

internal sealed class QuickTimeCaptureReader(IsoBoxReader reader)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly DateTime Epoch = new(1904, 1, 1);

    public MediaMetadataResult Read()
    {
        IReadOnlyList<IsoBox> roots = reader.ReadBoxes(0, reader.Length);
        IsoBox movie = IsoBoxReader.Required(roots, "moov");
        IReadOnlyList<IsoBox> children = reader.ReadBoxes(movie.Start, movie.End);
        List<IsoBox> metadata = children.Where(box => box.Is("meta")).ToList();
        foreach (IsoBox userData in children.Where(box => box.Is("udta")))
        {
            metadata.AddRange(reader.ReadBoxes(userData.Start, userData.End).Where(box => box.Is("meta")));
        }

        CaptureTimestamp? selected = null;
        foreach (IsoBox box in metadata)
        {
            foreach (string text in ReadCreationDates(box))
            {
                CaptureTimestamp candidate = ParseDate(text);
                if (selected is not null && selected != candidate) throw new InvalidDataException("Conflicting QuickTime creation dates.");
                selected = candidate;
            }
        }

        if (selected is not null)
        {
            return new(MetadataReadStatus.Success, selected, selected.UtcOffset is null
                ? "Using QuickTime creationdate. Timezone unknown; recorded wall-clock time is preserved."
                : "Using QuickTime creationdate. Recorded wall-clock time and timezone offset are preserved.");
        }

        IsoBox? header = IsoBoxReader.Optional(children, "mvhd");
        if (header is not null)
        {
            byte[] payload = reader.Bytes(header, 1024);
            BigEndianData data = new(payload);
            int version = data.FullBoxVersion();
            int requiredLength = version switch { 0 => 100, 1 => 112, _ => throw new InvalidDataException("Unsupported movie header version.") };
            if (payload.Length < requiredLength) throw new InvalidDataException("Truncated movie header.");
            ulong seconds = data.Unsigned(version == 0 ? 4 : 8);
            if (seconds != 0)
            {
                ulong maximumSeconds = (ulong)((DateTime.MaxValue.Ticks - Epoch.Ticks) / TimeSpan.TicksPerSecond);
                if (seconds > maximumSeconds) throw new InvalidDataException("Movie creation date is out of range.");
                DateTime captured = Epoch.AddTicks((long)seconds * TimeSpan.TicksPerSecond);
                return new(MetadataReadStatus.Success, new(captured, TimeSpan.Zero, CaptureDateSource.QuickTimeMovieHeader),
                    "Using movie-header creation time as UTC per the container specification. It may be an encoding date; some cameras store local time here incorrectly. No computer-timezone conversion is applied.");
            }
        }

        return new(MetadataReadStatus.MissingCaptureDate, null, "No supported video creation date was found. Zero movie-header timestamps and file modification dates are not used.");
    }

    private IEnumerable<string> ReadCreationDates(IsoBox metadata)
    {
        if (metadata.End - metadata.Start < 4) throw new InvalidDataException("Truncated metadata container.");
        // ISO meta includes version/flags; the older QuickTime variant starts directly with child atoms.
        BigEndianData prefix = new(reader.Bytes(metadata.Start, 4));
        long start = metadata.Start + (prefix.Unsigned(4) == 0 ? 4 : 0);
        IReadOnlyList<IsoBox> children = reader.ReadBoxes(start, metadata.End);
        IsoBox? keysBox = IsoBoxReader.Optional(children, "keys");
        if (keysBox is null) return Array.Empty<string>();
        BigEndianData keys = new(reader.Bytes(keysBox));
        if (keys.FullBoxVersion() != 0) throw new InvalidDataException("Unsupported metadata key version.");
        int count = keys.Count(4);
        HashSet<uint> creationKeys = [];
        for (uint index = 1; index <= count; index++)
        {
            int size = checked((int)keys.Unsigned(4));
            uint keyNamespace = (uint)keys.Unsigned(4);
            string key = Utf8.GetString(keys.Take(checked(size - 8)));
            if (keyNamespace == IsoBoxReader.Code("mdta") && key == "com.apple.quicktime.creationdate") creationKeys.Add(index);
        }

        keys.RequireEnd();
        IsoBox? list = IsoBoxReader.Optional(children, "ilst");
        if (list is null) return Array.Empty<string>();
        List<string> values = [];
        foreach (IsoBox item in reader.ReadBoxes(list.Start, list.End))
        {
            if (item.Type == 0 || item.Type > count) throw new InvalidDataException("Invalid metadata key index.");
            if (!creationKeys.Contains(item.Type)) continue;
            IReadOnlyList<IsoBox> itemChildren = reader.ReadBoxes(item.Start, item.End);
            IsoBox[] dataBoxes = itemChildren.Where(box => box.Is("data")).ToArray();
            if (dataBoxes.Length == 0) throw new InvalidDataException("Creation date has no value.");
            foreach (IsoBox valueBox in dataBoxes)
            {
                BigEndianData value = new(reader.Bytes(valueBox, 1024));
                if (value.Unsigned(4) != 1) throw new InvalidDataException("Creation date is not UTF-8 text.");
                value.Take(4);
                values.Add(Utf8.GetString(value.Take(value.Remaining)).TrimEnd('\0').Trim());
            }
        }

        return values;
    }

    private static CaptureTimestamp ParseDate(string text)
    {
        TimeSpan? offset = null;
        string wallClock = text;
        if (text.EndsWith('Z'))
        {
            wallClock = text[..^1];
            offset = TimeSpan.Zero;
        }
        else if (text.Length >= 6 && text[^6] is '+' or '-')
        {
            if (!MediaMetadataReader.TryParseOffset(text[^6..], out TimeSpan parsed)) throw new InvalidDataException("Invalid creation date offset.");
            wallClock = text[..^6];
            offset = parsed;
        }
        else if (text.Length >= 5 && text[^5] is '+' or '-')
        {
            string normalized = text[^5..^2] + ":" + text[^2..];
            if (!MediaMetadataReader.TryParseOffset(normalized, out TimeSpan parsed)) throw new InvalidDataException("Invalid creation date offset.");
            wallClock = text[..^5];
            offset = parsed;
        }

        string[] formats = ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF"];
        if (wallClock.EndsWith('.') || !DateTime.TryParseExact(wallClock, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date))
        {
            throw new InvalidDataException("Invalid QuickTime creation date; no fallback is permitted.");
        }

        return new(DateTime.SpecifyKind(date, DateTimeKind.Unspecified), offset, CaptureDateSource.QuickTimeCreationDate);
    }
}
