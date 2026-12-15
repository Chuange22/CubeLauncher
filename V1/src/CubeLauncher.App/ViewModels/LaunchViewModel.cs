using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CubeLauncher.App.Services;
using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.ViewModels;

public sealed partial class LaunchViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;

    public MainWindowViewModel Main => _main;

    [ObservableProperty] private string _statusText = "";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LaunchCommand))]
    private bool _isLaunching;

    /// <summary>游戏进程已启动。此时底部的“启动中”条要收起，只在主页等处留一句“游戏运行中”。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStarting))]
    private bool _isGameRunning;

    /// <summary>正在准备/启动（进程还没起来）。</summary>
    public bool IsStarting => IsLaunching && !IsGameRunning;

    partial void OnIsLaunchingChanged(bool value) => OnPropertyChanged(nameof(IsStarting));

    // 没有账号时点了“启动”：弹出账号窗口，加完账号关掉窗口后自动接着启动，不用用户再点一次
    private bool _resumeAfterAccount;

    public LaunchViewModel(MainWindowViewModel main)
    {
        _main = main;
        main.Dialog.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(DialogService.Current) || main.Dialog.Current is not null) return;
            if (!_resumeAfterAccount) return;
            _resumeAfterAccount = false;
            if (main.SelectedAccount is not null && LaunchCommand.CanExecute(null))
                LaunchCommand.Execute(null);
        };
    }

    public void NotifySelectionChanged() => LaunchCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private void GoDownload() => _main.OpenDiscover(2);

    [RelayCommand]
    private void GoInstallGame() => _main.OpenDiscover(0);

    // ---------------- 启动 ----------------

    private bool CanLaunch() => _main.SelectedInstance is not null && !IsLaunching;

    [RelayCommand(CanExecute = nameof(CanLaunch))]
    private async Task LaunchAsync()
    {
        var instance = _main.SelectedInstance;
        if (instance is null) return;
        var account = _main.SelectedAccount ?? _main.Accounts.FirstOrDefault();
        if (account is null)
        {
            // 第一次使用：直接把账号窗口打开，不让用户自己找入口
            _resumeAfterAccount = true;
            _main.OpenAccountsCommand.Execute(null);
            StatusText = "";
            return;
        }

        IsLaunching = true;
        var services = _main.Services;
        var offline = false;
        if (account.IsOffline)
        {
            // 离线账号：不联网、无需刷新，直接以离线会话启动
            offline = true;
            StatusText = "准备启动（离线账号）…";
        }
        else
        {
            StatusText = "正在刷新登录状态…";
            try
            {
                account = await services.Accounts.GetFreshAsync(account, CancellationToken.None);
            }
            catch (Exception ex)
            {
                if (account.OwnershipVerified)
                {
                    var ok = await _main.Dialog.ConfirmAsync("无法验证登录",
                        $"刷新登录失败：{ex.Message}\n\n是否用上次验证的会话启动？\n（离线会话，不保证服务器接受）");
                    if (!ok)
                    {
                        StatusText = "已取消启动。";
                        IsLaunching = false;
                        return;
                    }
                    account = services.Accounts.BeginOfflineSession(account);
                    offline = true;
                }
                else
                {
                    StatusText = "登录刷新失败。";
                    await _main.Dialog.AlertAsync("无法启动", "刷新登录失败，且该账号没有离线会话资格：\n" + ex.Message);
                    IsLaunching = false;
                    return;
                }
            }
        }

        // 本机没有合适的 Java 时先自动下载（有进度遮罩，可取消），而不是让用户去自己装
        try
        {
            if (await services.Launcher.JavaDownloadNeededAsync(instance, CancellationToken.None) is { } major)
            {
                await _main.Busy.RunAsync($"正在准备 Java {major}", async (busy, ct) =>
                {
                    var text = new Progress<string>(t => busy.Report(new InstallProgressEvent("准备运行环境", 0, t)));
                    await services.Launcher.EnsureJavaAsync(instance, text, ct);
                });
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "已取消。";
            IsLaunching = false;
            return;
        }
        catch (Exception ex)
        {
            StatusText = "没能准备好 Java。";
            await _main.Dialog.AlertAsync("没能准备好 Java", ex.Message);
            IsLaunching = false;
            return;
        }

        // LaunchAsync 在进程启动成功后用 "启动 …" 前缀报进度，此时按可见性设置最小化主窗口。
        var progress = new Progress<string>(s =>
        {
            if (s.StartsWith(LaunchService.RunningPrefix, StringComparison.Ordinal))
            {
                IsGameRunning = true;
                StatusText = "游戏运行中：" + s[LaunchService.RunningPrefix.Length..];
                return;
            }
            StatusText = s;
            if (s.StartsWith("启动 ", StringComparison.Ordinal))
                _main.MinimizeForGame();
        });

        try
        {
            var result = await services.Launcher.LaunchAsync(instance, account, offline, progress,
                CancellationToken.None);
            _main.RestoreFromGame();

            if (!result.Started)
            {
                AppLog.Error("启动失败：" + (result.Error ?? "未知错误"));
                StatusText = "启动失败。";
                await _main.Dialog.AlertAsync("启动失败", result.Error ?? "未知错误");
            }
            else if (result.ExitCode != 0)
            {
                StatusText = $"游戏异常退出（退出码 {result.ExitCode}）。";
                var tail = result.CrashTail.Length > 0
                    ? string.Join('\n', result.CrashTail)
                    : "（没有捕获到日志）";
                await _main.Dialog.ShowLongTextAsync(
                    $"游戏异常退出（退出码 {result.ExitCode}）",
                    $"日志文件：{result.LogFile}\n\n——最后 {result.CrashTail.Length} 行——\n{tail}");
            }
            else
            {
                StatusText = "游戏已正常退出。";
            }
        }
        finally
        {
            IsGameRunning = false;
            IsLaunching = false;
        }
    }

    // ---------------- 实例操作 ----------------

    [RelayCommand]
    private void OpenInstanceFolder(GameInstance instance) =>
        ProcessUtil.OpenFolder(_main.Services.Paths.VersionDir(instance.Id));

    [RelayCommand]
    private void EditInstanceOverrides(GameInstance instance) =>
        _main.Dialog.Show(new InstanceOverridesDialogViewModel(_main.Dialog, _main, instance));

    [RelayCommand]
    private async Task RenameInstanceAsync(GameInstance instance)
    {
        var name = await _main.Dialog.InputAsync("重命名实例", "新的实例名称：", instance.Name);
        if (string.IsNullOrWhiteSpace(name) || name == instance.Name) return;
        await _main.Services.Instances.RenameAsync(instance, name);
        await _main.RefreshInstancesAsync(instance.Id);
    }

    [RelayCommand]
    private async Task DeleteInstanceAsync(GameInstance instance)
    {
        var dir = _main.Services.Paths.VersionDir(instance.Id);
        var ok = await _main.Dialog.ConfirmAsync("删除实例",
            $"确认删除实例「{instance.Name}」？\n\n只删除该实例目录：\n{dir}\n\n不会影响其他实例和全局文件。");
        if (!ok) return;
        await _main.Services.Instances.DeleteAsync(instance);
        await _main.RefreshInstancesAsync();
    }

    // ---------------- 账号 ----------------

    [RelayCommand]
    private void AddAccount()
    {
        var vm = new DeviceCodeDialogViewModel(_main.Dialog, _main);
        _main.Dialog.Show(vm);
        vm.Start();
    }

    [RelayCommand]
    private async Task RemoveAccountAsync()
    {
        var account = _main.SelectedAccount;
        if (account is null) return;
        var ok = await _main.Dialog.ConfirmAsync("删除账号",
            $"确认从启动器移除账号「{account.Username}」？\n会同时清除本机保存的登录凭据。");
        if (!ok) return;
        await _main.Services.Accounts.RemoveAsync(account.Id);
        await _main.RefreshAccountsAsync();
    }
}
