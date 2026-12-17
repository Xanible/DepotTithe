using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DepotTithe.Core.Compression;
using DepotTithe.Core.Safety;
using DepotTithe.Core.Storage;
using DepotTithe.Windows.Interop;
using DepotTithe.Windows.Storage;
using Microsoft.Win32.SafeHandles;

namespace DepotTithe.Windows.Compression;

/// <summary>
/// Direct Win32 Windows Overlay Filter (WOF) backend using FSCTL_SET_EXTERNAL_BACKING (0x0009030C)
/// and FSCTL_DELETE_EXTERNAL_BACKING (0x00090314) via DeviceIoControl.
/// Eliminates per-file process spawning while enforcing identical containment, reparse-point, and hardlink invariants.
/// </summary>
public sealed class WofNativeBackend : ICompressionBackend
{
    private readonly WindowsFileInspector _inspector;

    public WofNativeBackend(WindowsFileInspector? inspector = null)
    {
        _inspector = inspector ?? new WindowsFileInspector();
    }

    public CompressionBackendKind BackendKind => CompressionBackendKind.WofNative;

    public async Task<CompactBatchResult> ExecuteOnDisposableDirectoryAsync(
        string disposableRoot,
        CompactOperationKind operation,
        CompactExecutionOptions? options = null,
        IEnumerable<string>? protectedRoots = null,
        IProgress<CompressionProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!PathSafety.TryValidateDisposableTestRoot(disposableRoot, protectedRoots, out string normalizedRoot, out string? rejection))
        {
            throw new InvalidOperationException(rejection ?? "Refused to execute mutating compression outside a validated disposable test root.");
        }

        CompactExecutionOptions effectiveOptions = options ?? new CompactExecutionOptions(
            Algorithm: WofCompressionAlgorithm.Lzx,
            Force: false,
            IncludeHiddenAndSystem: true,
            IgnoreErrors: false,
            MaxConcurrency: Math.Clamp(Environment.ProcessorCount / 2, 1, 8));

        DirectoryInspectionSummary inspection = _inspector.InspectDirectory(normalizedRoot, cancellationToken);
        return await ExecuteOnValidatedFilesAsync(
            normalizedRoot,
            inspection.Files,
            inspection.SkippedEntries,
            operation,
            effectiveOptions,
            progress,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<CompactBatchResult> ExecuteOnValidatedFilesAsync(
        string approvedRoot,
        IReadOnlyList<FileStorageSnapshot> targetFiles,
        IReadOnlyList<SkippedEntry> skippedEntries,
        CompactOperationKind operation,
        CompactExecutionOptions options,
        IProgress<CompressionProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string normalizedRoot = PathSafety.NormalizePath(approvedRoot);
        VolumeStorageInfo? volBefore = _inspector.InspectVolume(normalizedRoot);
        if (volBefore is null || !volBefore.IsNtfs || !volBefore.SupportsFileCompression)
        {
            throw new InvalidOperationException(
                $"Target root '{normalizedRoot}' is not on an NTFS volume supporting file compression (detected: {volBefore?.FileSystemName ?? "unknown"}).");
        }

        int maxConcurrency = Math.Clamp(options.MaxConcurrency, 1, Math.Max(1, Environment.ProcessorCount));
        Stopwatch totalWatch = Stopwatch.StartNew();
        ConcurrentBag<CompactFileResult> bag = [];
        int completed = 0;

        await Parallel.ForEachAsync(
            targetFiles,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = maxConcurrency,
                CancellationToken = cancellationToken,
            },
            async (before, ct) =>
            {
                CompactFileResult result = await ExecuteSingleValidatedFileAsync(
                    before,
                    normalizedRoot,
                    operation,
                    options,
                    ct).ConfigureAwait(false);

                bag.Add(result);
                int done = Interlocked.Increment(ref completed);
                progress?.Report(new CompressionProgressUpdate(done, targetFiles.Count, before.RelativePath, result.Succeeded));
            }).ConfigureAwait(false);

        totalWatch.Stop();
        VolumeStorageInfo? volAfter = _inspector.InspectVolume(normalizedRoot);

        List<CompactFileResult> ordered = bag
            .OrderBy(r => r.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new CompactBatchResult(
            ApprovedRoot: normalizedRoot,
            Operation: operation,
            Algorithm: options.Algorithm,
            Force: options.Force,
            TotalDuration: totalWatch.Elapsed,
            FileResults: ordered,
            SkippedEntries: skippedEntries,
            VolumeFreeBytesBefore: volBefore.FreeBytes,
            VolumeFreeBytesAfter: volAfter?.FreeBytes);
    }

    public Task<CompactFileResult> ExecuteSingleValidatedFileAsync(
        FileStorageSnapshot before,
        string approvedRoot,
        CompactOperationKind operation,
        CompactExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!PathSafety.IsPathWithinRoot(before.FullPath, approvedRoot, allowEqual: false))
        {
            throw new InvalidOperationException("Target file is outside the approved root.");
        }

        if (!before.IsEligibleForMutation)
        {
            throw new InvalidOperationException($"Target file is not eligible for mutation: {before.SkipReason}");
        }

        return Task.Run(() => ExecuteSingleSync(before, approvedRoot, operation, options, cancellationToken), cancellationToken);
    }

