# Prior Art

DepotTithe does not claim novel compression algorithms or kernel capabilities. Transparent executable compression on NTFS via the Windows Overlay Filter (WOF) and `compact.exe` is a well-established Windows feature with substantial open-source precedent.

## Notable Existing Implementations

| Project | Repository | Primary Stack / Approach | Notes |
| --- | --- | --- | --- |
| **CompactGUI** | https://github.com/IridiumIO/CompactGUI | .NET / WPF | Mature Windows GUI front-end for WOF compression (`WofUtil` / `compact`), includes community compression database, background watcher, and multi-launcher support. GPL-3.0 licensed. |
| **Xzen-Game-Manager** | https://github.com/Xzentosia/Xzen-Game-Manager | Desktop game manager | Combines Steam/game library discovery with WOF compression management and game utility workflows. |
| **Game-Compressor-Tauri** | https://github.com/KB01111/Game-Compressor-Tauri | Rust + Tauri | Cross-layer desktop front-end wrapping Windows transparent compression for game directories. |
| **compactrs** | https://github.com/IRedDragonICY/compactrs | Rust | Lightweight CLI/library focusing on Windows WOF compression performance and simplicity. |
| **LZX-Nexus-Game-Compressor** | https://github.com/2delgon/LZX-Nexus-Game-Compressor | Desktop utility | Focuses specifically on LZX game compression workflows on Windows. |

## DepotTithe's Intended Differentiation

DepotTithe is written cleanly from scratch under the **MIT license** using documented Microsoft APIs without incorporating source code from GPL-licensed tools. Its focus is deliberately narrow and verifiable:

1. **Simplicity & Minimal Surface Area:** Focused strictly on Steam libraries and native Windows WOF compression—no telemetry, no online databases, no background daemon, no AI features.
2. **Transparent, Auditable Operation:** Explicitly separates read-only discovery/inspection from mutating actions and exposes raw Win32/WOF measurements alongside clear CLI diagnostics.
3. **Accurate Storage Accounting:** Explicitly distinguishes logical size, `GetCompressedFileSizeW`, unnamed `$DATA` allocation, and total NTFS stream allocation (including `:WofCompressedData`), documenting measurement limitations rather than hiding them.
4. **Defensive Filesystem Safety:** Never follows junctions or symlinks during traversal, distinguishes `IO_REPARSE_TAG_WOF` from path-redirection reparse points, skips multiply-linked hardlinks, validates Steam manifest paths as untrusted input, and never modifies Steam manifests or CompactOS settings.
5. **Reproducible Restoration:** Treats lossless `/U /EXE` restoration and SHA-256 verification as first-class requirements rather than an afterthought.
