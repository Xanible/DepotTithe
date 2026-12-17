using System.Diagnostics;
using System.Text;
using DepotTithe.Core.Compression;
using DepotTithe.Core.Safety;
using DepotTithe.Core.Storage;
using DepotTithe.Core.Verification;
using DepotTithe.Windows.Compression;
using DepotTithe.Windows.Storage;

namespace DepotTithe.Windows.Validation;

public sealed record BackendBenchmarkPass(
    string Label,
    CompressionBackendKind Backend,
    int MaxConcurrency,
    int FileCount,
    long LogicalTotalBytes,
    long CompressedTotalBytes,
    TimeSpan CompressDuration,
    TimeSpan RestoreDuration,
    double CompressThroughputMiBPerSec,
    double RestoreThroughputMiBPerSec,
    int CompressFailures,
    int RestoreFailures,
    bool AllSha256Matched);

public sealed record BackendBenchmarkReport(
    string WorkspaceRoot,
    VolumeStorageInfo? Volume,
    int FileCount,
    long TotalLogicalBytes,
    IReadOnlyList<BackendBenchmarkPass> Passes,
    bool OverallPassed);

public sealed class BackendBenchmarkRunner
{
    private readonly WindowsFileInspector _inspector;
    private readonly CompactExeBackend _compactBackend;
    private readonly WofNativeBackend _wofBackend;

    public BackendBenchmarkRunner(
        WindowsFileInspector? inspector = null,
        CompactExeBackend? compactBackend = null,
        WofNativeBackend? wofBackend = null)
    {
        _inspector = inspector ?? new WindowsFileInspector();
        _compactBackend = compactBackend ?? new CompactExeBackend(_inspector);
        _wofBackend = wofBackend ?? new WofNativeBackend(_inspector);
    }

    public async Task<BackendBenchmarkReport> RunBenchmarkAsync(
        int fileCount = 60,
        int fileSizeKiB = 256,
        string? customWorkDir = null,
        IEnumerable<string>? protectedRoots = null,
        CancellationToken cancellationToken = default)
    {
        fileCount = Math.Clamp(fileCount, 4, 500);
        fileSizeKiB = Math.Clamp(fileSizeKiB, 16, 4096);

        string workspaceRoot = string.IsNullOrWhiteSpace(customWorkDir)
            ? Path.Combine(Path.GetTempPath(), $"DepotTithe-Bench-{Guid.NewGuid():N}")
            : PathSafety.NormalizePath(customWorkDir);

        if (!PathSafety.TryValidateDisposableTestRoot(workspaceRoot, protectedRoots, out string normalizedWorkspace, out string? rejection))
        {
            throw new InvalidOperationException(rejection ?? "Refused to run benchmark in an unsafe directory.");
        }

        string corpusRoot = Path.Combine(normalizedWorkspace, "corpus");

        try
        {
            Directory.CreateDirectory(corpusRoot);

            // Create deterministic mixed game-like assets (compressible text/struct + semi-compressible + incompressible).
            Dictionary<string, string> baselineHashes = new(StringComparer.OrdinalIgnoreCase);
            long totalLogical = 0;
            int fileBytes = fileSizeKiB * 1024;

            for (int i = 0; i < fileCount; i++)
            {
                string subdir = Path.Combine(corpusRoot, $"pack_{i % 6:D2}");
                Directory.CreateDirectory(subdir);
                string filePath = Path.Combine(subdir, $"asset_{i:D4}.dat");

                byte[] payload = GenerateAssetPayload(fileBytes, i);
                await File.WriteAllBytesAsync(filePath, payload, cancellationToken).ConfigureAwait(false);
                totalLogical += payload.Length;

                string rel = Path.GetRelativePath(corpusRoot, filePath);
                baselineHashes[rel] = await FileHashUtility.ComputeSha256HexAsync(filePath, cancellationToken).ConfigureAwait(false);
            }

            VolumeStorageInfo? volume = _inspector.InspectVolume(corpusRoot);
            int parallelWorkers = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

            List<BackendBenchmarkPass> passes =
            [
                await RunSinglePassAsync("CompactExe (1 worker)", _compactBackend, corpusRoot, 1, baselineHashes, totalLogical, cancellationToken).ConfigureAwait(false),
                await RunSinglePassAsync("WofNative (1 worker)", _wofBackend, corpusRoot, 1, baselineHashes, totalLogical, cancellationToken).ConfigureAwait(false),
                await RunSinglePassAsync($"WofNative ({parallelWorkers} workers)", _wofBackend, corpusRoot, parallelWorkers, baselineHashes, totalLogical, cancellationToken).ConfigureAwait(false),
            ];

            bool allOk = passes.All(p => p.AllSha256Matched && p.CompressFailures == 0 && p.RestoreFailures == 0);
            return new BackendBenchmarkReport(normalizedWorkspace, volume, fileCount, totalLogical, passes, allOk);
        }
        finally
        {
            try
            {
                if (Directory.Exists(normalizedWorkspace))
                {
                    Directory.Delete(normalizedWorkspace, recursive: true);
                }
            }
            catch (Exception)
            {
                // Best effort.
            }
        }
    }

