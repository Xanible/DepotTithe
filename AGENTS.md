# AGENTS.md — DepotTithe Engineering & Agent Guidelines

## Project Scope

**DepotTithe** is an independent, MIT-licensed Windows desktop utility (future WPF + MVVM) for discovering installed Steam games and reducing their physical NTFS storage footprint using native Windows transparent filesystem compression (WOF / `compact.exe` LZX).

DepotTithe operates **local-first** with zero telemetry, zero network dependencies, and no GPL-derived source code. All OS interactions rely strictly on documented Microsoft Windows APIs and system executables.

## Repository Layout

```text
DepotTithe/
├── src/
│   ├── DepotTithe.Core/          # Cross-platform-safe domain models, VDF/ACF parser, Steam discovery, safety validators
│   ├── DepotTithe.Windows/       # Win32/WOF interop, supervised compact.exe backend, NTFS traversal, Steam registry reader
│   └── DepotTithe.Cli/           # Diagnostic & validation CLI (`depottithe`: doctor, scan, info, self-test)
├── tests/
│   ├── DepotTithe.Core.Tests/    # Pure xUnit unit tests (parser, discovery, safety boundaries)
│   └── DepotTithe.Windows.Tests/ # Real Windows NTFS/WOF/compact.exe integration tests against disposable fixtures
├── docs/
│   ├── ARCHITECTURE.md           # Layering, native API design, measurement semantics
│   ├── PRIOR_ART.md              # Existing tools and DepotTithe's differentiation
│   ├── ROADMAP.md                # Milestone progression (DT-001 through future GUI)
│   └── VALIDATION.md             # Empirical Windows test & SHA-256 verification evidence
├── .github/workflows/ci.yml      # Windows CI build & test workflow
├── Directory.Build.props         # Shared compiler, analyzer, nullable, and metadata settings
└── DepotTithe.sln                # .NET 10 solution
```

## Architectural Decisions

1. **Strict Core vs. Windows Separation**:
   - `DepotTithe.Core` targets `net10.0` with no P/Invoke or registry calls. It owns Valve KeyValues parsing, Steam library/manifest modeling, path-containment rules, SHA-256 verification helpers, and operation reporting models.
   - `DepotTithe.Windows` targets `net10.0-windows` (`SupportedOSPlatformVersion` 10.0.17763.0) and encapsulates Win32 P/Invoke (`WofIsExternalFile`, `GetCompressedFileSizeW`, `GetFileInformationByHandle`, `GetFileInformationByHandleEx`, `FindFirstFileW`, `GetVolumeInformationW`, `GetDiskFreeSpaceW`), supervised `compact.exe` execution, and read-only Steam registry lookups.
2. **Supervised File-Level `compact.exe` Execution**:
   - Rather than passing `/S` to `compact.exe` and letting an external tool blindly walk directories, DepotTithe enumerates directories itself without following junctions, symlinks, or unapproved reparse points, skips multiply-linked hardlinks (`nNumberOfLinks > 1`), validates root containment, and passes concrete approved file paths to `C:\Windows\System32\compact.exe` via `ProcessStartInfo.ArgumentList` (`UseShellExecute = false`).
3. **True WOF Compression Inspection**:
   - Compression state is never inferred solely from `FileAttributes.Compressed`. DepotTithe inspects `WofIsExternalFile` (`WofUtil.dll`), reparse tags (`IO_REPARSE_TAG_WOF = 0x80000017` vs path-redirection tags), `GetCompressedFileSizeW`, and `FileStreamInfo` / `FileStandardInfo` allocation sizes.
4. **Untrusted Metadata Handling**:
   - Steam registry entries, `libraryfolders.vdf`, `appmanifest_*.acf`, and filesystem metadata are treated as untrusted input with parser depth/size limits, canonical path containment checks, and non-fatal diagnostics.

## Safety Invariants (Non-Negotiable)

Every contributor and coding agent **must** uphold these invariants:

1. **Never modify Windows system compression configuration** or invoke `/CompactOs` or `/WinDir`.
2. **Never modify Steam manifests** (`.acf` or `.vdf`) or delete game files.
3. **Never traverse outside an approved target directory**: validate canonical paths against their root boundary before inspection or mutation.
4. **Never follow directory junctions, symbolic links, or unapproved reparse points**: distinguish `IO_REPARSE_TAG_WOF` (WOF-backed regular file) from path-redirection reparse points (`IO_REPARSE_TAG_MOUNT_POINT`, `IO_REPARSE_TAG_SYMLINK`, etc.).
5. **Skip multiply-linked files (`nNumberOfLinks > 1`)** until explicit hardlink semantics are designed and verified.
6. **Never automatically elevate privileges** (no UAC prompts, no `runas` verbs).
7. **Invoke system executables without shell interpolation**: always use `UseShellExecute = false`, explicit `System32` path, and `ArgumentList`.
8. **Restrict mutating operations during DT-001/DT-002 to disposable test fixtures**: never compress an actual Steam game installation without explicit operator authorization and the DT-003 operational guardrails.
9. **Report failures and measurement limitations honestly**: never mask partial failures, permission denials, or mocked vs. live Windows execution.

## Build & Test Instructions

Prerequisites: Windows 11 x64, .NET 10 SDK (`10.0.x`), NTFS volume for integration tests.

```powershell
# Restore & build
dotnet build DepotTithe.sln --configuration Release

# Run pure core unit tests
dotnet test tests/DepotTithe.Core.Tests/DepotTithe.Core.Tests.csproj

# Run live Windows NTFS/WOF/compact.exe integration tests (disposable temp fixtures only)
dotnet test tests/DepotTithe.Windows.Tests/DepotTithe.Windows.Tests.csproj

# Run CLI commands
dotnet run --project src/DepotTithe.Cli -- doctor
dotnet run --project src/DepotTithe.Cli -- scan
dotnet run --project src/DepotTithe.Cli -- info <appid>
dotnet run --project src/DepotTithe.Cli -- self-test
```

## Agent Workflow

- **Read before editing**: Review `AGENTS.md`, `docs/ARCHITECTURE.md`, and `docs/ROADMAP.md` before changing core behavior.
- **No scope creep**: Respect deferred features listed in `docs/ROADMAP.md` (do not add GUI, telemetry, background services, or non-Steam launchers prematurely).
- **Clean-room MIT implementation**: Consult Microsoft Learn documentation and Win32 header specifications; never copy code from GPL-licensed utilities.
- **Verification**: Any change to compression, filesystem inspection, or Steam parsing must be backed by both `DepotTithe.Core.Tests` and (for Windows code) live `DepotTithe.Windows.Tests` runs. Always distinguish live Windows execution results from unit/mocked tests in reports.
- **Git identity**: Commits in this repository must use the configured `Xanible` identity (`git config user.name` / `git config user.email`) and must not be published or pushed without explicit operator instruction.
