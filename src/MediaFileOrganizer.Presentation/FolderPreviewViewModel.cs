using CommunityToolkit.Mvvm.ComponentModel;
using MediaFileOrganizer.Core;

namespace MediaFileOrganizer.Presentation;

public partial class FolderPreviewViewModel : ObservableObject
{
    public static IReadOnlyList<FolderLayoutOption> Layouts { get; } = Array.AsReadOnly<FolderLayoutOption>(
    [
        new(FolderLayout.Year, "Year"),
        new(FolderLayout.YearMonth, "Year / Month"),
        new(FolderLayout.YearMonthDay, "Year / Month / Date"),
        new(FolderLayout.Date, "Date"),
        new(FolderLayout.DateTime, "Date and time")
    ]);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RelativeFolder), nameof(ValidationMessage), nameof(HasValidationError))]
    private DateTimeOffset? captureDate = new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RelativeFolder), nameof(ValidationMessage), nameof(HasValidationError))]
    private TimeSpan? captureTime = new TimeSpan(14, 30, 25);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RelativeFolder), nameof(ValidationMessage), nameof(HasValidationError))]
    private FolderLayoutOption? selectedLayout = Layouts[2];

    public string ValidationMessage
    {
        get
        {
            if (CaptureDate is null)
            {
                return "Select a sample capture date.";
            }

            if (CaptureTime is not { } time || time < TimeSpan.Zero || time >= TimeSpan.FromDays(1))
            {
                return "Select a sample capture time between 00:00:00 and 23:59:59.";
            }

            if (SelectedLayout is null || !Enum.IsDefined(SelectedLayout.Layout))
            {
                return "Select a supported folder layout.";
            }

            return string.Empty;
        }
    }

    public bool HasValidationError => ValidationMessage.Length > 0;

    public string RelativeFolder
    {
        get
        {
            if (HasValidationError)
            {
                return string.Empty;
            }

            DateTime recordedTime = CaptureDate!.Value.Date.Add(CaptureTime!.Value);
            return FolderLayoutFormatter.Format(recordedTime, SelectedLayout!.Layout);
        }
    }
}
