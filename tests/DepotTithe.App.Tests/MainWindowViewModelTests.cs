using System.IO;
using DepotTithe.App.Formatting;
using DepotTithe.App.Services;
using DepotTithe.App.ViewModels;
using DepotTithe.Core.Compression;
using DepotTithe.Core.Operations;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;

namespace DepotTithe.App.Tests;

public sealed class MainWindowViewModelTests
{
    [Fact]
    public async Task InitializeAsync_LoadsGamesVolumesDiagnosticsAndFiltersCorrectly()
    {
        FakeAppService service = new();
        FakeConfirmation confirmation = new(confirmResult: true);
        MainWindowViewModel vm = new(service, confirmation);

        await vm.InitializeAsync();

        Assert.True(vm.EngineReady);
        Assert.Equal("WOF READY", vm.EngineStatusBadge);
        Assert.Equal(2, vm.ValidGameCount);
        Assert.Equal(1, vm.IssueGameCount);
        Assert.Equal(2, vm.FilteredGames.Count); // Default filter is ValidOnly

        vm.FilterMode = RosterFilterMode.All;
        Assert.Equal(3, vm.FilteredGames.Count);

        vm.FilterMode = RosterFilterMode.IssuesOnly;
        Assert.Single(vm.FilteredGames);
        Assert.Equal(300u, vm.FilteredGames[0].AppId);

        vm.FilterMode = RosterFilterMode.ValidOnly;
        vm.SearchQuery = "Alpha";
        Assert.Single(vm.FilteredGames);
        Assert.Equal(100u, vm.FilteredGames[0].AppId);
    }

