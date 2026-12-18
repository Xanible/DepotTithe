# DepotTithe

DepotTithe is an independent, open-source (MIT) Windows desktop utility for discovering installed Steam games and reducing their physical NTFS storage footprint through native Windows transparent filesystem compression (WOF / LZX).

> **Project Status:** Milestones **DT-001 (Compression Validation)**, **DT-002 (Read-Only Steam Discovery)**, **DT-003 (Controlled Game Compression Engine)**, and **DT-004 (WPF + MVVM Desktop Application)** are implemented and verified. Game compression and restoration require explicit confirmation (`--confirm` in CLI or confirmation dialog in WPF) and pass strict pre-flight safety checks.

## Design Priorities

- **Simplicity & Transparency:** Native Windows WOF compression via documented Microsoft Win32 FSCTLs (`FSCTL_SET_EXTERNAL_BACKING` / `FSCTL_DELETE_EXTERNAL_BACKING`) and supervised `compact.exe` fallback.
- **Accurate Storage Accounting:** Distinguishes logical size, `GetCompressedFileSizeW` compressed storage usage, NTFS stream allocation size, and volume-level accounting limitations.
- **Safety First:** Refuses to follow junctions or file/directory symlinks, skips multiply-linked hardlinks, validates path containment, detects running game processes and active Steam transfers, checks free-space headroom, never elevates privileges, and never touches CompactOS or Steam manifests.
- **Reproducible Restoration:** Verifies lossless LZX compression and restoration with SHA-256 hashes and records every executed game operation in a local JSONL audit log (`%LOCALAPPDATA%\DepotTithe\audit.jsonl`).
- **Local-First:** Zero telemetry, zero network requirements, MIT licensed.

## Quick Start

Requires Windows 11 x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/).

```powershell
# Build and run all unit, Windows integration, and WPF ViewModel tests
dotnet test DepotTithe.sln --configuration Release

# Launch the WPF desktop application
dotnet run --project src/DepotTithe.App --configuration Release

# Read-only diagnostics, Steam discovery, and dry-run planning
dotnet run --project src/DepotTithe.Cli -- doctor
dotnet run --project src/DepotTithe.Cli -- scan
dotnet run --project src/DepotTithe.Cli -- info <appid>
dotnet run --project src/DepotTithe.Cli -- plan <appid> [--skip-incompressible-ext]
dotnet run --project src/DepotTithe.Cli -- history [--appid <appid>]

# Operator-confirmed game compression & restoration (requires --confirm)
dotnet run --project src/DepotTithe.Cli -- compress <appid> --confirm [--algorithm LZX] [--backend wof|compact] [--skip-incompressible-ext]
dotnet run --project src/DepotTithe.Cli -- restore <appid> --confirm [--backend wof|compact]

# Disposable NTFS validation & backend benchmark (never touches Steam)
dotnet run --project src/DepotTithe.Cli -- self-test
dotnet run --project src/DepotTithe.Cli -- benchmark
```

All CLI commands also accept `--json` for structured output.

## Documentation

- [Architecture](docs/ARCHITECTURE.md)
- [Prior Art](docs/PRIOR_ART.md)
- [Roadmap](docs/ROADMAP.md)
- [Validation Evidence](docs/VALIDATION.md)
- [Agent & Engineering Guidelines](AGENTS.md)

## License

[MIT](LICENSE) — Copyright (c) 2026 Xanible.
