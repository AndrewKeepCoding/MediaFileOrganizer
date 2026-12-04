using MediaFileOrganizer.Infrastructure;
using MediaFileOrganizer.Presentation;
using Microsoft.UI.Xaml;
using Serilog;
using Windows.Graphics;
using Windows.Storage.Pickers;

namespace MediaFileOrganizer.App;

public sealed partial class MainWindow : Window
{
    public FolderPreviewViewModel ViewModel { get; } = new();
    public MediaInspectionViewModel Inspection { get; } = new(new ExifMediaMetadataReader(Log.Logger));
    public OrganizationViewModel Organizer { get; } = new(new MediaOrganizer(new ExifMediaMetadataReader(Log.Logger), Log.Logger));

    public MainWindow()
    {
        InitializeComponent();
        Title = "Media File Organizer";
        AppWindow.Resize(new SizeInt32(960, 800));
    }

    private async void BrowseSource_Click(object sender, RoutedEventArgs args) => await BrowseFolderAsync(source: true);

    private async void BrowseDestination_Click(object sender, RoutedEventArgs args) => await BrowseFolderAsync(source: false);

    private async Task BrowseFolderAsync(bool source)
    {
        try
        {
            FolderPicker picker = new();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            Windows.Storage.StorageFolder? folder = await picker.PickSingleFolderAsync();
            if (folder is null || Organizer.IsBusy) return;
            if (source) Organizer.SourceFolder = folder.Path;
            else Organizer.DestinationFolder = folder.Path;
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            Log.Warning("Folder picker failed: {ExceptionType}", exception.GetType().Name);
            Organizer.StatusMessage = "The folder picker could not open this location. Enter its full path instead.";
        }
    }
}
