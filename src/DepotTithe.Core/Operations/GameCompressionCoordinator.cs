using System.Diagnostics;
using DepotTithe.Core.Compression;
using DepotTithe.Core.Safety;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;

namespace DepotTithe.Core.Operations;

public sealed class GameCompressionCoordinator
{
    // Steam AppStateFlags bits indicating an active mutating operation (update/download/staging/committing/reconfiguring).
    private const uint SteamActiveTransferMask =
        256u |      // StateUpdateRunning
        512u |      // StateUpdatePaused
        1024u |     // StateDownloading / UpdateStarted
        2048u |     // StateStaging
        4096u |     // StateCommitting
        65536u;     // StateReconfiguring

    private const uint SteamUpdateRequiredBit = 2u;
    private const uint SteamFullyInstalledBit = 4u;

    private readonly SteamDiscoveryService _discovery;
    private readonly IDirectoryInspector _inspector;
    private readonly IRunningProcessGuard _processGuard;
    private readonly Func<CompressionBackendKind, ICompressionBackend> _backendFactory;
    private readonly AuditLogStore _auditStore;

    public GameCompressionCoordinator(
        SteamDiscoveryService discovery,
        IDirectoryInspector inspector,
        IRunningProcessGuard processGuard,
        Func<CompressionBackendKind, ICompressionBackend> backendFactory,
        AuditLogStore? auditStore = null)
    {
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
        _processGuard = processGuard ?? throw new ArgumentNullException(nameof(processGuard));
        _backendFactory = backendFactory ?? throw new ArgumentNullException(nameof(backendFactory));
        _auditStore = auditStore ?? new AuditLogStore();
    }

