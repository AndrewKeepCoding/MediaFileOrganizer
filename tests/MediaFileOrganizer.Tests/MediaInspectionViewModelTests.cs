using MediaFileOrganizer.Core;
using MediaFileOrganizer.Presentation;

namespace MediaFileOrganizer.Tests;

public class MediaInspectionViewModelTests
{
    private static readonly MediaMetadataResult Success = new(
        MetadataReadStatus.Success,
        new(new DateTime(2024, 2, 29, 23, 59, 58), TimeSpan.FromHours(9), CaptureDateSource.ExifOriginal),
        "Using EXIF DateTimeOriginal.");

    [Fact]
    public void EmptyPathDisablesInspection()
    {
        MediaInspectionViewModel viewModel = new(new StubReader());

        Assert.False(viewModel.InspectCommand.CanExecute(null));
        viewModel.FilePath = "   ";
        Assert.False(viewModel.InspectCommand.CanExecute(null));
        viewModel.FilePath = @"C:\Photos\sample.jpg";
        Assert.True(viewModel.InspectCommand.CanExecute(null));
        Assert.False(viewModel.InspectCancelCommand.CanExecute(null));
    }

    [Fact]
    public async Task InspectionShowsDateOffsetSourceAndFolder()
    {
        StubReader reader = new();
        MediaInspectionViewModel viewModel = new(reader) { FilePath = @"C:\Photos\sample.jpg" };
        List<string?> notifications = [];
        viewModel.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        await viewModel.InspectCommand.ExecuteAsync(null);

        Assert.Equal(viewModel.FilePath, reader.LastPath);
        Assert.Same(Success, viewModel.Result);
        Assert.Equal("2024-02-29 23:59:58 +09:00", viewModel.CaptureDateText);
        Assert.Equal(@"2024\02\29", viewModel.RelativeFolder);
        Assert.Equal(Success.Message, viewModel.StatusMessage);
        Assert.Contains(nameof(viewModel.CaptureDateText), notifications);
        Assert.Contains(nameof(viewModel.RelativeFolder), notifications);
    }

    [Theory]
    [InlineData(FolderLayout.Year, "2024")]
    [InlineData(FolderLayout.YearMonth, @"2024\02")]
    [InlineData(FolderLayout.YearMonthDay, @"2024\02\29")]
    [InlineData(FolderLayout.Date, "2024-02-29")]
    [InlineData(FolderLayout.DateTime, "2024-02-29_23-59-58")]
    public async Task ChangingLayoutUpdatesInspectedFolderWithoutReadingAgain(FolderLayout layout, string expected)
    {
        StubReader reader = new();
        MediaInspectionViewModel viewModel = new(reader) { FilePath = "sample.jpg" };
        await viewModel.InspectCommand.ExecuteAsync(null);

        viewModel.SelectedLayout = new(layout, layout.ToString());

        Assert.Equal(expected, viewModel.RelativeFolder);
        Assert.Equal(1, reader.CallCount);
    }

    [Theory]
    [InlineData(-210, "2024-02-29 23:59:58 -03:30")]
    [InlineData(0, "2024-02-29 23:59:58 +00:00")]
    [InlineData(null, "2024-02-29 23:59:58 (timezone unknown)")]
    public async Task FormatsOffsetsWithoutInventingTimezone(int? minutes, string expected)
    {
        CaptureTimestamp timestamp = Success.Timestamp! with { UtcOffset = minutes is { } value ? TimeSpan.FromMinutes(value) : null };
        StubReader reader = new() { Response = Success with { Timestamp = timestamp } };
        MediaInspectionViewModel viewModel = new(reader) { FilePath = "sample.jpg" };

        await viewModel.InspectCommand.ExecuteAsync(null);

        Assert.Equal(expected, viewModel.CaptureDateText);
        Assert.Equal(@"2024\02\29", viewModel.RelativeFolder);
    }

