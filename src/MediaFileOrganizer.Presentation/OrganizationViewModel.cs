using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileOrganizer.Core;

namespace MediaFileOrganizer.Presentation;

public partial class OrganizationViewModel(IMediaOrganizer organizer, Func<int, Task<bool>>? confirmMove = null,
    ITransferJournalStore? journalStore = null, Func<TransferReport, Task<bool>>? exportReport = null) : ObservableObject
{
    private int revision;
    private OrganizationPlan? plan;
    private TransferReport? currentReport;

    public static IReadOnlyList<ConflictPolicyOption> ConflictPolicies { get; } = Array.AsReadOnly<ConflictPolicyOption>(
    [
        new(ConflictPolicy.Skip, "Skip conflicts (default)"),
        new(ConflictPolicy.KeepBoth, "Keep both (numbered filenames)")
    ]);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand))]
    private string sourceFolder = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand))]
    private string destinationFolder = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand))]
    private FolderLayoutOption? selectedLayout = FolderPreviewViewModel.Layouts[2];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand))]
    private ConflictPolicyOption? selectedConflictPolicy = ConflictPolicies[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand), nameof(CopyCommand), nameof(MoveCommand), nameof(ExportResultsCommand), nameof(RefreshHistoryCommand), nameof(ReviewHistoryCommand))]
    private bool isBusy;

    [ObservableProperty]
    private IReadOnlyList<OrganizationPlanItem> previewItems = Array.Empty<OrganizationPlanItem>();

    [ObservableProperty]
    private IReadOnlyList<TransferItemResult> results = Array.Empty<TransferItemResult>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnfinishedTransfers))]
    private IReadOnlyList<SavedTransfer> savedTransfers = Array.Empty<SavedTransfer>();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReviewHistoryCommand))]
    private SavedTransfer? selectedTransfer;

    [ObservableProperty]
    private string historyMessage = "Local journals contain file paths and hashes. Recovery is read-only; it never resumes transfers or removes files.";

    [ObservableProperty]
    private string statusMessage = "Choose source and destination folders, then preview. Copy keeps originals. Moving requires explicit confirmation.";

    public bool IsIdle => !IsBusy;
    public bool HasUnfinishedTransfers => SavedTransfers.Any(item => !item.Completed);

    partial void OnSourceFolderChanged(string value) => Invalidate();
    partial void OnDestinationFolderChanged(string value) => Invalidate();
    partial void OnSelectedLayoutChanged(FolderLayoutOption? value) => Invalidate();
    partial void OnSelectedConflictPolicyChanged(ConflictPolicyOption? value) => Invalidate();

    private void Invalidate()
    {
        revision++;
        plan = null;
        PreviewItems = Array.Empty<OrganizationPlanItem>();
        Results = Array.Empty<TransferItemResult>();
        SetReport(null);
        StatusMessage = "Settings changed. Generate a new preview before copying or moving.";
        CopyCommand.NotifyCanExecuteChanged();
        MoveCommand.NotifyCanExecuteChanged();
    }

    private bool CanPreview() => IsIdle && !string.IsNullOrWhiteSpace(SourceFolder)
        && !string.IsNullOrWhiteSpace(DestinationFolder) && SelectedLayout is { } layout && Enum.IsDefined(layout.Layout)
        && SelectedConflictPolicy is { } policy && Enum.IsDefined(policy.Policy);

    private bool CanCopy() => IsIdle && plan is { ReadyCount: > 0 };
    private bool CanMove() => CanCopy() && confirmMove is not null;
    private bool CanExportResults() => IsIdle && currentReport is not null && exportReport is not null;
    private bool CanRefreshHistory() => IsIdle && journalStore is not null;
    private bool CanReviewHistory() => IsIdle && SelectedTransfer is not null;

    private void SetReport(TransferReport? report)
    {
        currentReport = report;
        ExportResultsCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanExportResults))]
    private async Task ExportResultsAsync()
    {
        TransferReport report = currentReport!;
        revision++;
        IsBusy = true;
        try
        {
            bool saved = await exportReport!(report);
            StatusMessage = saved ? "Report exported. It contains private paths and recorded outcomes; review it before sharing."
                : "Report export cancelled. Results remain available.";
        }
        catch (OrganizationException exception) { StatusMessage = exception.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshHistory), IncludeCancelCommand = true)]
    private async Task RefreshHistoryAsync(CancellationToken cancellationToken)
    {
        revision++;
        IsBusy = true;
        try
        {
            IReadOnlyList<SavedTransfer> history = await journalStore!.ReadAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            SavedTransfers = history;
            SelectedTransfer = SavedTransfers.FirstOrDefault();
            HistoryMessage = $"{SavedTransfers.Count} saved transfers; {SavedTransfers.Count(item => !item.Completed)} unfinished or unreadable. Select one and review its recorded results. No media files are changed or rechecked.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { HistoryMessage = "History refresh cancelled. Previously loaded history is unchanged."; }
        catch (OrganizationException exception) { HistoryMessage = exception.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanReviewHistory))]
    private void ReviewHistory()
    {
        TransferReport report = SelectedTransfer!.Report;
        Invalidate();
        Results = report.Items;
        SetReport(report);
        StatusMessage = $"Saved results: {report.Items.Count} items, {report.NeedsReviewCount} uncertain outcomes. {report.Warning}";
    }

    [RelayCommand(CanExecute = nameof(CanPreview), IncludeCancelCommand = true)]
    private async Task PreviewAsync(CancellationToken cancellationToken)
    {
        int operationRevision = ++revision;
        OrganizationOptions options = new(SourceFolder, DestinationFolder, SelectedLayout!.Layout, SelectedConflictPolicy!.Policy);
        plan = null;
        PreviewItems = Array.Empty<OrganizationPlanItem>();
        Results = Array.Empty<TransferItemResult>();
        SetReport(null);
        IsBusy = true;
        StatusMessage = "Scanning and hashing files. No destination files will be created during preview.";
        try
        {
            OrganizationPlan result = await organizer.PreviewAsync(options, CreateProgress(operationRevision), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (operationRevision != revision) return;
            plan = result;
            PreviewItems = result.Items;
            StatusMessage = $"Preview: {result.ReadyCount} ready, {result.Items.Count(item => item.Status == PlanItemStatus.Conflict)} conflicts, "
                + $"{result.Items.Count(item => item.Status == PlanItemStatus.Error)} errors, {result.Items.Count(item => item.Status == PlanItemStatus.Skipped)} skipped; {result.RenamedCount} numbered filenames. "
                + "Review the list before selecting Copy ready files or Move ready files. Conflicts and excluded files will not be transferred.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (operationRevision == revision) StatusMessage = "Preview cancelled. No files were copied.";
        }
        catch (OrganizationException exception)
        {
            if (operationRevision == revision) StatusMessage = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCopy), IncludeCancelCommand = true)]
    private Task CopyAsync(CancellationToken cancellationToken) => TransferAsync(move: false, cancellationToken);

    [RelayCommand(CanExecute = nameof(CanMove), IncludeCancelCommand = true)]
    private Task MoveAsync(CancellationToken cancellationToken) => TransferAsync(move: true, cancellationToken);

    private async Task TransferAsync(bool move, CancellationToken cancellationToken)
    {
        OrganizationPlan approvedPlan = plan!;
        int operationRevision = ++revision;
        IsBusy = true;
        try
        {
            if (move)
            {
                StatusMessage = "Waiting for move confirmation. No files have been changed.";
                bool confirmed = confirmMove is not null && await confirmMove(approvedPlan.ReadyCount);
                if (operationRevision != revision) return;
                if (!confirmed || cancellationToken.IsCancellationRequested)
                {
                    StatusMessage = "Move cancelled before execution. No files were changed.";
                    return;
                }
            }

            plan = null;
            StatusMessage = move ? "Moving ready files. Sources are removed only after destination verification."
                : "Copying ready files. Originals will be retained.";
            TransferReport report = move
                ? await organizer.MoveAsync(approvedPlan, CreateProgress(operationRevision), cancellationToken)
                : await organizer.CopyAsync(approvedPlan, CreateProgress(operationRevision), cancellationToken);
            if (operationRevision != revision) return;
            Results = report.Items;
            SetReport(report);
            StatusMessage = move
                ? $"Results: {report.MovedCount} moved, {report.SourceRetainedCount} copied with source retained, {report.FailedCount} failed, {report.CancelledCount} cancelled, {report.SkippedCount} skipped. "
                    + "Moved originals were removed. Review retained-source results before retrying; generate a new preview."
                : $"Results: {report.CopiedCount} copied, {report.FailedCount} failed, {report.CancelledCount} cancelled, {report.SkippedCount} skipped. "
                    + "Originals retained. Generate a new preview before another operation.";
            if (report.Warning is not null) StatusMessage += " " + report.Warning;
        }
        catch (OrganizationException exception)
        {
            if (operationRevision == revision) StatusMessage = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private IProgress<OrganizationProgress> CreateProgress(int operationRevision) => new Progress<OrganizationProgress>(progress =>
    {
        if (IsBusy && operationRevision == revision)
        {
            StatusMessage = progress.Total is { } total
                ? $"{progress.Message} {progress.Processed} / {total} items."
                : $"{progress.Message} {progress.Processed} items inspected.";
        }
    });
}