    private CompactFileResult ExecuteSingleSync(
        FileStorageSnapshot before,
        string approvedRoot,
        CompactOperationKind operation,
        CompactExecutionOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Stopwatch watch = Stopwatch.StartNew();

        // Re-verify right before mutation that target has not become a symlink/junction/hardlink.
        FileStorageSnapshot current = _inspector.InspectFile(before.FullPath, approvedRoot);
        if (!current.IsEligibleForMutation)
        {
            watch.Stop();
            return new CompactFileResult(
                before.FullPath,
                before.RelativePath,
                operation,
                Succeeded: false,
                ExitCode: -1,
                Duration: watch.Elapsed,
                Before: before,
                After: current,
                StandardOutput: string.Empty,
                StandardError: string.Empty,
                ErrorMessage: $"Target became ineligible before mutation: {current.SkipReason} ({current.DiagnosticMessage})");
        }

        // Fast idempotent no-op checks matching compact.exe semantics.
        if (operation == CompactOperationKind.Compress)
        {
            if (current.LogicalSizeBytes == 0)
            {
                watch.Stop();
                return new CompactFileResult(
                    before.FullPath,
                    before.RelativePath,
                    operation,
                    Succeeded: true,
                    ExitCode: 0,
                    Duration: watch.Elapsed,
                    Before: before,
                    After: current,
                    StandardOutput: "Empty file skipped (no compression needed).",
                    StandardError: string.Empty);
            }

            if (!options.Force &&
                (current.IsWofCompressed || current.BackingKind == CompressionBackingKind.NtfsClassic))
            {
                watch.Stop();
                return new CompactFileResult(
                    before.FullPath,
                    before.RelativePath,
                    operation,
                    Succeeded: true,
                    ExitCode: 0,
                    Duration: watch.Elapsed,
                    Before: before,
                    After: current,
                    StandardOutput: $"Already compressed ({current.BackingKind}/{current.WofAlgorithm}); skipped without Force.",
                    StandardError: string.Empty);
            }
        }
        else if (!current.IsWofCompressed)
        {
            watch.Stop();
            return new CompactFileResult(
                before.FullPath,
                before.RelativePath,
                operation,
                Succeeded: true,
                ExitCode: 0,
                Duration: watch.Elapsed,
                Before: before,
                After: current,
                StandardOutput: "File is not WOF-compressed; nothing to restore.",
                StandardError: string.Empty);
        }

        string win32Path = WindowsFileInspector.ToWin32Path(before.FullPath);

        // Temporarily clear ReadOnly only if required to acquire write access for WOF FSCTL, then always restore it.
        bool clearedReadOnly = false;
        FileAttributes originalAttributes = current.Attributes;

        try
        {
            (bool ok, int win32Err, string note) = operation == CompactOperationKind.Compress
                ? ApplyWofCompression(win32Path, current, options, ref clearedReadOnly, originalAttributes)
                : RemoveWofCompression(win32Path, ref clearedReadOnly, originalAttributes);

            watch.Stop();
            FileStorageSnapshot after = _inspector.InspectFile(before.FullPath, approvedRoot);

            return new CompactFileResult(
                FullPath: before.FullPath,
                RelativePath: before.RelativePath,
                Operation: operation,
                Succeeded: ok,
                ExitCode: ok ? 0 : win32Err,
                Duration: watch.Elapsed,
                Before: before,
                After: after,
                StandardOutput: ok ? note : string.Empty,
                StandardError: ok ? string.Empty : note,
                ErrorMessage: ok ? null : note);
        }
        finally
        {
            if (clearedReadOnly)
            {
                try
                {
                    File.SetAttributes(before.FullPath, originalAttributes);
                }
                catch (Exception)
                {
                    // Best-effort restore of original ReadOnly attribute.
                }
            }
        }
    }