    [Fact]
    public async Task ChangingPathClearsPreviousResults()
    {
        MediaInspectionViewModel viewModel = new(new StubReader()) { FilePath = "first.jpg" };
        await viewModel.InspectCommand.ExecuteAsync(null);

        viewModel.FilePath = "second.jpg";

        Assert.Null(viewModel.Result);
        Assert.Empty(viewModel.CaptureDateText);
        Assert.Empty(viewModel.RelativeFolder);
        Assert.Contains("selection changed", viewModel.StatusMessage);
    }

    [Theory]
    [InlineData(MetadataReadStatus.MissingCaptureDate)]
    [InlineData(MetadataReadStatus.InvalidMetadata)]
    [InlineData(MetadataReadStatus.UnsupportedFormat)]
    [InlineData(MetadataReadStatus.FileUnavailable)]
    public async Task FailedReadClearsPreviousSuccessAndShowsReason(MetadataReadStatus status)
    {
        StubReader reader = new();
        MediaInspectionViewModel viewModel = new(reader) { FilePath = "sample.jpg" };
        await viewModel.InspectCommand.ExecuteAsync(null);
        reader.Response = new(status, null, "Explicit read failure.");

        await viewModel.InspectCommand.ExecuteAsync(null);

        Assert.Equal(status, viewModel.Result!.Status);
        Assert.Equal("Explicit read failure.", viewModel.StatusMessage);
        Assert.Empty(viewModel.RelativeFolder);
        Assert.Empty(viewModel.CaptureDateText);
    }

    [Fact]
    public async Task LateResultsForChangedPathAreDiscarded()
    {
        TaskCompletionSource<MediaMetadataResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StubReader reader = new() { Pending = completion.Task };
        MediaInspectionViewModel viewModel = new(reader) { FilePath = "first.jpg" };
        Task inspection = viewModel.InspectCommand.ExecuteAsync(null);
        Assert.True(viewModel.InspectCommand.IsRunning);
        Assert.False(viewModel.InspectCommand.CanExecute(null));

        viewModel.FilePath = "second.jpg";
        completion.SetResult(Success);
        await inspection;

        Assert.Null(viewModel.Result);
        Assert.Empty(viewModel.RelativeFolder);
        Assert.Contains("selection changed", viewModel.StatusMessage);
        Assert.True(viewModel.InspectCommand.CanExecute(null));
    }

    [Fact]
    public async Task CancellationDiscardsEvenASuccessfulLateRead()
    {
        TaskCompletionSource<MediaMetadataResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        StubReader reader = new() { Pending = completion.Task };
        MediaInspectionViewModel viewModel = new(reader) { FilePath = "sample.jpg" };
        Task inspection = viewModel.InspectCommand.ExecuteAsync(null);
        Assert.True(viewModel.InspectCancelCommand.CanExecute(null));

        viewModel.InspectCancelCommand.Execute(null);
        Assert.True(reader.Token.IsCancellationRequested);
        completion.SetResult(Success);
        await inspection;

        Assert.Null(viewModel.Result);
        Assert.Empty(viewModel.RelativeFolder);
        Assert.Equal("Inspection cancelled. No files were changed.", viewModel.StatusMessage);
        Assert.False(viewModel.InspectCommand.IsRunning);
        Assert.False(viewModel.InspectCancelCommand.CanExecute(null));
    }

    private sealed class StubReader : IMediaMetadataReader
    {
        public MediaMetadataResult Response { get; set; } = Success;
        public Task<MediaMetadataResult>? Pending { get; init; }
        public string? LastPath { get; private set; }
        public int CallCount { get; private set; }
        public CancellationToken Token { get; private set; }

        public Task<MediaMetadataResult> ReadAsync(string path, CancellationToken cancellationToken = default)
        {
            LastPath = path;
            CallCount++;
            Token = cancellationToken;
            return Pending ?? Task.FromResult(Response);
        }
    }
}