    public GameOperationPlan CreatePlan(
        uint appId,
        GameOperationOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        List<PreflightCheckResult> checks = [];
        SteamDiscoveryReport discovery = _discovery.Discover(options.ExplicitSteamRoot);
        IReadOnlyList<SteamGameEntry> matches = discovery.FindByAppId(appId);

        if (!string.IsNullOrWhiteSpace(options.TargetLibraryPath))
        {
            string normTargetLib = PathSafety.NormalizePath(options.TargetLibraryPath);
            matches = matches
                .Where(m => string.Equals(PathSafety.NormalizePath(m.LibraryPath), normTargetLib, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (matches.Count == 0)
        {
            checks.Add(new PreflightCheckResult(
                "GAME_NOT_FOUND",
                PreflightCheckStatus.Blocked,
                $"AppID {appId} was not found in any discovered Steam library."));
            return BuildBlockedPlan(appId, null, options, null, checks);
        }

        if (matches.Count > 1)
        {
            string libs = string.Join(", ", matches.Select(m => m.LibraryPath));
            checks.Add(new PreflightCheckResult(
                "DUPLICATE_APPID_AMBIGUOUS",
                PreflightCheckStatus.Blocked,
                $"AppID {appId} appears in multiple libraries ({libs}). Specify --library to disambiguate."));
            return BuildBlockedPlan(appId, matches[0], options, null, checks);
        }

        SteamGameEntry game = matches[0];
        checks.Add(new PreflightCheckResult(
            "GAME_FOUND",
            PreflightCheckStatus.Passed,
            $"Resolved AppID {game.AppId} ('{game.Name}') in '{game.LibraryPath}'."));

        if (game.Status is not (SteamGameStatus.Valid or SteamGameStatus.DuplicateAppId) ||
            string.IsNullOrWhiteSpace(game.ResolvedInstallPath))
        {
            checks.Add(new PreflightCheckResult(
                "GAME_STATUS_INVALID",
                PreflightCheckStatus.Blocked,
                $"Game status is '{game.Status}'; installation directory is not valid for compression/restoration."));
            return BuildBlockedPlan(appId, game, options, null, checks);
        }

        string expectedCommonRoot = Path.Combine(game.LibraryPath, "steamapps", "common");
        if (!PathSafety.IsPathWithinRoot(game.ResolvedInstallPath, expectedCommonRoot, allowEqual: false))
        {
            checks.Add(new PreflightCheckResult(
                "CONTAINMENT_VIOLATION",
                PreflightCheckStatus.Blocked,
                $"Resolved install path '{game.ResolvedInstallPath}' is outside '{expectedCommonRoot}'."));
            return BuildBlockedPlan(appId, game, options, null, checks);
        }

        if (game.IsInstallDirReparsePoint)
        {
            checks.Add(new PreflightCheckResult(
                "INSTALL_DIR_REPARSE_POINT",
                PreflightCheckStatus.Blocked,
                $"Installation directory is a reparse point (tag 0x{game.InstallDirReparseTag:X8}); DepotTithe refuses to mutate reparse-point roots."));
            return BuildBlockedPlan(appId, game, options, null, checks);
        }

        checks.Add(new PreflightCheckResult(
            "CONTAINMENT_VERIFIED",
            PreflightCheckStatus.Passed,
            $"Install path '{game.ResolvedInstallPath}' is contained within '{expectedCommonRoot}' and is not a reparse point."));

        // Steam StateFlags check
        if (game.StateFlags.HasValue)
        {
            uint flags = game.StateFlags.Value;
            if ((flags & SteamActiveTransferMask) != 0)
            {
                checks.Add(new PreflightCheckResult(
                    "STEAM_ACTIVE_TRANSFER",
                    PreflightCheckStatus.Blocked,
                    $"Steam manifest StateFlags={flags} indicates an active download, update, staging, or reconfiguration."));
            }
            else if ((flags & SteamFullyInstalledBit) == 0)
            {
                checks.Add(new PreflightCheckResult(
                    "STEAM_NOT_FULLY_INSTALLED",
                    PreflightCheckStatus.Blocked,
                    $"Steam manifest StateFlags={flags} does not have StateFullyInstalled (4) set."));
            }
            else if ((flags & SteamUpdateRequiredBit) != 0)
            {
                checks.Add(new PreflightCheckResult(
                    "STEAM_UPDATE_PENDING",
                    PreflightCheckStatus.Warning,
                    $"Steam manifest StateFlags={flags} indicates an update is queued (not currently downloading)."));
            }
            else
            {
                checks.Add(new PreflightCheckResult(
                    "STEAM_STATE_IDLE",
                    PreflightCheckStatus.Passed,
                    $"Steam manifest StateFlags={flags} (fully installed and idle)."));
            }
        }

        // Running process guard
        RunningProcessCheckResult procCheck = _processGuard.InspectRunningProcesses(game.ResolvedInstallPath);
        if (procCheck.ProcessesInTargetDirectory.Count > 0)
        {
            string procList = string.Join(", ", procCheck.ProcessesInTargetDirectory.Select(p => $"{p.ProcessName} (PID {p.ProcessId})"));
            checks.Add(new PreflightCheckResult(
                "GAME_PROCESS_RUNNING",
                PreflightCheckStatus.Blocked,
                $"Active process(es) detected inside game directory: {procList}. Close the game before proceeding."));
        }
        else
        {
            checks.Add(new PreflightCheckResult(
                "NO_GAME_PROCESS_RUNNING",
                PreflightCheckStatus.Passed,
                "No running processes detected inside the game installation directory."));
        }

        if (procCheck.IsSteamRunning)
        {
            checks.Add(new PreflightCheckResult(
                "STEAM_CLIENT_RUNNING",
                PreflightCheckStatus.Warning,
                "Steam client (steam.exe) is running. Ensure no background game launch or update starts during this operation."));
        }

        // Volume & read-only directory inspection
        DirectoryInspectionSummary inspection = _inspector.InspectDirectory(game.ResolvedInstallPath, cancellationToken);
        VolumeStorageInfo? volume = inspection.Volume;

        if (volume is null || !volume.IsNtfs || !volume.SupportsFileCompression)
        {
            checks.Add(new PreflightCheckResult(
                "VOLUME_UNSUPPORTED",
                PreflightCheckStatus.Blocked,
                $"Volume '{volume?.RootPath ?? "unknown"}' ({volume?.FileSystemName ?? "unknown"}) does not support NTFS WOF compression."));
        }
        else
        {
            checks.Add(new PreflightCheckResult(
                "VOLUME_NTFS_OK",
                PreflightCheckStatus.Passed,
                $"Volume '{volume.RootPath}' is NTFS (cluster {volume.ClusterSizeBytes} B) with compression support."));
        }

        if (options.Operation == CompactOperationKind.Compress)
        {
            List<string> directStorageDlls = inspection.Files
                .Select(f => Path.GetFileName(f.FullPath))
                .Where(name =>
                    string.Equals(name, "dstorage.dll", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "dstoragecore.dll", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (directStorageDlls.Count > 0)
            {
                checks.Add(new PreflightCheckResult(
                    "DIRECTSTORAGE_DETECTED",
                    PreflightCheckStatus.Warning,
                    $"DirectStorage runtime detected ({string.Join(", ", directStorageDlls)}). WOF compression may reduce NVMe asset-streaming performance."));
            }
        }

        // Partition eligible files into planned vs already-in-state vs excluded-by-extension.
        List<FileStorageSnapshot> plannedFiles = [];
        List<FileStorageSnapshot> excludedByExt = [];
        int alreadyInDesiredState = 0;

        foreach (FileStorageSnapshot file in inspection.Files)
        {
            if (options.Operation == CompactOperationKind.Compress)
            {
                if (file.LogicalSizeBytes == 0)
                {
                    alreadyInDesiredState++;
                    continue;
                }

                if (!options.Force &&
                    (file.IsWofCompressed || file.BackingKind == CompressionBackingKind.NtfsClassic))
                {
                    alreadyInDesiredState++;
                    continue;
                }

                if (options.SkipIncompressibleExtensions && IncompressibleExtensionPolicy.IsKnownIncompressible(file.FullPath))
                {
                    excludedByExt.Add(file);
                    continue;
                }

                plannedFiles.Add(file);
            }
            else
            {
                if (!file.IsWofCompressed)
                {
                    alreadyInDesiredState++;
                    continue;
                }

                plannedFiles.Add(file);
            }
        }

        // Free space requirement check
        long requiredFreeBytes;
        if (options.Operation == CompactOperationKind.Compress)
        {
            long largestPlanned = plannedFiles.Count > 0 ? plannedFiles.Max(f => f.LogicalSizeBytes) : 0;
            requiredFreeBytes = Math.Max(options.MinimumHeadroomBytes, largestPlanned * 2);
        }
        else
        {
            long estimatedExpansion = plannedFiles.Sum(f => Math.Max(0, f.LogicalSizeBytes - (f.CompressedSizeBytes ?? f.LogicalSizeBytes)));
            requiredFreeBytes = estimatedExpansion + options.MinimumHeadroomBytes;
        }

        if (volume is not null)
        {
            if (volume.AvailableBytes < requiredFreeBytes)
            {
                checks.Add(new PreflightCheckResult(
                    "INSUFFICIENT_FREE_SPACE",
                    PreflightCheckStatus.Blocked,
                    $"Volume '{volume.RootPath}' has {volume.AvailableBytes:N0} B available, below required safety headroom of {requiredFreeBytes:N0} B."));
            }
            else
            {
                checks.Add(new PreflightCheckResult(
                    "FREE_SPACE_OK",
                    PreflightCheckStatus.Passed,
                    $"Volume '{volume.RootPath}' has {volume.AvailableBytes:N0} B available (required headroom: {requiredFreeBytes:N0} B)."));
            }
        }

        if (plannedFiles.Count == 0)
        {
            checks.Add(new PreflightCheckResult(
                "NO_FILES_TO_MUTATE",
                PreflightCheckStatus.Warning,
                "All eligible files are already in the desired state (or excluded); execution will be a no-op."));
        }

        return new GameOperationPlan(
            Operation: options.Operation,
            RequestedAppId: appId,
            Game: game,
            Backend: options.Backend,
            Algorithm: options.Algorithm,
            Force: options.Force,
            SkipIncompressibleExtensions: options.SkipIncompressibleExtensions,
            Volume: volume,
            PreflightChecks: checks,
            PlannedFiles: plannedFiles,
            ExcludedByExtensionFiles: excludedByExt,
            SkippedEntries: inspection.SkippedEntries,
            TotalInspectedFiles: inspection.TotalEligibleFiles,
            AlreadyInDesiredStateCount: alreadyInDesiredState,
            CurrentLogicalBytes: inspection.TotalLogicalSizeBytes,
            CurrentCompressedBytes: inspection.TotalCompressedSizeBytes,
            CurrentAllocationBytes: inspection.TotalStreamAllocationBytes,
            RequiredFreeSpaceBytes: requiredFreeBytes,
            AvailableFreeSpaceBytes: volume?.AvailableBytes);
    }

    public async Task<GameOperationResult> ExecuteAsync(
        uint appId,
        GameOperationOptions options,
        bool explicitOperatorConfirmed,
        IProgress<CompressionProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        string opId = Guid.NewGuid().ToString("N");
        DateTimeOffset startedUtc = DateTimeOffset.UtcNow;
        Stopwatch watch = Stopwatch.StartNew();

        GameOperationPlan plan = CreatePlan(appId, options, cancellationToken);

        if (!explicitOperatorConfirmed)
        {
            watch.Stop();
            return new GameOperationResult(
                OperationId: opId,
                StartedUtc: startedUtc,
                CompletedUtc: DateTimeOffset.UtcNow,
                Duration: watch.Elapsed,
                Plan: plan,
                Executed: false,
                BlockedReason: "Explicit operator confirmation (--confirm) is required before mutating any installed Steam game.",
                BatchResult: null,
                AfterLogicalBytes: plan.CurrentLogicalBytes,
                AfterCompressedBytes: plan.CurrentCompressedBytes,
                AfterAllocationBytes: plan.CurrentAllocationBytes,
                AuditLogPath: null);
        }

        if (!plan.CanProceed || plan.Game is null || string.IsNullOrWhiteSpace(plan.Game.ResolvedInstallPath))
        {
            watch.Stop();
            string blockedReasons = string.Join("; ", plan.PreflightChecks
                .Where(c => c.Status == PreflightCheckStatus.Blocked)
                .Select(c => $"{c.Code}: {c.Message}"));

            return new GameOperationResult(
                OperationId: opId,
                StartedUtc: startedUtc,
                CompletedUtc: DateTimeOffset.UtcNow,
                Duration: watch.Elapsed,
                Plan: plan,
                Executed: false,
                BlockedReason: string.IsNullOrWhiteSpace(blockedReasons) ? "Preflight checks failed." : blockedReasons,
                BatchResult: null,
                AfterLogicalBytes: plan.CurrentLogicalBytes,
                AfterCompressedBytes: plan.CurrentCompressedBytes,
                AfterAllocationBytes: plan.CurrentAllocationBytes,
                AuditLogPath: null);
        }

        ICompressionBackend backend = _backendFactory(options.Backend);
        int defaultConcurrency = options.Backend == CompressionBackendKind.WofNative
            ? Math.Clamp(Environment.ProcessorCount / 2, 1, 8)
            : 1;

        CompactExecutionOptions execOptions = new(
            Algorithm: options.Algorithm,
            Force: options.Force,
            IncludeHiddenAndSystem: true,
            IgnoreErrors: false,
            MaxConcurrency: options.MaxConcurrency ?? defaultConcurrency);

        CompactBatchResult batch = await backend.ExecuteOnValidatedFilesAsync(
            plan.Game.ResolvedInstallPath,
            plan.PlannedFiles,
            plan.SkippedEntries,
            options.Operation,
            execOptions,
            progress,
            cancellationToken).ConfigureAwait(false);

        DirectoryInspectionSummary afterInspection = _inspector.InspectDirectory(plan.Game.ResolvedInstallPath, cancellationToken);
        watch.Stop();
        DateTimeOffset completedUtc = DateTimeOffset.UtcNow;

        List<string> errorSamples = batch.FileResults
            .Where(r => !r.Succeeded)
            .Take(10)
            .Select(r => $"{r.RelativePath}: {r.ErrorMessage ?? $"exit {r.ExitCode}"}")
            .ToList();

        AuditLogRecord auditRecord = new(
            SchemaVersion: 1,
            OperationId: opId,
            TimestampUtc: completedUtc,
            Operation: options.Operation,
            AppId: plan.Game.AppId,
            GameName: plan.Game.Name,
            InstallPath: plan.Game.ResolvedInstallPath,
            LibraryPath: plan.Game.LibraryPath,
            BuildId: plan.Game.BuildId,
            Backend: options.Backend,
            Algorithm: options.Algorithm,
            Force: options.Force,
            SkipIncompressibleExtensions: options.SkipIncompressibleExtensions,
            PlannedFiles: plan.PlannedActionFileCount,
            SucceededFiles: batch.SucceededCount,
            FailedFiles: batch.FailedCount,
            SkippedSafetyEntries: plan.SkippedBySafetyCount,
            ExcludedExtensionFiles: plan.ExcludedByExtensionCount,
            LogicalBytesBefore: plan.CurrentLogicalBytes,
            CompressedBytesBefore: plan.CurrentCompressedBytes,
            CompressedBytesAfter: afterInspection.TotalCompressedSizeBytes,
            AllocationBytesBefore: plan.CurrentAllocationBytes,
            AllocationBytesAfter: afterInspection.TotalStreamAllocationBytes,
            DurationMs: (long)watch.Elapsed.TotalMilliseconds,
            ErrorSamples: errorSamples);

        await _auditStore.AppendAsync(auditRecord, cancellationToken).ConfigureAwait(false);

        return new GameOperationResult(
            OperationId: opId,
            StartedUtc: startedUtc,
            CompletedUtc: completedUtc,
            Duration: watch.Elapsed,
            Plan: plan,
            Executed: true,
            BlockedReason: null,
            BatchResult: batch,
            AfterLogicalBytes: afterInspection.TotalLogicalSizeBytes,
            AfterCompressedBytes: afterInspection.TotalCompressedSizeBytes,
            AfterAllocationBytes: afterInspection.TotalStreamAllocationBytes,
            AuditLogPath: _auditStore.LogFilePath);
    }

    private static GameOperationPlan BuildBlockedPlan(
        uint appId,
        SteamGameEntry? game,
        GameOperationOptions options,
        VolumeStorageInfo? volume,
        IReadOnlyList<PreflightCheckResult> checks) =>
        new(
            Operation: options.Operation,
            RequestedAppId: appId,
            Game: game,
            Backend: options.Backend,
            Algorithm: options.Algorithm,
            Force: options.Force,
            SkipIncompressibleExtensions: options.SkipIncompressibleExtensions,
            Volume: volume,
            PreflightChecks: checks,
            PlannedFiles: [],
            ExcludedByExtensionFiles: [],
            SkippedEntries: [],
            TotalInspectedFiles: 0,
            AlreadyInDesiredStateCount: 0,
            CurrentLogicalBytes: 0,
            CurrentCompressedBytes: 0,
            CurrentAllocationBytes: 0,
            RequiredFreeSpaceBytes: 0,
            AvailableFreeSpaceBytes: volume?.AvailableBytes);
}
