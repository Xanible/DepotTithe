# DepotTithe

DepotTithe is an independent, open-source (MIT) Windows desktop utility for discovering installed Steam games and reducing their physical NTFS storage footprint through native Windows transparent filesystem compression (WOF / LZX).

> **Project Status:** Milestones **DT-001 (Compression Validation)** and **DT-002 (Read-Only Steam Discovery)** implemented via CLI and automated test suites. No Steam games are mutated in these milestones; mutating compression operations are strictly restricted to disposable NTFS test fixtures.

## Design Priorities

- **Simplicity & Transparency:** Native Windows WOF compression via documented Microsoft APIs and supervised `compact.exe` invocation.
- **Accurate Storage Accounting:** Distinguishes logical size, `GetCompressedFileSizeW` compressed storage usage, stream allocation size, and volume-level accounting limitations.
- **Safety First:** Refuses to follow junctions/symlinks, distinguishes `IO_REPARSE_TAG_WOF` from path-redirection reparse points, skips multiply-linked hardlinks, validates path containment, never elevates privileges, and never touches CompactOS or Steam manifests.
- **Reproducible Restoration:** Verifies lossless LZX compression and `/U /EXE` restoration with before/after SHA-256 hashes.
- **Local-First:** Zero telemetry, zero network requirements, MIT licensed.

## Quick Start

Requires Windows 11 x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/).

```powershell
# Build the solution
dotnet build DepotTithe.sln

# Run all unit and Windows integration tests
dotnet test DepotTithe.sln

# Inspect environment prerequisites (read-only)
dotnet run --project src/DepotTithe.Cli -- doctor

# Discover installed Steam libraries and games (read-only)
dotnet run --project src/DepotTithe.Cli -- scan

# Inspect a specific Steam AppID in detail (read-only)
dotnet run --project src/DepotTithe.Cli -- info <appid>

# Run the disposable NTFS compression/restoration & SHA-256 self-test
dotnet run --project src/DepotTithe.Cli -- self-test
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
