# DepotTithe Roadmap

## Milestone DT-001 — Compression Validation (Completed)
- Initialized clean .NET 10 solution, MIT license, CI workflow, and documentation.
- Implemented Win32/WOF inspection (`WofIsExternalFile`, `GetCompressedFileSizeW`, `GetFileInformationByHandle`, `FileAttributeTagInfo`, `FileStandardInfo`, `FileStreamInfo`, volume/cluster info).
- Implemented safe non-following NTFS directory traversal (skip junctions, file & directory symlinks, unapproved reparse points, and hardlinks with `nNumberOfLinks > 1`; allow `IO_REPARSE_TAG_WOF`).
- Implemented supervised `compact.exe` LZX compression (`/C /EXE:LZX`) and restoration (`/U /EXE`) backend without shell interpolation.
- Validated against a disposable NTFS test corpus in both standard and elevated Windows 11 sessions with 100% SHA-256 parity, repeat operations, partial failures (locked files & ACLs), read-only files, junctions, file/directory symlinks, and hardlinks.

## Milestone DT-002 — Read-Only Steam Discovery (Completed)
- Implemented robust Valve KeyValues (`.vdf` / `.acf`) parser treating inputs as untrusted.
- Implemented read-only Windows Steam registry lookup, `libraryfolders.vdf` parsing (modern + legacy), and `appmanifest_*.acf` parsing.
- Validated resolved installation paths against `<library>/steamapps/common/` roots.
- Handled missing/malformed manifests, stale installs, duplicates, inaccessible directories, reparse-point install roots, and invalid paths gracefully.
- Delivered `depottithe doctor`, `depottithe scan`, `depottithe info <appid>`, and `depottithe self-test`.

## Milestone DT-003 — Controlled Game Compression Engine (Completed — Pending Operator Review)
- Implemented explicit operator-confirmed workflow (`plan`, `compress --confirm`, `restore --confirm`, `history`) for individual Steam AppIDs.
- Implemented pre-flight safety checks: running game process & Steam client detection (`QueryFullProcessImageNameW`), Steam `StateFlags` active-transfer checks, volume NTFS & free-space headroom checks, containment & reparse-point root checks, and opt-in incompressible extension exclusion policy (`--skip-incompressible-ext`).
- Implemented direct Win32 WOF backend (`WofNativeBackend` using `FSCTL_SET_EXTERNAL_BACKING` / `FSCTL_DELETE_EXTERNAL_BACKING`) with bounded concurrency, cancellation, and progress reporting, benchmarked head-to-head against `CompactExeBackend` via `depottithe benchmark`.
- Implemented strictly local JSONL operation audit log (`%LOCALAPPDATA%\DepotTithe\audit.jsonl`) for reproducible restoration.
- Deferred multiply-linked hardlink mutation (still safely skipped) pending explicit hardlink policy design.

## Milestone DT-004 — WPF Desktop Application (Completed — Pending Operator Review)
- Added `src/DepotTithe.App` (WPF + MVVM on .NET 10 Windows) consuming `DepotTithe.Core` and `DepotTithe.Windows` with zero external UI framework dependencies.
- Styled with an independent dark charcoal / graphite and restrained slate-teal visual identity with a native Windows 11 dark title bar (`DwmSetWindowAttribute`).
- Implemented read-only Steam library roster (search + status filters), per-game NTFS/WOF storage accounting, dry-run pre-flight plan inspection, explicit operator confirmation modal for Compress/Restore with live progress & cancellation, local JSONL Audit History viewer, and Environment & Diagnostics view.
- Added `tests/DepotTithe.App.Tests` covering ViewModel discovery, filtering, pre-flight blocking, operator confirmation refusal, and confirmed execution state updates.

## Explicitly Deferred / Out of Scope
- Mod manager integration
- Non-Steam game launchers
- Predictive / crowdsourced compression estimates
- Background filesystem monitoring or automatic recompression
- Community/cloud services or telemetry
- AI integration
