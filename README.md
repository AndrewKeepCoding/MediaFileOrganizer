# Media File Organizer

A local-first WinUI 3 app for organizing photos and videos into capture-date folders.

## Current status

The app supports **JPEG/TIFF folder organization by verified copying**, plus
single-file metadata inspection and sample folder previews.

### Organize a folder

1. Select a source folder and a destination using **Browse**, or enter full paths.
2. Choose a folder layout and select **Preview folders**. Scanning is recursive.
3. Review each source, proposed destination, and status. The preview writes nothing.
4. Select **Copy ready files** to copy only ready items. Review the per-file results.

Changing either path or the layout invalidates the preview. A completed or cancelled
copy operation requires a new preview before another run. Settings are disabled
while scanning/copying. Cancellation preserves completed copies and original files;
remaining ready items are reported as cancelled. Metadata parsing finishes its
current file before observing cancellation, while hashing/copying observes it during I/O.

### Inspect one file

Paste the full path to a `.jpg`, `.jpeg`, `.tif`, or `.tiff` file and
select **Inspect metadata** to see its recorded capture date, timezone status, and
relative destination folder. Extensions are case-insensitive. Inspection runs off
the UI thread; cancellation discards the result after the current parser call finishes.
Changing the path clears previous results and prevents stale results being displayed.

The sample date/time controls remain available below the inspection section. Their
time picker edits hours and minutes; inspected EXIF dates retain whole seconds.
This version does not move/delete originals or edit embedded media metadata. HEIC,
video, and other unsupported files are explicitly skipped in folder previews.

| Layout | Example |
| --- | --- |
| Year | `2026` |
| Year / Month | `2026\12` |
| Year / Month / Date | `2026\12\04` |
| Date | `2026-12-04` |
| Date and time | `2026-12-04_14-30-25` |

Formatting uses the Gregorian calendar and recorded wall-clock time, without
timezone conversion, regardless of the user's display culture.

## Copy safety and limitations

- Original filenames are preserved. Existing destination files/directories are
  conflicts and are never overwritten. If multiple sources map to the same
  case-insensitive destination, **all** are marked as conflicts rather than choosing
  an arbitrary winner. Rename conflicts manually and preview again.
- A destination inside the source is excluded from recursive scanning. A destination
  equal to or containing the source is rejected. Links, junctions, and other reparse
  points are not traversed; roots and file/destination ancestors are checked again
  before copying. Cloud-placeholder/reparse-point files are not supported.
- Each ready source is SHA-256 fingerprinted during preview. Before copying, its
  contents are checked again under a read-only handle that excludes normal writers.
  A changed source is rejected until a new preview is generated.
- Copies use uniquely named `.mfo-*.tmp` files in the destination folder. Bytes are
  flushed and SHA-256 verified before a no-overwrite rename publishes the final file.
  A destination that appears after preview is reported as a failure, not overwritten.
- Expected failures and cancellation clean up the operation's temporary file. If
  cleanup fails, the result explicitly requests manual removal. A process crash or
  power loss can leave temporary files or empty date folders; startup recovery and
  undo are not implemented. Originals are never deleted.
- File contents (including embedded EXIF) are preserved; filesystem creation times,
  access-control entries, alternate streams, and other filesystem metadata are not
  cloned. The app is not a backup tool or a defense against concurrent hostile
  filesystem changes. Do not rearrange source/destination trees during an operation.
- Every unsupported file and scan error is visible in the preview. Ready files can
  still be copied when other items are excluded. Results are kept in memory for the
  current session; export and resumable operations are not implemented. Previewing
  hashes full supported files and stores one row per entry, so large libraries take
  time and memory.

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

- **Core**: folder-layout rules, metadata/organization contracts, and typed results,
  with no UI or filesystem dependencies.
- **Presentation**: CommunityToolkit.Mvvm view models, separated from WinUI so they
  can be unit tested without launching a desktop app.
- **Infrastructure**: EXIF extraction, recursive preview plans, conflict detection,
  safe-copy execution, and structured outcomes.
- **App**: WinUI 3 controls and Serilog logging.
- **Tests**: xUnit tests using synthetic timestamps and generated EXIF containers. Tests cover all
  layouts, leap days, year boundaries, culture independence, timezone preservation,
  validation, binding notifications, real parser calls, file access failures,
  cancellation, stale results, conflict handling, changed-source rejection,
  junction exclusion, copy verification, and logging privacy. No personal media or
  external packages/tools beyond the documented Windows/.NET setup are needed.
  Junction tests use Windows' built-in `mklink /J` within isolated test directories.

`SyntheticExifFixture` generates little- and big-endian TIFF structures and JPEG
APP1 containers from explicit ASCII tag values. The default capture timestamp is
`2024-02-29 23:59:58 +09:00`; tests specify expected outcomes for variations. These
are metadata-only fixtures, not renderable photos or evidence of image-decoding
support. Tests create them in isolated temporary directories and delete only their
own directory after execution. Real camera compatibility and HEIC/video fixtures
remain future work.

## Logging and privacy

Serilog writes lifecycle events, operation counts, per-file outcome statuses, metadata read statuses/date-source identifiers,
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
2. Explicit move mode with verified-copy/deletion safeguards, additional conflict
   policies, result export, and recovery from interrupted operations.
3. Duplicate detection, undo, and release packaging.

EXIF is appropriate for photos; video timestamps usually come from container metadata.

## Open source

Licensed under [MIT](LICENSE). See [CONTRIBUTING.md](CONTRIBUTING.md) for development
guidelines. Direct runtime dependencies include CommunityToolkit.Mvvm (MIT),
Windows App SDK (MIT), Serilog / Serilog.Sinks.File (Apache-2.0), and MetadataExtractor
(Apache-2.0). MetadataExtractor also depends on XmpCore, a port of Adobe's XMP SDK
under its [BSD license](https://github.com/drewnoakes/xmp-core-dotnet#license).
Test tooling includes xUnit. Dependencies retain their own licenses; redistribution
notices must be reviewed when preparing a release.
