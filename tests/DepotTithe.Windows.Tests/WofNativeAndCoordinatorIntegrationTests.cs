using System.Text;
using DepotTithe.Core.Compression;
using DepotTithe.Core.Operations;
using DepotTithe.Core.Steam;
using DepotTithe.Core.Storage;
using DepotTithe.Core.Verification;
using DepotTithe.Windows.Compression;
using DepotTithe.Windows.Interop;
using DepotTithe.Windows.Safety;
using DepotTithe.Windows.Steam;
using DepotTithe.Windows.Storage;
using DepotTithe.Windows.Validation;

namespace DepotTithe.Windows.Tests;

public sealed class WofNativeAndCoordinatorIntegrationTests
{
    [Fact]
    public async Task LiveWindowsWofNativeBackend_CompressesRestoresPreservesReadOnlyAndVerifiesSha256()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"DepotTithe-WofNative-{Guid.NewGuid():N}");
        string corpus = Path.Combine(tempRoot, "corpus");
        string externalDir = Path.Combine(tempRoot, "external");
        string junctionPath = Path.Combine(corpus, "junction_out");

        try
        {
            Directory.CreateDirectory(corpus);
            Directory.CreateDirectory(externalDir);

            string compFile = Path.Combine(corpus, "compressible.dat");
            string roFile = Path.Combine(corpus, "readonly_asset.dat");
            string unicodeFile = Path.Combine(corpus, "日本語 space asset.dat");
            string randomFile = Path.Combine(corpus, "random.bin");
            string emptyFile = Path.Combine(corpus, "empty.bin");
            string lockedFile = Path.Combine(corpus, "locked.dat");
            string hardlinkA = Path.Combine(corpus, "hl_a.dat");
            string hardlinkB = Path.Combine(corpus, "hl_b.dat");
            string externalSentinel = Path.Combine(externalDir, "sentinel.dat");

            byte[] compPayload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("DepotTithe WOF Native FSCTL LZX payload line 0123456789.\r\n", 8000)));
            byte[] randomPayload = new byte[256 * 1024];
            new Random(4242).NextBytes(randomPayload);

            await File.WriteAllBytesAsync(compFile, compPayload);
            await File.WriteAllBytesAsync(roFile, compPayload);
            File.SetAttributes(roFile, File.GetAttributes(roFile) | FileAttributes.ReadOnly);
            await File.WriteAllBytesAsync(unicodeFile, compPayload);
            await File.WriteAllBytesAsync(randomFile, randomPayload);
            await File.WriteAllBytesAsync(emptyFile, []);
            await File.WriteAllBytesAsync(lockedFile, compPayload);
            await File.WriteAllBytesAsync(hardlinkA, compPayload);
            Assert.True(NativeMethods.CreateHardLinkW(hardlinkB, hardlinkA, IntPtr.Zero));
            await File.WriteAllBytesAsync(externalSentinel, compPayload);
            Assert.True(CompressionValidationRunner.TryCreateDirectoryJunction(junctionPath, externalDir, out _));

            WindowsFileInspector inspector = new();
            WofNativeBackend backend = new(inspector);

            Dictionary<string, string> hashesBefore = new(StringComparer.OrdinalIgnoreCase);
            DirectoryInspectionSummary beforeSummary = inspector.InspectDirectory(corpus);
            foreach (FileStorageSnapshot f in beforeSummary.Files)
            {
                hashesBefore[f.RelativePath] = await FileHashUtility.ComputeSha256HexAsync(f.FullPath);
            }

            CompactBatchResult compBatch;
            CompactBatchResult restBatch;
            using (FileStream lockHolder = new(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                CompactExecutionOptions opts = new(WofCompressionAlgorithm.Lzx, Force: false, MaxConcurrency: 4);
                compBatch = await backend.ExecuteOnDisposableDirectoryAsync(corpus, CompactOperationKind.Compress, opts);

                foreach (FileStorageSnapshot f in beforeSummary.Files)
                {
                    string h = await FileHashUtility.ComputeSha256HexAsync(f.FullPath);
                    Assert.Equal(hashesBefore[f.RelativePath], h);
                }

                // Verify WOF LZX state, ReadOnly attribute preserved, incompressible skipped cleanly, locked failed safely.
                FileStorageSnapshot compSnap = inspector.InspectFile(compFile, corpus);
                Assert.Equal(CompressionBackingKind.WofFileProvider, compSnap.BackingKind);
                Assert.Equal(WofCompressionAlgorithm.Lzx, compSnap.WofAlgorithm);
                Assert.True(compSnap.CompressedSizeBytes < compSnap.LogicalSizeBytes);

                FileStorageSnapshot roSnap = inspector.InspectFile(roFile, corpus);
                Assert.Equal(CompressionBackingKind.WofFileProvider, roSnap.BackingKind);
                Assert.True(roSnap.IsReadOnly);

                FileStorageSnapshot unicodeSnap = inspector.InspectFile(unicodeFile, corpus);
                Assert.Equal(CompressionBackingKind.WofFileProvider, unicodeSnap.BackingKind);

                FileStorageSnapshot randSnap = inspector.InspectFile(randomFile, corpus);
                Assert.Equal(CompressionBackingKind.Uncompressed, randSnap.BackingKind);

                Assert.Equal(1, compBatch.FailedCount);
                Assert.Contains(compBatch.FileResults, r => !r.Succeeded && r.RelativePath == "locked.dat");

                // Restore via FSCTL_DELETE_EXTERNAL_BACKING
                restBatch = await backend.ExecuteOnDisposableDirectoryAsync(corpus, CompactOperationKind.Decompress, opts);
                Assert.Equal(0, restBatch.FailedCount); // locked.dat was never WOF-compressed, so restore is a safe no-op!

                foreach (FileStorageSnapshot f in beforeSummary.Files)
                {
                    string h = await FileHashUtility.ComputeSha256HexAsync(f.FullPath);
                    Assert.Equal(hashesBefore[f.RelativePath], h);
                }

                GC.KeepAlive(lockHolder);
            }

            Assert.Equal(CompressionBackingKind.Uncompressed, inspector.InspectFile(compFile, corpus).BackingKind);
            Assert.Equal(CompressionBackingKind.Uncompressed, inspector.InspectFile(roFile, corpus).BackingKind);
            Assert.True(inspector.InspectFile(roFile, corpus).IsReadOnly);
            Assert.Equal(CompressionBackingKind.Uncompressed, inspector.InspectFile(externalSentinel, externalDir).BackingKind);
            Assert.Equal(TraversalSkipReason.MultipleHardLinks, inspector.InspectFile(hardlinkA, corpus).SkipReason);
        }
        finally
        {
            if (Directory.Exists(junctionPath))
            {
                Directory.Delete(junctionPath, recursive: false);
            }

            if (Directory.Exists(tempRoot))
            {
                foreach (string f in Directory.EnumerateFiles(tempRoot, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }

                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LiveWindowsCoordinator_SyntheticSteamLibrary_PlansCompressesRestoresAndWritesAuditLog()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"DepotTithe-DT003-{Guid.NewGuid():N}");
        string steamRoot = Path.Combine(tempRoot, "Steam");
        string gameDir = Path.Combine(steamRoot, "steamapps", "common", "SynthGame");
        string auditLogPath = Path.Combine(tempRoot, "audit.jsonl");

        try
        {
            Directory.CreateDirectory(gameDir);
            string assetFile = Path.Combine(gameDir, "level01.dat");
            string pngFile = Path.Combine(gameDir, "icon.png");

            byte[] assetBytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("SYNTHETIC-STEAM-GAME-LEVEL-GEOMETRY-DATA\r\n", 12000)));
            byte[] pngBytes = new byte[128 * 1024];
            new Random(777).NextBytes(pngBytes);

            await File.WriteAllBytesAsync(assetFile, assetBytes);
            await File.WriteAllBytesAsync(pngFile, pngBytes);
            string assetHashBefore = await FileHashUtility.ComputeSha256HexAsync(assetFile);

            await File.WriteAllTextAsync(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), $$"""
                "libraryfolders"
                {
                    "0"
                    {
                        "path" "{{steamRoot.Replace(@"\", @"\\")}}"
                    }
                }
                """);

            await File.WriteAllTextAsync(Path.Combine(steamRoot, "steamapps", "appmanifest_99001.acf"), """
                "AppState"
                {
                    "appid" "99001"
                    "name" "Synthetic Test Game"
                    "installdir" "SynthGame"
                    "SizeOnDisk" "655360"
                    "buildid" "123456"
                    "StateFlags" "4"
                }
                """);

            WindowsFileInspector inspector = new();
            SteamDiscoveryService discovery = new(new WindowsSteamEnvironmentReader(inspector));
            WindowsRunningProcessGuard processGuard = new();
            WofNativeBackend wofBackend = new(inspector);
            CompactExeBackend compactBackend = new(inspector);
            AuditLogStore auditStore = new(auditLogPath);

            GameCompressionCoordinator coordinator = new(
                discovery,
                inspector,
                processGuard,
                kind => kind == CompressionBackendKind.WofNative ? wofBackend : compactBackend,
                auditStore);

            GameOperationOptions compOpts = new(
                Operation: CompactOperationKind.Compress,
                Backend: CompressionBackendKind.WofNative,
                Algorithm: WofCompressionAlgorithm.Lzx,
                SkipIncompressibleExtensions: true,
                ExplicitSteamRoot: steamRoot);

            // 1. Dry-run plan
            GameOperationPlan plan = coordinator.CreatePlan(99001, compOpts);
            Assert.True(plan.CanProceed);
            Assert.Equal(1, plan.PlannedActionFileCount);
            Assert.Equal(1, plan.ExcludedByExtensionCount);

            // 2. Unconfirmed execution refused
            GameOperationResult unconfirmed = await coordinator.ExecuteAsync(99001, compOpts, explicitOperatorConfirmed: false);
            Assert.False(unconfirmed.Executed);
            Assert.False(File.Exists(auditLogPath));

            // 3. Confirmed compression
            GameOperationResult compressed = await coordinator.ExecuteAsync(99001, compOpts, explicitOperatorConfirmed: true);
            Assert.True(compressed.Executed);
            Assert.Equal(0, compressed.BatchResult?.FailedCount);
            Assert.True(compressed.BytesSavedCompressedApi > 0);
            Assert.Equal(CompressionBackingKind.WofFileProvider, inspector.InspectFile(assetFile, gameDir).BackingKind);
            Assert.Equal(CompressionBackingKind.Uncompressed, inspector.InspectFile(pngFile, gameDir).BackingKind);
            Assert.Equal(assetHashBefore, await FileHashUtility.ComputeSha256HexAsync(assetFile));

            // 4. Confirmed restoration
            GameOperationOptions restOpts = compOpts with { Operation = CompactOperationKind.Decompress };
            GameOperationResult restored = await coordinator.ExecuteAsync(99001, restOpts, explicitOperatorConfirmed: true);
            Assert.True(restored.Executed);
            Assert.Equal(0, restored.BatchResult?.FailedCount);
            Assert.Equal(CompressionBackingKind.Uncompressed, inspector.InspectFile(assetFile, gameDir).BackingKind);
            Assert.Equal(assetHashBefore, await FileHashUtility.ComputeSha256HexAsync(assetFile));

            // 5. Audit log recorded both operations
            IReadOnlyList<AuditLogRecord> history = await auditStore.ReadRecentAsync(10, filterAppId: 99001);
            Assert.Equal(2, history.Count);
            Assert.Equal(CompactOperationKind.Decompress, history[0].Operation);
            Assert.Equal(CompactOperationKind.Compress, history[1].Operation);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LiveWindowsBackendBenchmark_CompactExeVsWofNative_ProducesMatchingSizesAndHashes()
    {
        BackendBenchmarkRunner runner = new();
        BackendBenchmarkReport report = await runner.RunBenchmarkAsync(fileCount: 12, fileSizeKiB: 128);

        Assert.True(report.OverallPassed);
        Assert.Equal(3, report.Passes.Count);
        Assert.All(report.Passes, p =>
        {
            Assert.True(p.AllSha256Matched);
            Assert.Equal(0, p.CompressFailures);
            Assert.Equal(0, p.RestoreFailures);
            Assert.True(p.CompressedTotalBytes < p.LogicalTotalBytes);
        });

        // All three passes should yield identical LZX compressed byte totals on the identical corpus.
        Assert.Equal(report.Passes[0].CompressedTotalBytes, report.Passes[1].CompressedTotalBytes);
        Assert.Equal(report.Passes[0].CompressedTotalBytes, report.Passes[2].CompressedTotalBytes);
    }
}
