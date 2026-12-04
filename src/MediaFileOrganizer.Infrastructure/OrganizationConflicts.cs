using MediaFileOrganizer.Core;
using Serilog;

namespace MediaFileOrganizer.Infrastructure;

internal static class OrganizationConflicts
{
    public static void Resolve(OrganizationOptions options, List<OrganizationPlanItem> items, ILogger logger, CancellationToken cancellationToken)
    {
        if (options.ConflictPolicy == ConflictPolicy.Skip)
        {
            HashSet<string> duplicates = items.Where(item => item.DestinationPath is not null)
                .GroupBy(item => item.DestinationPath!, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < items.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (items[index].DestinationPath is { } path && duplicates.Contains(path))
                    items[index] = items[index] with { Status = PlanItemStatus.Conflict, Message = "Multiple source files map to this destination; all are excluded from copying or moving." };
            }

            return;
        }

        // Reserve original names before allocating suffixes so numbering cannot take another source's natural name.
        HashSet<string> originals = items.Where(item => item.Status == PlanItemStatus.Ready).Select(item => item.DestinationPath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> assigned = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> nextSuffix = new(StringComparer.OrdinalIgnoreCase);
        int[] ordered = Enumerable.Range(0, items.Count).Where(index => items[index].Status == PlanItemStatus.Ready)
            .OrderBy(index => items[index].SourcePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(index => items[index].SourcePath, StringComparer.Ordinal).ToArray();
        foreach (int index in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OrganizationPlanItem item = items[index];
            string original = item.DestinationPath!;
            try
            {
                if (!assigned.Contains(original) && !Exists(original))
                {
                    assigned.Add(original);
                    continue;
                }

                int suffix = nextSuffix.GetValueOrDefault(original, 1);
                bool found = false;
                for (; suffix <= OrganizationPaths.MaximumNameSuffix; suffix++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string candidate = OrganizationPaths.Destination(options, item.SourcePath, item.Timestamp!, suffix);
                    if (originals.Contains(candidate) || assigned.Contains(candidate)) continue;
                    OrganizationPaths.EnsureNoLinks(candidate);
                    if (Exists(candidate)) continue;
                    assigned.Add(candidate);
                    items[index] = item with
                    {
                        DestinationPath = candidate,
                        NameSuffix = suffix,
                        Message = item.Message + " Keep both: a numbered destination filename avoids a conflict. Review the proposed path."
                    };
                    found = true;
                    break;
                }

                nextSuffix[original] = suffix + 1;
                if (!found)
                {
                    items[index] = item with { Status = PlanItemStatus.Conflict, Message = item.Message + " No free numbered filename was found within the 1,000-suffix limit. Rename manually and preview again." };
                    logger.Warning("Keep-both filename allocation exhausted its supported suffix range");
                }
            }
            catch (Exception exception) when (OrganizationPaths.IsExpectedFileError(exception) || exception is OrganizationException)
            {
                items[index] = item with { Status = PlanItemStatus.Error, Message = item.Message + " A destination filename could not be selected safely. Check path length, permissions, and reparse points." };
                logger.Warning("Keep-both filename allocation failed: {ExceptionType}", exception.GetType().Name);
            }
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
}
