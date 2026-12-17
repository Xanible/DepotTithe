using DepotTithe.Core.Safety;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;
using DepotTithe.Windows.Storage;
using Microsoft.Win32;

namespace DepotTithe.Windows.Steam;

public sealed class WindowsSteamEnvironmentReader : ISteamEnvironmentReader
{
    private readonly WindowsFileInspector _inspector;

    public WindowsSteamEnvironmentReader(WindowsFileInspector? inspector = null)
    {
        _inspector = inspector ?? new WindowsFileInspector();
    }

    public IReadOnlyList<SteamInstallationInfo> GetRegisteredSteamInstallations()
    {
        List<SteamInstallationInfo> results = [];

        TryReadRegistrySteamPath(
            Registry.CurrentUser,
            @"Software\Valve\Steam",
            "SteamPath",
            @"HKCU\Software\Valve\Steam\SteamPath",
            isExePath: false,
            results);

        TryReadRegistrySteamPath(
            Registry.CurrentUser,
            @"Software\Valve\Steam",
            "SteamExe",
            @"HKCU\Software\Valve\Steam\SteamExe",
            isExePath: true,
            results);

        TryReadRegistrySteamPath(
            Registry.LocalMachine,
            @"SOFTWARE\WOW6432Node\Valve\Steam",
            "InstallPath",
            @"HKLM\SOFTWARE\WOW6432Node\Valve\Steam\InstallPath",
            isExePath: false,
            results);

        TryReadRegistrySteamPath(
            Registry.LocalMachine,
            @"SOFTWARE\Valve\Steam",
            "InstallPath",
            @"HKLM\SOFTWARE\Valve\Steam\InstallPath",
            isExePath: false,
            results);

        return results;
    }

    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public DirectoryProbeResult ProbeDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return new DirectoryProbeResult(false, false, ReparsePointClassification.None, 0, "Directory does not exist.");
        }

        if (!_inspector.TryInspectDirectoryReparsePoint(path, out ReparsePointClassification reparseClass, out uint tag, out string? attrError))
        {
            return new DirectoryProbeResult(true, false, ReparsePointClassification.None, 0, attrError);
        }

        // Verify read-only directory listing access without descending or following reparse points.
        if (reparseClass == ReparsePointClassification.None)
        {
            try
            {
                using IEnumerator<string> enumerator = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
                _ = enumerator.MoveNext();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                return new DirectoryProbeResult(true, false, reparseClass, tag, ex.Message);
            }
        }

        return new DirectoryProbeResult(true, true, reparseClass, tag, null);
    }

    public bool TryReadAllText(string path, out string content, out string? error)
    {
        content = string.Empty;
        error = null;
        try
        {
            FileInfo info = new(path);
            if (info.Length > KeyValuesParser.MaxInputChars)
            {
                error = $"File size ({info.Length} bytes) exceeds parser safety limit ({KeyValuesParser.MaxInputChars} bytes).";
                return false;
            }

            content = File.ReadAllText(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            error = ex.Message;
            return false;
        }
    }

    public bool TryEnumerateManifestFiles(string steamAppsPath, out IReadOnlyList<string> manifestPaths, out string? error)
    {
        manifestPaths = [];
        error = null;
        try
        {
            string[] files = Directory.GetFiles(steamAppsPath, "appmanifest_*.acf", SearchOption.TopDirectoryOnly);
            manifestPaths = files;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void TryReadRegistrySteamPath(
        RegistryKey hive,
        string subKeyPath,
        string valueName,
        string sourceLabel,
        bool isExePath,
        List<SteamInstallationInfo> results)
    {
        try
        {
            using RegistryKey? key = hive.OpenSubKey(subKeyPath, writable: false);
            if (key?.GetValue(valueName) is not string raw || string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            string converted = raw.Trim().Replace('/', Path.DirectorySeparatorChar);
            string? root = isExePath ? Path.GetDirectoryName(converted) : converted;
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            string normalized = PathSafety.NormalizePath(root);
            results.Add(new SteamInstallationInfo(normalized, sourceLabel, Directory.Exists(normalized)));
        }
        catch (Exception)
        {
            // Registry key missing or inaccessible; ignore gracefully.
        }
    }
}
