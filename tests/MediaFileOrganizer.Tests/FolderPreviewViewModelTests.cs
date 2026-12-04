using MediaFileOrganizer.Core;
using MediaFileOrganizer.Presentation;

namespace MediaFileOrganizer.Tests;

public class FolderPreviewViewModelTests
{
    [Fact]
    public void StartsWithAValidSample()
    {
        FolderPreviewViewModel viewModel = new();

        Assert.Equal(@"2026\12\04", viewModel.RelativeFolder);
        Assert.False(viewModel.HasValidationError);
        Assert.Empty(viewModel.ValidationMessage);
    }

    [Fact]
    public void OffersEveryLayoutExactlyOnce()
    {
        Assert.Equal(Enum.GetValues<FolderLayout>(), FolderPreviewViewModel.Layouts.Select(option => option.Layout));
        Assert.All(FolderPreviewViewModel.Layouts, option => Assert.False(string.IsNullOrWhiteSpace(option.Label)));
    }

    [Theory]
    [InlineData(-12)]
    [InlineData(0)]
    [InlineData(14)]
    public void PreservesRecordedDateRegardlessOfOffset(int offsetHours)
    {
        FolderPreviewViewModel viewModel = new()
        {
            CaptureDate = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(offsetHours)),
            CaptureTime = new TimeSpan(0, 30, 0),
            SelectedLayout = new(FolderLayout.DateTime, "Date and time")
        };

        Assert.Equal("2026-01-01_00-30-00", viewModel.RelativeFolder);
    }

    [Theory]
    [InlineData(nameof(FolderPreviewViewModel.CaptureDate))]
    [InlineData(nameof(FolderPreviewViewModel.CaptureTime))]
    [InlineData(nameof(FolderPreviewViewModel.SelectedLayout))]
    public void ChangesNotifyAllDependentProperties(string propertyName)
    {
        FolderPreviewViewModel viewModel = new();
        List<string?> notifications = [];
        viewModel.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        switch (propertyName)
        {
            case nameof(FolderPreviewViewModel.CaptureDate):
                viewModel.CaptureDate = new DateTimeOffset(2024, 2, 29, 0, 0, 0, TimeSpan.Zero);
                break;
            case nameof(FolderPreviewViewModel.CaptureTime):
                viewModel.CaptureTime = TimeSpan.Zero;
                break;
            case nameof(FolderPreviewViewModel.SelectedLayout):
                viewModel.SelectedLayout = FolderPreviewViewModel.Layouts[0];
                break;
        }

        Assert.Contains(propertyName, notifications);
        Assert.Contains(nameof(FolderPreviewViewModel.RelativeFolder), notifications);
        Assert.Contains(nameof(FolderPreviewViewModel.ValidationMessage), notifications);
        Assert.Contains(nameof(FolderPreviewViewModel.HasValidationError), notifications);
    }

    [Theory]
    [InlineData("date")]
    [InlineData("time")]
    [InlineData("layout")]
    public void MissingInputShowsAnErrorInsteadOfAPreview(string input)
    {
        FolderPreviewViewModel viewModel = new();
        switch (input)
        {
            case "date":
                viewModel.CaptureDate = null;
                break;
            case "time":
                viewModel.CaptureTime = null;
                break;
            case "layout":
                viewModel.SelectedLayout = null;
                break;
        }

        Assert.True(viewModel.HasValidationError);
        Assert.Contains(input, viewModel.ValidationMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(viewModel.RelativeFolder);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(86400)]
    public void RejectsTimeOutsideASingleDay(int seconds)
    {
        FolderPreviewViewModel viewModel = new() { CaptureTime = TimeSpan.FromSeconds(seconds) };

        Assert.True(viewModel.HasValidationError);
        Assert.Empty(viewModel.RelativeFolder);
    }

    [Theory]
    [InlineData(0, "2026-12-04_00-00-00")]
    [InlineData(86399, "2026-12-04_23-59-59")]
    public void AcceptsTimeBoundaries(int seconds, string expected)
    {
        FolderPreviewViewModel viewModel = new()
        {
            CaptureTime = TimeSpan.FromSeconds(seconds),
            SelectedLayout = new(FolderLayout.DateTime, "Date and time")
        };

        Assert.False(viewModel.HasValidationError);
        Assert.Equal(expected, viewModel.RelativeFolder);
    }

    [Fact]
    public void RejectsAnUnsupportedLayout()
    {
        FolderPreviewViewModel viewModel = new() { SelectedLayout = new((FolderLayout)999, "Unsupported") };

        Assert.True(viewModel.HasValidationError);
        Assert.Equal("Select a supported folder layout.", viewModel.ValidationMessage);
        Assert.Empty(viewModel.RelativeFolder);
    }

    [Fact]
    public void RestoresPreviewAfterValidationError()
    {
        FolderPreviewViewModel viewModel = new() { CaptureDate = null };
        Assert.True(viewModel.HasValidationError);

        viewModel.CaptureDate = new DateTimeOffset(2024, 2, 29, 0, 0, 0, TimeSpan.Zero);

        Assert.False(viewModel.HasValidationError);
        Assert.Empty(viewModel.ValidationMessage);
        Assert.Equal(@"2024\02\29", viewModel.RelativeFolder);
    }
}
