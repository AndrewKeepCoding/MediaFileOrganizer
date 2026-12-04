namespace MediaFileOrganizer.Core;

public enum CaptureDateSource
{
    ExifOriginal,
    ExifDigitized
}

public sealed record CaptureTimestamp(DateTime RecordedDateTime, TimeSpan? UtcOffset, CaptureDateSource Source);
