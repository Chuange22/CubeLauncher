using System.Diagnostics;

namespace CubeLauncher.Platform;

public enum GamePriority { Normal, AboveNormal, High }

public static class ProcessUtil
{
    /// <summary>
    /// Process priority exists only on Windows here. On macOS the setting is
    /// ignored on purpose — renicing another user's children needs privileges
    /// we should not ask for.
    /// </summary>
    public static bool TrySetPriority(Process process, GamePriority priority)
    {
        if (!OperatingSystem.IsWindows() || priority == GamePriority.Normal) return false;
        try
        {
            process.PriorityClass = priority switch
            {
                GamePriority.AboveNormal => ProcessPriorityClass.AboveNormal,
                GamePriority.High => ProcessPriorityClass.High,
                _ => ProcessPriorityClass.Normal,
            };
            return true;
        }
        catch
        {
            return false; // lack of privilege must not break the launch
        }
    }

    public static long GetTotalPhysicalMemoryMb()
    {
        var gc = GC.GetGCMemoryInfo();
        return gc.TotalAvailableMemoryBytes / (1024 * 1024);
    }

    /// <summary>
    /// 真正“还能用”的物理内存（Windows 上含可回收的缓存）。
    /// 之前用 GC 的高负载阈值估算，在内存被缓存占着的电脑上会严重低估，导致给游戏的内存偏小。
    /// </summary>
    public static long GetFreePhysicalMemoryMb()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatusEx { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status)) return (long)(status.ullAvailPhys / (1024 * 1024));
        }
        var gc = GC.GetGCMemoryInfo();
        var free = gc.HighMemoryLoadThresholdBytes - gc.MemoryLoadBytes;
        return Math.Max(0, free / (1024 * 1024));
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    /// <summary>Opens a directory in the OS file manager without the shell.</summary>
    public static void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) Directory.CreateDirectory(path);
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        else if (OperatingSystem.IsMacOS())
            Process.Start(new ProcessStartInfo("open", $"\"{path}\"") { UseShellExecute = true });
    }

    public static void OpenUrl(string url)
    {
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        else if (OperatingSystem.IsMacOS())
            Process.Start("open", url);
    }
}
