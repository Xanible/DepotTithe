using System.Diagnostics;
using DepotTithe.Core.Compression;
using DepotTithe.Core.Safety;
using DepotTithe.Core.Storage;
using DepotTithe.Windows.Storage;

namespace DepotTithe.Windows.Compression;

public sealed class CompactExeBackend : ICompressionBackend
{
    private readonly WindowsFileInspector _inspector;

    public CompactExeBackend(WindowsFileInspector? inspector = null)
    {
        _inspector = inspector ?? new WindowsFileInspector();
    }

    public CompressionBackendKind BackendKind => CompressionBackendKind.CompactExe;

    public string CompactExecutablePath { get; } = Path.Combine(Environment.SystemDirectory, "compact.exe");

    public bool IsCompactExecutableAvailable() => File.Exists(CompactExecutablePath);

    public static IReadOnlyList<string> BuildFileArguments(
        CompactOperationKind operation,
        CompactExecutionOptions options,
        string targetFilePath)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFilePath);

        if (targetFilePath.Contains('*') || targetFilePath.Contains('?'))
        {
            throw new ArgumentException("Wildcard characters are not permitted in supervised compact.exe file targets.", nameof(targetFilePath));
        }

        if (targetFilePath.TrimStart().StartsWith('/'))
        {
            throw new ArgumentException("Target file path must not look like a compact.exe switch.", nameof(targetFilePath));
        }

        List<string> args = [];

        if (operation == CompactOperationKind.Compress)
        {
            string algoToken = options.Algorithm switch
            {
                WofCompressionAlgorithm.Lzx => "LZX",
                WofCompressionAlgorithm.Xpress4K => "XPRESS4K",
                WofCompressionAlgorithm.Xpress8K => "XPRESS8K",
                WofCompressionAlgorithm.Xpress16K => "XPRESS16K",
                _ => throw new ArgumentOutOfRangeException(nameof(options), $"Unsupported WOF algorithm: {options.Algorithm}"),
            };

            args.Add("/C");
            args.Add($"/EXE:{algoToken}");
        }
        else
        {
            args.Add("/U");
            args.Add("/EXE");
        }

        if (options.IncludeHiddenAndSystem)
        {
            args.Add("/A");
        }

        if (options.Force)
        {
            args.Add("/F");
        }

        if (options.IgnoreErrors)
        {
            args.Add("/I");
        }

        args.Add(targetFilePath);

        AssertSafeArguments(args);
        return args;
    }

    public static IReadOnlyList<string> BuildClassicNtfsFixtureArguments(string targetFilePath, bool compress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetFilePath);

        List<string> args = [compress ? "/C" : "/U", "/A", "/F", targetFilePath];
        AssertSafeArguments(args);
        return args;
    }

    public async Task<CompactBatchResult> ExecuteOnDisposableDirectoryAsync(
        string disposableRoot,
        CompactOperationKind operation,
        CompactExecutionOptions? options = null,
        IEnumerable<string>? protectedRoots = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsCompactExecutableAvailable())
        {
            throw new FileNotFoundException("Windows compact.exe was not found in System32.", CompactExecutablePath);
        }

        if (!PathSafety.TryValidateDisposableTestRoot(disposableRoot, protectedRoots, out string normalizedRoot, out string? rejection))
        {
            throw new InvalidOperationException(rejection ?? "Refused to execute mutating compression outside a validated disposable test root.");
        }

        // Default single-file supervised invocations to IgnoreErrors=false so compact.exe never masks
        // a per-file failure behind exit code 0 while our batch loop handles partial failures cleanly.
        CompactExecutionOptions effectiveOptions = options ?? new CompactExecutionOptions(
            Algorithm: WofCompressionAlgorithm.Lzx,
            Force: false,
            IncludeHiddenAndSystem: true,
            IgnoreErrors: false);

        DirectoryInspectionSummary inspection = _inspector.InspectDirectory(normalizedRoot, cancellationToken);
        return await ExecuteOnValidatedFilesAsync(
            normalizedRoot,
            inspection.Files,
            inspection.SkippedEntries,
            operation,
            effectiveOptions,
            progress: null,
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
        if (!IsCompactExecutableAvailable())
        {
            throw new FileNotFoundException("Windows compact.exe was not found in System32.", CompactExecutablePath);
        }

        string normalizedRoot = PathSafety.NormalizePath(approvedRoot);
        VolumeStorageInfo? volBefore = _inspector.InspectVolume(normalizedRoot);
        if (volBefore is null || !volBefore.IsNtfs || !volBefore.SupportsFileCompression)
        {
            throw new InvalidOperationException(
                $"Target root '{normalizedRoot}' is not on an NTFS volume supporting file compression (detected: {volBefore?.FileSystemName ?? "unknown"}).");
        }

        Stopwatch totalWatch = Stopwatch.StartNew();
        List<CompactFileResult> results = new(targetFiles.Count);
        int completed = 0;

        foreach (FileStorageSnapshot before in targetFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!PathSafety.IsPathWithinRoot(before.FullPath, normalizedRoot, allowEqual: false))
            {
                results.Add(new CompactFileResult(
                    before.FullPath,
                    before.RelativePath,
                    operation,
                    Succeeded: false,
                    ExitCode: -1,
                    Duration: TimeSpan.Zero,
                    Before: before,
                    After: null,
                    StandardOutput: string.Empty,
                    StandardError: string.Empty,
                    ErrorMessage: "File path failed root containment check before execution."));
                completed++;
                progress?.Report(new CompressionProgressUpdate(completed, targetFiles.Count, before.RelativePath, false));
                continue;
            }

            CompactFileResult fileResult = await ExecuteSingleValidatedFileAsync(
                before,
                normalizedRoot,
                operation,
                options,
                cancellationToken).ConfigureAwait(false);

            results.Add(fileResult);
            completed++;
            progress?.Report(new CompressionProgressUpdate(completed, targetFiles.Count, before.RelativePath, fileResult.Succeeded));
        }

        totalWatch.Stop();
        VolumeStorageInfo? volAfter = _inspector.InspectVolume(normalizedRoot);

        return new CompactBatchResult(
            ApprovedRoot: normalizedRoot,
            Operation: operation,
            Algorithm: options.Algorithm,
            Force: options.Force,
            TotalDuration: totalWatch.Elapsed,
            FileResults: results,
            SkippedEntries: skippedEntries,
            VolumeFreeBytesBefore: volBefore.FreeBytes,
            VolumeFreeBytesAfter: volAfter?.FreeBytes);
    }

    public async Task<CompactFileResult> ExecuteSingleValidatedFileAsync(
        FileStorageSnapshot before,
        string approvedRoot,
        CompactOperationKind operation,
        CompactExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!PathSafety.IsPathWithinRoot(before.FullPath, approvedRoot, allowEqual: false))
        {
            throw new InvalidOperationException("Target file is outside the approved root.");
        }

        if (!before.IsEligibleForMutation)
        {
            throw new InvalidOperationException($"Target file is not eligible for mutation: {before.SkipReason}");
        }

        IReadOnlyList<string> args = BuildFileArguments(operation, options, before.FullPath);
        TimeSpan timeout = options.PerFileTimeout ?? TimeSpan.FromMinutes(2);

        (int exitCode, string stdout, string stderr, TimeSpan duration, string? processError) =
            await RunCompactProcessAsync(args, timeout, cancellationToken).ConfigureAwait(false);

        FileStorageSnapshot after = _inspector.InspectFile(before.FullPath, approvedRoot);
        bool succeeded = exitCode == 0 && processError is null;

        return new CompactFileResult(
            FullPath: before.FullPath,
            RelativePath: before.RelativePath,
            Operation: operation,
            Succeeded: succeeded,
            ExitCode: exitCode,
            Duration: duration,
            Before: before,
            After: after,
            StandardOutput: stdout,
            StandardError: stderr,
            ErrorMessage: processError ?? (succeeded ? null : BuildFailureSummary(exitCode, stdout, stderr)));
    }

    public async Task<(bool Succeeded, int ExitCode, string StdOut, string StdErr)> ApplyClassicNtfsCompressionForFixtureAsync(
        string disposableRoot,
        string targetFilePath,
        bool compress,
        IEnumerable<string>? protectedRoots = null,
        CancellationToken cancellationToken = default)
    {
        if (!PathSafety.TryValidateDisposableTestRoot(disposableRoot, protectedRoots, out string normalizedRoot, out string? rejection))
        {
            throw new InvalidOperationException(rejection ?? "Unsafe disposable root.");
        }

        if (!PathSafety.IsPathWithinRoot(targetFilePath, normalizedRoot, allowEqual: false))
        {
            throw new InvalidOperationException("Fixture file is outside disposable root.");
        }

        IReadOnlyList<string> args = BuildClassicNtfsFixtureArguments(targetFilePath, compress);
        (int exitCode, string stdout, string stderr, _, string? err) =
            await RunCompactProcessAsync(args, TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);

        return (exitCode == 0 && err is null, exitCode, stdout, stderr);
    }

    private async Task<(int ExitCode, string StdOut, string StdErr, TimeSpan Duration, string? Error)> RunCompactProcessAsync(
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        AssertSafeArguments(arguments);

        ProcessStartInfo startInfo = new()
        {
            FileName = CompactExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (string arg in arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        Stopwatch watch = Stopwatch.StartNew();
        using Process process = new() { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                watch.Stop();
                return (-1, string.Empty, string.Empty, watch.Elapsed, "Failed to start compact.exe.");
            }
        }
        catch (Exception ex)
        {
            watch.Stop();
            return (-1, string.Empty, string.Empty, watch.Elapsed, $"Failed to start compact.exe: {ex.Message}");
        }

        Task<string> stdOutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stdErrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKillProcess(process);
            watch.Stop();
            return (-1, string.Empty, string.Empty, watch.Elapsed, $"compact.exe timed out after {timeout.TotalSeconds:F1}s.");
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);
            throw;
        }

        string stdout = await stdOutTask.ConfigureAwait(false);
        string stderr = await stdErrTask.ConfigureAwait(false);
        watch.Stop();

        return (process.ExitCode, stdout, stderr, watch.Elapsed, null);
    }

    private static void AssertSafeArguments(IReadOnlyList<string> args)
    {
        foreach (string arg in args)
        {
            if (arg.StartsWith("/CompactOs", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("/WinDir", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("/S", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("/S:", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Prohibited compact.exe argument detected: '{arg}'.");
            }
        }
    }

    private static string BuildFailureSummary(int exitCode, string stdout, string stderr)
    {
        string combined = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        string firstLine = combined
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault()?.Trim() ?? string.Empty;

        return string.IsNullOrEmpty(firstLine)
            ? $"compact.exe exited with code {exitCode}."
            : $"compact.exe exited with code {exitCode}: {firstLine}";
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // Best-effort cleanup after timeout/cancellation.
        }
    }
}
