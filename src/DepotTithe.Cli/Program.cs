using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;
using DepotTithe.Windows.Compression;
using DepotTithe.Windows.Steam;
using DepotTithe.Windows.Storage;
using DepotTithe.Windows.Validation;

namespace DepotTithe.Cli;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        string command = args[0].ToLowerInvariant();
        string[] rest = args[1..];
        bool jsonOutput = HasFlag(rest, "--json");

        try
        {
            return command switch
            {
                "doctor" => RunDoctor(jsonOutput),
                "scan" => RunScan(rest, jsonOutput),
                "info" => RunInfo(rest, jsonOutput),
                "self-test" => await RunSelfTestAsync(rest, jsonOutput).ConfigureAwait(false),
                _ => UnknownCommand(command),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int RunDoctor(bool jsonOutput)
    {
        WindowsFileInspector inspector = new();
        CompactExeBackend backend = new(inspector);
        WindowsSteamEnvironmentReader steamReader = new(inspector);
        SteamDiscoveryService steamService = new(steamReader);

        bool wofAvailable = inspector.IsWofApiAvailable(out string wofDetail);
        bool compactAvailable = backend.IsCompactExecutableAvailable();
        bool isElevated = IsCurrentProcessElevated();

        List<VolumeStorageInfo> volumes = [];
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
            {
                continue;
            }

            if (!drive.IsReady)
            {
                continue;
            }

            VolumeStorageInfo? info = inspector.InspectVolume(drive.RootDirectory.FullName);
            if (info is not null)
            {
                volumes.Add(info);
            }
        }

        SteamDiscoveryReport steamReport = steamService.Discover();

        var report = new
        {
            OperatingSystem = RuntimeInformation.OSDescription,
            OsArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            DotNetRuntime = RuntimeInformation.FrameworkDescription,
            IsElevated = isElevated,
            CompactExecutablePath = backend.CompactExecutablePath,
            CompactExecutableAvailable = compactAvailable,
            WofApiAvailable = wofAvailable,
            WofApiDetail = wofDetail,
            Volumes = volumes,
            SteamInstallationsFound = steamReport.Installations.Count,
            SteamLibrariesFound = steamReport.Libraries.Count,
            SteamGamesDiscovered = steamReport.Games.Count,
            SteamInstallations = steamReport.Installations,
            Ready = compactAvailable && wofAvailable && volumes.Any(v => v.IsNtfs && v.SupportsFileCompression),
        };

        if (jsonOutput)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
            return report.Ready ? 0 : 1;
        }

        Console.WriteLine("DepotTithe Doctor (Read-Only Environment Check)");
        Console.WriteLine("===============================================");
        Console.WriteLine($"OS:                 {report.OperatingSystem} ({report.OsArchitecture})");
        Console.WriteLine($".NET Runtime:       {report.DotNetRuntime} ({report.ProcessArchitecture})");
        Console.WriteLine($"Process Elevation:  {(isElevated ? "Elevated (Administrator)" : "Standard User (Non-Elevated)")}");
        Console.WriteLine($"compact.exe:        {(compactAvailable ? "OK" : "MISSING")} ({backend.CompactExecutablePath})");
        Console.WriteLine($"WOF API:            {(wofAvailable ? "OK" : "UNAVAILABLE")} ({wofDetail})");
        Console.WriteLine();
        Console.WriteLine("Local Volumes:");
        foreach (VolumeStorageInfo vol in volumes)
        {
            Console.WriteLine(
                $"  {vol.RootPath,-5} {vol.FileSystemName,-6} Cluster={vol.ClusterSizeBytes,5}B  " +
                $"Compression={(vol.SupportsFileCompression ? "Yes" : "No "),-3}  " +
                $"Free={FormatBytes(vol.FreeBytes)} / {FormatBytes(vol.TotalBytes)}");
        }

        Console.WriteLine();
        Console.WriteLine($"Steam Discovery:    {steamReport.Installations.Count} root(s), {steamReport.Libraries.Count} library(ies), {steamReport.Games.Count} manifest(s)");
        foreach (SteamInstallationInfo inst in steamReport.Installations)
        {
            Console.WriteLine($"  - [{inst.Source}] {inst.RootPath} (Exists={inst.Exists})");
        }

        Console.WriteLine();
        Console.WriteLine($"Overall Status:     {(report.Ready ? "READY" : "NOT READY")}");
        return report.Ready ? 0 : 1;
    }

    private static int RunScan(string[] args, bool jsonOutput)
    {
        string? steamRoot = GetOptionValue(args, "--steam-root");

        WindowsFileInspector inspector = new();
        WindowsSteamEnvironmentReader steamReader = new(inspector);
        SteamDiscoveryService steamService = new(steamReader);

        SteamDiscoveryReport report = steamService.Discover(steamRoot);

        if (jsonOutput)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
            return 0;
        }

        Console.WriteLine("DepotTithe Steam Scan (Strictly Read-Only)");
        Console.WriteLine("==========================================");

        Console.WriteLine($"Installations ({report.Installations.Count}):");
        foreach (SteamInstallationInfo inst in report.Installations)
        {
            Console.WriteLine($"  - {inst.RootPath}  [{inst.Source}]  Exists={inst.Exists}");
        }

        Console.WriteLine();
        Console.WriteLine($"Libraries ({report.Libraries.Count}):");
        foreach (SteamLibraryInfo lib in report.Libraries)
        {
            string status = !lib.Exists ? "MISSING" : !lib.IsAccessible ? "INACCESSIBLE" : "OK";
            Console.WriteLine($"  - {lib.LibraryPath}  [{status}]  Manifests={lib.ManifestCount}");
        }

        Console.WriteLine();
        Console.WriteLine($"Discovered Games ({report.Games.Count}):");
        if (report.Games.Count > 0)
        {
            Console.WriteLine($"  {"AppID",-10} {"Status",-24} {"Manifest Size",14} {"BuildID",-12} Name");
            Console.WriteLine($"  {new string('-', 10)} {new string('-', 24)} {new string('-', 14)} {new string('-', 12)} {new string('-', 32)}");
            foreach (SteamGameEntry game in report.Games)
            {
                string sizeStr = game.ManifestInstalledSizeBytes.HasValue
                    ? FormatBytes(game.ManifestInstalledSizeBytes.Value)
                    : "n/a";
                Console.WriteLine(
                    $"  {game.AppId,-10} {game.Status,-24} {sizeStr,14} {game.BuildId ?? "n/a",-12} {game.Name}");
            }
        }

        if (report.Diagnostics.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"Diagnostics ({report.Diagnostics.Count}):");
            foreach (SteamDiagnostic diag in report.Diagnostics)
            {
                Console.WriteLine($"  [{diag.Severity}] {diag.Code}: {diag.Message}");
            }
        }

        return 0;
    }

    private static int RunInfo(string[] args, bool jsonOutput)
    {
        string? appIdRaw = args.FirstOrDefault(a => !a.StartsWith('-'));
        if (string.IsNullOrWhiteSpace(appIdRaw) ||
            !uint.TryParse(appIdRaw, NumberStyles.None, CultureInfo.InvariantCulture, out uint appId))
        {
            Console.Error.WriteLine("Usage: depottithe info <appid> [--steam-root <path>] [--no-storage-scan] [--json]");
            return 2;
        }

        string? steamRoot = GetOptionValue(args, "--steam-root");
        bool skipStorageScan = HasFlag(args, "--no-storage-scan");

        WindowsFileInspector inspector = new();
        WindowsSteamEnvironmentReader steamReader = new(inspector);
        SteamDiscoveryService steamService = new(steamReader);

        SteamDiscoveryReport report = steamService.Discover(steamRoot);
        IReadOnlyList<SteamGameEntry> matches = report.FindByAppId(appId);

        if (matches.Count == 0)
        {
            if (jsonOutput)
            {
                Console.WriteLine(JsonSerializer.Serialize(new { Found = false, AppId = appId }, JsonOptions));
            }
            else
            {
                Console.Error.WriteLine($"AppID {appId} was not found in any discovered Steam library.");
            }

            return 1;
        }

        List<(SteamGameEntry Game, DirectoryInspectionSummary? Storage)> detailedMatches = [];
        foreach (SteamGameEntry game in matches)
        {
            DirectoryInspectionSummary? storage = null;
            if (!skipStorageScan &&
                game.Status is SteamGameStatus.Valid or SteamGameStatus.DuplicateAppId &&
                !string.IsNullOrWhiteSpace(game.ResolvedInstallPath) &&
                !game.IsInstallDirReparsePoint)
            {
                storage = inspector.InspectDirectory(game.ResolvedInstallPath);
            }

            detailedMatches.Add((game, storage));
        }

        if (jsonOutput)
        {
            var jsonMatches = detailedMatches.Select(m => new
            {
                m.Game,
                StorageSummary = m.Storage is null
                    ? null
                    : new
                    {
                        m.Storage.RootPath,
                        m.Storage.Volume,
                        m.Storage.TotalEligibleFiles,
                        m.Storage.TotalLogicalSizeBytes,
                        m.Storage.TotalCompressedSizeBytes,
                        m.Storage.TotalDataStreamAllocationBytes,
                        m.Storage.TotalStreamAllocationBytes,
                        m.Storage.WofCompressedFileCount,
                        m.Storage.NtfsClassicCompressedFileCount,
                        m.Storage.UncompressedFileCount,
                        m.Storage.SkippedReparsePointCount,
                        m.Storage.SkippedHardLinkCount,
                        m.Storage.SkippedAccessDeniedCount,
                        m.Storage.SkippedOtherCount,
                    },
            });

            Console.WriteLine(JsonSerializer.Serialize(new { Found = true, AppId = appId, Matches = jsonMatches }, JsonOptions));
            return 0;
        }

        Console.WriteLine($"DepotTithe Game Info — AppID {appId} (Strictly Read-Only)");
        Console.WriteLine("=======================================================");

        foreach ((SteamGameEntry game, DirectoryInspectionSummary? storage) in detailedMatches)
        {
            Console.WriteLine($"Name:                {game.Name}");
            Console.WriteLine($"AppID:               {game.AppId}");
            Console.WriteLine($"Status:              {game.Status}");
            Console.WriteLine($"Library Path:        {game.LibraryPath}");
            Console.WriteLine($"Manifest Path:       {game.ManifestPath}");
            Console.WriteLine($"InstallDir Field:    {game.InstallDirName}");
            Console.WriteLine($"Resolved Path:       {game.ResolvedInstallPath ?? "<rejected>"}");
            Console.WriteLine($"Manifest SizeOnDisk: {(game.ManifestInstalledSizeBytes.HasValue ? FormatBytes(game.ManifestInstalledSizeBytes.Value) : "n/a")}");
            Console.WriteLine($"Build ID:            {game.BuildId ?? "n/a"}");
            Console.WriteLine($"StateFlags:          {(game.StateFlags.HasValue ? game.StateFlags.Value.ToString(CultureInfo.InvariantCulture) : "n/a")}");
            Console.WriteLine($"Reparse Point:       {(game.IsInstallDirReparsePoint ? $"Yes (0x{game.InstallDirReparseTag:X8})" : "No")}");

            if (storage is not null)
            {
                Console.WriteLine();
                Console.WriteLine("Read-Only Storage Inspection:");
                Console.WriteLine($"  Volume:                   {storage.Volume?.RootPath ?? "?"} ({storage.Volume?.FileSystemName ?? "?"}, Cluster={storage.Volume?.ClusterSizeBytes ?? 0}B)");
                Console.WriteLine($"  Eligible Regular Files:   {storage.TotalEligibleFiles:N0}");
                Console.WriteLine($"  Logical Size:             {FormatBytes(storage.TotalLogicalSizeBytes)} ({storage.TotalLogicalSizeBytes:N0} B)");
                Console.WriteLine($"  Compressed Size (API):    {FormatBytes(storage.TotalCompressedSizeBytes)} ({storage.TotalCompressedSizeBytes:N0} B)");
                Console.WriteLine($"  $DATA Stream Allocation:  {FormatBytes(storage.TotalDataStreamAllocationBytes)} ({storage.TotalDataStreamAllocationBytes:N0} B)");
                Console.WriteLine($"  All Streams Allocation:   {FormatBytes(storage.TotalStreamAllocationBytes)} ({storage.TotalStreamAllocationBytes:N0} B)");
                Console.WriteLine($"  WOF Compressed Files:     {storage.WofCompressedFileCount:N0}");
                Console.WriteLine($"  NTFS Classic Compressed:  {storage.NtfsClassicCompressedFileCount:N0}");
                Console.WriteLine($"  Uncompressed Files:       {storage.UncompressedFileCount:N0}");
                Console.WriteLine($"  Skipped Entries:          {storage.SkippedEntries.Count:N0} (Reparse={storage.SkippedReparsePointCount}, Hardlinks={storage.SkippedHardLinkCount}, AccessDenied={storage.SkippedAccessDeniedCount}, Other={storage.SkippedOtherCount})");
            }

            if (game.Diagnostics.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine("Diagnostics:");
                foreach (SteamDiagnostic diag in game.Diagnostics)
                {
                    Console.WriteLine($"  [{diag.Severity}] {diag.Code}: {diag.Message}");
                }
            }

            Console.WriteLine();
        }

        return 0;
    }

    private static async Task<int> RunSelfTestAsync(string[] args, bool jsonOutput)
    {
        string? workDir = GetOptionValue(args, "--work-dir");
        bool keepArtifacts = HasFlag(args, "--keep-artifacts");

        WindowsFileInspector inspector = new();
        WindowsSteamEnvironmentReader steamReader = new(inspector);
        SteamDiscoveryService steamService = new(steamReader);

        // Protect all discovered Steam roots & libraries so self-test can NEVER overlap them.
        SteamDiscoveryReport steamReport = steamService.Discover();
        List<string> protectedRoots =
        [
            .. steamReport.Installations.Select(i => i.RootPath),
            .. steamReport.Libraries.Select(l => l.LibraryPath),
        ];

        CompressionValidationRunner runner = new(inspector, new CompactExeBackend(inspector));
        SelfTestReport report = await runner.RunSelfTestAsync(workDir, keepArtifacts, protectedRoots).ConfigureAwait(false);

        if (jsonOutput)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
            return report.OverallPassed ? 0 : 1;
        }

        Console.WriteLine("DepotTithe DT-001 Self-Test (Disposable NTFS Corpus)");
        Console.WriteLine("====================================================");
        Console.WriteLine($"Workspace:          {report.WorkspaceRoot} (Retained={report.ArtifactsRetained})");
        Console.WriteLine($"Volume:             {report.Volume?.RootPath} ({report.Volume?.FileSystemName}, Cluster={report.Volume?.ClusterSizeBytes}B)");
        Console.WriteLine($"Fixtures:           Junction={report.JunctionCreated}, FileSymlink={report.FileSymlinkCreated}, HardLink={report.HardLinkCreated}, DenyWriteACL={report.RestrictedAclApplied}");
        if (!string.IsNullOrWhiteSpace(report.FileSymlinkNote))
        {
            Console.WriteLine($"Symlink Note:       {report.FileSymlinkNote}");
        }

        Console.WriteLine();
        Console.WriteLine("Per-File Verification:");
        Console.WriteLine($"  {"Relative Path",-48} {"Logical",9} {"CompAPI",9} {"AllStrm",9} {"AfterComp",-16} {"SHA256",-6} {"CompMs",6} {"RestMs",6}");
        Console.WriteLine($"  {new string('-', 48)} {new string('-', 9)} {new string('-', 9)} {new string('-', 9)} {new string('-', 16)} {new string('-', 6)} {new string('-', 6)} {new string('-', 6)}");

        foreach (FileVerificationRecord rec in report.FileVerifications)
        {
            string stateStr = rec.AfterCompressBacking == CompressionBackingKind.WofFileProvider
                ? $"WOF/{rec.AfterCompressAlgorithm}"
                : rec.AfterCompressBacking.ToString();
            string hashStr = rec.CompressHashMatches && rec.RestoreHashMatches ? "MATCH" : "FAIL!";
            string compApiStr = rec.AfterCompressBytes.HasValue ? FormatBytes(rec.AfterCompressBytes.Value) : "n/a";
            string allocStr = rec.AfterCompressTotalStreamAllocBytes.HasValue ? FormatBytes(rec.AfterCompressTotalStreamAllocBytes.Value) : "n/a";

            Console.WriteLine(
                $"  {Truncate(rec.RelativePath, 48),-48} {FormatBytes(rec.LogicalSizeBytes),9} {compApiStr,9} {allocStr,9} {stateStr,-16} {hashStr,-6} {rec.CompressDuration.TotalMilliseconds,6:F0} {rec.RestoreDuration.TotalMilliseconds,6:F0}");
        }

        Console.WriteLine();
        Console.WriteLine($"Skipped Entries ({report.BaselineInspection.SkippedEntries.Count}):");
        foreach (SkippedEntry skip in report.BaselineInspection.SkippedEntries)
        {
            Console.WriteLine($"  - [{skip.Reason}] {skip.RelativePath} (Tag=0x{skip.ReparseTag:X8}, Links={skip.HardLinkCount}): {skip.Detail}");
        }

        Console.WriteLine();
        Console.WriteLine("Batch Pass Summary:");
        Console.WriteLine($"  Compress Pass 1 (/EXE:LZX):        OK={report.CompressPass1.SucceededCount}, Fail={report.CompressPass1.FailedCount}, Skip={report.CompressPass1.SkippedCount}, Duration={report.CompressPass1.TotalDuration.TotalMilliseconds:F0}ms");
        Console.WriteLine($"  Repeat Compress (no /F):           OK={report.RepeatCompressNoForce.SucceededCount}, Fail={report.RepeatCompressNoForce.FailedCount}, Duration={report.RepeatCompressNoForce.TotalDuration.TotalMilliseconds:F0}ms");
        Console.WriteLine($"  Repeat Compress (/F):              OK={report.RepeatCompressForce.SucceededCount}, Fail={report.RepeatCompressForce.FailedCount}, Duration={report.RepeatCompressForce.TotalDuration.TotalMilliseconds:F0}ms");
        Console.WriteLine($"  Restore Pass 1 (/U /EXE):          OK={report.RestorePass1.SucceededCount}, Fail={report.RestorePass1.FailedCount}, Duration={report.RestorePass1.TotalDuration.TotalMilliseconds:F0}ms");
        Console.WriteLine($"  Repeat Restore (/U /EXE):          OK={report.RepeatRestore.SucceededCount}, Fail={report.RepeatRestore.FailedCount}, Duration={report.RepeatRestore.TotalDuration.TotalMilliseconds:F0}ms");

        Console.WriteLine();
        Console.WriteLine("Safety & Integrity Checks:");
        Console.WriteLine($"  All Readable SHA-256 Verified:     {report.AllReadableHashesVerified}");
        Console.WriteLine($"  Junction Sentinel Untouched:       {report.JunctionExternalSentinelUntouched}");
        Console.WriteLine($"  Symlink Sentinel Untouched:        {report.SymlinkExternalSentinelUntouched}");
        Console.WriteLine($"  Hardlinks Skipped & Untouched:     {report.HardLinksUntouched}");
        Console.WriteLine($"  Restricted File Failed Safely:     {report.RestrictedFileFailedSafely}");

        if (report.Failures.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("Failures:");
            foreach (string failure in report.Failures)
            {
                Console.WriteLine($"  - {failure}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"OVERALL SELF-TEST RESULT: {(report.OverallPassed ? "PASSED" : "FAILED")}");
        return report.OverallPassed ? 0 : 1;
    }

    private static bool IsCurrentProcessElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        WindowsPrincipal principal = new(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    private static string? GetOptionValue(string[] args, string optionName)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], optionName, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Unknown command: '{command}'.");
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("DepotTithe CLI — Native NTFS/WOF Validation & Read-Only Steam Discovery");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        Console.WriteLine("  depottithe doctor [--json]");
        Console.WriteLine("  depottithe scan [--steam-root <path>] [--json]");
        Console.WriteLine("  depottithe info <appid> [--steam-root <path>] [--no-storage-scan] [--json]");
        Console.WriteLine("  depottithe self-test [--work-dir <disposable-dir>] [--keep-artifacts] [--json]");
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        int idx = 0;
        while (value >= 1024.0 && idx < units.Length - 1)
        {
            value /= 1024.0;
            idx++;
        }

        return idx == 0
            ? $"{bytes} B"
            : $"{value:F1} {units[idx]}";
    }

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : "..." + text[^(maxLength - 3)..];
}
