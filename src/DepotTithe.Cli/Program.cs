using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using DepotTithe.Core.Compression;
using DepotTithe.Core.Operations;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;
using DepotTithe.Windows.Compression;
using DepotTithe.Windows.Safety;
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

        using CancellationTokenSource cts = new();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            return command switch
            {
                "doctor" => RunDoctor(jsonOutput),
                "scan" => RunScan(rest, jsonOutput),
                "info" => RunInfo(rest, jsonOutput),
                "plan" => RunPlan(rest, jsonOutput, cts.Token),
                "compress" => await RunMutatingOperationAsync(rest, CompactOperationKind.Compress, jsonOutput, cts.Token).ConfigureAwait(false),
                "restore" => await RunMutatingOperationAsync(rest, CompactOperationKind.Decompress, jsonOutput, cts.Token).ConfigureAwait(false),
                "history" => await RunHistoryAsync(rest, jsonOutput, cts.Token).ConfigureAwait(false),
                "self-test" => await RunSelfTestAsync(rest, jsonOutput, cts.Token).ConfigureAwait(false),
                "benchmark" => await RunBenchmarkAsync(rest, jsonOutput, cts.Token).ConfigureAwait(false),
                _ => UnknownCommand(command),
            };
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Operation cancelled by user.");
            return 130;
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
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady)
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
            DefaultAuditLogPath = AuditLogStore.GetDefaultAuditLogPath(),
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
        Console.WriteLine($"Local Audit Log:    {report.DefaultAuditLogPath}");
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
        if (!TryParsePositionalAppId(args, out uint appId))
        {
            Console.Error.WriteLine("Usage: depottithe info <appid> [--steam-root <path>] [--no-storage-scan] [--json]");
            return 2;
        }

        string? steamRoot = GetOptionValue(args, "--steam-root");
        bool skipStorageScan = HasFlag(args, "--no-storage-scan");
        bool skipEstimate = HasFlag(args, "--no-estimate");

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

        List<(SteamGameEntry Game, DirectoryInspectionSummary? Storage, CompressibilityEstimate? Estimate)> detailedMatches = [];
        foreach (SteamGameEntry game in matches)
        {
            DirectoryInspectionSummary? storage = null;
            CompressibilityEstimate? estimate = null;
            if (!skipStorageScan &&
                game.Status is SteamGameStatus.Valid or SteamGameStatus.DuplicateAppId &&
                !string.IsNullOrWhiteSpace(game.ResolvedInstallPath) &&
                !game.IsInstallDirReparsePoint)
            {
                storage = inspector.InspectDirectory(game.ResolvedInstallPath);
                if (!skipEstimate)
                {
                    estimate = CompressibilityEstimator.Estimate(storage.Files);
                }
            }

            detailedMatches.Add((game, storage, estimate));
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
                CompressibilityEstimate = m.Estimate,
            });

            Console.WriteLine(JsonSerializer.Serialize(new { Found = true, AppId = appId, Matches = jsonMatches }, JsonOptions));
            return 0;
        }

        Console.WriteLine($"DepotTithe Game Info — AppID {appId} (Strictly Read-Only)");
        Console.WriteLine("=======================================================");

        foreach ((SteamGameEntry game, DirectoryInspectionSummary? storage, CompressibilityEstimate? estimate) in detailedMatches)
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

                if (estimate is not null)
                {
                    Console.WriteLine();
                    Console.WriteLine("Offline Compressibility Estimate (Local Chunk Sample):");
                    Console.WriteLine($"  Verdict:                  {estimate.Verdict} — {estimate.Summary}");
                    Console.WriteLine($"  Est. Reclaimable (LZX):   ~{FormatBytes(estimate.EstimatedReclaimableBytes)} (~{estimate.EstimatedSavingsPercent:F1}% of uncompressed bytes)");
                    Console.WriteLine($"  Sample Coverage:          {FormatBytes(estimate.SampledBytesRead)} read across {estimate.SampledFileCount} file(s) covering {estimate.CoveragePercent:F1}% of uncompressed bytes in {estimate.Duration.TotalMilliseconds:F0} ms");
                }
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

    private static int RunPlan(string[] args, bool jsonOutput, CancellationToken cancellationToken)
    {
        if (!TryParsePositionalAppId(args, out uint appId))
        {
            Console.Error.WriteLine("Usage: depottithe plan <appid> [--operation compress|restore] [--algorithm LZX|XPRESS4K|XPRESS8K|XPRESS16K] [--backend wof|compact] [--force] [--skip-incompressible-ext] [--library <path>] [--steam-root <path>] [--json]");
            return 2;
        }

        string? opRaw = GetOptionValue(args, "--operation");
        CompactOperationKind operation = string.Equals(opRaw, "restore", StringComparison.OrdinalIgnoreCase) ||
                                         string.Equals(opRaw, "decompress", StringComparison.OrdinalIgnoreCase)
            ? CompactOperationKind.Decompress
            : CompactOperationKind.Compress;

        GameOperationOptions options = ParseOperationOptions(args, operation);
        GameCompressionCoordinator coordinator = CreateCoordinator(auditLogPath: null);
        GameOperationPlan plan = coordinator.CreatePlan(appId, options, cancellationToken);
        CompressibilityEstimate? estimate = !HasFlag(args, "--no-estimate") &&
                                            operation == CompactOperationKind.Compress &&
                                            plan.PlannedFiles.Count > 0
            ? CompressibilityEstimator.Estimate(plan.PlannedFiles, cancellationToken)
            : null;

        if (jsonOutput)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { Plan = SerializePlanSummary(plan), CompressibilityEstimate = estimate }, JsonOptions));
            return plan.CanProceed ? 0 : 1;
        }

        PrintPlan(plan, estimate);
        return plan.CanProceed ? 0 : 1;
    }

    private static async Task<int> RunMutatingOperationAsync(
        string[] args,
        CompactOperationKind operation,
        bool jsonOutput,
        CancellationToken cancellationToken)
    {
        string verb = operation == CompactOperationKind.Compress ? "compress" : "restore";
        if (!TryParsePositionalAppId(args, out uint appId))
        {
            Console.Error.WriteLine($"Usage: depottithe {verb} <appid> --confirm [--algorithm LZX|XPRESS4K|XPRESS8K|XPRESS16K] [--backend wof|compact] [--force] [--skip-incompressible-ext] [--concurrency <n>] [--library <path>] [--steam-root <path>] [--audit-log <path>] [--json]");
            return 2;
        }

        bool confirmed = HasFlag(args, "--confirm");
        string? auditLogPath = GetOptionValue(args, "--audit-log");
        GameOperationOptions options = ParseOperationOptions(args, operation);
        GameCompressionCoordinator coordinator = CreateCoordinator(auditLogPath);

        IProgress<CompressionProgressUpdate>? progress = null;
        if (!jsonOutput)
        {
            int lastPercent = -1;
            progress = new Progress<CompressionProgressUpdate>(update =>
            {
                if (update.TotalFiles <= 0)
                {
                    return;
                }

                int pct = (int)(update.CompletedFiles * 100L / update.TotalFiles);
                if (pct != lastPercent && (pct % 10 == 0 || update.CompletedFiles == update.TotalFiles))
                {
                    lastPercent = pct;
                    Console.WriteLine($"  Progress: {update.CompletedFiles:N0}/{update.TotalFiles:N0} ({pct}%) — {Truncate(update.CurrentRelativePath, 56)}");
                }
            });
        }

        GameOperationResult result = await coordinator.ExecuteAsync(
            appId,
            options,
            explicitOperatorConfirmed: confirmed,
            progress: progress,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (jsonOutput)
        {
            var payload = new
            {
                result.OperationId,
                result.StartedUtc,
                result.CompletedUtc,
                DurationMs = (long)result.Duration.TotalMilliseconds,
                result.Executed,
                result.BlockedReason,
                Plan = SerializePlanSummary(result.Plan),
                BatchSummary = result.BatchResult is null
                    ? null
                    : new
                    {
                        result.BatchResult.SucceededCount,
                        result.BatchResult.FailedCount,
                        result.BatchResult.SkippedCount,
                        TotalDurationMs = (long)result.BatchResult.TotalDuration.TotalMilliseconds,
                        ErrorSamples = result.BatchResult.FileResults
                            .Where(r => !r.Succeeded)
                            .Take(10)
                            .Select(r => new { r.RelativePath, r.ExitCode, r.ErrorMessage }),
                    },
                result.AfterLogicalBytes,
                result.AfterCompressedBytes,
                result.AfterAllocationBytes,
                result.BytesSavedCompressedApi,
                result.BytesSavedAllocation,
                result.AuditLogPath,
            };

            Console.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
            return result.Executed && (result.BatchResult?.FailedCount ?? 0) == 0 ? 0 : 1;
        }

        if (!result.Executed)
        {
            PrintPlan(result.Plan);
            Console.WriteLine();
            Console.Error.WriteLine($"EXECUTION REFUSED: {result.BlockedReason}");
            if (!confirmed && result.Plan.CanProceed)
            {
                Console.WriteLine($"To execute this plan, re-run with --confirm: depottithe {verb} {appId} --confirm");
            }

            return 1;
        }

        Console.WriteLine();
        Console.WriteLine($"DepotTithe {operation} Completed — {result.Plan.Game?.Name} (AppID {appId})");
        Console.WriteLine("=====================================================================");
        Console.WriteLine($"Operation ID:           {result.OperationId}");
        Console.WriteLine($"Backend / Algorithm:    {result.Plan.Backend} / {result.Plan.Algorithm} (Force={result.Plan.Force})");
        Console.WriteLine($"Duration:               {result.Duration.TotalSeconds:F2} s");
        Console.WriteLine($"Files Processed:        OK={result.BatchResult?.SucceededCount ?? 0:N0}, Failed={result.BatchResult?.FailedCount ?? 0:N0}, Skipped(Safety)={result.Plan.SkippedBySafetyCount:N0}, Excluded(Ext)={result.Plan.ExcludedByExtensionCount:N0}");
        Console.WriteLine($"Logical Size:           {FormatBytes(result.AfterLogicalBytes)} ({result.AfterLogicalBytes:N0} B)");
        Console.WriteLine($"Compressed Size (API):  {FormatBytes(result.Plan.CurrentCompressedBytes)} -> {FormatBytes(result.AfterCompressedBytes)} (Delta: {FormatSignedBytes(-result.BytesSavedCompressedApi)})");
        Console.WriteLine($"Stream Allocation:      {FormatBytes(result.Plan.CurrentAllocationBytes)} -> {FormatBytes(result.AfterAllocationBytes)} (Delta: {FormatSignedBytes(-result.BytesSavedAllocation)})");
        Console.WriteLine($"Audit Log:              {result.AuditLogPath}");

        if (result.BatchResult is not null && result.BatchResult.FailedCount > 0)
        {
            Console.WriteLine();
            Console.WriteLine("Sample Failures (up to 10):");
            foreach (CompactFileResult fail in result.BatchResult.FileResults.Where(r => !r.Succeeded).Take(10))
            {
                Console.WriteLine($"  - {fail.RelativePath}: {fail.ErrorMessage}");
            }
        }

        return (result.BatchResult?.FailedCount ?? 0) == 0 ? 0 : 1;
    }

    private static async Task<int> RunHistoryAsync(string[] args, bool jsonOutput, CancellationToken cancellationToken)
    {
        string? auditLogPath = GetOptionValue(args, "--audit-log");
        string? appIdRaw = GetOptionValue(args, "--appid");
        string? limitRaw = GetOptionValue(args, "--limit");

        uint? filterAppId = uint.TryParse(appIdRaw, NumberStyles.None, CultureInfo.InvariantCulture, out uint parsedAppId)
            ? parsedAppId
            : null;
        int limit = int.TryParse(limitRaw, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedLimit) && parsedLimit > 0
            ? parsedLimit
            : 25;

        AuditLogStore store = new(auditLogPath);
        IReadOnlyList<AuditLogRecord> records = await store.ReadRecentAsync(limit, filterAppId, cancellationToken).ConfigureAwait(false);

        if (jsonOutput)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { store.LogFilePath, Count = records.Count, Records = records }, JsonOptions));
            return 0;
        }

        Console.WriteLine($"DepotTithe Local Audit History ({store.LogFilePath})");
        Console.WriteLine("=====================================================================");
        if (records.Count == 0)
        {
            Console.WriteLine("No audit records found.");
            return 0;
        }

        Console.WriteLine($"  {"Timestamp (UTC)",-20} {"Op",-10} {"AppID",-9} {"Backend",-10} {"OK/Fail",-9} {"Before -> After",24}  Game");
        Console.WriteLine($"  {new string('-', 20)} {new string('-', 10)} {new string('-', 9)} {new string('-', 10)} {new string('-', 9)} {new string('-', 24)}  {new string('-', 24)}");

        foreach (AuditLogRecord rec in records)
        {
            string beforeAfter = $"{FormatBytes(rec.CompressedBytesBefore)} -> {FormatBytes(rec.CompressedBytesAfter)}";
            Console.WriteLine(
                $"  {rec.TimestampUtc:yyyy-MM-dd HH:mm:ss}Z {rec.Operation,-10} {rec.AppId,-9} {rec.Backend,-10} {rec.SucceededFiles}/{rec.FailedFiles,-6} {beforeAfter,24}  {rec.GameName}");
        }

        return 0;
    }

    private static async Task<int> RunSelfTestAsync(string[] args, bool jsonOutput, CancellationToken cancellationToken)
    {
        string? workDir = GetOptionValue(args, "--work-dir");
        bool keepArtifacts = HasFlag(args, "--keep-artifacts");

        WindowsFileInspector inspector = new();
        WindowsSteamEnvironmentReader steamReader = new(inspector);
        SteamDiscoveryService steamService = new(steamReader);

        SteamDiscoveryReport steamReport = steamService.Discover();
        List<string> protectedRoots =
        [
            .. steamReport.Installations.Select(i => i.RootPath),
            .. steamReport.Libraries.Select(l => l.LibraryPath),
        ];

        CompressionValidationRunner runner = new(inspector, new CompactExeBackend(inspector));
        SelfTestReport report = await runner.RunSelfTestAsync(workDir, keepArtifacts, protectedRoots, cancellationToken).ConfigureAwait(false);

        if (jsonOutput)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
            return report.OverallPassed ? 0 : 1;
        }

        Console.WriteLine("DepotTithe DT-001 Self-Test (Disposable NTFS Corpus)");
        Console.WriteLine("====================================================");
        Console.WriteLine($"Workspace:          {report.WorkspaceRoot} (Retained={report.ArtifactsRetained})");
        Console.WriteLine($"Process Elevation:  {(report.IsElevatedProcess ? "Elevated (Administrator)" : "Standard User (Non-Elevated)")}");
        Console.WriteLine($"Volume:             {report.Volume?.RootPath} ({report.Volume?.FileSystemName}, Cluster={report.Volume?.ClusterSizeBytes}B)");
        Console.WriteLine($"Fixtures:           Junction={report.JunctionCreated}, DirSymlink={report.DirectorySymlinkCreated}, FileSymlink={report.FileSymlinkCreated}, HardLink={report.HardLinkCreated}, DenyWriteACL={report.RestrictedAclApplied}");
        if (!string.IsNullOrWhiteSpace(report.SymlinkNote))
        {
            Console.WriteLine($"Symlink Note:       {report.SymlinkNote}");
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
        Console.WriteLine($"  Dir Symlink Sentinel Untouched:    {report.DirectorySymlinkExternalSentinelUntouched}");
        Console.WriteLine($"  File Symlink Sentinel Untouched:   {report.SymlinkExternalSentinelUntouched}");
        Console.WriteLine($"  Hardlinks Skipped & Untouched:     {report.HardLinksUntouched}");
        Console.WriteLine($"  Read-Only File Compressed/Restored:{report.ReadOnlyFileCompressedAndRestored}");
        Console.WriteLine($"  Locked File Failed Safely:         {report.LockedFileFailedSafely}");
        Console.WriteLine($"  ACL Behavior Verified:             {report.RestrictedFileBehaviorVerified} (ElevatedBypassedDenyWrite={report.ElevatedBypassedDenyWriteAcl})");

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

    private static async Task<int> RunBenchmarkAsync(string[] args, bool jsonOutput, CancellationToken cancellationToken)
    {
        int fileCount = int.TryParse(GetOptionValue(args, "--files"), NumberStyles.None, CultureInfo.InvariantCulture, out int f) ? f : 60;
        int fileSizeKiB = int.TryParse(GetOptionValue(args, "--file-size-kb"), NumberStyles.None, CultureInfo.InvariantCulture, out int kb) ? kb : 256;
        string? workDir = GetOptionValue(args, "--work-dir");

        WindowsFileInspector inspector = new();
        SteamDiscoveryService steamService = new(new WindowsSteamEnvironmentReader(inspector));
        SteamDiscoveryReport steamReport = steamService.Discover();
        List<string> protectedRoots =
        [
            .. steamReport.Installations.Select(i => i.RootPath),
            .. steamReport.Libraries.Select(l => l.LibraryPath),
        ];

        BackendBenchmarkRunner runner = new(inspector);
        BackendBenchmarkReport report = await runner.RunBenchmarkAsync(fileCount, fileSizeKiB, workDir, protectedRoots, cancellationToken).ConfigureAwait(false);

        if (jsonOutput)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
            return report.OverallPassed ? 0 : 1;
        }

        Console.WriteLine("DepotTithe DT-003 Backend Benchmark (Disposable NTFS Corpus)");
        Console.WriteLine("============================================================");
        Console.WriteLine($"Volume:             {report.Volume?.RootPath} ({report.Volume?.FileSystemName}, Cluster={report.Volume?.ClusterSizeBytes}B)");
        Console.WriteLine($"Corpus:             {report.FileCount} files, {FormatBytes(report.TotalLogicalBytes)} logical");
        Console.WriteLine();
        Console.WriteLine($"  {"Backend Pass",-24} {"Compressed",11} {"CompMs",8} {"Comp MiB/s",11} {"RestMs",8} {"Rest MiB/s",11} {"SHA256",-6}");
        Console.WriteLine($"  {new string('-', 24)} {new string('-', 11)} {new string('-', 8)} {new string('-', 11)} {new string('-', 8)} {new string('-', 11)} {new string('-', 6)}");

        foreach (BackendBenchmarkPass pass in report.Passes)
        {
            Console.WriteLine(
                $"  {pass.Label,-24} {FormatBytes(pass.CompressedTotalBytes),11} {pass.CompressDuration.TotalMilliseconds,8:F0} {pass.CompressThroughputMiBPerSec,11:F2} {pass.RestoreDuration.TotalMilliseconds,8:F0} {pass.RestoreThroughputMiBPerSec,11:F2} {(pass.AllSha256Matched ? "MATCH" : "FAIL!"),-6}");
        }

        Console.WriteLine();
        Console.WriteLine($"OVERALL BENCHMARK RESULT: {(report.OverallPassed ? "PASSED" : "FAILED")}");
        return report.OverallPassed ? 0 : 1;
    }

    private static GameCompressionCoordinator CreateCoordinator(string? auditLogPath)
    {
        WindowsFileInspector inspector = new();
        SteamDiscoveryService discovery = new(new WindowsSteamEnvironmentReader(inspector));
        WindowsRunningProcessGuard processGuard = new();
        CompactExeBackend compactBackend = new(inspector);
        WofNativeBackend wofBackend = new(inspector);
        AuditLogStore auditStore = new(auditLogPath);

        return new GameCompressionCoordinator(
            discovery,
            inspector,
            processGuard,
            kind => kind == CompressionBackendKind.WofNative ? wofBackend : compactBackend,
            auditStore);
    }

    private static GameOperationOptions ParseOperationOptions(string[] args, CompactOperationKind operation)
    {
        string? algoRaw = GetOptionValue(args, "--algorithm");
        WofCompressionAlgorithm algo = algoRaw?.ToUpperInvariant() switch
        {
            null or "" or "LZX" => WofCompressionAlgorithm.Lzx,
            "XPRESS4K" => WofCompressionAlgorithm.Xpress4K,
            "XPRESS8K" => WofCompressionAlgorithm.Xpress8K,
            "XPRESS16K" => WofCompressionAlgorithm.Xpress16K,
            _ => throw new ArgumentException($"Unsupported algorithm '{algoRaw}'. Valid values: LZX, XPRESS4K, XPRESS8K, XPRESS16K."),
        };

        string? backendRaw = GetOptionValue(args, "--backend");
        CompressionBackendKind backend = backendRaw?.ToLowerInvariant() switch
        {
            null or "" or "wof" or "wofnative" or "native" => CompressionBackendKind.WofNative,
            "compact" or "compactexe" => CompressionBackendKind.CompactExe,
            _ => throw new ArgumentException($"Unsupported backend '{backendRaw}'. Valid values: wof, compact."),
        };

        string? concRaw = GetOptionValue(args, "--concurrency");
        int? concurrency = int.TryParse(concRaw, NumberStyles.None, CultureInfo.InvariantCulture, out int c) && c > 0
            ? c
            : null;

        return new GameOperationOptions(
            Operation: operation,
            Backend: backend,
            Algorithm: algo,
            Force: HasFlag(args, "--force"),
            SkipIncompressibleExtensions: HasFlag(args, "--skip-incompressible-ext"),
            MaxConcurrency: concurrency,
            ExplicitSteamRoot: GetOptionValue(args, "--steam-root"),
            TargetLibraryPath: GetOptionValue(args, "--library"));
    }

    private static void PrintPlan(GameOperationPlan plan, CompressibilityEstimate? estimate = null)
    {
        Console.WriteLine($"DepotTithe Dry-Run Plan — {plan.Operation} AppID {plan.RequestedAppId} (Strictly Read-Only)");
        Console.WriteLine("=====================================================================");
        if (plan.Game is not null)
        {
            Console.WriteLine($"Game:                   {plan.Game.Name} (AppID {plan.Game.AppId}, Build {plan.Game.BuildId ?? "n/a"})");
            Console.WriteLine($"Install Path:           {plan.Game.ResolvedInstallPath ?? "<invalid>"}");
        }

        Console.WriteLine($"Backend / Algorithm:    {plan.Backend} / {plan.Algorithm} (Force={plan.Force}, SkipIncompressibleExt={plan.SkipIncompressibleExtensions})");
        Console.WriteLine($"Can Proceed:            {(plan.CanProceed ? "YES" : "BLOCKED")}");
        Console.WriteLine();
        Console.WriteLine("Pre-Flight Checks:");
        foreach (PreflightCheckResult check in plan.PreflightChecks)
        {
            Console.WriteLine($"  [{check.Status,-7}] {check.Code}: {check.Message}");
        }

        Console.WriteLine();
        Console.WriteLine("Target File Summary:");
        Console.WriteLine($"  Total Eligible Files:     {plan.TotalInspectedFiles:N0}");
        Console.WriteLine($"  Planned To Mutate:        {plan.PlannedActionFileCount:N0}");
        Console.WriteLine($"  Already In Desired State: {plan.AlreadyInDesiredStateCount:N0}");
        Console.WriteLine($"  Excluded By Extension:    {plan.ExcludedByExtensionCount:N0}");
        Console.WriteLine($"  Skipped By Safety Rules:  {plan.SkippedBySafetyCount:N0}");
        Console.WriteLine($"  Current Logical Size:     {FormatBytes(plan.CurrentLogicalBytes)} ({plan.CurrentLogicalBytes:N0} B)");
        Console.WriteLine($"  Current Compressed (API): {FormatBytes(plan.CurrentCompressedBytes)} ({plan.CurrentCompressedBytes:N0} B)");
        Console.WriteLine($"  Current Allocation:       {FormatBytes(plan.CurrentAllocationBytes)} ({plan.CurrentAllocationBytes:N0} B)");
        Console.WriteLine($"  Required Free Headroom:   {FormatBytes(plan.RequiredFreeSpaceBytes)} (Available: {(plan.AvailableFreeSpaceBytes.HasValue ? FormatBytes(plan.AvailableFreeSpaceBytes.Value) : "n/a")})");

        if (estimate is not null)
        {
            Console.WriteLine();
            Console.WriteLine("Offline Compressibility Estimate (Local Chunk Sample):");
            Console.WriteLine($"  Verdict:                  {estimate.Verdict} — {estimate.Summary}");
            Console.WriteLine($"  Est. Reclaimable (LZX):   ~{FormatBytes(estimate.EstimatedReclaimableBytes)} (~{estimate.EstimatedSavingsPercent:F1}% of uncompressed bytes)");
            Console.WriteLine($"  Sample Coverage:          {FormatBytes(estimate.SampledBytesRead)} read across {estimate.SampledFileCount} file(s) covering {estimate.CoveragePercent:F1}% of bytes in {estimate.Duration.TotalMilliseconds:F0} ms");
        }
    }

    private static object SerializePlanSummary(GameOperationPlan plan) => new
    {
        plan.Operation,
        plan.RequestedAppId,
        plan.Game,
        plan.Backend,
        plan.Algorithm,
        plan.Force,
        plan.SkipIncompressibleExtensions,
        plan.Volume,
        plan.CanProceed,
        plan.PreflightChecks,
        plan.TotalInspectedFiles,
        plan.PlannedActionFileCount,
        plan.AlreadyInDesiredStateCount,
        plan.ExcludedByExtensionCount,
        plan.SkippedBySafetyCount,
        plan.CurrentLogicalBytes,
        plan.CurrentCompressedBytes,
        plan.CurrentAllocationBytes,
        plan.RequiredFreeSpaceBytes,
        plan.AvailableFreeSpaceBytes,
    };

    private static bool TryParsePositionalAppId(string[] args, out uint appId)
    {
        appId = 0;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith('-'))
            {
                if (IsValueOption(args[i]))
                {
                    i++;
                }

                continue;
            }

            return uint.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out appId);
        }

        return false;
    }

    private static bool IsValueOption(string flag) =>
        flag.ToLowerInvariant() is "--steam-root" or "--library" or "--operation" or "--algorithm" or "--backend" or "--concurrency" or "--audit-log" or "--appid" or "--limit" or "--work-dir" or "--files" or "--file-size-kb";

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
        Console.WriteLine("DepotTithe CLI — Native NTFS/WOF Steam Compression Utility");
        Console.WriteLine();
        Console.WriteLine("Read-Only Inspection & Planning:");
        Console.WriteLine("  depottithe doctor [--json]");
        Console.WriteLine("  depottithe scan [--steam-root <path>] [--json]");
        Console.WriteLine("  depottithe info <appid> [--steam-root <path>] [--no-storage-scan] [--json]");
        Console.WriteLine("  depottithe plan <appid> [--operation compress|restore] [--algorithm LZX|XPRESS4K|XPRESS8K|XPRESS16K] [--backend wof|compact] [--force] [--skip-incompressible-ext] [--library <path>] [--steam-root <path>] [--json]");
        Console.WriteLine("  depottithe history [--appid <appid>] [--limit <n>] [--audit-log <path>] [--json]");
        Console.WriteLine();
        Console.WriteLine("Operator-Confirmed Game Operations (requires --confirm):");
        Console.WriteLine("  depottithe compress <appid> --confirm [--algorithm LZX|XPRESS4K|XPRESS8K|XPRESS16K] [--backend wof|compact] [--force] [--skip-incompressible-ext] [--concurrency <n>] [--library <path>] [--steam-root <path>] [--audit-log <path>] [--json]");
        Console.WriteLine("  depottithe restore <appid> --confirm [--backend wof|compact] [--concurrency <n>] [--library <path>] [--steam-root <path>] [--audit-log <path>] [--json]");
        Console.WriteLine();
        Console.WriteLine("Disposable NTFS Validation & Benchmarking:");
        Console.WriteLine("  depottithe self-test [--work-dir <disposable-dir>] [--keep-artifacts] [--json]");
        Console.WriteLine("  depottithe benchmark [--files <n>] [--file-size-kb <kb>] [--work-dir <disposable-dir>] [--json]");
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = Math.Abs(bytes);
        int idx = 0;
        while (value >= 1024.0 && idx < units.Length - 1)
        {
            value /= 1024.0;
            idx++;
        }

        string formatted = idx == 0 ? $"{Math.Abs(bytes)} B" : $"{value:F1} {units[idx]}";
        return bytes < 0 ? "-" + formatted : formatted;
    }

    private static string FormatSignedBytes(long delta) =>
        delta > 0 ? "+" + FormatBytes(delta) : FormatBytes(delta);

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : "..." + text[^(maxLength - 3)..];
}
