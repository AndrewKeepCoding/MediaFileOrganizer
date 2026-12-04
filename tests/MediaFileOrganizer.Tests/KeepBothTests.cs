using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MediaFileOrganizer.Core;
using MediaFileOrganizer.Infrastructure;
using Serilog;

namespace MediaFileOrganizer.Tests;

public sealed class KeepBothTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "MediaFileOrganizer.Tests", Guid.NewGuid().ToString("N"));
    private readonly Serilog.Core.Logger logger = new LoggerConfiguration().CreateLogger();
    private string Source => Path.Combine(root, "source");
    private string Destination => Path.Combine(root, "destination");
    private OrganizationOptions Options => new(Source, Destination, FolderLayout.YearMonthDay, ConflictPolicy.KeepBoth);
    private MediaOrganizer Organizer => new(new MediaMetadataReader(logger), logger);
    private string Target(string name) => Path.Combine(Destination, "2024", "02", "29", name);

    public KeepBothTests() => Directory.CreateDirectory(Source);

    [Theory]
    [InlineData(".jpg", false)]
    [InlineData(".tif", false)]
    [InlineData(".heic", false)]
    [InlineData(".mp4", false)]
    [InlineData(".MOV", false)]
    [InlineData(".jpg", true)]
    [InlineData(".tif", true)]
    [InlineData(".heic", true)]
    [InlineData(".mp4", true)]
    [InlineData(".MOV", true)]
    public async Task NumberedCopyOrMovePreservesExistingFilesAndUsesExactPreviewPath(string extension, bool move)
    {
        byte[] bytes = extension switch
        {
            ".jpg" => SyntheticExifFixture.Jpeg(SyntheticExifFixture.Tiff()),
            ".tif" => SyntheticExifFixture.Tiff(),
            ".heic" => SyntheticIsoFixture.Heif(),
            _ => SyntheticIsoFixture.Movie("2024-02-29T23:59:58+09:00")
        };
        string source = Write(Path.Combine(Source, "my.photo" + extension), bytes);
        string existing = Write(Target("my.photo" + extension), [42]);

        OrganizationPlan plan = await Organizer.PreviewAsync(Options);

        OrganizationPlanItem item = Assert.Single(plan.Items);
        Assert.Equal(ConflictPolicy.KeepBoth, plan.Options.ConflictPolicy);
        Assert.Equal(1, item.NameSuffix);
        Assert.Equal(1, plan.RenamedCount);
        Assert.Equal(Target("my.photo (1)" + extension), item.DestinationPath);
        Assert.Equal(PlanItemStatus.Ready, item.Status);
        Assert.False(File.Exists(item.DestinationPath));
        Assert.Equal(bytes, File.ReadAllBytes(source));

        TransferReport report = move ? await Organizer.MoveAsync(plan) : await Organizer.CopyAsync(plan);

        TransferItemResult result = Assert.Single(report.Items);
        Assert.Equal(move ? TransferItemStatus.Moved : TransferItemStatus.Copied, result.Status);
        Assert.Equal(item.DestinationPath, result.DestinationPath);
        Assert.Equal(bytes, File.ReadAllBytes(result.DestinationPath!));
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(existing));
        Assert.Equal(!move, File.Exists(source));
        Assert.Empty(Directory.GetFiles(Destination, ".mfo-*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task DuplicateAllocationIsStableCaseInsensitiveAndReservesNaturalNames()
    {
        string first = Write(Path.Combine(Source, "a", "photo.tif"), SyntheticExifFixture.Tiff());
        string second = Write(Path.Combine(Source, "b", "PHOTO.TIF"), SyntheticExifFixture.Tiff());
        string natural = Write(Path.Combine(Source, "c", "photo (1).tif"), SyntheticExifFixture.Tiff());

        OrganizationPlan plan = await Organizer.PreviewAsync(Options);
        OrganizationPlan repeated = await Organizer.PreviewAsync(Options);

        Assert.Equal(plan.Items, repeated.Items);
        Assert.Equal(3, plan.ReadyCount);
        Assert.Equal(1, plan.RenamedCount);
        Assert.Equal(Target("photo.tif"), plan.Items.Single(item => item.SourcePath == first).DestinationPath);
        Assert.Equal(Target("PHOTO (2).TIF"), plan.Items.Single(item => item.SourcePath == second).DestinationPath);
        Assert.Equal(Target("photo (1).tif"), plan.Items.Single(item => item.SourcePath == natural).DestinationPath);
        Assert.False(Directory.Exists(Destination));
        Assert.Equal(3, (await Organizer.CopyAsync(plan)).CopiedCount);
        Assert.Equal(3, Directory.GetFiles(Destination, "*", SearchOption.AllDirectories).Length);
    }

    [Theory]
    [InlineData(FolderLayout.Year, "2024")]
    [InlineData(FolderLayout.YearMonth, @"2024\02")]
    [InlineData(FolderLayout.YearMonthDay, @"2024\02\29")]
    [InlineData(FolderLayout.Date, "2024-02-29")]
    [InlineData(FolderLayout.DateTime, "2024-02-29_23-59-58")]
    public async Task NumberingHonorsEveryLayoutAndUsesInvariantDigits(FolderLayout layout, string folder)
    {
        Write(Path.Combine(Source, "photo (7).tif"), SyntheticExifFixture.Tiff());
        string existing = Write(Path.Combine(Destination, folder, "photo (7).tif"), [7]);
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            OrganizationPlan plan = await Organizer.PreviewAsync(Options with { Layout = layout });
            string expected = Path.Combine(Destination, folder, "photo (7) (1).tif");
            Assert.Equal(expected, Assert.Single(plan.Items).DestinationPath);
            Assert.Equal(1, (await Organizer.CopyAsync(plan)).CopiedCount);
            Assert.Equal(SyntheticExifFixture.Tiff(), File.ReadAllBytes(expected));
            Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(existing));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public async Task ExistingNumberedFilesAndDirectoriesAreNotReplaced()
    {
        Write(Path.Combine(Source, "photo.tif"), SyntheticExifFixture.Tiff());
        Write(Target("photo.tif"), [1]);
        Directory.CreateDirectory(Target("photo (1).tif"));
        Write(Target("PHOTO (2).TIF"), [2]);

        OrganizationPlan plan = await Organizer.PreviewAsync(Options);
        Assert.Equal(Target("photo (3).tif"), Assert.Single(plan.Items).DestinationPath);
        Assert.Equal(1, (await Organizer.CopyAsync(plan)).CopiedCount);
        Assert.True(Directory.Exists(Target("photo (1).tif")));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Target("photo.tif")));
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(Target("PHOTO (2).TIF")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewConflictsFailWithoutSelectingAnotherNameOrRemovingSource(bool move)
    {
        string source = Write(Path.Combine(Source, "photo.tif"), SyntheticExifFixture.Tiff());
        Write(Target("photo.tif"), [1]);
        OrganizationPlan plan = await Organizer.PreviewAsync(Options);
        string selected = Assert.Single(plan.Items).DestinationPath!;
        Write(selected, [99]);

        TransferReport report = move ? await Organizer.MoveAsync(plan) : await Organizer.CopyAsync(plan);

        Assert.Equal(1, report.FailedCount);
        Assert.Equal(0, report.MovedCount);
        Assert.Equal(0, report.CopiedCount);
        Assert.Equal(new byte[] { 99 }, File.ReadAllBytes(selected));
        Assert.Equal(SyntheticExifFixture.Tiff(), File.ReadAllBytes(source));
        Assert.False(File.Exists(Target("photo (2).tif")));
    }

    [Fact]
    public async Task OriginalNameBecomingAvailableDoesNotChangeApprovedDestination()
    {
        Write(Path.Combine(Source, "photo.tif"), SyntheticExifFixture.Tiff());
        string original = Write(Target("photo.tif"), [1]);
        OrganizationPlan plan = await Organizer.PreviewAsync(Options);
        File.Delete(original);

        TransferReport report = await Organizer.CopyAsync(plan);

        Assert.Equal(Target("photo (1).tif"), Assert.Single(report.Items).DestinationPath);
        Assert.Equal(1, report.CopiedCount);
        Assert.False(File.Exists(original));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LatePublicationConflictCannotOverwriteOrDeleteAndCleansItsTemporaryCopy(bool move)
    {
        string source = Write(Path.Combine(Source, "photo.tif"), SyntheticExifFixture.Tiff());
        Write(Target("photo.tif"), [1]);
        OrganizationPlan plan = await Organizer.PreviewAsync(Options);
        string selected = Assert.Single(plan.Items).DestinationPath!;
        TransferJournalStore store = new(Path.Combine(root, "journals"), logger);
        bool injected = false;
        MediaOrganizer organizer = new(new MediaMetadataReader(logger), logger, new CallbackStore(store, update =>
        {
            if (update.Stage != JournalStage.CopyStarting) return;
            Write(selected, [99]);
            injected = true;
        }));

        TransferReport report = move ? await organizer.MoveAsync(plan) : await organizer.CopyAsync(plan);

        Assert.True(injected);
        Assert.Equal(1, report.FailedCount);
        Assert.Equal(new byte[] { 99 }, File.ReadAllBytes(selected));
        Assert.Equal(SyntheticExifFixture.Tiff(), File.ReadAllBytes(source));
        Assert.Empty(Directory.GetFiles(Destination, ".mfo-*.tmp", SearchOption.AllDirectories));
        Assert.False(File.Exists(Target("photo (2).tif")));
        Assert.Equal(1, Assert.Single(await store.ReadAsync()).Report.FailedCount);
    }

    [Theory]
    [InlineData(-1, ConflictPolicy.KeepBoth)]
    [InlineData(1001, ConflictPolicy.KeepBoth)]
    [InlineData(1, ConflictPolicy.Skip)]
    [InlineData(0, (ConflictPolicy)999)]
    public async Task InvalidPolicyOrSuffixCannotWriteOrDelete(int suffix, ConflictPolicy policy)
    {
        string source = Write(Path.Combine(Source, "photo.tif"), SyntheticExifFixture.Tiff());
        OrganizationPlan plan = await Organizer.PreviewAsync(Options);
        OrganizationPlanItem item = plan.Items[0] with { NameSuffix = suffix };

        TransferReport report = await Organizer.MoveAsync(plan with { Options = Options with { ConflictPolicy = policy }, Items = new[] { item } });

        Assert.Equal(1, report.FailedCount);
        Assert.False(Directory.Exists(Destination));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task AlteredNumberedPathCannotEscapeTheApprovedNamingRule()
    {
        string source = Write(Path.Combine(Source, "photo.tif"), SyntheticExifFixture.Tiff());
        Write(Target("photo.tif"), [1]);
        OrganizationPlan plan = await Organizer.PreviewAsync(Options);
        OrganizationPlanItem item = plan.Items[0] with { DestinationPath = Target("unrelated.tif") };

        TransferReport report = await Organizer.MoveAsync(plan with { Items = new[] { item } });

        Assert.Equal(1, report.FailedCount);
        Assert.False(File.Exists(item.DestinationPath));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task LastSupportedSuffixWorksAndExhaustionIsAnExplicitConflict()
    {
        string source = Write(Path.Combine(Source, "photo.tif"), SyntheticExifFixture.Tiff());
        Write(Target("photo.tif"), [1]);
        for (int suffix = 1; suffix < 1000; suffix++) Directory.CreateDirectory(Target($"photo ({suffix}).tif"));

        OrganizationPlan last = await Organizer.PreviewAsync(Options);
        Assert.Equal(1000, Assert.Single(last.Items).NameSuffix);
        Assert.Equal(1, (await Organizer.CopyAsync(last)).CopiedCount);
        Assert.Equal(SyntheticExifFixture.Tiff(), File.ReadAllBytes(Target("photo (1000).tif")));

        OrganizationPlan exhausted = await Organizer.PreviewAsync(Options);
        Assert.Equal(0, exhausted.ReadyCount);
        Assert.Equal(0, exhausted.RenamedCount);
        Assert.Equal(PlanItemStatus.Conflict, Assert.Single(exhausted.Items).Status);
        Assert.Contains("1,000-suffix limit", exhausted.Items[0].Message);
        Assert.Equal(1, (await Organizer.MoveAsync(exhausted)).SkippedCount);
        Assert.Equal(SyntheticExifFixture.Tiff(), File.ReadAllBytes(source));
        Assert.False(File.Exists(Target("photo (1001).tif")));
    }

    [Fact]
    public async Task UncontestedNamesStayUnchangedAndRenamesRetainDateWarnings()
    {
        Write(Path.Combine(Source, "original.tif"), SyntheticExifFixture.Tiff());
        Write(Path.Combine(Source, "scanned.tif"), SyntheticExifFixture.Tiff(original: null, offset: null, digitized: "2024:02:29 23:59:58"));
        Write(Target("scanned.tif"), [1]);

        OrganizationPlan plan = await Organizer.PreviewAsync(Options);

        OrganizationPlanItem original = plan.Items.Single(item => item.SourcePath.EndsWith("original.tif", StringComparison.Ordinal));
        Assert.Equal(0, original.NameSuffix);
        Assert.Equal(Target("original.tif"), original.DestinationPath);
        OrganizationPlanItem scanned = plan.Items.Single(item => item.NameSuffix == 1);
        Assert.Contains("scanning or digitization date", scanned.Message);
        Assert.Contains("Keep both", scanned.Message);
    }

    [Fact]
    public async Task JournalsAndExportsRetainNumberedPathsAndPolicy()
    {
        Write(Path.Combine(Source, "photo.tif"), SyntheticExifFixture.Tiff());
        Write(Target("photo.tif"), [1]);
        TransferJournalStore store = new(Path.Combine(root, "journals"), logger);
        MediaOrganizer organizer = new(new MediaMetadataReader(logger), logger, store);
        OrganizationPlan plan = await organizer.PreviewAsync(Options);
        TransferReport report = await organizer.CopyAsync(plan);

        SavedTransfer saved = Assert.Single(await store.ReadAsync());
        Assert.True(saved.Completed);
        Assert.Equal(ConflictPolicy.KeepBoth, saved.Header!.Plan.Options.ConflictPolicy);
        Assert.Equal(1, saved.Header.Plan.Items[0].NameSuffix);
        Assert.Equal(Target("photo (1).tif"), saved.Report.Items[0].DestinationPath);
        string export = Path.Combine(root, "report.json");
        await new TransferReportExporter(logger).ExportAsync(export, report);
        using JsonDocument json = JsonDocument.Parse(File.ReadAllBytes(export));
        Assert.Equal(Target("photo (1).tif"), json.RootElement.GetProperty("Report").GetProperty("Items")[0].GetProperty("DestinationPath").GetString());
    }

    [Fact]
    public async Task OlderJournalsWithoutConflictFieldsStillLoadAsSkipPolicy()
    {
        Write(Path.Combine(Source, "photo.tif"), SyntheticExifFixture.Tiff());
        OrganizationPlan plan = await Organizer.PreviewAsync(Options with { ConflictPolicy = ConflictPolicy.Skip });
        TransferJournalHeader header = new(1, Guid.NewGuid(), DateTimeOffset.UtcNow, false, plan);
        JsonNode json = JsonSerializer.SerializeToNode(header, new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } })!;
        json["Plan"]!["Options"]!.AsObject().Remove("ConflictPolicy");
        json["Plan"]!["Items"]![0]!.AsObject().Remove("NameSuffix");
        string journals = Path.Combine(root, "journals");
        Write(Path.Combine(journals, "old.jsonl"), System.Text.Encoding.UTF8.GetBytes(json.ToJsonString() + "\n"));

        SavedTransfer saved = Assert.Single(await new TransferJournalStore(journals, logger).ReadAsync());

        Assert.NotNull(saved.Header);
        Assert.Equal(ConflictPolicy.Skip, saved.Header.Plan.Options.ConflictPolicy);
        Assert.Equal(0, saved.Header.Plan.Items[0].NameSuffix);
        Assert.Equal(1, saved.Report.NeedsReviewCount);
        Assert.DoesNotContain("unsupported format", saved.Report.Warning!);
    }

    private static string Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        logger.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private sealed class CallbackStore(ITransferJournalStore inner, Action<TransferJournalUpdate> action) : ITransferJournalStore
    {
        public ITransferJournal Begin(OrganizationPlan plan, bool move) => new CallbackJournal(inner.Begin(plan, move), action);
        public Task<IReadOnlyList<SavedTransfer>> ReadAsync(CancellationToken cancellationToken = default) => inner.ReadAsync(cancellationToken);
    }

    private sealed class CallbackJournal(ITransferJournal inner, Action<TransferJournalUpdate> action) : ITransferJournal
    {
        public void Append(TransferJournalUpdate update)
        {
            inner.Append(update);
            action(update);
        }
        public void Dispose() => inner.Dispose();
    }
}
