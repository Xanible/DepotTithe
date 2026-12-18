using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using DepotTithe.Core.Compression;
using DepotTithe.Core.Operations;
using DepotTithe.Core.Safety;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;
using DepotTithe.Windows.Compression;
using DepotTithe.Windows.Safety;
using DepotTithe.Windows.Steam;
using DepotTithe.Windows.Storage;

namespace DepotTithe.App.Services;

public sealed class WindowsDepotTitheAppService : IDepotTitheAppService
{
    private readonly WindowsFileInspector _inspector;
    private readonly CompactExeBackend _compactBackend;
    private readonly WofNativeBackend _wofBackend;
    private readonly SteamDiscoveryService _discovery;
    private readonly GameCompressionCoordinator _coordinator;
    private readonly AuditLogStore _auditStore;

    public WindowsDepotTitheAppService(string? customAuditLogPath = null)
    {
        _inspector = new WindowsFileInspector();
        _compactBackend = new CompactExeBackend(_inspector);
        _wofBackend = new WofNativeBackend(_inspector);
        _discovery = new SteamDiscoveryService(new WindowsSteamEnvironmentReader(_inspector));
        _auditStore = new AuditLogStore(customAuditLogPath);

        _coordinator = new GameCompressionCoordinator(
            _discovery,
            _inspector,
            new WindowsRunningProcessGuard(),
            kind => kind == CompressionBackendKind.WofNative ? _wofBackend : _compactBackend,
            _auditStore);
    }

    public EnvironmentSnapshot GetEnvironmentSnapshot()
    {
        bool wofAvailable = _inspector.IsWofApiAvailable(out string wofDetail);
        bool compactAvailable = _compactBackend.IsCompactExecutableAvailable();

        List<VolumeStorageInfo> volumes = [];
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady)
            {
                continue;
            }

            VolumeStorageInfo? info = _inspector.InspectVolume(drive.RootDirectory.FullName);
            if (info is not null)
            {
                volumes.Add(info);
            }
        }

        return new EnvironmentSnapshot(
            OperatingSystem: RuntimeInformation.OSDescription,
            Architecture: RuntimeInformation.OSArchitecture.ToString(),
            DotNetRuntime: RuntimeInformation.FrameworkDescription,
            IsElevated: IsCurrentProcessElevated(),
            WofApiAvailable: wofAvailable,
            WofApiDetail: wofDetail,
            CompactExeAvailable: compactAvailable,
            CompactExePath: _compactBackend.CompactExecutablePath,
            AuditLogPath: _auditStore.LogFilePath,
            Volumes: volumes);
    }

    public Task<SteamDiscoveryReport> DiscoverSteamAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => _discovery.Discover(), cancellationToken);

    public Task<DirectoryInspectionSummary> InspectGameStorageAsync(
        string installPath,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => _inspector.InspectDirectory(installPath, cancellationToken), cancellationToken);

    public Task<CompressibilityEstimate> EstimateCompressibilityAsync(
        IReadOnlyList<FileStorageSnapshot> files,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => CompressibilityEstimator.Estimate(files, cancellationToken), cancellationToken);

    public Task<GameOperationPlan> CreatePlanAsync(
        uint appId,
        GameOperationOptions options,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => _coordinator.CreatePlan(appId, options, cancellationToken), cancellationToken);

    public Task<GameOperationResult> ExecuteOperationAsync(
        uint appId,
        GameOperationOptions options,
        bool explicitOperatorConfirmed,
        IProgress<CompressionProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(
            () => _coordinator.ExecuteAsync(appId, options, explicitOperatorConfirmed, progress, cancellationToken),
            cancellationToken);

    public Task<IReadOnlyList<AuditLogRecord>> LoadAuditHistoryAsync(
        int maxCount = 100,
        uint? filterAppId = null,
        CancellationToken cancellationToken = default) =>
        _auditStore.ReadRecentAsync(maxCount, filterAppId, cancellationToken);

    public void OpenFolderInExplorer(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return;
        }

        string normalized = PathSafety.NormalizePath(directoryPath);
        if (!Directory.Exists(normalized))
        {
            return;
        }

        string explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        ProcessStartInfo psi = new()
        {
            FileName = explorerPath,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(normalized);
        Process.Start(psi);
    }

    private static bool IsCurrentProcessElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        WindowsPrincipal principal = new(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }
}
