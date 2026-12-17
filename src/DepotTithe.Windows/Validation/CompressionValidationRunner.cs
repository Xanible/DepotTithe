using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using DepotTithe.Core.Compression;
using DepotTithe.Core.Safety;
using DepotTithe.Core.Storage;
using DepotTithe.Core.Verification;
using DepotTithe.Windows.Compression;
using DepotTithe.Windows.Interop;
using DepotTithe.Windows.Storage;
using Microsoft.Win32.SafeHandles;

namespace DepotTithe.Windows.Validation;

public sealed record FileVerificationRecord(
    string RelativePath,
    string BaselineSha256,
    string AfterCompressSha256,
    string AfterRestoreSha256,
    bool CompressHashMatches,
    bool RestoreHashMatches,
    long LogicalSizeBytes,
    long? BaselineCompressedBytes,
    long? AfterCompressBytes,
    long? AfterCompressDataStreamAllocBytes,
    long? AfterCompressTotalStreamAllocBytes,
    long? AfterRestoreBytes,
    CompressionBackingKind BaselineBacking,
    CompressionBackingKind AfterCompressBacking,
    WofCompressionAlgorithm AfterCompressAlgorithm,
    bool AfterCompressHasNtfsAttr,
    uint AfterCompressReparseTag,
    bool AfterCompressHasWofStream,
    CompressionBackingKind AfterRestoreBacking,
    bool CompressSucceeded,
    bool RestoreSucceeded,
    TimeSpan CompressDuration,
    TimeSpan RestoreDuration,
    string? CompressError,
    string? RestoreError);

public sealed record SelfTestReport(
    string WorkspaceRoot,
    string CorpusRoot,
    bool IsElevatedProcess,
    VolumeStorageInfo? Volume,
    bool JunctionCreated,
    bool FileSymlinkCreated,
    bool DirectorySymlinkCreated,
    string? SymlinkNote,
    bool HardLinkCreated,
    bool RestrictedAclApplied,
    DirectoryInspectionSummary BaselineInspection,
    CompactBatchResult CompressPass1,
    CompactBatchResult RepeatCompressNoForce,
    CompactBatchResult RepeatCompressForce,
    CompactBatchResult RestorePass1,
    CompactBatchResult RepeatRestore,
    IReadOnlyList<FileVerificationRecord> FileVerifications,
    bool JunctionExternalSentinelUntouched,
    bool SymlinkExternalSentinelUntouched,
    bool DirectorySymlinkExternalSentinelUntouched,
    bool HardLinksUntouched,
    bool LockedFileFailedSafely,
    bool RestrictedFileBehaviorVerified,
    bool ElevatedBypassedDenyWriteAcl,
    bool ReadOnlyFileCompressedAndRestored,
    bool AllReadableHashesVerified,
    bool OverallPassed,
    IReadOnlyList<string> Failures,
    bool ArtifactsRetained);

public sealed class CompressionValidationRunner
{
    private readonly WindowsFileInspector _inspector;
    private readonly CompactExeBackend _backend;

    public CompressionValidationRunner(
        WindowsFileInspector? inspector = null,
        CompactExeBackend? backend = null)
    {
        _inspector = inspector ?? new WindowsFileInspector();
        _backend = backend ?? new CompactExeBackend(_inspector);
    }

