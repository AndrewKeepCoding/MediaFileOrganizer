using System.Diagnostics;
using System.Security.Cryptography;
using MediaFileOrganizer.Core;
using MediaFileOrganizer.Infrastructure;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MediaFileOrganizer.Tests;

public sealed class MediaOrganizerTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MediaFileOrganizer.Tests", Guid.NewGuid().ToString("N"));
    private readonly List<string> junctions = [];
    private readonly RecordingSink sink = new();
    private readonly Logger logger;
    private readonly MediaOrganizer organizer;
    private string Source => Path.Combine(root, "source");
    private string Destination => Path.Combine(root, "destination");
    private OrganizationOptions Options => new(Source, Destination, FolderLayout.YearMonthDay);

    public MediaOrganizerTests()
    {
        Directory.CreateDirectory(Source);
        logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        organizer = new(new MediaMetadataReader(logger), logger);
    }

    [Theory]
    [InlineData(FolderLayout.Year, "2024")]
    [InlineData(FolderLayout.YearMonth, @"2024\02")]
    [InlineData(FolderLayout.YearMonthDay, @"2024\02\29")]
    [InlineData(FolderLayout.Date, "2024-02-29")]
    [InlineData(FolderLayout.DateTime, "2024-02-29_23-59-58")]
    public async Task PreviewIsReadOnlyAndPreservesFilenames(FolderLayout layout, string folder)
    {
        string source = WritePhoto(Path.Combine(Source, "nested", "My Photo.TIFF"));
        byte[] before = File.ReadAllBytes(source);

        OrganizationPlan plan = await organizer.PreviewAsync(Options with { Layout = layout });

        OrganizationPlanItem item = Assert.Single(plan.Items);
        Assert.Equal(PlanItemStatus.Ready, item.Status);
        Assert.Equal(source, item.SourcePath);
        Assert.Equal(Path.Combine(Destination, folder, "My Photo.TIFF"), item.DestinationPath);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(before)), item.Sha256);
        Assert.Equal(before, File.ReadAllBytes(source));
        Assert.False(Directory.Exists(Destination));
        Assert.Equal(1, plan.ReadyCount);
    }

    [Fact]
    public async Task DestinationSubtreeIsExcludedButSimilarlyNamedSiblingIsScanned()
    {
        string destination = Path.Combine(Source, "organized");
        WritePhoto(Path.Combine(destination, "old.tif"));
        string included = WritePhoto(Path.Combine(Source, "organized-other", "new.tif"));

        OrganizationPlan plan = await organizer.PreviewAsync(Options with { DestinationFolder = destination });

        Assert.Equal(included, Assert.Single(plan.Items).SourcePath);
    }

    [Theory]
    [InlineData("same")]
    [InlineData("ancestor")]
    [InlineData("relative")]
    [InlineData("file")]
    [InlineData("missing-source")]
    [InlineData("layout")]
    [InlineData("policy")]
    [InlineData("trailing-space")]
    public async Task InvalidFolderSelectionsAreRejected(string scenario)
    {
        OrganizationOptions options = scenario switch
        {
            "same" => Options with { DestinationFolder = Source + Path.DirectorySeparatorChar },
            "ancestor" => Options with { DestinationFolder = root },
            "relative" => Options with { SourceFolder = "relative" },
            "file" => Options with { DestinationFolder = WritePhoto(Path.Combine(root, "file.tif")) },
            "missing-source" => Options with { SourceFolder = Path.Combine(root, "missing") },
            "layout" => Options with { Layout = (FolderLayout)999 },
            "policy" => Options with { ConflictPolicy = (ConflictPolicy)999 },
            "trailing-space" => Options with { DestinationFolder = Destination + " " },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };

        OrganizationException exception = await Assert.ThrowsAsync<OrganizationException>(() => organizer.PreviewAsync(options));

        Assert.NotEmpty(exception.Message);
        Assert.False(Directory.Exists(Destination));
    }

    [Fact]
    public async Task MissingDatesUnsupportedAndCorruptFilesHaveDistinctPreviewOutcomes()
    {
        Write(Path.Combine(Source, "missing.tif"), SyntheticExifFixture.Tiff(original: null, offset: null));
        Write(Path.Combine(Source, "corrupt.jpg"), [1, 2, 3]);
        Write(Path.Combine(Source, "video.avi"), [1, 2, 3]);

        OrganizationPlan plan = await organizer.PreviewAsync(Options);

        Assert.Equal(3, plan.Items.Count);
        Assert.Equal(0, plan.ReadyCount);
        Assert.Equal(PlanItemStatus.Error, plan.Items.Single(item => item.SourcePath.EndsWith("corrupt.jpg")).Status);
        Assert.Equal(PlanItemStatus.Skipped, plan.Items.Single(item => item.SourcePath.EndsWith("missing.tif")).Status);
        Assert.Contains("not used", plan.Items.Single(item => item.SourcePath.EndsWith("missing.tif")).Message);
        Assert.Equal(PlanItemStatus.Skipped, plan.Items.Single(item => item.SourcePath.EndsWith("video.avi")).Status);
        Assert.All(plan.Items, item => Assert.Null(item.DestinationPath));
    }

    [Fact]
    public async Task DuplicateDestinationsExcludeAllSourcesIncludingCaseOnlyDifferences()
    {
        WritePhoto(Path.Combine(Source, "a", "photo.tif"));
        WritePhoto(Path.Combine(Source, "b", "PHOTO.TIF"));

        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        TransferReport report = await organizer.CopyAsync(plan);

        Assert.Equal(2, plan.Items.Count);
        Assert.All(plan.Items, item => Assert.Equal(PlanItemStatus.Conflict, item.Status));
        Assert.Equal(0, plan.ReadyCount);
        Assert.Equal(2, report.SkippedCount);
        Assert.False(Directory.Exists(Destination));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingFileOrDirectoryIsAConflict(bool isDirectory)
    {
        WritePhoto(Path.Combine(Source, "photo.tif"));
        string target = Path.Combine(Destination, "2024", "02", "29", "photo.tif");
        if (isDirectory) Directory.CreateDirectory(target);
        else Write(target, [10, 20, 30]);

        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        TransferReport report = await organizer.CopyAsync(plan);

        Assert.Equal(PlanItemStatus.Conflict, Assert.Single(plan.Items).Status);
        Assert.Equal(1, report.SkippedCount);
        Assert.Equal(0, report.CopiedCount);
        if (isDirectory) Assert.True(Directory.Exists(target));
        else Assert.Equal(new byte[] { 10, 20, 30 }, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task CopyVerifiesBytesRetainsOriginalsAndCannotBeReplayed()
    {
        string source = WritePhoto(Path.Combine(Source, "photo.tif"));
        byte[] bytes = File.ReadAllBytes(source);
        OrganizationPlan plan = await organizer.PreviewAsync(Options);

        TransferReport report = await organizer.CopyAsync(plan);

        TransferItemResult result = Assert.Single(report.Items);
        Assert.Equal(TransferItemStatus.Copied, result.Status);
        Assert.Equal(1, report.CopiedCount);
        Assert.Equal(bytes, File.ReadAllBytes(result.DestinationPath!));
        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.Empty(Directory.GetFiles(Destination, ".mfo-*.tmp", SearchOption.AllDirectories));
        TransferReport repeated = await organizer.CopyAsync(plan);
        Assert.Equal(1, repeated.FailedCount);
        Assert.Equal(0, repeated.CopiedCount);
        Assert.Equal(bytes, File.ReadAllBytes(result.DestinationPath!));
    }

    [Fact]
    public async Task ChangedSourceIsRejectedEvenWithSameLengthAndModificationTime()
    {
        string source = WritePhoto(Path.Combine(Source, "photo.tif"));
        DateTime modified = File.GetLastWriteTimeUtc(source);
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        byte[] changed = File.ReadAllBytes(source);
        changed[^2] ^= 1;
        File.WriteAllBytes(source, changed);
        File.SetLastWriteTimeUtc(source, modified);

        TransferReport report = await organizer.CopyAsync(plan);

        Assert.Equal(1, report.FailedCount);
        Assert.Contains("source changed", Assert.Single(report.Items).Message);
        Assert.False(Directory.Exists(Destination));
        Assert.Equal(changed, File.ReadAllBytes(source));
    }

    [Fact]
    public async Task FileAppearingAfterPreviewIsNeverOverwritten()
    {
        WritePhoto(Path.Combine(Source, "photo.tif"));
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        string destination = Assert.Single(plan.Items).DestinationPath!;
        Write(destination, [42]);

        TransferReport report = await organizer.CopyAsync(plan);

        Assert.Equal(1, report.FailedCount);
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(destination));
    }

    [Fact]
    public async Task IndividualFailureDoesNotPreventOtherReadyFilesCopying()
    {
        string removed = WritePhoto(Path.Combine(Source, "a.tif"));
        string retained = WritePhoto(Path.Combine(Source, "b.tif"));
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        File.Delete(removed);

        TransferReport report = await organizer.CopyAsync(plan);

        Assert.Equal(1, report.FailedCount);
        Assert.Equal(1, report.CopiedCount);
        Assert.Equal(TransferItemStatus.Failed, report.Items.Single(item => item.SourcePath == removed).Status);
        Assert.Equal(TransferItemStatus.Copied, report.Items.Single(item => item.SourcePath == retained).Status);
        Assert.True(File.Exists(retained));
    }

    [Fact]
    public async Task DestinationParentFileProducesExplicitFailureWithoutChangingIt()
    {
        WritePhoto(Path.Combine(Source, "photo.tif"));
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        Write(Path.Combine(Destination, "2024"), [7]);

        TransferReport report = await organizer.CopyAsync(plan);

        Assert.Equal(1, report.FailedCount);
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(Path.Combine(Destination, "2024")));
        Assert.Equal(0, report.CopiedCount);
    }

    [Fact]
    public async Task PreviewCancellationDoesNotCreateDestinationOrReturnPartialPlan()
    {
        WritePhoto(Path.Combine(Source, "a.tif"));
        WritePhoto(Path.Combine(Source, "b.tif"));
        using CancellationTokenSource cancellation = new();
        InlineProgress progress = new(_ => cancellation.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => organizer.PreviewAsync(Options, progress, cancellation.Token));

        Assert.False(Directory.Exists(Destination));
        Assert.Equal(2, Directory.GetFiles(Source).Length);
    }

    [Fact]
    public async Task CopyCancellationKeepsCompletedCopiesAndReportsAllRemainingItems()
    {
        WritePhoto(Path.Combine(Source, "a.tif"));
        WritePhoto(Path.Combine(Source, "b.tif"));
        WritePhoto(Path.Combine(Source, "c.tif"));
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        using CancellationTokenSource cancellation = new();

        TransferReport report = await organizer.CopyAsync(plan, new InlineProgress(_ => cancellation.Cancel()), cancellation.Token);

        Assert.Equal(1, report.CopiedCount);
        Assert.Equal(2, report.CancelledCount);
        Assert.Equal(0, report.FailedCount);
        Assert.Equal(3, report.Items.Count);
        Assert.Equal(3, Directory.GetFiles(Source).Length);
        Assert.Single(Directory.GetFiles(Destination, "*.tif", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(Destination, ".mfo-*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task PreCancelledCopyReturnsCancellationResultsWithoutWriting()
    {
        WritePhoto(Path.Combine(Source, "photo.tif"));
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        TransferReport report = await organizer.CopyAsync(plan, cancellationToken: cancellation.Token);

        Assert.Equal(1, report.CancelledCount);
        Assert.False(Directory.Exists(Destination));
    }

    [Theory]
    [InlineData("source")]
    [InlineData("destination")]
    [InlineData("fingerprint")]
    public async Task TamperedPlansCannotCopyOutsidePreviewRules(string field)
    {
        WritePhoto(Path.Combine(Source, "photo.tif"));
        string outside = WritePhoto(Path.Combine(root, "outside.tif"));
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        OrganizationPlanItem item = Assert.Single(plan.Items);
        item = field switch
        {
            "source" => item with { SourcePath = outside },
            "destination" => item with { DestinationPath = Path.Combine(root, "escaped.tif") },
            "fingerprint" => item with { Sha256 = null },
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };

        TransferReport report = await organizer.CopyAsync(plan with { Items = new[] { item } });

        Assert.Equal(1, report.FailedCount);
        Assert.False(File.Exists(Path.Combine(root, "escaped.tif")));
        Assert.False(Directory.Exists(Destination));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public async Task JunctionsAreSkippedWithoutRecursingIntoTargets()
    {
        string external = Path.Combine(root, "external");
        WritePhoto(Path.Combine(external, "external.tif"));
        string link = Path.Combine(Source, "linked");
        CreateJunction(link, external);

        OrganizationPlan plan = await organizer.PreviewAsync(Options);

        OrganizationPlanItem item = Assert.Single(plan.Items);
        Assert.Equal(link, item.SourcePath);
        Assert.Equal(PlanItemStatus.Skipped, item.Status);
        Assert.Equal(0, plan.ReadyCount);
    }

    [Fact]
    public async Task DestinationJunctionIntroducedAfterPreviewIsRejected()
    {
        WritePhoto(Path.Combine(Source, "photo.tif"));
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        string external = Path.Combine(root, "external");
        Directory.CreateDirectory(external);
        CreateJunction(Destination, external);

        TransferReport report = await organizer.CopyAsync(plan);

        Assert.Equal(1, report.FailedCount);
        Assert.Empty(Directory.GetFileSystemEntries(external));
        Assert.Contains("reparse", Assert.Single(report.Items).Message);
    }

    [Fact]
    public async Task LogsCountsAndStatusesWithoutPrivatePathsOrCaptureDates()
    {
        WritePhoto(Path.Combine(Source, "private-photo.tif"));
        Write(Path.Combine(Source, "private-video.mov"), [1]);
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        await organizer.CopyAsync(plan);

        Assert.Contains(sink.Events, entry => entry.Properties.ContainsKey("CopiedCount"));
        Assert.All(sink.Events, entry =>
        {
            Assert.DoesNotContain(root, entry.RenderMessage());
            Assert.DoesNotContain("private-", entry.RenderMessage());
            Assert.DoesNotContain("2024", entry.RenderMessage());
            Assert.Null(entry.Exception);
        });
    }

    private void CreateJunction(string path, string target)
    {
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("ComSpec")!)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Arguments = $"/d /c mklink /J \"{path}\" \"{target}\""
        };
        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, output);
        junctions.Add(path);
    }

    private static string WritePhoto(string path) => Write(path, SyntheticExifFixture.Tiff());

    private static string Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        logger.Dispose();
        foreach (string junction in junctions) Directory.Delete(junction);
        Directory.Delete(root, recursive: true);
    }

    private sealed class InlineProgress(Action<OrganizationProgress> action) : IProgress<OrganizationProgress>
    {
        public void Report(OrganizationProgress value) => action(value);
    }

    private sealed class RecordingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
