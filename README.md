# Media File Organizer

A local-first WinUI 3 app for organizing photos and videos into capture-date folders.

## Current status

The app supports **read-only JPEG/TIFF metadata inspection and folder-layout
previews**. Paste the full path to a `.jpg`, `.jpeg`, `.tif`, or `.tiff` file and
select **Inspect metadata** to see its recorded capture date, timezone status, and
relative destination folder. Extensions are case-insensitive. Inspection runs off
the UI thread; cancellation discards the result after the current parser call finishes.
Changing the path clears previous results and prevents stale results being displayed.

The sample date/time controls remain available below the inspection section. Their
time picker edits hours and minutes; inspected EXIF dates retain whole seconds.
This version does not scan folders, copy, move, or modify media files. HEIC and video
files currently return an explicit unsupported-format result.

| Layout | Example |
| --- | --- |
| Year | `2026` |
| Year / Month | `2026\12` |
| Year / Month / Date | `2026\12\04` |
| Date | `2026-12-04` |
| Date and time | `2026-12-04_14-30-25` |

Formatting uses the Gregorian calendar and recorded wall-clock time, without
timezone conversion, regardless of the user's display culture.

## Capture-date policy

- Prefer EXIF `DateTimeOriginal` with its matching `OffsetTimeOriginal` tag.
- Only when the original date tag is absent, use `DateTimeDigitized` and its own
  `OffsetTimeDigitized`. The UI explicitly warns that this may be a scanning date.
- Do not use EXIF modification dates or filesystem creation/modification dates.
- Missing offsets remain unknown. Never infer the computer's timezone or convert
  the recorded date to local time. Valid offsets range from -14:00 to +14:00.
- Invalid preferred dates, invalid offsets, conflicting same-priority EXIF blocks,
  and metadata parser errors block the preview rather than trigger a silent fallback.
- Date parsing uses the EXIF `yyyy:MM:dd HH:mm:ss` format. Subsecond tags are not
  used for these second-resolution folders.
- Unavailable files, unsupported formats, missing dates, and malformed metadata
  have distinct outcomes and user-facing explanations.

MetadataExtractor 2.9.3 (Apache-2.0) is used for JPEG/TIFF extraction. No external
executable is required. Its stable QuickTime reader parses offset-bearing dates
through `DateTime.Parse`, losing the recorded offset through local-time conversion;
it also reads movie-header timestamps as 32-bit fields. Video support is therefore
deliberately deferred until offset-preserving extraction and versioned headers can
be verified. See the [upstream reader](https://github.com/drewnoakes/metadata-extractor-dotnet/blob/2.9.3/MetadataExtractor/Formats/QuickTime/QuickTimeMetadataReader.cs).

## Build and run

- Windows 10 version 2004 (build 19041) or later, x64.
- .NET 10 SDK or a newer stable SDK capable of targeting .NET 10.
- .NET 10 desktop runtime to run the app.
- Windows SDK 10.0.26100.0 and Visual Studio 2026 with WinUI development tooling
  are recommended for editing and debugging the XAML app.

```powershell
dotnet restore MediaFileOrganizer.slnx
dotnet build MediaFileOrganizer.slnx --configuration Release --no-restore
dotnet test tests\MediaFileOrganizer.Tests\MediaFileOrganizer.Tests.csproj --configuration Release --no-build
dotnet run --project src\MediaFileOrganizer.App --configuration Release --no-build
```

Alternatively, open `MediaFileOrganizer.slnx` in Visual Studio and set
`MediaFileOrganizer.App` as the startup project. This initial version is an
unpackaged x64 app with a self-contained Windows App SDK runtime. The .NET runtime
is not bundled. MSIX packaging and additional architectures are not implemented yet.

## Projects

- **Core**: deterministic folder-layout rules, with no UI or filesystem dependencies.
- **Presentation**: CommunityToolkit.Mvvm view models, separated from WinUI so they
  can be unit tested without launching a desktop app.
- **Infrastructure**: read-only file access, EXIF extraction, and structured read outcomes.
- **App**: WinUI 3 controls and Serilog logging.
- **Tests**: xUnit tests using synthetic timestamps and generated EXIF containers. Tests cover all
  layouts, leap days, year boundaries, culture independence, timezone preservation,
  validation, binding notifications, real parser calls, file access failures,
  cancellation, stale results, and logging privacy. No personal media or external
  tools are needed.

`SyntheticExifFixture` generates little- and big-endian TIFF structures and JPEG
APP1 containers from explicit ASCII tag values. The default capture timestamp is
`2024-02-29 23:59:58 +09:00`; tests specify expected outcomes for variations. These
are metadata-only fixtures, not renderable photos or evidence of image-decoding
support. Tests create them in isolated temporary directories and delete only their
own directory after execution. Real camera compatibility and HEIC/video fixtures
remain future work.

## Logging and privacy

Serilog writes lifecycle events, metadata read statuses/date-source identifiers,
and unhandled exception types under
`%LOCALAPPDATA%\MediaFileOrganizer\logs`. Logs roll daily or at 5 MiB, retaining up
to seven files. Media paths, capture-date values, GPS data, and exception messages
are not logged. Expected read failures are logged at warning level and shown in the UI.
No telemetry or network features are implemented. Logger-internal diagnostics go
to the diagnostic trace output. Failures are not marked as handled by the global
exception logger.

## Planned next increments

1. HEIC and offset-preserving video extraction, with reproducible fixtures and
   explicit missing-date/timezone policies.
2. Source/destination selection, recursive scanning with destination exclusion,
   cancellation, and a dry-run organization plan.
3. Safe copying by default, explicit move mode, collision handling without
   overwrites, progress, and per-file results.
4. Duplicate detection, undo, and release packaging.

EXIF is appropriate for photos; video timestamps usually come from container metadata.

## Open source

Licensed under [MIT](LICENSE). See [CONTRIBUTING.md](CONTRIBUTING.md) for development
guidelines. Direct runtime dependencies include CommunityToolkit.Mvvm (MIT),
Windows App SDK (MIT), Serilog / Serilog.Sinks.File (Apache-2.0), and MetadataExtractor
(Apache-2.0). MetadataExtractor also depends on XmpCore, a port of Adobe's XMP SDK
under its [BSD license](https://github.com/drewnoakes/xmp-core-dotnet#license).
Test tooling includes xUnit. Dependencies retain their own licenses; redistribution
notices must be reviewed when preparing a release.