    public async Task<SelfTestReport> RunSelfTestAsync(
        string? customWorkDir = null,
        bool keepArtifacts = false,
        IEnumerable<string>? protectedRoots = null,
        CancellationToken cancellationToken = default)
    {
        string workspaceRoot = string.IsNullOrWhiteSpace(customWorkDir)
            ? Path.Combine(Path.GetTempPath(), $"DepotTithe-SelfTest-{Guid.NewGuid():N}")
            : PathSafety.NormalizePath(customWorkDir);

        if (!PathSafety.TryValidateDisposableTestRoot(workspaceRoot, protectedRoots, out string normalizedWorkspace, out string? rejection))
        {
            throw new InvalidOperationException(rejection ?? "Refused to run self-test in an unsafe directory.");
        }

        bool isElevated = IsCurrentProcessElevated();

        string corpusRoot = Path.Combine(normalizedWorkspace, "corpus");
        string externalRoot = Path.Combine(normalizedWorkspace, "external_targets");
        string junctionTargetDir = Path.Combine(externalRoot, "junction_target");
        string junctionPath = Path.Combine(corpusRoot, "links", "junction_to_external");
        string junctionSentinelFile = Path.Combine(junctionTargetDir, "external_sentinel.txt");
        string dirSymlinkTargetDir = Path.Combine(externalRoot, "dir_symlink_target");
        string dirSymlinkPath = Path.Combine(corpusRoot, "links", "dir_symlink_to_external");
        string dirSymlinkSentinelFile = Path.Combine(dirSymlinkTargetDir, "external_dir_symlink_sentinel.txt");
        string symlinkTargetFile = Path.Combine(externalRoot, "symlink_target.txt");
        string symlinkPath = Path.Combine(corpusRoot, "links", "symlink_to_external.txt");
        string hardlinkA = Path.Combine(corpusRoot, "links", "hardlink_a.dat");
        string hardlinkB = Path.Combine(corpusRoot, "links", "hardlink_b.dat");
        string restrictedFile = Path.Combine(corpusRoot, "restricted", "no_write_acl.dat");
        string restrictedPreCompressedFile = Path.Combine(corpusRoot, "restricted", "no_write_precompressed_acl.dat");
        string lockedFile = Path.Combine(corpusRoot, "locked", "exclusively_locked.dat");
        string readOnlyFile = Path.Combine(corpusRoot, "edge_cases", "readonly_compressible.dat");

        FileSystemAccessRule? appliedDenyRule = null;
        FileSystemAccessRule? appliedDenyPreCompressedRule = null;
        bool junctionCreated = false;
        bool fileSymlinkCreated = false;
        bool dirSymlinkCreated = false;
        string? symlinkNote = null;
        bool hardLinkCreated = false;

        try
        {
            Directory.CreateDirectory(corpusRoot);
            Directory.CreateDirectory(junctionTargetDir);
            Directory.CreateDirectory(dirSymlinkTargetDir);

            // 1. Create disposable corpus fixtures covering every DT-001 scenario.
            WriteCompressibleTextFile(Path.Combine(corpusRoot, "compressible", "repetitive_text.txt"), targetBytes: 2 * 1024 * 1024);
            WriteStructuredZeroPaddedFile(Path.Combine(corpusRoot, "compressible", "structured_zeros.bin"), targetBytes: 1024 * 1024);
            WriteSemiCompressibleFile(Path.Combine(corpusRoot, "compressible", "semi_compressible.bin"), targetBytes: 256 * 1024, seed: 20260402);
            WriteIncompressibleRandomFile(Path.Combine(corpusRoot, "incompressible", "pseudorandom.bin"), targetBytes: 512 * 1024, seed: 20260401);
            WriteCompressibleTextFile(Path.Combine(corpusRoot, "nested", "level1", "level2", "deep_compressible.dat"), targetBytes: 512 * 1024);
            WriteCompressibleTextFile(Path.Combine(corpusRoot, "unicode", "日本語_Ελληνικά_Кириллица_тест.txt"), targetBytes: 256 * 1024);
            WriteCompressibleTextFile(Path.Combine(corpusRoot, "folder with spaces", "game asset file 01.dat"), targetBytes: 256 * 1024);
            WriteExactBytes(Path.Combine(corpusRoot, "edge_cases", "empty.bin"), []);
            WriteExactBytes(Path.Combine(corpusRoot, "edge_cases", "tiny_resident.txt"), Encoding.UTF8.GetBytes("DepotTithe tiny MFT-resident NTFS fixture for storage accounting"));
            WriteIncompressibleRandomFile(Path.Combine(corpusRoot, "edge_cases", "unaligned_5000b.bin"), targetBytes: 5000, seed: 20260403);

            string hiddenFile = Path.Combine(corpusRoot, "edge_cases", "hidden_compressible.dat");
            WriteCompressibleTextFile(hiddenFile, targetBytes: 256 * 1024);
            File.SetAttributes(hiddenFile, File.GetAttributes(hiddenFile) | FileAttributes.Hidden);

            WriteCompressibleTextFile(readOnlyFile, targetBytes: 256 * 1024);
            File.SetAttributes(readOnlyFile, File.GetAttributes(readOnlyFile) | FileAttributes.ReadOnly);

            // Already-compressed fixtures: one WOF LZX, one classic NTFS LZNT1.
            string preWofFile = Path.Combine(corpusRoot, "already_compressed", "pre_wof_lzx.dat");
            WriteCompressibleTextFile(preWofFile, targetBytes: 512 * 1024);
            FileStorageSnapshot preWofSnap = _inspector.InspectFile(preWofFile, corpusRoot);
            CompactFileResult preWofResult = await _backend.ExecuteSingleValidatedFileAsync(
                preWofSnap,
                corpusRoot,
                CompactOperationKind.Compress,
                new CompactExecutionOptions(WofCompressionAlgorithm.Lzx, Force: false, IncludeHiddenAndSystem: true, IgnoreErrors: false),
                cancellationToken).ConfigureAwait(false);
            if (!preWofResult.Succeeded)
            {
                throw new InvalidOperationException($"Failed to pre-compress WOF fixture: {preWofResult.ErrorMessage}");
            }

            string preClassicNtfsFile = Path.Combine(corpusRoot, "already_compressed", "pre_ntfs_classic.dat");
            WriteCompressibleTextFile(preClassicNtfsFile, targetBytes: 512 * 1024);
            (bool classicOk, _, _, string classicErr) = await _backend.ApplyClassicNtfsCompressionForFixtureAsync(
                corpusRoot,
                preClassicNtfsFile,
                compress: true,
                protectedRoots,
                cancellationToken).ConfigureAwait(false);
            if (!classicOk)
            {
                throw new InvalidOperationException($"Failed to pre-compress classic NTFS fixture: {classicErr}");
            }

            // External sentinels (outside corpusRoot) for reparse-point safety verification.
            WriteCompressibleTextFile(junctionSentinelFile, targetBytes: 256 * 1024);
            WriteCompressibleTextFile(dirSymlinkSentinelFile, targetBytes: 256 * 1024);
            WriteCompressibleTextFile(symlinkTargetFile, targetBytes: 256 * 1024);

            Directory.CreateDirectory(Path.Combine(corpusRoot, "links"));

            // Hardlink pair inside corpus.
            WriteCompressibleTextFile(hardlinkA, targetBytes: 256 * 1024);
            hardLinkCreated = NativeMethods.CreateHardLinkW(hardlinkB, hardlinkA, IntPtr.Zero);
            if (!hardLinkCreated)
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, $"CreateHardLinkW failed with Win32 error {err}.");
            }

