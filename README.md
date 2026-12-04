# Media File Organizer

A local-first WinUI 3 app for organizing photos and videos into capture-date folders.

## Current status

The app supports **JPEG, TIFF, HEIC/HEIF, MP4, and MOV organization by verified copy or explicit move**, plus
single-file metadata inspection, JSON result export, and read-only review of saved transfers.

### Organize a folder

1. Select a source folder and a destination using **Browse**, or enter full paths.
2. Choose a folder layout and conflict policy, then select **Preview folders**.
   **Skip conflicts (default)** preserves filenames; **Keep both (numbered filenames)**
   can resolve filename collisions without overwriting. Scanning is recursive.
3. Review each source, proposed destination, and status. The preview writes nothing.
4. Select **Copy ready files** to copy only ready items. Review the per-file results.
   Copy is the non-destructive default action. Alternatively, select **Move ready
   files...** and explicitly confirm **Move and remove originals**. The dialog
   defaults to **Keep originals**; dismissing it leaves the preview reusable.
5. Use **Export results...** to save the current results as a JSON report. Export
   before changing settings or creating another preview, which clears current results.

Changing either path, the layout, or the conflict policy invalidates the preview. A completed or cancelled
transfer requires a new preview before another run. Settings are disabled
while scanning, confirming, or transferring. Cancellation keeps completed transfers;
it does not undo completed moves. Remaining ready items are reported as cancelled.
EXIF parsing finishes its current
call before observing cancellation; container parsing checks between boxes and
payload reads, while hashing/copying observes cancellation during I/O.

### Inspect one file

Paste the full path to a `.jpg`, `.jpeg`, `.tif`, `.tiff`, `.heic`, `.heif`, `.mp4`, or `.mov` file and
select **Inspect metadata** to see its recorded capture date, timezone status, and
relative destination folder. Extensions are case-insensitive. Inspection runs off
the UI thread; cancellation discards the result after the current parser call finishes.
Changing the path clears previous results and prevents stale results being displayed.

The sample date/time controls remain available below the inspection section. Their
time picker edits hours and minutes; inspected EXIF dates retain whole seconds.
Copy never deletes originals. Confirmed moves remove verified sources permanently;
neither operation edits embedded media metadata.
Other extensions (including AVI, MKV, and AVIF) are explicitly skipped. Files with
malformed or unsupported metadata structures are reported as errors, not assigned
a guessed date.

| Layout | Example |
| --- | --- |
| Year | `2026` |
| Year / Month | `2026\12` |
| Year / Month / Date | `2026\12\04` |
| Date | `2026-12-04` |
| Date and time | `2026-12-04_14-30-25` |

Formatting uses the Gregorian calendar and recorded wall-clock time, without
timezone conversion, regardless of the user's display culture.

## Transfer safety and limitations

- Existing destination files/directories are never overwritten. With the default
  **Skip conflicts** policy, original filenames are preserved and all sources mapping
  to the same case-insensitive destination are excluded rather than choosing an
  arbitrary winner. Rename conflicts manually, or opt into **Keep both** and preview again.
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
  power loss can leave temporary files or empty date folders. Startup detects saved
  unfinished journals for read-only review; automatic cleanup and undo are not
  implemented. Copy retains originals; move has the additional
  safeguards and permanent-deletion semantics below.
- File contents (including embedded EXIF) are preserved; filesystem creation times,
  access-control entries, alternate streams, and other filesystem metadata are not
  cloned. The app is not a backup tool or a defense against concurrent hostile
  filesystem changes. Do not rearrange source/destination trees during an operation.
- Every unsupported file and scan error is visible in the preview. Ready files can
  still be copied when other items are excluded. Results can be exported and saved
  journals can be reviewed after restarting; automatic resumption is not implemented. Previewing
  hashes full supported files and stores one row per entry, so large libraries take
  time and memory.

### Keep-both conflict policy

- Uncontested names stay unchanged. A conflicting `photo.jpg` becomes
  `photo (1).jpg`, `photo (2).jpg`, and so on, preserving extension case. An already
  numbered source such as `photo (7).jpg` becomes `photo (7) (1).jpg` if needed;
  existing filename text is never stripped or reinterpreted.
- Allocation is deterministic for an unchanged library: full source paths are
  ordered with ordinal case-insensitive comparison and an ordinal tie-breaker.
  The first source can keep an available original name; subsequent collisions
  receive numbered names. Original names of other incoming files are reserved
  first, so numbering cannot take another source's natural filename. Existing
  files, directories, and other assigned destinations are excluded.
- Preview shows the exact paths and number of renamed destinations, without
  writing files. Capture-date warnings are retained on renamed rows. Invalid
  metadata, unsafe paths/reparse points, and other errors are not made eligible
  by this policy. At most 1,000 suffixes are supported per original destination;
  exhaustion is an explicit conflict. Filesystem name/path length failures are
  reported rather than silently truncating filenames.
- Copy and confirmed move use **only the approved previewed filename**. They do
  not choose a new name if that destination becomes occupied after preview, even
  if a different suffix is available. The transfer fails without overwriting or
  deleting its source; generate a new preview. If an earlier conflicting name
  becomes free, the approved numbered path still does not change.
