using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DepotTithe.Windows.Interop;

internal static class NativeMethods
{
    internal const uint INVALID_FILE_SIZE = 0xFFFFFFFFu;

    internal const int ERROR_SUCCESS = 0;
    internal const int ERROR_FILE_NOT_FOUND = 2;
    internal const int ERROR_ACCESS_DENIED = 5;
    internal const int ERROR_NO_MORE_FILES = 18;
    internal const int ERROR_SHARING_VIOLATION = 32;
    internal const int ERROR_HANDLE_EOF = 38;
    internal const int ERROR_INSUFFICIENT_BUFFER = 122;
    internal const int ERROR_MORE_DATA = 234;
    internal const int ERROR_OBJECT_NOT_EXTERNALLY_BACKED = 342;
    internal const int ERROR_COMPRESSION_NOT_BENEFICIAL = 344;

    internal const uint FILE_ATTRIBUTE_READONLY = 0x00000001u;
    internal const uint FILE_ATTRIBUTE_HIDDEN = 0x00000002u;
    internal const uint FILE_ATTRIBUTE_SYSTEM = 0x00000004u;
    internal const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010u;
    internal const uint FILE_ATTRIBUTE_SPARSE_FILE = 0x00000200u;
    internal const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400u;
    internal const uint FILE_ATTRIBUTE_COMPRESSED = 0x00000800u;

    internal const uint GENERIC_READ = 0x80000000u;
    internal const uint GENERIC_WRITE = 0x40000000u;
    internal const uint FILE_READ_DATA = 0x00000001u;
    internal const uint FILE_WRITE_DATA = 0x00000002u;
    internal const uint FILE_READ_ATTRIBUTES = 0x00000080u;
    internal const uint FILE_WRITE_ATTRIBUTES = 0x00000100u;
    internal const uint FSCTL_SET_REPARSE_POINT = 0x000900A4u;
    internal const uint FSCTL_SET_EXTERNAL_BACKING = 0x0009030Cu;
    internal const uint FSCTL_GET_EXTERNAL_BACKING = 0x00090310u;
    internal const uint FSCTL_DELETE_EXTERNAL_BACKING = 0x00090314u;
    internal const uint WOF_CURRENT_VERSION = 1u;
    internal const uint FILE_PROVIDER_CURRENT_VERSION = 1u;
    internal const uint FILE_SHARE_READ = 0x00000001u;
    internal const uint FILE_SHARE_WRITE = 0x00000002u;
    internal const uint FILE_SHARE_DELETE = 0x00000004u;
    internal const uint OPEN_EXISTING = 3u;
    internal const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000u;
    internal const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000u;

    internal const uint FILE_FILE_COMPRESSION = 0x00000010u;

    internal const uint IO_REPARSE_TAG_WOF = 0x80000017u;
    internal const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003u;
    internal const uint IO_REPARSE_TAG_SYMLINK = 0xA000000Cu;

    internal const uint WOF_PROVIDER_WIM = 1u;
    internal const uint WOF_PROVIDER_FILE = 2u;

    internal const uint FILE_PROVIDER_COMPRESSION_XPRESS4K = 0u;
    internal const uint FILE_PROVIDER_COMPRESSION_LZX = 1u;
    internal const uint FILE_PROVIDER_COMPRESSION_XPRESS8K = 2u;
    internal const uint FILE_PROVIDER_COMPRESSION_XPRESS16K = 3u;

    internal const int FileStandardInfo = 1;
    internal const int FileStreamInfo = 7;
    internal const int FileAttributeTagInfo = 9;

    internal const uint SYMBOLIC_LINK_FLAG_FILE = 0x0u;
    internal const uint SYMBOLIC_LINK_FLAG_DIRECTORY = 0x1u;
    internal const uint SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE = 0x2u;

    [StructLayout(LayoutKind.Sequential)]
    internal struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public FILETIME ftCreationTime;
        public FILETIME ftLastAccessTime;
        public FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string cAlternateFileName;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public FILETIME CreationTime;
        public FILETIME LastAccessTime;
        public FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FILE_STANDARD_INFO
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        [MarshalAs(UnmanagedType.U1)]
        public bool DeletePending;
        [MarshalAs(UnmanagedType.U1)]
        public bool Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FILE_ATTRIBUTE_TAG_INFO
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    internal sealed class SafeFindHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private SafeFindHandle() : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile,
        out BY_HANDLE_FILE_INFORMATION lpFileInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandleEx(
        SafeFileHandle hFile,
        int fileInformationClass,
        IntPtr lpFileInformation,
        uint dwBufferSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern uint GetCompressedFileSizeW(
        string lpFileName,
        out uint lpFileSizeHigh);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafeFindHandle FindFirstFileW(
        string lpFileName,
        out WIN32_FIND_DATAW lpFindFileData);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FindNextFileW(
        SafeFindHandle hFindFile,
        out WIN32_FIND_DATAW lpFindFileData);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FindClose(IntPtr hFindFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetVolumeInformationW(
        string lpRootPathName,
        [Out] char[]? lpVolumeNameBuffer,
        int nVolumeNameSize,
        out uint lpVolumeSerialNumber,
        out uint lpMaximumComponentLength,
        out uint lpFileSystemFlags,
        [Out] char[] lpFileSystemNameBuffer,
        int nFileSystemNameSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetDiskFreeSpaceW(
        string lpRootPathName,
        out uint lpSectorsPerCluster,
        out uint lpBytesPerSector,
        out uint lpNumberOfFreeClusters,
        out uint lpTotalNumberOfClusters);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetDiskFreeSpaceExW(
        string lpDirectoryName,
        out ulong lpFreeBytesAvailableToCaller,
        out ulong lpTotalNumberOfBytes,
        out ulong lpTotalNumberOfFreeBytes);

    [DllImport("WofUtil.dll", CharSet = CharSet.Unicode)]
    internal static extern int WofIsExternalFile(
        string filePath,
        out int isExternalFile,
        out uint provider,
        [Out] byte[]? externalFileInfo,
        ref uint bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CreateHardLinkW(
        string lpFileName,
        string lpExistingFileName,
        IntPtr lpSecurityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool CreateSymbolicLinkW(
        string lpSymlinkFileName,
        string lpTargetFileName,
        uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);
}
