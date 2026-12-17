using System.ComponentModel;
using System.Runtime.InteropServices;
using DepotTithe.Core.Safety;
using DepotTithe.Core.Storage;
using DepotTithe.Windows.Interop;
using Microsoft.Win32.SafeHandles;

namespace DepotTithe.Windows.Storage;

public sealed class WindowsFileInspector : IDirectoryInspector
{
    public bool IsWofApiAvailable(out string detail)
    {
        try
        {
            if (NativeLibrary.TryLoad("WofUtil.dll", out nint handle))
            {
                bool hasExport = NativeLibrary.TryGetExport(handle, "WofIsExternalFile", out _);
                NativeLibrary.Free(handle);
                detail = hasExport
                    ? "WofUtil.dll loaded and exports WofIsExternalFile."
                    : "WofUtil.dll loaded, but WofIsExternalFile export was not found.";
                return hasExport;
            }

            detail = "WofUtil.dll could not be loaded.";
            return false;
        }
        catch (Exception ex)
        {
            detail = $"Failed to probe WofUtil.dll: {ex.Message}";
            return false;
        }
    }

    public VolumeStorageInfo? InspectVolume(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string normalized = PathSafety.NormalizePath(path);
        string? root = Path.GetPathRoot(normalized);
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        if (!root.EndsWith(Path.DirectorySeparatorChar))
        {
            root += Path.DirectorySeparatorChar;
        }

        char[] fsNameBuffer = new char[64];
        if (!NativeMethods.GetVolumeInformationW(
                root,
                lpVolumeNameBuffer: null,
                nVolumeNameSize: 0,
                out _,
                out _,
                out uint fsFlags,
                fsNameBuffer,
                fsNameBuffer.Length))
        {
            return null;
        }

        int nullIdx = Array.IndexOf(fsNameBuffer, '\0');
        string fsName = nullIdx >= 0 ? new string(fsNameBuffer, 0, nullIdx) : new string(fsNameBuffer).TrimEnd('\0');

        long clusterSize = 0;
        if (NativeMethods.GetDiskFreeSpaceW(root, out uint sectorsPerCluster, out uint bytesPerSector, out _, out _))
        {
            clusterSize = (long)sectorsPerCluster * bytesPerSector;
        }

        NativeMethods.GetDiskFreeSpaceExW(root, out ulong available, out ulong total, out ulong free);

        return new VolumeStorageInfo(
            RootPath: root,
            FileSystemName: fsName,
            ClusterSizeBytes: clusterSize,
            SupportsFileCompression: (fsFlags & NativeMethods.FILE_FILE_COMPRESSION) != 0,
            TotalBytes: (long)Math.Min(total, (ulong)long.MaxValue),
            FreeBytes: (long)Math.Min(free, (ulong)long.MaxValue),
            AvailableBytes: (long)Math.Min(available, (ulong)long.MaxValue));
    }

    public bool TryInspectDirectoryReparsePoint(string directoryPath, out ReparsePointClassification classification, out uint reparseTag, out string? error)
    {
        classification = ReparsePointClassification.None;
        reparseTag = 0;
        error = null;

        string win32Path = ToWin32Path(directoryPath);
        using SafeFileHandle handle = NativeMethods.CreateFileW(
            win32Path,
            NativeMethods.FILE_READ_ATTRIBUTES,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE | NativeMethods.FILE_SHARE_DELETE,
            IntPtr.Zero,
            NativeMethods.OPEN_EXISTING,
            NativeMethods.FILE_FLAG_BACKUP_SEMANTICS | NativeMethods.FILE_FLAG_OPEN_REPARSE_POINT,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            error = new Win32Exception(err).Message;
            return false;
        }

        if (!TryGetAttributeTagInfo(handle, out NativeMethods.FILE_ATTRIBUTE_TAG_INFO tagInfo, out int tagErr))
        {
            error = new Win32Exception(tagErr).Message;
            return false;
        }

        if ((tagInfo.FileAttributes & NativeMethods.FILE_ATTRIBUTE_REPARSE_POINT) != 0)
        {
            reparseTag = tagInfo.ReparseTag;
            classification = ClassifyReparseTag(tagInfo.ReparseTag);
        }

        return true;
    }