- Journals retain the chosen policy and suffix, and results/exports record the
  actual destination. Older version-1 journals without these optional fields
  remain readable as the default skip policy with unchanged filenames.
- This is not content deduplication. Identical bytes may still receive different
  names. Re-previewing and copying the same source library with **Keep both** can
  create additional copies. Review the preview before every run.

### Move safeguards and partial outcomes

**Keep a separate backup before using move. Source deletion bypasses the Recycle Bin.**

- Preview alone and dismissing the confirmation never move files. Move is a
  separate action from copy; neither action is remembered as a future default.
- Move uses the same fingerprint, conflict checks, temporary copy, flush, and
  SHA-256 verification as copy. It then opens the published destination without
  write/delete sharing and verifies its bytes again before source removal.
- A source is opened with an exclusive Windows handle and deletion rights. The
  handle remains held throughout copying and verification. `SetFileInformationByHandle`
  marks **that same source handle** for deletion, and it is closed while the verified
  destination is still held. The app does not release the source then delete a path
  that might refer to a replacement file. Other apps holding the source can cause
  a move failure; close them and preview again.
- Sources with additional named streams (including `Zone.Identifier`), read-only
  attributes, encryption, or reparse points are refused rather than silently losing
  data or weakening protections. Source filesystems must support Windows handle
  attribute/stream queries and deletion disposition; unsupported filesystems fail
  explicitly. Move is currently limited to local paths (UNC and mapped network
  drives are rejected). NTFS is covered by integration tests.
- A verified destination may remain alongside its source if cancellation or a
  failure occurs after publication but before deletion. This is reported separately
  as **CopiedSourceRetained**, not **Moved**. Inspect both paths before retrying;
  the next preview will normally report the destination as a conflict. If another
  process changed or removed the destination, the source is still retained and
  the result asks you to inspect both paths.
- Cancellation is checked immediately before deletion. Once that per-file commit
  point is passed, the file is reported as moved, even if cancellation arrives
  immediately afterward. Remaining files are cancelled; completed moves are not
  reversed. Empty source directories are left intact.
- This is copy-verify-delete, including on the same volume, not a transactional
  directory rename. Filesystem timestamps, permissions, and other filesystem
  metadata are not cloned. Journals help inspect interruptions but cannot make
  writes across different filesystems transactional or guarantee recovery after
  power loss. Undo is not implemented. Do not rearrange the trees during an operation.

## Result export and interrupted transfers

**Export results...** opens the Windows save dialog for a `.json` report. Version 1
contains `Version`, `ExportedUtc`, and `Report` (per-file source/destination paths,
named statuses, messages, counts, and any warning). JSON preserves Unicode and
embedded newlines without spreadsheet formula interpretation. A selected existing
report can be replaced after the save dialog's confirmation, but source/destination
files in that report cannot be overwritten. Export writes and flushes a temporary
file before publishing; failures retain the in-memory results for retry.

The app automatically saves versioned, append-only `.jsonl` operation journals in
`%LOCALAPPDATA%\MediaFileOrganizer\operations`:

- The complete preview is flushed before transfers start. A checkpoint records each
  temporary filename before copying, another is flushed before any source removal,
  and actual per-file outcomes and operation completion are appended afterward.
- Failure to create the journal prevents the operation. A later journal failure
  stops further transfers. A failure before source deletion retains that source;
  if a move already completed, its real outcome remains in memory with an explicit
  journal warning and can still be exported.
- Each journal is limited to 64 MiB. Reaching the limit stops further work safely
  rather than continuing without a journal. Oversized, truncated, invalid, and
  unsupported-version journals are reported, not silently ignored. Earlier valid
  records in a damaged journal are retained for review.
- On startup, an unfinished/unreadable-journal banner appears when needed. In
  **Saved transfers and recovery**, choose a saved transfer and **Review saved
  results**. Use **Refresh saved transfers** to pick up recent operations. Reviewing
  invalidates any approved preview; it never executes stored paths or resumes work.
- Results without a final recorded outcome are **NeedsReview**, even when a
  destination exists. A crash can occur between deleting a source and recording
  success. History is not a fresh verification of the filesystem, and an unfinished
  journal may belong to another running app instance. Close other instances before
  inspecting or changing affected files.
- Inspect the listed source, destination, and possible `.mfo-*.tmp` path manually.
  Check contents and backups before deciding what to keep. Generate a new preview
  for any new operation; existing destinations still become conflicts. Recovery
  never deletes temporary files or originals, resumes moves, or rolls back results.
- Saved results can also be exported. Journals remain until manually archived or
  removed with the app closed; there is no automatic retention policy yet. Libraries
  with many saved operations can take longer to load. Transfers from older app
  versions without journaling cannot be reconstructed.

**Privacy:** journals contain full paths, preview capture dates, SHA-256 fingerprints,
and outcomes. Exported reports contain paths and outcomes. Neither is encrypted by
the app. They are separate from privacy-minimized Serilog logs; protect these files
and review them before sharing. Keep a separate backup: a journal is not a backup.

## Capture-date policy

