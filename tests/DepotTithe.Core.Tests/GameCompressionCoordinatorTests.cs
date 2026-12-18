using DepotTithe.Core.Compression;
using DepotTithe.Core.Operations;
using DepotTithe.Core.Safety;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;

namespace DepotTithe.Core.Tests;

public sealed class GameCompressionCoordinatorTests
{
    [Fact]
    public async Task ExecuteAsync_WithoutExplicitConfirmation_RefusesAndDoesNotInvokeBackendOrWriteAuditLog()
    {
        string tempAudit = Path.Combine(Path.GetTempPath(), $"DepotTithe-Audit-{Guid.NewGuid():N}.jsonl");
        try
        {
            TestHarness harness = CreateValidHarness(tempAudit);

            GameOperationResult result = await harness.Coordinator.ExecuteAsync(
                appId: 100,
                new GameOperationOptions(CompactOperationKind.Compress, CompressionBackendKind.WofNative, WofCompressionAlgorithm.Lzx),
                explicitOperatorConfirmed: false);

            Assert.False(result.Executed);
            Assert.Contains("--confirm", result.BlockedReason, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, harness.Backend.InvocationCount);
            Assert.False(File.Exists(tempAudit));
        }
        finally
        {
            if (File.Exists(tempAudit))
            {
                File.Delete(tempAudit);
            }
        }
    }

    [Fact]
    public void CreatePlan_GameProcessRunning_BlocksOperation()
    {
        TestHarness harness = CreateValidHarness(
            auditPath: null,
            processResult: new RunningProcessCheckResult(
                IsSteamRunning: true,
                ProcessesInTargetDirectory: [new RunningProcessInfo(4242, "game", @"C:\FakeSteam\steamapps\common\SampleGame\game.exe")]));

        GameOperationPlan plan = harness.Coordinator.CreatePlan(100, new GameOperationOptions());

        Assert.False(plan.CanProceed);
        Assert.Contains(plan.PreflightChecks, c => c.Code == "GAME_PROCESS_RUNNING" && c.Status == PreflightCheckStatus.Blocked);
        Assert.Contains(plan.PreflightChecks, c => c.Code == "STEAM_CLIENT_RUNNING" && c.Status == PreflightCheckStatus.Warning);
    }

    [Fact]
    public void CreatePlan_ActiveSteamDownloadStateFlags_BlocksOperation()
    {
        TestHarness harness = CreateValidHarness(auditPath: null, stateFlags: 1028u); // 1024 (Downloading) | 4

        GameOperationPlan plan = harness.Coordinator.CreatePlan(100, new GameOperationOptions());

        Assert.False(plan.CanProceed);
        Assert.Contains(plan.PreflightChecks, c => c.Code == "STEAM_ACTIVE_TRANSFER" && c.Status == PreflightCheckStatus.Blocked);
    }

