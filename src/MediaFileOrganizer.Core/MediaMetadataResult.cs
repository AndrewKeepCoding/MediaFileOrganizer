namespace MediaFileOrganizer.Core;

public enum MetadataReadStatus
{
    Success,
    MissingCaptureDate,
    InvalidMetadata,
    UnsupportedFormat,
    FileUnavailable
}

public sealed record MediaMetadataResult(MetadataReadStatus Status, CaptureTimestamp? Timestamp, string Message);