    private async Task<BackendBenchmarkPass> RunSinglePassAsync(
        string label,
        ICompressionBackend backend,
        string corpusRoot,
        int concurrency,
        IReadOnlyDictionary<string, string> baselineHashes,
        long totalLogical,
        CancellationToken cancellationToken)
    {
        DirectoryInspectionSummary beforeComp = _inspector.InspectDirectory(corpusRoot, cancellationToken);
        CompactExecutionOptions compOpts = new(
            Algorithm: WofCompressionAlgorithm.Lzx,
            Force: false,
            IncludeHiddenAndSystem: true,
            IgnoreErrors: false,
            MaxConcurrency: concurrency);

        Stopwatch compWatch = Stopwatch.StartNew();
        CompactBatchResult compBatch = await backend.ExecuteOnValidatedFilesAsync(
            corpusRoot,
            beforeComp.Files,
            beforeComp.SkippedEntries,
            CompactOperationKind.Compress,
            compOpts,
            progress: null,
            cancellationToken).ConfigureAwait(false);
        compWatch.Stop();

        DirectoryInspectionSummary afterComp = _inspector.InspectDirectory(corpusRoot, cancellationToken);
        long compressedTotal = afterComp.TotalCompressedSizeBytes;

        bool hashesMatch = true;
        foreach (FileStorageSnapshot f in afterComp.Files)
        {
            string h = await FileHashUtility.ComputeSha256HexAsync(f.FullPath, cancellationToken).ConfigureAwait(false);
            if (!baselineHashes.TryGetValue(f.RelativePath, out string? expected) ||
                !string.Equals(h, expected, StringComparison.Ordinal))
            {
                hashesMatch = false;
            }
        }

        Stopwatch restWatch = Stopwatch.StartNew();
        CompactBatchResult restBatch = await backend.ExecuteOnValidatedFilesAsync(
            corpusRoot,
            afterComp.Files,
            afterComp.SkippedEntries,
            CompactOperationKind.Decompress,
            compOpts,
            progress: null,
            cancellationToken).ConfigureAwait(false);
        restWatch.Stop();

        foreach (FileStorageSnapshot f in afterComp.Files)
        {
            string h = await FileHashUtility.ComputeSha256HexAsync(f.FullPath, cancellationToken).ConfigureAwait(false);
            if (!baselineHashes.TryGetValue(f.RelativePath, out string? expected) ||
                !string.Equals(h, expected, StringComparison.Ordinal))
            {
                hashesMatch = false;
            }
        }

        double logicalMiB = totalLogical / (1024.0 * 1024.0);
        double compSpeed = compWatch.Elapsed.TotalSeconds > 0 ? logicalMiB / compWatch.Elapsed.TotalSeconds : 0;
        double restSpeed = restWatch.Elapsed.TotalSeconds > 0 ? logicalMiB / restWatch.Elapsed.TotalSeconds : 0;

        return new BackendBenchmarkPass(
            Label: label,
            Backend: backend.BackendKind,
            MaxConcurrency: concurrency,
            FileCount: beforeComp.Files.Count,
            LogicalTotalBytes: totalLogical,
            CompressedTotalBytes: compressedTotal,
            CompressDuration: compWatch.Elapsed,
            RestoreDuration: restWatch.Elapsed,
            CompressThroughputMiBPerSec: Math.Round(compSpeed, 2),
            RestoreThroughputMiBPerSec: Math.Round(restSpeed, 2),
            CompressFailures: compBatch.FailedCount,
            RestoreFailures: restBatch.FailedCount,
            AllSha256Matched: hashesMatch);
    }

    private static byte[] GenerateAssetPayload(int length, int index)
    {
        byte[] buffer = new byte[length];
        if (index % 5 == 0)
        {
            // 20% incompressible random assets
            new Random(10000 + index).NextBytes(buffer);
            return buffer;
        }

        if (index % 3 == 0)
        {
            // Semi-compressible (40% random, 60% repeatable)
            int randomPart = (int)(length * 0.4);
            new Random(20000 + index).NextBytes(buffer.AsSpan(0, randomPart));
            byte[] pattern = Encoding.ASCII.GetBytes($"SEMI-ASSET-BLOCK-{index:D4}-0123456789ABCDEF");
            for (int i = randomPart; i < length; i++)
            {
                buffer[i] = pattern[(i - randomPart) % pattern.Length];
            }

            return buffer;
        }

        // Compressible game data asset
        byte[] line = Encoding.ASCII.GetBytes($"DEPOTTITHE-GAME-ASSET-RECORD-{index:D4}-STRUCTURED-GEOMETRY-AND-TEXT-PAYLOAD\r\n");
        for (int i = 0; i < length; i++)
        {
            buffer[i] = line[i % line.Length];
        }

        return buffer;
    }
}
