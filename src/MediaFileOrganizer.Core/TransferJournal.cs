namespace MediaFileOrganizer.Core;

public interface ITransferJournalStore
{
    ITransferJournal Begin(OrganizationPlan plan, bool move);
    Task<IReadOnlyList<SavedTransfer>> ReadAsync(CancellationToken cancellationToken = default);
}

public interface ITransferJournal : IDisposable
{
    void Append(TransferJournalUpdate update);
}

public enum JournalStage
{
    CopyStarting,
    SourceRemovalPending,
    ItemCompleted,
    OperationCompleted
}

public sealed record TransferJournalHeader(int Version, Guid OperationId, DateTimeOffset StartedUtc, bool IsMove, OrganizationPlan Plan);

public sealed record TransferJournalUpdate(JournalStage Stage, int ItemIndex = -1, string? TemporaryPath = null, TransferItemResult? Result = null);

public sealed record SavedTransfer(string FileName, TransferJournalHeader? Header, bool Completed, TransferReport Report)
{
    public string DisplayName => Header is null ? $"Unreadable journal: {FileName}"
        : $"{Header.StartedUtc:u} - {(Header.IsMove ? "Move" : "Copy")} - {(Completed ? "Finished" : "Needs review / possibly active")} - {Header.Plan.Items.Count} items";
}
