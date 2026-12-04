using System.Globalization;
using MediaFileOrganizer.Core;
using MediaFileOrganizer.Infrastructure;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MediaFileOrganizer.Tests;

public sealed class ExifMediaMetadataReaderTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "MediaFileOrganizer.Tests", Guid.NewGuid().ToString("N"));
    private readonly RecordingSink sink = new();
    private readonly Logger logger;
    private readonly ExifMediaMetadataReader reader;

    public ExifMediaMetadataReaderTests()
    {
        Directory.CreateDirectory(directory);
        logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        reader = new(logger);
    }

    [Theory]
    [InlineData(".jpg", false)]
    [InlineData(".JPEG", true)]
    [InlineData(".tif", false)]
    [InlineData(".TIFF", true)]
    public async Task ReadsRealExifBytesWithoutModifyingFile(string extension, bool bigEndian)
    {
        byte[] tiff = SyntheticExifFixture.Tiff(bigEndian: bigEndian);
        byte[] bytes = extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            ? SyntheticExifFixture.Jpeg(tiff) : tiff;
        string path = Write(bytes, extension);
        DateTime modified = File.GetLastWriteTimeUtc(path);

        MediaMetadataResult result = await reader.ReadAsync(path);

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Equal(new CaptureTimestamp(new DateTime(2024, 2, 29, 23, 59, 58), TimeSpan.FromHours(9), CaptureDateSource.ExifOriginal), result.Timestamp);
        Assert.Equal(DateTimeKind.Unspecified, result.Timestamp!.RecordedDateTime.Kind);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(path));
        using FileStream exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(bytes.Length, exclusive.Length);
    }

    [Theory]
    [InlineData("+14:00", 840)]
    [InlineData("-12:00", -720)]
    [InlineData("+05:45", 345)]
    [InlineData("-03:30", -210)]
    [InlineData("+00:00", 0)]
    public async Task PreservesOffsetsWithoutChangingDate(string offset, int expectedMinutes)
    {
        string path = Write(SyntheticExifFixture.Tiff(original: "2026:01:01 00:30:00", offset: offset));

        MediaMetadataResult result = await reader.ReadAsync(path);

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), result.Timestamp!.UtcOffset);
        Assert.Equal("2026-01-01_00-30-00", FolderLayoutFormatter.Format(result.Timestamp.RecordedDateTime, FolderLayout.DateTime));
    }

    [Fact]
    public async Task MissingOffsetRemainsUnknown()
    {
        MediaMetadataResult result = await reader.ReadAsync(Write(SyntheticExifFixture.Tiff(offset: null)));

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Null(result.Timestamp!.UtcOffset);
        Assert.Contains("Timezone unknown", result.Message);
    }

    [Theory]
    [InlineData("+14:01")]
    [InlineData("+15:00")]
    [InlineData("+09:60")]
    [InlineData("09:00")]
    [InlineData("+9:00")]
    [InlineData("+AA:00")]
    [InlineData("+ 1:00")]
    [InlineData("")]
    public async Task RejectsInvalidOffsets(string offset)
    {
        MediaMetadataResult result = await reader.ReadAsync(Write(SyntheticExifFixture.Tiff(offset: offset)));

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
        Assert.Null(result.Timestamp);
        Assert.Contains("timezone offset is invalid", result.Message);
    }

    [Theory]
    [InlineData("2025:02:29 12:00:00")]
    [InlineData("0000:00:00 00:00:00")]
    [InlineData("2026:12:04 24:00:00")]
    [InlineData("2026-12-04 12:00:00")]
    [InlineData("")]
    public async Task InvalidOriginalDoesNotFallBackToDigitized(string original)
    {
        MediaMetadataResult result = await reader.ReadAsync(Write(SyntheticExifFixture.Tiff(original: original, digitized: "2026:12:04 12:00:00")));

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
        Assert.Null(result.Timestamp);
        Assert.Contains("lower-priority", result.Message);
    }

    [Fact]
    public async Task OriginalTakesPriorityOverDigitized()
    {
        MediaMetadataResult result = await reader.ReadAsync(Write(SyntheticExifFixture.Tiff(digitized: "2026:12:04 12:00:00", digitizedOffset: "-03:00")));

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Equal(CaptureDateSource.ExifOriginal, result.Timestamp!.Source);
        Assert.Equal(new DateTime(2024, 2, 29, 23, 59, 58), result.Timestamp.RecordedDateTime);
        Assert.Equal(TimeSpan.FromHours(9), result.Timestamp.UtcOffset);
    }

    [Fact]
    public async Task DigitizedFallbackUsesItsOwnOffsetAndDisclosesSource()
    {
        MediaMetadataResult result = await reader.ReadAsync(Write(SyntheticExifFixture.Tiff(original: null, offset: "+09:00", digitized: "2026:12:04 12:00:00", digitizedOffset: "-03:30")));

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Equal(new CaptureTimestamp(new DateTime(2026, 12, 4, 12, 0, 0), TimeSpan.FromMinutes(-210), CaptureDateSource.ExifDigitized), result.Timestamp);
        Assert.Contains("scanning or digitization", result.Message);
    }

    [Fact]
    public async Task MissingCaptureDateDoesNotUseFileTimes()
    {
        string path = Write(SyntheticExifFixture.Tiff(original: null, offset: null));
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc));

        MediaMetadataResult result = await reader.ReadAsync(path);

        Assert.Equal(MetadataReadStatus.MissingCaptureDate, result.Status);
        Assert.Null(result.Timestamp);
        Assert.Contains("File timestamps and modification dates are not used", result.Message);
    }

    [Theory]
    [InlineData("2024:02:29 23:59:58", MetadataReadStatus.Success)]
    [InlineData("2026:12:04 12:00:00", MetadataReadStatus.InvalidMetadata)]
    public async Task RepeatedExifBlocksMustAgree(string secondDate, MetadataReadStatus expected)
    {
        byte[] bytes = SyntheticExifFixture.Jpeg(SyntheticExifFixture.Tiff(), SyntheticExifFixture.Tiff(original: secondDate));

        MediaMetadataResult result = await reader.ReadAsync(Write(bytes, ".jpg"));

        Assert.Equal(expected, result.Status);
        if (expected == MetadataReadStatus.InvalidMetadata)
        {
            Assert.Null(result.Timestamp);
            Assert.Contains("Conflicting", result.Message);
        }
        else
        {
            Assert.Equal(new DateTime(2024, 2, 29, 23, 59, 58), result.Timestamp!.RecordedDateTime);
        }
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    public async Task ParsesDatesIndependentlyOfCulture(string culture)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            MediaMetadataResult result = await reader.ReadAsync(Write(SyntheticExifFixture.Tiff()));

            Assert.Equal(MetadataReadStatus.Success, result.Status);
            Assert.Equal(new DateTime(2024, 2, 29, 23, 59, 58), result.Timestamp!.RecordedDateTime);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(".mp4")]
    [InlineData(".mov")]
    [InlineData(".heic")]
    [InlineData(".txt")]
    public async Task UnsupportedFormatsAreExplicit(string extension)
    {
        MediaMetadataResult result = await reader.ReadAsync(Write(SyntheticExifFixture.Tiff(), extension));

        Assert.Equal(MetadataReadStatus.UnsupportedFormat, result.Status);
        Assert.Null(result.Timestamp);
    }

    [Theory]
    [InlineData(".jpg")]
    [InlineData(".tiff")]
    public async Task CorruptFilesAreNotTreatedAsMissingDates(string extension)
    {
        MediaMetadataResult result = await reader.ReadAsync(Write([1, 2, 3, 4], extension));

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
        Assert.Null(result.Timestamp);
    }

    [Fact]
    public async Task TruncatedExifProducesAnError()
    {
        byte[] bytes = SyntheticExifFixture.Tiff();

        MediaMetadataResult result = await reader.ReadAsync(Write(bytes[..^10]));

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
        Assert.Null(result.Timestamp);
    }

    [Fact]
    public async Task MissingAndLockedFilesAreReported()
    {
        MediaMetadataResult missing = await reader.ReadAsync(Path.Combine(directory, "missing.jpg"));
        string path = Write(SyntheticExifFixture.Tiff());
        using FileStream locked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        MediaMetadataResult unavailable = await reader.ReadAsync(path);

        Assert.Equal(MetadataReadStatus.FileUnavailable, missing.Status);
        Assert.Equal(MetadataReadStatus.FileUnavailable, unavailable.Status);
        Assert.Null(missing.Timestamp);
        Assert.Null(unavailable.Timestamp);
    }

    [Fact]
    public async Task PreCancelledReadDoesNotOpenAFile()
    {
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(Path.Combine(directory, "missing.jpg"), cancellation.Token));
        Assert.Empty(sink.Events);
    }

    [Fact]
    public async Task LogsOutcomesWithoutPathsOrCapturedMetadata()
    {
        string path = Write(SyntheticExifFixture.Tiff());
        await reader.ReadAsync(path);
        await reader.ReadAsync(Path.Combine(directory, "private-missing.jpg"));

        Assert.Collection(sink.Events,
            item => Assert.Equal(LogEventLevel.Information, item.Level),
            item => Assert.Equal(LogEventLevel.Warning, item.Level));
        Assert.All(sink.Events, item =>
        {
            Assert.Null(item.Exception);
            Assert.DoesNotContain(directory, item.RenderMessage());
            Assert.DoesNotContain("2024", item.RenderMessage());
            Assert.DoesNotContain("private-missing", item.RenderMessage());
            Assert.True(item.Properties.ContainsKey("Status"));
        });
    }

    private string Write(byte[] bytes, string extension = ".tiff")
    {
        string path = Path.Combine(directory, Guid.NewGuid().ToString("N") + extension);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        logger.Dispose();
        Directory.Delete(directory, recursive: true);
    }

    private sealed class RecordingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
