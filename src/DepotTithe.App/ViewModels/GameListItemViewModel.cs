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
                OnPropertyChanged(nameof(HeroSavingsValue));
                OnPropertyChanged(nameof(FootprintProjectionLine));
            }
        }
    }

    public bool IsInspected => Inspection is not null;
    public bool HasWofCompression => (Inspection?.WofCompressedFileCount ?? 0) > 0;
    public long EstimatedReclaimableBytes => Estimate?.EstimatedReclaimableBytes ?? 0;
    public double EstimatedSavingsPercent => Estimate?.EstimatedSavingsPercent ?? 0.0;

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
    public long ProjectedAfterBytes => Math.Max(0, CompressedBytes - EstimatedReclaimableBytes);

    /// <summary>
    /// Primary visual bar fill percentage:
    /// - When compressed: actual on-disk compressed percentage of logical size.
    /// - When uncompressed + estimated: projected on-disk percentage after LZX (so the remaining gap visually shows potential savings).
    /// - Otherwise: 100%.
    /// </summary>
    public double CompressedFillPercent
    {
        get
        {
            if (!IsInspected || LogicalBytes <= 0)
            {
                return 100.0;
            }

            if (SavingsBytes > 0)
            {
                return Math.Clamp((double)CompressedBytes / LogicalBytes * 100.0, 0.0, 100.0);
            }

            if (Estimate is not null && EstimatedReclaimableBytes > 0)
            {
                return Math.Clamp((double)ProjectedAfterBytes / LogicalBytes * 100.0, 0.0, 100.0);
            }

            return 100.0;
        }
    }

    public string LogicalSizeDisplay => IsInspected ? ByteFormat.FormatBytes(LogicalBytes) : "Inspecting...";
    public string CompressedSizeDisplay => IsInspected ? ByteFormat.FormatBytes(CompressedBytes) : "—";
    public string AllocationSizeDisplay => IsInspected ? ByteFormat.FormatBytes(AllocationBytes) : "—";
    public string SavingsDisplay => IsInspected
        ? (SavingsBytes > 0 ? $"{ByteFormat.FormatBytes(SavingsBytes)} ({ByteFormat.FormatPercent(SavingsRatio)})" : "0 B (0.0%)")
        : "—";

    /// <summary>
    /// Context-aware 4th hero stat in the Storage Footprint card:
    /// shows actual Space Saved when compressed, or Est. Potential Savings when uncompressed.
    /// </summary>
    public string HeroSavingsLabel => SavingsBytes > 0 ? "Space Saved" : "Est. Potential Savings";

    public string HeroSavingsValue
    {
        get
        {
            if (IsInspecting && !IsInspected)
            {
                return "Sampling...";
            }

            if (!IsInspected)
            {
                return "Not scanned";
            }

            if (SavingsBytes > 0)
            {
                return $"{ByteFormat.FormatBytes(SavingsBytes)} ({ByteFormat.FormatPercent(SavingsRatio)})";
            }

            if (Estimate is not null)
            {
                return Estimate.EstimatedReclaimableBytes > 0
                    ? $"~{ByteFormat.FormatBytes(Estimate.EstimatedReclaimableBytes)} (~{Estimate.EstimatedSavingsPercent:F1}%)"
                    : "Minimal (~0%)";
            }

            return "0 B";
        }
    }

    public string HeroSavingsKind
    {
        get
        {
            if (!IsInspected)
            {
                return "Neutral";
            }

            if (SavingsBytes > 0)
            {
                return "Success";
            }

            return Estimate?.Verdict switch
            {
                CompressibilityVerdict.HighPotential => "Success",
                CompressibilityVerdict.ModeratePotential => "Accent",
                CompressibilityVerdict.LowPotential => "Warning",
                _ => "Neutral",
            };
        }
    }

    public string FootprintProjectionLine
    {
        get
        {
            if (IsInspecting && !IsInspected)
            {
                return "Inspecting files and sampling compressibility offline...";
            }

            if (!IsInspected)
            {
                return "Click Inspect (or Scan All) to measure real disk usage and estimate LZX savings.";
            }

            if (SavingsBytes > 0)
            {
                string extra = IsPartiallyCompressed
                    ? $" · +{ByteFormat.FormatBytes(EstimatedReclaimableBytes)} more estimated from uncompressed files"
                    : string.Empty;
                return $"On disk: {ByteFormat.FormatBytes(LogicalBytes)} -> {ByteFormat.FormatBytes(CompressedBytes)} ({ByteFormat.FormatBytes(SavingsBytes)} / {ByteFormat.FormatPercent(SavingsRatio)} saved){extra}";
            }

            if (Estimate is not null)
            {
                return Estimate.Verdict switch
                {
                    CompressibilityVerdict.LowPotential =>
                        $"Estimated with LZX: {ByteFormat.FormatBytes(LogicalBytes)} -> ~{ByteFormat.FormatBytes(ProjectedAfterBytes)} (~{ByteFormat.FormatBytes(EstimatedReclaimableBytes)} / ~{Estimate.EstimatedSavingsPercent:F1}% — archives look already compressed)",
                    CompressibilityVerdict.HighPotential or CompressibilityVerdict.ModeratePotential =>
                        $"Estimated with LZX: {ByteFormat.FormatBytes(LogicalBytes)} -> ~{ByteFormat.FormatBytes(ProjectedAfterBytes)} (save ~{ByteFormat.FormatBytes(EstimatedReclaimableBytes)} / ~{Estimate.EstimatedSavingsPercent:F1}%)",
                    _ => $"Uncompressed on disk ({ByteFormat.FormatBytes(LogicalBytes)})",
                };
            }

            return $"Uncompressed on disk ({ByteFormat.FormatBytes(LogicalBytes)})";
        }
    }

    public string FileBreakdownDisplay => Inspection is null
        ? string.Empty
        : $"{Inspection.TotalEligibleFiles:N0} files · {Inspection.WofCompressedFileCount:N0} WOF · {Inspection.NtfsClassicCompressedFileCount:N0} Classic · {Inspection.UncompressedFileCount:N0} Uncompressed · {Inspection.SkippedEntries.Count:N0} Skipped";

    public string RosterSizeDisplay
    {
        get
        {
            if (!IsInspected)
            {
                return ManifestSizeDisplay;
            }

            if (SavingsBytes > 0)
            {
                return $"{ByteFormat.FormatBytes(CompressedBytes)} / {ByteFormat.FormatBytes(LogicalBytes)}";
            }

            if (Estimate is not null && Estimate.EstimatedReclaimableBytes > 0)
            {
                return $"{ByteFormat.FormatBytes(LogicalBytes)} · ~{Estimate.EstimatedSavingsPercent:F0}%";
            }

            return ByteFormat.FormatBytes(LogicalBytes);
        }
    }

    public string RosterBadgeText
    {
        get
        {
            if (IsInspecting)
            {
                return "SCAN...";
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
                return "UNSCANNED";
            }

            if (IsPartiallyCompressed)
            {
                return "PARTIAL";
            }

            if (SavingsBytes > 0)
            {
                return $"-{ByteFormat.FormatBytes(SavingsBytes)}";
            }

            if (Estimate is not null)
            {
                return Estimate.Verdict switch
                {
                    CompressibilityVerdict.HighPotential => $"~{ByteFormat.FormatBytes(EstimatedReclaimableBytes)}",
                    CompressibilityVerdict.ModeratePotential => $"~{ByteFormat.FormatBytes(EstimatedReclaimableBytes)}",
                    CompressibilityVerdict.LowPotential => $"LOW ~{Estimate.EstimatedSavingsPercent:F0}%",
                    _ => "0 B EST",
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
                    CompressibilityVerdict.ModeratePotential => "Accent",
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
                OnPropertyChanged(nameof(EstimatedSavingsPercent));
                OnPropertyChanged(nameof(ProjectedAfterBytes));
                OnPropertyChanged(nameof(CompressedFillPercent));
                OnPropertyChanged(nameof(IsPartiallyCompressed));
                OnPropertyChanged(nameof(HeroSavingsLabel));
                OnPropertyChanged(nameof(HeroSavingsValue));
                OnPropertyChanged(nameof(HeroSavingsKind));
                OnPropertyChanged(nameof(FootprintProjectionLine));
                OnPropertyChanged(nameof(EstimateVerdictBadge));
                OnPropertyChanged(nameof(EstimateVerdictKind));
                OnPropertyChanged(nameof(EstimateHeadline));
                OnPropertyChanged(nameof(EstimateSummary));
                OnPropertyChanged(nameof(EstimateCoverageDetail));
                OnPropertyChanged(nameof(RosterSizeDisplay));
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
        OnPropertyChanged(nameof(ProjectedAfterBytes));
        OnPropertyChanged(nameof(CompressedFillPercent));
        OnPropertyChanged(nameof(LogicalSizeDisplay));
        OnPropertyChanged(nameof(CompressedSizeDisplay));
        OnPropertyChanged(nameof(AllocationSizeDisplay));
        OnPropertyChanged(nameof(SavingsDisplay));
        OnPropertyChanged(nameof(HeroSavingsLabel));
        OnPropertyChanged(nameof(HeroSavingsValue));
        OnPropertyChanged(nameof(HeroSavingsKind));
        OnPropertyChanged(nameof(FootprintProjectionLine));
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
