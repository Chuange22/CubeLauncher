using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using CubeLauncher.App.ViewModels;
using CubeLauncher.App.Views;

namespace CubeLauncher.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = new AppServices();
            IconCache.Http = services.Http;
            // 图标落盘缓存：第二次启动不用再等 CDN
            IconCache.CacheDir = Path.Combine(services.Paths.DataRoot, "cache", "icons");
            var window = new MainWindow();
            // 所有页面的滚轮滚动都走弹簧平滑
            SmoothScroll.Attach(window);
            var vm = new MainWindowViewModel(services, window);
            window.DataContext = vm;
            desktop.MainWindow = window;
            // 关闭启动器时一并退出联机组件，不留后台进程
            window.Closing += (_, _) => services.Terracotta.StopAsync().Wait(TimeSpan.FromSeconds(3));
            _ = vm.InitializeAsync(); // 后台加载设置/实例/账号，失败在内部消化

            // 界面线程上没处理的异常：记日志并提示，而不是让整个启动器直接消失
            var reported = 0;
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                CrashLog.Write("界面异常", e.Exception);
                e.Handled = true;
                if (reported++ >= 2) return;
                _ = vm.Dialog.AlertAsync("出了点小问题",
                    "刚才有一个操作没能完成，但启动器还能继续用。\n如果反复出现，请把这个文件发给开发者：\n" + CrashLog.LastFile);
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>"深色" / "浅色" / "跟随系统"</summary>
    public static void SetTheme(string? theme)
    {
        if (Current is null) return;
        Current.RequestedThemeVariant = theme switch
        {
            "深色" => ThemeVariant.Dark,
            "浅色" => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
    }
}
