using DepotTithe.App.Formatting;
using DepotTithe.App.Mvvm;
using DepotTithe.Core.Operations;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;

namespace DepotTithe.App.ViewModels;

public sealed class GameListItemViewModel : ObservableObject
{
    private DirectoryInspectionSummary? _inspection;
    private CompressibilityEstimate? _estimate;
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
    public long EstimatedReclaimableBytes => Estimate?.EstimatedReclaimableBytes ?? 0;

    /// <summary>
    /// True when a title has WOF-compressed files AND still has substantial uncompressed reclaimable bytes
    /// (for example after a Steam game patch decompressed updated files).
    /// </summary>
    public bool IsPartiallyCompressed =>
        HasWofCompression &&
        Estimate is
        {
            Verdict: CompressibilityVerdict.HighPotential or CompressibilityVerdict.ModeratePotential,
            EstimatedReclaimableBytes: >= 10L * 1024 * 1024,
        };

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

            if (IsPartiallyCompressed)
            {
                return "PARTIAL";
            }

            if (SavingsBytes > 0)
            {
                return $"-{ByteFormat.FormatPercent(SavingsRatio)}";
            }

            if (Estimate is not null)
            {
                return Estimate.Verdict switch
                {
                    CompressibilityVerdict.HighPotential => $"EST ~{Estimate.EstimatedSavingsPercent:F0}%",
                    CompressibilityVerdict.ModeratePotential => $"EST ~{Estimate.EstimatedSavingsPercent:F0}%",
                    CompressibilityVerdict.LowPotential => $"LOW ~{Estimate.EstimatedSavingsPercent:F0}%",
                    _ => "UNCOMP",
                };
            }

            return "UNCOMP";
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

            if (IsPartiallyCompressed)
            {
                return "Warning";
            }

            if (IsInspected && SavingsBytes > 0)
            {
                return "Success";
            }

            if (Estimate is not null)
            {
                return Estimate.Verdict switch
                {
                    CompressibilityVerdict.HighPotential => "Success",
                    CompressibilityVerdict.LowPotential => "Warning",
                    _ => "Neutral",
                };
            }

            return "Neutral";
        }
    }

    public CompressibilityEstimate? Estimate
    {
        get => _estimate;
        private set
        {
            if (SetProperty(ref _estimate, value))
            {
                OnPropertyChanged(nameof(HasEstimate));
                OnPropertyChanged(nameof(EstimatedReclaimableBytes));
                OnPropertyChanged(nameof(IsPartiallyCompressed));
                OnPropertyChanged(nameof(EstimateVerdictBadge));
                OnPropertyChanged(nameof(EstimateVerdictKind));
                OnPropertyChanged(nameof(EstimateHeadline));
                OnPropertyChanged(nameof(EstimateSummary));
                OnPropertyChanged(nameof(EstimateCoverageDetail));
                OnPropertyChanged(nameof(RosterBadgeText));
                OnPropertyChanged(nameof(RosterBadgeKind));
            }
        }
    }

    public bool HasEstimate => Estimate is not null;

    public string EstimateVerdictBadge => Estimate?.Verdict switch
    {
        CompressibilityVerdict.HighPotential => "HIGH POTENTIAL",
        CompressibilityVerdict.ModeratePotential => "MODERATE",
        CompressibilityVerdict.LowPotential => "LOW POTENTIAL",
        CompressibilityVerdict.AlreadyCompressed => "ALREADY WOF",
        _ => "NO SAMPLE",
    };

    public string EstimateVerdictKind => Estimate?.Verdict switch
    {
        CompressibilityVerdict.HighPotential => "Success",
        CompressibilityVerdict.AlreadyCompressed => "Success",
        CompressibilityVerdict.ModeratePotential => "Neutral",
        CompressibilityVerdict.LowPotential => "Warning",
        _ => "Neutral",
    };

    public string EstimateHeadline => Estimate is null
        ? string.Empty
        : Estimate.Verdict == CompressibilityVerdict.AlreadyCompressed
            ? "Already WOF-compressed"
            : $"~{ByteFormat.FormatBytes(Estimate.EstimatedReclaimableBytes)} est. reclaimable (~{Estimate.EstimatedSavingsPercent:F1}%)";

    public string EstimateSummary => Estimate?.Summary ?? string.Empty;

    public string EstimateCoverageDetail => Estimate is null
        ? string.Empty
        : $"Sampled {ByteFormat.FormatBytes(Estimate.SampledBytesRead)} across {Estimate.SampledFileCount:N0} file(s) ({Estimate.CoveragePercent:F1}% byte coverage) in {Estimate.Duration.TotalMilliseconds:F0} ms · Local offline estimate only.";

    public void ApplyInspection(DirectoryInspectionSummary summary, CompressibilityEstimate? estimate = null)
    {
        Inspection = summary;
        if (estimate is not null)
        {
            Estimate = estimate;
        }
    }

    public void ApplyEstimate(CompressibilityEstimate estimate)
    {
        Estimate = estimate;
    }

    private void NotifyInspectionChanged()
    {
        OnPropertyChanged(nameof(IsInspected));
        OnPropertyChanged(nameof(HasWofCompression));
        OnPropertyChanged(nameof(IsPartiallyCompressed));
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
