# DepotTithe Architecture

## Overview

DepotTithe is structured around a strict boundary between pure domain logic (`DepotTithe.Core`) and Windows OS integration (`DepotTithe.Windows`), consumed initially by `DepotTithe.Cli` and eventually by a WPF + MVVM desktop application (`DepotTithe.App`).

```text
+---------------------------------------------------+
|  DepotTithe.Cli (DT-001–DT-003) / Future WPF App  |
+------------------------+--------------------------+
                         |
         +---------------+---------------+
         v                               v
+-------------------+         +---------------------+
| DepotTithe.Core   |<--------| DepotTithe.Windows  |
| (net10.0)         |         | (net10.0-windows)   |
| - VDF/ACF parser  |         | - Win32/WOF P/Invoke|
| - Steam discovery |         | - WofNativeBackend  |
| - Preflight & plan|         | - CompactExeBackend |
| - Audit log store |         | - Process guard     |
| - Safety guards   |         | - Safe NTFS walker  |
+-------------------+         | - Steam registry    |
                              +---------------------+
```

## Layer Responsibilities

### `DepotTithe.Core` (`net10.0`)
- **Valve KeyValues Parser (`KeyValuesParser`)**: Recursive-descent parser for `.vdf` and `.acf` files supporting escaped quoted strings, unquoted tokens, comments, duplicate keys, nested objects, UTF-8 BOM, maximum file size/nesting guards, and structured parse diagnostics.
- **Steam Discovery Engine (`SteamDiscoveryService`)**: Consumes read-only filesystem and registry abstractions (`ISteamEnvironmentReader`) to locate Steam roots, parse `libraryfolders.vdf` (modern and legacy formats), parse `appmanifest_*.acf`, validate `installdir` containment inside `<library>/steamapps/common/`, and surface structured diagnostics for stale installs, duplicates, malformed manifests, or invalid paths.
- **Controlled Operation Orchestration (`GameCompressionCoordinator`, `AuditLogStore`, `IncompressibleExtensionPolicy`)**:
  - Read-only dry-run planner (`CreatePlan`) executing pre-flight checks: AppID disambiguation, manifest/containment validity, non-reparse root check, Steam `StateFlags` transfer check, running process guard, NTFS volume capability, and volume free-space headroom.
  - Operator-confirmed execution (`ExecuteAsync(..., explicitOperatorConfirmed: true)`) dispatching to `ICompressionBackend`, performing post-operation storage accounting, and appending structured JSONL records to `%LOCALAPPDATA%\DepotTithe\audit.jsonl`.
- **Safety & Path Validation (`PathSafety`)**: Canonical path normalization, root-containment checks, untrusted path-segment validation, and disposable test-root safety checks.
- **Compression & Storage Models**: Immutable records describing file inspection snapshots, WOF compression algorithms, skipped-entry reasons, SHA-256 verification records, and batch operation outcomes.

### `DepotTithe.Windows` (`net10.0-windows`)
- **Native Win32 / WOF Interop (`NativeMethods`, `WindowsFileInspector`)**:
  - `FindFirstFileW` / `WIN32_FIND_DATAW` and `GetFileInformationByHandleEx(FileAttributeTagInfo)` to inspect attributes and raw reparse tags without following reparse points (`FILE_FLAG_OPEN_REPARSE_POINT`).
  - `WofIsExternalFile` (`WofUtil.dll`) to determine `WOF_PROVIDER_FILE` backing and exact algorithm (`XPRESS4K`, `XPRESS8K`, `XPRESS16K`, `LZX`).
  - `GetCompressedFileSizeW` (`kernel32.dll`), `GetFileInformationByHandle`, `GetFileInformationByHandleEx(FileStandardInfo / FileStreamInfo)`, `GetVolumeInformationW`, `GetDiskFreeSpaceW`, and `GetDiskFreeSpaceExW`.
