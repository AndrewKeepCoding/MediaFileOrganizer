using System.Globalization;
using MediaFileOrganizer.Core;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Tiff;
using Serilog;

namespace MediaFileOrganizer.Infrastructure;

public sealed class MediaMetadataReader(ILogger logger) : IMediaMetadataReader
{
    // EXIF 2.31 tags are not named in MetadataExtractor 2.9.3.
    private const int OffsetTimeOriginal = 0x9011;
    private const int OffsetTimeDigitized = 0x9012;

    public Task<MediaMetadataResult> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            MediaMetadataResult result = Read(path, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (result.Status == MetadataReadStatus.Success)
            {
                logger.Information("Metadata inspection completed: {Status}, {DateSource}", result.Status, result.Timestamp!.Source);
            }
            else
            {
                logger.Warning("Metadata inspection completed: {Status}", result.Status);
            }

            return result;
        }, cancellationToken);
    }

    private static MediaMetadataResult Read(string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Failure(MetadataReadStatus.FileUnavailable, "Enter the full path to a supported photo or video file.");
        }

        string extension = Path.GetExtension(path);
        bool isJpeg = extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
        bool isTiff = extension.Equals(".tif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase);
        bool isHeif = extension.Equals(".heic", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".heif", StringComparison.OrdinalIgnoreCase);
        bool isVideo = extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".mov", StringComparison.OrdinalIgnoreCase);
        if (!isJpeg && !isTiff && !isHeif && !isVideo)
        {
            return Failure(MetadataReadStatus.UnsupportedFormat, "Supported formats are JPEG, TIFF, HEIC/HEIF, MP4, and MOV.");
        }

        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Failure(MetadataReadStatus.FileUnavailable, "The file could not be opened. Check the path, permissions, and whether another app has locked it.");
        }

        using (stream)
        {
            try
            {
                if (isVideo)
                {
                    return new QuickTimeCaptureReader(new IsoBoxReader(stream, cancellationToken)).Read();
                }

                IReadOnlyList<MetadataExtractor.Directory> directories = isJpeg
                    ? JpegMetadataReader.ReadMetadata(stream)
                    : isHeif ? new HeifExifReader(new IsoBoxReader(stream, cancellationToken)).Read()
                    : TiffMetadataReader.ReadMetadata(stream);
                if (directories.Any(directory => directory.HasError))
                {
                    return Failure(MetadataReadStatus.InvalidMetadata, "The metadata reader reported errors. No capture date will be used.");
                }

                ExifSubIfdDirectory[] exif = directories.OfType<ExifSubIfdDirectory>().ToArray();
                MediaMetadataResult? original = ReadCandidate(exif, ExifDirectoryBase.TagDateTimeOriginal, OffsetTimeOriginal, CaptureDateSource.ExifOriginal);
                if (original is not null)
                {
                    return original;
                }

                return ReadCandidate(exif, ExifDirectoryBase.TagDateTimeDigitized, OffsetTimeDigitized, CaptureDateSource.ExifDigitized)
                    ?? Failure(MetadataReadStatus.MissingCaptureDate, "No EXIF original or digitized date was found. File timestamps and modification dates are not used.");
            }
            catch (Exception exception) when (exception is ImageProcessingException or MetadataException or IOException or InvalidDataException or FormatException or OverflowException or System.Text.DecoderFallbackException)
            {
                return Failure(MetadataReadStatus.InvalidMetadata, "The file metadata could not be read safely. It may be malformed, contain conflicting or invalid dates, have an incorrect extension, or use an unsupported metadata layout. No fallback date was used.");
            }
        }
    }

    private static MediaMetadataResult? ReadCandidate(ExifSubIfdDirectory[] directories, int dateTag, int offsetTag, CaptureDateSource source)
    {
        CaptureTimestamp? timestamp = null;
        foreach (ExifSubIfdDirectory directory in directories.Where(directory => directory.ContainsTag(dateTag)))
        {
            string? value = directory.GetString(dateTag)?.TrimEnd('\0').Trim();
            if (!DateTime.TryParseExact(value, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime recorded))
            {
                return Failure(MetadataReadStatus.InvalidMetadata, "The preferred EXIF capture date is invalid. It will not be replaced with a lower-priority date.");
            }

            TimeSpan? offset = null;
            if (directory.ContainsTag(offsetTag))
            {
                string? offsetText = directory.GetString(offsetTag)?.TrimEnd('\0').Trim();
                if (!TryParseOffset(offsetText, out TimeSpan parsedOffset))
                {
                    return Failure(MetadataReadStatus.InvalidMetadata, "The EXIF capture timezone offset is invalid. No timezone will be guessed.");
                }

                offset = parsedOffset;
            }

            CaptureTimestamp candidate = new(DateTime.SpecifyKind(recorded, DateTimeKind.Unspecified), offset, source);
            if (timestamp is not null && timestamp != candidate)
            {
                return Failure(MetadataReadStatus.InvalidMetadata, "Conflicting EXIF capture dates were found. No date will be chosen automatically.");
            }

            timestamp = candidate;
        }

        if (timestamp is null)
        {
            return null;
        }

        string message = source == CaptureDateSource.ExifOriginal
            ? "Using EXIF DateTimeOriginal."
            : "DateTimeOriginal is absent; using EXIF DateTimeDigitized, which may be the scanning or digitization date.";
        message += timestamp.UtcOffset is null
            ? " Timezone unknown; recorded wall-clock time is preserved."
            : " Recorded wall-clock time and timezone offset are preserved.";
        return new(MetadataReadStatus.Success, timestamp, message);
    }

    internal static bool TryParseOffset(string? value, out TimeSpan offset)
    {
        offset = default;
        if (value is not { Length: 6 } || value[0] is not ('+' or '-') || value[3] != ':'
            || !int.TryParse(value.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int hours)
            || !int.TryParse(value.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
            || hours > 14 || minutes > 59 || (hours == 14 && minutes != 0))
        {
            return false;
        }

        offset = new TimeSpan(hours, minutes, 0);
        if (value[0] == '-')
        {
            offset = -offset;
        }

        return true;
    }

    private static MediaMetadataResult Failure(MetadataReadStatus status, string message) => new(status, null, message);
}
