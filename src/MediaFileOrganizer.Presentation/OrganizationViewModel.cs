using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileOrganizer.Core;

namespace MediaFileOrganizer.Presentation;

public partial class OrganizationViewModel(IMediaOrganizer organizer, Func<int, Task<bool>>? confirmMove = null) : ObservableObject
{
    private int revision;
    private OrganizationPlan? plan;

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
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand), nameof(CopyCommand), nameof(MoveCommand))]
    private bool isBusy;

    [ObservableProperty]
    private IReadOnlyList<OrganizationPlanItem> previewItems = Array.Empty<OrganizationPlanItem>();

    [ObservableProperty]
    private IReadOnlyList<TransferItemResult> results = Array.Empty<TransferItemResult>();

    [ObservableProperty]
    private string statusMessage = "Choose source and destination folders, then preview. Copy keeps originals. Moving requires explicit confirmation.";

    public bool IsIdle => !IsBusy;

    partial void OnSourceFolderChanged(string value) => Invalidate();
    partial void OnDestinationFolderChanged(string value) => Invalidate();
    partial void OnSelectedLayoutChanged(FolderLayoutOption? value) => Invalidate();

    private void Invalidate()
    {
        revision++;
        plan = null;
        PreviewItems = Array.Empty<OrganizationPlanItem>();
        Results = Array.Empty<TransferItemResult>();
        StatusMessage = "Settings changed. Generate a new preview before copying or moving.";
        CopyCommand.NotifyCanExecuteChanged();
        MoveCommand.NotifyCanExecuteChanged();
    }

    private bool CanPreview() => IsIdle && !string.IsNullOrWhiteSpace(SourceFolder)
        && !string.IsNullOrWhiteSpace(DestinationFolder) && SelectedLayout is { } layout && Enum.IsDefined(layout.Layout);

    private bool CanCopy() => IsIdle && plan is { ReadyCount: > 0 };
    private bool CanMove() => CanCopy() && confirmMove is not null;

    [RelayCommand(CanExecute = nameof(CanPreview), IncludeCancelCommand = true)]
    private async Task PreviewAsync(CancellationToken cancellationToken)
    {
        int operationRevision = ++revision;
        OrganizationOptions options = new(SourceFolder, DestinationFolder, SelectedLayout!.Layout);
        plan = null;
        PreviewItems = Array.Empty<OrganizationPlanItem>();
        Results = Array.Empty<TransferItemResult>();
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
                + $"{result.Items.Count(item => item.Status == PlanItemStatus.Error)} errors, {result.Items.Count(item => item.Status == PlanItemStatus.Skipped)} skipped. "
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
            StatusMessage = move
                ? $"Results: {report.MovedCount} moved, {report.SourceRetainedCount} copied with source retained, {report.FailedCount} failed, {report.CancelledCount} cancelled, {report.SkippedCount} skipped. "
                    + "Moved originals were removed. Review retained-source results before retrying; generate a new preview."
                : $"Results: {report.CopiedCount} copied, {report.FailedCount} failed, {report.CancelledCount} cancelled, {report.SkippedCount} skipped. "
                    + "Originals retained. Generate a new preview before another operation.";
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