    public DirectoryInspectionSummary InspectDirectory(string rootPath, CancellationToken cancellationToken = default)
    {
        string normalizedRoot = PathSafety.NormalizePath(rootPath);
        VolumeStorageInfo? volume = InspectVolume(normalizedRoot);

        List<FileStorageSnapshot> files = [];
        List<SkippedEntry> skipped = [];

        if (!Directory.Exists(normalizedRoot))
        {
            skipped.Add(new SkippedEntry(
                normalizedRoot,
                ".",
                IsDirectory: true,
                TraversalSkipReason.InspectionFailed,
                ReparseTag: 0,
                HardLinkCount: 0,
                Detail: "Target directory does not exist."));
            return new DirectoryInspectionSummary(normalizedRoot, volume, files, skipped);
        }

        // Verify the root itself is not an unapproved reparse point (junction/symlink).
        if (TryInspectDirectoryReparsePoint(normalizedRoot, out ReparsePointClassification rootReparse, out uint rootTag, out string? rootErr))
        {
            if (rootReparse != ReparsePointClassification.None)
            {
                skipped.Add(new SkippedEntry(
                    normalizedRoot,
                    ".",
                    IsDirectory: true,
                    TraversalSkipReason.DirectoryReparsePoint,
                    ReparseTag: rootTag,
                    HardLinkCount: 0,
                    Detail: $"Root directory is a reparse point ({rootReparse}, tag 0x{rootTag:X8}); refusing to traverse."));
                return new DirectoryInspectionSummary(normalizedRoot, volume, files, skipped);
            }
        }
        else if (rootErr is not null)
        {
            skipped.Add(new SkippedEntry(
                normalizedRoot,
                ".",
                IsDirectory: true,
                TraversalSkipReason.AccessDenied,
                ReparseTag: 0,
                HardLinkCount: 0,
                Detail: $"Failed to inspect root directory attributes: {rootErr}"));
            return new DirectoryInspectionSummary(normalizedRoot, volume, files, skipped);
        }

        Queue<string> pendingDirectories = new();
        pendingDirectories.Enqueue(normalizedRoot);

        while (pendingDirectories.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string currentDir = pendingDirectories.Dequeue();

            if (!PathSafety.IsPathWithinRoot(currentDir, normalizedRoot, allowEqual: true))
            {
                skipped.Add(new SkippedEntry(
                    currentDir,
                    currentDir,
                    IsDirectory: true,
                    TraversalSkipReason.OutsideApprovedRoot,
                    ReparseTag: 0,
                    HardLinkCount: 0,
                    Detail: "Directory path escaped approved root."));
                continue;
            }

            string searchPattern = ToWin32Path(Path.Combine(currentDir, "*"));
            using NativeMethods.SafeFindHandle findHandle = NativeMethods.FindFirstFileW(searchPattern, out NativeMethods.WIN32_FIND_DATAW findData);

            if (findHandle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                if (err != NativeMethods.ERROR_FILE_NOT_FOUND && err != NativeMethods.ERROR_NO_MORE_FILES)
                {
                    TraversalSkipReason reason = err == NativeMethods.ERROR_ACCESS_DENIED
                        ? TraversalSkipReason.AccessDenied
                        : TraversalSkipReason.InspectionFailed;

                    skipped.Add(new SkippedEntry(
                        currentDir,
                        GetSafeRelativePath(normalizedRoot, currentDir),
                        IsDirectory: true,
                        reason,
                        ReparseTag: 0,
                        HardLinkCount: 0,
                        Detail: $"FindFirstFileW failed (Win32 {err}): {new Win32Exception(err).Message}"));
                }

                continue;
            }

            do
            {
                cancellationToken.ThrowIfCancellationRequested();

                string name = findData.cFileName;
                if (name is "." or "..")
                {
                    continue;
                }

                string entryPath = Path.Combine(currentDir, name);
                string relativePath = GetSafeRelativePath(normalizedRoot, entryPath);

                if (!PathSafety.IsPathWithinRoot(entryPath, normalizedRoot, allowEqual: false))
                {
                    skipped.Add(new SkippedEntry(
                        entryPath,
                        relativePath,
                        IsDirectory: (findData.dwFileAttributes & NativeMethods.FILE_ATTRIBUTE_DIRECTORY) != 0,
                        TraversalSkipReason.OutsideApprovedRoot,
                        ReparseTag: 0,
                        HardLinkCount: 0,
                        Detail: "Entry path escaped approved root."));
                    continue;
                }

                bool isDirectory = (findData.dwFileAttributes & NativeMethods.FILE_ATTRIBUTE_DIRECTORY) != 0;
                bool isReparse = (findData.dwFileAttributes & NativeMethods.FILE_ATTRIBUTE_REPARSE_POINT) != 0;
                uint reparseTag = isReparse ? findData.dwReserved0 : 0u;
                ReparsePointClassification reparseClass = isReparse
                    ? ClassifyReparseTag(reparseTag)
                    : ReparsePointClassification.None;

                if (isDirectory)
                {
                    if (isReparse)
                    {
                        skipped.Add(new SkippedEntry(
                            entryPath,
                            relativePath,
                            IsDirectory: true,
                            TraversalSkipReason.DirectoryReparsePoint,
                            ReparseTag: reparseTag,
                            HardLinkCount: 0,
                            Detail: $"Skipped directory reparse point ({reparseClass}, tag 0x{reparseTag:X8})."));
                    }
                    else
                    {
                        pendingDirectories.Enqueue(entryPath);
                    }

                    continue;
                }

                if (isReparse && reparseClass != ReparsePointClassification.WofOverlay)
                {
                    skipped.Add(new SkippedEntry(
                        entryPath,
                        relativePath,
                        IsDirectory: false,
                        TraversalSkipReason.FileReparsePoint,
                        ReparseTag: reparseTag,
                        HardLinkCount: 0,
                        Detail: $"Skipped unapproved file reparse point ({reparseClass}, tag 0x{reparseTag:X8})."));
                    continue;
                }

                FileStorageSnapshot snapshot = InspectFile(entryPath, normalizedRoot);
                if (snapshot.SkipReason != TraversalSkipReason.None)
                {
                    skipped.Add(new SkippedEntry(
                        snapshot.FullPath,
                        snapshot.RelativePath,
                        IsDirectory: false,
                        snapshot.SkipReason,
                        ReparseTag: snapshot.ReparseTag,
                        HardLinkCount: snapshot.HardLinkCount,
                        Detail: snapshot.DiagnosticMessage ?? snapshot.SkipReason.ToString()));
                }
                else
                {
                    files.Add(snapshot);
                }
            }
            while (NativeMethods.FindNextFileW(findHandle, out findData));
        }

        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));
        skipped.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));

        return new DirectoryInspectionSummary(normalizedRoot, volume, files, skipped);
    }

    public FileStorageSnapshot InspectFile(string filePath, string? rootPath = null)
    {
        string normalizedFile = PathSafety.NormalizePath(filePath);
        string relativePath = rootPath is not null
            ? GetSafeRelativePath(PathSafety.NormalizePath(rootPath), normalizedFile)
            : Path.GetFileName(normalizedFile);

        if (rootPath is not null && !PathSafety.IsPathWithinRoot(normalizedFile, rootPath, allowEqual: false))
        {
            return CreateSkippedSnapshot(
                normalizedFile,
                relativePath,
                TraversalSkipReason.OutsideApprovedRoot,
                reparseClass: ReparsePointClassification.None,
                reparseTag: 0,
                hardLinkCount: 0,
                detail: "File path is outside the approved root directory.");
        }

        string win32Path = ToWin32Path(normalizedFile);

        // Step 1: Open WITHOUT following reparse points to inspect raw attributes, tag, and link count.
        using SafeFileHandle reparseHandle = NativeMethods.CreateFileW(
            win32Path,
            NativeMethods.FILE_READ_ATTRIBUTES,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE | NativeMethods.FILE_SHARE_DELETE,
            IntPtr.Zero,
            NativeMethods.OPEN_EXISTING,
            NativeMethods.FILE_FLAG_OPEN_REPARSE_POINT | NativeMethods.FILE_FLAG_BACKUP_SEMANTICS,
            IntPtr.Zero);

        if (reparseHandle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            TraversalSkipReason reason = err == NativeMethods.ERROR_ACCESS_DENIED
                ? TraversalSkipReason.AccessDenied
                : TraversalSkipReason.InspectionFailed;
            return CreateSkippedSnapshot(
                normalizedFile,
                relativePath,
                reason,
                ReparsePointClassification.None,
                0,
                0,
                $"CreateFileW (reparse-safe) failed (Win32 {err}): {new Win32Exception(err).Message}");
        }

        if (!TryGetAttributeTagInfo(reparseHandle, out NativeMethods.FILE_ATTRIBUTE_TAG_INFO tagInfo, out int tagErr))
        {
            return CreateSkippedSnapshot(
                normalizedFile,
                relativePath,
                TraversalSkipReason.InspectionFailed,
                ReparsePointClassification.None,
                0,
                0,
                $"FileAttributeTagInfo failed (Win32 {tagErr}): {new Win32Exception(tagErr).Message}");
        }

        uint rawAttrs = tagInfo.FileAttributes;
        bool isDirectory = (rawAttrs & NativeMethods.FILE_ATTRIBUTE_DIRECTORY) != 0;
        bool hasReparsePoint = (rawAttrs & NativeMethods.FILE_ATTRIBUTE_REPARSE_POINT) != 0;
        uint reparseTag = hasReparsePoint ? tagInfo.ReparseTag : 0u;
        ReparsePointClassification reparseClass = hasReparsePoint
            ? ClassifyReparseTag(reparseTag)
            : ReparsePointClassification.None;

        if (isDirectory)
        {
            return CreateSkippedSnapshot(
                normalizedFile,
                relativePath,
                hasReparsePoint ? TraversalSkipReason.DirectoryReparsePoint : TraversalSkipReason.NotRegularFile,
                reparseClass,
                reparseTag,
                0,
                "Target is a directory, not a regular file.");
        }

        if (hasReparsePoint && reparseClass != ReparsePointClassification.WofOverlay)
        {
            return CreateSkippedSnapshot(
                normalizedFile,
                relativePath,
                TraversalSkipReason.FileReparsePoint,
                reparseClass,
                reparseTag,
                0,
                $"Unapproved file reparse point ({reparseClass}, tag 0x{reparseTag:X8}).");
        }

        uint hardLinkCount = 1;
        uint volumeSerial = 0;
        ulong fileIndex = 0;
        long logicalSize = 0;

        if (NativeMethods.GetFileInformationByHandle(reparseHandle, out NativeMethods.BY_HANDLE_FILE_INFORMATION byHandleInfo))
        {
            hardLinkCount = byHandleInfo.NumberOfLinks;
            volumeSerial = byHandleInfo.VolumeSerialNumber;
            fileIndex = ((ulong)byHandleInfo.FileIndexHigh << 32) | byHandleInfo.FileIndexLow;
            logicalSize = ((long)byHandleInfo.FileSizeHigh << 32) | byHandleInfo.FileSizeLow;
        }

        if (hardLinkCount > 1)
        {
            return new FileStorageSnapshot(
                FullPath: normalizedFile,
                RelativePath: relativePath,
                Attributes: (FileAttributes)rawAttrs,
                IsHidden: (rawAttrs & NativeMethods.FILE_ATTRIBUTE_HIDDEN) != 0,
                IsSystem: (rawAttrs & NativeMethods.FILE_ATTRIBUTE_SYSTEM) != 0,
                IsReadOnly: (rawAttrs & NativeMethods.FILE_ATTRIBUTE_READONLY) != 0,
                IsSparse: (rawAttrs & NativeMethods.FILE_ATTRIBUTE_SPARSE_FILE) != 0,
                HasNtfsCompressedAttribute: (rawAttrs & NativeMethods.FILE_ATTRIBUTE_COMPRESSED) != 0,
                ReparseClassification: reparseClass,
                ReparseTag: reparseTag,
                HardLinkCount: hardLinkCount,
                VolumeSerialNumber: volumeSerial,
                FileIndex: fileIndex,
                LogicalSizeBytes: logicalSize,
                CompressedSizeBytes: null,
                DataStreamAllocationBytes: null,
                TotalStreamAllocationBytes: null,
                StreamCount: 0,
                HasWofCompressedDataStream: false,
                BackingKind: CompressionBackingKind.Uncompressed,
                WofProvider: null,
                WofAlgorithm: WofCompressionAlgorithm.None,
                WofInfoBufferLength: null,
                SkipReason: TraversalSkipReason.MultipleHardLinks,
                DiagnosticMessage: $"Skipped multiply-linked file (nNumberOfLinks = {hardLinkCount}).");
        }

        // Step 2: Safe to open normal handle (only regular files or WOF-backed regular files reach here)
        // to read true logical EndOfFile, unnamed $DATA allocation, and alternate stream allocations.
        long? dataStreamAllocation = null;
        long? totalStreamAllocation = null;
        int streamCount = 0;
        bool hasWofDataStream = false;

        using (SafeFileHandle normalHandle = NativeMethods.CreateFileW(
                   win32Path,
                   NativeMethods.FILE_READ_ATTRIBUTES,
                   NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE | NativeMethods.FILE_SHARE_DELETE,
                   IntPtr.Zero,
                   NativeMethods.OPEN_EXISTING,
                   NativeMethods.FILE_FLAG_BACKUP_SEMANTICS,
                   IntPtr.Zero))
        {
            if (!normalHandle.IsInvalid)
            {
                if (TryGetStandardInfo(normalHandle, out NativeMethods.FILE_STANDARD_INFO stdInfo))
                {
                    logicalSize = stdInfo.EndOfFile;
                    dataStreamAllocation = stdInfo.AllocationSize;
                    if (stdInfo.NumberOfLinks > hardLinkCount)
                    {
                        hardLinkCount = stdInfo.NumberOfLinks;
                    }
                }

                if (TryGetStreamAllocationSummary(
                        normalHandle,
                        out long streamAllocSum,
                        out int count,
                        out bool foundWofStream))
                {
                    totalStreamAllocation = streamAllocSum;
                    streamCount = count;
                    hasWofDataStream = foundWofStream;
                }
            }
        }

        // Step 3: GetCompressedFileSizeW
        long? compressedSize = TryGetCompressedFileSize(win32Path);

        // Step 4: WofIsExternalFile (never rely solely on FILE_ATTRIBUTE_COMPRESSED)
        WofProbeResult wof = ProbeWofExternalFile(normalizedFile);

        bool hasNtfsCompressedAttr = (rawAttrs & NativeMethods.FILE_ATTRIBUTE_COMPRESSED) != 0;
        CompressionBackingKind backingKind = DetermineBackingKind(hasNtfsCompressedAttr, wof);

        return new FileStorageSnapshot(
            FullPath: normalizedFile,
            RelativePath: relativePath,
            Attributes: (FileAttributes)rawAttrs,
            IsHidden: (rawAttrs & NativeMethods.FILE_ATTRIBUTE_HIDDEN) != 0,
            IsSystem: (rawAttrs & NativeMethods.FILE_ATTRIBUTE_SYSTEM) != 0,
            IsReadOnly: (rawAttrs & NativeMethods.FILE_ATTRIBUTE_READONLY) != 0,
            IsSparse: (rawAttrs & NativeMethods.FILE_ATTRIBUTE_SPARSE_FILE) != 0,
            HasNtfsCompressedAttribute: hasNtfsCompressedAttr,
            ReparseClassification: reparseClass,
            ReparseTag: reparseTag,
            HardLinkCount: hardLinkCount,
            VolumeSerialNumber: volumeSerial,
            FileIndex: fileIndex,
            LogicalSizeBytes: logicalSize,
            CompressedSizeBytes: compressedSize,
            DataStreamAllocationBytes: dataStreamAllocation,
            TotalStreamAllocationBytes: totalStreamAllocation,
            StreamCount: streamCount,
            HasWofCompressedDataStream: hasWofDataStream,
            BackingKind: backingKind,
            WofProvider: wof.IsExternalFile ? wof.Provider : null,
            WofAlgorithm: wof.Algorithm,
            WofInfoBufferLength: wof.IsExternalFile ? wof.BufferLength : null,
            SkipReason: TraversalSkipReason.None,
            DiagnosticMessage: wof.DiagnosticMessage);
    }

    internal static ReparsePointClassification ClassifyReparseTag(uint reparseTag) => reparseTag switch
    {
        0 => ReparsePointClassification.None,
        NativeMethods.IO_REPARSE_TAG_WOF => ReparsePointClassification.WofOverlay,
        NativeMethods.IO_REPARSE_TAG_MOUNT_POINT => ReparsePointClassification.MountPointOrJunction,
        NativeMethods.IO_REPARSE_TAG_SYMLINK => ReparsePointClassification.SymbolicLink,
        _ => ReparsePointClassification.OtherUnapproved,
    };

    private static CompressionBackingKind DetermineBackingKind(bool hasNtfsCompressedAttr, WofProbeResult wof)
    {
        if (wof.IsExternalFile)
        {
            if (wof.Provider == NativeMethods.WOF_PROVIDER_FILE)
            {
                return hasNtfsCompressedAttr
                    ? CompressionBackingKind.BothNtfsAndWof
                    : CompressionBackingKind.WofFileProvider;
            }

            if (wof.Provider == NativeMethods.WOF_PROVIDER_WIM)
            {
                return CompressionBackingKind.WofWimProvider;
            }

            return CompressionBackingKind.WofOtherProvider;
        }

        return hasNtfsCompressedAttr
            ? CompressionBackingKind.NtfsClassic
            : CompressionBackingKind.Uncompressed;
    }

    private static WofProbeResult ProbeWofExternalFile(string filePath)
    {
        try
        {
            byte[] buffer = new byte[64];
            uint bufferLength = (uint)buffer.Length;

            int hr = NativeMethods.WofIsExternalFile(
                filePath,
                out int isExternal,
                out uint provider,
                buffer,
                ref bufferLength);

            if (hr != 0)
            {
                return new WofProbeResult(false, 0, WofCompressionAlgorithm.None, 0, $"WofIsExternalFile returned HRESULT 0x{hr:X8}");
            }

            if (isExternal == 0)
            {
                return new WofProbeResult(false, 0, WofCompressionAlgorithm.None, 0, null);
            }

            // If buffer was unexpectedly smaller than required, retry with exact requested size.
            if (bufferLength > buffer.Length && bufferLength <= 4096)
            {
                buffer = new byte[bufferLength];
                uint retryLength = bufferLength;
                hr = NativeMethods.WofIsExternalFile(filePath, out isExternal, out provider, buffer, ref retryLength);
                if (hr != 0 || isExternal == 0)
                {
                    return new WofProbeResult(false, 0, WofCompressionAlgorithm.None, 0, $"WofIsExternalFile retry returned HRESULT 0x{hr:X8}");
                }

                bufferLength = retryLength;
            }

            WofCompressionAlgorithm algorithm = WofCompressionAlgorithm.None;
            if (provider == NativeMethods.WOF_PROVIDER_FILE)
            {
                algorithm = ParseWofFileProviderAlgorithm(buffer, bufferLength);
            }

            return new WofProbeResult(true, provider, algorithm, bufferLength, null);
        }
        catch (DllNotFoundException ex)
        {
            return new WofProbeResult(false, 0, WofCompressionAlgorithm.None, 0, $"WofUtil.dll unavailable: {ex.Message}");
        }
        catch (EntryPointNotFoundException ex)
        {
            return new WofProbeResult(false, 0, WofCompressionAlgorithm.None, 0, $"WofIsExternalFile unavailable: {ex.Message}");
        }
    }

    internal static WofCompressionAlgorithm ParseWofFileProviderAlgorithm(ReadOnlySpan<byte> buffer, uint bufferLength)
    {
        // WOF_FILE_COMPRESSION_INFO_V1: { ULONG Algorithm; ULONG Flags; } -> 8 bytes
        // FILE_PROVIDER_EXTERNAL_INFO_V1: { ULONG Version; ULONG Algorithm; ULONG Flags; } -> 12 bytes
        if (bufferLength == 8 && buffer.Length >= 8)
        {
            uint algo = BitConverter.ToUInt32(buffer[0..4]);
            return MapWofAlgorithm(algo);
        }

        if (bufferLength >= 12 && buffer.Length >= 12)
        {
            uint version = BitConverter.ToUInt32(buffer[0..4]);
            uint algo = version == 1
                ? BitConverter.ToUInt32(buffer[4..8])
                : BitConverter.ToUInt32(buffer[0..4]);
            return MapWofAlgorithm(algo);
        }

        if (bufferLength >= 4 && buffer.Length >= 4)
        {
            uint algo = BitConverter.ToUInt32(buffer[0..4]);
            return MapWofAlgorithm(algo);
        }

        return WofCompressionAlgorithm.Unknown;
    }

    private static WofCompressionAlgorithm MapWofAlgorithm(uint algorithm) => algorithm switch
    {
        NativeMethods.FILE_PROVIDER_COMPRESSION_XPRESS4K => WofCompressionAlgorithm.Xpress4K,
        NativeMethods.FILE_PROVIDER_COMPRESSION_LZX => WofCompressionAlgorithm.Lzx,
        NativeMethods.FILE_PROVIDER_COMPRESSION_XPRESS8K => WofCompressionAlgorithm.Xpress8K,
        NativeMethods.FILE_PROVIDER_COMPRESSION_XPRESS16K => WofCompressionAlgorithm.Xpress16K,
        _ => WofCompressionAlgorithm.Unknown,
    };

    private static long? TryGetCompressedFileSize(string win32Path)
    {
        uint low = NativeMethods.GetCompressedFileSizeW(win32Path, out uint high);
        if (low == NativeMethods.INVALID_FILE_SIZE)
        {
            int err = Marshal.GetLastWin32Error();
            if (err != NativeMethods.ERROR_SUCCESS)
            {
                return null;
            }
        }

        return ((long)high << 32) | low;
    }

    private static bool TryGetAttributeTagInfo(SafeFileHandle handle, out NativeMethods.FILE_ATTRIBUTE_TAG_INFO info, out int win32Error)
    {
        info = default;
        win32Error = 0;

        int size = Marshal.SizeOf<NativeMethods.FILE_ATTRIBUTE_TAG_INFO>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            if (!NativeMethods.GetFileInformationByHandleEx(handle, NativeMethods.FileAttributeTagInfo, ptr, (uint)size))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            info = Marshal.PtrToStructure<NativeMethods.FILE_ATTRIBUTE_TAG_INFO>(ptr);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static bool TryGetStandardInfo(SafeFileHandle handle, out NativeMethods.FILE_STANDARD_INFO info)
    {
        info = default;
        int size = Marshal.SizeOf<NativeMethods.FILE_STANDARD_INFO>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            if (!NativeMethods.GetFileInformationByHandleEx(handle, NativeMethods.FileStandardInfo, ptr, (uint)size))
            {
                return false;
            }

            info = Marshal.PtrToStructure<NativeMethods.FILE_STANDARD_INFO>(ptr);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static bool TryGetStreamAllocationSummary(
        SafeFileHandle handle,
        out long totalAllocationBytes,
        out int streamCount,
        out bool hasWofCompressedDataStream)
    {
        totalAllocationBytes = 0;
        streamCount = 0;
        hasWofCompressedDataStream = false;

        int bufferSize = 4096;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            IntPtr ptr = Marshal.AllocHGlobal(bufferSize);
            try
            {
                if (NativeMethods.GetFileInformationByHandleEx(handle, NativeMethods.FileStreamInfo, ptr, (uint)bufferSize))
                {
                    int offset = 0;
                    while (true)
                    {
                        // FILE_STREAM_INFO layout:
                        // 0: DWORD NextEntryOffset
                        // 4: DWORD StreamNameLength (in bytes)
                        // 8: LARGE_INTEGER StreamSize
                        // 16: LARGE_INTEGER StreamAllocationSize
                        // 24: WCHAR StreamName[1]
                        int nextEntryOffset = Marshal.ReadInt32(ptr, offset);
                        int streamNameLengthBytes = Marshal.ReadInt32(ptr, offset + 4);
                        long streamAllocationSize = Marshal.ReadInt64(ptr, offset + 16);

                        if (streamNameLengthBytes > 0)
                        {
                            string streamName = Marshal.PtrToStringUni(IntPtr.Add(ptr, offset + 24), streamNameLengthBytes / 2);
                            if (streamName.Contains("WofCompressedData", StringComparison.OrdinalIgnoreCase))
                            {
                                hasWofCompressedDataStream = true;
                            }
                        }

                        totalAllocationBytes += streamAllocationSize;
                        streamCount++;

                        if (nextEntryOffset == 0)
                        {
                            break;
                        }

                        offset += nextEntryOffset;
                    }

                    return true;
                }

                int err = Marshal.GetLastWin32Error();
                if (err == NativeMethods.ERROR_HANDLE_EOF)
                {
                    return true;
                }

                if (err is NativeMethods.ERROR_MORE_DATA or NativeMethods.ERROR_INSUFFICIENT_BUFFER)
                {
                    bufferSize *= 4;
                    continue;
                }

                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        return false;
    }

    private static FileStorageSnapshot CreateSkippedSnapshot(
        string fullPath,
        string relativePath,
        TraversalSkipReason reason,
        ReparsePointClassification reparseClass,
        uint reparseTag,
        uint hardLinkCount,
        string detail) =>
        new(
            FullPath: fullPath,
            RelativePath: relativePath,
            Attributes: FileAttributes.None,
            IsHidden: false,
            IsSystem: false,
            IsReadOnly: false,
            IsSparse: false,
            HasNtfsCompressedAttribute: false,
            ReparseClassification: reparseClass,
            ReparseTag: reparseTag,
            HardLinkCount: hardLinkCount,
            VolumeSerialNumber: 0,
            FileIndex: 0,
            LogicalSizeBytes: 0,
            CompressedSizeBytes: null,
            DataStreamAllocationBytes: null,
            TotalStreamAllocationBytes: null,
            StreamCount: 0,
            HasWofCompressedDataStream: false,
            BackingKind: CompressionBackingKind.Uncompressed,
            WofProvider: null,
            WofAlgorithm: WofCompressionAlgorithm.None,
            WofInfoBufferLength: null,
            SkipReason: reason,
            DiagnosticMessage: detail);

    private static string GetSafeRelativePath(string rootPath, string fullPath)
    {
        try
        {
            return Path.GetRelativePath(rootPath, fullPath);
        }
        catch (Exception)
        {
            return fullPath;
        }
    }

    internal static string ToWin32Path(string normalizedPath)
    {
        if (normalizedPath.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return normalizedPath;
        }

        if (normalizedPath.Length < 240)
        {
            return normalizedPath;
        }

        if (normalizedPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + normalizedPath[2..];
        }

        return @"\\?\" + normalizedPath;
    }

    private readonly record struct WofProbeResult(
        bool IsExternalFile,
        uint Provider,
        WofCompressionAlgorithm Algorithm,
        uint BufferLength,
        string? DiagnosticMessage);
}
