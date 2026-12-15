using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CubeLauncher.App.Services;
using CubeLauncher.Platform;

namespace CubeLauncher.App.ViewModels;

public enum MultiplayerStage { Choose, Working, HostWaitGame, HostReady, GuestConnecting, GuestReady, Failed }

/// <summary>
/// 一键联机页。两条路：当房主（创建房间 → 进游戏对局域网开放 → 把邀请码发给朋友），
/// 或输入邀请码加入。所有底层状态都翻译成人话，用户不需要知道 IP、端口、内网穿透这些词。
/// </summary>
public sealed partial class MultiplayerViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private bool _polling;
    private bool _awaitingFirstChange;
    private int _failures;
    private long _lastIndex = -1;

    public MainWindowViewModel Main => _main;
    public ObservableCollection<string> Members { get; } = new();

    [ObservableProperty] private MultiplayerStage _stage = MultiplayerStage.Choose;
    [ObservableProperty] private string _headline = "";
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private string _room = "";
    [ObservableProperty] private string _directUrl = "";
    [ObservableProperty] private string _joinCode = "";
    [ObservableProperty] private string _notice = "";

    public bool IsChoose => Stage == MultiplayerStage.Choose;
    public bool IsWorking => Stage == MultiplayerStage.Working;
    public bool IsHostWait => Stage == MultiplayerStage.HostWaitGame;
    public bool IsHostReady => Stage == MultiplayerStage.HostReady;
    public bool IsGuestWait => Stage == MultiplayerStage.GuestConnecting;
    public bool IsGuestReady => Stage == MultiplayerStage.GuestReady;
    public bool IsFailed => Stage == MultiplayerStage.Failed;
    public bool IsSupported => _main.Services.Terracotta.IsSupported;
    public bool NotSupported => !IsSupported;

    /// <summary>提醒双方必须玩同一个游戏版本，否则进不去。</summary>
    public string VersionTip => _main.SelectedInstance is { } i
        ? $"当前游戏版本：{i.GameVersion} · {(i.Loader is "无" or "" ? "原版" : i.Loader)}。联机的所有人要用相同的版本（有 Mod 的话 Mod 也要一样）。"
        : "先到「主页」选好要玩的游戏版本。联机的所有人要用相同的版本。";

    public MultiplayerViewModel(MainWindowViewModel main)
    {
        _main = main;
        _timer.Tick += async (_, _) => await PollAsync();
    }

    public void NotifyInstanceChanged() => OnPropertyChanged(nameof(VersionTip));

    partial void OnStageChanged(MultiplayerStage value)
    {
        OnPropertyChanged(nameof(IsChoose));
        OnPropertyChanged(nameof(IsWorking));
        OnPropertyChanged(nameof(IsHostWait));
        OnPropertyChanged(nameof(IsHostReady));
        OnPropertyChanged(nameof(IsGuestWait));
        OnPropertyChanged(nameof(IsGuestReady));
        OnPropertyChanged(nameof(IsFailed));
    }

    private string PlayerName => _main.SelectedAccount?.Username ?? "Player";

    // ---------------- 开始 ----------------

    [RelayCommand]
    private async Task CreateRoomAsync()
    {
        if (!await PrepareAsync("正在准备联机…")) return;
        try
        {
            Beginning();
            await _main.Services.Terracotta.HostAsync(PlayerName, CancellationToken.None);
            _timer.Start();
        }
        catch (Exception ex)
        {
            Fail("创建房间失败", ex.Message);
        }
    }

    [RelayCommand]
    private async Task JoinRoomAsync()
    {
        var code = JoinCode.Trim();
        if (code.Length == 0)
        {
            Notice = "先把朋友发给你的邀请码粘贴进来。";
            return;
        }
        if (!await PrepareAsync("正在准备联机…")) return;
        try
        {
            Beginning();
            await _main.Services.Terracotta.JoinAsync(code, PlayerName, CancellationToken.None);
            _timer.Start();
        }
        catch (ArgumentException ex)
        {
            Stage = MultiplayerStage.Choose;
            Notice = ex.Message;
        }
        catch (Exception ex)
        {
            Fail("加入房间失败", ex.Message);
        }
    }

    private void Beginning()
    {
        Notice = "";
        _failures = 0;
        _lastIndex = -1;
        _awaitingFirstChange = true;
        Headline = "正在连接…";
        Detail = "马上就好。";
        Stage = MultiplayerStage.Working;
    }

    /// <summary>首次使用：下载并启动联机组件。下载进度显示在页面上，不弹遮罩。</summary>
    private async Task<bool> PrepareAsync(string firstText)
    {
        Notice = "";
        Headline = firstText;
        Detail = "";
        Stage = MultiplayerStage.Working;
        try
        {
            var progress = new Progress<string>(t => Detail = t);
            await _main.Services.Terracotta.EnsureInstalledAsync(progress, CancellationToken.None);
            Detail = "正在启动联机组件…";
            await _main.Services.Terracotta.StartAsync(CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            Fail("联机组件没准备好", ex.Message);
            return false;
        }
    }

    // ---------------- 轮询状态 ----------------

    private async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var s = await _main.Services.Terracotta.GetStateAsync(CancellationToken.None);
            _failures = 0;
            if (s.Index <= _lastIndex) return;
            _lastIndex = s.Index;
            Apply(s);
        }
        catch
        {
            if (++_failures >= 5)
            {
                _timer.Stop();
                Fail("联机组件已经退出", "可能被杀毒软件结束了，回到首页再点一次就会重新启动。");
            }
        }
        finally
        {
            _polling = false;
        }
    }

    private void Apply(TerracottaState s)
    {
        switch (s.State)
        {
            case "waiting":
                // 刚点完“创建/加入”时还可能读到旧的 waiting，等第一次变化再认
                if (_awaitingFirstChange) { _lastIndex = s.Index - 1; return; }
                _timer.Stop();
                Stage = MultiplayerStage.Choose;
                break;

            case "host-scanning":
                _awaitingFirstChange = false;
                Stage = MultiplayerStage.HostWaitGame;
                Headline = "房间准备好了，现在去游戏里开放局域网";
                Detail = "① 点下面的「启动游戏」，进入你要联机的存档\n"
                       + "② 按 Esc → 点「对局域网开放」→ 再点「创建局域网世界」\n"
                       + "做完这两步，这里会自动出现邀请码。";
                break;

            case "host-starting":
                _awaitingFirstChange = false;
                Stage = MultiplayerStage.Working;
                Headline = "正在创建房间…";
                Detail = "已经发现你的局域网世界了。";
                break;

            case "host-ok":
                _awaitingFirstChange = false;
                Stage = MultiplayerStage.HostReady;
                Room = s.Room ?? "";
                Headline = "房间已经开好了";
                Detail = "把下面的邀请码发给朋友，让他在「联机」页选「我有邀请码」。";
                FillMembers(s);
                break;

            case "guest-connecting":
            case "guest-starting":
                _awaitingFirstChange = false;
                Stage = MultiplayerStage.GuestConnecting;
                Headline = "正在连接朋友的房间…";
                Detail = s.Difficulty switch
                {
                    "TOUGH" => "你们的网络比较难直连，可能要多等一会儿，甚至连不上。",
                    "MEDIUM" => "网络一般，稍等几秒。",
                    _ => "马上就好。",
                };
                break;

            case "guest-ok":
                _awaitingFirstChange = false;
                Stage = MultiplayerStage.GuestReady;
                DirectUrl = s.Url ?? "127.0.0.1";
                Headline = "加入成功！";
                Detail = "点下面的「启动游戏」→ 进入「多人游戏」，列表里会自动出现朋友的世界，直接点进去。";
                FillMembers(s);
                break;

            case "exception":
                _awaitingFirstChange = false;
                _timer.Stop();
                var (title, text) = s.ErrorType switch
                {
                    0 => ("连不上房主", "房间可能已经关了，或者网络不稳定。让朋友确认房间还开着，再试一次。"),
                    1 => ("和房主的连接断开了", "网络可能波动了一下。回去重新加入就行。"),
                    2 or 3 => ("联机组件崩溃了", "点「返回」后重试一次。如果反复出现，请把防火墙/杀毒软件对联机组件放行。"),
                    4 => ("房主已经退出了存档", "房间随之关闭。让房主重新进存档、重新开放局域网。"),
                    _ => ("联机出了点问题", "点「返回」后重试一次。"),
                };
                Fail(title, text);
                break;
        }
    }

    private void FillMembers(TerracottaState s)
    {
        Members.Clear();
        foreach (var p in s.Profiles)
        {
            var role = p.Kind switch { "HOST" => "房主", "LOCAL" => "我", _ => "玩家" };
            Members.Add($"{p.Name}（{role}）");
        }
    }

    private void Fail(string title, string text)
    {
        _timer.Stop();
        Headline = title;
        Detail = text;
        Stage = MultiplayerStage.Failed;
    }

    // ---------------- 其他按钮 ----------------

    [RelayCommand]
    private async Task LeaveAsync()
    {
        _timer.Stop();
        try
        {
            if (_main.Services.Terracotta.IsRunning)
                await _main.Services.Terracotta.ResetAsync(CancellationToken.None);
        }
        catch { /* 组件已经没了也没关系 */ }
        Members.Clear();
        Room = "";
        Stage = MultiplayerStage.Choose;
    }

    [RelayCommand]
    private async Task CopyRoomAsync()
    {
        if (_main.Window.Clipboard is { } cb)
        {
            await cb.SetTextAsync(Room);
            Notice = "邀请码已复制。";
        }
    }

    [RelayCommand]
    private async Task PasteCodeAsync()
    {
        if (_main.Window.Clipboard is { } cb)
            JoinCode = (await cb.GetTextAsync())?.Trim() ?? "";
    }

    [RelayCommand]
    private async Task PlayAsync()
    {
        if (_main.SelectedInstance is null)
        {
            await _main.Dialog.AlertAsync("还没有游戏版本", "先到「下载」装一个游戏版本，或者下载一个整合包。");
            return;
        }
        await _main.Launch.LaunchCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void OpenProject() => ProcessUtil.OpenUrl(TerracottaService.ProjectUrl);
}
