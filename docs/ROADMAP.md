# DepotTithe Roadmap

## Milestone DT-001 — Compression Validation (Current)
- Initialize clean .NET 10 solution, MIT license, CI workflow, and documentation.
- Implement Win32/WOF inspection (`WofIsExternalFile`, `GetCompressedFileSizeW`, `GetFileInformationByHandle`, `FileAttributeTagInfo`, `FileStandardInfo`, `FileStreamInfo`, volume/cluster info).
- Implement safe non-following NTFS directory traversal (skip junctions, symlinks, unapproved reparse points, and hardlinks with `nNumberOfLinks > 1`; allow `IO_REPARSE_TAG_WOF`).
- Implement supervised `compact.exe` LZX compression (`/C /EXE:LZX`) and restoration (`/U /EXE`) backend without shell interpolation.
- Validate against a disposable NTFS test corpus with SHA-256 before/after/restored hashes, repeat operations, partial failures, and insufficient permissions.
- Document actual Windows execution results and storage measurement limitations.

## Milestone DT-002 — Read-Only Steam Discovery (Current)
- Implement robust Valve KeyValues (`.vdf` / `.acf`) parser treating inputs as untrusted.
- Implement read-only Windows Steam registry lookup, `libraryfolders.vdf` parsing (modern + legacy), and `appmanifest_*.acf` parsing.
- Validate resolved installation paths against `<library>/steamapps/common/` roots.
- Handle missing/malformed manifests, stale installs, duplicates, inaccessible directories, and invalid paths gracefully.
- Deliver `depottithe doctor`, `depottithe scan`, `depottithe info <appid>`, and `depottithe self-test`.

## Milestone DT-003 — Controlled Game Compression Engine (Next — Pending Review)
- Explicit operator confirmation & dry-run planning workflow (`plan`, `compress`, `restore`) for individual Steam AppIDs.
- Pre-flight safety checks: running Steam/game process detection, minimum free-space checks, NTFS volume verification, exclusion lists (e.g., already-incompressible formats optional policy, lock detection).
- Direct Win32 WOF API (`WofSetFileDataLocation` / `FSCTL_SET_EXTERNAL_BACKING`) evaluation vs. supervised `compact.exe` backend for cancellation, progress reporting, and throughput.
- Structured local operation journal/audit log for reproducible restoration.
- Hardlink policy design and validation (if/when multiply-linked files should ever be supported).

## Milestone DT-004 — WPF Desktop Application (Future)
- Add `src/DepotTithe.App` (WPF + MVVM on .NET 10 Windows) consuming `DepotTithe.Core` and `DepotTithe.Windows`.
- Clean read-only game library overview, per-game storage inspection, explicit compress/restore workflow with progress and cancellation.

## Explicitly Deferred / Out of Scope
- Mod manager integration
- Non-Steam game launchers
- Predictive / crowdsourced compression estimates
- Background filesystem monitoring or automatic recompression
- Community/cloud services or telemetry
- AI integration
