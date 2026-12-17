namespace DepotTithe.Core.Storage;

public enum WofCompressionAlgorithm
{
    None = 0,
    Xpress4K = 1,
    Lzx = 2,
    Xpress8K = 3,
    Xpress16K = 4,
    Unknown = 99,
}

public enum CompressionBackingKind
{
    Uncompressed = 0,
    NtfsClassic = 1,
    WofFileProvider = 2,
    WofWimProvider = 3,
    WofOtherProvider = 4,
    BothNtfsAndWof = 5,
}

public enum ReparsePointClassification
{
    None = 0,
    WofOverlay = 1,
    MountPointOrJunction = 2,
    SymbolicLink = 3,
    OtherUnapproved = 4,
}

public enum TraversalSkipReason
{
    None = 0,
    DirectoryReparsePoint = 1,
    FileReparsePoint = 2,
    MultipleHardLinks = 3,
    AccessDenied = 4,
    OutsideApprovedRoot = 5,
    NotRegularFile = 6,
    InspectionFailed = 7,
}

public sealed record FileStorageSnapshot(
    string FullPath,
    string RelativePath,
    FileAttributes Attributes,
    bool IsHidden,
    bool IsSystem,
    bool IsReadOnly,
    bool IsSparse,
    bool HasNtfsCompressedAttribute,
    ReparsePointClassification ReparseClassification,
    uint ReparseTag,
    uint HardLinkCount,
    uint VolumeSerialNumber,
    ulong FileIndex,
    long LogicalSizeBytes,
    long? CompressedSizeBytes,
    long? DataStreamAllocationBytes,
    long? TotalStreamAllocationBytes,
    int StreamCount,
    bool HasWofCompressedDataStream,
    CompressionBackingKind BackingKind,
    uint? WofProvider,
    WofCompressionAlgorithm WofAlgorithm,
    uint? WofInfoBufferLength,
    TraversalSkipReason SkipReason = TraversalSkipReason.None,
    string? DiagnosticMessage = null)
{
    public bool IsEligibleForMutation => SkipReason == TraversalSkipReason.None;

    public bool IsWofCompressed =>
        BackingKind is CompressionBackingKind.WofFileProvider or CompressionBackingKind.BothNtfsAndWof;
}

public sealed record SkippedEntry(
    string FullPath,
    string RelativePath,
    bool IsDirectory,
    TraversalSkipReason Reason,
    uint ReparseTag,
    uint HardLinkCount,
    string Detail);

public sealed record VolumeStorageInfo(
    string RootPath,
    string FileSystemName,
    long ClusterSizeBytes,
    bool SupportsFileCompression,
    long TotalBytes,
    long FreeBytes,
    long AvailableBytes)
{
    public bool IsNtfs => string.Equals(FileSystemName, "NTFS", StringComparison.OrdinalIgnoreCase);
}

public sealed record DirectoryInspectionSummary(
    string RootPath,
    VolumeStorageInfo? Volume,
    IReadOnlyList<FileStorageSnapshot> Files,
    IReadOnlyList<SkippedEntry> SkippedEntries)
{
    public int TotalEligibleFiles => Files.Count;
    public long TotalLogicalSizeBytes => Files.Sum(f => f.LogicalSizeBytes);
    public long TotalCompressedSizeBytes => Files.Sum(f => f.CompressedSizeBytes ?? f.LogicalSizeBytes);
    public long TotalDataStreamAllocationBytes => Files.Sum(f => f.DataStreamAllocationBytes ?? 0);
    public long TotalStreamAllocationBytes => Files.Sum(f => f.TotalStreamAllocationBytes ?? 0);
    public int WofCompressedFileCount => Files.Count(f => f.IsWofCompressed);
    public int NtfsClassicCompressedFileCount => Files.Count(f => f.BackingKind == CompressionBackingKind.NtfsClassic);
    public int UncompressedFileCount => Files.Count(f => f.BackingKind == CompressionBackingKind.Uncompressed);
    public int SkippedReparsePointCount => SkippedEntries.Count(s => s.Reason is TraversalSkipReason.DirectoryReparsePoint or TraversalSkipReason.FileReparsePoint);
    public int SkippedHardLinkCount => SkippedEntries.Count(s => s.Reason == TraversalSkipReason.MultipleHardLinks);
    public int SkippedAccessDeniedCount => SkippedEntries.Count(s => s.Reason == TraversalSkipReason.AccessDenied);
    public int SkippedOtherCount => SkippedEntries.Count(s => s.Reason is TraversalSkipReason.OutsideApprovedRoot or TraversalSkipReason.NotRegularFile or TraversalSkipReason.InspectionFailed);
}
