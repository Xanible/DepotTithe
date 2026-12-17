using DepotTithe.Core.Storage;

namespace DepotTithe.Core.Steam;

public enum SteamDiagnosticSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

public sealed record SteamDiagnostic(
    string Code,
    SteamDiagnosticSeverity Severity,
    string Message,
    string? SourcePath = null);

public sealed record SteamInstallationInfo(
    string RootPath,
    string Source,
    bool Exists);

public sealed record SteamLibraryInfo(
    string LibraryPath,
    string SteamAppsPath,
    string CommonPath,
    string? Label,
    string? ContentId,
    bool Exists,
    bool IsAccessible,
    int ManifestCount,
    IReadOnlyList<SteamDiagnostic> Diagnostics);

public enum SteamGameStatus
{
    Valid = 0,
    MissingInstallDirectory = 1,
    InvalidInstallPath = 2,
    InaccessibleInstallDirectory = 3,
    ReparsePointInstallDirectory = 4,
    MalformedManifest = 5,
    DuplicateAppId = 6,
}

public sealed record SteamGameEntry(
    uint AppId,
    string Name,
    string InstallDirName,
    string? ResolvedInstallPath,
    string LibraryPath,
    string ManifestPath,
    long? ManifestInstalledSizeBytes,
    string? BuildId,
    uint? StateFlags,
    SteamGameStatus Status,
    bool IsInstallDirReparsePoint,
    uint InstallDirReparseTag,
    IReadOnlyList<SteamDiagnostic> Diagnostics);

public sealed record SteamDiscoveryReport(
    IReadOnlyList<SteamInstallationInfo> Installations,
    IReadOnlyList<SteamLibraryInfo> Libraries,
    IReadOnlyList<SteamGameEntry> Games,
    IReadOnlyList<SteamDiagnostic> Diagnostics)
{
    public IReadOnlyList<SteamGameEntry> FindByAppId(uint appId) =>
        Games.Where(g => g.AppId == appId).ToList();
}

public sealed record DirectoryProbeResult(
    bool Exists,
    bool IsAccessible,
    ReparsePointClassification ReparseClassification,
    uint ReparseTag,
    string? ErrorMessage);

public interface ISteamEnvironmentReader
{
    IReadOnlyList<SteamInstallationInfo> GetRegisteredSteamInstallations();
    bool FileExists(string path);
    bool DirectoryExists(string path);
    DirectoryProbeResult ProbeDirectory(string path);
    bool TryReadAllText(string path, out string content, out string? error);
    bool TryEnumerateManifestFiles(string steamAppsPath, out IReadOnlyList<string> manifestPaths, out string? error);
}