    private static (bool Succeeded, int Win32Error, string Note) ApplyWofCompression(
        string win32Path,
        FileStorageSnapshot current,
        CompactExecutionOptions options,
        ref bool clearedReadOnly,
        FileAttributes originalAttributes)
    {
        uint nativeAlgo = MapToNativeAlgorithm(options.Algorithm);

        using SafeFileHandle handle = OpenForWofFsctl(win32Path, forCompress: true, originalAttributes, ref clearedReadOnly, out int openErr);
        if (handle.IsInvalid)
        {
            return (false, openErr, $"CreateFileW failed (Win32 {openErr}): {new Win32Exception(openErr).Message}");
        }

        // When forcing re-compression on an already-WOF-backed file, remove existing WOF backing first
        // so FSCTL_SET_EXTERNAL_BACKING cleanly re-compresses with the requested algorithm.
        if (options.Force && current.IsWofCompressed)
        {
            _ = NativeMethods.DeviceIoControl(
                handle,
                NativeMethods.FSCTL_DELETE_EXTERNAL_BACKING,
                [],
                0,
                IntPtr.Zero,
                0,
                out _,
                IntPtr.Zero);
        }

        byte[] input = BuildSetExternalBackingBuffer(nativeAlgo);
        bool ok = NativeMethods.DeviceIoControl(
            handle,
            NativeMethods.FSCTL_SET_EXTERNAL_BACKING,
            input,
            (uint)input.Length,
            IntPtr.Zero,
            0,
            out _,
            IntPtr.Zero);

        if (ok)
        {
            return (true, 0, $"Compressed via FSCTL_SET_EXTERNAL_BACKING ({options.Algorithm}).");
        }

        int err = Marshal.GetLastWin32Error();
        if (err == NativeMethods.ERROR_COMPRESSION_NOT_BENEFICIAL)
        {
            return (true, 0, "WOF skipped compression: not beneficial (ERROR_COMPRESSION_NOT_BENEFICIAL).");
        }

        return (false, err, $"FSCTL_SET_EXTERNAL_BACKING failed (Win32 {err}): {new Win32Exception(err).Message}");
    }

    private static (bool Succeeded, int Win32Error, string Note) RemoveWofCompression(
        string win32Path,
        ref bool clearedReadOnly,
        FileAttributes originalAttributes)
    {
        using SafeFileHandle handle = OpenForWofFsctl(win32Path, forCompress: false, originalAttributes, ref clearedReadOnly, out int openErr);
        if (handle.IsInvalid)
        {
            return (false, openErr, $"CreateFileW failed (Win32 {openErr}): {new Win32Exception(openErr).Message}");
        }

        bool ok = NativeMethods.DeviceIoControl(
            handle,
            NativeMethods.FSCTL_DELETE_EXTERNAL_BACKING,
            [],
            0,
            IntPtr.Zero,
            0,
            out _,
            IntPtr.Zero);

        if (ok)
        {
            return (true, 0, "Decompressed via FSCTL_DELETE_EXTERNAL_BACKING.");
        }

        int err = Marshal.GetLastWin32Error();
        if (err == NativeMethods.ERROR_OBJECT_NOT_EXTERNALLY_BACKED)
        {
            return (true, 0, "File was already not externally backed (ERROR_OBJECT_NOT_EXTERNALLY_BACKED).");
        }

        return (false, err, $"FSCTL_DELETE_EXTERNAL_BACKING failed (Win32 {err}): {new Win32Exception(err).Message}");
    }

