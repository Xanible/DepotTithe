# DepotTithe

DepotTithe is a lightweight Windows 11 desktop utility and CLI for shrinking installed Steam games using native Windows transparent NTFS compression (Windows Overlay Filter / LZX).

Compressed games stay directly playable in Steam — Windows decompresses files on the fly as the game reads them, and you can restore any game back to its original uncompressed layout in a click.

<!-- Add a screenshot here once final UI review is approved (e.g., docs/assets/depottithe-library.png) -->

## What It Does

- **Finds your Steam libraries automatically** by reading Steam's registry path, `libraryfolders.vdf`, and `appmanifest_*.acf` files strictly read-only.
- **Shows real disk usage vs. Steam's manifest**, separating logical size, `GetCompressedFileSizeW` on-disk compressed size, and NTFS cluster allocation.
- **Estimates potential savings offline before you compress**, sampling 32 KiB chunks locally in under a second so you can spot already-compressed games (like modern Oodle/Kraken AAA titles) before spending time on them.
- **Compresses and restores directly via Windows WOF APIs** (`FSCTL_SET_EXTERNAL_BACKING` / `FSCTL_DELETE_EXTERNAL_BACKING`) with multi-threaded throughput and a supervised `compact.exe` fallback.
- **Logs every operation locally** to `%LOCALAPPDATA%\DepotTithe\audit.jsonl` with zero telemetry, zero background services, and zero network requests.

## Requirements

- Windows 11 x64 with games installed on NTFS drives
- [.NET 10 SDK](https://dotnet.microsoft.com/) (when building from source)

## Installation & Quick Start

Clone the repository and launch the desktop app:

```powershell
git clone https://github.com/Xanible/DepotTithe.git
cd DepotTithe
dotnet run --project src/DepotTithe.App --configuration Release
```

To build standalone `win-x64` release zip packages with SHA-256 checksums:

```powershell
.\scripts\publish-release.ps1
# Or bundle the .NET runtime:
.\scripts\publish-release.ps1 -SelfContained
```

## CLI Usage

Every inspection, planning, and compression feature is also available from the command line:

```powershell
# Check Windows WOF readiness and NTFS drives (read-only)
dotnet run --project src/DepotTithe.Cli -- doctor

# List discovered Steam libraries and games (read-only)
dotnet run --project src/DepotTithe.Cli -- scan

# Inspect a game's disk usage and offline compressibility estimate (read-only)
dotnet run --project src/DepotTithe.Cli -- info <appid>

# Run pre-flight safety checks without modifying any files
dotnet run --project src/DepotTithe.Cli -- plan <appid>

# Compress or restore a game (requires explicit --confirm)
dotnet run --project src/DepotTithe.Cli -- compress <appid> --confirm --algorithm LZX
dotnet run --project src/DepotTithe.Cli -- restore <appid> --confirm

# View local operation history
dotnet run --project src/DepotTithe.Cli -- history
```

You can also run the disposable NTFS validation test or backend benchmark without touching any Steam directory:

```powershell
dotnet run --project src/DepotTithe.Cli -- self-test
dotnet run --project src/DepotTithe.Cli -- benchmark
```

All CLI commands support `--json` for machine-readable output.

## Realistic Expectations & Limitations

DepotTithe uses the same built-in Windows Overlay Filter (`wof.sys`) LZX engine exposed by `compact.exe` — there is no proprietary compression format or magic ratio beyond what Windows itself provides.

- **Games that benefit most:** Titles that ship uncompressed or loosely packed assets (older Unreal Engine 3/4 games, Unity games, simulation titles, and heavily modded Bethesda installs) often save **25–60%**.
- **Games that barely shrink:** Modern AAA titles whose archives are already compressed with Oodle, Kraken, or Zstd (for example, *Cyberpunk 2077*), as well as media-heavy visual novels, typically save **2–8%** and are usually not worth compressing. Use **Inspect** / **Scan All** first to check.
- **DirectStorage titles:** Games using `dstorage.dll` / `dstoragecore.dll` are flagged with a pre-flight warning because WOF compression can interfere with fast NVMe streaming paths.
- **After Steam updates:** When Steam patches a compressed file, Windows transparently decompresses that specific file; unaffected files stay compressed. Re-running **Inspect** flags partially compressed titles so you can top them up if desired.
- **NTFS only:** FAT32 and exFAT volumes do not support WOF compression.

## Safety Considerations

- Never modifies Steam manifests (`.acf` / `.vdf`), never deletes game files, and never runs CompactOS system compression.
- Never follows directory junctions, file/directory symbolic links, or unapproved reparse points, and skips multiply-linked hardlinks (`nNumberOfLinks > 1`).
- Verifies target containment inside `<library>/steamapps/common/`, checks for running processes inside the game folder, checks Steam download/update `StateFlags`, and checks free-space headroom before allowing any write.
- Requires explicit confirmation (`--confirm` in CLI, confirmation dialog in the desktop app) before modifying any installed game, and never auto-elevates via UAC.

## Running Tests

```powershell
dotnet test DepotTithe.sln --configuration Release
```

The test suite includes pure unit tests (`DepotTithe.Core.Tests`), WPF ViewModel tests (`DepotTithe.App.Tests`), and live Windows NTFS/WOF integration tests (`DepotTithe.Windows.Tests`) run strictly against disposable temp folders.

## Technical Documentation

- [Architecture](docs/ARCHITECTURE.md) — layering, Win32/WOF interop, and NTFS storage accounting semantics
- [Validation Evidence](docs/VALIDATION.md) — empirical Windows 11 SHA-256 integrity, safety, and benchmark results
- [Prior Art](docs/PRIOR_ART.md) — existing open-source tools and clean-room MIT design notes
- [Roadmap](docs/ROADMAP.md) — milestone status and intentionally out-of-scope features

## License

MIT — Copyright (c) 2026 Xanible. See [LICENSE](LICENSE).
