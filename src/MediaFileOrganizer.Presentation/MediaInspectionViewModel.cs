using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MediaFileOrganizer.Core;

namespace MediaFileOrganizer.Presentation;

public partial class MediaInspectionViewModel(IMediaMetadataReader reader) : ObservableObject
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InspectCommand))]
    private string filePath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CaptureDateText), nameof(RelativeFolder))]
    private MediaMetadataResult? result;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RelativeFolder))]
    private FolderLayoutOption? selectedLayout = FolderPreviewViewModel.Layouts[2];

    [ObservableProperty]
    private string statusMessage = "Enter a JPEG, TIFF, HEIC/HEIF, MP4, or MOV path to inspect its capture date. Files are opened read-only.";

    public string CaptureDateText
    {
        get
        {
            if (Result?.Timestamp is not { } timestamp)
            {
                return string.Empty;
            }

            string date = timestamp.RecordedDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            if (timestamp.UtcOffset is not { } offset)
            {
                return $"{date} (timezone unknown)";
            }

            string sign = offset < TimeSpan.Zero ? "-" : "+";
            return $"{date} {sign}{offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture)}";
        }
    }

    public string RelativeFolder => Result is { Status: MetadataReadStatus.Success, Timestamp: { } timestamp }
        && SelectedLayout is { } layout && Enum.IsDefined(layout.Layout)
        ? FolderLayoutFormatter.Format(timestamp.RecordedDateTime, layout.Layout)
        : string.Empty;

    partial void OnFilePathChanged(string value)
    {
        Result = null;
        StatusMessage = "The file selection changed. Inspect it to see its capture date.";
    }

    private bool CanInspect() => !string.IsNullOrWhiteSpace(FilePath);

    [RelayCommand(CanExecute = nameof(CanInspect), IncludeCancelCommand = true)]
    private async Task InspectAsync(CancellationToken cancellationToken)
    {
        string path = FilePath;
        Result = null;
        StatusMessage = "Reading metadata... Cancellation takes effect after the current file read finishes.";
        try
        {
            MediaMetadataResult result = await reader.ReadAsync(path, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (FilePath != path)
            {
                return;
            }

            Result = result;
            StatusMessage = result.Message;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (FilePath == path)
            {
                StatusMessage = "Inspection cancelled. No files were changed.";
            }
        }
    }
}