    [Fact]
    public void CreatePlan_NonNtfsVolumeOrInsufficientFreeSpace_BlocksOperation()
    {
        VolumeStorageInfo exFat = new(@"E:\", "exFAT", 4096, SupportsFileCompression: false, 10_000_000_000, 5_000_000_000, 5_000_000_000);
        TestHarness exFatHarness = CreateValidHarness(auditPath: null, volume: exFat);

        GameOperationPlan exFatPlan = exFatHarness.Coordinator.CreatePlan(100, new GameOperationOptions());
        Assert.False(exFatPlan.CanProceed);
        Assert.Contains(exFatPlan.PreflightChecks, c => c.Code == "VOLUME_UNSUPPORTED" && c.Status == PreflightCheckStatus.Blocked);

        VolumeStorageInfo lowSpaceNtfs = new(@"C:\", "NTFS", 4096, SupportsFileCompression: true, 10_000_000_000, 10_000_000, 10_000_000);
        TestHarness lowSpaceHarness = CreateValidHarness(auditPath: null, volume: lowSpaceNtfs);

        GameOperationPlan lowSpacePlan = lowSpaceHarness.Coordinator.CreatePlan(100, new GameOperationOptions());
        Assert.False(lowSpacePlan.CanProceed);
        Assert.Contains(lowSpacePlan.PreflightChecks, c => c.Code == "INSUFFICIENT_FREE_SPACE" && c.Status == PreflightCheckStatus.Blocked);
    }

    [Fact]
    public void CreatePlan_SkipIncompressibleExtensions_PartitionsFilesTransparently()
    {
        TestHarness harness = CreateValidHarness(auditPath: null);

        GameOperationPlan planAll = harness.Coordinator.CreatePlan(
            100,
            new GameOperationOptions(SkipIncompressibleExtensions: false));
        Assert.True(planAll.CanProceed);
        Assert.Equal(2, planAll.PlannedActionFileCount);
        Assert.Equal(0, planAll.ExcludedByExtensionCount);

        GameOperationPlan planFiltered = harness.Coordinator.CreatePlan(
            100,
            new GameOperationOptions(SkipIncompressibleExtensions: true));
        Assert.True(planFiltered.CanProceed);
        Assert.Equal(1, planFiltered.PlannedActionFileCount);
        Assert.Equal(1, planFiltered.ExcludedByExtensionCount);
        Assert.All(planFiltered.ExcludedByExtensionFiles, f => Assert.EndsWith(".png", f.RelativePath, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CreatePlan_DirectStorageRuntimePresent_EmitsNonBlockingWarning()
    {
        TestHarness harness = CreateValidHarness(auditPath: null, includeDirectStorageDll: true);

        GameOperationPlan compressPlan = harness.Coordinator.CreatePlan(100, new GameOperationOptions(CompactOperationKind.Compress));
        Assert.True(compressPlan.CanProceed);
        Assert.Contains(compressPlan.PreflightChecks, c => c.Code == "DIRECTSTORAGE_DETECTED" && c.Status == PreflightCheckStatus.Warning);

        GameOperationPlan restorePlan = harness.Coordinator.CreatePlan(100, new GameOperationOptions(CompactOperationKind.Decompress));
        Assert.DoesNotContain(restorePlan.PreflightChecks, c => c.Code == "DIRECTSTORAGE_DETECTED");
    }

    [Fact]
    public async Task AuditLogStore_AppendsFiltersAndToleratesCorruptLines()
    {
        string tempAudit = Path.Combine(Path.GetTempPath(), $"DepotTithe-Audit-{Guid.NewGuid():N}.jsonl");
        try
        {
            AuditLogStore store = new(tempAudit);
            AuditLogRecord rec1 = new(1, "op1", DateTimeOffset.UtcNow.AddMinutes(-2), CompactOperationKind.Compress, 100, "Game A", @"C:\G\A", @"C:\G", "1", CompressionBackendKind.WofNative, WofCompressionAlgorithm.Lzx, false, false, 10, 10, 0, 0, 0, 1000, 1000, 400, 1024, 4096, 50, []);
            AuditLogRecord rec2 = rec1 with { OperationId = "op2", AppId = 200, GameName = "Game B", TimestampUtc = DateTimeOffset.UtcNow };

            await store.AppendAsync(rec1);
            await File.AppendAllTextAsync(tempAudit, "{corrupt json line" + Environment.NewLine);
            await store.AppendAsync(rec2);

            IReadOnlyList<AuditLogRecord> all = await store.ReadRecentAsync(10);
            Assert.Equal(2, all.Count);
            Assert.Equal("op2", all[0].OperationId);
            Assert.Equal("op1", all[1].OperationId);

            IReadOnlyList<AuditLogRecord> filtered = await store.ReadRecentAsync(10, filterAppId: 100);
            Assert.Single(filtered);
            Assert.Equal(100u, filtered[0].AppId);
        }
        finally
        {
            if (File.Exists(tempAudit))
            {
                File.Delete(tempAudit);
            }
        }
    }

    private static TestHarness CreateValidHarness(
        string? auditPath,
        RunningProcessCheckResult? processResult = null,
        VolumeStorageInfo? volume = null,
        uint stateFlags = 4u,
        bool includeDirectStorageDll = false)
    {
        string steamRoot = PathSafety.NormalizePath(@"C:\FakeSteam");
        string gamePath = Path.Combine(steamRoot, "steamapps", "common", "SampleGame");

        StubSteamReader steamReader = new(steamRoot, stateFlags);
        SteamDiscoveryService discovery = new(steamReader);

        VolumeStorageInfo vol = volume ?? new VolumeStorageInfo(@"C:\", "NTFS", 4096, true, 500_000_000_000, 100_000_000_000, 100_000_000_000);
        List<FileStorageSnapshot> files =
        [
            new(Path.Combine(gamePath, "data.bin"), "data.bin", FileAttributes.Normal, false, false, false, false, false, ReparsePointClassification.None, 0, 1, 1, 1, 1_048_576, 1_048_576, 1_048_576, 1_048_576, 1, false, CompressionBackingKind.Uncompressed, null, WofCompressionAlgorithm.None, null),
            new(Path.Combine(gamePath, "logo.png"), "logo.png", FileAttributes.Normal, false, false, false, false, false, ReparsePointClassification.None, 0, 1, 1, 2, 262_144, 262_144, 262_144, 262_144, 1, false, CompressionBackingKind.Uncompressed, null, WofCompressionAlgorithm.None, null),
        ];

        if (includeDirectStorageDll)
        {
            files.Add(new(Path.Combine(gamePath, "dstorage.dll"), "dstorage.dll", FileAttributes.Normal, false, false, false, false, false, ReparsePointClassification.None, 0, 1, 1, 3, 131_072, 131_072, 131_072, 131_072, 1, false, CompressionBackingKind.Uncompressed, null, WofCompressionAlgorithm.None, null));
        }

        StubDirectoryInspector inspector = new(new DirectoryInspectionSummary(gamePath, vol, files, []));
        StubProcessGuard procGuard = new(processResult ?? new RunningProcessCheckResult(false, []));
        StubBackend backend = new();
        AuditLogStore auditStore = new(auditPath ?? Path.Combine(Path.GetTempPath(), $"DepotTithe-UnusedAudit-{Guid.NewGuid():N}.jsonl"));

        GameCompressionCoordinator coordinator = new(discovery, inspector, procGuard, _ => backend, auditStore);
        return new TestHarness(coordinator, backend);
    }

    private sealed record TestHarness(GameCompressionCoordinator Coordinator, StubBackend Backend);

    private sealed class StubSteamReader : ISteamEnvironmentReader
    {
        private readonly string _steamRoot;
        private readonly string _manifestPath;
        private readonly string _gameDir;
        private readonly string _manifestContent;

        public StubSteamReader(string steamRoot, uint stateFlags)
        {
            _steamRoot = steamRoot;
            _manifestPath = Path.Combine(steamRoot, "steamapps", "appmanifest_100.acf");
            _gameDir = Path.Combine(steamRoot, "steamapps", "common", "SampleGame");
            _manifestContent = $$"""
                "AppState"
                {
                    "appid" "100"
                    "name" "Sample Game"
                    "installdir" "SampleGame"
                    "SizeOnDisk" "1310720"
                    "buildid" "999"
                    "StateFlags" "{{stateFlags}}"
                }
                """;
        }

        public IReadOnlyList<SteamInstallationInfo> GetRegisteredSteamInstallations() =>
            [new SteamInstallationInfo(_steamRoot, "Stub", true)];

        public bool FileExists(string path) => string.Equals(PathSafety.NormalizePath(path), _manifestPath, StringComparison.OrdinalIgnoreCase);

        public bool DirectoryExists(string path) => true;

        public DirectoryProbeResult ProbeDirectory(string path) =>
            new(true, true, ReparsePointClassification.None, 0, null);

        public bool TryReadAllText(string path, out string content, out string? error)
        {
            if (string.Equals(PathSafety.NormalizePath(path), _manifestPath, StringComparison.OrdinalIgnoreCase))
            {
                content = _manifestContent;
                error = null;
                return true;
            }

            content = string.Empty;
            error = "Not found";
            return false;
        }

        public bool TryEnumerateManifestFiles(string steamAppsPath, out IReadOnlyList<string> manifestPaths, out string? error)
        {
            manifestPaths = [_manifestPath];
            error = null;
            return true;
        }
    }

    private sealed class StubDirectoryInspector(DirectoryInspectionSummary summary) : IDirectoryInspector
    {
        public VolumeStorageInfo? InspectVolume(string path) => summary.Volume;
        public FileStorageSnapshot InspectFile(string filePath, string? rootPath = null) => summary.Files[0];
        public DirectoryInspectionSummary InspectDirectory(string rootPath, CancellationToken cancellationToken = default) => summary;
    }

    private sealed class StubProcessGuard(RunningProcessCheckResult result) : IRunningProcessGuard
    {
        public RunningProcessCheckResult InspectRunningProcesses(string targetDirectory) => result;
    }

    private sealed class StubBackend : ICompressionBackend
    {
        public int InvocationCount { get; private set; }
        public CompressionBackendKind BackendKind => CompressionBackendKind.WofNative;

        public Task<CompactFileResult> ExecuteSingleValidatedFileAsync(
            FileStorageSnapshot before,
            string approvedRoot,
            CompactOperationKind operation,
            CompactExecutionOptions options,
            CancellationToken cancellationToken = default)
        {
            InvocationCount++;
            return Task.FromResult(new CompactFileResult(before.FullPath, before.RelativePath, operation, true, 0, TimeSpan.FromMilliseconds(1), before, before, "ok", string.Empty));
        }

        public Task<CompactBatchResult> ExecuteOnValidatedFilesAsync(
            string approvedRoot,
            IReadOnlyList<FileStorageSnapshot> targetFiles,
            IReadOnlyList<SkippedEntry> skippedEntries,
            CompactOperationKind operation,
            CompactExecutionOptions options,
            IProgress<CompressionProgressUpdate>? progress = null,
            CancellationToken cancellationToken = default)
        {
            InvocationCount++;
            return Task.FromResult(new CompactBatchResult(approvedRoot, operation, options.Algorithm, options.Force, TimeSpan.FromMilliseconds(1), [], skippedEntries, 0, 0));
        }
    }
}
