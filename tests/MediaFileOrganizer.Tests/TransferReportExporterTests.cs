using System.Text.Json;
using MediaFileOrganizer.Core;
using MediaFileOrganizer.Infrastructure;
using Serilog;

namespace MediaFileOrganizer.Tests;

public sealed class TransferReportExporterTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MediaFileOrganizer.Tests", Guid.NewGuid().ToString("N"));
    private readonly Serilog.Core.Logger logger = new LoggerConfiguration().CreateLogger();
    public TransferReportExporterTests() => Directory.CreateDirectory(root);

    [Fact]
    public async Task JsonPreservesEveryOutcomePrivatePathsEscapingAndWarnings()
    {
        TransferItemResult[] items = Enum.GetValues<TransferItemStatus>().Select(status =>
            new TransferItemResult(Path.Combine(root, "\u65e5\u672c.tif"), null, status, "A \"quoted\" message\r\nwith another line.")).ToArray();
        TransferReport report = new(items, "Uncertain recorded state.");
        string path = Path.Combine(root, "report.json");

        await new TransferReportExporter(logger).ExportAsync(path, report);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal(1, document.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(TimeSpan.Zero, document.RootElement.GetProperty("ExportedUtc").GetDateTimeOffset().Offset);
        JsonElement saved = document.RootElement.GetProperty("Report");
        Assert.Equal(report.Warning, saved.GetProperty("Warning").GetString());
        Assert.Equal(items.Length, saved.GetProperty("Items").GetArrayLength());
        for (int index = 0; index < items.Length; index++)
        {
            JsonElement item = saved.GetProperty("Items")[index];
            Assert.Equal(items[index].SourcePath, item.GetProperty("SourcePath").GetString());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("DestinationPath").ValueKind);
            Assert.Equal(items[index].Status.ToString(), item.GetProperty("Status").GetString());
            Assert.Equal(items[index].Message, item.GetProperty("Message").GetString());
        }
        Assert.Equal(1, saved.GetProperty("NeedsReviewCount").GetInt32());
        Assert.Equal(1, saved.GetProperty("SourceRetainedCount").GetInt32());
        Assert.Equal(1, saved.GetProperty("MovedCount").GetInt32());
        Assert.Equal(1, saved.GetProperty("CopiedCount").GetInt32());
        Assert.Equal(1, saved.GetProperty("FailedCount").GetInt32());
        Assert.Equal(1, saved.GetProperty("CancelledCount").GetInt32());
        Assert.Equal(1, saved.GetProperty("SkippedCount").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReportCannotOverwriteAnInputOrOutputFile(bool source)
    {
        string path = Path.Combine(root, "keep.json");
        File.WriteAllText(path, "original content");
        TransferReport report = new(new[] { new TransferItemResult(source ? path : Path.Combine(root, "photo.tif"), source ? null : path, TransferItemStatus.Skipped, "Keep") });

        await Assert.ThrowsAsync<OrganizationException>(() => new TransferReportExporter(logger).ExportAsync(path, report));

        Assert.Equal("original content", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public async Task PublicationFailureKeepsExistingReportAndCleansTemporaryFile()
    {
        string path = Path.Combine(root, "report.json");
        File.WriteAllText(path, "keep report");
        using (FileStream locked = new(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAsync<OrganizationException>(() => new TransferReportExporter(logger).ExportAsync(path, new(Array.Empty<TransferItemResult>())));
        }
        Assert.Equal("keep report", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(root, "*.tmp"));
    }

    [Fact]
    public async Task SelectedReportCanBeReplacedButJournalExtensionIsRefused()
    {
        string path = Path.Combine(root, "report.json");
        File.WriteAllText(path, "old report");
        TransferReportExporter exporter = new(logger);
        await exporter.ExportAsync(path, new(Array.Empty<TransferItemResult>(), "New report"));
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal("New report", document.RootElement.GetProperty("Report").GetProperty("Warning").GetString());
        string journal = Path.Combine(root, "history.jsonl");
        await Assert.ThrowsAsync<OrganizationException>(() => exporter.ExportAsync(journal, new(Array.Empty<TransferItemResult>())));
        Assert.False(File.Exists(journal));
    }

    public void Dispose()
    {
        logger.Dispose();
        Directory.Delete(root, recursive: true);
    }
}
