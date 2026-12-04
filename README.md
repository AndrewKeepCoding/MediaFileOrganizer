# Media File Organizer

A local-first WinUI 3 app for organizing photos and videos into capture-date folders.

## Current status

This first implementation is a **folder-layout preview**, not a working media scanner
or organizer. It does not read, copy, move, or modify media files. Choose a sample
date, time, and layout to preview a relative destination folder. The time picker
edits hours and minutes; the formatter also supports recorded seconds.

| Layout | Example |
| --- | --- |
| Year | `2026` |
| Year / Month | `2026\12` |
| Year / Month / Date | `2026\12\04` |
| Date | `2026-12-04` |
| Date and time | `2026-12-04_14-30-25` |

Formatting uses the Gregorian calendar and recorded wall-clock time, without
timezone conversion, regardless of the user's display culture.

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
- **App**: WinUI 3 controls and Serilog logging.
- **Tests**: xUnit tests using synthetic in-memory timestamps. Tests cover all
  layouts, leap days, year boundaries, culture independence, timezone preservation,
  validation, and binding notifications. No personal media or external tools are needed.

## Logging and privacy

Serilog writes lifecycle events and unhandled exception types under
`%LOCALAPPDATA%\MediaFileOrganizer\logs`. Logs roll daily or at 5 MiB, retaining up
to seven files. Media paths, GPS data, and exception messages are not logged.
No telemetry or network features are implemented. Logger-internal diagnostics go
to the diagnostic trace output. Failures are not marked as handled by the global
exception logger.

## Planned next increments

1. Metadata reader evaluation and photo/video extraction, with reproducible,
   synthetic media fixtures and explicit missing-date/timezone policies.
2. Source/destination selection, recursive scanning with destination exclusion,
   cancellation, and a dry-run organization plan.
3. Safe copying by default, explicit move mode, collision handling without
   overwrites, progress, and per-file results.
4. Duplicate detection, undo, and release packaging.

EXIF is appropriate for photos; video timestamps usually come from container
metadata. No metadata dependency has been chosen or bundled yet.

## Open source

Licensed under [MIT](LICENSE). See [CONTRIBUTING.md](CONTRIBUTING.md) for development
guidelines. Direct runtime dependencies include CommunityToolkit.Mvvm (MIT),
Windows App SDK (MIT), and Serilog / Serilog.Sinks.File (Apache-2.0). Test tooling
includes xUnit. Dependencies retain their own licenses; redistribution notices
must be reviewed when preparing a release.
