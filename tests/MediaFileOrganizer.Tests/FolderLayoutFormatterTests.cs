using System.Globalization;
using MediaFileOrganizer.Core;

namespace MediaFileOrganizer.Tests;

public class FolderLayoutFormatterTests
{
    [Theory]
    [InlineData(FolderLayout.Year, "2026")]
    [InlineData(FolderLayout.YearMonth, @"2026\12")]
    [InlineData(FolderLayout.YearMonthDay, @"2026\12\04")]
    [InlineData(FolderLayout.Date, "2026-12-04")]
    [InlineData(FolderLayout.DateTime, "2026-12-04_14-30-25")]
    public void FormatsEveryLayout(FolderLayout layout, string expected)
    {
        DateTime capturedAt = new(2026, 12, 4, 14, 30, 25);

        Assert.Equal(expected, FolderLayoutFormatter.Format(capturedAt, layout));
    }

    [Theory]
    [InlineData(2024, 2, 29, 0, 0, 0, "2024-02-29_00-00-00")]
    [InlineData(2025, 12, 31, 23, 59, 59, "2025-12-31_23-59-59")]
    [InlineData(2026, 1, 1, 0, 0, 0, "2026-01-01_00-00-00")]
    [InlineData(1, 1, 1, 0, 0, 0, "0001-01-01_00-00-00")]
    [InlineData(9999, 12, 31, 23, 59, 59, "9999-12-31_23-59-59")]
    public void HandlesCalendarBoundaries(int year, int month, int day, int hour, int minute, int second, string expected)
    {
        DateTime capturedAt = new(year, month, day, hour, minute, second);

        Assert.Equal(expected, FolderLayoutFormatter.Format(capturedAt, FolderLayout.DateTime));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("ja-JP")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    public void UsesInvariantGregorianDates(string cultureName)
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);

            Assert.Equal(@"2026\01\02", FolderLayoutFormatter.Format(new DateTime(2026, 1, 2), FolderLayout.YearMonthDay));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Local)]
    public void DoesNotConvertRecordedTime(DateTimeKind kind)
    {
        DateTime capturedAt = new(2026, 1, 1, 0, 30, 0, kind);

        Assert.Equal("2026-01-01_00-30-00", FolderLayoutFormatter.Format(capturedAt, FolderLayout.DateTime));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(int.MaxValue)]
    public void RejectsUnknownLayouts(int value)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => FolderLayoutFormatter.Format(new DateTime(2026, 12, 4), (FolderLayout)value));

        Assert.Equal("layout", exception.ParamName);
    }

    [Fact]
    public void EveryLayoutProducesASafeRelativeWindowsFolder()
    {
        foreach (FolderLayout layout in Enum.GetValues<FolderLayout>())
        {
            string folder = FolderLayoutFormatter.Format(new DateTime(2026, 12, 4, 14, 30, 25), layout);

            Assert.False(Path.IsPathRooted(folder));
            Assert.DoesNotContain("..", folder);
            Assert.DoesNotContain(folder, character => "<>:\"/|?*".Contains(character) || char.IsControl(character));
            Assert.All(folder.Split('\\'), segment => Assert.NotEmpty(segment));
        }
    }
}
