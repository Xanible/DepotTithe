using DepotTithe.Core.Safety;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;

namespace DepotTithe.Core.Tests;

public sealed class SteamDiscoveryServiceTests
{
    [Fact]
    public void Discover_MultipleLibrariesModernAndLegacy_HandlesValidStaleDuplicatesMalformedAndUntrustedPaths()
    {
        string steamRoot = PathSafety.NormalizePath(@"C:\FakeSteam");
        string lib2Root = PathSafety.NormalizePath(@"D:\FakeSteamLib");
        string missingLibRoot = PathSafety.NormalizePath(@"E:\MissingLib");
        string inaccessibleLibRoot = PathSafety.NormalizePath(@"F:\LockedLib");

        FakeSteamEnvironmentReader reader = new();
        reader.AddInstallation(steamRoot, @"HKCU\Software\Valve\Steam\SteamPath", exists: true);

        reader.AddDirectory(steamRoot);
        reader.AddDirectory(Path.Combine(steamRoot, "steamapps"));
        reader.AddDirectory(Path.Combine(steamRoot, "steamapps", "common"));
        reader.AddDirectory(Path.Combine(steamRoot, "steamapps", "common", "ValidGame"));
        reader.AddDirectory(Path.Combine(steamRoot, "steamapps", "common", "DupGame"));
        reader.AddDirectory(Path.Combine(steamRoot, "steamapps", "common", "JunctionGame"), reparseClass: ReparsePointClassification.MountPointOrJunction, reparseTag: 0xA0000003u);

        reader.AddDirectory(lib2Root);
        reader.AddDirectory(Path.Combine(lib2Root, "steamapps"));
        reader.AddDirectory(Path.Combine(lib2Root, "steamapps", "common"));
        reader.AddDirectory(Path.Combine(lib2Root, "steamapps", "common", "DupGame"));
        reader.AddDirectory(Path.Combine(lib2Root, "steamapps", "common", "LockedGame"), isAccessible: false, error: "Access denied");

        reader.AddDirectory(inaccessibleLibRoot, isAccessible: false, error: "Access denied");

        // Modern + legacy mixed libraryfolders.vdf
        reader.AddFile(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), """
            "libraryfolders"
            {
                "0"
                {
                    "path" "C:\\FakeSteam"
                    "label" "Primary"
                }
                "1"
                {
                    "path" "D:\\FakeSteamLib"
                    "label" "Secondary"
                }
                "2" "E:\\MissingLib"
                "3"
                {
                    "path" "F:\\LockedLib"
                }
            }
            """);

        // Valid game (no buildid to verify optional field)
        reader.AddManifest(steamRoot, "appmanifest_100.acf", """
            "AppState"
            {
                "appid" "100"
                "name" "Valid Game"
                "installdir" "ValidGame"
                "SizeOnDisk" "1048576"
                "StateFlags" "4"
            }
            """);

        // Duplicate AppID in lib1
        reader.AddManifest(steamRoot, "appmanifest_200.acf", """
            "AppState"
            {
                "appid" "200"
                "name" "Duplicate Game"
                "installdir" "DupGame"
                "SizeOnDisk" "2048"
                "buildid" "9001"
                "StateFlags" "4"
            }
            """);

        // Reparse point install directory
        reader.AddManifest(steamRoot, "appmanifest_300.acf", """
            "AppState"
            {
                "appid" "300"
                "name" "Junction Game"
                "installdir" "JunctionGame"
                "SizeOnDisk" "4096"
                "buildid" "3001"
                "StateFlags" "4"
            }
            """);

        // Malicious traversal installdir in lib2
        reader.AddManifest(lib2Root, "appmanifest_400.acf", """
            "AppState"
            {
                "appid" "400"
                "name" "Traversal Attempt"
                "installdir" "..\\..\\..\\Windows\\System32"
                "SizeOnDisk" "999"
            }
            """);

        // Stale installation (missing common dir) in lib2
        reader.AddManifest(lib2Root, "appmanifest_500.acf", """
            "AppState"
            {
                "appid" "500"
                "name" "Stale Game"
                "installdir" "DoesNotExist"
                "SizeOnDisk" "5000"
            }
            """);

        // Inaccessible install directory in lib2
        reader.AddManifest(lib2Root, "appmanifest_600.acf", """
            "AppState"
            {
                "appid" "600"
                "name" "Locked Game"
                "installdir" "LockedGame"
                "SizeOnDisk" "6000"
            }
            """);

        // Malformed manifest in lib2
        reader.AddManifest(lib2Root, "appmanifest_700.acf", """
            "AppState"
            {
                "appid" "700"
                "name" "Broken
            """);

        // Duplicate AppID in lib2
        reader.AddManifest(lib2Root, "appmanifest_200.acf", """
            "AppState"
            {
                "appid" "200"
                "name" "Duplicate Game"
                "installdir" "DupGame"
                "SizeOnDisk" "2048"
                "buildid" "9002"
                "StateFlags" "4"
            }
            """);

        SteamDiscoveryService service = new(reader);
        SteamDiscoveryReport report = service.Discover();

        Assert.Single(report.Installations);
        Assert.Equal(4, report.Libraries.Count);
        Assert.Contains(report.Libraries, l => l.LibraryPath == missingLibRoot && !l.Exists);
        Assert.Contains(report.Libraries, l => l.LibraryPath == inaccessibleLibRoot && l.Exists && !l.IsAccessible);

        SteamGameEntry validGame = Assert.Single(report.FindByAppId(100));
        Assert.Equal(SteamGameStatus.Valid, validGame.Status);
        Assert.Equal("Valid Game", validGame.Name);
        Assert.Equal(1048576L, validGame.ManifestInstalledSizeBytes);
        Assert.Null(validGame.BuildId);

