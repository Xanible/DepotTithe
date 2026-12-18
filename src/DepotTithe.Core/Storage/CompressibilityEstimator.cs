using System.Diagnostics;
using System.IO.Compression;

namespace DepotTithe.Core.Storage;

public enum CompressibilityVerdict
{
    InsufficientData = 0,
    AlreadyCompressed = 1,
    LowPotential = 2,
    ModeratePotential = 3,
    HighPotential = 4,
}

public sealed record CompressibilityEstimate(
    CompressibilityVerdict Verdict,
    string Summary,
    long UncompressedLogicalBytes,
    long CoveredLogicalBytes,
    double CoverageRatio,
    int SampledFileCount,
    long SampledBytesRead,
    long EstimatedReclaimableBytes,
    double EstimatedSavingsRatio,
    TimeSpan Duration)
{
    public double EstimatedSavingsPercent => Math.Clamp(EstimatedSavingsRatio * 100.0, 0.0, 100.0);
    public double CoveragePercent => Math.Clamp(CoverageRatio * 100.0, 0.0, 100.0);
}

/// <summary>
/// Strictly local, read-only, offline compressibility estimator.
/// Samples 32 KiB chunks (matching WOF LZX chunk granularity) across the largest uncompressed files
/// using in-memory Deflate compression to estimate whether a directory is worth compressing before mutating disk.
/// </summary>
public static class CompressibilityEstimator
{
    private const int ChunkSizeBytes = 32 * 1024;
    private const int MaxFilesToSample = 48;
    private const int MaxChunksPerFile = 8;
    private const long MaxTotalSampledBytes = 16L * 1024 * 1024;
    private const long MinEligibleFileBytes = 8 * 1024;
    // WOF skips storing compressed backing when per-file savings are marginal (~10-12.5% / cluster-aligned).
    private const double MinBeneficialFileSavingsRatio = 0.11;

    public static CompressibilityEstimate Estimate(
        IReadOnlyList<FileStorageSnapshot> files,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        Stopwatch watch = Stopwatch.StartNew();

        List<FileStorageSnapshot> uncompressedCandidates = files
            .Where(f =>
                f.IsEligibleForMutation &&
                !f.IsWofCompressed &&
                f.BackingKind == CompressionBackingKind.Uncompressed &&
                f.LogicalSizeBytes >= MinEligibleFileBytes)
            .ToList();

        long totalUncompressedLogical = files
            .Where(f => f.IsEligibleForMutation && !f.IsWofCompressed && f.BackingKind == CompressionBackingKind.Uncompressed)
            .Sum(f => f.LogicalSizeBytes);

        int wofCount = files.Count(f => f.IsWofCompressed);

        if (uncompressedCandidates.Count == 0)
        {
            watch.Stop();
            if (wofCount > 0)
            {
                return new CompressibilityEstimate(
                    CompressibilityVerdict.AlreadyCompressed,
                    "All eligible files are already WOF-compressed (or below minimum size).",
                    totalUncompressedLogical,
                    0,
                    1.0,
                    0,
                    0,
                    0,
                    0.0,
                    watch.Elapsed);
            }

            return new CompressibilityEstimate(
                CompressibilityVerdict.InsufficientData,
                "No uncompressed files large enough to sample.",
                totalUncompressedLogical,
                0,
                0.0,
                0,
                0,
                0,
                0.0,
                watch.Elapsed);
        }

        // Stratified sampling:
        // - Stratum A (top 24 largest files): sampled directly (typically 60-99% of total bytes).
        // - Stratum B (remaining files): up to 24 evenly spaced samples extrapolated ONLY onto Stratum B,
        //   preventing large uncompressed executables/assets from biasing thousands of small compressed bundles.
        List<FileStorageSnapshot> orderedDesc = uncompressedCandidates
            .OrderByDescending(f => f.LogicalSizeBytes)
            .ToList();

        int topCount = Math.Min(24, orderedDesc.Count);
        List<FileStorageSnapshot> topStratum = orderedDesc.Take(topCount).ToList();
        List<FileStorageSnapshot> tailStratum = orderedDesc.Skip(topCount).ToList();
        List<FileStorageSnapshot> tailSamples = SelectEvenlySpaced(tailStratum, MaxFilesToSample - topCount);

        byte[] readBuffer = new byte[ChunkSizeBytes];
        using MemoryStream scratchOut = new(ChunkSizeBytes);

        long totalSampledBytes = 0;
        long coveredLogicalBytes = 0;
        int sampledFiles = 0;

        long topLogicalSampled = 0;
        long topEstimatedSavings = 0;
        foreach (FileStorageSnapshot file in topStratum)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (totalSampledBytes >= MaxTotalSampledBytes)
            {
                break;
            }

            if (!TrySampleFile(file.FullPath, file.LogicalSizeBytes, readBuffer, scratchOut, out long read, out long comp) || read <= 0)
            {
                continue;
            }

            sampledFiles++;
            totalSampledBytes += read;
            coveredLogicalBytes += file.LogicalSizeBytes;
            topLogicalSampled += file.LogicalSizeBytes;

            double rawRatio = 1.0 - ((double)comp / read);
            if (rawRatio >= MinBeneficialFileSavingsRatio)
            {
                topEstimatedSavings += (long)(file.LogicalSizeBytes * Math.Clamp(rawRatio, 0.0, 0.95));
            }
        }

