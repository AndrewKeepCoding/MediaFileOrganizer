using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using MediaFileOrganizer.Core;
using MediaFileOrganizer.Infrastructure;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MediaFileOrganizer.Tests;

public sealed class ContainerMetadataTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MediaFileOrganizer.Tests", Guid.NewGuid().ToString("N"));
    private readonly RecordingSink sink = new();
    private readonly Logger logger;
    private readonly MediaMetadataReader reader;

    public ContainerMetadataTests()
    {
        Directory.CreateDirectory(root);
        logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        reader = new(logger);
    }

    [Theory]
    [InlineData("2026-01-01T00:30:25+14:00", 840)]
    [InlineData("2026-01-01T00:30:25-12:00", -720)]
    [InlineData("2026-01-01T00:30:25+0545", 345)]
    [InlineData("2026-01-01T00:30:25Z", 0)]
    [InlineData("2026-01-01 00:30:25-0330", -210)]
    [InlineData("2026-01-01T00:30:25", null)]
    public async Task VideoPreservesWallClockAndExplicitOffset(string value, int? offsetMinutes)
    {
        MediaMetadataResult result = await Read(SyntheticIsoFixture.Movie(value, seconds: 1), ".MP4");

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 30, 25), result.Timestamp!.RecordedDateTime);
        Assert.Equal(DateTimeKind.Unspecified, result.Timestamp.RecordedDateTime.Kind);
        Assert.Equal(offsetMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : (TimeSpan?)null, result.Timestamp.UtcOffset);
        Assert.Equal(CaptureDateSource.QuickTimeCreationDate, result.Timestamp.Source);
        Assert.Equal("2026-01-01_00-30-25", FolderLayoutFormatter.Format(result.Timestamp.RecordedDateTime, FolderLayout.DateTime));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public async Task ReadsBothMetaVariantsAndUserDataNesting(bool quickTime, bool userData, bool extended)
    {
        MediaMetadataResult result = await Read(SyntheticIsoFixture.Movie("2024-02-29T23:59:58.1234567+09:00",
            quickTimeMeta: quickTime, underUserData: userData, extended: extended), ".MOV");

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Equal(new DateTime(2024, 2, 29, 23, 59, 58).AddTicks(1234567), result.Timestamp!.RecordedDateTime);
        Assert.Equal(TimeSpan.FromHours(9), result.Timestamp.UtcOffset);
    }

    [Fact]
    public async Task KeyAndValueBoxesMayAppearInEitherOrder()
    {
        byte[] file = SyntheticIsoFixture.Box("moov", SyntheticIsoFixture.CreationMetadata("2026-01-01T00:30:25Z", reverseOrder: true));

        MediaMetadataResult result = await Read(file, ".mov");

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 30, 25), result.Timestamp!.RecordedDateTime);
    }

    [Theory]
    [InlineData((byte)0, 1UL, "1904-01-01_00-00-01")]
    [InlineData((byte)0, 4294967295UL, "2040-02-06_06-28-15")]
    [InlineData((byte)1, 4294967296UL, "2040-02-06_06-28-16")]
    public async Task MovieHeaderUsesVersionedEpochAndDisclosesUtcFallback(byte version, ulong seconds, string expected)
    {
        MediaMetadataResult result = await Read(SyntheticIsoFixture.Movie(seconds: seconds, version: version), ".mp4");

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Equal(CaptureDateSource.QuickTimeMovieHeader, result.Timestamp!.Source);
        Assert.Equal(TimeSpan.Zero, result.Timestamp.UtcOffset);
        Assert.Equal(expected, FolderLayoutFormatter.Format(result.Timestamp.RecordedDateTime, FolderLayout.DateTime));
        Assert.Contains("UTC", result.Message);
        Assert.Contains("encoding date", result.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0UL)]
    public async Task AbsentOrZeroMovieDatesDoNotUseFileDates(ulong? seconds)
    {
        MediaMetadataResult result = await Read(SyntheticIsoFixture.Movie(seconds: seconds), ".mp4");

        Assert.Equal(MetadataReadStatus.MissingCaptureDate, result.Status);
        Assert.Null(result.Timestamp);
        Assert.Contains("file modification dates are not used", result.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("2025-02-29T12:00:00+09:00")]
    [InlineData("2026-01-01T24:00:00Z")]
    [InlineData("2026-01-01T00:00:00+14:01")]
    [InlineData("2026-01-01T00:00:00+24:00")]
    [InlineData("2026-01-01T00:00:00+09:60")]
    [InlineData("12/04/2026")]
    [InlineData("2026-01-01")]
    [InlineData("2026-01-01T00:00:00+090")]
    [InlineData("2026-01-01T00:00:00.Z")]
    public async Task InvalidPreferredVideoDateNeverFallsBackToMovieHeader(string value)
    {
        MediaMetadataResult result = await Read(SyntheticIsoFixture.Movie(value, seconds: 1), ".mov");

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
        Assert.Null(result.Timestamp);
        Assert.Contains("No fallback date", result.Message);
    }

    [Theory]
    [InlineData("2026-01-01T00:00:00+09:00", MetadataReadStatus.Success)]
    [InlineData("2025-12-31T15:00:00Z", MetadataReadStatus.InvalidMetadata)]
    [InlineData("2026-01-01T00:00:00", MetadataReadStatus.InvalidMetadata)]
    public async Task SamePriorityVideoDatesMustAgreeIncludingWallClockAndOffset(string second, MetadataReadStatus expected)
    {
        byte[] file = SyntheticIsoFixture.Box("moov",
            SyntheticIsoFixture.CreationMetadata("2026-01-01T00:00:00+09:00"),
            SyntheticIsoFixture.Box("udta", SyntheticIsoFixture.CreationMetadata(second)));

        MediaMetadataResult result = await Read(file, ".mp4");

        Assert.Equal(expected, result.Status);
        if (expected == MetadataReadStatus.Success) Assert.Equal(TimeSpan.FromHours(9), result.Timestamp!.UtcOffset);
        else Assert.Null(result.Timestamp);
    }

    [Fact]
    public async Task UnsupportedDateEncodingAndHeaderVersionsAreExplicitErrors()
    {
        byte[][] files =
        [
            SyntheticIsoFixture.Box("moov", SyntheticIsoFixture.CreationMetadata("2026-01-01T00:00:00Z", dataType: 2)),
            SyntheticIsoFixture.Movie(seconds: 1, version: 2),
            SyntheticIsoFixture.Movie(seconds: ulong.MaxValue, version: 1)
        ];

        foreach (byte[] file in files)
        {
            MediaMetadataResult result = await Read(file, ".mp4");
            Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
            Assert.Null(result.Timestamp);
        }

    }

    [Theory]
    [InlineData("offset")]
    [InlineData("pointer-width")]
    [InlineData("item-count")]
    [InlineData("primary-version")]
    public async Task InvalidHeifStructureDoesNotEscapeAsAnException(string field)
    {
        byte[] file = SyntheticIsoFixture.Heif();
        switch (field)
        {
            case "offset":
                BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(file.AsSpan().IndexOf("mdat"u8) + 4), uint.MaxValue);
                break;
            case "pointer-width":
                file[file.AsSpan().IndexOf("iloc"u8) + 8] = 0x24;
                break;
            case "item-count":
                BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(file.AsSpan().IndexOf("iloc"u8) + 10), ushort.MaxValue);
                break;
            case "primary-version":
                file[file.AsSpan().IndexOf("pitm"u8) + 4] = 2;
                break;
        }

        MediaMetadataResult result = await Read(file, ".heic");

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
        Assert.Null(result.Timestamp);
    }

    [Fact]
    public async Task MalformedUtf8CreationDateDoesNotFallBack()
    {
        byte[] file = SyntheticIsoFixture.Movie("2026-01-01T00:30:25Z", seconds: 1);
        file[file.AsSpan().IndexOf("2026-01-01"u8)] = 0xff;

        MediaMetadataResult result = await Read(file, ".mp4");

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
        Assert.Null(result.Timestamp);
    }

    [Fact]
    public async Task DatePayloadLimitsAreEnforced()
    {
        byte[] file = SyntheticIsoFixture.Movie(new string('1', 1025), seconds: 1);

        MediaMetadataResult result = await Read(file, ".mov");

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
        Assert.Null(result.Timestamp);
    }

    [Fact]
    public async Task TruncatedMovieHeaderAndDuplicateHeadersAreRejected()
    {
        byte[][] files =
        [
            SyntheticIsoFixture.Box("moov", SyntheticIsoFixture.Box("mvhd", SyntheticIsoFixture.Full(0, SyntheticIsoFixture.U32(1)))),
            SyntheticIsoFixture.Box("moov", SyntheticIsoFixture.MovieHeader(1, 0), SyntheticIsoFixture.MovieHeader(2, 0))
        ];

        foreach (byte[] file in files)
        {
            MediaMetadataResult result = await Read(file, ".mp4");
            Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
            Assert.Null(result.Timestamp);
        }
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    public async Task VideoDateParsingDoesNotDependOnCulture(string cultureName)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            MediaMetadataResult result = await Read(SyntheticIsoFixture.Movie("2026-01-01T00:30:25+09:00"), ".mp4");
            Assert.Equal(new DateTime(2026, 1, 1, 0, 30, 25), result.Timestamp!.RecordedDateTime);
            Assert.Equal(TimeSpan.FromHours(9), result.Timestamp.UtcOffset);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    public async Task HeifReadsPrimaryImageExifFromFileOrItemDataAndMultipleExtents(bool idat, bool split, bool wideIds)
    {
        MediaMetadataResult result = await Read(SyntheticIsoFixture.Heif(idat: idat, splitExtents: split, wideIds: wideIds), ".HEIC");

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Equal(new CaptureTimestamp(new DateTime(2024, 2, 29, 23, 59, 58), TimeSpan.FromHours(9), CaptureDateSource.ExifOriginal), result.Timestamp);
        Assert.Equal(DateTimeKind.Unspecified, result.Timestamp!.RecordedDateTime.Kind);
    }

    [Theory]
    [InlineData(false, 0U)]
    [InlineData(true, 0U)]
    [InlineData(false, 6U)]
    [InlineData(true, 6U)]
    public async Task HeifHonorsTiffByteOrderAndExifOffset(bool bigEndian, uint offset)
    {
        MediaMetadataResult result = await Read(SyntheticIsoFixture.Heif(SyntheticExifFixture.Tiff(bigEndian: bigEndian), exifOffset: offset), ".heif");

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Equal(new DateTime(2024, 2, 29, 23, 59, 58), result.Timestamp!.RecordedDateTime);
    }

    [Fact]
    public async Task HeifDoesNotUseExifAssociatedWithAnotherImage()
    {
        MediaMetadataResult result = await Read(SyntheticIsoFixture.Heif(primaryAssociation: false), ".heic");

        Assert.Equal(MetadataReadStatus.MissingCaptureDate, result.Status);
        Assert.Null(result.Timestamp);
    }

    [Fact]
    public async Task HeifUsesExistingExifPriorityAndUnknownTimezonePolicies()
    {
        byte[] tiff = SyntheticExifFixture.Tiff(original: null, offset: "+09:00", digitized: "2026:12:04 12:00:00");

        MediaMetadataResult result = await Read(SyntheticIsoFixture.Heif(tiff), ".heic");

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Equal(CaptureDateSource.ExifDigitized, result.Timestamp!.Source);
        Assert.Null(result.Timestamp.UtcOffset);
        Assert.Contains("digitization", result.Message);
    }

    [Fact]
    public async Task HeifInvalidOriginalDoesNotFallBack()
    {
        byte[] tiff = SyntheticExifFixture.Tiff(original: "invalid", digitized: "2026:12:04 12:00:00");

        MediaMetadataResult result = await Read(SyntheticIsoFixture.Heif(tiff), ".heic");

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
        Assert.Null(result.Timestamp);
    }

    [Theory]
    [InlineData((ushort)1, (ushort)0)]
    [InlineData((ushort)0, (ushort)2)]
    public async Task ExternalOrItemRelativeHeifExtentsAreNotSilentlyIgnored(ushort external, ushort method)
    {
        MediaMetadataResult result = await Read(SyntheticIsoFixture.Heif(externalReference: external, constructionMethod: method), ".heic");

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
        Assert.Null(result.Timestamp);
    }

    [Theory]
    [InlineData(".heic")]
    [InlineData(".heif")]
    [InlineData(".mp4")]
    [InlineData(".mov")]
    public async Task TruncatedAndMislabeledContainersAreExplicitErrors(string extension)
    {
        byte[] valid = extension.StartsWith(".he", StringComparison.Ordinal) ? SyntheticIsoFixture.Heif() : SyntheticIsoFixture.Movie(seconds: 1);
        byte[][] files = [valid[..^1], SyntheticExifFixture.Tiff(), Array.Empty<byte>(), new byte[] { 1, 2, 3 }];
        foreach (byte[] file in files)
        {
            MediaMetadataResult result = await Read(file, extension);
            Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
            Assert.Null(result.Timestamp);
        }
    }

    [Theory]
    [InlineData(2U)]
    [InlineData(7U)]
    [InlineData(uint.MaxValue)]
    public async Task InvalidBoxSizesAreRejected(uint size)
    {
        byte[] file = SyntheticIsoFixture.Join(SyntheticIsoFixture.U32(size), "moov"u8.ToArray());

        MediaMetadataResult result = await Read(file, ".mp4");

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
        Assert.Null(result.Timestamp);
    }

    [Fact]
    public async Task ExtendedSizeOverflowIsRejectedWithoutAllocation()
    {
        byte[] file = SyntheticIsoFixture.Join(SyntheticIsoFixture.U32(1), "moov"u8.ToArray(), SyntheticIsoFixture.U64(ulong.MaxValue));

        MediaMetadataResult result = await Read(file, ".mov");

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
    }

    [Fact]
    public async Task ToEndMediaDataIsSkippedWithoutTreatingPixelsAsMetadata()
    {
        byte[] movie = SyntheticIsoFixture.Box("moov", SyntheticIsoFixture.MovieHeader(1, 0));
        byte[] file = SyntheticIsoFixture.Join(movie, SyntheticIsoFixture.U32(0), "mdat"u8.ToArray(), new byte[64]);

        MediaMetadataResult result = await Read(file, ".mp4");

        Assert.Equal(MetadataReadStatus.Success, result.Status);
        Assert.Equal(new DateTime(1904, 1, 1, 0, 0, 1), result.Timestamp!.RecordedDateTime);
    }

    [Fact]
    public async Task ExcessiveKeysAndBoxesAreRejected()
    {
        byte[] keys = SyntheticIsoFixture.Box("keys", SyntheticIsoFixture.Full(0, SyntheticIsoFixture.U32(uint.MaxValue)));
        byte[] excessiveKeys = SyntheticIsoFixture.Box("moov", SyntheticIsoFixture.Box("meta", SyntheticIsoFixture.Full(0, keys)));
        byte[] excessiveBoxes = SyntheticIsoFixture.Join(Enumerable.Repeat(SyntheticIsoFixture.Box("free"), 10001).ToArray());

        Assert.Equal(MetadataReadStatus.InvalidMetadata, (await Read(excessiveKeys, ".mp4")).Status);
        Assert.Equal(MetadataReadStatus.InvalidMetadata, (await Read(excessiveBoxes, ".mp4")).Status);
    }

    [Fact]
    public async Task OutOfRangeHeifExtentIsRejected()
    {
        byte[] file = SyntheticIsoFixture.Heif();
        int typeOffset = file.AsSpan().IndexOf("iloc"u8);
        Assert.True(typeOffset > 0);
        // iloc v0: full header, sizes, count, item id, reference index, extent count, then offset.
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(typeOffset + 18), uint.MaxValue);

        MediaMetadataResult result = await Read(file, ".heic");

        Assert.Equal(MetadataReadStatus.InvalidMetadata, result.Status);
        Assert.Null(result.Timestamp);
    }

    [Theory]
    [InlineData(".heic")]
    [InlineData(".mov")]
    public async Task ReadsAreReadOnlyReleaseHandlesAndRespectCancellation(string extension)
    {
        byte[] bytes = extension == ".heic" ? SyntheticIsoFixture.Heif() : SyntheticIsoFixture.Movie(seconds: 1);
        string path = Write(bytes, extension);
        DateTime modified = File.GetLastWriteTimeUtc(path);

        Assert.Equal(MetadataReadStatus.Success, (await reader.ReadAsync(path)).Status);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(path));
        using (FileStream exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(MetadataReadStatus.FileUnavailable, (await reader.ReadAsync(path)).Status);
        }

        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(path, cancellation.Token));
    }

    [Theory]
    [InlineData(".heic")]
    [InlineData(".heif")]
    [InlineData(".mp4")]
    [InlineData(".mov")]
    public async Task NewFormatsFlowThroughPreviewAndVerifiedCopy(string extension)
    {
        string source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        byte[] bytes = extension.StartsWith(".he", StringComparison.Ordinal)
            ? SyntheticIsoFixture.Heif()
            : SyntheticIsoFixture.Movie("2024-02-29T23:59:58-12:00");
        string path = Path.Combine(source, "capture" + extension);
        File.WriteAllBytes(path, bytes);
        MediaOrganizer organizer = new(reader, logger);
        string destination = Path.Combine(root, "destination");

        OrganizationPlan plan = await organizer.PreviewAsync(new(source, destination, FolderLayout.YearMonthDay));
        TransferReport report = await organizer.CopyAsync(plan);

        Assert.Equal(1, plan.ReadyCount);
        Assert.Equal(1, report.CopiedCount);
        Assert.Equal(Path.Combine(destination, "2024", "02", "29", "capture" + extension), Assert.Single(report.Items).DestinationPath);
        Assert.Equal(bytes, File.ReadAllBytes(report.Items[0].DestinationPath!));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ContainerFailuresLogStatusButNotPrivateMetadataOrPaths()
    {
        await Read(SyntheticIsoFixture.Movie("private-invalid-capture-value"), ".mov");
        await Read(SyntheticIsoFixture.Heif(), ".heic");

        Assert.Contains(sink.Events, entry => entry.Level == LogEventLevel.Warning);
        Assert.Contains(sink.Events, entry => entry.Level == LogEventLevel.Information);
        Assert.All(sink.Events, entry =>
        {
            Assert.DoesNotContain(root, entry.RenderMessage());
            Assert.DoesNotContain("private-invalid", entry.RenderMessage());
            Assert.DoesNotContain("2024", entry.RenderMessage());
            Assert.Null(entry.Exception);
        });
    }

    private Task<MediaMetadataResult> Read(byte[] bytes, string extension) => reader.ReadAsync(Write(bytes, extension));

    private string Write(byte[] bytes, string extension)
    {
        string path = Path.Combine(root, Guid.NewGuid().ToString("N") + extension);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        logger.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private sealed class RecordingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
