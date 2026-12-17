using DepotTithe.Core.Compression;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;

namespace DepotTithe.Core.Operations;

public enum PreflightCheckStatus
{
    Passed = 0,
    Warning = 1,
    Blocked = 2,
}

public sealed record PreflightCheckResult(
    string Code,
    PreflightCheckStatus Status,
    string Message);

public sealed record RunningProcessInfo(
    int ProcessId,
    string ProcessName,
    string ExecutablePath);

public sealed record RunningProcessCheckResult(
    bool IsSteamRunning,
    IReadOnlyList<RunningProcessInfo> ProcessesInTargetDirectory);

public interface IRunningProcessGuard
{
    RunningProcessCheckResult InspectRunningProcesses(string targetDirectory);
}

public static class IncompressibleExtensionPolicy
{
    private static readonly HashSet<string> KnownIncompressibleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".gz", ".bz2", ".xz", ".zst",
        ".mp4", ".mkv", ".webm", ".bik", ".bk2", ".m4v",
        ".mp3", ".ogg", ".opus", ".aac", ".m4a",
        ".jpg", ".jpeg", ".png", ".webp", ".avif",
    };

    public static IReadOnlyCollection<string> Extensions => KnownIncompressibleExtensions;

    public static bool IsKnownIncompressible(string path)
    {
        string ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && KnownIncompressibleExtensions.Contains(ext);
    }
}

public sealed record GameOperationOptions(
    CompactOperationKind Operation = CompactOperationKind.Compress,
    CompressionBackendKind Backend = CompressionBackendKind.WofNative,
    WofCompressionAlgorithm Algorithm = WofCompressionAlgorithm.Lzx,
    bool Force = false,
    bool SkipIncompressibleExtensions = false,
    int? MaxConcurrency = null,
    string? ExplicitSteamRoot = null,
    string? TargetLibraryPath = null,
    long MinimumHeadroomBytes = 256L * 1024 * 1024);

public sealed record GameOperationPlan(
    CompactOperationKind Operation,
    uint RequestedAppId,
    SteamGameEntry? Game,
    CompressionBackendKind Backend,
    WofCompressionAlgorithm Algorithm,
    bool Force,
    bool SkipIncompressibleExtensions,
    VolumeStorageInfo? Volume,
    IReadOnlyList<PreflightCheckResult> PreflightChecks,
    IReadOnlyList<FileStorageSnapshot> PlannedFiles,
    IReadOnlyList<FileStorageSnapshot> ExcludedByExtensionFiles,
    IReadOnlyList<SkippedEntry> SkippedEntries,
    int TotalInspectedFiles,
    int AlreadyInDesiredStateCount,
    long CurrentLogicalBytes,
    long CurrentCompressedBytes,
    long CurrentAllocationBytes,
    long RequiredFreeSpaceBytes,
    long? AvailableFreeSpaceBytes)
{
    public bool CanProceed => PreflightChecks.All(c => c.Status != PreflightCheckStatus.Blocked);
    public int PlannedActionFileCount => PlannedFiles.Count;
    public int ExcludedByExtensionCount => ExcludedByExtensionFiles.Count;
    public int SkippedBySafetyCount => SkippedEntries.Count;
}

public sealed record GameOperationResult(
    string OperationId,
    DateTimeOffset StartedUtc,
    DateTimeOffset CompletedUtc,
    TimeSpan Duration,
    GameOperationPlan Plan,
    bool Executed,
    string? BlockedReason,
    CompactBatchResult? BatchResult,
    long AfterLogicalBytes,
    long AfterCompressedBytes,
    long AfterAllocationBytes,
    string? AuditLogPath)
{
    public long BytesSavedCompressedApi => Plan.CurrentCompressedBytes - AfterCompressedBytes;
    public long BytesSavedAllocation => Plan.CurrentAllocationBytes - AfterAllocationBytes;
}

public sealed record AuditLogRecord(
    int SchemaVersion,
    string OperationId,
    DateTimeOffset TimestampUtc,
    CompactOperationKind Operation,
    uint AppId,
    string GameName,
    string InstallPath,
    string LibraryPath,
    string? BuildId,
    CompressionBackendKind Backend,
    WofCompressionAlgorithm Algorithm,
    bool Force,
    bool SkipIncompressibleExtensions,
    int PlannedFiles,
    int SucceededFiles,
    int FailedFiles,
    int SkippedSafetyEntries,
    int ExcludedExtensionFiles,
    long LogicalBytesBefore,
    long CompressedBytesBefore,
    long CompressedBytesAfter,
    long AllocationBytesBefore,
    long AllocationBytesAfter,
    long DurationMs,
    IReadOnlyList<string> ErrorSamples);
