using System.Text.Json;
using MediaFileOrganizer.Core;
using Serilog;

namespace MediaFileOrganizer.Infrastructure;

public sealed class TransferJournalStore(string directory, ILogger logger) : ITransferJournalStore
{
    private const long MaximumJournalBytes = 64 * 1024 * 1024;
    private const string HistoryWarning = "Saved history only; files have not been rechecked. Unfinished journals may belong to another running app. Close other instances before inspecting files. Recovery never resumes transfers or deletes files.";

    public ITransferJournal Begin(OrganizationPlan plan, bool move)
    {
        FileStream? stream = null;
        try
        {
            OrganizationPaths.EnsureNoLinks(directory);
            Directory.CreateDirectory(directory);
            OrganizationPaths.EnsureNoLinks(directory);
            TransferJournalHeader header = new(1, Guid.NewGuid(), DateTimeOffset.UtcNow, move, plan);
            string name = $"{header.StartedUtc:yyyyMMddTHHmmssfffffff}-{header.OperationId:N}.jsonl";
            stream = new(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1);
            WriteLine(stream, header);
            return new Journal(stream, logger);
        }
        catch (Exception exception) when (OrganizationPaths.IsExpectedFileError(exception) || exception is OrganizationException)
        {
            stream?.Dispose();
            logger.Error("Transfer journal could not start: {ExceptionType}", exception.GetType().Name);
            throw new OrganizationException("The local operation journal could not be created. No media files were changed. Check local storage space and permissions.");
        }
    }

    public Task<IReadOnlyList<SavedTransfer>> ReadAsync(CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<SavedTransfer>>(() =>
    {
        try
        {
            OrganizationPaths.EnsureNoLinks(directory);
            // GetAttributes distinguishes an absent history folder from inaccessible storage.
            try { _ = File.GetAttributes(directory); }
            catch (DirectoryNotFoundException) { return Array.Empty<SavedTransfer>(); }
            catch (FileNotFoundException) { return Array.Empty<SavedTransfer>(); }
            List<SavedTransfer> history = [];
            foreach (string path in Directory.GetFiles(directory, "*.jsonl").OrderDescending(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                history.Add(ReadOne(path, cancellationToken));
            }

            return history.AsReadOnly();
        }
        catch (Exception exception) when (OrganizationPaths.IsExpectedFileError(exception) || exception is OrganizationException)
        {
            logger.Warning("Transfer history could not be read: {ExceptionType}", exception.GetType().Name);
            throw new OrganizationException("Saved transfers could not be read. Check local journal storage and permissions; no media files were changed.");
        }
    }, cancellationToken);

    private SavedTransfer ReadOne(string path, CancellationToken cancellationToken)
    {
        TransferJournalHeader? header = null;
        Dictionary<int, TransferItemResult> results = [];
        Dictionary<int, TransferJournalUpdate> pending = [];
        bool completed = false;
        string warning = HistoryWarning;
        try
        {
            OrganizationPaths.EnsureNoLinks(path);
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length > MaximumJournalBytes) throw new InvalidDataException();
            using StreamReader reader = new(stream);
            TransferJournalHeader candidate = JsonSerializer.Deserialize<TransferJournalHeader>(reader.ReadLine() ?? "", TransferJson.Options)
                ?? throw new InvalidDataException();
            if (candidate.Version != 1 || candidate.OperationId == Guid.Empty || candidate.Plan?.Items is null
                || candidate.Plan.Items.Any(item => item is null || string.IsNullOrWhiteSpace(item.SourcePath) || !Enum.IsDefined(item.Status)))
                throw new InvalidDataException();
            header = candidate;
            while (reader.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (completed) throw new InvalidDataException();
                TransferJournalUpdate update = JsonSerializer.Deserialize<TransferJournalUpdate>(line, TransferJson.Options) ?? throw new InvalidDataException();
                if (update.Stage == JournalStage.OperationCompleted)
                {
                    if (results.Count != header.Plan.Items.Count) throw new InvalidDataException();
                    completed = true;
                    continue;
                }

                if (!Enum.IsDefined(update.Stage) || update.ItemIndex < 0 || update.ItemIndex >= header.Plan.Items.Count || results.ContainsKey(update.ItemIndex))
                    throw new InvalidDataException();
                OrganizationPlanItem item = header.Plan.Items[update.ItemIndex];
                if (update.Stage == JournalStage.ItemCompleted)
                {
                    if (update.Result is not { } result || !Enum.IsDefined(result.Status)
                        || result.SourcePath != item.SourcePath || result.DestinationPath != item.DestinationPath || result.Message is null)
                        throw new InvalidDataException();
                    results.Add(update.ItemIndex, result);
                }
                else
                {
                    if (update.Stage == JournalStage.CopyStarting && string.IsNullOrWhiteSpace(update.TemporaryPath)) throw new InvalidDataException();
                    if (update.Stage == JournalStage.SourceRemovalPending && (!header.IsMove || !pending.ContainsKey(update.ItemIndex))) throw new InvalidDataException();
                    pending[update.ItemIndex] = update.Stage == JournalStage.SourceRemovalPending
                        ? update with { TemporaryPath = pending[update.ItemIndex].TemporaryPath } : update;
                }
            }
        }
        catch (Exception exception) when (OrganizationPaths.IsExpectedFileError(exception) || exception is JsonException or InvalidDataException or OrganizationException)
        {
            completed = false;
            warning = "Journal is unreadable, truncated, too large, or uses an unsupported format. Only valid records preceding the problem are shown. " + HistoryWarning;
            logger.Warning("Transfer journal needs review: {ExceptionType}", exception.GetType().Name);
        }

        List<TransferItemResult> items = [];
        if (header is not null)
        {
            for (int index = 0; index < header.Plan.Items.Count; index++)
            {
                OrganizationPlanItem item = header.Plan.Items[index];
                if (results.TryGetValue(index, out TransferItemResult? result)) items.Add(result);
                else if (item.Status != PlanItemStatus.Ready) items.Add(new(item.SourcePath, item.DestinationPath, TransferItemStatus.Skipped, item.Message));
                else
                {
                    string message = "No final outcome was recorded. Inspect source and destination; neither completion nor source retention is guaranteed.";
                    if (pending.TryGetValue(index, out TransferJournalUpdate? update))
                        message += $" Last checkpoint: {update.Stage}. Possible temporary file: {update.TemporaryPath}";
                    items.Add(new(item.SourcePath, item.DestinationPath, TransferItemStatus.NeedsReview, message));
                }
            }
        }

        return new(Path.GetFileName(path), header, completed, new(items.AsReadOnly(), warning));
    }

    private static void WriteLine<T>(FileStream stream, T value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, TransferJson.Options);
        if (stream.Position + bytes.Length + 1 > MaximumJournalBytes)
            throw new IOException("Operation journal reached its supported size limit.");
        stream.Write(bytes);
        stream.WriteByte((byte)'\n');
        stream.Flush(flushToDisk: true);
    }

    private sealed class Journal(FileStream stream, ILogger logger) : ITransferJournal
    {
        public void Append(TransferJournalUpdate update)
        {
            try { WriteLine(stream, update); }
            catch (Exception exception) when (OrganizationPaths.IsExpectedFileError(exception))
            {
                logger.Error("Transfer journal write failed: {ExceptionType}", exception.GetType().Name);
                throw new OrganizationException("The operation journal could not be saved. Transfer stopped; inspect saved history and both folders before retrying.");
            }
        }

        public void Dispose() => stream.Dispose();
    }
}
