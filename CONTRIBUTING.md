# Contributing

## Development

Follow the setup and build commands in the README. Use the checked-in
`.editorconfig`. Keep folder/date rules in Core and UI-independent view models in
Presentation. Use CommunityToolkit.Mvvm for observable state and commands, Serilog
for application logging, and xUnit for tests.

Before submitting a pull request, build the solution and run its tests in Release
configuration. Add regression tests for changes to date selection, folder layouts,
validation, and file-operation behavior. GitHub Actions runs the same build and tests
on Windows.

## Test data and safety

- Do not commit personal photos, videos, absolute user paths, GPS coordinates, or logs.
- Keep local experiments in the ignored `local-media` directory.
- Prefer deterministic, synthetic test inputs. Future binary metadata fixtures must
  have a reproducible generator, documented tool dependencies, and expected metadata.
- `SyntheticExifFixture` generates metadata-only JPEG/TIFF containers directly in C#
  without codecs or external tools. Extend its explicit tag inputs and assert both
  the selected date and its offset/source. These containers do not test image decoding.
- `SyntheticIsoFixture` generates HEIF EXIF item locations and MP4/MOV metadata
  atoms, without playable image/video tracks. Include malformed bounds, date-source
  precedence, and timezone-boundary cases when changing container parsing. Never
  replace an invalid preferred timestamp with a lower-priority date.
- Filesystem integration tests must use isolated temporary directories and clean up
  only files and directories they created.
- Organization tests create Windows directory junctions with built-in `mklink /J`.
  Remove the junction itself before deleting its test directory; never recurse
  through a junction or clean up a caller's source/destination folders.
- Never weaken overwrite protection or remove source files before a successful copy
  has been verified.
- Move tests use real Windows file handles and NTFS alternate streams only in their
  private temporary folders. Cover cancellation before/after destination publication,
  changed destinations, source-deletion failures, and user confirmation. Source
  deletion must remain tied to the same exclusively held handle that was verified.
- Journal tests must cover write failures before copying, before source deletion,
  and after completed moves. Unknown crash outcomes must remain `NeedsReview`;
  never infer successful deletion from a missing source. Recovery must not alter
  media or execute stored paths. Keep journal schemas versioned and surface corrupt
  or unsupported data explicitly. Journals/reports contain private paths and must
  not be committed; Serilog messages must still exclude those paths.
- Test JSON export with all outcome types, escaping, cancellation of the picker,
  failed publication, and protection against overwriting media from the report.
- Keep the default conflict policy non-destructive. Keep-both tests must cover
  deterministic source ordering, natural-name reservation, case-insensitive
  collisions, suffix limits, date warnings, and late publication races. Execution
  must validate and use the previewed name, never silently allocate a new one.

## Scope

Keep pull requests focused. Describe observable behavior changes and how they were
tested. Report failures explicitly in the UI and structured logs without exposing
private metadata. Do not silently replace missing capture metadata with file dates.
