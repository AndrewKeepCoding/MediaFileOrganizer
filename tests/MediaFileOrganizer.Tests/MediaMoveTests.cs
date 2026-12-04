using MediaFileOrganizer.Core;
using MediaFileOrganizer.Infrastructure;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MediaFileOrganizer.Tests;

public sealed class MediaMoveTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MediaFileOrganizer.Tests", Guid.NewGuid().ToString("N"));
    private readonly RecordingSink sink = new();
    private readonly Logger logger;
    private readonly MediaOrganizer organizer;
    private string Source => Path.Combine(root, "source");
    private string Destination => Path.Combine(root, "destination");
    private OrganizationOptions Options => new(Source, Destination, FolderLayout.YearMonthDay);

    public MediaMoveTests()
    {
        Directory.CreateDirectory(Source);
        logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();
        organizer = new(new MediaMetadataReader(logger), logger);
    }

    [Theory]
    [InlineData(".jpg")]
    [InlineData(".tif")]
    [InlineData(".heic")]
    [InlineData(".mp4")]
    [InlineData(".mov")]
    public async Task MoveVerifiesContentAndRemovesOnlyReadySources(string extension)
    {
        byte[] bytes = extension switch
        {
            ".jpg" => SyntheticExifFixture.Jpeg(SyntheticExifFixture.Tiff()),
            ".tif" => SyntheticExifFixture.Tiff(),
            ".heic" => SyntheticIsoFixture.Heif(),
            _ => SyntheticIsoFixture.Movie("2024-02-29T23:59:58+09:00")
        };
        string source = Write("photo" + extension, bytes);
        string unsupported = Write("keep.txt", [4, 5, 6]);
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        bool sawPublishedDestination = false;

        TransferReport report = await organizer.MoveAsync(plan, new InlineProgress(progress =>
        {
            if (progress.Stage != TransferStage.DestinationPublished) return;
            sawPublishedDestination = true;
            Assert.True(File.Exists(source));
            string target = plan.Items.Single(item => item.Status == PlanItemStatus.Ready).DestinationPath!;
            Assert.Equal(bytes, File.ReadAllBytes(target));
        }));

        Assert.True(sawPublishedDestination);
        Assert.Equal(1, report.MovedCount);
        Assert.Equal(0, report.CopiedCount);
        Assert.Equal(0, report.SourceRetainedCount);
        Assert.Equal(0, report.FailedCount);
        Assert.Equal(1, report.SkippedCount);
        TransferItemResult moved = report.Items.Single(item => item.Status == TransferItemStatus.Moved);
        Assert.Equal(Path.Combine(Destination, "2024", "02", "29", "photo" + extension), moved.DestinationPath);
        Assert.Equal(bytes, File.ReadAllBytes(moved.DestinationPath!));
        Assert.False(File.Exists(source));
        Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(unsupported));
        Assert.True(Directory.Exists(Source));
        Assert.Empty(Directory.GetFiles(Destination, ".mfo-*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CopyStillRetainsSourcesAndNeverReportsMoves()
    {
        string source = Write("photo.tif", SyntheticExifFixture.Tiff());
        OrganizationPlan plan = await organizer.PreviewAsync(Options);

        TransferReport report = await organizer.CopyAsync(plan);

        Assert.Equal(1, report.CopiedCount);
        Assert.Equal(0, report.MovedCount);
        Assert.True(File.Exists(source));
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(Assert.Single(report.Items).DestinationPath!));
    }

    [Fact]
    public async Task SourceHandleExcludesReplacementAndWritersUntilDeletion()
    {
        string source = Write("photo.tif", SyntheticExifFixture.Tiff());
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        bool lockVerified = false;

        TransferReport report = await organizer.MoveAsync(plan, new InlineProgress(progress =>
        {
            if (progress.Stage != TransferStage.DestinationPublished) return;
            Assert.Throws<IOException>(() => File.Delete(source));
            Assert.Throws<IOException>(() => File.WriteAllBytes(source, [99]));
            Assert.Throws<IOException>(() => File.Move(source, Path.Combine(Source, "renamed.tif")));
            lockVerified = true;
        }));

        Assert.True(lockVerified);
        Assert.Equal(1, report.MovedCount);
        Assert.False(File.Exists(source));
    }

    [Fact]
    public async Task ChangedSourcesAndExistingDestinationsAreNeverRemoved()
    {
        string changed = Write("changed.tif", SyntheticExifFixture.Tiff());
        string conflict = Write("conflict.tif", SyntheticExifFixture.Tiff());
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        File.WriteAllBytes(changed, [1, 2, 3]);
        string target = plan.Items.Single(item => item.SourcePath == conflict).DestinationPath!;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, [42]);

        TransferReport report = await organizer.MoveAsync(plan);

        Assert.Equal(2, report.FailedCount);
        Assert.Equal(0, report.MovedCount);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(changed));
        Assert.Equal(SyntheticExifFixture.Tiff(), File.ReadAllBytes(conflict));
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task PreCancelledMoveDoesNotWriteOrDelete()
    {
        string source = Write("photo.tif", SyntheticExifFixture.Tiff());
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        TransferReport report = await organizer.MoveAsync(plan, cancellationToken: cancellation.Token);

        Assert.Equal(1, report.CancelledCount);
        Assert.Equal(0, report.MovedCount);
        Assert.True(File.Exists(source));
        Assert.False(Directory.Exists(Destination));
    }

    [Fact]
    public async Task CancellationAfterPublishingKeepsBothFilesAndReportsPartialMove()
    {
        string source = Write("a.tif", SyntheticExifFixture.Tiff());
        string remaining = Write("b.tif", SyntheticExifFixture.Tiff());
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        using CancellationTokenSource cancellation = new();

        TransferReport report = await organizer.MoveAsync(plan, new InlineProgress(progress =>
        {
            if (progress.Stage == TransferStage.DestinationPublished) cancellation.Cancel();
        }), cancellation.Token);

        Assert.Equal(0, report.MovedCount);
        Assert.Equal(1, report.SourceRetainedCount);
        Assert.Equal(1, report.CancelledCount);
        TransferItemResult result = report.Items.Single(item => item.SourcePath == source);
        Assert.Equal(TransferItemStatus.CopiedSourceRetained, result.Status);
        Assert.Contains("Move cancelled", result.Message);
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(result.DestinationPath!));
        Assert.True(File.Exists(remaining));
        Assert.False(File.Exists(plan.Items.Single(item => item.SourcePath == remaining).DestinationPath));
    }

    [Fact]
    public async Task CancellationAfterACompletedMoveDoesNotUndoIt()
    {
        string completed = Write("a.tif", SyntheticExifFixture.Tiff());
        string remaining = Write("b.tif", SyntheticExifFixture.Tiff());
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        using CancellationTokenSource cancellation = new();

        TransferReport report = await organizer.MoveAsync(plan, new InlineProgress(progress =>
        {
            if (progress.Stage == TransferStage.ItemCompleted) cancellation.Cancel();
        }), cancellation.Token);

        Assert.Equal(1, report.MovedCount);
        Assert.Equal(1, report.CancelledCount);
        Assert.False(File.Exists(completed));
        Assert.True(File.Exists(remaining));
        Assert.True(File.Exists(report.Items.Single(item => item.SourcePath == completed).DestinationPath));
    }

    [Fact]
    public async Task DestinationChangedAfterPublishingPreventsSourceRemoval()
    {
        string source = Write("photo.tif", SyntheticExifFixture.Tiff());
        byte[] original = File.ReadAllBytes(source);
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        string target = Assert.Single(plan.Items).DestinationPath!;

        TransferReport report = await organizer.MoveAsync(plan, new InlineProgress(progress =>
        {
            if (progress.Stage == TransferStage.DestinationPublished) File.WriteAllBytes(target, [9, 8, 7]);
        }));

        Assert.Equal(0, report.MovedCount);
        Assert.Equal(1, report.SourceRetainedCount);
        Assert.Contains("failed verification", Assert.Single(report.Items).Message);
        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.Equal(new byte[] { 9, 8, 7 }, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task DestinationRemovedAfterPublishingPreventsSourceRemoval()
    {
        string source = Write("photo.tif", SyntheticExifFixture.Tiff());
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        string target = Assert.Single(plan.Items).DestinationPath!;

        TransferReport report = await organizer.MoveAsync(plan, new InlineProgress(progress =>
        {
            if (progress.Stage == TransferStage.DestinationPublished) File.Delete(target);
        }));

        Assert.Equal(1, report.SourceRetainedCount);
        Assert.Equal(0, report.MovedCount);
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task DeletionFailureKeepsVerifiedDestinationAndOriginal()
    {
        string source = Write("photo.tif", SyntheticExifFixture.Tiff());
        OrganizationPlan plan = await organizer.PreviewAsync(Options);

        TransferReport report = await organizer.MoveAsync(plan, new InlineProgress(progress =>
        {
            if (progress.Stage == TransferStage.DestinationPublished) File.SetAttributes(source, FileAttributes.ReadOnly);
        }));

        Assert.Equal(1, report.SourceRetainedCount);
        Assert.Equal(0, report.MovedCount);
        Assert.Contains("source removal could not complete", Assert.Single(report.Items).Message);
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(report.Items[0].DestinationPath!));
        Assert.True((File.GetAttributes(source) & FileAttributes.ReadOnly) != 0);
    }

    [Fact]
    public async Task ReadOnlySourcesAreRefusedWithoutChangingTheirAttributes()
    {
        string source = Write("photo.tif", SyntheticExifFixture.Tiff());
        File.SetAttributes(source, FileAttributes.ReadOnly);
        OrganizationPlan plan = await organizer.PreviewAsync(Options);

        TransferReport report = await organizer.MoveAsync(plan);

        Assert.Equal(1, report.FailedCount);
        Assert.Equal(0, report.MovedCount);
        Assert.True(File.Exists(source));
        Assert.True((File.GetAttributes(source) & FileAttributes.ReadOnly) != 0);
        Assert.False(Directory.Exists(Destination));
    }

    [Fact]
    public async Task AlternateDataStreamsAreNotDiscardedByMoving()
    {
        string source = Write("photo.tif", SyntheticExifFixture.Tiff());
        File.WriteAllText(source + ":TestMetadata", "keep this extra stream");
        OrganizationPlan plan = await organizer.PreviewAsync(Options);

        TransferReport report = await organizer.MoveAsync(plan);

        Assert.Equal(1, report.FailedCount);
        Assert.Contains("additional data streams", Assert.Single(report.Items).Message);
        Assert.True(File.Exists(source));
        Assert.Equal("keep this extra stream", File.ReadAllText(source + ":TestMetadata"));
        Assert.False(Directory.Exists(Destination));
    }

    [Fact]
    public async Task LockedSourceFailureDoesNotPreventOtherMoves()
    {
        string lockedSource = Write("a.tif", SyntheticExifFixture.Tiff());
        string movable = Write("b.tif", SyntheticExifFixture.Tiff());
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        using FileStream locked = File.Open(lockedSource, FileMode.Open, FileAccess.Read, FileShare.Read);

        TransferReport report = await organizer.MoveAsync(plan);

        Assert.Equal(1, report.FailedCount);
        Assert.Equal(1, report.MovedCount);
        Assert.True(File.Exists(lockedSource));
        Assert.False(File.Exists(movable));
    }

    [Fact]
    public async Task MoveLogsStatusesAndCountsWithoutPathsOrPrivateData()
    {
        Write("private-file.tif", SyntheticExifFixture.Tiff());
        OrganizationPlan plan = await organizer.PreviewAsync(Options);

        await organizer.MoveAsync(plan);

        Assert.Contains(sink.Events, entry => entry.Properties.TryGetValue("MovedCount", out LogEventPropertyValue? count) && count.ToString() == "1");
        Assert.All(sink.Events, entry =>
        {
            Assert.DoesNotContain(root, entry.RenderMessage());
            Assert.DoesNotContain("private-file", entry.RenderMessage());
            Assert.DoesNotContain("2024", entry.RenderMessage());
            Assert.Null(entry.Exception);
        });
    }

    private string Write(string name, byte[] bytes)
    {
        string path = Path.Combine(Source, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        logger.Dispose();
        foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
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