        IReadOnlyList<SteamGameEntry> duplicates = report.FindByAppId(200);
        Assert.Equal(2, duplicates.Count);
        Assert.All(duplicates, d => Assert.Equal(SteamGameStatus.DuplicateAppId, d.Status));

        SteamGameEntry junctionGame = Assert.Single(report.FindByAppId(300));
        Assert.Equal(SteamGameStatus.ReparsePointInstallDirectory, junctionGame.Status);
        Assert.True(junctionGame.IsInstallDirReparsePoint);
        Assert.Equal(0xA0000003u, junctionGame.InstallDirReparseTag);

        SteamGameEntry traversalGame = Assert.Single(report.FindByAppId(400));
        Assert.Equal(SteamGameStatus.InvalidInstallPath, traversalGame.Status);
        Assert.Null(traversalGame.ResolvedInstallPath);

        SteamGameEntry staleGame = Assert.Single(report.FindByAppId(500));
        Assert.Equal(SteamGameStatus.MissingInstallDirectory, staleGame.Status);

        SteamGameEntry lockedGame = Assert.Single(report.FindByAppId(600));
        Assert.Equal(SteamGameStatus.InaccessibleInstallDirectory, lockedGame.Status);

        SteamGameEntry malformedGame = Assert.Single(report.FindByAppId(700));
        Assert.Equal(SteamGameStatus.MalformedManifest, malformedGame.Status);
    }

    [Fact]
    public void Discover_MissingLibraryFoldersVdf_FallsBackToPrimarySteamApps()
    {
        string steamRoot = PathSafety.NormalizePath(@"C:\SoloSteam");
        FakeSteamEnvironmentReader reader = new();
        reader.AddInstallation(steamRoot, "Test", exists: true);
        reader.AddDirectory(steamRoot);
        reader.AddDirectory(Path.Combine(steamRoot, "steamapps"));
        reader.AddDirectory(Path.Combine(steamRoot, "steamapps", "common"));
        reader.AddDirectory(Path.Combine(steamRoot, "steamapps", "common", "SoloGame"));
        reader.AddManifest(steamRoot, "appmanifest_42.acf", """
            "AppState"
            {
                "appid" "42"
                "name" "Solo Game"
                "installdir" "SoloGame"
                "SizeOnDisk" "12345"
                "buildid" "777"
            }
            """);

        SteamDiscoveryService service = new(reader);
        SteamDiscoveryReport report = service.Discover();

        Assert.Single(report.Libraries);
        SteamGameEntry game = Assert.Single(report.Games);
        Assert.Equal(42u, game.AppId);
        Assert.Equal(SteamGameStatus.Valid, game.Status);
        Assert.Contains(report.Diagnostics, d => d.Code == "LIBRARYFOLDERS_MISSING");
    }

    private sealed class FakeSteamEnvironmentReader : ISteamEnvironmentReader
    {
        private readonly List<SteamInstallationInfo> _installations = [];
        private readonly Dictionary<string, DirectoryProbeResult> _directories = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);

        public void AddInstallation(string root, string source, bool exists) =>
            _installations.Add(new SteamInstallationInfo(root, source, exists));

        public void AddDirectory(
            string path,
            bool isAccessible = true,
            ReparsePointClassification reparseClass = ReparsePointClassification.None,
            uint reparseTag = 0,
            string? error = null) =>
            _directories[PathSafety.NormalizePath(path)] = new DirectoryProbeResult(true, isAccessible, reparseClass, reparseTag, error);

        public void AddFile(string path, string content) =>
            _files[PathSafety.NormalizePath(path)] = content;

        public void AddManifest(string libraryRoot, string fileName, string content) =>
            AddFile(Path.Combine(libraryRoot, "steamapps", fileName), content);

        public IReadOnlyList<SteamInstallationInfo> GetRegisteredSteamInstallations() => _installations;

        public bool FileExists(string path) => _files.ContainsKey(PathSafety.NormalizePath(path));

        public bool DirectoryExists(string path) => _directories.ContainsKey(PathSafety.NormalizePath(path));

        public DirectoryProbeResult ProbeDirectory(string path) =>
            _directories.TryGetValue(PathSafety.NormalizePath(path), out DirectoryProbeResult? probe)
                ? probe
                : new DirectoryProbeResult(false, false, ReparsePointClassification.None, 0, "Not found");

        public bool TryReadAllText(string path, out string content, out string? error)
        {
            if (_files.TryGetValue(PathSafety.NormalizePath(path), out string? found))
            {
                content = found;
                error = null;
                return true;
            }

            content = string.Empty;
            error = "File not found";
            return false;
        }

        public bool TryEnumerateManifestFiles(string steamAppsPath, out IReadOnlyList<string> manifestPaths, out string? error)
        {
            string normalizedDir = PathSafety.NormalizePath(steamAppsPath);
            if (!_directories.TryGetValue(normalizedDir, out DirectoryProbeResult? probe) || !probe.IsAccessible)
            {
                manifestPaths = [];
                error = probe?.ErrorMessage ?? "Directory not accessible";
                return false;
            }

            manifestPaths = _files.Keys
                .Where(f =>
                    string.Equals(Path.GetDirectoryName(f), normalizedDir, StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(f).StartsWith("appmanifest_", StringComparison.OrdinalIgnoreCase) &&
                    f.EndsWith(".acf", StringComparison.OrdinalIgnoreCase))
                .ToList();
            error = null;
            return true;
        }
    }
}
