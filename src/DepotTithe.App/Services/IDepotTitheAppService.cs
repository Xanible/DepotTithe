using DepotTithe.Core.Compression;
using DepotTithe.Core.Operations;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;

namespace DepotTithe.App.Services;

public sealed record EnvironmentSnapshot(
    string OperatingSystem,
    string Architecture,
    string DotNetRuntime,
    bool IsElevated,
    bool WofApiAvailable,
    string WofApiDetail,
    bool CompactExeAvailable,
    string CompactExePath,
    string AuditLogPath,
    IReadOnlyList<VolumeStorageInfo> Volumes)
{
    public bool IsReady => WofApiAvailable && CompactExeAvailable && Volumes.Any(v => v.IsNtfs && v.SupportsFileCompression);
}

public interface IOperationConfirmationService
{
    bool ConfirmOperation(GameOperationPlan plan);
}

public interface IDepotTitheAppService
{
    EnvironmentSnapshot GetEnvironmentSnapshot();

    Task<SteamDiscoveryReport> DiscoverSteamAsync(CancellationToken cancellationToken = default);

    Task<DirectoryInspectionSummary> InspectGameStorageAsync(
        string installPath,
        CancellationToken cancellationToken = default);

    Task<CompressibilityEstimate> EstimateCompressibilityAsync(
        IReadOnlyList<FileStorageSnapshot> files,
        CancellationToken cancellationToken = default);

    Task<GameOperationPlan> CreatePlanAsync(
        uint appId,
        GameOperationOptions options,
        CancellationToken cancellationToken = default);

    Task<GameOperationResult> ExecuteOperationAsync(
        uint appId,
        GameOperationOptions options,
        bool explicitOperatorConfirmed,
        IProgress<CompressionProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AuditLogRecord>> LoadAuditHistoryAsync(
        int maxCount = 100,
        uint? filterAppId = null,
        CancellationToken cancellationToken = default);

    void OpenFolderInExplorer(string directoryPath);
}
