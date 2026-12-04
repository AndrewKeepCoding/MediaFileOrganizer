using MediaFileOrganizer.Core;
using MediaFileOrganizer.Presentation;

namespace MediaFileOrganizer.Tests;

public class TransferHistoryViewModelTests
{
    private static readonly OrganizationPlan Plan = new(new(@"C:\source", @"C:\destination", FolderLayout.Year),
        new[] { new OrganizationPlanItem(@"C:\source\photo.tif", @"C:\destination\2024\photo.tif", PlanItemStatus.Ready, "Ready") });
    private static readonly TransferReport Report = new(new[] { new TransferItemResult(Plan.Items[0].SourcePath, Plan.Items[0].DestinationPath, TransferItemStatus.NeedsReview, "Uncertain outcome") }, "Read-only saved history.");
    private static readonly SavedTransfer Saved = new("operation.jsonl", new(1, Guid.NewGuid(), DateTimeOffset.UtcNow, true, Plan), false, Report);

    [Fact]
    public async Task ReviewingHistoryInvalidatesPreviewAndNeverInvokesTransfers()
    {
        StubOrganizer organizer = new();
        OrganizationViewModel viewModel = Create(organizer, new StubStore(), _ => Task.FromResult(true));
        await viewModel.PreviewCommand.ExecuteAsync(null);
        Assert.True(viewModel.MoveCommand.CanExecute(null));
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);
        Assert.True(viewModel.HasUnfinishedTransfers);

        viewModel.ReviewHistoryCommand.Execute(null);

        Assert.Equal(0, organizer.TransferCalls);
        Assert.Same(Report.Items, viewModel.Results);
        Assert.Contains("1 uncertain outcomes", viewModel.StatusMessage);
        Assert.Contains(Report.Warning!, viewModel.StatusMessage);
        Assert.Empty(viewModel.PreviewItems);
        Assert.False(viewModel.CopyCommand.CanExecute(null));
        Assert.False(viewModel.MoveCommand.CanExecute(null));
        Assert.True(viewModel.ExportResultsCommand.CanExecute(null));
        Assert.True(viewModel.PreviewCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExportGetsExactReportAndGatesCommandsUntilPickerCompletes(bool saved)
    {
        TaskCompletionSource<bool> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TransferReport? exported = null;
        OrganizationViewModel viewModel = Create(new(), new(), report => { exported = report; return pending.Task; });
        Assert.False(viewModel.ExportResultsCommand.CanExecute(null));
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);
        viewModel.ReviewHistoryCommand.Execute(null);

        Task export = viewModel.ExportResultsCommand.ExecuteAsync(null);
        Assert.Same(Report, exported);
        Assert.True(viewModel.IsBusy);
        Assert.False(viewModel.RefreshHistoryCommand.CanExecute(null));
        Assert.False(viewModel.ReviewHistoryCommand.CanExecute(null));
        Assert.False(viewModel.PreviewCommand.CanExecute(null));
        pending.SetResult(saved);
        await export;

        Assert.Same(Report.Items, viewModel.Results);
        Assert.Contains(saved ? "Report exported" : "Report export cancelled", viewModel.StatusMessage);
        Assert.True(viewModel.ExportResultsCommand.CanExecute(null));
        Assert.True(viewModel.IsIdle);
    }

    [Fact]
    public async Task ExportFailureIsVisibleAndResultsCanBeRetried()
    {
        OrganizationViewModel viewModel = Create(new(), new(), _ => Task.FromException<bool>(new OrganizationException("Disk unavailable.")));
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);
        viewModel.ReviewHistoryCommand.Execute(null);

        await viewModel.ExportResultsCommand.ExecuteAsync(null);