    [Fact]
    public async Task RunConfirmedOperationAsync_WhenOperatorDeclinesConfirmation_NeverExecutesBackend()
    {
        FakeAppService service = new();
        FakeConfirmation confirmation = new(confirmResult: false);
        MainWindowViewModel vm = new(service, confirmation);

        await vm.InitializeAsync();
        vm.SelectedGame = vm.FilteredGames.First(g => g.AppId == 100);

        await vm.RunConfirmedOperationAsync(CompactOperationKind.Compress);

        Assert.Equal(1, confirmation.PromptCount);
        Assert.Equal(0, service.ExecuteCallCount);
        Assert.Contains("cancelled by operator", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunConfirmedOperationAsync_WhenPlanBlocked_DoesNotPromptOrExecute()
    {
        FakeAppService service = new() { BlockPlan = true };
        FakeConfirmation confirmation = new(confirmResult: true);
        MainWindowViewModel vm = new(service, confirmation);

        await vm.InitializeAsync();
        vm.SelectedGame = vm.FilteredGames.First(g => g.AppId == 100);

        await vm.RunConfirmedOperationAsync(CompactOperationKind.Compress);

        Assert.Equal(0, confirmation.PromptCount);
        Assert.Equal(0, service.ExecuteCallCount);
        Assert.Contains("BLOCKED", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunConfirmedOperationAsync_WhenConfirmed_ExecutesReinspectsAndUpdatesReclaimedMetrics()
    {
        FakeAppService service = new();
        FakeConfirmation confirmation = new(confirmResult: true);
        MainWindowViewModel vm = new(service, confirmation);

        await vm.InitializeAsync();
        vm.SelectedGame = vm.FilteredGames.First(g => g.AppId == 100);

        await vm.RunConfirmedOperationAsync(CompactOperationKind.Compress);

        Assert.Equal(1, confirmation.PromptCount);
        Assert.Equal(1, service.ExecuteCallCount);
        Assert.True(service.LastConfirmedFlag);
        Assert.True(vm.SelectedGame.IsInspected);
        Assert.True(vm.SelectedGame.HasWofCompression);
        Assert.True(vm.SelectedGame.HasEstimate);
        Assert.True(vm.TotalInspectedSavedBytes > 0);
        Assert.Single(vm.AuditHistory);
    }

    [Fact]
    public async Task InspectAllValidGamesAsync_InspectsEveryValidGameAndSupportsSorting()
    {
        FakeAppService service = new();
        FakeConfirmation confirmation = new(confirmResult: true);
        MainWindowViewModel vm = new(service, confirmation);

        await vm.InitializeAsync();
        await vm.InspectAllValidGamesAsync();

        Assert.Equal(2, vm.InspectedGameCount);
        Assert.All(vm.FilteredGames, g =>
        {
            Assert.True(g.IsInspected);
            Assert.True(g.HasEstimate);
        });

        vm.SelectedSortOption = vm.SortOptions.First(o => o.Mode == RosterSortMode.LargestFirst);
        Assert.Equal(200u, vm.FilteredGames[0].AppId); // Beta Game (2 GB) before Alpha Game (1 GB)

        vm.SelectedSortOption = vm.SortOptions.First(o => o.Mode == RosterSortMode.BestPercent);
        Assert.Equal(100u, vm.FilteredGames[0].AppId); // Alpha Game (~35%) before Beta Game (~10%)

        vm.SelectedSortOption = vm.SortOptions.First(o => o.Mode == RosterSortMode.BestPotential);
        Assert.Equal(100u, vm.FilteredGames[0].AppId); // Alpha Game (~350 MB) before Beta Game (~200 MB)

        vm.SelectedSortOption = vm.SortOptions.First(o => o.Mode == RosterSortMode.Name);
        Assert.Equal(100u, vm.FilteredGames[0].AppId); // Alpha Game before Beta Game
    }

    [Fact]
    public async Task InitializeAsync_AutoInspectsInitialSelectedGameAndShowsHeroEstimate()
    {
        FakeAppService service = new();
        FakeConfirmation confirmation = new(confirmResult: true);
        MainWindowViewModel vm = new(service, confirmation);

        await vm.InitializeAsync();

        Assert.NotNull(vm.SelectedGame);
        Assert.True(vm.SelectedGame!.IsInspected);
        Assert.True(vm.SelectedGame.HasEstimate);
        Assert.Equal("Est. Potential Savings", vm.SelectedGame.HeroSavingsLabel);
        Assert.Contains("35.0%", vm.SelectedGame.HeroSavingsValue);
        Assert.True(vm.SelectedGame.CompressedFillPercent < 70.0);
    }

    [Fact]
    public void GameListItemViewModel_PartiallyCompressedGame_DisplaysPartialBadge()
    {
        SteamGameEntry entry = new(100, "Patched Game", "Patched", @"D:\SteamLibrary\steamapps\common\Patched", @"D:\SteamLibrary", @"D:\SteamLibrary\steamapps\appmanifest_100.acf", 1_000_000_000, "101", 4, SteamGameStatus.Valid, false, 0, []);
        GameListItemViewModel item = new(entry);

        VolumeStorageInfo vol = new(@"D:\", "NTFS", 4096, true, 1_000_000_000_000, 500_000_000_000, 500_000_000_000);
        FileStorageSnapshot wofFile = new(@"D:\SteamLibrary\steamapps\common\Patched\old.dat", "old.dat", FileAttributes.Normal, false, false, false, false, false, ReparsePointClassification.None, 0, 1, 1, 1, 500_000_000, 300_000_000, 300_000_000, 300_000_000, 1, false, CompressionBackingKind.WofFileProvider, 2u, WofCompressionAlgorithm.Lzx, 8u);
        FileStorageSnapshot patchedFile = new(@"D:\SteamLibrary\steamapps\common\Patched\new.dat", "new.dat", FileAttributes.Normal, false, false, false, false, false, ReparsePointClassification.None, 0, 1, 1, 2, 500_000_000, 500_000_000, 500_000_000, 500_000_000, 1, false, CompressionBackingKind.Uncompressed, null, WofCompressionAlgorithm.None, null);

        CompressibilityEstimate est = new(CompressibilityVerdict.HighPotential, "High potential", 500_000_000, 500_000_000, 1.0, 1, 262_144, 150_000_000, 0.30, TimeSpan.FromMilliseconds(10));
        item.ApplyInspection(new DirectoryInspectionSummary(@"D:\SteamLibrary\steamapps\common\Patched", vol, [wofFile, patchedFile], []), est);

        Assert.True(item.IsPartiallyCompressed);
        Assert.Equal("PARTIAL", item.RosterBadgeText);
        Assert.Equal("Warning", item.RosterBadgeKind);
    }

    [Fact]
    public void ByteFormat_FormatsBytesAndSignedDeltasCleanly()
    {
        Assert.Equal("512 B", ByteFormat.FormatBytes(512));
        Assert.Equal("1.0 KiB", ByteFormat.FormatBytes(1024));
        Assert.Equal("1.5 MiB", ByteFormat.FormatBytes(1536 * 1024));
        Assert.Equal("-2.0 MiB", ByteFormat.FormatSignedBytes(-2 * 1024 * 1024));
        Assert.Equal("+4.0 KiB", ByteFormat.FormatSignedBytes(4096));
    }

    private sealed class FakeConfirmation(bool confirmResult) : IOperationConfirmationService
    {
        public int PromptCount { get; private set; }

        public bool ConfirmOperation(GameOperationPlan plan)
        {
            PromptCount++;
            return confirmResult;
        }
    }

    private sealed class FakeAppService : IDepotTitheAppService
    {
        private readonly List<AuditLogRecord> _audit = [];
        private bool _compressedApp100;

        public bool BlockPlan { get; set; }
        public int ExecuteCallCount { get; private set; }
        public bool LastConfirmedFlag { get; private set; }

        public EnvironmentSnapshot GetEnvironmentSnapshot() =>
            new(
                OperatingSystem: "Windows 11 Test",
                Architecture: "X64",
                DotNetRuntime: ".NET 10.0.9",
                IsElevated: false,
                WofApiAvailable: true,
                WofApiDetail: "WofUtil.dll OK",
                CompactExeAvailable: true,
                CompactExePath: @"C:\Windows\System32\compact.exe",
                AuditLogPath: @"C:\Temp\audit.jsonl",
                Volumes: [new VolumeStorageInfo(@"D:\", "NTFS", 4096, true, 1_000_000_000_000, 500_000_000_000, 500_000_000_000)]);

        public Task<SteamDiscoveryReport> DiscoverSteamAsync(CancellationToken cancellationToken = default)
        {
            SteamGameEntry g1 = new(100, "Alpha Game", "AlphaGame", @"D:\SteamLibrary\steamapps\common\AlphaGame", @"D:\SteamLibrary", @"D:\SteamLibrary\steamapps\appmanifest_100.acf", 1_000_000_000, "101", 4, SteamGameStatus.Valid, false, 0, []);
            SteamGameEntry g2 = new(200, "Beta Game", "BetaGame", @"D:\SteamLibrary\steamapps\common\BetaGame", @"D:\SteamLibrary", @"D:\SteamLibrary\steamapps\appmanifest_200.acf", 2_000_000_000, "202", 4, SteamGameStatus.Valid, false, 0, []);
            SteamGameEntry g3 = new(300, "Stale Game", "StaleGame", @"D:\SteamLibrary\steamapps\common\StaleGame", @"D:\SteamLibrary", @"D:\SteamLibrary\steamapps\appmanifest_300.acf", 500_000_000, "303", 4, SteamGameStatus.MissingInstallDirectory, false, 0, []);

            SteamDiscoveryReport report = new(
                Installations: [new SteamInstallationInfo(@"C:\Steam", "Test", true)],
                Libraries: [new SteamLibraryInfo(@"D:\SteamLibrary", @"D:\SteamLibrary\steamapps", @"D:\SteamLibrary\steamapps\common", "NVME", null, true, true, 3, [])],
                Games: [g1, g2, g3],
                Diagnostics: [new SteamDiagnostic("STALE_INSTALLATION", SteamDiagnosticSeverity.Warning, "Stale Game missing")]);

            return Task.FromResult(report);
        }

        public Task<DirectoryInspectionSummary> InspectGameStorageAsync(string installPath, CancellationToken cancellationToken = default)
        {
            long logical = installPath.Contains("BetaGame", StringComparison.OrdinalIgnoreCase)
                ? 2_000_000_000
                : 1_000_000_000;
            bool isCompressed = _compressedApp100 && installPath.Contains("AlphaGame", StringComparison.OrdinalIgnoreCase);
            long compressed = isCompressed ? 600_000_000 : logical;
            CompressionBackingKind backing = isCompressed ? CompressionBackingKind.WofFileProvider : CompressionBackingKind.Uncompressed;
            WofCompressionAlgorithm algo = isCompressed ? WofCompressionAlgorithm.Lzx : WofCompressionAlgorithm.None;

            FileStorageSnapshot file = new(
                Path.Combine(installPath, "pak0.dat"),
                "pak0.dat",
                FileAttributes.Normal,
                false, false, false, false, false,
                ReparsePointClassification.None,
                0, 1, 1, 1,
                logical,
                compressed,
                compressed,
                compressed,
                1,
                false,
                backing,
                isCompressed ? 2u : null,
                algo,
                isCompressed ? 8u : null);

            VolumeStorageInfo vol = new(@"D:\", "NTFS", 4096, true, 1_000_000_000_000, 500_000_000_000, 500_000_000_000);
            return Task.FromResult(new DirectoryInspectionSummary(installPath, vol, [file], []));
        }

        public Task<CompressibilityEstimate> EstimateCompressibilityAsync(IReadOnlyList<FileStorageSnapshot> files, CancellationToken cancellationToken = default)
        {
            bool isAlpha = files.Any(f => f.FullPath.Contains("AlphaGame", StringComparison.OrdinalIgnoreCase));
            if (_compressedApp100 && isAlpha)
            {
                return Task.FromResult(new CompressibilityEstimate(
                    CompressibilityVerdict.AlreadyCompressed,
                    "All eligible files are already WOF-compressed.",
                    0, 0, 1.0, 0, 0, 0, 0.0, TimeSpan.FromMilliseconds(5)));
            }

            if (isAlpha)
            {
                return Task.FromResult(new CompressibilityEstimate(
                    CompressibilityVerdict.HighPotential,
                    "High potential (~35.0% est.)",
                    1_000_000_000, 1_000_000_000, 1.0, 1, 262_144, 350_000_000, 0.35, TimeSpan.FromMilliseconds(12)));
            }

            return Task.FromResult(new CompressibilityEstimate(
                CompressibilityVerdict.ModeratePotential,
                "Moderate potential (~10.0% est.)",
                2_000_000_000, 2_000_000_000, 1.0, 1, 262_144, 200_000_000, 0.10, TimeSpan.FromMilliseconds(12)));
        }

        public async Task<GameOperationPlan> CreatePlanAsync(uint appId, GameOperationOptions options, CancellationToken cancellationToken = default)
        {
            SteamDiscoveryReport disc = await DiscoverSteamAsync(cancellationToken);
            SteamGameEntry game = disc.FindByAppId(appId)[0];
            DirectoryInspectionSummary insp = await InspectGameStorageAsync(game.ResolvedInstallPath!, cancellationToken);

            List<PreflightCheckResult> checks = BlockPlan
                ? [new PreflightCheckResult("GAME_PROCESS_RUNNING", PreflightCheckStatus.Blocked, "Game is running")]
                : [new PreflightCheckResult("FREE_SPACE_OK", PreflightCheckStatus.Passed, "Sufficient space")];

            return new GameOperationPlan(
                options.Operation,
                appId,
                game,
                options.Backend,
                options.Algorithm,
                options.Force,
                options.SkipIncompressibleExtensions,
                insp.Volume,
                checks,
                insp.Files,
                [],
                [],
                insp.TotalEligibleFiles,
                0,
                insp.TotalLogicalSizeBytes,
                insp.TotalCompressedSizeBytes,
                insp.TotalStreamAllocationBytes,
                256 * 1024 * 1024,
                insp.Volume!.AvailableBytes);
        }

        public async Task<GameOperationResult> ExecuteOperationAsync(
            uint appId,
            GameOperationOptions options,
            bool explicitOperatorConfirmed,
            IProgress<CompressionProgressUpdate>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ExecuteCallCount++;
            LastConfirmedFlag = explicitOperatorConfirmed;
            GameOperationPlan plan = await CreatePlanAsync(appId, options, cancellationToken);

            _compressedApp100 = options.Operation == CompactOperationKind.Compress;
            progress?.Report(new CompressionProgressUpdate(1, 1, "pak0.dat", true));

            long afterBytes = _compressedApp100 ? 600_000_000 : 1_000_000_000;
            _audit.Add(new AuditLogRecord(
                1, "op12345678", DateTimeOffset.UtcNow, options.Operation, appId, plan.Game!.Name,
                plan.Game.ResolvedInstallPath!, plan.Game.LibraryPath, plan.Game.BuildId,
                options.Backend, options.Algorithm, options.Force, options.SkipIncompressibleExtensions,
                1, 1, 0, 0, 0, 1_000_000_000, plan.CurrentCompressedBytes, afterBytes,
                plan.CurrentAllocationBytes, afterBytes, 120, []));

            CompactBatchResult batch = new(plan.Game.ResolvedInstallPath!, options.Operation, options.Algorithm, options.Force, TimeSpan.FromMilliseconds(120), [], [], 0, 0);
            return new GameOperationResult("op12345678", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(120), plan, true, null, batch, 1_000_000_000, afterBytes, afterBytes, @"C:\Temp\audit.jsonl");
        }

        public Task<IReadOnlyList<AuditLogRecord>> LoadAuditHistoryAsync(int maxCount = 100, uint? filterAppId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuditLogRecord>>(_audit.ToList());

        public void OpenFolderInExplorer(string directoryPath)
        {
        }
    }
}
