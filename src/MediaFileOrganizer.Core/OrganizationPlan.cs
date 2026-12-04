namespace MediaFileOrganizer.Core;

public enum ConflictPolicy
{
    Skip,
    KeepBoth
}

public sealed record OrganizationOptions(string SourceFolder, string DestinationFolder, FolderLayout Layout,
    ConflictPolicy ConflictPolicy = ConflictPolicy.Skip);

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
    string? Sha256 = null,
    int NameSuffix = 0);

public sealed record OrganizationPlan(OrganizationOptions Options, IReadOnlyList<OrganizationPlanItem> Items)
{
    public int ReadyCount => Items.Count(item => item.Status == PlanItemStatus.Ready);
    public int RenamedCount => Items.Count(item => item.Status == PlanItemStatus.Ready && item.NameSuffix > 0);
}

public enum TransferStage
{
    Progress,
    DestinationPublished,
    ItemCompleted
}

public sealed record OrganizationProgress(int Processed, int? Total, string Message, TransferStage Stage = TransferStage.Progress);

public enum TransferItemStatus
{
    Copied,
    Moved,
    CopiedSourceRetained,
    Skipped,
    Failed,
    Cancelled,
    NeedsReview
}

public sealed record TransferItemResult(string SourcePath, string? DestinationPath, TransferItemStatus Status, string Message);

public sealed record TransferReport(IReadOnlyList<TransferItemResult> Items, string? Warning = null)
{
    public int CopiedCount => Items.Count(item => item.Status == TransferItemStatus.Copied);
    public int MovedCount => Items.Count(item => item.Status == TransferItemStatus.Moved);
    public int SourceRetainedCount => Items.Count(item => item.Status == TransferItemStatus.CopiedSourceRetained);
    public int FailedCount => Items.Count(item => item.Status == TransferItemStatus.Failed);
    public int CancelledCount => Items.Count(item => item.Status == TransferItemStatus.Cancelled);
    public int SkippedCount => Items.Count(item => item.Status == TransferItemStatus.Skipped);
    public int NeedsReviewCount => Items.Count(item => item.Status == TransferItemStatus.NeedsReview);
}