    private static SafeFileHandle OpenForWofFsctl(
        string win32Path,
        bool forCompress,
        FileAttributes originalAttributes,
        ref bool clearedReadOnly,
        out int win32Error)
    {
        // Note: WOF FSCTLs reject conflicting writers; FILE_SHARE_READ allows read-only observers while rejecting open writers.
        uint desiredAccess = forCompress
            ? NativeMethods.FILE_READ_DATA | NativeMethods.FILE_WRITE_DATA | NativeMethods.FILE_READ_ATTRIBUTES | NativeMethods.FILE_WRITE_ATTRIBUTES
            : NativeMethods.FILE_READ_DATA | NativeMethods.FILE_READ_ATTRIBUTES;

        SafeFileHandle handle = NativeMethods.CreateFileW(
            win32Path,
            desiredAccess,
            NativeMethods.FILE_SHARE_READ,
            IntPtr.Zero,
            NativeMethods.OPEN_EXISTING,
            NativeMethods.FILE_FLAG_BACKUP_SEMANTICS,
            IntPtr.Zero);

        if (!handle.IsInvalid)
        {
            win32Error = 0;
            return handle;
        }

        int err = Marshal.GetLastWin32Error();

        // If ReadOnly prevented write open, temporarily clear ReadOnly and retry once.
        if (forCompress &&
            err == NativeMethods.ERROR_ACCESS_DENIED &&
            (originalAttributes & FileAttributes.ReadOnly) != 0)
        {
            handle.Dispose();
            try
            {
                File.SetAttributes(win32Path, originalAttributes & ~FileAttributes.ReadOnly);
                clearedReadOnly = true;

                SafeFileHandle retry = NativeMethods.CreateFileW(
                    win32Path,
                    desiredAccess,
                    NativeMethods.FILE_SHARE_READ,
                    IntPtr.Zero,
                    NativeMethods.OPEN_EXISTING,
                    NativeMethods.FILE_FLAG_BACKUP_SEMANTICS,
                    IntPtr.Zero);

                win32Error = retry.IsInvalid ? Marshal.GetLastWin32Error() : 0;
                return retry;
            }
            catch (Exception)
            {
                // Fall through with original Win32 error.
            }
        }

        win32Error = err;
        return handle;
    }

    internal static byte[] BuildSetExternalBackingBuffer(uint nativeAlgorithm)
    {
        // WOF_EXTERNAL_INFO (8 bytes) + FILE_PROVIDER_EXTERNAL_INFO_V1 (12 bytes) = 20 bytes
        byte[] buffer = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), NativeMethods.WOF_CURRENT_VERSION);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4, 4), NativeMethods.WOF_PROVIDER_FILE);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8, 4), NativeMethods.FILE_PROVIDER_CURRENT_VERSION);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12, 4), nativeAlgorithm);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16, 4), 0u); // Flags = 0
        return buffer;
    }

    private static uint MapToNativeAlgorithm(WofCompressionAlgorithm algorithm) => algorithm switch
    {
        WofCompressionAlgorithm.Xpress4K => NativeMethods.FILE_PROVIDER_COMPRESSION_XPRESS4K,
        WofCompressionAlgorithm.Lzx => NativeMethods.FILE_PROVIDER_COMPRESSION_LZX,
        WofCompressionAlgorithm.Xpress8K => NativeMethods.FILE_PROVIDER_COMPRESSION_XPRESS8K,
        WofCompressionAlgorithm.Xpress16K => NativeMethods.FILE_PROVIDER_COMPRESSION_XPRESS16K,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm), $"Unsupported WOF algorithm: {algorithm}"),
    };
}