### Photos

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

HEIC/HEIF uses EXIF items associated with the **primary image** through `cdsc`
references, not an arbitrary thumbnail's date. File-offset and `idat`-relative
locations, multiple extents, 16/32-bit item identifiers, and little-/big-endian TIFF
are supported. External data references, encrypted EXIF, item-relative extents,
and legacy item-entry versions are not supported and produce explicit errors.

### Videos

- Prefer the UTF-8 `com.apple.quicktime.creationdate` key in movie-level `meta`
  or `udta/meta`. Both ISO full-box and older QuickTime `meta` layouts are supported.
- Preserve its wall-clock date and explicit `Z`, `+HH:MM`, or `+HHMM` offset
  (including negative offsets). Offset-less values remain timezone-unknown.
  ISO timestamps with seconds and up to seven fractional digits are supported;
  folder layouts use whole seconds.
- Invalid or conflicting same-priority creation-date values block the preview;
  they are never replaced by a lower-priority timestamp.
- When that key has no value, use the `mvhd` movie-header creation field, reading
  version 0's 32-bit or version 1's 64-bit seconds since 1904-01-01. Zero means
  unavailable. Interpret this fallback as UTC **without converting to computer
  local time**, and explicitly warn in the preview that it may be an encoding date
  and that some cameras store local time in this field incorrectly.
- File, track, and modification timestamps are not fallback sources. Proprietary
  camera dates, XMP, track-level keys, and legacy `\xA9day` dates are not read yet.

The UTC fallback is a disclosed interpretation, not proof of the camera's timezone.
See [Apple's creation-time definition](https://developer.apple.com/documentation/quicktime-file-format/movie_header_atom/creation_time)
and [ExifTool's QuickTime timezone caveat](https://exiftool.org/TagNames/QuickTime.html).

### Extraction implementation and limits

MetadataExtractor 2.9.3 (Apache-2.0) decodes JPEG/TIFF EXIF and extracted HEIF EXIF
payloads. No external executable or media codec is required. A focused ISO base
media container reader handles HEIF item locations and video dates because the
library's stable QuickTime reader converts offsets through the local timezone and
does not correctly distinguish 32-/64-bit movie-header dates; its HEIF reader also
skips some unsupported extents without reporting errors.

The container reader validates box/extent bounds, skips media payloads by seeking,
and rejects excessive metadata: at most 10,000 visited boxes, 4,096 entries per
table/extent list, 16 MiB per payload or assembled EXIF item, and 32 MiB of payload
reads per file. QuickTime date values are capped at 1 KiB. It reads metadata, not
image/video frames, and does not validate codecs or the entire playback structure.
Unusual containers outside this supported subset produce an explicit invalid/
unsupported-metadata result; they are not evidence that the media itself is corrupt.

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
- **Infrastructure**: EXIF and bounded HEIF/QuickTime extraction, recursive preview plans, conflict detection,
  verified copy/move execution, local operation journals, JSON export, and structured outcomes.
- **App**: WinUI 3 controls and Serilog logging.
- **Tests**: xUnit tests using synthetic timestamps and generated EXIF containers. Tests cover all
  layouts, leap days, year boundaries, culture independence, timezone preservation,
  validation, binding notifications, real parser calls, file access failures,
  cancellation, stale results, conflict handling, changed-source rejection,
  junction exclusion, copy/move verification, confirmation gating, partial moves,
  exclusive Windows source handles, named-stream protection, journal failure checkpoints,
  truncated-history review, report export, and logging privacy. No personal media or
  external packages/tools beyond the documented Windows/.NET setup are needed.
  Junction tests use Windows' built-in `mklink /J` within isolated test directories.

`SyntheticExifFixture` generates little- and big-endian TIFF structures and JPEG
APP1 containers from explicit ASCII tag values. The default capture timestamp is
`2024-02-29 23:59:58 +09:00`; tests specify expected outcomes for variations. These
are metadata-only fixtures, not renderable photos or evidence of image-decoding
support. `SyntheticIsoFixture` generates HEIF item tables/extents and QuickTime
metadata/movie headers, including 32-/64-bit dates, without codecs or external tools.
Tests verify offsets crossing day boundaries, priority/conflicts, malformed and
oversized structures, and copying all supported formats. Fixtures contain no
playable video tracks. Tests use isolated temporary directories and delete only
their own data. Broad real-device compatibility testing remains future work.

## Logging and privacy

Serilog writes lifecycle events, operation counts, per-file outcome statuses, metadata read statuses/date-source identifiers,
and unhandled exception types under
`%LOCALAPPDATA%\MediaFileOrganizer\logs`. Logs roll daily or at 5 MiB, retaining up
to seven files. Media paths, capture-date values, GPS data, and exception messages
are not included in Serilog logs. Operation journals and explicitly exported reports
do contain private paths and outcomes as described above. Expected read failures are
logged at warning level and shown in the UI.
No telemetry or network features are implemented. Logger-internal diagnostics go
to the diagnostic trace output. Failures are not marked as handled by the global
exception logger.

## Planned next increments

1. Journal retention/management.
2. More metadata formats and real-device compatibility testing.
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
