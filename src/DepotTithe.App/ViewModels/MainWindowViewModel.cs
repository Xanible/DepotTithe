using System.Collections.ObjectModel;
using DepotTithe.App.Formatting;
using DepotTithe.App.Mvvm;
using DepotTithe.App.Services;
using DepotTithe.Core.Compression;
using DepotTithe.Core.Operations;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;

namespace DepotTithe.App.ViewModels;

public enum RosterFilterMode
{
    ValidOnly = 0,
    All = 1,
    CompressedOnly = 2,
    IssuesOnly = 3,
}

public enum WorkspaceTab
{
    InspectPlan = 0,
    AuditHistory = 1,
    Environment = 2,
}

public enum RosterSortMode
{
    Name = 0,
    LargestFirst = 1,
    BestPotential = 2,
    BestPercent = 3,
    MostReclaimed = 4,
}

public sealed record SortOption(RosterSortMode Mode, string Label)
{
    public override string ToString() => Label;
}

public sealed record AlgorithmOption(WofCompressionAlgorithm Algorithm, string Label, string Description)
{
    public override string ToString() => Label;
}

public sealed record BackendOption(CompressionBackendKind Backend, string Label, string Description)
{
    public override string ToString() => Label;
}

public sealed class MainWindowViewModel : ObservableObject
{
    private readonly IDepotTitheAppService _service;
    private readonly IOperationConfirmationService _confirmation;
    private readonly List<GameListItemViewModel> _allGames = [];

    private CancellationTokenSource? _activeOperationCts;
    private CancellationTokenSource? _autoInspectCts;
    private EnvironmentSnapshot? _environment;
    private SteamDiscoveryReport? _lastDiscovery;
    private GameListItemViewModel? _selectedGame;
    private GameOperationPlan? _currentPlan;
    private GameOperationResult? _lastOperationResult;

    private string _searchQuery = string.Empty;
    private RosterFilterMode _filterMode = RosterFilterMode.ValidOnly;
    private SortOption _selectedSortOption;
    private WorkspaceTab _activeTab = WorkspaceTab.InspectPlan;
    private AlgorithmOption _selectedAlgorithm;
    private BackendOption _selectedBackend;
    private bool _skipIncompressibleExtensions;
    private bool _forceRecompress;
    private bool _filterHistoryBySelectedGame;

    private bool _isBusy;
    private bool _isMutating;
    private double _progressPercent;
    private string _progressDetail = "Idle — select a Steam title to inspect or plan.";
    private string _statusMessage = "Ready. All discovery and planning operations are strictly read-only.";

    public MainWindowViewModel(
        IDepotTitheAppService service,
        IOperationConfirmationService confirmation)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _confirmation = confirmation ?? throw new ArgumentNullException(nameof(confirmation));

        AlgorithmOptions =
        [
            new(WofCompressionAlgorithm.Lzx, "LZX (Best Ratio)", "32 KiB chunks — smallest footprint, recommended for games"),
            new(WofCompressionAlgorithm.Xpress16K, "XPRESS16K (Balanced)", "16 KiB chunks — balanced compression and read speed"),
            new(WofCompressionAlgorithm.Xpress8K, "XPRESS8K (Fast)", "8 KiB chunks — lower CPU overhead on read"),
            new(WofCompressionAlgorithm.Xpress4K, "XPRESS4K (Fastest)", "4 KiB chunks — lightest CPU overhead, lowest ratio"),
        ];

        BackendOptions =
        [
            new(CompressionBackendKind.WofNative, "Native WOF (Fast)", "Direct Win32 WOF IOCTLs with parallel processing"),
            new(CompressionBackendKind.CompactExe, "compact.exe (Fallback)", "Supervised System32 compact.exe per file"),
        ];

        SortOptions =
        [
            new(RosterSortMode.Name, "Sort: Name (A–Z)"),
            new(RosterSortMode.LargestFirst, "Sort: Size (Largest First)"),
            new(RosterSortMode.BestPotential, "Sort: Est. Savings (Most Space)"),
            new(RosterSortMode.BestPercent, "Sort: Est. Savings (Highest %)"),
            new(RosterSortMode.MostReclaimed, "Sort: Space Saved (Compressed)"),
        ];

        _selectedAlgorithm = AlgorithmOptions[0];
        _selectedBackend = BackendOptions[0];
        _selectedSortOption = SortOptions[0];

