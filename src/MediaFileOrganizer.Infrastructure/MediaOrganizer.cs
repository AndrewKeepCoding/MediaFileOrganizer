using System.Security.Cryptography;
using MediaFileOrganizer.Core;
using Serilog;

namespace MediaFileOrganizer.Infrastructure;

public sealed class MediaOrganizer(IMediaMetadataReader metadataReader, ILogger logger, ITransferJournalStore? journalStore = null) : IMediaOrganizer
{
    public Task<OrganizationPlan> PreviewAsync(OrganizationOptions options, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                OrganizationOptions normalized = OrganizationPaths.Validate(options);
                List<OrganizationPlanItem> items = [];
                Stack<string> pending = new();
                pending.Push(normalized.SourceFolder);
                while (pending.TryPop(out string? folder))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string[] entries;
                    try
                    {
                        OrganizationPaths.EnsureNoLinks(folder);
                        entries = Directory.GetFileSystemEntries(folder);
                        Array.Sort(entries, StringComparer.OrdinalIgnoreCase);
                    }
                    catch (Exception exception) when (OrganizationPaths.IsExpectedFileError(exception) || exception is OrganizationException)
                    {
                        AddIssue(folder, PlanItemStatus.Error, "Folder could not be scanned; its contents are not included.");
                        continue;
                    }

                    foreach (string path in entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (OrganizationPaths.IsWithin(path, normalized.DestinationFolder))
                        {
                            continue;
                        }

                        try
                        {
                            FileAttributes attributes = File.GetAttributes(path);
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                AddIssue(path, PlanItemStatus.Skipped, "Link or reparse point skipped; linked folders are not traversed.");
                                continue;
                            }

                            if ((attributes & FileAttributes.Directory) != 0)
                            {
                                pending.Push(path);
                                continue;
                            }

                            // Hold a read-only handle across hashing and metadata extraction to prevent ordinary writers.
                            using FileStream source = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                            MediaMetadataResult metadata = await metadataReader.ReadAsync(path, cancellationToken);
                            if (metadata.Status != MetadataReadStatus.Success || metadata.Timestamp is null)
                            {
                                AddIssue(path, metadata.Status is MetadataReadStatus.InvalidMetadata or MetadataReadStatus.FileUnavailable
                                    ? PlanItemStatus.Error : PlanItemStatus.Skipped, metadata.Message);
                                continue;
                            }

                            string destination = Path.Combine(normalized.DestinationFolder,
                                FolderLayoutFormatter.Format(metadata.Timestamp.RecordedDateTime, normalized.Layout), Path.GetFileName(path));
                            OrganizationPaths.EnsureNoLinks(destination);
                            bool exists = File.Exists(destination) || Directory.Exists(destination);
                            string hash = Convert.ToHexString(await SHA256.HashDataAsync(source, cancellationToken));
                            items.Add(new(path, destination, exists ? PlanItemStatus.Conflict : PlanItemStatus.Ready,
                                exists ? "Destination already exists; it will not be overwritten." : metadata.Message, metadata.Timestamp, hash));
                            progress?.Report(new(items.Count, null, "Reading metadata and verifying source content..."));
                        }
                        catch (Exception exception) when (OrganizationPaths.IsExpectedFileError(exception) || exception is OrganizationException)
                        {
                            AddIssue(path, PlanItemStatus.Error, "File or destination could not be inspected safely.");
                        }
                    }
                }

                HashSet<string> duplicates = items.Where(item => item.DestinationPath is not null)
                    .GroupBy(item => item.DestinationPath!, StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                for (int index = 0; index < items.Count; index++)
                {
                    if (items[index].DestinationPath is { } path && duplicates.Contains(path))
                    {
                        items[index] = items[index] with { Status = PlanItemStatus.Conflict, Message = "Multiple source files map to this destination; all are excluded from copying." };
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                OrganizationPlan plan = new(normalized, items.AsReadOnly());
                logger.Information("Folder preview completed: {ItemCount} items, {ReadyCount} ready", items.Count, plan.ReadyCount);
                return plan;

                void AddIssue(string path, PlanItemStatus status, string message)
                {
                    items.Add(new(path, null, status, message));
                    logger.Warning("Folder preview item excluded: {Status}", status);
                    progress?.Report(new(items.Count, null, "Scanning folders..."));
                }
            }
            catch (OrganizationException)
            {
                logger.Warning("Folder preview rejected: invalid or unsafe folder selection");
                throw;
            }
            catch (Exception exception) when (OrganizationPaths.IsExpectedFileError(exception))
            {
                logger.Warning("Folder preview failed: {ExceptionType}", exception.GetType().Name);
                throw new OrganizationException("The selected folders could not be accessed. Check their paths and permissions.");
            }
        }, cancellationToken);

    public Task<TransferReport> CopyAsync(OrganizationPlan plan, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default) =>
        TransferAsync(plan, move: false, progress, cancellationToken);

    public Task<TransferReport> MoveAsync(OrganizationPlan plan, IProgress<OrganizationProgress>? progress = null, CancellationToken cancellationToken = default) =>
        TransferAsync(plan, move: true, progress, cancellationToken);

    private Task<TransferReport> TransferAsync(OrganizationPlan plan, bool move, IProgress<OrganizationProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            using ITransferJournal? journal = journalStore?.Begin(plan, move);
            string? journalWarning = null;
            List<TransferItemResult> results = [];
            foreach (OrganizationPlanItem item in plan.Items)
            {
                TransferItemResult result;
                if (item.Status != PlanItemStatus.Ready)
                {
                    result = new(item.SourcePath, item.DestinationPath, TransferItemStatus.Skipped, item.Message);
                }
                else if (journalWarning is not null)
                {
                    result = new(item.SourcePath, item.DestinationPath, TransferItemStatus.Failed, "Not transferred because the operation journal failed. Source retained.");
                }
                else if (cancellationToken.IsCancellationRequested)
                {
                    result = new(item.SourcePath, item.DestinationPath, TransferItemStatus.Cancelled, "Not transferred because the operation was cancelled. Source retained.");
                }
                else
                {
                    result = await TransferOneAsync(plan.Options, item, move, progress, results.Count, plan.Items.Count, WriteJournal, cancellationToken);
                }

                TryRecord(new(JournalStage.ItemCompleted, results.Count, Result: result));
                results.Add(result);
                progress?.Report(new(results.Count, plan.Items.Count, move ? "Moving verified files..." : "Copying and verifying files...", TransferStage.ItemCompleted));
            }

            TryRecord(new(JournalStage.OperationCompleted));
            TransferReport report = new(results.AsReadOnly(), journalWarning);
            logger.Information("Transfer completed: {CopiedCount} copied, {MovedCount} moved, {SourceRetainedCount} copied with source retained, {FailedCount} failed, {CancelledCount} cancelled, {SkippedCount} skipped",
                report.CopiedCount, report.MovedCount, report.SourceRetainedCount, report.FailedCount, report.CancelledCount, report.SkippedCount);
            return report;

            void WriteJournal(TransferJournalUpdate update)
            {
                try { journal?.Append(update); }
                catch (OrganizationException exception)
                {
                    journalWarning = exception.Message;
                    throw;
                }
            }

            void TryRecord(TransferJournalUpdate update)
            {
                if (journalWarning is not null) return;
                try { WriteJournal(update); }
                catch (OrganizationException)
                {
                    // Keep actual in-memory outcomes, but stop further transfers if their journal cannot be saved.
                    logger.Error("Transfer stopped after journal failure; completed file outcomes remain available in memory");
                }
            }
        });

    private async Task<TransferItemResult> TransferOneAsync(OrganizationOptions options, OrganizationPlanItem item, bool move,
        IProgress<OrganizationProgress>? progress, int processed, int total, Action<TransferJournalUpdate> writeJournal, CancellationToken cancellationToken)
    {
        string? temporaryPath = null;
        bool ownsTemporaryFile = false;
        bool destinationPublished = false;
        TransferItemResult result;
        try
        {
            OrganizationOptions normalized = OrganizationPaths.Validate(options);
            if (move && (OrganizationPaths.IsNetworkPath(normalized.SourceFolder) || OrganizationPaths.IsNetworkPath(normalized.DestinationFolder)))
            {
                throw new OrganizationException("Move currently requires local source and destination folders. Use copy for network shares.");
            }

            string sourcePath = OrganizationPaths.Normalize(item.SourcePath);
            if (!OrganizationPaths.IsWithin(sourcePath, normalized.SourceFolder)
                || OrganizationPaths.IsWithin(sourcePath, normalized.DestinationFolder)
                || item.Timestamp is null || item.Sha256 is null || item.DestinationPath is null)
            {
                throw new OrganizationException("The preview is invalid. Generate a new preview before copying.");
            }

            string expectedDestination = Path.Combine(normalized.DestinationFolder,
                FolderLayoutFormatter.Format(item.Timestamp.RecordedDateTime, normalized.Layout), Path.GetFileName(sourcePath));
            string destinationPath = OrganizationPaths.Normalize(item.DestinationPath);
            if (!destinationPath.Equals(expectedDestination, StringComparison.OrdinalIgnoreCase))
            {
                throw new OrganizationException("The destination does not match the preview rules. Generate a new preview.");
            }

            OrganizationPaths.EnsureNoLinks(sourcePath);
            OrganizationPaths.EnsureNoLinks(destinationPath);
            if (File.Exists(destinationPath) || Directory.Exists(destinationPath))
            {
                throw new OrganizationException("The destination now exists. It was not overwritten; generate a new preview.");
            }

            using FileStream source = move ? WindowsMoveSource.Open(sourcePath)
                : new(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            byte[] sourceHash = await SHA256.HashDataAsync(source, cancellationToken);
            if (!Convert.ToHexString(sourceHash).Equals(item.Sha256, StringComparison.Ordinal))
            {
                throw new OrganizationException("The source changed since preview. It was not copied; generate a new preview.");
            }

            source.Position = 0;
            string folder = Path.GetDirectoryName(destinationPath)!;
            temporaryPath = Path.Combine(folder, $".mfo-{Guid.NewGuid():N}.tmp");
            writeJournal(new(JournalStage.CopyStarting, processed, temporaryPath));
            Directory.CreateDirectory(folder);
            OrganizationPaths.EnsureNoLinks(folder);
            using (FileStream target = new(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                ownsTemporaryFile = true;
                await source.CopyToAsync(target, cancellationToken);
                await target.FlushAsync(cancellationToken);
                target.Flush(flushToDisk: true);
                target.Position = 0;
                byte[] copiedHash = await SHA256.HashDataAsync(target, cancellationToken);
                if (!sourceHash.AsSpan().SequenceEqual(copiedHash))
                {
                    throw new OrganizationException("Copy verification failed. The destination was not published and the source was retained.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            OrganizationPaths.EnsureNoLinks(destinationPath);
            File.Move(temporaryPath, destinationPath, overwrite: false);
            ownsTemporaryFile = false;
            destinationPublished = true;
            if (move)
            {
                progress?.Report(new(processed, total, "Verifying the published destination before source removal...", TransferStage.DestinationPublished));
                cancellationToken.ThrowIfCancellationRequested();
                OrganizationPaths.EnsureNoLinks(destinationPath);
                using FileStream published = new(destinationPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
                byte[] publishedHash = await SHA256.HashDataAsync(published, cancellationToken);
                if (!sourceHash.AsSpan().SequenceEqual(publishedHash))
                {
                    throw new OrganizationException("The published destination failed verification. Source removal was refused.");
                }

                writeJournal(new(JournalStage.SourceRemovalPending, processed));
                cancellationToken.ThrowIfCancellationRequested();
                WindowsMoveSource.DeleteOnClose(source.SafeFileHandle);
                source.Dispose();
                result = new(item.SourcePath, destinationPath, TransferItemStatus.Moved, "Destination SHA-256 verified. Original source file removed.");
            }
            else
            {
                result = new(item.SourcePath, destinationPath, TransferItemStatus.Copied, "Copied and SHA-256 verified. Source retained.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            result = new(item.SourcePath, item.DestinationPath,
                destinationPublished ? TransferItemStatus.CopiedSourceRetained : TransferItemStatus.Cancelled,
                destinationPublished ? "Move cancelled after creating the destination. Source retained; inspect both files before retrying."
                    : "Transfer cancelled. Source retained.");
        }
        catch (OrganizationException exception)
        {
            result = new(item.SourcePath, item.DestinationPath,
                destinationPublished ? TransferItemStatus.CopiedSourceRetained : TransferItemStatus.Failed,
                exception.Message + (destinationPublished ? " A destination was created, but the source was retained. Inspect both files before retrying." : string.Empty));
        }
        catch (Exception exception) when (OrganizationPaths.IsExpectedFileError(exception))
        {
            result = new(item.SourcePath, item.DestinationPath,
                destinationPublished ? TransferItemStatus.CopiedSourceRetained : TransferItemStatus.Failed,
                destinationPublished ? "A destination was created, but source removal could not complete. Source retained; inspect both files before retrying."
                    : "Transfer failed. Check permissions, open files, available disk space, and destination conflicts. Source retained.");
        }

        if (ownsTemporaryFile)
        {
            try
            {
                File.Delete(temporaryPath!);
            }
            catch (Exception exception) when (OrganizationPaths.IsExpectedFileError(exception))
            {
                result = result with { Status = TransferItemStatus.Failed, Message = result.Message + " A temporary .mfo-*.tmp file could not be removed from the destination folder; remove it manually." };
                logger.Error("Temporary copy cleanup failed: {ExceptionType}", exception.GetType().Name);
            }
        }

        if (result.Status is TransferItemStatus.Copied or TransferItemStatus.Moved)
        {
            logger.Information("Transfer item completed: {Status}", result.Status);
        }
        else
        {
            logger.Warning("Transfer item not completed: {Status}", result.Status);
        }

        return result;
    }
}
