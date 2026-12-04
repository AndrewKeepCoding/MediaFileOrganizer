namespace MediaFileOrganizer.Core;

public enum CaptureDateSource
{
    ExifOriginal,
    ExifDigitized,
    QuickTimeCreationDate,
    QuickTimeMovieHeader
}

public sealed record CaptureTimestamp(DateTime RecordedDateTime, TimeSpan? UtcOffset, CaptureDateSource Source);
