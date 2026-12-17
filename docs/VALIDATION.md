# DepotTithe Validation Evidence (DT-001 & DT-002)

This document records empirical validation executed directly on Windows 11 x64 alongside isolated unit tests. Live Windows results and simulated/mocked unit tests are explicitly separated.

## 1. Execution Environment

- **Operating System:** Microsoft Windows 11 Home 10.0.26300 Build 26300 (64-bit)
- **.NET SDK / Runtime:** .NET SDK 10.0.301 / .NET Runtime 10.0.9 (x64)
- **Git:** `2.52.0.windows.1` (repository identity verified via `~/.gitconfig-xanible`: `Xanible <17558464+Xanible@users.noreply.github.com>`)
- **Process Privilege Level:** Standard user (non-elevated; `SeChangeNotifyPrivilege` only; Developer Mode off)
- **`compact.exe`:** `C:\Windows\System32\compact.exe`
- **WOF API:** `WofUtil.dll` loaded, `WofIsExternalFile` exported and verified live
- **NTFS Volumes:** `C:\` (NTFS, 4096-byte clusters, compression supported) and `D:\` (NTFS, 4096-byte clusters, compression supported)

## 2. Validated `compact.exe` LZX Semantics (Live Windows Execution)

| Operation | Arguments Passed via `ArgumentList` (`UseShellExecute=false`) | Verified Behavior |
| --- | --- | --- |
| Compress (LZX) | `/C /EXE:LZX /A <file>` | Compresses eligible regular/hidden files with WOF LZX (32 KiB chunks). Skips already-compressed files (both WOF and classic NTFS) unless `/F` is supplied. Leaves incompressible files uncompressed without error. |
| Force Compress (LZX) | `/C /EXE:LZX /A /F <file>` | Forces re-compression of already-compressed files, including converting classic NTFS LZNT1 files to WOF LZX. Fails with exit code `1` (`Access is denied.`) on Deny-Write files. |
| Decompress (WOF) | `/U /EXE /A <file>` | Uncompresses WOF executable-compressed files back to regular uncompressed files. `/EXE` is **required** per `compact /?`—omitting `/EXE` only targets classic NTFS compression and leaves WOF files compressed. |
| Repeat Decompress | `/U /EXE /A <file>` (second pass) | Safe idempotent no-op on already-uncompressed files (exit code `0`). |

Prohibited arguments (`/CompactOs`, `/WinDir`, `/S`) are enforced by `CompactExeBackend.AssertSafeArguments` and verified in unit tests.

## 3. DT-001 Disposable NTFS Corpus Results (Live Windows Execution)

Executed via `depottithe self-test` and `DepotTithe.Windows.Tests.WindowsCompressionIntegrationTests` against disposable workspaces under `%TEMP%\DepotTithe-SelfTest-*` on NTFS (`C:\`, 4096-byte clusters). No Steam installation was mutated.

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
| `edge_cases\empty.bin` | 0 | 0 | 0 | `Uncompressed` | `Uncompressed` | **MATCH** |
| `edge_cases\tiny_resident.txt` (MFT-resident) | 64 | 64 | 64 | `Uncompressed` | `Uncompressed` | **MATCH** |
| `edge_cases\unaligned_5000b.bin` | 5,000 | 5,000 | **8,192** | `Uncompressed` | `Uncompressed` | **MATCH** |
| `incompressible\pseudorandom.bin` | 524,288 | 524,288 | 524,288 | `Uncompressed` | `Uncompressed` | **MATCH** |
| `already_compressed\pre_wof_lzx.dat` | 524,288 | 4,096 | 4,096 | `WofFileProvider` (`Lzx`) | `Uncompressed` | **MATCH** |
| `already_compressed\pre_ntfs_classic.dat` | 524,288 | 65,536 (no `/F`) -> 4,096 (`/F`) | 65,536 -> 4,096 | `NtfsClassic` -> `WofFileProvider` | `Uncompressed` | **MATCH** |
| `restricted\no_write_acl.dat` (Deny Write) | 262,144 | 262,144 (Exit 1: Access Denied) | 262,144 | `Uncompressed` | `Uncompressed` | **MATCH** |
| `restricted\no_write_precompressed_acl.dat` | 262,144 | 4,096 (Exit 1 on `/F`) | 4,096 | `WofFileProvider` (`Lzx`) | `Uncompressed` | **MATCH** |

### Safety & Skipped Entry Verification (Live Windows)

- **Directory Junction (`links\junction_to_external`)**: Created natively via `FSCTL_SET_REPARSE_POINT` (`IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003`) without `cmd.exe`. Detected during `FindFirstFileW` traversal, recorded as `DirectoryReparsePoint`, never traversed; external sentinel file remained uncompressed with unchanged SHA-256.
- **File Symbolic Link (`links\symlink_to_external.txt`)**: Attempted natively via `CreateSymbolicLinkW(..., SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE)`. Returned Win32 error `1314` (`A required privilege is not held by the client`) because the host runs non-elevated without Windows Developer Mode enabled. File symlink classification (`IO_REPARSE_TAG_SYMLINK = 0xA000000C`) is implemented and verified structurally; live symlink creation requires Developer Mode or `SeCreateSymbolicLinkPrivilege`.
- **Multiply-Linked Hardlinks (`links\hardlink_a.dat`, `links\hardlink_b.dat`)**: Created natively via `CreateHardLinkW`, inspected via `GetFileInformationByHandle` (`nNumberOfLinks = 2`), skipped as `MultipleHardLinks`, left untouched with unchanged SHA-256.
- **Partial Failures & Insufficient Permissions**: `no_write_acl.dat` failed `CompressPass1` and `RepeatCompressNoForce` with `ExitCode = 1` (`Access is denied.`) while all 14 other files succeeded cleanly. On `RepeatCompressForce` (`/F`), both `no_write_acl.dat` and `no_write_precompressed_acl.dat` failed safely with `ExitCode = 1`. Notably, on `RestorePass1` (`/U /EXE`), Windows WOF permitted removing external backing from `no_write_precompressed_acl.dat` even under a `Deny FileSystemRights.Write` ACL because logical file contents are unchanged.

## 4. Filesystem & WOF Measurement Findings & Limitations

1. **Classic NTFS Attribute Is Not Set by WOF**: All WOF LZX-compressed files report `HasNtfsCompressedAttribute = false` (`FILE_ATTRIBUTE_COMPRESSED` is `0`). Relying on `FileAttributes.Compressed` would misclassify every WOF-compressed game file as uncompressed.
2. **WOF Hides `IO_REPARSE_TAG_WOF` from Normal User-Mode Enumeration**: Even though WOF stores external backing metadata as `IO_REPARSE_TAG_WOF` (`0x80000017`) and compressed payload in `:WofCompressedData`, the `wof.sys` minifilter transparently conceals both `FILE_ATTRIBUTE_REPARSE_POINT` and the `:WofCompressedData` stream from standard user-mode `FindFirstFileW`, `FileAttributeTagInfo`, and `FileStreamInfo`. `WofIsExternalFile` (`WofUtil.dll`) is therefore mandatory for authoritative WOF detection, returning an 8-byte `WOF_FILE_COMPRESSION_INFO_V1` buffer on Windows 11 Build 26300.
3. **`GetCompressedFileSizeW` vs. NTFS Cluster Allocation**:
   - For non-cluster-aligned **uncompressed** files (`unaligned_5000b.bin`), `GetCompressedFileSizeW` returns logical size (`5,000 B`) while `FileStandardInfo.AllocationSize` reports actual cluster allocation (`8,192 B` = 2 × 4096 B clusters).
   - On live read-only inspection of Steam AppID `993090` (*Lossless Scaling*, 440 uncompressed files), `GetCompressedFileSizeW` totaled `183,809,856 B` (175.3 MiB) whereas `FileStandardInfo.AllocationSize` totaled `184,595,656 B` (176.0 MiB)—a **785,800 B** cluster-slack difference.
   - For **WOF LZX-compressed** files on Windows 11 Build 26300 (`semi_compressible.bin`), both `GetCompressedFileSizeW` and `AllocationSize` returned `118,784 B` (29 × 4096-byte clusters).
4. **MFT-Resident Tiny Files**: `tiny_resident.txt` (64 B) is stored directly inside its 1 KiB NTFS MFT record and consumes zero external data clusters, yet Windows reports `64 B` for logical size, `GetCompressedFileSizeW`, and `AllocationSize`.
5. **Volume Free-Space Deltas**: `GetDiskFreeSpaceExW` reflects whole-volume free space and is subject to concurrent OS background writes (pagefile, USN journal, MFT growth, Windows Defender/indexers), so it cannot serve as an exact per-file accounting metric.

## 5. DT-002 Steam Discovery Results

### Live Read-Only Windows Execution (`depottithe scan` / `depottithe info`)
- **Registry Detection:** `HKCU\Software\Valve\Steam\SteamPath` -> `c:\program files (x86)\steam` (`Exists = True`)
- **Libraries Discovered:** 2 (`c:\program files (x86)\steam` with 1 manifest; `D:\SteamLibrary` with 35 manifests)
- **Manifests Parsed:** 36 total — 19 `Valid`, 17 `MissingInstallDirectory` (real stale manifests diagnosed gracefully with `STALE_INSTALLATION` warnings)
- **Read-Only `info` Spot Checks:**
  - `depottithe info 993090` (*Lossless Scaling*): `Valid`, 440 files, 175.3 MiB logical / 176.0 MiB cluster allocation, 0 WOF compressed, 0 skipped.
  - `depottithe info 223870` (*Ys II*): `MissingInstallDirectory`, diagnosed cleanly without storage traversal.

### Automated Test Summary (`dotnet test DepotTithe.sln --configuration Release`)

| Test Project | Kind | Total | Passed | Failed |
| --- | --- | ---: | ---: | ---: |
| `DepotTithe.Core.Tests` | Pure unit tests (synthetic/mocked VDF, ACF, path safety, discovery edge cases) | 31 | 31 | 0 |
| `DepotTithe.Windows.Tests` | Live Windows NTFS/WOF/`compact.exe` integration + safety tests (disposable temp fixtures) | 10 | 10 | 0 |
| **Total** | | **41** | **41** | **0** |
