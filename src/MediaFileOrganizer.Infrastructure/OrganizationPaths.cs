using System.Globalization;
using MediaFileOrganizer.Core;

namespace MediaFileOrganizer.Infrastructure;

internal static class OrganizationPaths
{
    public const int MaximumNameSuffix = 1000;

    public static OrganizationOptions Validate(OrganizationOptions options)
    {
        if (!Enum.IsDefined(options.Layout))
        {
            throw new OrganizationException("Select a supported folder layout.");
        }

        if (!Enum.IsDefined(options.ConflictPolicy))
        {
            throw new OrganizationException("Select a supported conflict policy.");
        }

        string source = Normalize(options.SourceFolder);
        string destination = Normalize(options.DestinationFolder);
        if (!Directory.Exists(source))
        {
            throw new OrganizationException("The source folder does not exist or is unavailable.");
        }

        if (IsWithin(source, destination))
        {
            throw new OrganizationException("The destination must not equal or contain the source folder.");
        }

        EnsureNoLinks(source);
        EnsureNoLinks(destination);
        if (File.Exists(destination))
        {
            throw new OrganizationException("The destination path is an existing file, not a folder.");
        }

        return new(source, destination, options.Layout, options.ConflictPolicy);
    }

    public static string Destination(OrganizationOptions options, string sourcePath, CaptureTimestamp timestamp, int nameSuffix = 0)
    {
        if (nameSuffix < 0 || nameSuffix > MaximumNameSuffix || (nameSuffix != 0 && options.ConflictPolicy != ConflictPolicy.KeepBoth))
            throw new OrganizationException("The filename does not match the selected conflict policy. Generate a new preview.");

        string name = nameSuffix == 0 ? Path.GetFileName(sourcePath)
            : $"{Path.GetFileNameWithoutExtension(sourcePath)} ({nameSuffix.ToString(CultureInfo.InvariantCulture)}){Path.GetExtension(sourcePath)}";
        return Path.Combine(options.DestinationFolder, FolderLayoutFormatter.Format(timestamp.RecordedDateTime, options.Layout), name);
    }

    public static bool IsWithin(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public static bool IsNetworkPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal)
        || new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network;

    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
            || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw new OrganizationException("Enter fully qualified source and destination folder paths. Device paths are not supported.");
        }

        string relative = path[Path.GetPathRoot(path)!.Length..];
        if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => segment is not ("." or "..") && (segment.EndsWith(' ') || segment.EndsWith('.') || segment.Contains(':'))))
        {
            throw new OrganizationException("Paths with trailing dots, trailing spaces, or alternate data streams are not supported.");
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    public static void EnsureNoLinks(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new OrganizationException("Symbolic links, junctions, and other reparse points are not supported. Choose ordinary local folders and files.");
                }
            }
            catch (FileNotFoundException)
            {
                // New destination folders are allowed; existing ancestors must still be checked.
            }
            catch (DirectoryNotFoundException)
            {
                // A destination hierarchy may not exist yet.
            }
        }
    }

    public static bool IsExpectedFileError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
