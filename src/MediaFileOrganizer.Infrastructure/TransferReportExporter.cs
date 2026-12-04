using System.Text.Json;
using MediaFileOrganizer.Core;
using Serilog;

namespace MediaFileOrganizer.Infrastructure;

public sealed class TransferReportExporter(ILogger logger)
{
    public Task ExportAsync(string path, TransferReport report) => Task.Run(async () =>
    {
        string? temporaryPath = null;
        bool ownsTemporary = false;
        try
        {
            string destination = OrganizationPaths.Normalize(path);
            if (!Path.GetExtension(destination).Equals(".json", StringComparison.OrdinalIgnoreCase))
                throw new OrganizationException("Choose a .json file for the report.");
            if (report.Items.Any(item => SamePath(item.SourcePath) || SamePath(item.DestinationPath)))
                throw new OrganizationException("A report cannot replace a source or destination file from the transfer.");
            OrganizationPaths.EnsureNoLinks(destination);
            temporaryPath = Path.Combine(Path.GetDirectoryName(destination)!, $".mfo-report-{Guid.NewGuid():N}.tmp");
            using (FileStream stream = new(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                ownsTemporary = true;
                await JsonSerializer.SerializeAsync(stream, new ExportDocument(1, DateTimeOffset.UtcNow, report), TransferJson.Options);
                await stream.FlushAsync();
                stream.Flush(flushToDisk: true);
            }

            OrganizationPaths.EnsureNoLinks(destination);
            File.Move(temporaryPath, destination, overwrite: true);
            ownsTemporary = false;
            logger.Information("Transfer report exported: {ItemCount} items", report.Items.Count);

            bool SamePath(string? candidate) => candidate is not null && Path.GetFullPath(candidate).Equals(destination, StringComparison.OrdinalIgnoreCase);
        }
        catch (OrganizationException)
        {
            logger.Warning("Transfer report export rejected: invalid or unsafe destination");
            throw;
        }
        catch (Exception exception) when (OrganizationPaths.IsExpectedFileError(exception))
        {
            logger.Warning("Transfer report export failed: {ExceptionType}", exception.GetType().Name);
            throw new OrganizationException("The report could not be saved. Check the selected folder, permissions, and disk space. Results remain available in the app.");
        }
        finally
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporaryPath!); }
                catch (Exception exception) when (OrganizationPaths.IsExpectedFileError(exception))
                {
                    logger.Error("Report export cleanup failed: {ExceptionType}", exception.GetType().Name);
                    throw new OrganizationException("Report export failed and a .mfo-report-*.tmp file could not be removed. Inspect the export folder and remove that temporary file manually.");
                }
            }
        }
    });

    private sealed record ExportDocument(int Version, DateTimeOffset ExportedUtc, TransferReport Report);
}
