using System.Globalization;
using System.Text.RegularExpressions;
using DepotTithe.Core.Safety;
using DepotTithe.Core.Storage;

namespace DepotTithe.Core.Steam;

public sealed partial class SteamDiscoveryService
{
    private readonly ISteamEnvironmentReader _reader;

    public SteamDiscoveryService(ISteamEnvironmentReader reader)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
    }

    public SteamDiscoveryReport Discover(string? explicitSteamRootOverride = null)
    {
        List<SteamDiagnostic> diagnostics = [];
        List<SteamInstallationInfo> installations = [];

        if (!string.IsNullOrWhiteSpace(explicitSteamRootOverride))
        {
            string normalizedOverride = NormalizeCandidateRoot(explicitSteamRootOverride);
            bool exists = _reader.DirectoryExists(normalizedOverride);
            installations.Add(new SteamInstallationInfo(normalizedOverride, "CLI Override", exists));
            if (!exists)
            {
                diagnostics.Add(new SteamDiagnostic(
                    "STEAM_OVERRIDE_NOT_FOUND",
                    SteamDiagnosticSeverity.Error,
                    $"Specified Steam root '{normalizedOverride}' does not exist.",
                    normalizedOverride));
            }
        }
        else
        {
            IReadOnlyList<SteamInstallationInfo> fromRegistry = _reader.GetRegisteredSteamInstallations();
            HashSet<string> seenRoots = new(StringComparer.OrdinalIgnoreCase);
            foreach (SteamInstallationInfo candidate in fromRegistry)
            {
                string normalized = NormalizeCandidateRoot(candidate.RootPath);
                if (seenRoots.Add(normalized))
                {
                    installations.Add(candidate with { RootPath = normalized });
                }
            }

            if (installations.Count == 0)
            {
                diagnostics.Add(new SteamDiagnostic(
                    "STEAM_NOT_FOUND",
                    SteamDiagnosticSeverity.Warning,
                    "No Steam installation paths were found in the Windows registry."));
            }
        }

        // Collect candidate library roots (deduplicated by canonical path).
        Dictionary<string, LibraryCandidate> libraryCandidates = new(StringComparer.OrdinalIgnoreCase);

        foreach (SteamInstallationInfo installation in installations)
        {
            if (!installation.Exists)
            {
                diagnostics.Add(new SteamDiagnostic(
                    "STEAM_ROOT_MISSING",
                    SteamDiagnosticSeverity.Warning,
                    $"Steam installation root from '{installation.Source}' does not exist: '{installation.RootPath}'.",
                    installation.RootPath));
                continue;
            }

            AddLibraryCandidate(libraryCandidates, installation.RootPath, label: "Primary Steam Root", contentId: null);

            string libraryFoldersPath = Path.Combine(installation.RootPath, "steamapps", "libraryfolders.vdf");
            if (!_reader.FileExists(libraryFoldersPath))
            {
                diagnostics.Add(new SteamDiagnostic(
                    "LIBRARYFOLDERS_MISSING",
                    SteamDiagnosticSeverity.Warning,
                    $"libraryfolders.vdf was not found under '{installation.RootPath}'. Falling back to primary steamapps directory only.",
                    libraryFoldersPath));
                continue;
            }

            if (!_reader.TryReadAllText(libraryFoldersPath, out string vdfText, out string? readError))
            {
                diagnostics.Add(new SteamDiagnostic(
                    "LIBRARYFOLDERS_READ_ERROR",
                    SteamDiagnosticSeverity.Error,
                    $"Failed to read libraryfolders.vdf: {readError}",
                    libraryFoldersPath));
                continue;
            }

            KeyValuesParseResult parsed = KeyValuesParser.Parse(vdfText);
            if (!parsed.Succeeded || parsed.Root is null)
            {
                foreach (KeyValuesDiagnostic err in parsed.Diagnostics)
                {
                    diagnostics.Add(new SteamDiagnostic(
                        "LIBRARYFOLDERS_MALFORMED",
                        SteamDiagnosticSeverity.Error,
                        $"Malformed libraryfolders.vdf ({err.Line}:{err.Column}): {err.Message}",
                        libraryFoldersPath));
                }

                continue;
            }

            ExtractLibrariesFromVdf(parsed.Root, libraryFoldersPath, libraryCandidates, diagnostics);
        }

        List<SteamLibraryInfo> libraries = [];
        List<SteamGameEntry> rawGames = [];

        foreach (LibraryCandidate candidate in libraryCandidates.Values.OrderBy(c => c.LibraryPath, StringComparer.OrdinalIgnoreCase))
        {
            List<SteamDiagnostic> libDiagnostics = [];
            string steamAppsPath = Path.Combine(candidate.LibraryPath, "steamapps");
            string commonPath = Path.Combine(steamAppsPath, "common");

            DirectoryProbeResult libProbe = _reader.ProbeDirectory(candidate.LibraryPath);
            if (!libProbe.Exists)
            {
                libDiagnostics.Add(new SteamDiagnostic(
                    "LIBRARY_MISSING",
                    SteamDiagnosticSeverity.Warning,
                    $"Steam library directory does not exist: '{candidate.LibraryPath}'.",
                    candidate.LibraryPath));

                libraries.Add(new SteamLibraryInfo(
                    candidate.LibraryPath,
                    steamAppsPath,
                    commonPath,
                    candidate.Label,
                    candidate.ContentId,
                    Exists: false,
                    IsAccessible: false,
                    ManifestCount: 0,
                    libDiagnostics));
                diagnostics.AddRange(libDiagnostics);
                continue;
            }

            if (!libProbe.IsAccessible)
            {
                libDiagnostics.Add(new SteamDiagnostic(
                    "LIBRARY_INACCESSIBLE",
                    SteamDiagnosticSeverity.Error,
                    $"Steam library directory is inaccessible: {libProbe.ErrorMessage ?? "access denied"}.",
                    candidate.LibraryPath));

                libraries.Add(new SteamLibraryInfo(
                    candidate.LibraryPath,
                    steamAppsPath,
                    commonPath,
                    candidate.Label,
                    candidate.ContentId,
                    Exists: true,
                    IsAccessible: false,
                    ManifestCount: 0,
                    libDiagnostics));
                diagnostics.AddRange(libDiagnostics);
                continue;
            }

            DirectoryProbeResult steamAppsProbe = _reader.ProbeDirectory(steamAppsPath);
            if (!steamAppsProbe.Exists)
            {
                libDiagnostics.Add(new SteamDiagnostic(
                    "STEAMAPPS_MISSING",
                    SteamDiagnosticSeverity.Warning,
                    $"steamapps directory not found in library '{candidate.LibraryPath}'.",
                    steamAppsPath));

                libraries.Add(new SteamLibraryInfo(
                    candidate.LibraryPath,
                    steamAppsPath,
                    commonPath,
                    candidate.Label,
                    candidate.ContentId,
                    Exists: true,
                    IsAccessible: true,
                    ManifestCount: 0,
                    libDiagnostics));
                diagnostics.AddRange(libDiagnostics);
                continue;
            }

            string? enumErr = null;
            IReadOnlyList<string> manifestPaths = [];
            if (!steamAppsProbe.IsAccessible ||
                !_reader.TryEnumerateManifestFiles(steamAppsPath, out manifestPaths, out enumErr))
            {
                libDiagnostics.Add(new SteamDiagnostic(
                    "STEAMAPPS_INACCESSIBLE",
                    SteamDiagnosticSeverity.Error,
                    $"Unable to enumerate manifests in '{steamAppsPath}': {enumErr ?? steamAppsProbe.ErrorMessage ?? "access denied"}.",
                    steamAppsPath));

                libraries.Add(new SteamLibraryInfo(
                    candidate.LibraryPath,
                    steamAppsPath,
                    commonPath,
                    candidate.Label,
                    candidate.ContentId,
                    Exists: true,
                    IsAccessible: false,
                    ManifestCount: 0,
                    libDiagnostics));
                diagnostics.AddRange(libDiagnostics);
                continue;
            }

            foreach (string manifestPath in manifestPaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                SteamGameEntry? entry = ParseManifest(manifestPath, candidate.LibraryPath, commonPath, diagnostics);
                if (entry is not null)
                {
                    rawGames.Add(entry);
                }
            }

            libraries.Add(new SteamLibraryInfo(
                candidate.LibraryPath,
                steamAppsPath,
                commonPath,
                candidate.Label,
                candidate.ContentId,
                Exists: true,
                IsAccessible: true,
                ManifestCount: manifestPaths.Count,
                libDiagnostics));
            diagnostics.AddRange(libDiagnostics);
        }

        // Detect duplicate AppIDs across libraries without discarding entries.
        Dictionary<uint, int> appIdCounts = rawGames
            .Where(g => g.AppId > 0)
            .GroupBy(g => g.AppId)
            .ToDictionary(g => g.Key, g => g.Count());

        List<SteamGameEntry> finalGames = new(rawGames.Count);
        foreach (SteamGameEntry game in rawGames)
        {
            if (game.AppId > 0 && appIdCounts.TryGetValue(game.AppId, out int count) && count > 1)
            {
                SteamDiagnostic dupDiag = new(
                    "DUPLICATE_APPID",
                    SteamDiagnosticSeverity.Warning,
                    $"AppID {game.AppId} ('{game.Name}') appears in {count} manifests/libraries.",
                    game.ManifestPath);

                diagnostics.Add(dupDiag);
                List<SteamDiagnostic> updatedDiags = [.. game.Diagnostics, dupDiag];
                SteamGameStatus status = game.Status == SteamGameStatus.Valid
                    ? SteamGameStatus.DuplicateAppId
                    : game.Status;

                finalGames.Add(game with { Status = status, Diagnostics = updatedDiags });
            }
            else
            {
                finalGames.Add(game);
            }
        }

        finalGames.Sort((a, b) =>
        {
            int cmp = a.AppId.CompareTo(b.AppId);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.LibraryPath, b.LibraryPath);
        });

        return new SteamDiscoveryReport(installations, libraries, finalGames, diagnostics);
    }

    private void ExtractLibrariesFromVdf(
        KeyValuesNode root,
        string sourcePath,
        Dictionary<string, LibraryCandidate> candidates,
        List<SteamDiagnostic> diagnostics)
    {
        KeyValuesNode container = root;
        if (!string.Equals(root.Key, "libraryfolders", StringComparison.OrdinalIgnoreCase) &&
            root.TryGetChild("libraryfolders", out KeyValuesNode? nested) &&
            nested is not null)
        {
            container = nested;
        }

        if (!container.IsObject)
        {
            diagnostics.Add(new SteamDiagnostic(
                "LIBRARYFOLDERS_INVALID_ROOT",
                SteamDiagnosticSeverity.Error,
                "libraryfolders.vdf root is not an object block.",
                sourcePath));
            return;
        }

        foreach (KeyValuesNode entry in container.Children)
        {
            // Ignore metadata keys such as "contentstatsid" or "TimeNextStatsReport"
            if (!uint.TryParse(entry.Key, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                continue;
            }

            string? rawPath = null;
            string? label = null;
            string? contentId = null;

            if (entry.IsObject)
            {
                // Modern format: "0" { "path" "D:\\SteamLibrary" "label" "" "contentid" "..." "apps" { ... } }
                entry.TryGetValue("path", out rawPath);
                entry.TryGetValue("label", out label);
                entry.TryGetValue("contentid", out contentId);
            }
            else
            {
                // Legacy format: "1" "D:\\SteamLibrary"
                rawPath = entry.Value;
            }

            if (string.IsNullOrWhiteSpace(rawPath))
            {
                diagnostics.Add(new SteamDiagnostic(
                    "LIBRARY_PATH_EMPTY",
                    SteamDiagnosticSeverity.Warning,
                    $"Library entry '{entry.Key}' in libraryfolders.vdf has an empty path.",
                    sourcePath));
                continue;
            }

            if (!TryNormalizeRootedLibraryPath(rawPath, out string normalizedLibPath, out string? error))
            {
                diagnostics.Add(new SteamDiagnostic(
                    "LIBRARY_PATH_INVALID",
                    SteamDiagnosticSeverity.Warning,
                    $"Ignoring invalid library path '{rawPath}' in libraryfolders.vdf: {error}",
                    sourcePath));
                continue;
            }

            AddLibraryCandidate(candidates, normalizedLibPath, string.IsNullOrWhiteSpace(label) ? null : label, contentId);
        }
    }

    private SteamGameEntry? ParseManifest(
        string manifestPath,
        string libraryPath,
        string commonPath,
        List<SteamDiagnostic> globalDiagnostics)
    {
        List<SteamDiagnostic> entryDiagnostics = [];
        uint? filenameAppId = TryExtractFilenameAppId(manifestPath);

        if (!_reader.TryReadAllText(manifestPath, out string content, out string? readError))
        {
            SteamDiagnostic diag = new(
                "MANIFEST_READ_ERROR",
                SteamDiagnosticSeverity.Error,
                $"Unable to read manifest '{manifestPath}': {readError}",
                manifestPath);
            entryDiagnostics.Add(diag);
            globalDiagnostics.Add(diag);

            return new SteamGameEntry(
                AppId: filenameAppId ?? 0,
                Name: "<unreadable manifest>",
                InstallDirName: string.Empty,
                ResolvedInstallPath: null,
                LibraryPath: libraryPath,
                ManifestPath: manifestPath,
                ManifestInstalledSizeBytes: null,
                BuildId: null,
                StateFlags: null,
                Status: SteamGameStatus.MalformedManifest,
                IsInstallDirReparsePoint: false,
                InstallDirReparseTag: 0,
                Diagnostics: entryDiagnostics);
        }

        KeyValuesParseResult parsed = KeyValuesParser.Parse(content);
        if (!parsed.Succeeded || parsed.Root is null || !parsed.Root.IsObject)
        {
            foreach (KeyValuesDiagnostic err in parsed.Diagnostics)
            {
                SteamDiagnostic diag = new(
                    "MANIFEST_MALFORMED",
                    SteamDiagnosticSeverity.Error,
                    $"Malformed manifest ({err.Line}:{err.Column}): {err.Message}",
                    manifestPath);
                entryDiagnostics.Add(diag);
                globalDiagnostics.Add(diag);
            }

            if (entryDiagnostics.Count == 0)
            {
                SteamDiagnostic diag = new(
                    "MANIFEST_MALFORMED",
                    SteamDiagnosticSeverity.Error,
                    "Manifest root is not a valid KeyValues object.",
                    manifestPath);
                entryDiagnostics.Add(diag);
                globalDiagnostics.Add(diag);
            }

            return new SteamGameEntry(
                AppId: filenameAppId ?? 0,
                Name: "<malformed manifest>",
                InstallDirName: string.Empty,
                ResolvedInstallPath: null,
                LibraryPath: libraryPath,
                ManifestPath: manifestPath,
                ManifestInstalledSizeBytes: null,
                BuildId: null,
                StateFlags: null,
                Status: SteamGameStatus.MalformedManifest,
                IsInstallDirReparsePoint: false,
                InstallDirReparseTag: 0,
                Diagnostics: entryDiagnostics);
        }

        KeyValuesNode appState = parsed.Root;
        if (!string.Equals(appState.Key, "AppState", StringComparison.OrdinalIgnoreCase) &&
            appState.TryGetChild("AppState", out KeyValuesNode? nestedAppState) &&
            nestedAppState is not null &&
            nestedAppState.IsObject)
        {
            appState = nestedAppState;
        }

        uint appId = 0;
        if (appState.TryGetValue("appid", out string? rawAppId) &&
            uint.TryParse(rawAppId, NumberStyles.None, CultureInfo.InvariantCulture, out uint parsedAppId))
        {
            appId = parsedAppId;
        }
        else if (filenameAppId.HasValue)
        {
            appId = filenameAppId.Value;
            SteamDiagnostic diag = new(
                "MANIFEST_APPID_MISSING",
                SteamDiagnosticSeverity.Warning,
                $"Manifest is missing a valid numeric 'appid'; inferred {appId} from filename.",
                manifestPath);
            entryDiagnostics.Add(diag);
            globalDiagnostics.Add(diag);
        }
        else
        {
            SteamDiagnostic diag = new(
                "MANIFEST_APPID_INVALID",
                SteamDiagnosticSeverity.Error,
                "Manifest lacks a valid numeric AppID in both content and filename.",
                manifestPath);
            entryDiagnostics.Add(diag);
            globalDiagnostics.Add(diag);
        }

        if (filenameAppId.HasValue && appId > 0 && filenameAppId.Value != appId)
        {
            SteamDiagnostic diag = new(
                "MANIFEST_APPID_MISMATCH",
                SteamDiagnosticSeverity.Warning,
                $"Manifest filename AppID ({filenameAppId.Value}) does not match internal appid ({appId}).",
                manifestPath);
            entryDiagnostics.Add(diag);
            globalDiagnostics.Add(diag);
        }

        appState.TryGetValue("name", out string? name);
        name = string.IsNullOrWhiteSpace(name) ? $"<AppID {appId}>" : name.Trim();

        appState.TryGetValue("installdir", out string? installDir);
        installDir ??= string.Empty;

        long? sizeOnDisk = null;
        if (appState.TryGetValue("SizeOnDisk", out string? rawSize) &&
            long.TryParse(rawSize, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedSize))
        {
            sizeOnDisk = parsedSize;
        }

        appState.TryGetValue("buildid", out string? buildId);
        if (string.IsNullOrWhiteSpace(buildId))
        {
            buildId = null;
        }

        uint? stateFlags = null;
        if (appState.TryGetValue("StateFlags", out string? rawStateFlags) &&
            uint.TryParse(rawStateFlags, NumberStyles.None, CultureInfo.InvariantCulture, out uint parsedStateFlags))
        {
            stateFlags = parsedStateFlags;
        }

        // Validate installdir as untrusted input strictly confined under <library>/steamapps/common
        if (!PathSafety.TryResolveSafeRelativeSubpath(commonPath, installDir, out string resolvedInstallPath, out string? pathRejection))
        {
            SteamDiagnostic diag = new(
                "INVALID_INSTALL_PATH",
                SteamDiagnosticSeverity.Error,
                $"Rejected untrusted installdir '{installDir}': {pathRejection}",
                manifestPath);
            entryDiagnostics.Add(diag);
            globalDiagnostics.Add(diag);

            return new SteamGameEntry(
                AppId: appId,
                Name: name,
                InstallDirName: installDir,
                ResolvedInstallPath: null,
                LibraryPath: libraryPath,
                ManifestPath: manifestPath,
                ManifestInstalledSizeBytes: sizeOnDisk,
                BuildId: buildId,
                StateFlags: stateFlags,
                Status: SteamGameStatus.InvalidInstallPath,
                IsInstallDirReparsePoint: false,
                InstallDirReparseTag: 0,
                Diagnostics: entryDiagnostics);
        }

        DirectoryProbeResult probe = _reader.ProbeDirectory(resolvedInstallPath);
        SteamGameStatus status = SteamGameStatus.Valid;
        bool isReparse = probe.ReparseClassification != ReparsePointClassification.None;

        if (!probe.Exists)
        {
            status = SteamGameStatus.MissingInstallDirectory;
            SteamDiagnostic diag = new(
                "STALE_INSTALLATION",
                SteamDiagnosticSeverity.Warning,
                $"Manifest references missing installation directory '{resolvedInstallPath}'.",
                manifestPath);
            entryDiagnostics.Add(diag);
            globalDiagnostics.Add(diag);
        }
        else if (!probe.IsAccessible)
        {
            status = SteamGameStatus.InaccessibleInstallDirectory;
            SteamDiagnostic diag = new(
                "INSTALL_DIR_INACCESSIBLE",
                SteamDiagnosticSeverity.Error,
                $"Installation directory is inaccessible: {probe.ErrorMessage ?? "access denied"}.",
                resolvedInstallPath);
            entryDiagnostics.Add(diag);
            globalDiagnostics.Add(diag);
        }
        else if (isReparse)
        {
            status = SteamGameStatus.ReparsePointInstallDirectory;
            SteamDiagnostic diag = new(
                "INSTALL_DIR_REPARSE_POINT",
                SteamDiagnosticSeverity.Warning,
                $"Installation directory is a reparse point ({probe.ReparseClassification}, tag 0x{probe.ReparseTag:X8}); DepotTithe will not follow it.",
                resolvedInstallPath);
            entryDiagnostics.Add(diag);
            globalDiagnostics.Add(diag);
        }

        // StateFlags bit 4 (0x4) represents StateFullyInstalled in Steam manifests; flag unusual states as info.
        if (stateFlags.HasValue && (stateFlags.Value & 4u) == 0)
        {
            SteamDiagnostic diag = new(
                "STEAM_STATE_NOT_FULLY_INSTALLED",
                SteamDiagnosticSeverity.Info,
                $"Manifest StateFlags={stateFlags.Value} indicates installation/update may be incomplete.",
                manifestPath);
            entryDiagnostics.Add(diag);
            globalDiagnostics.Add(diag);
        }

        return new SteamGameEntry(
            AppId: appId,
            Name: name,
            InstallDirName: installDir,
            ResolvedInstallPath: resolvedInstallPath,
            LibraryPath: libraryPath,
            ManifestPath: manifestPath,
            ManifestInstalledSizeBytes: sizeOnDisk,
            BuildId: buildId,
            StateFlags: stateFlags,
            Status: status,
            IsInstallDirReparsePoint: isReparse,
            InstallDirReparseTag: probe.ReparseTag,
            Diagnostics: entryDiagnostics);
    }

    private static void AddLibraryCandidate(
        Dictionary<string, LibraryCandidate> candidates,
        string normalizedPath,
        string? label,
        string? contentId)
    {
        if (candidates.TryGetValue(normalizedPath, out LibraryCandidate? existing))
        {
            candidates[normalizedPath] = existing with
            {
                Label = existing.Label ?? label,
                ContentId = existing.ContentId ?? contentId,
            };
        }
        else
        {
            candidates[normalizedPath] = new LibraryCandidate(normalizedPath, label, contentId);
        }
    }

    private static string NormalizeCandidateRoot(string rawPath)
    {
        string converted = rawPath.Trim().Replace('/', Path.DirectorySeparatorChar);
        return PathSafety.NormalizePath(converted);
    }

    private static bool TryNormalizeRootedLibraryPath(string rawPath, out string normalized, out string? error)
    {
        normalized = string.Empty;
        error = null;

        string trimmed = rawPath.Trim().Replace('/', Path.DirectorySeparatorChar);
        if (trimmed.Contains('\0'))
        {
            error = "Path contains null character.";
            return false;
        }

        if (!Path.IsPathRooted(trimmed))
        {
            error = "Library path must be rooted.";
            return false;
        }

        try
        {
            normalized = PathSafety.NormalizePath(trimmed);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static uint? TryExtractFilenameAppId(string manifestPath)
    {
        string fileName = Path.GetFileName(manifestPath);
        Match match = ManifestFilenameRegex().Match(fileName);
        if (match.Success &&
            uint.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint appId))
        {
            return appId;
        }

        return null;
    }

    [GeneratedRegex(@"^appmanifest_(\d+)\.acf$", RegexOptions.IgnoreCase)]
    private static partial Regex ManifestFilenameRegex();

    private sealed record LibraryCandidate(string LibraryPath, string? Label, string? ContentId);
}
