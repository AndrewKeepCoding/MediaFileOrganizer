using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileOrganizer.Core;

namespace MediaFileOrganizer.Presentation;

public partial class OrganizationViewModel(IMediaOrganizer organizer) : ObservableObject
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
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand), nameof(CopyCommand))]
    private bool isBusy;

    [ObservableProperty]
    private IReadOnlyList<OrganizationPlanItem> previewItems = Array.Empty<OrganizationPlanItem>();

    [ObservableProperty]
    private IReadOnlyList<CopyItemResult> copyResults = Array.Empty<CopyItemResult>();

    [ObservableProperty]
    private string statusMessage = "Choose source and destination folders, then preview. Copying requires a separate explicit action.";

    public bool IsIdle => !IsBusy;

    partial void OnSourceFolderChanged(string value) => Invalidate();
    partial void OnDestinationFolderChanged(string value) => Invalidate();
    partial void OnSelectedLayoutChanged(FolderLayoutOption? value) => Invalidate();

    private void Invalidate()
    {
        revision++;
        plan = null;
        PreviewItems = Array.Empty<OrganizationPlanItem>();
        CopyResults = Array.Empty<CopyItemResult>();
        StatusMessage = "Settings changed. Generate a new preview before copying.";
        CopyCommand.NotifyCanExecuteChanged();
    }

    private bool CanPreview() => IsIdle && !string.IsNullOrWhiteSpace(SourceFolder)
        && !string.IsNullOrWhiteSpace(DestinationFolder) && SelectedLayout is { } layout && Enum.IsDefined(layout.Layout);

    private bool CanCopy() => IsIdle && plan is { ReadyCount: > 0 };

    [RelayCommand(CanExecute = nameof(CanPreview), IncludeCancelCommand = true)]
    private async Task PreviewAsync(CancellationToken cancellationToken)
    {
        int operationRevision = ++revision;
        OrganizationOptions options = new(SourceFolder, DestinationFolder, SelectedLayout!.Layout);
        plan = null;
        PreviewItems = Array.Empty<OrganizationPlanItem>();
        CopyResults = Array.Empty<CopyItemResult>();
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
                + "Review the list before selecting Copy ready files. Conflicts and excluded files will not be copied.";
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
    private async Task CopyAsync(CancellationToken cancellationToken)
    {
        OrganizationPlan approvedPlan = plan!;
        int operationRevision = ++revision;
        plan = null;
        IsBusy = true;
        StatusMessage = "Copying ready files. Originals will be retained.";
        try
        {
            CopyReport report = await organizer.CopyAsync(approvedPlan, CreateProgress(operationRevision), cancellationToken);
            if (operationRevision != revision) return;
            CopyResults = report.Items;
            StatusMessage = $"Results: {report.CopiedCount} copied, {report.FailedCount} failed, {report.CancelledCount} cancelled, {report.SkippedCount} skipped. "
                + "Originals retained. Generate a new preview before another copy operation.";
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
