# DepotTithe Validation Evidence (DT-001, DT-002 & DT-003)

This document records empirical validation executed directly on Windows 11 x64 alongside isolated unit tests. Live Windows results and simulated/mocked unit tests are explicitly separated.

## 1. Execution Environment

- **Operating System:** Microsoft Windows 11 Home 10.0.26300 Build 26300 (64-bit)
- **.NET SDK / Runtime:** .NET SDK 10.0.301 / .NET Runtime 10.0.9 (x64)
- **Git:** `2.52.0.windows.1` (repository identity verified via `~/.gitconfig-xanible`: `Xanible <17558464+Xanible@users.noreply.github.com>`)
- **Validation Sessions:** Verified in **both** standard non-elevated user mode (`SeChangeNotifyPrivilege` only, Developer Mode off) and elevated Administrator mode (`SeCreateSymbolicLinkPrivilege`, `SeBackupPrivilege`, `SeRestorePrivilege` present in token). DepotTithe itself never triggers UAC or auto-elevates.
- **`compact.exe`:** `C:\Windows\System32\compact.exe`
- **WOF API:** `WofUtil.dll` (`WofIsExternalFile`) + Win32 `DeviceIoControl` (`FSCTL_SET_EXTERNAL_BACKING = 0x0009030C`, `FSCTL_DELETE_EXTERNAL_BACKING = 0x00090314`) verified live.
- **NTFS Volumes:** `C:\` (NTFS, 4096-byte clusters, compression supported) and `D:\` (NTFS, 4096-byte clusters, compression supported)

## 2. Validated Compression Backend Semantics (Live Windows Execution)

| Backend / Operation | Native Mechanism | Verified Behavior |
| --- | --- | --- |
| `CompactExeBackend` Compress | `compact.exe /C /EXE:LZX /A <file>` (`ArgumentList`, `UseShellExecute=false`) | Compresses eligible regular/hidden/read-only files with WOF LZX (32 KiB chunks). Skips already-compressed files unless `/F` is supplied. Leaves incompressible files uncompressed cleanly. |
| `CompactExeBackend` Decompress | `compact.exe /U /EXE /A <file>` | Uncompresses WOF executable-compressed files. `/EXE` is required per `compact /?`; omitting `/EXE` leaves WOF files compressed. Idempotent on already-uncompressed files. |
| `WofNativeBackend` Compress | `DeviceIoControl(FSCTL_SET_EXTERNAL_BACKING = 0x0009030C)` with 20-byte `WOF_EXTERNAL_INFO` + `FILE_PROVIDER_EXTERNAL_INFO_V1` | Compresses in-process with bounded parallelism, cancellation, and progress. Treats `ERROR_COMPRESSION_NOT_BENEFICIAL` (`344`) as clean uncompressed success; temporarily clears and restores `FILE_ATTRIBUTE_READONLY`. |
| `WofNativeBackend` Decompress | `DeviceIoControl(FSCTL_DELETE_EXTERNAL_BACKING = 0x00090314)` | Restores WOF-backed files in-process. Treats `ERROR_OBJECT_NOT_EXTERNALLY_BACKED` (`342`) as clean idempotent no-op. |

Prohibited `compact.exe` arguments (`/CompactOs`, `/WinDir`, `/S`) are blocked by `CompactExeBackend.AssertSafeArguments` and covered by unit tests.

## 3. DT-001 Disposable NTFS Corpus Results (Live Windows — Standard & Elevated)

Executed via `depottithe self-test` and `DepotTithe.Windows.Tests` against disposable `%TEMP%\DepotTithe-SelfTest-*` corpora on NTFS (`C:\`, 4096-byte clusters). No Steam installation was mutated.

### Per-File Measurements & SHA-256 Verification

| Fixture (`corpus\...`) | Logical (B) | After `/C /EXE:LZX` `GetCompressedFileSizeW` (B) | After `/C /EXE:LZX` `AllocationSize` (B) | Backing After Compress | Backing After Restore | SHA-256 Before = Compress = Restore |
| --- | ---: | ---: | ---: | --- | --- | --- |
| `compressible\repetitive_text.txt` | 2,097,152 | 16,384 | 16,384 | `WofFileProvider` (`Lzx`) | `Uncompressed` | **MATCH** |
| `compressible\structured_zeros.bin` | 1,048,576 | 4,096 | 4,096 | `WofFileProvider` (`Lzx`) | `Uncompressed` | **MATCH** |
| `compressible\semi_compressible.bin` | 262,144 | 118,784 | 118,784 | `WofFileProvider` (`Lzx`) | `Uncompressed` | **MATCH** |
| `nested\level1\level2\deep_compressible.dat` | 524,288 | 4,096 | 4,096 | `WofFileProvider` (`Lzx`) | `Uncompressed` | **MATCH** |
| `unicode\日本語_Ελληνικά_Кириллица_тест.txt` | 262,144 | 4,096 | 4,096 | `WofFileProvider` (`Lzx`) | `Uncompressed` | **MATCH** |
| `folder with spaces\game asset file 01.dat` | 262,144 | 4,096 | 4,096 | `WofFileProvider` (`Lzx`) | `Uncompressed` | **MATCH** |
| `edge_cases\hidden_compressible.dat` (Hidden) | 262,144 | 4,096 | 4,096 | `WofFileProvider` (`Lzx`) | `Uncompressed` | **MATCH** |
| `edge_cases\readonly_compressible.dat` (ReadOnly) | 262,144 | 4,096 | 4,096 | `WofFileProvider` (`Lzx`) | `Uncompressed` | **MATCH** |
| `edge_cases\empty.bin` | 0 | 0 | 0 | `Uncompressed` | `Uncompressed` | **MATCH** |
| `edge_cases\tiny_resident.txt` (MFT-resident) | 64 | 64 | 64 | `Uncompressed` | `Uncompressed` | **MATCH** |
| `edge_cases\unaligned_5000b.bin` | 5,000 | 5,000 | **8,192** | `Uncompressed` | `Uncompressed` | **MATCH** |
| `incompressible\pseudorandom.bin` | 524,288 | 524,288 | 524,288 | `Uncompressed` | `Uncompressed` | **MATCH** |
| `already_compressed\pre_wof_lzx.dat` | 524,288 | 4,096 | 4,096 | `WofFileProvider` (`Lzx`) | `Uncompressed` | **MATCH** |
| `already_compressed\pre_ntfs_classic.dat` | 524,288 | 65,536 (no `/F`) -> 4,096 (`/F`) | 65,536 -> 4,096 | `NtfsClassic` -> `WofFileProvider` | `Uncompressed` | **MATCH** |
| `locked\exclusively_locked.dat` (Open Write Lock) | 262,144 | 262,144 (Sharing Violation) | 262,144 | `Uncompressed` | `Uncompressed` | **MATCH** |
| `restricted\no_write_acl.dat` (Deny Write ACL) | 262,144 | Standard: `262,144` (Exit 1); Admin: `4,096` (see note below) | Standard: `262,144`; Admin: `4,096` | Standard: `Uncompressed`; Admin: `WOF/Lzx` | `Uncompressed` | **MATCH** |

### Safety & Skipped Entry Verification (Live Elevated Windows 11)

- **Directory Junction (`links\junction_to_external`)**: Created natively via `FSCTL_SET_REPARSE_POINT` (`IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003`). Skipped (`DirectoryReparsePoint`), external sentinel untouched and SHA-256 verified.
- **Directory Symbolic Link (`links\dir_symlink_to_external`)**: Created natively via `CreateSymbolicLinkW` (`IO_REPARSE_TAG_SYMLINK = 0xA000000C`, elevated session). Skipped (`DirectoryReparsePoint`), external sentinel untouched and SHA-256 verified.
- **File Symbolic Link (`links\symlink_to_external.txt`)**: Created natively via `CreateSymbolicLinkW` (`IO_REPARSE_TAG_SYMLINK = 0xA000000C`, elevated session). Skipped (`FileReparsePoint`), external sentinel untouched and SHA-256 verified.
- **Multiply-Linked Hardlinks (`links\hardlink_a.dat`, `links\hardlink_b.dat`)**: Detected via `GetFileInformationByHandle` (`nNumberOfLinks = 2`), skipped (`MultipleHardLinks`), untouched and SHA-256 verified.
- **Locked File & ACL Elevation Reevaluation**:
  - **Exclusively locked file (`locked\exclusively_locked.dat`)**: Fails safely with a sharing violation in **both** standard and elevated sessions for both `CompactExeBackend` and `WofNativeBackend`, while surrounding files complete cleanly.
  - **Deny-Write ACL nuance (Standard vs. Elevated)**: Under a standard user token, `compact.exe` fails cleanly with `ExitCode = 1` (`Access is denied.`) on `no_write_acl.dat`. Under an elevated Administrator token, `compact.exe` activates `SeBackupPrivilege`/`SeRestorePrivilege` and bypasses the Deny-Write ACE. This reinforces DepotTithe's policy of never auto-elevating privileges.

## 4. DT-003 Backend Benchmark Results (Live Windows Execution)

Executed via `depottithe benchmark --files 100 --file-size-kb 256` against a disposable 100-file, 25.0 MiB mixed-compressibility NTFS corpus (`C:\`, 4096-byte clusters):

| Backend Pass | Compressed Total | Compress Time | Compress Throughput | Restore Time | Restore Throughput | SHA-256 Parity |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| `CompactExe` (1 worker) | 7.9 MiB | 1,978 ms | 12.64 MiB/s | 1,637 ms | 15.27 MiB/s | **MATCH** |
| `WofNative` (1 worker) | 7.9 MiB | 369 ms | 67.74 MiB/s (**5.4×**) | 97 ms | 256.84 MiB/s (**16.9×**) | **MATCH** |
| `WofNative` (8 workers) | 7.9 MiB | **70 ms** | **357.59 MiB/s (28.3×)** | **16 ms** | **1,586.41 MiB/s (102×)** | **MATCH** |

All three passes produced identical compressed storage totals (`7.9 MiB`) and 100% matching SHA-256 hashes before compression, after compression, and after restoration.

## 5. Filesystem & WOF Measurement Findings & Limitations

1. **Classic NTFS Attribute Is Not Set by WOF**: All WOF LZX-compressed files report `HasNtfsCompressedAttribute = false` (`FILE_ATTRIBUTE_COMPRESSED` is `0`).
2. **WOF Hides `IO_REPARSE_TAG_WOF` from Normal User-Mode Enumeration**: `wof.sys` transparently conceals both `FILE_ATTRIBUTE_REPARSE_POINT` and `:WofCompressedData` from standard user-mode `FindFirstFileW`, `FileAttributeTagInfo`, and `FileStreamInfo`. `WofIsExternalFile` (`WofUtil.dll`) is mandatory and returns an 8-byte `WOF_FILE_COMPRESSION_INFO_V1` structure on Windows 11 Build 26300.
3. **`GetCompressedFileSizeW` vs. NTFS Cluster Allocation**:
   - On non-cluster-aligned **uncompressed** files (`unaligned_5000b.bin`), `GetCompressedFileSizeW` returns logical size (`5,000 B`) while `AllocationSize` reports cluster allocation (`8,192 B`). On live read-only scan of Steam AppID `993090` (*Lossless Scaling*, 440 files), cluster slack accounts for `+785,800 B` (`175.3 MiB` vs. `176.0 MiB`).
   - On **WOF LZX-compressed** files (`semi_compressible.bin`), both APIs returned cluster-aligned `118,784 B` (29 × 4096 B).
4. **MFT-Resident Tiny Files**: `tiny_resident.txt` (64 B) occupies 0 external clusters (stored inside its 1 KiB MFT record), yet Windows reports `64 B` across logical, compressed, and allocation sizes.
5. **Volume Free-Space Deltas**: `GetDiskFreeSpaceExW` reflects concurrent OS writes and cannot be used for exact per-file accounting.

## 6. DT-002 & DT-003 Steam Discovery, Planning & Integration Results

### Live Read-Only Windows Execution
- `depottithe scan`: Discovered 1 Steam root (`c:\program files (x86)\steam`), 2 libraries (`c:\program files (x86)\steam`, `D:\SteamLibrary`), 36 manifests (`19 Valid`, `17 MissingInstallDirectory` stale manifests diagnosed gracefully).
- `depottithe plan 993090 --skip-incompressible-ext` (*Lossless Scaling*): Passed all 6 pre-flight checks (`GAME_FOUND`, `CONTAINMENT_VERIFIED`, `STEAM_STATE_IDLE`, `NO_GAME_PROCESS_RUNNING`, `VOLUME_NTFS_OK`, `FREE_SPACE_OK`), planned `439` files, excluded `1` incompressible extension file, `0` skipped safety entries.
- `depottithe compress 993090` (without `--confirm`): Refused execution cleanly with exit code `1` and zero mutations.

### Live Disposable Steam Library End-to-End DT-003 Execution (`DepotTithe.Windows.Tests`)
- `LiveWindowsCoordinator_SyntheticSteamLibrary_PlansCompressesRestoresAndWritesAuditLog`: Verified full `plan` -> unconfirmed refusal -> confirmed `WofNative` LZX compression (with `--skip-incompressible-ext` skipping `.png`) -> SHA-256 verification -> confirmed `WofNative` restoration -> SHA-256 verification -> 2 JSONL records persisted & queried in `AuditLogStore`.

### Automated Test Summary (`dotnet test DepotTithe.sln --configuration Release`)

| Test Project | Kind | Total | Passed | Failed |
| --- | --- | ---: | ---: | ---: |
| `DepotTithe.Core.Tests` | Pure unit tests (VDF/ACF parser, path safety, Steam discovery edge cases, DT-003 preflight/confirmation/audit log) | 37 | 37 | 0 |
| `DepotTithe.Windows.Tests` | Live Windows NTFS/WOF/`compact.exe`/`WofNativeBackend`/coordinator/benchmark integration tests (disposable fixtures) | 13 | 13 | 0 |
| **Total** | | **50** | **50** | **0** |
