using System.Globalization;

namespace MediaFileOrganizer.Core;

public static class FolderLayoutFormatter
{
    // The caller supplies recorded wall-clock time; formatting never converts timezones.
    public static string Format(DateTime capturedAt, FolderLayout layout)
    {
        string format = layout switch
        {
            FolderLayout.Year => "yyyy",
            FolderLayout.YearMonth => @"yyyy\\MM",
            FolderLayout.YearMonthDay => @"yyyy\\MM\\dd",
            FolderLayout.Date => "yyyy-MM-dd",
            FolderLayout.DateTime => "yyyy-MM-dd_HH-mm-ss",
            _ => throw new ArgumentOutOfRangeException(nameof(layout), layout, "Unknown folder layout.")
        };

        return capturedAt.ToString(format, CultureInfo.InvariantCulture);
    }
}