        RefreshAllCommand = new AsyncRelayCommand(RefreshAllAsync, () => !IsBusy);
        InspectAllValidGamesCommand = new AsyncRelayCommand(InspectAllValidGamesAsync, () => !IsBusy && _allGames.Any(g => g.CanInspect));
        InspectSelectedGameCommand = new AsyncRelayCommand(InspectSelectedGameAsync, () => !IsBusy && SelectedGame?.CanInspect == true);
        DryRunPlanCommand = new AsyncRelayCommand(() => RunPlanAsync(CompactOperationKind.Compress), () => !IsBusy && SelectedGame is not null);
        DryRunRestorePlanCommand = new AsyncRelayCommand(() => RunPlanAsync(CompactOperationKind.Decompress), () => !IsBusy && SelectedGame is not null);
        CompressSelectedGameCommand = new AsyncRelayCommand(() => RunConfirmedOperationAsync(CompactOperationKind.Compress), () => !IsBusy && SelectedGame?.CanInspect == true);
        RestoreSelectedGameCommand = new AsyncRelayCommand(() => RunConfirmedOperationAsync(CompactOperationKind.Decompress), () => !IsBusy && SelectedGame?.CanInspect == true);
        RefreshHistoryCommand = new AsyncRelayCommand(RefreshHistoryAsync, () => !IsBusy);
        CancelOperationCommand = new RelayCommand(CancelActiveOperation, () => IsBusy && _activeOperationCts is not null);
        OpenGameFolderCommand = new RelayCommand(OpenSelectedGameFolder, () => SelectedGame?.CanInspect == true);
    }

    public IReadOnlyList<AlgorithmOption> AlgorithmOptions { get; }
    public IReadOnlyList<BackendOption> BackendOptions { get; }
    public IReadOnlyList<SortOption> SortOptions { get; }

    public ObservableCollection<GameListItemViewModel> FilteredGames { get; } = [];
    public ObservableCollection<PreflightCheckItemViewModel> PlanChecks { get; } = [];
    public ObservableCollection<AuditHistoryItemViewModel> AuditHistory { get; } = [];
    public ObservableCollection<VolumeInfoViewModel> Volumes { get; } = [];
    public ObservableCollection<SteamDiagnostic> DiscoveryDiagnostics { get; } = [];
    public ObservableCollection<SteamLibraryInfo> Libraries { get; } = [];

    public AsyncRelayCommand RefreshAllCommand { get; }
    public AsyncRelayCommand InspectAllValidGamesCommand { get; }
    public AsyncRelayCommand InspectSelectedGameCommand { get; }
    public AsyncRelayCommand DryRunPlanCommand { get; }
    public AsyncRelayCommand DryRunRestorePlanCommand { get; }
    public AsyncRelayCommand CompressSelectedGameCommand { get; }
    public AsyncRelayCommand RestoreSelectedGameCommand { get; }
    public AsyncRelayCommand RefreshHistoryCommand { get; }
    public RelayCommand CancelOperationCommand { get; }
    public RelayCommand OpenGameFolderCommand { get; }

    public EnvironmentSnapshot? Environment
    {
        get => _environment;
        private set
        {
            if (SetProperty(ref _environment, value))
            {
                OnPropertyChanged(nameof(EngineStatusBadge));
                OnPropertyChanged(nameof(EngineReady));
                OnPropertyChanged(nameof(PrivilegeBadge));
                OnPropertyChanged(nameof(PrivilegeDisplay));
                OnPropertyChanged(nameof(HeaderSummary));
                OnPropertyChanged(nameof(CompactHeaderStats));
                OnPropertyChanged(nameof(AuditLogPathDisplay));
            }
        }
    }

    public GameListItemViewModel? SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (SetProperty(ref _selectedGame, value))
            {
                CurrentPlan = null;
                LastOperationResult = null;
                PlanChecks.Clear();
                OnPropertyChanged(nameof(HasSelectedGame));
                RaiseCommandStates();
                if (FilterHistoryBySelectedGame)
                {
                    _ = RefreshHistoryAsync();
                }

                if (value is not null && value.CanInspect && !value.IsInspected && !IsBusy)
                {
                    _ = AutoInspectGameAsync(value);
                }
            }
        }
    }

    public bool HasSelectedGame => SelectedGame is not null;

    public GameOperationPlan? CurrentPlan
    {
        get => _currentPlan;
        private set
        {
            if (SetProperty(ref _currentPlan, value))
            {
                OnPropertyChanged(nameof(HasPlan));
                OnPropertyChanged(nameof(PlanStatusBadge));
                OnPropertyChanged(nameof(PlanSummaryLine));
                OnPropertyChanged(nameof(PlanHeadroomLine));
            }
        }
    }

    public bool HasPlan => CurrentPlan is not null;

    public string PlanStatusBadge => CurrentPlan is null
        ? "NO PLAN"
        : (CurrentPlan.CanProceed ? $"READY ({CurrentPlan.Operation.ToString().ToUpperInvariant()})" : "BLOCKED");

    public string PlanSummaryLine => CurrentPlan is null
        ? "Run Dry-Run Plan to evaluate pre-flight safety checks and target file counts."
        : $"{CurrentPlan.PlannedActionFileCount:N0} to mutate · {CurrentPlan.AlreadyInDesiredStateCount:N0} already in state · {CurrentPlan.ExcludedByExtensionCount:N0} excluded ext · {CurrentPlan.SkippedBySafetyCount:N0} skipped safety";

    public string PlanHeadroomLine => CurrentPlan is null
        ? string.Empty
        : $"Required headroom: {ByteFormat.FormatBytes(CurrentPlan.RequiredFreeSpaceBytes)} · Available: {(CurrentPlan.AvailableFreeSpaceBytes.HasValue ? ByteFormat.FormatBytes(CurrentPlan.AvailableFreeSpaceBytes.Value) : "n/a")}";

    public GameOperationResult? LastOperationResult
    {
        get => _lastOperationResult;
        private set
        {
            if (SetProperty(ref _lastOperationResult, value))
            {
                OnPropertyChanged(nameof(HasLastOperationResult));
                OnPropertyChanged(nameof(LastOperationBanner));
            }
        }
    }

    public bool HasLastOperationResult => LastOperationResult is not null;

    public string LastOperationBanner => LastOperationResult is null
        ? string.Empty
        : LastOperationResult.Executed
            ? $"{LastOperationResult.Plan.Operation} completed in {LastOperationResult.Duration.TotalSeconds:F2}s — OK={LastOperationResult.BatchResult?.SucceededCount ?? 0:N0}, Failed={LastOperationResult.BatchResult?.FailedCount ?? 0:N0}, Delta={ByteFormat.FormatSignedBytes(-LastOperationResult.BytesSavedCompressedApi)} (Audit {LastOperationResult.OperationId[..8]})"
            : $"Refused / Blocked: {LastOperationResult.BlockedReason}";

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                ApplyRosterFilter();
            }
        }
    }

    public RosterFilterMode FilterMode
    {
        get => _filterMode;
        set
        {
            if (SetProperty(ref _filterMode, value))
            {
                OnPropertyChanged(nameof(IsFilterValidOnly));
                OnPropertyChanged(nameof(IsFilterAll));
                OnPropertyChanged(nameof(IsFilterCompressedOnly));
                OnPropertyChanged(nameof(IsFilterIssuesOnly));
                ApplyRosterFilter();
            }
        }
    }

    public bool IsFilterValidOnly
    {
        get => FilterMode == RosterFilterMode.ValidOnly;
        set { if (value) FilterMode = RosterFilterMode.ValidOnly; }
    }

    public bool IsFilterAll
    {
        get => FilterMode == RosterFilterMode.All;
        set { if (value) FilterMode = RosterFilterMode.All; }
    }

    public bool IsFilterCompressedOnly
    {
        get => FilterMode == RosterFilterMode.CompressedOnly;
        set { if (value) FilterMode = RosterFilterMode.CompressedOnly; }
    }

    public bool IsFilterIssuesOnly
    {
        get => FilterMode == RosterFilterMode.IssuesOnly;
        set { if (value) FilterMode = RosterFilterMode.IssuesOnly; }
    }

    public SortOption SelectedSortOption
    {
        get => _selectedSortOption;
        set
        {
            if (SetProperty(ref _selectedSortOption, value))
            {
                ApplyRosterFilter();
            }
        }
    }

    public WorkspaceTab ActiveTab
    {
        get => _activeTab;
        set
        {
            if (SetProperty(ref _activeTab, value))
            {
                OnPropertyChanged(nameof(IsInspectPlanTab));
                OnPropertyChanged(nameof(IsAuditHistoryTab));
                OnPropertyChanged(nameof(IsEnvironmentTab));
            }
        }
    }

    public bool IsInspectPlanTab
    {
        get => ActiveTab == WorkspaceTab.InspectPlan;
        set { if (value) ActiveTab = WorkspaceTab.InspectPlan; }
    }

    public bool IsAuditHistoryTab
    {
        get => ActiveTab == WorkspaceTab.AuditHistory;
        set { if (value) ActiveTab = WorkspaceTab.AuditHistory; }
    }

    public bool IsEnvironmentTab
    {
        get => ActiveTab == WorkspaceTab.Environment;
        set { if (value) ActiveTab = WorkspaceTab.Environment; }
    }

    public AlgorithmOption SelectedAlgorithm
    {
        get => _selectedAlgorithm;
        set => SetProperty(ref _selectedAlgorithm, value);
    }

    public BackendOption SelectedBackend
    {
        get => _selectedBackend;
        set => SetProperty(ref _selectedBackend, value);
    }

    public bool SkipIncompressibleExtensions
    {
        get => _skipIncompressibleExtensions;
        set => SetProperty(ref _skipIncompressibleExtensions, value);
    }

    public bool ForceRecompress
    {
        get => _forceRecompress;
        set => SetProperty(ref _forceRecompress, value);
    }

    public bool FilterHistoryBySelectedGame
    {
        get => _filterHistoryBySelectedGame;
        set
        {
            if (SetProperty(ref _filterHistoryBySelectedGame, value))
            {
                _ = RefreshHistoryAsync();
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(EngineStatusBadge));
                RaiseCommandStates();
            }
        }
    }

    public bool IsMutating
    {
        get => _isMutating;
        private set => SetProperty(ref _isMutating, value);
    }

    public double ProgressPercent
    {
        get => _progressPercent;
        private set => SetProperty(ref _progressPercent, value);
    }

    public string ProgressDetail
    {
        get => _progressDetail;
        private set => SetProperty(ref _progressDetail, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool EngineReady => Environment?.IsReady ?? false;

    public string EngineStatusBadge => IsMutating
        ? "EXECUTING"
        : IsBusy
            ? "SCANNING"
            : EngineReady
                ? "WOF READY"
                : "CHECK ENV";

    public string PrivilegeBadge => Environment is null
        ? "CHECKING"
        : (Environment.IsElevated ? "ELEVATED ADMIN" : "STANDARD USER");

    public string PrivilegeDisplay => Environment is null
        ? "Checking..."
        : (Environment.IsElevated ? "Administrator" : "Standard User");

    public string CompactHeaderStats => InspectedGameCount > 0
        ? $"{ValidGameCount:N0} installed · {TotalInspectedSavedDisplay} saved"
        : $"{ValidGameCount:N0} installed · {_lastDiscovery?.Libraries.Count ?? 0} libraries";

    public string AuditLogPathDisplay => Environment?.AuditLogPath ?? AuditLogStore.GetDefaultAuditLogPath();

    public int ValidGameCount => _allGames.Count(g => g.IsValid);
    public int IssueGameCount => _allGames.Count(g => !g.IsValid);
    public int InspectedGameCount => _allGames.Count(g => g.IsInspected);
    public long TotalInspectedSavedBytes => _allGames.Sum(g => g.SavingsBytes);
    public string TotalInspectedSavedDisplay => ByteFormat.FormatBytes(TotalInspectedSavedBytes);
    public string RosterCountSummary => $"Showing {FilteredGames.Count:N0} of {_allGames.Count:N0} manifests";

    public string HeaderSummary
    {
        get
        {
            int libCount = _lastDiscovery?.Libraries.Count ?? 0;
            return $"{libCount} Steam library(ies) · {ValidGameCount:N0} valid titles · {IssueGameCount:N0} stale/issues · Local-first MIT WOF engine";
        }
    }

    public async Task InitializeAsync()
    {
        await RefreshAllAsync().ConfigureAwait(true);
    }

    public async Task RefreshAllAsync()
    {
        using CancellationTokenSource cts = BeginOperation(mutating: false, "Discovering Steam libraries and NTFS volumes...");
        try
        {
            EnvironmentSnapshot env = _service.GetEnvironmentSnapshot();
            Environment = env;

            Volumes.Clear();
            foreach (VolumeStorageInfo vol in env.Volumes)
            {
                Volumes.Add(new VolumeInfoViewModel(vol));
            }

            SteamDiscoveryReport discovery = await _service.DiscoverSteamAsync(cts.Token).ConfigureAwait(true);
            _lastDiscovery = discovery;

            uint? previouslySelectedAppId = SelectedGame?.AppId;
            Dictionary<uint, (DirectoryInspectionSummary Inspection, CompressibilityEstimate? Estimate)> cachedInspections = _allGames
                .Where(g => g.Inspection is not null)
                .ToDictionary(g => g.AppId, g => (g.Inspection!, g.Estimate));

            _allGames.Clear();
            foreach (SteamGameEntry game in discovery.Games)
            {
                GameListItemViewModel vm = new(game);
                if (cachedInspections.TryGetValue(game.AppId, out var prev))
                {
                    vm.ApplyInspection(prev.Inspection, prev.Estimate);
                }

                _allGames.Add(vm);
            }

            Libraries.Clear();
            foreach (SteamLibraryInfo lib in discovery.Libraries)
            {
                Libraries.Add(lib);
            }

            DiscoveryDiagnostics.Clear();
            foreach (SteamDiagnostic diag in discovery.Diagnostics)
            {
                DiscoveryDiagnostics.Add(diag);
            }

            ApplyRosterFilter(previouslySelectedAppId);
            NotifyTelemetryChanged();

            await LoadHistoryInternalAsync(cts.Token).ConfigureAwait(true);
            StatusMessage = $"Discovered {ValidGameCount:N0} valid Steam games across {discovery.Libraries.Count} library(ies) ({IssueGameCount:N0} stale/diagnostics).";
            ProgressDetail = "Read-only scan complete.";
            ProgressPercent = 100;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Steam discovery cancelled.";
            ProgressDetail = "Cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Discovery failed: {ex.Message}";
            ProgressDetail = ex.Message;
        }
        finally
        {
            EndOperation(cts);
        }

        if (SelectedGame is { CanInspect: true, IsInspected: false } initialGame && !IsBusy)
        {
            await AutoInspectGameAsync(initialGame).ConfigureAwait(true);
        }
    }

    private async Task AutoInspectGameAsync(GameListItemViewModel game)
    {
        if (!game.CanInspect || game.IsInspected || string.IsNullOrWhiteSpace(game.ResolvedInstallPath))
        {
            return;
        }

        _autoInspectCts?.Cancel();
        _autoInspectCts?.Dispose();
        CancellationTokenSource cts = new();
        _autoInspectCts = cts;

        game.IsInspecting = true;
        try
        {
            DirectoryInspectionSummary summary = await _service.InspectGameStorageAsync(game.ResolvedInstallPath, cts.Token).ConfigureAwait(true);
            CompressibilityEstimate estimate = await _service.EstimateCompressibilityAsync(summary.Files, cts.Token).ConfigureAwait(true);

            if (cts.Token.IsCancellationRequested)
            {
                return;
            }

            game.ApplyInspection(summary, estimate);
            NotifyTelemetryChanged();

            // Only re-sort roster if current sort order depends on inspected values;
            // avoid jumping rows under the user's cursor while browsing alphabetically.
            if (SelectedSortOption.Mode is RosterSortMode.BestPotential or RosterSortMode.BestPercent or RosterSortMode.MostReclaimed)
            {
                ApplyRosterFilter(SelectedGame?.AppId);
            }
        }
        catch (OperationCanceledException)
        {
            // User switched selection; ignore silently.
        }
        catch (Exception)
        {
            // Keep UI responsive on inaccessible folders; manual Inspect surfaces detailed errors.
        }
        finally
        {
            game.IsInspecting = false;
            if (ReferenceEquals(_autoInspectCts, cts))
            {
                _autoInspectCts = null;
                cts.Dispose();
            }
        }
    }

    public async Task InspectSelectedGameAsync()
    {
        GameListItemViewModel? game = SelectedGame;
        if (game is null || !game.CanInspect || string.IsNullOrWhiteSpace(game.ResolvedInstallPath))
        {
            return;
        }

        using CancellationTokenSource cts = BeginOperation(mutating: false, $"Inspecting NTFS/WOF storage for {game.Name}...");
        game.IsInspecting = true;
        try
        {
            DirectoryInspectionSummary summary = await _service.InspectGameStorageAsync(game.ResolvedInstallPath, cts.Token).ConfigureAwait(true);
            ProgressDetail = $"Sampling offline compressibility for {game.Name}...";
            CompressibilityEstimate estimate = await _service.EstimateCompressibilityAsync(summary.Files, cts.Token).ConfigureAwait(true);
            game.ApplyInspection(summary, estimate);
            NotifyTelemetryChanged();
            ApplyRosterFilter(game.AppId);

            StatusMessage = $"Inspected {game.Name}: {summary.TotalEligibleFiles:N0} files, {ByteFormat.FormatBytes(summary.TotalCompressedSizeBytes)} compressed / {ByteFormat.FormatBytes(summary.TotalLogicalSizeBytes)} logical · Est. additional savings: ~{ByteFormat.FormatBytes(estimate.EstimatedReclaimableBytes)} (~{estimate.EstimatedSavingsPercent:F1}%).";
            ProgressDetail = $"Inspection & offline estimate complete for {game.Name}.";
            ProgressPercent = 100;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = $"Storage inspection cancelled for {game.Name}.";
            ProgressDetail = "Cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Inspection failed for {game.Name}: {ex.Message}";
            ProgressDetail = ex.Message;
        }
        finally
        {
            game.IsInspecting = false;
            EndOperation(cts);
        }
    }

    public async Task InspectAllValidGamesAsync()
    {
        List<GameListItemViewModel> targets = _allGames.Where(g => g.CanInspect && !string.IsNullOrWhiteSpace(g.ResolvedInstallPath)).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        using CancellationTokenSource cts = BeginOperation(mutating: false, $"Inspecting {targets.Count:N0} valid Steam titles (read-only)...");
        int completed = 0;
        int errors = 0;
        try
        {
            foreach (GameListItemViewModel game in targets)
            {
                cts.Token.ThrowIfCancellationRequested();
                game.IsInspecting = true;
                ProgressDetail = $"Inspecting {completed + 1:N0}/{targets.Count:N0}: {game.Name}...";
                try
                {
                    DirectoryInspectionSummary summary = await _service.InspectGameStorageAsync(game.ResolvedInstallPath!, cts.Token).ConfigureAwait(true);
                    CompressibilityEstimate estimate = await _service.EstimateCompressibilityAsync(summary.Files, cts.Token).ConfigureAwait(true);
                    game.ApplyInspection(summary, estimate);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    errors++;
                }
                finally
                {
                    game.IsInspecting = false;
                }

                completed++;
                ProgressPercent = Math.Clamp(completed * 100.0 / targets.Count, 0.0, 100.0);
                NotifyTelemetryChanged();
            }

            ApplyRosterFilter(SelectedGame?.AppId);
            long totalEstReclaimable = targets.Sum(g => g.EstimatedReclaimableBytes);
            StatusMessage = $"Inspected {completed:N0} titles ({errors} error(s)) · Current reclaimed: {TotalInspectedSavedDisplay} · Est. additional potential: ~{ByteFormat.FormatBytes(totalEstReclaimable)}.";
            ProgressDetail = $"Library inspection complete ({completed:N0}/{targets.Count:N0}).";
            ProgressPercent = 100;
        }
        catch (OperationCanceledException)
        {
            ApplyRosterFilter(SelectedGame?.AppId);
            StatusMessage = $"Batch inspection cancelled after {completed:N0}/{targets.Count:N0} titles.";
            ProgressDetail = "Cancelled.";
        }
        finally
        {
            EndOperation(cts);
        }
    }

    public async Task<GameOperationPlan?> RunPlanAsync(CompactOperationKind operation)
    {
        GameListItemViewModel? game = SelectedGame;
        if (game is null)
        {
            return null;
        }

        using CancellationTokenSource cts = BeginOperation(mutating: false, $"Running read-only {operation} pre-flight plan for {game.Name}...");
        try
        {
            GameOperationOptions options = BuildOptions(operation, game);
            GameOperationPlan plan = await _service.CreatePlanAsync(game.AppId, options, cts.Token).ConfigureAwait(true);
            ApplyPlan(plan);

            if (operation == CompactOperationKind.Compress && plan.PlannedFiles.Count > 0)
            {
                CompressibilityEstimate estimate = await _service.EstimateCompressibilityAsync(plan.PlannedFiles, cts.Token).ConfigureAwait(true);
                game.ApplyEstimate(estimate);
            }

            StatusMessage = plan.CanProceed
                ? $"Dry-run {operation} plan ready for {game.Name}: {plan.PlannedActionFileCount:N0} file(s) planned."
                : $"Dry-run {operation} plan BLOCKED for {game.Name}. Review pre-flight checks.";
            ProgressDetail = PlanSummaryLine;
            ProgressPercent = 100;
            return plan;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Dry-run plan cancelled.";
            ProgressDetail = "Cancelled.";
            return null;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Plan failed: {ex.Message}";
            ProgressDetail = ex.Message;
            return null;
        }
        finally
        {
            EndOperation(cts);
        }
    }

    public async Task RunConfirmedOperationAsync(CompactOperationKind operation)
    {
        GameListItemViewModel? game = SelectedGame;
        if (game is null || !game.CanInspect || string.IsNullOrWhiteSpace(game.ResolvedInstallPath))
        {
            return;
        }

        GameOperationOptions options = BuildOptions(operation, game);

        // Step 1: Always run fresh read-only pre-flight plan first.
        GameOperationPlan? plan = await RunPlanAsync(operation).ConfigureAwait(true);
        if (plan is null)
        {
            return;
        }

        if (!plan.CanProceed)
        {
            StatusMessage = $"Refused {operation} for {game.Name}: one or more pre-flight checks are BLOCKED.";
            return;
        }

        // Step 2: Explicit operator confirmation dialog (non-negotiable safety invariant).
        bool confirmed = _confirmation.ConfirmOperation(plan);
        if (!confirmed)
        {
            StatusMessage = $"{operation} cancelled by operator prior to execution. No files were modified.";
            ProgressDetail = "Operator declined confirmation.";
            return;
        }

        // Step 3: Execute with live progress & cancellation.
        using CancellationTokenSource cts = BeginOperation(mutating: true, $"{operation} in progress for {game.Name}...");
        try
        {
            Progress<CompressionProgressUpdate> progress = new(update =>
            {
                if (update.TotalFiles > 0)
                {
                    ProgressPercent = Math.Clamp(update.CompletedFiles * 100.0 / update.TotalFiles, 0.0, 100.0);
                    ProgressDetail = $"{update.CompletedFiles:N0}/{update.TotalFiles:N0} ({ProgressPercent:F0}%) — {update.CurrentRelativePath}";
                }
            });

            GameOperationResult result = await _service.ExecuteOperationAsync(
                game.AppId,
                options,
                explicitOperatorConfirmed: true,
                progress: progress,
                cancellationToken: cts.Token).ConfigureAwait(true);

            LastOperationResult = result;
            ApplyPlan(result.Plan);

            // Re-inspect post-operation state and reload local audit log.
            DirectoryInspectionSummary updated = await _service.InspectGameStorageAsync(game.ResolvedInstallPath, cts.Token).ConfigureAwait(true);
            CompressibilityEstimate updatedEstimate = await _service.EstimateCompressibilityAsync(updated.Files, cts.Token).ConfigureAwait(true);
            game.ApplyInspection(updated, updatedEstimate);
            NotifyTelemetryChanged();
            ApplyRosterFilter(game.AppId);
            await LoadHistoryInternalAsync(cts.Token).ConfigureAwait(true);

            StatusMessage = LastOperationBanner;
            ProgressDetail = LastOperationBanner;
            ProgressPercent = 100;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = $"{operation} cancelled for {game.Name}. Re-inspecting partial state...";
            ProgressDetail = "Cancelled by user.";
            try
            {
                DirectoryInspectionSummary updated = await _service.InspectGameStorageAsync(game.ResolvedInstallPath, CancellationToken.None).ConfigureAwait(true);
                game.ApplyInspection(updated);
                NotifyTelemetryChanged();
            }
            catch (Exception)
            {
                // Best effort post-cancel refresh.
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"{operation} error for {game.Name}: {ex.Message}";
            ProgressDetail = ex.Message;
        }
        finally
        {
            EndOperation(cts);
        }
    }

    public async Task RefreshHistoryAsync()
    {
        if (IsBusy)
        {
            return;
        }

        using CancellationTokenSource cts = BeginOperation(mutating: false, "Loading local audit log...");
        try
        {
            await LoadHistoryInternalAsync(cts.Token).ConfigureAwait(true);
            StatusMessage = $"Loaded {AuditHistory.Count:N0} local audit record(s).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to load audit history: {ex.Message}";
        }
        finally
        {
            EndOperation(cts);
        }
    }

    private async Task LoadHistoryInternalAsync(CancellationToken cancellationToken)
    {
        uint? filterAppId = FilterHistoryBySelectedGame ? SelectedGame?.AppId : null;
        IReadOnlyList<AuditLogRecord> records = await _service.LoadAuditHistoryAsync(100, filterAppId, cancellationToken).ConfigureAwait(true);
        AuditHistory.Clear();
        foreach (AuditLogRecord rec in records)
        {
            AuditHistory.Add(new AuditHistoryItemViewModel(rec));
        }
    }

    private GameOperationOptions BuildOptions(CompactOperationKind operation, GameListItemViewModel game) =>
        new(
            Operation: operation,
            Backend: SelectedBackend.Backend,
            Algorithm: SelectedAlgorithm.Algorithm,
            Force: operation == CompactOperationKind.Compress && ForceRecompress,
            SkipIncompressibleExtensions: operation == CompactOperationKind.Compress && SkipIncompressibleExtensions,
            TargetLibraryPath: game.LibraryPath);

    private void ApplyPlan(GameOperationPlan plan)
    {
        CurrentPlan = plan;
        PlanChecks.Clear();
        foreach (PreflightCheckResult check in plan.PreflightChecks)
        {
            PlanChecks.Add(new PreflightCheckItemViewModel(check.Code, check.Status, check.Message));
        }
    }

    private void ApplyRosterFilter(uint? preserveAppId = null)
    {
        uint? targetId = preserveAppId ?? SelectedGame?.AppId;
        string query = SearchQuery.Trim();

        IEnumerable<GameListItemViewModel> filtered = _allGames;

        filtered = FilterMode switch
        {
            RosterFilterMode.ValidOnly => filtered.Where(g => g.IsValid),
            RosterFilterMode.CompressedOnly => filtered.Where(g => g.HasWofCompression),
            RosterFilterMode.IssuesOnly => filtered.Where(g => !g.IsValid),
            _ => filtered,
        };

        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(g =>
                g.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                g.AppId.ToString().Contains(query, StringComparison.OrdinalIgnoreCase) ||
                g.LibraryPath.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        IOrderedEnumerable<GameListItemViewModel> orderedQuery = SelectedSortOption.Mode switch
        {
            RosterSortMode.LargestFirst => filtered
                .OrderByDescending(g => g.LogicalBytes)
                .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase),
            RosterSortMode.BestPotential => filtered
                .OrderByDescending(g => g.IsInspected)
                .ThenByDescending(g => g.EstimatedReclaimableBytes)
                .ThenByDescending(g => g.LogicalBytes)
                .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase),
            RosterSortMode.BestPercent => filtered
                .OrderByDescending(g => g.IsInspected)
                .ThenByDescending(g => g.EstimatedSavingsPercent)
                .ThenByDescending(g => g.EstimatedReclaimableBytes)
                .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase),
            RosterSortMode.MostReclaimed => filtered
                .OrderByDescending(g => g.SavingsBytes > 0)
                .ThenByDescending(g => g.SavingsBytes)
                .ThenByDescending(g => g.LogicalBytes)
                .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase),
            _ => filtered
                .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase),
        };

        List<GameListItemViewModel> ordered = orderedQuery.ToList();

        FilteredGames.Clear();
        foreach (GameListItemViewModel item in ordered)
        {
            FilteredGames.Add(item);
        }

        if (targetId.HasValue)
        {
            GameListItemViewModel? match = FilteredGames.FirstOrDefault(g => g.AppId == targetId.Value);
            if (!ReferenceEquals(match, SelectedGame))
            {
                SelectedGame = match ?? FilteredGames.FirstOrDefault();
            }
        }
        else if (SelectedGame is null && FilteredGames.Count > 0)
        {
            SelectedGame = FilteredGames[0];
        }

        OnPropertyChanged(nameof(RosterCountSummary));
    }

    private void CancelActiveOperation()
    {
        try
        {
            _activeOperationCts?.Cancel();
            StatusMessage = "Cancellation requested...";
        }
        catch (ObjectDisposedException)
        {
            // Already completed.
        }
    }

    private void OpenSelectedGameFolder()
    {
        if (SelectedGame?.ResolvedInstallPath is string path)
        {
            _service.OpenFolderInExplorer(path);
        }
    }

    private CancellationTokenSource BeginOperation(bool mutating, string detail)
    {
        CancellationTokenSource cts = new();
        _activeOperationCts = cts;
        IsMutating = mutating;
        IsBusy = true;
        ProgressPercent = 0;
        ProgressDetail = detail;
        StatusMessage = detail;
        return cts;
    }

    private void EndOperation(CancellationTokenSource cts)
    {
        if (ReferenceEquals(_activeOperationCts, cts))
        {
            _activeOperationCts = null;
        }

        IsMutating = false;
        IsBusy = false;
    }

    private void NotifyTelemetryChanged()
    {
        OnPropertyChanged(nameof(ValidGameCount));
        OnPropertyChanged(nameof(IssueGameCount));
        OnPropertyChanged(nameof(InspectedGameCount));
        OnPropertyChanged(nameof(TotalInspectedSavedBytes));
        OnPropertyChanged(nameof(TotalInspectedSavedDisplay));
        OnPropertyChanged(nameof(HeaderSummary));
        OnPropertyChanged(nameof(CompactHeaderStats));
    }

    private void RaiseCommandStates()
    {
        RefreshAllCommand.RaiseCanExecuteChanged();
        InspectAllValidGamesCommand.RaiseCanExecuteChanged();
        InspectSelectedGameCommand.RaiseCanExecuteChanged();
        DryRunPlanCommand.RaiseCanExecuteChanged();
        DryRunRestorePlanCommand.RaiseCanExecuteChanged();
        CompressSelectedGameCommand.RaiseCanExecuteChanged();
        RestoreSelectedGameCommand.RaiseCanExecuteChanged();
        RefreshHistoryCommand.RaiseCanExecuteChanged();
        CancelOperationCommand.RaiseCanExecuteChanged();
        OpenGameFolderCommand.RaiseCanExecuteChanged();
    }
}