        long tailTotalLogical = tailStratum.Sum(f => f.LogicalSizeBytes);
        long tailLogicalSampled = 0;
        long tailEstimatedSavings = 0;
        foreach (FileStorageSnapshot file in tailSamples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (totalSampledBytes >= MaxTotalSampledBytes)
            {
                break;
            }

            if (!TrySampleFile(file.FullPath, file.LogicalSizeBytes, readBuffer, scratchOut, out long read, out long comp) || read <= 0)
            {
                continue;
            }

            sampledFiles++;
            totalSampledBytes += read;
            coveredLogicalBytes += file.LogicalSizeBytes;
            tailLogicalSampled += file.LogicalSizeBytes;

            double rawRatio = 1.0 - ((double)comp / read);
            if (rawRatio >= MinBeneficialFileSavingsRatio)
            {
                tailEstimatedSavings += (long)(file.LogicalSizeBytes * Math.Clamp(rawRatio, 0.0, 0.95));
            }
        }

        watch.Stop();

        if (sampledFiles == 0 || coveredLogicalBytes <= 0)
        {
            return new CompressibilityEstimate(
                CompressibilityVerdict.InsufficientData,
                "Unable to sample file contents (files may be locked or inaccessible).",
                totalUncompressedLogical,
                0,
                0.0,
                0,
                0,
                0,
                0.0,
                watch.Elapsed);
        }

        long topTotalLogical = topStratum.Sum(f => f.LogicalSizeBytes);
        double topRatio = topLogicalSampled > 0 ? (double)topEstimatedSavings / topLogicalSampled : 0.0;
        double tailRatio = tailLogicalSampled > 0 ? (double)tailEstimatedSavings / tailLogicalSampled : topRatio;

        long projectedTopSavings = (long)(topTotalLogical * topRatio);
        long projectedTailSavings = (long)(tailTotalLogical * tailRatio);
        long estimatedTotalReclaimable = Math.Min(totalUncompressedLogical, projectedTopSavings + projectedTailSavings);

        double overallSavingsRatio = totalUncompressedLogical > 0
            ? Math.Clamp((double)estimatedTotalReclaimable / totalUncompressedLogical, 0.0, 0.95)
            : 0.0;
        double coverageRatio = totalUncompressedLogical > 0
            ? Math.Clamp((double)coveredLogicalBytes / totalUncompressedLogical, 0.0, 1.0)
            : 1.0;

        CompressibilityVerdict verdict = overallSavingsRatio switch
        {
            >= 0.25 => CompressibilityVerdict.HighPotential,
            >= 0.10 => CompressibilityVerdict.ModeratePotential,
            _ => CompressibilityVerdict.LowPotential,
        };