- **Safe Non-Following Tree Walker (`WindowsFileInspector.InspectDirectory`)**:
  - Traverses directories using `FindFirstFileW` / `FindNextFileW` rather than blindly following reparse points.
  - Immediately skips directory reparse points (junctions `0xA0000003`, directory symlinks `0xA000000C`, or unknown tags).
  - For files with `FILE_ATTRIBUTE_REPARSE_POINT`, permits `IO_REPARSE_TAG_WOF` (`0x80000017`) while skipping file symlinks (`0xA000000C`) and all other unapproved reparse tags.
  - Skips files with `nNumberOfLinks > 1` (hardlinks) and records explicit skip reasons.
- **Direct Win32 WOF Backend (`WofNativeBackend`)**:
  - Invokes `DeviceIoControl` with `FSCTL_SET_EXTERNAL_BACKING` (`0x0009030C`, 20-byte `WOF_EXTERNAL_INFO` + `FILE_PROVIDER_EXTERNAL_INFO_V1`) for compression and `FSCTL_DELETE_EXTERNAL_BACKING` (`0x00090314`) for restoration.
  - Re-verifies containment, reparse safety, and link count immediately before opening each file.
  - Handles `ERROR_COMPRESSION_NOT_BENEFICIAL` (`344`) and `ERROR_OBJECT_NOT_EXTERNALLY_BACKED` (`342`) cleanly, preserves `FileAttributes.ReadOnly`, supports bounded parallel execution, real `CancellationToken` cancellation, and `IProgress<CompressionProgressUpdate>`.
- **Supervised `compact.exe` Backend (`CompactExeBackend`)**:
  - Resolves `compact.exe` strictly from `Environment.SystemDirectory` (`C:\Windows\System32\compact.exe`).
  - Invokes via `ProcessStartInfo` with `UseShellExecute = false` and `ArgumentList` (no shell interpolation), blocking `/CompactOs`, `/WinDir`, and `/S`.
- **Running Process Guard (`WindowsRunningProcessGuard`)**:
  - Uses `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` and `QueryFullProcessImageNameW` to block compression/restoration when any process executable is running inside the target game directory, and warns if `steam.exe` is active.
- **Read-Only Steam Registry Reader (`WindowsSteamEnvironmentReader`)**:
  - Reads `HKCU\Software\Valve\Steam` (`SteamPath`, `SteamExe`), `HKLM\SOFTWARE\WOW6432Node\Valve\Steam` (`InstallPath`), and `HKLM\SOFTWARE\Valve\Steam` (`InstallPath`) with read-only registry access.

## Storage Accounting Semantics

NTFS + WOF compression exposes multiple distinct size quantities that must not be conflated:

1. **Logical Size (`EndOfFile`)**: Uncompressed byte count visible to applications and hashes.
2. **Compressed Storage Usage (`GetCompressedFileSizeW`)**: Bytes reported by Windows as compressed file storage. On uncompressed non-cluster-aligned files, returns logical size rather than cluster allocation; on WOF LZX files (Windows 11 Build 26300), returns cluster-aligned compressed storage.
3. **Stream Allocation (`FileStandardInfo.AllocationSize` / `FileStreamInfo`)**: Actual NTFS cluster allocation for non-resident streams. Tiny MFT-resident files (< ~700 bytes) live inside the 1 KiB MFT record and report logical size rather than cluster allocation.
4. **Volume Free-Space Delta**: Observed change in volume free bytes (`GetDiskFreeSpaceExW`). Useful only as a coarse check because concurrent OS background writes introduce noise.

## Safety Boundaries

- **DT-001 / Self-Test / Benchmark Enforcement**: Mutating validation routines require a validated disposable root (`PathSafety.TryValidateDisposableTestRoot`) that cannot be a drive root, Windows system path, or discovered Steam path.
- **DT-003 Game Operation Enforcement**: `compress` and `restore` require explicit operator confirmation (`--confirm`), pass all pre-flight checks (valid containment, non-reparse root, no active game process, no active Steam transfer flags, NTFS volume, sufficient free-space headroom), and record every executed operation in the local JSONL audit log.
