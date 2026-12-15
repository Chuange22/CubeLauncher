using System.Security.Cryptography;
using System.Text;
using Avalonia;
using CubeLauncher.App.Services;
using CubeLauncher.Platform;

namespace CubeLauncher.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // 同一份数据目录只允许一个启动器在跑：双击两次不会互相覆盖设置，也不会开两份联机组件。
        // 互斥量名带上数据目录的哈希，用 CUBELAUNCHER_DATA 开的测试实例不受影响。
        var root = LauncherPaths.DefaultDataRoot();
        var env = Environment.GetEnvironmentVariable("CUBELAUNCHER_DATA");
        var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes((env ?? root).ToLowerInvariant())))[..16];
        using var mutex = new Mutex(initiallyOwned: true, $"CubeLauncher-{key}", out var isFirst);
        if (!isFirst) return;

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write("未处理异常（进程即将退出）", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("后台任务异常", e.Exception);
            e.SetObserved();
        };

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}

/// <summary>出问题时留一份日志，方便反馈；日志里不会有账号凭据（我们从不把它们放进异常信息）。</summary>
internal static class CrashLog
{
    public static string? LastFile { get; private set; }

    public static void Write(string title, Exception? ex)
    {
        try
        {
            var dir = new LauncherPaths().LogsDir;
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            File.WriteAllText(file, $"{title}\n{DateTime.Now:O}\n\n{ex}\n");
            LastFile = file;
            AppLog.Error($"{title}（详情见 {Path.GetFileName(file)}）", ex);
        }
        catch { /* 写日志本身失败就算了，不能再抛 */ }
    }
}