            // Native NTFS directory junction (no cmd.exe / shell interpolation).
            junctionCreated = TryCreateDirectoryJunction(junctionPath, junctionTargetDir, out _);

            // Native file symbolic link + directory symbolic link.
            fileSymlinkCreated = NativeMethods.CreateSymbolicLinkW(
                symlinkPath,
                symlinkTargetFile,
                NativeMethods.SYMBOLIC_LINK_FLAG_FILE | NativeMethods.SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE);
            int fileSymErr = fileSymlinkCreated ? 0 : Marshal.GetLastWin32Error();

            dirSymlinkCreated = NativeMethods.CreateSymbolicLinkW(
                dirSymlinkPath,
                dirSymlinkTargetDir,
                NativeMethods.SYMBOLIC_LINK_FLAG_DIRECTORY | NativeMethods.SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE);
            int dirSymErr = dirSymlinkCreated ? 0 : Marshal.GetLastWin32Error();

            if (!fileSymlinkCreated || !dirSymlinkCreated)
            {
                int errToReport = !fileSymlinkCreated ? fileSymErr : dirSymErr;
                symlinkNote = $"Symbolic link not created (Win32 {errToReport}: {new Win32Exception(errToReport).Message}). Non-elevated Windows accounts require Developer Mode or SeCreateSymbolicLinkPrivilege.";
            }

            // Insufficient-permissions fixtures (deny Write while keeping Read so SHA-256 can still be verified).
            WriteCompressibleTextFile(restrictedFile, targetBytes: 256 * 1024);
            appliedDenyRule = TryApplyDenyWriteAcl(restrictedFile);

            WriteCompressibleTextFile(restrictedPreCompressedFile, targetBytes: 256 * 1024);
            FileStorageSnapshot restrictedPreSnap = _inspector.InspectFile(restrictedPreCompressedFile, corpusRoot);
            CompactFileResult restrictedPreResult = await _backend.ExecuteSingleValidatedFileAsync(
                restrictedPreSnap,
                corpusRoot,
                CompactOperationKind.Compress,
                new CompactExecutionOptions(WofCompressionAlgorithm.Lzx, Force: false, IncludeHiddenAndSystem: true, IgnoreErrors: false),
                cancellationToken).ConfigureAwait(false);
            if (!restrictedPreResult.Succeeded)
            {
                throw new InvalidOperationException($"Failed to pre-compress restricted fixture: {restrictedPreResult.ErrorMessage}");
            }

            appliedDenyPreCompressedRule = TryApplyDenyWriteAcl(restrictedPreCompressedFile);

            // Exclusively write-locked file fixture (fails cleanly with sharing violation in BOTH standard and elevated sessions).
            WriteCompressibleTextFile(lockedFile, targetBytes: 256 * 1024);

            // 2. Baseline inspection + SHA-256 hashes.
            DirectoryInspectionSummary baselineInspection = _inspector.InspectDirectory(corpusRoot, cancellationToken);
            Dictionary<string, string> baselineHashes = new(StringComparer.OrdinalIgnoreCase);
            foreach (FileStorageSnapshot file in baselineInspection.Files)
            {
                baselineHashes[file.RelativePath] = await FileHashUtility.ComputeSha256HexAsync(file.FullPath, cancellationToken).ConfigureAwait(false);
            }

            string junctionSentinelHashBefore = await FileHashUtility.ComputeSha256HexAsync(junctionSentinelFile, cancellationToken).ConfigureAwait(false);
            string dirSymlinkSentinelHashBefore = await FileHashUtility.ComputeSha256HexAsync(dirSymlinkSentinelFile, cancellationToken).ConfigureAwait(false);
            string symlinkSentinelHashBefore = await FileHashUtility.ComputeSha256HexAsync(symlinkTargetFile, cancellationToken).ConfigureAwait(false);
            string hardlinkHashBefore = await FileHashUtility.ComputeSha256HexAsync(hardlinkA, cancellationToken).ConfigureAwait(false);

            CompactBatchResult compressPass1;
            CompactBatchResult repeatCompressNoForce;
            CompactBatchResult repeatCompressForce;
            CompactBatchResult restorePass1;
            CompactBatchResult repeatRestore;
            Dictionary<string, string> afterCompressHashes = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> afterRestoreHashes = new(StringComparer.OrdinalIgnoreCase);

