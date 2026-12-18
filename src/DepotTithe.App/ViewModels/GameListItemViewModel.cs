using DepotTithe.App.Formatting;
using DepotTithe.App.Mvvm;
using DepotTithe.Core.Operations;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;

namespace DepotTithe.App.ViewModels;

public sealed class GameListItemViewModel : ObservableObject
{
    private DirectoryInspectionSummary? _inspection;
    private bool _isInspecting;

    public GameListItemViewModel(SteamGameEntry entry)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
    }

    public SteamGameEntry Entry { get; }
    public uint AppId => Entry.AppId;
    public string Name => Entry.Name;
    public string LibraryPath => Entry.LibraryPath;
    public string? ResolvedInstallPath => Entry.ResolvedInstallPath;
    public string ManifestPath => Entry.ManifestPath;
    public string BuildIdDisplay => Entry.BuildId ?? "n/a";
    public string StateFlagsDisplay => Entry.StateFlags?.ToString() ?? "n/a";
    public SteamGameStatus Status => Entry.Status;
    public bool IsValid => Entry.Status is SteamGameStatus.Valid or SteamGameStatus.DuplicateAppId;
    public bool CanInspect => IsValid && !string.IsNullOrWhiteSpace(ResolvedInstallPath) && !Entry.IsInstallDirReparsePoint;

    public string LibraryShortLabel
    {
        get
        {
            string? root = System.IO.Path.GetPathRoot(LibraryPath);
            return string.IsNullOrWhiteSpace(root) ? LibraryPath : root.TrimEnd('\\');
        }
    }

    public string ManifestSizeDisplay =>
        Entry.ManifestInstalledSizeBytes.HasValue
            ? ByteFormat.FormatBytes(Entry.ManifestInstalledSizeBytes.Value)
            : "n/a";

    public DirectoryInspectionSummary? Inspection
    {
        get => _inspection;
        private set
        {
            if (SetProperty(ref _inspection, value))
            {
                NotifyInspectionChanged();
            }
        }
    }

    public bool IsInspecting
    {
        get => _isInspecting;
        set
        {
            if (SetProperty(ref _isInspecting, value))
            {
                OnPropertyChanged(nameof(RosterBadgeText));
            }
        }
    }

    public bool IsInspected => Inspection is not null;
    public bool HasWofCompression => (Inspection?.WofCompressedFileCount ?? 0) > 0;

    public long LogicalBytes => Inspection?.TotalLogicalSizeBytes ?? Entry.ManifestInstalledSizeBytes ?? 0;
    public long CompressedBytes => Inspection?.TotalCompressedSizeBytes ?? LogicalBytes;
    public long AllocationBytes => Inspection?.TotalStreamAllocationBytes ?? LogicalBytes;
    public long DataStreamAllocationBytes => Inspection?.TotalDataStreamAllocationBytes ?? LogicalBytes;
    public long SavingsBytes => IsInspected ? Math.Max(0, LogicalBytes - CompressedBytes) : 0;
    public double SavingsRatio => IsInspected && LogicalBytes > 0 ? (double)SavingsBytes / LogicalBytes : 0.0;
    public double CompressedFillPercent => IsInspected && LogicalBytes > 0
        ? Math.Clamp((double)CompressedBytes / LogicalBytes * 100.0, 0.0, 100.0)
        : 100.0;

    public string LogicalSizeDisplay => IsInspected ? ByteFormat.FormatBytes(LogicalBytes) : "Not inspected";
    public string CompressedSizeDisplay => IsInspected ? ByteFormat.FormatBytes(CompressedBytes) : "Not inspected";
    public string AllocationSizeDisplay => IsInspected ? ByteFormat.FormatBytes(AllocationBytes) : "Not inspected";
    public string SavingsDisplay => IsInspected
        ? (SavingsBytes > 0 ? $"{ByteFormat.FormatBytes(SavingsBytes)} ({ByteFormat.FormatPercent(SavingsRatio)})" : "0 B (0.0%)")
        : "Not inspected";

    public string FileBreakdownDisplay => Inspection is null
        ? "Run Read-Only Inspection to measure live NTFS/WOF state."
        : $"{Inspection.TotalEligibleFiles:N0} files · {Inspection.WofCompressedFileCount:N0} WOF · {Inspection.NtfsClassicCompressedFileCount:N0} Classic · {Inspection.UncompressedFileCount:N0} Uncompressed · {Inspection.SkippedEntries.Count:N0} Skipped";

    public string RosterSizeDisplay => IsInspected
        ? (SavingsBytes > 0
            ? $"{ByteFormat.FormatBytes(CompressedBytes)} / {ByteFormat.FormatBytes(LogicalBytes)}"
            : ByteFormat.FormatBytes(LogicalBytes))
        : ManifestSizeDisplay;

    public string RosterBadgeText
    {
        get
        {
            if (IsInspecting)
            {
                return "SCANNING";
            }

            if (!IsValid)
            {
                return Status switch
                {
                    SteamGameStatus.MissingInstallDirectory => "STALE",
                    SteamGameStatus.ReparsePointInstallDirectory => "REPARSE",
                    SteamGameStatus.InvalidInstallPath => "INVALID",
                    SteamGameStatus.InaccessibleInstallDirectory => "LOCKED",
                    SteamGameStatus.MalformedManifest => "MALFORMED",
                    _ => "ISSUE",
                };
            }

            if (!IsInspected)
            {
                return "READY";
            }

            return SavingsBytes > 0
                ? $"-{ByteFormat.FormatPercent(SavingsRatio)}"
                : "UNCOMP";
        }
    }

    public string RosterBadgeKind
    {
        get
        {
            if (!IsValid)
            {
                return Status == SteamGameStatus.MissingInstallDirectory ? "Warning" : "Danger";
            }

            if (IsInspected && SavingsBytes > 0)
            {
                return "Success";
            }

            return "Neutral";
        }
    }

    public void ApplyInspection(DirectoryInspectionSummary summary)
    {
        Inspection = summary;
    }

    private void NotifyInspectionChanged()
    {
        OnPropertyChanged(nameof(IsInspected));
        OnPropertyChanged(nameof(HasWofCompression));
        OnPropertyChanged(nameof(LogicalBytes));
        OnPropertyChanged(nameof(CompressedBytes));
        OnPropertyChanged(nameof(AllocationBytes));
        OnPropertyChanged(nameof(DataStreamAllocationBytes));
        OnPropertyChanged(nameof(SavingsBytes));
        OnPropertyChanged(nameof(SavingsRatio));
        OnPropertyChanged(nameof(CompressedFillPercent));
        OnPropertyChanged(nameof(LogicalSizeDisplay));
        OnPropertyChanged(nameof(CompressedSizeDisplay));
        OnPropertyChanged(nameof(AllocationSizeDisplay));
        OnPropertyChanged(nameof(SavingsDisplay));
        OnPropertyChanged(nameof(FileBreakdownDisplay));
        OnPropertyChanged(nameof(RosterSizeDisplay));
        OnPropertyChanged(nameof(RosterBadgeText));
        OnPropertyChanged(nameof(RosterBadgeKind));
    }
}