        Assert.Equal("Disk unavailable.", viewModel.StatusMessage);
        Assert.Same(Report.Items, viewModel.Results);
        Assert.True(viewModel.ExportResultsCommand.CanExecute(null));
    }

    [Fact]
    public async Task NewPreviewAndChangedSettingsClearExportableResults()
    {
        OrganizationViewModel viewModel = Create(new(), new(), _ => Task.FromResult(true));
        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);
        viewModel.ReviewHistoryCommand.Execute(null);
        await viewModel.PreviewCommand.ExecuteAsync(null);
        Assert.False(viewModel.ExportResultsCommand.CanExecute(null));

        viewModel.ReviewHistoryCommand.Execute(null);
        viewModel.SourceFolder = @"C:\different";
        Assert.Empty(viewModel.Results);
        Assert.False(viewModel.ExportResultsCommand.CanExecute(null));
    }

    [Fact]
    public async Task CancellationDiscardsHistoryEvenWhenStoreIgnoresToken()
    {
        TaskCompletionSource<IReadOnlyList<SavedTransfer>> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StubStore store = new() { Pending = pending.Task };
        OrganizationViewModel viewModel = Create(new(), store, _ => Task.FromResult(true));
        Task refresh = viewModel.RefreshHistoryCommand.ExecuteAsync(null);

        viewModel.RefreshHistoryCancelCommand.Execute(null);
        Assert.True(store.Token.IsCancellationRequested);
        pending.SetResult(new[] { Saved });
        await refresh;

        Assert.Empty(viewModel.SavedTransfers);
        Assert.False(viewModel.HasUnfinishedTransfers);
        Assert.Contains("cancelled", viewModel.HistoryMessage);
        Assert.True(viewModel.IsIdle);
    }

    [Fact]
    public async Task JournalWarningsAreShownForCurrentTransfersAndPreservedForExport()
    {
        TransferReport? exported = null;
        StubOrganizer organizer = new();
        OrganizationViewModel viewModel = Create(organizer, new(), report => { exported = report; return Task.FromResult(true); });
        await viewModel.PreviewCommand.ExecuteAsync(null);

        await viewModel.CopyCommand.ExecuteAsync(null);
        Assert.Contains(Report.Warning!, viewModel.StatusMessage);
        await viewModel.ExportResultsCommand.ExecuteAsync(null);

        Assert.Same(Report, exported);
        Assert.Equal(1, organizer.TransferCalls);
    }

    [Fact]
    public async Task HistoryFailuresAreDisplayedWithoutEnablingReview()
    {
        StubStore store = new() { Pending = Task.FromException<IReadOnlyList<SavedTransfer>>(new OrganizationException("History unavailable.")) };
        OrganizationViewModel viewModel = Create(new(), store, _ => Task.FromResult(true));

        await viewModel.RefreshHistoryCommand.ExecuteAsync(null);

        Assert.Equal("History unavailable.", viewModel.HistoryMessage);
        Assert.False(viewModel.ReviewHistoryCommand.CanExecute(null));
        Assert.True(viewModel.RefreshHistoryCommand.CanExecute(null));
    }

    private static OrganizationViewModel Create(StubOrganizer organizer, StubStore store, Func<TransferReport, Task<bool>> export) => new(organizer, _ => Task.FromResult(true), store, export)
    {
        SourceFolder = Plan.Options.SourceFolder,
        DestinationFolder = Plan.Options.DestinationFolder
    };

    private sealed class StubStore : ITransferJournalStore
    {
        public Task<IReadOnlyList<SavedTransfer>>? Pending { get; init; }
        public CancellationToken Token { get; private set; }
        public ITransferJournal Begin(OrganizationPlan plan, bool move) => throw new InvalidOperationException("Review must not start a journal.");
        public Task<IReadOnlyList<SavedTransfer>> ReadAsync(CancellationToken cancellationToken = default)
        {
            Token = cancellationToken;
            return Pending ?? Task.FromResult<IReadOnlyList<SavedTransfer>>(new[] { Saved });
        }
    }

    private sealed class StubOrganizer : IMediaOrganizer
    {
        public int TransferCalls { get; private set; }
        public Task<OrganizationPlan> PreviewAsync(OrganizationOptions options, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(Plan);
        public Task<TransferReport> CopyAsync(OrganizationPlan plan, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            TransferCalls++;
            return Task.FromResult(Report);
        }
        public Task<TransferReport> MoveAsync(OrganizationPlan plan, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException("History must not move files.");
    }
}