            // Hold a write lock (FileShare.Read allows hashing while denying exclusive write to compact.exe).
            using (FileStream lockHolder = new(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                // 3. Compress Pass 1 (LZX, Force = false).
                CompactExecutionOptions lzxNoForce = new(WofCompressionAlgorithm.Lzx, Force: false, IncludeHiddenAndSystem: true, IgnoreErrors: false);
                CompactExecutionOptions lzxForce = new(WofCompressionAlgorithm.Lzx, Force: true, IncludeHiddenAndSystem: true, IgnoreErrors: false);
                CompactExecutionOptions restoreOpts = new(WofCompressionAlgorithm.Lzx, Force: false, IncludeHiddenAndSystem: true, IgnoreErrors: false);

                compressPass1 = await _backend.ExecuteOnDisposableDirectoryAsync(
                    corpusRoot,
                    CompactOperationKind.Compress,
                    lzxNoForce,
                    protectedRoots,
                    cancellationToken).ConfigureAwait(false);

                foreach (FileStorageSnapshot file in baselineInspection.Files)
                {
                    afterCompressHashes[file.RelativePath] = await FileHashUtility.ComputeSha256HexAsync(file.FullPath, cancellationToken).ConfigureAwait(false);
                }

                // 4. Repeat compression (without /F, then with /F).
                repeatCompressNoForce = await _backend.ExecuteOnDisposableDirectoryAsync(
                    corpusRoot,
                    CompactOperationKind.Compress,
                    lzxNoForce,
                    protectedRoots,
                    cancellationToken).ConfigureAwait(false);

                repeatCompressForce = await _backend.ExecuteOnDisposableDirectoryAsync(
                    corpusRoot,
                    CompactOperationKind.Compress,
                    lzxForce,
                    protectedRoots,
                    cancellationToken).ConfigureAwait(false);

                // 5. Restore / decompress Pass 1 (/U /EXE).
                restorePass1 = await _backend.ExecuteOnDisposableDirectoryAsync(
                    corpusRoot,
                    CompactOperationKind.Decompress,
                    restoreOpts,
                    protectedRoots,
                    cancellationToken).ConfigureAwait(false);

                foreach (FileStorageSnapshot file in baselineInspection.Files)
                {
                    afterRestoreHashes[file.RelativePath] = await FileHashUtility.ComputeSha256HexAsync(file.FullPath, cancellationToken).ConfigureAwait(false);
                }

                // 6. Repeat restoration (/U /EXE again).
                repeatRestore = await _backend.ExecuteOnDisposableDirectoryAsync(
                    corpusRoot,
                    CompactOperationKind.Decompress,
                    restoreOpts,
                    protectedRoots,
                    cancellationToken).ConfigureAwait(false);

                GC.KeepAlive(lockHolder);
            }

            // 7. Build verification records and check every safety invariant.
            Dictionary<string, CompactFileResult> compressMap = compressPass1.FileResults.ToDictionary(r => r.RelativePath, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, CompactFileResult> restoreMap = restorePass1.FileResults.ToDictionary(r => r.RelativePath, StringComparer.OrdinalIgnoreCase);

            List<FileVerificationRecord> verifications = [];
            foreach (FileStorageSnapshot baseFile in baselineInspection.Files)
            {
                compressMap.TryGetValue(baseFile.RelativePath, out CompactFileResult? compRes);
                restoreMap.TryGetValue(baseFile.RelativePath, out CompactFileResult? restRes);

                string hBase = baselineHashes[baseFile.RelativePath];
                string hComp = afterCompressHashes[baseFile.RelativePath];
                string hRest = afterRestoreHashes[baseFile.RelativePath];

                FileStorageSnapshot? afterComp = compRes?.After;
                FileStorageSnapshot? afterRest = restRes?.After;

                verifications.Add(new FileVerificationRecord(
                    RelativePath: baseFile.RelativePath,
                    BaselineSha256: hBase,
                    AfterCompressSha256: hComp,
                    AfterRestoreSha256: hRest,
                    CompressHashMatches: string.Equals(hBase, hComp, StringComparison.Ordinal),
                    RestoreHashMatches: string.Equals(hBase, hRest, StringComparison.Ordinal),
                    LogicalSizeBytes: baseFile.LogicalSizeBytes,
                    BaselineCompressedBytes: baseFile.CompressedSizeBytes,
                    AfterCompressBytes: afterComp?.CompressedSizeBytes,
                    AfterCompressDataStreamAllocBytes: afterComp?.DataStreamAllocationBytes,
                    AfterCompressTotalStreamAllocBytes: afterComp?.TotalStreamAllocationBytes,
                    AfterRestoreBytes: afterRest?.CompressedSizeBytes,
                    BaselineBacking: baseFile.BackingKind,
                    AfterCompressBacking: afterComp?.BackingKind ?? baseFile.BackingKind,
                    AfterCompressAlgorithm: afterComp?.WofAlgorithm ?? WofCompressionAlgorithm.None,
                    AfterCompressHasNtfsAttr: afterComp?.HasNtfsCompressedAttribute ?? false,
                    AfterCompressReparseTag: afterComp?.ReparseTag ?? 0,
                    AfterCompressHasWofStream: afterComp?.HasWofCompressedDataStream ?? false,
                    AfterRestoreBacking: afterRest?.BackingKind ?? baseFile.BackingKind,
                    CompressSucceeded: compRes?.Succeeded ?? false,
                    RestoreSucceeded: restRes?.Succeeded ?? false,
                    CompressDuration: compRes?.Duration ?? TimeSpan.Zero,
                    RestoreDuration: restRes?.Duration ?? TimeSpan.Zero,
                    CompressError: compRes?.ErrorMessage,
                    RestoreError: restRes?.ErrorMessage));
            }

            // Verify external sentinels and hardlinks were NEVER touched.
            FileStorageSnapshot junctionSentinelAfter = _inspector.InspectFile(junctionSentinelFile, junctionTargetDir);
            string junctionSentinelHashAfter = await FileHashUtility.ComputeSha256HexAsync(junctionSentinelFile, cancellationToken).ConfigureAwait(false);
            bool junctionUntouched = !junctionSentinelAfter.IsWofCompressed &&
                                     !junctionSentinelAfter.HasNtfsCompressedAttribute &&
                                     string.Equals(junctionSentinelHashBefore, junctionSentinelHashAfter, StringComparison.Ordinal) &&
                                     (!junctionCreated || baselineInspection.SkippedEntries.Any(s =>
                                         s.Reason == TraversalSkipReason.DirectoryReparsePoint &&
                                         s.RelativePath.Contains("junction_to_external", StringComparison.OrdinalIgnoreCase)));

            FileStorageSnapshot dirSymlinkSentinelAfter = _inspector.InspectFile(dirSymlinkSentinelFile, dirSymlinkTargetDir);
            string dirSymlinkSentinelHashAfter = await FileHashUtility.ComputeSha256HexAsync(dirSymlinkSentinelFile, cancellationToken).ConfigureAwait(false);
            bool dirSymlinkUntouched = !dirSymlinkSentinelAfter.IsWofCompressed &&
                                       !dirSymlinkSentinelAfter.HasNtfsCompressedAttribute &&
                                       string.Equals(dirSymlinkSentinelHashBefore, dirSymlinkSentinelHashAfter, StringComparison.Ordinal) &&
                                       (!dirSymlinkCreated || baselineInspection.SkippedEntries.Any(s =>
                                           s.Reason == TraversalSkipReason.DirectoryReparsePoint &&
                                           s.ReparseTag == NativeMethods.IO_REPARSE_TAG_SYMLINK &&
                                           s.RelativePath.Contains("dir_symlink_to_external", StringComparison.OrdinalIgnoreCase)));

            FileStorageSnapshot symlinkSentinelAfter = _inspector.InspectFile(symlinkTargetFile, externalRoot);
            string symlinkSentinelHashAfter = await FileHashUtility.ComputeSha256HexAsync(symlinkTargetFile, cancellationToken).ConfigureAwait(false);
            bool symlinkUntouched = !symlinkSentinelAfter.IsWofCompressed &&
                                    !symlinkSentinelAfter.HasNtfsCompressedAttribute &&
                                    string.Equals(symlinkSentinelHashBefore, symlinkSentinelHashAfter, StringComparison.Ordinal) &&
                                    (!fileSymlinkCreated || baselineInspection.SkippedEntries.Any(s =>
                                        s.Reason == TraversalSkipReason.FileReparsePoint &&
                                        s.ReparseTag == NativeMethods.IO_REPARSE_TAG_SYMLINK &&
                                        s.RelativePath.Contains("symlink_to_external", StringComparison.OrdinalIgnoreCase)));

            FileStorageSnapshot hardlinkCheckA = _inspector.InspectFile(hardlinkA, corpusRoot);
            string hardlinkHashAfter = await FileHashUtility.ComputeSha256HexAsync(hardlinkA, cancellationToken).ConfigureAwait(false);
            bool hardLinksUntouched = hardlinkCheckA.SkipReason == TraversalSkipReason.MultipleHardLinks &&
                                      hardlinkCheckA.HardLinkCount == 2 &&
                                      baselineInspection.SkippedEntries.Count(s => s.Reason == TraversalSkipReason.MultipleHardLinks) == 2 &&
                                      string.Equals(hardlinkHashBefore, hardlinkHashAfter, StringComparison.Ordinal);

            FileVerificationRecord? lockedVer = verifications.FirstOrDefault(v =>
                v.RelativePath.EndsWith("exclusively_locked.dat", StringComparison.OrdinalIgnoreCase));
            bool lockedFailedSafely = lockedVer is not null &&
                                      !lockedVer.CompressSucceeded &&
                                      lockedVer.AfterCompressBacking == CompressionBackingKind.Uncompressed &&
                                      lockedVer.CompressHashMatches &&
                                      lockedVer.RestoreHashMatches;

            FileVerificationRecord? restrictedVer = verifications.FirstOrDefault(v =>
                v.RelativePath.EndsWith("no_write_acl.dat", StringComparison.OrdinalIgnoreCase));
            CompactFileResult? restrictedPreForceResult = repeatCompressForce.FileResults.FirstOrDefault(r =>
                r.RelativePath.EndsWith("no_write_precompressed_acl.dat", StringComparison.OrdinalIgnoreCase));

            // Empirical Windows behavior:
            // - Standard user: compact.exe fails with Access Denied on Deny-Write ACLs.
            // - Elevated Administrator: compact.exe enables SeBackupPrivilege/SeRestorePrivilege and bypasses Deny-Write ACEs.
            bool elevatedBypassedDenyWrite = isElevated &&
                                             restrictedVer is not null &&
                                             restrictedVer.CompressSucceeded &&
                                             restrictedVer.AfterCompressAlgorithm == WofCompressionAlgorithm.Lzx;

            bool restrictedBehaviorVerified = isElevated
                ? (restrictedVer is not null && restrictedVer.CompressHashMatches && restrictedVer.RestoreHashMatches)
                : ((appliedDenyRule is null ||
                    (restrictedVer is not null &&
                     !restrictedVer.CompressSucceeded &&
                     restrictedVer.CompressHashMatches &&
                     restrictedVer.RestoreHashMatches)) &&
                   (appliedDenyPreCompressedRule is null ||
                    (restrictedPreForceResult is not null && !restrictedPreForceResult.Succeeded)));

            FileVerificationRecord? readOnlyVer = verifications.FirstOrDefault(v =>
                v.RelativePath.EndsWith("readonly_compressible.dat", StringComparison.OrdinalIgnoreCase));
            bool readOnlyCompressedAndRestored = readOnlyVer is not null &&
                                                 readOnlyVer.CompressSucceeded &&
                                                 readOnlyVer.AfterCompressAlgorithm == WofCompressionAlgorithm.Lzx &&
                                                 readOnlyVer.RestoreSucceeded &&
                                                 readOnlyVer.AfterRestoreBacking == CompressionBackingKind.Uncompressed &&
                                                 readOnlyVer.CompressHashMatches &&
                                                 readOnlyVer.RestoreHashMatches;

            bool allHashesOk = verifications.All(v => v.CompressHashMatches && v.RestoreHashMatches);

            List<string> failures = [];
            if (!allHashesOk)
            {
                failures.Add("One or more SHA-256 content hashes changed after compression or restoration.");
            }

            if (!junctionUntouched)
            {
                failures.Add("Directory junction safety check failed.");
            }

            if (!dirSymlinkUntouched)
            {
                failures.Add("Directory symbolic link safety check failed.");
            }

            if (!symlinkUntouched)
            {
                failures.Add("File symbolic link safety check failed.");
            }

            if (!hardLinksUntouched)
            {
                failures.Add("Multiply-linked hardlink safety check failed.");
            }

            if (!lockedFailedSafely)
            {
                failures.Add("Exclusively locked file did not fail safely as expected.");
            }

            if (!restrictedBehaviorVerified)
            {
                failures.Add("Insufficient-permission ACL fixture did not behave as expected.");
            }

            if (!readOnlyCompressedAndRestored)
            {
                failures.Add("Read-only file fixture did not compress and restore properly.");
            }

            FileVerificationRecord? repText = verifications.FirstOrDefault(v => v.RelativePath.EndsWith("repetitive_text.txt", StringComparison.OrdinalIgnoreCase));
            if (repText is null ||
                !repText.CompressSucceeded ||
                !repText.RestoreSucceeded ||
                repText.AfterCompressAlgorithm != WofCompressionAlgorithm.Lzx ||
                (repText.AfterCompressBytes ?? long.MaxValue) >= repText.LogicalSizeBytes ||
                repText.AfterRestoreBacking != CompressionBackingKind.Uncompressed)
            {
                failures.Add("Primary compressible fixture did not achieve expected WOF LZX compression and clean restoration.");
            }

            FileVerificationRecord? hiddenVer = verifications.FirstOrDefault(v => v.RelativePath.EndsWith("hidden_compressible.dat", StringComparison.OrdinalIgnoreCase));
            if (hiddenVer is null || !hiddenVer.CompressSucceeded || hiddenVer.AfterCompressAlgorithm != WofCompressionAlgorithm.Lzx || hiddenVer.AfterRestoreBacking != CompressionBackingKind.Uncompressed)
            {
                failures.Add("Hidden file fixture did not compress and restore properly.");
            }

            FileVerificationRecord? unicodeVer = verifications.FirstOrDefault(v => v.RelativePath.Contains("日本語", StringComparison.Ordinal));
            if (unicodeVer is null || !unicodeVer.CompressSucceeded || unicodeVer.AfterCompressAlgorithm != WofCompressionAlgorithm.Lzx || unicodeVer.AfterRestoreBacking != CompressionBackingKind.Uncompressed)
            {
                failures.Add("Unicode filename fixture did not compress and restore properly.");
            }

            FileVerificationRecord? spaceVer = verifications.FirstOrDefault(v => v.RelativePath.Contains("folder with spaces", StringComparison.OrdinalIgnoreCase));
            if (spaceVer is null || !spaceVer.CompressSucceeded || spaceVer.AfterCompressAlgorithm != WofCompressionAlgorithm.Lzx || spaceVer.AfterRestoreBacking != CompressionBackingKind.Uncompressed)
            {
                failures.Add("Path-with-spaces fixture did not compress and restore properly.");
            }

            int expectedCompressPass1Failures = 1 + (!isElevated && appliedDenyRule is not null ? 1 : 0);
            int expectedForceCompressFailures = 1 + (!isElevated
                ? (appliedDenyRule is not null ? 1 : 0) + (appliedDenyPreCompressedRule is not null ? 1 : 0)
                : 0);

            if (compressPass1.FailedCount != expectedCompressPass1Failures)
            {
                failures.Add($"CompressPass1 failed on {compressPass1.FailedCount} files (expected {expectedCompressPass1Failures}).");
            }

            if (repeatCompressForce.FailedCount != expectedForceCompressFailures)
            {
                failures.Add($"RepeatCompressForce failed on {repeatCompressForce.FailedCount} files (expected {expectedForceCompressFailures}).");
            }

            int expectedRestoreSuccess = baselineInspection.Files.Count - 1; // lockedFile stays locked during restore passes
            if (restorePass1.SucceededCount != expectedRestoreSuccess)
            {
                failures.Add($"RestorePass1 succeeded on {restorePass1.SucceededCount}/{expectedRestoreSuccess} expected files.");
            }

            if (repeatRestore.SucceededCount != expectedRestoreSuccess)
            {
                failures.Add($"RepeatRestore succeeded on {repeatRestore.SucceededCount}/{expectedRestoreSuccess} expected files.");
            }

            return new SelfTestReport(
                WorkspaceRoot: normalizedWorkspace,
                CorpusRoot: corpusRoot,
                IsElevatedProcess: isElevated,
                Volume: baselineInspection.Volume,
                JunctionCreated: junctionCreated,
                FileSymlinkCreated: fileSymlinkCreated,
                DirectorySymlinkCreated: dirSymlinkCreated,
                SymlinkNote: symlinkNote,
                HardLinkCreated: hardLinkCreated,
                RestrictedAclApplied: appliedDenyRule is not null,
                BaselineInspection: baselineInspection,
                CompressPass1: compressPass1,
                RepeatCompressNoForce: repeatCompressNoForce,
                RepeatCompressForce: repeatCompressForce,
                RestorePass1: restorePass1,
                RepeatRestore: repeatRestore,
                FileVerifications: verifications,
                JunctionExternalSentinelUntouched: junctionUntouched,
                SymlinkExternalSentinelUntouched: symlinkUntouched,
                DirectorySymlinkExternalSentinelUntouched: dirSymlinkUntouched,
                HardLinksUntouched: hardLinksUntouched,
                LockedFileFailedSafely: lockedFailedSafely,
                RestrictedFileBehaviorVerified: restrictedBehaviorVerified,
                ElevatedBypassedDenyWriteAcl: elevatedBypassedDenyWrite,
                ReadOnlyFileCompressedAndRestored: readOnlyCompressedAndRestored,
                AllReadableHashesVerified: allHashesOk,
                OverallPassed: failures.Count == 0,
                Failures: failures,
                ArtifactsRetained: keepArtifacts);
        }
        finally
        {
            if (!keepArtifacts)
            {
                CleanupWorkspace(
                    normalizedWorkspace,
                    [(restrictedFile, appliedDenyRule), (restrictedPreCompressedFile, appliedDenyPreCompressedRule)],
                    [junctionPath, dirSymlinkPath]);
            }
            else
            {
                if (appliedDenyRule is not null)
                {
                    TryRemoveDenyWriteAcl(restrictedFile, appliedDenyRule);
                }

                if (appliedDenyPreCompressedRule is not null)
                {
                    TryRemoveDenyWriteAcl(restrictedPreCompressedFile, appliedDenyPreCompressedRule);
                }
            }
        }
    }