public sealed record PreflightCheckItemViewModel(
    string Code,
    PreflightCheckStatus Status,
    string Message)
{
    public string StatusBadge => Status.ToString().ToUpperInvariant();
}

public sealed record AuditHistoryItemViewModel(AuditLogRecord Record)
{
    public string TimestampDisplay => Record.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string OperationDisplay => Record.Operation == Core.Compression.CompactOperationKind.Compress ? "COMPRESS" : "RESTORE";
    public uint AppId => Record.AppId;
    public string GameName => Record.GameName;
    public string EngineDisplay => $"{Record.Backend} / {Record.Algorithm}";
    public string FilesDisplay => $"{Record.SucceededFiles:N0} OK / {Record.FailedFiles:N0} Fail";
    public string SizeTransitionDisplay => $"{ByteFormat.FormatBytes(Record.CompressedBytesBefore)} -> {ByteFormat.FormatBytes(Record.CompressedBytesAfter)}";
    public string DeltaDisplay => ByteFormat.FormatSignedBytes(Record.CompressedBytesAfter - Record.CompressedBytesBefore);
    public string DurationDisplay => Record.DurationMs >= 1000 ? $"{Record.DurationMs / 1000.0:F2} s" : $"{Record.DurationMs} ms";
    public bool HasFailures => Record.FailedFiles > 0;
}

public sealed record VolumeInfoViewModel(VolumeStorageInfo Volume)
{
    public string RootPath => Volume.RootPath;
    public string FileSystemSummary => $"{Volume.FileSystemName} · Cluster {Volume.ClusterSizeBytes:N0} B · Compression {(Volume.SupportsFileCompression ? "Yes" : "No")}";
    public string SpaceDisplay => $"{ByteFormat.FormatBytes(Volume.AvailableBytes)} free / {ByteFormat.FormatBytes(Volume.TotalBytes)}";
    public double UsedPercent => Volume.TotalBytes > 0
        ? Math.Clamp((double)(Volume.TotalBytes - Volume.AvailableBytes) / Volume.TotalBytes * 100.0, 0.0, 100.0)
        : 0.0;
}
