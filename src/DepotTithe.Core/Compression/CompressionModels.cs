using DepotTithe.Core.Storage;

namespace DepotTithe.Core.Compression;

public enum CompactOperationKind
{
    Compress = 0,
    Decompress = 1,
}

public sealed record CompactExecutionOptions(
    WofCompressionAlgorithm Algorithm = WofCompressionAlgorithm.Lzx,
    bool Force = false,
    bool IncludeHiddenAndSystem = true,
    bool IgnoreErrors = true,
    TimeSpan? PerFileTimeout = null);

public sealed record CompactFileResult(
    string FullPath,
    string RelativePath,
    CompactOperationKind Operation,
    bool Succeeded,
    int ExitCode,
    TimeSpan Duration,
    FileStorageSnapshot? Before,
    FileStorageSnapshot? After,
    string StandardOutput,
    string StandardError,
    string? ErrorMessage = null);

public sealed record CompactBatchResult(
    string ApprovedRoot,
    CompactOperationKind Operation,
    WofCompressionAlgorithm Algorithm,
    bool Force,
    TimeSpan TotalDuration,
    IReadOnlyList<CompactFileResult> FileResults,
    IReadOnlyList<SkippedEntry> SkippedEntries,
    long? VolumeFreeBytesBefore,
    long? VolumeFreeBytesAfter)
{
    public int SucceededCount => FileResults.Count(r => r.Succeeded);
    public int FailedCount => FileResults.Count(r => !r.Succeeded);
    public int SkippedCount => SkippedEntries.Count;
}
