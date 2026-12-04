namespace MediaFileOrganizer.Core;

public sealed record OrganizationOptions(string SourceFolder, string DestinationFolder, FolderLayout Layout);

public enum PlanItemStatus
{
    Ready,
    Skipped,
    Conflict,
    Error
}

public sealed record OrganizationPlanItem(
    string SourcePath,
    string? DestinationPath,
    PlanItemStatus Status,
    string Message,
    CaptureTimestamp? Timestamp = null,
    string? Sha256 = null);

public sealed record OrganizationPlan(OrganizationOptions Options, IReadOnlyList<OrganizationPlanItem> Items)
{
    public int ReadyCount => Items.Count(item => item.Status == PlanItemStatus.Ready);
}

public sealed record OrganizationProgress(int Processed, int? Total, string Message);

public enum CopyItemStatus
{
    Copied,
    Skipped,
    Failed,
    Cancelled
}

public sealed record CopyItemResult(string SourcePath, string? DestinationPath, CopyItemStatus Status, string Message);

public sealed record CopyReport(IReadOnlyList<CopyItemResult> Items)
{
    public int CopiedCount => Items.Count(item => item.Status == CopyItemStatus.Copied);
    public int FailedCount => Items.Count(item => item.Status == CopyItemStatus.Failed);
    public int CancelledCount => Items.Count(item => item.Status == CopyItemStatus.Cancelled);
    public int SkippedCount => Items.Count(item => item.Status == CopyItemStatus.Skipped);
}
