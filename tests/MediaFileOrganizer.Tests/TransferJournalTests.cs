using System.Text.Json;
using System.Text.Json.Serialization;
using MediaFileOrganizer.Core;
using MediaFileOrganizer.Infrastructure;
using Serilog;

namespace MediaFileOrganizer.Tests;

public sealed class TransferJournalTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MediaFileOrganizer.Tests", Guid.NewGuid().ToString("N"));
    private readonly Serilog.Core.Logger logger = new LoggerConfiguration().CreateLogger();
    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };
    private string Source => Path.Combine(root, "source");
    private string Destination => Path.Combine(root, "destination");
    private string Journals => Path.Combine(root, "journals");
    private TransferJournalStore Store => new(Journals, logger);

    public TransferJournalTests() => Directory.CreateDirectory(Source);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedTransfersPersistActualOutcomesAndFingerprints(bool move)
    {
        OrganizationPlan plan = await PreviewAsync();
        MediaOrganizer organizer = new(new MediaMetadataReader(logger), logger, Store);

        TransferReport report = move ? await organizer.MoveAsync(plan) : await organizer.CopyAsync(plan);
        SavedTransfer saved = Assert.Single(await Store.ReadAsync());

        Assert.True(saved.Completed);
        Assert.Equal(move, saved.Header!.IsMove);
        Assert.Equal(plan.Items[0].Sha256, saved.Header.Plan.Items[0].Sha256);
        Assert.Equal(report.Items, saved.Report.Items);
        Assert.Equal(move ? TransferItemStatus.Moved : TransferItemStatus.Copied, Assert.Single(saved.Report.Items).Status);
        Assert.Contains("files have not been rechecked", saved.Report.Warning);
        Assert.Equal(!move, File.Exists(plan.Items[0].SourcePath));
        Assert.Equal(SyntheticExifFixture.Tiff(), File.ReadAllBytes(plan.Items[0].DestinationPath!));
        Assert.Null(report.Warning);
    }

    [Fact]
    public async Task JournalCreationFailurePreventsAnyMediaChanges()
    {
        OrganizationPlan plan = await PreviewAsync();
        File.WriteAllText(Journals, "not a directory");
        MediaOrganizer organizer = new(new MediaMetadataReader(logger), logger, Store);

        OrganizationException error = await Assert.ThrowsAsync<OrganizationException>(() => organizer.MoveAsync(plan));

        Assert.Contains("No media files were changed", error.Message);
        Assert.Equal(SyntheticExifFixture.Tiff(), File.ReadAllBytes(plan.Items[0].SourcePath));
        Assert.False(Directory.Exists(Destination));
    }

    [Theory]
    [InlineData(JournalStage.CopyStarting, 0, 0, 2)]
    [InlineData(JournalStage.SourceRemovalPending, 0, 1, 1)]
    [InlineData(JournalStage.ItemCompleted, 1, 0, 1)]
    [InlineData(JournalStage.OperationCompleted, 2, 0, 0)]
    public async Task JournalFailureStopsFurtherWorkWithoutLosingKnownResults(JournalStage failedStage, int moved, int retained, int failed)
    {
        OrganizationPlan plan = await PreviewAsync(twoFiles: true);
        MediaOrganizer organizer = new(new MediaMetadataReader(logger), logger, new FailingStore(Store, failedStage));

        TransferReport report = await organizer.MoveAsync(plan);

        Assert.Equal(moved, report.MovedCount);
        Assert.Equal(retained, report.SourceRetainedCount);
        Assert.Equal(failed, report.FailedCount);
        Assert.Equal("Simulated journal failure.", report.Warning);
        Assert.Equal(moved == 0, File.Exists(plan.Items[0].SourcePath));
        Assert.Equal(moved < 2, File.Exists(plan.Items[1].SourcePath));
        Assert.Equal(failedStage != JournalStage.CopyStarting, File.Exists(plan.Items[0].DestinationPath));
        SavedTransfer saved = Assert.Single(await Store.ReadAsync());
        Assert.False(saved.Completed);
        Assert.Equal(failedStage == JournalStage.OperationCompleted ? 0 : 2, saved.Report.NeedsReviewCount);
    }

    [Fact]
    public async Task InterruptionAfterPublicationLeavesUncertainHistoryAndBothFiles()
    {
        OrganizationPlan plan = await PreviewAsync();
        MediaOrganizer organizer = new(new MediaMetadataReader(logger), logger, Store);

        await Assert.ThrowsAsync<SimulatedInterruption>(() => organizer.MoveAsync(plan, new InterruptAfterPublish()));

        SavedTransfer saved = Assert.Single(await Store.ReadAsync());
        Assert.False(saved.Completed);
        TransferItemResult result = Assert.Single(saved.Report.Items);
        Assert.Equal(TransferItemStatus.NeedsReview, result.Status);
        Assert.Contains("CopyStarting", result.Message);
        Assert.Contains(".mfo-", result.Message);
        Assert.Equal(File.ReadAllBytes(result.SourcePath), File.ReadAllBytes(result.DestinationPath!));
    }

    [Fact]
    public async Task ActiveJournalIsReadableWithoutClaimingCompletionOrChangingFiles()
    {
        OrganizationPlan plan = await PreviewAsync();
        using ITransferJournal journal = Store.Begin(plan, move: true);
        string temporary = Path.Combine(root, "possible.tmp");
        journal.Append(new(JournalStage.CopyStarting, 0, temporary));
        journal.Append(new(JournalStage.SourceRemovalPending, 0));

        SavedTransfer saved = Assert.Single(await Store.ReadAsync());

        Assert.False(saved.Completed);
        Assert.Equal(1, saved.Report.NeedsReviewCount);
        Assert.Contains("SourceRemovalPending", saved.Report.Items[0].Message);
        Assert.Contains(temporary, saved.Report.Items[0].Message);
        Assert.False(Directory.Exists(Destination));
        Assert.False(File.Exists(temporary));
        Assert.Equal(SyntheticExifFixture.Tiff(), File.ReadAllBytes(plan.Items[0].SourcePath));
    }

    [Fact]
    public async Task TornTailRetainsEarlierOutcomesAndDoesNotGuessRemainingOnes()
    {
        OrganizationPlan plan = await PreviewAsync(twoFiles: true);
        TransferItemResult completed = new(plan.Items[0].SourcePath, plan.Items[0].DestinationPath, TransferItemStatus.CopiedSourceRetained, "Inspect both files.");
        using (ITransferJournal journal = Store.Begin(plan, move: true)) journal.Append(new(JournalStage.ItemCompleted, 0, Result: completed));
        string path = Assert.Single(Directory.GetFiles(Journals));
        File.AppendAllText(path, "{\"Stage\":\"SourceRemovalPending\",");
        byte[] before = File.ReadAllBytes(path);

        SavedTransfer saved = Assert.Single(await Store.ReadAsync());

        Assert.False(saved.Completed);
        Assert.Equal(completed, saved.Report.Items[0]);
        Assert.Equal(TransferItemStatus.NeedsReview, saved.Report.Items[1].Status);
        Assert.Contains("truncated", saved.Report.Warning);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.All(plan.Items, item => Assert.True(File.Exists(item.SourcePath)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"Version\":99}")]
    public async Task InvalidHeadersAreVisibleRatherThanSilentlyDiscarded(string text)
    {
        Directory.CreateDirectory(Journals);
        File.WriteAllText(Path.Combine(Journals, "bad.jsonl"), text);

        SavedTransfer saved = Assert.Single(await Store.ReadAsync());

        Assert.False(saved.Completed);
        Assert.Null(saved.Header);
        Assert.Empty(saved.Report.Items);
        Assert.Contains("Unreadable journal", saved.DisplayName);
        Assert.Contains("unsupported format", saved.Report.Warning);
    }

    [Fact]
    public async Task IncompleteResultsCannotBeMarkedCompleted()
    {
        OrganizationPlan plan = await PreviewAsync();
        using (ITransferJournal journal = Store.Begin(plan, move: false)) journal.Append(new(JournalStage.OperationCompleted));

        SavedTransfer saved = Assert.Single(await Store.ReadAsync());

        Assert.False(saved.Completed);
        Assert.Equal(1, saved.Report.NeedsReviewCount);
        Assert.Contains("Only valid records", saved.Report.Warning);
    }

    [Fact]
    public async Task UnsupportedVersionAndOversizedFilesAreReported()
    {
        OrganizationPlan plan = await PreviewAsync();
        Directory.CreateDirectory(Journals);
        TransferJournalHeader header = new(2, Guid.NewGuid(), DateTimeOffset.UtcNow, false, plan);
        File.WriteAllText(Path.Combine(Journals, "future.jsonl"), JsonSerializer.Serialize(header, JsonOptions));
        using (FileStream file = File.Create(Path.Combine(Journals, "oversized.jsonl"))) file.SetLength(64 * 1024 * 1024 + 1);

        IReadOnlyList<SavedTransfer> history = await Store.ReadAsync();

        Assert.Equal(2, history.Count);
        Assert.All(history, saved => { Assert.Null(saved.Header); Assert.False(saved.Completed); Assert.Contains("unsupported format", saved.Report.Warning); });
    }

    [Fact]
    public async Task MissingHistoryIsReadOnlyAndCancellationIsObserved()
    {
        Assert.Empty(await Store.ReadAsync());
        Assert.False(Directory.Exists(Journals));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store.ReadAsync(cancellation.Token));
    }

    private async Task<OrganizationPlan> PreviewAsync(bool twoFiles = false)
    {
        File.WriteAllBytes(Path.Combine(Source, "a.tif"), SyntheticExifFixture.Tiff());
        if (twoFiles) File.WriteAllBytes(Path.Combine(Source, "b.tif"), SyntheticExifFixture.Tiff());
        return await new MediaOrganizer(new MediaMetadataReader(logger), logger).PreviewAsync(new(Source, Destination, FolderLayout.YearMonthDay));
    }

    public void Dispose()
    {
        logger.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private sealed class FailingStore(ITransferJournalStore inner, JournalStage failedStage) : ITransferJournalStore
    {
        public ITransferJournal Begin(OrganizationPlan plan, bool move) => new FailingJournal(inner.Begin(plan, move), failedStage);
        public Task<IReadOnlyList<SavedTransfer>> ReadAsync(CancellationToken cancellationToken = default) => inner.ReadAsync(cancellationToken);
    }

    private sealed class FailingJournal(ITransferJournal inner, JournalStage failedStage) : ITransferJournal
    {
        public void Append(TransferJournalUpdate update)
        {
            if (update.Stage == failedStage) throw new OrganizationException("Simulated journal failure.");
            inner.Append(update);
        }
        public void Dispose() => inner.Dispose();
    }

    private sealed class SimulatedInterruption : Exception;
    private sealed class InterruptAfterPublish : IProgress<OrganizationProgress>
    {
        public void Report(OrganizationProgress value)
        {
            if (value.Stage == TransferStage.DestinationPublished) throw new SimulatedInterruption();
        }
    }
}
