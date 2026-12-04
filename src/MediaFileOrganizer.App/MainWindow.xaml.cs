using MediaFileOrganizer.Infrastructure;
using MediaFileOrganizer.Presentation;
using MediaFileOrganizer.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using Windows.Graphics;
using Windows.Storage.Pickers;

namespace MediaFileOrganizer.App;

public sealed partial class MainWindow : Window
{
    public FolderPreviewViewModel ViewModel { get; } = new();
    public MediaInspectionViewModel Inspection { get; } = new(new MediaMetadataReader(Log.Logger));
    public OrganizationViewModel Organizer { get; }

    public MainWindow()
    {
        Organizer = new(new MediaOrganizer(new MediaMetadataReader(Log.Logger), Log.Logger), ConfirmMoveAsync);
        InitializeComponent();
        Title = "Media File Organizer";
        AppWindow.Resize(new SizeInt32(960, 800));
    }

    private async void BrowseSource_Click(object sender, RoutedEventArgs args) => await BrowseFolderAsync(source: true);

    private async void BrowseDestination_Click(object sender, RoutedEventArgs args) => await BrowseFolderAsync(source: false);

    private async Task<bool> ConfirmMoveAsync(int fileCount)
    {
        ContentDialog dialog = new()
        {
            XamlRoot = ((FrameworkElement)Content).XamlRoot,
            Title = $"Move {fileCount} ready files?",
            Content = "Each source will be permanently removed after its destination is copied and verified. This does not use the Recycle Bin and cannot be undone here. "
                + "Keep a separate backup. Files with additional data streams, encryption, read-only attributes, or unsupported filesystem behavior will not be moved. "
                + "Filesystem timestamps and permissions are not cloned. Cancellation keeps completed moves; it does not restore their originals.",
            PrimaryButtonText = "Move and remove originals",
            CloseButtonText = "Keep originals",
            DefaultButton = ContentDialogButton.Close
        };

        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (System.Runtime.InteropServices.COMException exception)
        {
            Log.Warning("Move confirmation failed: {ExceptionType}", exception.GetType().Name);
            throw new OrganizationException("Move confirmation could not be displayed. No files were changed.");
        }
    }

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
