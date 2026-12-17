using System.Diagnostics;
using System.Runtime.InteropServices;
using DepotTithe.Core.Operations;
using DepotTithe.Core.Safety;

namespace DepotTithe.Windows.Safety;

public sealed class WindowsRunningProcessGuard : IRunningProcessGuard
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000u;

    public RunningProcessCheckResult InspectRunningProcesses(string targetDirectory)
    {
        string normalizedTarget = PathSafety.NormalizePath(targetDirectory);
        bool steamRunning = false;
        List<RunningProcessInfo> matches = [];

        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                if (string.Equals(process.ProcessName, "steam", StringComparison.OrdinalIgnoreCase))
                {
                    steamRunning = true;
                }

                string? exePath = TryGetProcessImagePath(process.Id);
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    continue;
                }

                if (PathSafety.IsPathWithinRoot(exePath, normalizedTarget, allowEqual: false))
                {
                    matches.Add(new RunningProcessInfo(process.Id, process.ProcessName, exePath));
                }
            }
            catch (Exception)
            {
                // Process exited or inaccessible (protected system process); continue scanning.
            }
            finally
            {
                process.Dispose();
            }
        }

        return new RunningProcessCheckResult(steamRunning, matches);
    }

    private static string? TryGetProcessImagePath(int processId)
    {
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            char[] buffer = new char[1024];
            uint size = (uint)buffer.Length;
            if (!QueryFullProcessImageNameW(handle, 0, buffer, ref size) || size == 0)
            {
                return null;
            }

            return new string(buffer, 0, (int)size);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