        string summary = verdict switch
        {
            CompressibilityVerdict.HighPotential =>
                $"High potential (~{overallSavingsRatio * 100.0:F1}% est.) — strong candidate for WOF LZX compression.",
            CompressibilityVerdict.ModeratePotential =>
                $"Moderate potential (~{overallSavingsRatio * 100.0:F1}% est.) — worthwhile if reclaiming SSD space.",
            _ =>
                $"Low potential (~{overallSavingsRatio * 100.0:F1}% est.) — archives appear already compressed; likely not worth compressing.",
        };

        return new CompressibilityEstimate(
            Verdict: verdict,
            Summary: summary,
            UncompressedLogicalBytes: totalUncompressedLogical,
            CoveredLogicalBytes: coveredLogicalBytes,
            CoverageRatio: coverageRatio,
            SampledFileCount: sampledFiles,
            SampledBytesRead: totalSampledBytes,
            EstimatedReclaimableBytes: estimatedTotalReclaimable,
            EstimatedSavingsRatio: overallSavingsRatio,
            Duration: watch.Elapsed);
    }

    private static List<FileStorageSnapshot> SelectEvenlySpaced(List<FileStorageSnapshot> items, int maxCount)
    {
        if (items.Count <= maxCount || maxCount <= 0)
        {
            return maxCount <= 0 ? [] : items;
        }

        List<FileStorageSnapshot> selected = new(maxCount);
        double step = (double)items.Count / maxCount;
        for (int i = 0; i < maxCount; i++)
        {
            int idx = Math.Min((int)(i * step), items.Count - 1);
            selected.Add(items[idx]);
        }

        return selected;
    }

    private static bool TrySampleFile(
        string filePath,
        long fileLength,
        byte[] readBuffer,
        MemoryStream scratchOut,
        out long bytesReadTotal,
        out long compressedBytesTotal)
    {
        bytesReadTotal = 0;
        compressedBytesTotal = 0;

        try
        {
            using FileStream fs = new(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: ChunkSizeBytes,
                FileOptions.None);

            long actualLength = Math.Min(fileLength, fs.Length);
            if (actualLength <= 0)
            {
                return false;
            }

            if (actualLength <= ChunkSizeBytes * MaxChunksPerFile)
            {
                // Small/medium file: read cleanly up to whole file in 32 KiB chunks.
                int chunks = 0;
                while (chunks < MaxChunksPerFile)
                {
                    int n = ReadFully(fs, readBuffer, 0, readBuffer.Length);
                    if (n <= 0)
                    {
                        break;
                    }

                    bytesReadTotal += n;
                    compressedBytesTotal += CompressChunkSize(readBuffer, n, scratchOut);
                    chunks++;
                }

                return bytesReadTotal > 0;
            }

            // Large file: sample MaxChunksPerFile interior 32 KiB chunks across the file
            // (using midpoint offsets to avoid archive header/footer bias).
            long maxOffset = actualLength - ChunkSizeBytes;
            for (int i = 0; i < MaxChunksPerFile; i++)
            {
                long offset = (long)(((i + 0.5) / MaxChunksPerFile) * maxOffset);
                fs.Seek(offset, SeekOrigin.Begin);
                int n = ReadFully(fs, readBuffer, 0, ChunkSizeBytes);
                if (n <= 0)
                {
                    break;
                }

                bytesReadTotal += n;
                compressedBytesTotal += CompressChunkSize(readBuffer, n, scratchOut);
            }

            return bytesReadTotal > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static int ReadFully(FileStream fs, byte[] buffer, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = fs.Read(buffer, offset + total, count - total);
            if (n <= 0)
            {
                break;
            }

            total += n;
        }

        return total;
    }

    private static long CompressChunkSize(byte[] data, int count, MemoryStream scratchOut)
    {
        scratchOut.SetLength(0);
        using (DeflateStream deflate = new(scratchOut, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(data, 0, count);
        }

        return Math.Min(scratchOut.Length, count);
    }
}
