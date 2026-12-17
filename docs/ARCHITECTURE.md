# DepotTithe Architecture

## Overview

DepotTithe is structured around a strict boundary between pure domain logic (`DepotTithe.Core`) and Windows OS integration (`DepotTithe.Windows`), consumed initially by `DepotTithe.Cli` and eventually by a WPF + MVVM desktop application (`DepotTithe.App`).

```text
+---------------------------------------------------+
|  DepotTithe.Cli (DT-001/002) / Future WPF App     |
+------------------------+--------------------------+
                         |
         +---------------+---------------+
         v                               v
+-------------------+         +---------------------+
| DepotTithe.Core   |<--------| DepotTithe.Windows  |
| (net10.0)         |         | (net10.0-windows)   |
| - VDF/ACF parser  |         | - Win32/WOF P/Invoke|
| - Steam discovery |         | - compact.exe runner|
| - Safety guards   |         | - Safe NTFS walker  |
| - Domain models   |         | - Steam registry    |
+-------------------+         +---------------------+
```

## Layer Responsibilities

### `DepotTithe.Core` (`net10.0`)
- **Valve KeyValues Parser (`KeyValuesParser`)**: Recursive-descent parser for `.vdf` and `.acf` files supporting escaped quoted strings, unquoted tokens, comments, duplicate keys, nested objects, UTF-8 BOM, maximum file size/nesting guards, and structured parse diagnostics.
- **Steam Discovery Engine (`SteamDiscoveryService`)**: Consumes read-only filesystem and registry abstractions (`ISteamEnvironmentReader`) to locate Steam roots, parse `libraryfolders.vdf` (modern and legacy formats), parse `appmanifest_*.acf`, validate `installdir` containment inside `<library>/steamapps/common/`, and surface structured diagnostics for stale installs, duplicates, malformed manifests, or invalid paths.
- **Safety & Path Validation (`PathSafety`)**: Canonical path normalization, root-containment checks, untrusted path-segment validation, and disposable test-root safety checks (refusing drive roots, Windows system folders, and detected Steam paths).
- **Compression & Storage Models**: Immutable records describing file inspection snapshots, WOF compression algorithms, skipped-entry reasons, SHA-256 verification records, and batch operation outcomes.

### `DepotTithe.Windows` (`net10.0-windows`)
- **Native Win32 / WOF Interop (`NativeMethods`, `WindowsFileInspector`)**:
  - `FindFirstFileW` / `WIN32_FIND_DATAW` and `GetFileInformationByHandleEx(FileAttributeTagInfo)` to inspect attributes and raw reparse tags without following reparse points (`FILE_FLAG_OPEN_REPARSE_POINT`).
  - `WofIsExternalFile` (`WofUtil.dll`) to determine `WOF_PROVIDER_FILE` backing and exact algorithm (`XPRESS4K`, `XPRESS8K`, `XPRESS16K`, `LZX`).
  - `GetCompressedFileSizeW` (`kernel32.dll`) to retrieve NTFS/WOF compressed storage size.
  - `GetFileInformationByHandle` (`kernel32.dll`) for logical size, volume serial number, file index, and hardlink count (`nNumberOfLinks`).
  - `GetFileInformationByHandleEx(FileStandardInfo)` and `GetFileInformationByHandleEx(FileStreamInfo)` to inspect unnamed `$DATA` allocation vs. total stream allocation (including `:WofCompressedData`).
  - `GetVolumeInformationW` and `GetDiskFreeSpaceW` to confirm NTFS support, compression capability, and cluster (allocation unit) size.
- **Safe Non-Following Tree Walker (`SafeDirectoryEnumerator`)**:
  - Traverses directories using `FindFirstFileW` / `FindNextFileW` rather than blindly following reparse points.
  - Immediately skips directory reparse points (junctions `0xA0000003`, directory symlinks `0xA000000C`, or unknown tags).
  - For files with `FILE_ATTRIBUTE_REPARSE_POINT`, permits `IO_REPARSE_TAG_WOF` (`0x80000017`) while skipping file symlinks and all other unapproved reparse tags.
  - Skips files with `nNumberOfLinks > 1` (hardlinks) and records explicit skip reasons.
- **Supervised `compact.exe` Backend (`CompactExeBackend`)**:
  - Resolves `compact.exe` strictly from `Environment.SystemDirectory` (`C:\Windows\System32\compact.exe`).
  - Invokes via `ProcessStartInfo` with `UseShellExecute = false` and `ArgumentList` (no shell interpolation).
  - Enforces command invariants: never passes `/CompactOs`, `/WinDir`, or `/S`; only operates on individually validated file paths inside an approved root.
  - Supports LZX compression (`/C /EXE:LZX /A /I`, optional `/F`) and WOF decompression (`/U /EXE /A /I`, optional `/F`), capturing stdout, stderr, exit code, and wall-clock duration.
- **Read-Only Steam Registry Reader (`WindowsSteamEnvironmentReader`)**:
  - Reads `HKCU\Software\Valve\Steam` (`SteamPath`, `SteamExe`), `HKLM\SOFTWARE\WOW6432Node\Valve\Steam` (`InstallPath`), and `HKLM\SOFTWARE\Valve\Steam` (`InstallPath`) with read-only registry access.

## Storage Accounting Semantics

NTFS + WOF compression exposes multiple distinct size quantities that must not be conflated:

1. **Logical Size (`EndOfFile`)**: Uncompressed byte count visible to applications and hashes.
2. **Compressed Storage Usage (`GetCompressedFileSizeW`)**: Bytes reported by Windows as compressed file storage. For WOF-compressed files, this reflects the compressed stream payload (often non-cluster-aligned); for tiny MFT-resident files, it equals logical size.
3. **Data Stream Allocation (`FileStandardInfo.AllocationSize`)**: Allocation of the unnamed `$DATA` stream. On WOF-compressed files, the unnamed `$DATA` stream is replaced/sparsified while compressed bytes live in the `:WofCompressedData` alternate data stream, so `$DATA` allocation alone can be `0` or misleading.
4. **Total Stream Allocation (`FileStreamInfo` sum)**: Sum of `StreamAllocationSize` across enumerated streams (including `:WofCompressedData`), reflecting NTFS cluster allocation for non-resident streams. Tiny MFT-resident files still report small or zero cluster allocation because their bytes live inside the 1 KB MFT record.
5. **Volume Free-Space Delta**: Observed change in volume free bytes (`GetDiskFreeSpaceExW`). Useful only as a coarse check because background OS activity, USN journal, and MFT growth introduce noise.

## Safety Boundaries

- **DT-001 / DT-002 Enforcement**: Mutating operations require an explicit `DisposableWorkspaceToken` verified not to be a drive root, Windows system path, or discovered Steam path.
- **Future DT-003 Enforcement**: Game compression will require explicit operator authorization, preflight target validation, game-not-running checks, and per-operation audit logs.