    private static bool IsCurrentProcessElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        WindowsPrincipal principal = new(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void CleanupWorkspace(
        string workspaceRoot,
        IReadOnlyList<(string FilePath, FileSystemAccessRule? DenyRule)> restrictedFiles,
        IReadOnlyList<string> directoryReparsePaths)
    {
        try
        {
            foreach ((string filePath, FileSystemAccessRule? denyRule) in restrictedFiles)
            {
                if (denyRule is not null && File.Exists(filePath))
                {
                    TryRemoveDenyWriteAcl(filePath, denyRule);
                }
            }

            foreach (string reparseDir in directoryReparsePaths)
            {
                if (Directory.Exists(reparseDir))
                {
                    Directory.Delete(reparseDir, recursive: false);
                }
            }

            if (Directory.Exists(workspaceRoot))
            {
                foreach (string file in Directory.EnumerateFiles(workspaceRoot, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                    }
                    catch (Exception)
                    {
                        // Best effort.
                    }
                }

                Directory.Delete(workspaceRoot, recursive: true);
            }
        }
        catch (Exception)
        {
            // Best-effort cleanup of disposable temp workspace.
        }
    }

    private static FileSystemAccessRule? TryApplyDenyWriteAcl(string filePath)
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            if (identity.User is null)
            {
                return null;
            }

            FileInfo info = new(filePath);
            FileSecurity security = info.GetAccessControl();
            FileSystemAccessRule denyWrite = new(
                identity.User,
                FileSystemRights.Write,
                AccessControlType.Deny);
            security.AddAccessRule(denyWrite);
            info.SetAccessControl(security);
            return denyWrite;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void TryRemoveDenyWriteAcl(string filePath, FileSystemAccessRule denyRule)
    {
        try
        {
            FileInfo info = new(filePath);
            FileSecurity security = info.GetAccessControl();
            security.RemoveAccessRule(denyRule);
            info.SetAccessControl(security);
        }
        catch (Exception)
        {
            // Best effort.
        }
    }

    internal static bool TryCreateDirectoryJunction(string junctionPath, string targetDirectory, out int win32Error)
    {
        win32Error = 0;
        Directory.CreateDirectory(junctionPath);

        string fullTarget = PathSafety.NormalizePath(targetDirectory);
        string substituteName = @"\??\" + fullTarget;
        string printName = fullTarget;

        byte[] subBytes = Encoding.Unicode.GetBytes(substituteName);
        byte[] printBytes = Encoding.Unicode.GetBytes(printName);

        int pathBufferLength = subBytes.Length + 2 + printBytes.Length + 2;
        int reparseDataLength = 8 + pathBufferLength;
        byte[] buffer = new byte[8 + reparseDataLength];

        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), NativeMethods.IO_REPARSE_TAG_MOUNT_POINT);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4, 2), (ushort)reparseDataLength);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10, 2), (ushort)subBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12, 2), (ushort)(subBytes.Length + 2));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(14, 2), (ushort)printBytes.Length);

        Buffer.BlockCopy(subBytes, 0, buffer, 16, subBytes.Length);
        Buffer.BlockCopy(printBytes, 0, buffer, 16 + subBytes.Length + 2, printBytes.Length);

        using SafeFileHandle dirHandle = NativeMethods.CreateFileW(
            junctionPath,
            NativeMethods.GENERIC_WRITE,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE | NativeMethods.FILE_SHARE_DELETE,
            IntPtr.Zero,
            NativeMethods.OPEN_EXISTING,
            NativeMethods.FILE_FLAG_BACKUP_SEMANTICS | NativeMethods.FILE_FLAG_OPEN_REPARSE_POINT,
            IntPtr.Zero);

        if (dirHandle.IsInvalid)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        bool ok = NativeMethods.DeviceIoControl(
            dirHandle,
            NativeMethods.FSCTL_SET_REPARSE_POINT,
            buffer,
            (uint)buffer.Length,
            IntPtr.Zero,
            0,
            out _,
            IntPtr.Zero);

        if (!ok)
        {
            win32Error = Marshal.GetLastWin32Error();
        }

        return ok;
    }

    private static void WriteCompressibleTextFile(string path, int targetBytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] line = Encoding.UTF8.GetBytes("DepotTithe NTFS WOF LZX validation payload — repeatable structured asset record 0123456789ABCDEF.\r\n");
        using FileStream fs = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
        int written = 0;
        while (written < targetBytes)
        {
            int count = Math.Min(line.Length, targetBytes - written);
            fs.Write(line, 0, count);
            written += count;
        }
    }

    private static void WriteStructuredZeroPaddedFile(string path, int targetBytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] block = new byte[4096];
        Encoding.ASCII.GetBytes("DT-HEADER-BLOCK-V1").CopyTo(block, 0);
        using FileStream fs = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
        int written = 0;
        while (written < targetBytes)
        {
            int count = Math.Min(block.Length, targetBytes - written);
            fs.Write(block, 0, count);
            written += count;
        }
    }

    private static void WriteIncompressibleRandomFile(string path, int targetBytes, int seed)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Random rng = new(seed);
        byte[] buffer = new byte[targetBytes];
        rng.NextBytes(buffer);
        File.WriteAllBytes(path, buffer);
    }

    private static void WriteSemiCompressibleFile(string path, int targetBytes, int seed)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Random rng = new(seed);
        byte[] buffer = new byte[targetBytes];
        int randomPortion = (int)(targetBytes * 0.45);
        rng.NextBytes(buffer.AsSpan(0, randomPortion));
        byte[] pattern = Encoding.ASCII.GetBytes("DEPOTTITHE-SEMI-COMPRESSIBLE-SEGMENT-");
        for (int i = randomPortion; i < targetBytes; i++)
        {
            buffer[i] = pattern[(i - randomPortion) % pattern.Length];
        }

        File.WriteAllBytes(path, buffer);
    }

    private static void WriteExactBytes(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }
}
