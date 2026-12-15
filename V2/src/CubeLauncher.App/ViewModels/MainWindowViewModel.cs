using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CubeLauncher.App.Services;
using CubeLauncher.Core;

namespace CubeLauncher.App.ViewModels;

/// <summary>主窗口根 VM：左侧导航、共享选中实例/账号、功能隐藏、Busy/Dialog 服务。</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    // 左侧导航页。InstanceDetail 是“实例库”的子页，导航高亮仍停在实例库上。
    public const int PageHome = 0;
    public const int PageDiscover = 1;
    public const int PageLibrary = 2;
    public const int PageSettings = 3;
    public const int PageMore = 4;
    public const int PageInstance = 5;
    public const int PageMultiplayer = 6;
    public const int PagePlay = 7;

    public AppServices Services { get; }
    public Window Window { get; }

    public BusyService Busy { get; } = new();
    public DialogService Dialog { get; } = new();

    public LaunchViewModel Launch { get; }
    public HomeViewModel Home { get; }
    public PlayViewModel Play { get; }
    public MultiplayerViewModel Multiplayer { get; }
    public DownloadViewModel Download { get; }
    public LibraryViewModel Library { get; }
    public InstanceDetailViewModel InstanceDetail { get; }
    public SettingsViewModel Settings { get; }
    public MoreViewModel More { get; }

    [ObservableProperty] private int _currentPageIndex;
    [ObservableProperty] private object _currentPage;
    [ObservableProperty] private bool _forceShowAll;

    public ObservableCollection<GameInstance> Instances { get; } = new();
    /// <summary>主页“最近游玩”：实例列表已按最后启动时间排序，取前几个。</summary>
    public ObservableCollection<GameInstance> RecentInstances { get; } = new();
    public ObservableCollection<MinecraftAccount> Accounts { get; } = new();

    [ObservableProperty] private GameInstance? _selectedInstance;
    [ObservableProperty] private MinecraftAccount? _selectedAccount;

    private bool _windowMinimizedForGame;

    public MainWindowViewModel(AppServices services, Window window)
    {
        Services = services;
        Window = window;
        Launch = new LaunchViewModel(this);
        Home = new HomeViewModel(this);
        Play = new PlayViewModel(this);
        Multiplayer = new MultiplayerViewModel(this);
        Download = new DownloadViewModel(this);
        Library = new LibraryViewModel(this);
        InstanceDetail = new InstanceDetailViewModel(this);
        Settings = new SettingsViewModel(this);
        More = new MoreViewModel(this);
        _currentPage = Home;
    }

    // ---------------- 初始化 / 刷新 ----------------

    public async Task InitializeAsync()
    {
        try { await Services.Settings.LoadAsync(); }
        catch { /* 损坏的 settings.json 用默认值继续 */ }
        Settings.ReloadFromSettings();
        App.SetTheme(Services.Settings.Current.Theme);
        ReloadCustomAvatar();
        await RefreshAccountsAsync();
        await RefreshInstancesAsync();
        Home.EnsureFeatured();
    }

    public async Task RefreshInstancesAsync(string? selectId = null)
    {
        var list = await Services.Instances.ListAsync();
        var previously = selectId
                         ?? SelectedInstance?.Id
                         ?? Services.Settings.Current.LastInstanceId;
        var launchable = list.Where(i => i.InstallComplete).ToList();
        Instances.Clear();
        foreach (var i in launchable) Instances.Add(i);
        RecentInstances.Clear();
        foreach (var i in launchable.Take(4)) RecentInstances.Add(i);
        SelectedInstance = Instances.FirstOrDefault(i => i.Id == previously) ?? Instances.FirstOrDefault();
    }

    public async Task RefreshAccountsAsync(string? selectId = null)
    {
        var list = await Services.Accounts.ListAsync();
        var previously = selectId
                         ?? SelectedAccount?.Id
                         ?? Services.Settings.Current.LastAccountId;
        Accounts.Clear();
        foreach (var a in list) Accounts.Add(a);
        SelectedAccount = Accounts.FirstOrDefault(a => a.Id == previously) ?? Accounts.FirstOrDefault();
    }

    partial void OnSelectedInstanceChanged(GameInstance? value)
    {
        if (value is not null)
        {
            Services.Settings.Current.LastInstanceId = value.Id;
            _ = Services.Settings.SaveAsync();
        }
        Launch.NotifySelectionChanged();
        Play.NotifyInstanceChanged();
        Download.NotifySelectedInstanceChanged();
        Multiplayer.NotifyInstanceChanged();
    }

    partial void OnSelectedAccountChanged(MinecraftAccount? value)
    {
        if (value is not null)
        {
            Services.Settings.Current.LastAccountId = value.Id;
            _ = Services.Settings.SaveAsync();
        }
        Home.NotifyAccountChanged();
        Play.NotifyAccountChanged();
    }

    // ---------------- 导航 ----------------

    public bool NavHome { get => CurrentPageIndex == PageHome; set { if (value) CurrentPageIndex = PageHome; } }
    public bool NavPlay { get => CurrentPageIndex == PagePlay; set { if (value) CurrentPageIndex = PagePlay; } }
    public bool NavDiscover { get => CurrentPageIndex == PageDiscover; set { if (value) CurrentPageIndex = PageDiscover; } }
    public bool NavLibrary
    {
        get => CurrentPageIndex is PageLibrary or PageInstance;
        set { if (value) CurrentPageIndex = PageLibrary; }
    }
    public bool NavMultiplayer { get => CurrentPageIndex == PageMultiplayer; set { if (value) CurrentPageIndex = PageMultiplayer; } }
    public bool NavSettings { get => CurrentPageIndex == PageSettings; set { if (value) CurrentPageIndex = PageSettings; } }
    public bool NavMore { get => CurrentPageIndex == PageMore; set { if (value) CurrentPageIndex = PageMore; } }

    partial void OnCurrentPageIndexChanged(int value)
    {
        CurrentPage = value switch
        {
            PagePlay => Play,
            PageDiscover => Download,
            PageLibrary => Library,
            PageMultiplayer => Multiplayer,
            PageInstance => InstanceDetail,
            PageSettings => Settings,
            PageMore => More,
            _ => Home,
        };
        OnPropertyChanged(nameof(NavHome));
        OnPropertyChanged(nameof(NavPlay));
        OnPropertyChanged(nameof(NavDiscover));
        OnPropertyChanged(nameof(NavLibrary));
        OnPropertyChanged(nameof(NavMultiplayer));
        OnPropertyChanged(nameof(NavSettings));
        OnPropertyChanged(nameof(NavMore));
        if (value == PageDiscover) Download.OnShown();
        if (value == PagePlay) Play.OnShown();
        if (value == PageHome) Home.EnsureFeatured();
    }

    /// <summary>跳到发现页的某个分类：0 原版游戏 1 Mod 2 整合包 3 资源包 4 光影包 5 数据包。</summary>
    public void OpenDiscover(int section)
    {
        Download.SectionIndex = section;
        CurrentPageIndex = PageDiscover;
        Download.OnShown();
    }

    /// <summary>主页推荐等处点击项目：切到发现页对应分类并直接打开应用内详情。</summary>
    public void OpenProject(CommunityProject project, ProjectKind kind)
    {
        var section = kind switch
        {
            ProjectKind.Mod => 1,
            ProjectKind.Modpack => 2,
            ProjectKind.ResourcePack => 3,
            ProjectKind.Shader => 4,
            _ => 5,
        };
        OpenDiscover(section);
        if (Download.CurrentSection is CommunityBrowserViewModel browser)
            _ = browser.OpenDetailCommand.ExecuteAsync(project);
    }

    public void OpenInstance(GameInstance instance)
    {
        SelectedInstance = instance;
        InstanceDetail.Load(instance);
        CurrentPageIndex = PageInstance;
    }

    [RelayCommand]
    private void OpenAccounts() => Dialog.Show(new AccountDialogViewModel(Dialog, this));

    /// <summary>打开皮肤对话框；没有账号时提示先添加账号。</summary>
    public void OpenSkinDialog(MinecraftAccount? account)
    {
        if (account is null)
        {
            _ = Dialog.AlertAsync("还没有账号", "先添加一个账号（正版或离线），再来设置皮肤。");
            return;
        }
        var vm = new SkinDialogViewModel(Dialog, this, account);
        Dialog.Show(vm);
        vm.Start();
    }

    // ---------------- 自定义头像（左下角账号图标） ----------------

    [ObservableProperty] private Bitmap? _customAvatar;
    public bool HasCustomAvatar => CustomAvatar is not null;

    partial void OnCustomAvatarChanged(Bitmap? value) => OnPropertyChanged(nameof(HasCustomAvatar));

    /// <summary>按设置重新读取头像；文件丢了或打不开就当没有，回到首字母图标。</summary>
    public void ReloadCustomAvatar()
    {
        CustomAvatar = null;
        var path = Services.Avatar.CurrentPath;
        if (path is null) return;
        try
        {
            using var stream = File.OpenRead(path);
            CustomAvatar = Bitmap.DecodeToWidth(stream, 160); // 只要小图，大图不占内存
        }
        catch (Exception ex)
        {
            AppLog.Warn("自定义头像打不开：" + ex.Message);
        }
    }

    // ---------------- 功能隐藏 + F12 ----------------
    // 沿用旧的四个键（启动/下载/设置/更多）：“启动”同时控制 主页 和 实例库。

    public bool ShowHome => ForceShowAll || !IsHidden("启动");
    public bool ShowPlay => ForceShowAll || !IsHidden("启动页");
    public bool ShowDiscover => ForceShowAll || !IsHidden("下载");
    public bool ShowLibrary => ForceShowAll || !IsHidden("启动");
    public bool ShowMultiplayer => ForceShowAll || !IsHidden("联机");
    public bool ShowSettings => ForceShowAll || !IsHidden("设置");
    public bool ShowMore => ForceShowAll || !IsHidden("更多");

    public bool HideLaunch { get => IsHidden("启动"); set => SetHidden("启动", value); }
    public bool HidePlay { get => IsHidden("启动页"); set => SetHidden("启动页", value); }
    public bool HideDownload { get => IsHidden("下载"); set => SetHidden("下载", value); }
    public bool HideMultiplayer { get => IsHidden("联机"); set => SetHidden("联机", value); }
    public bool HideSettings { get => IsHidden("设置"); set => SetHidden("设置", value); }
    public bool HideMore { get => IsHidden("更多"); set => SetHidden("更多", value); }

    private bool IsHidden(string page) => Services.Settings.Current.HiddenPages.Contains(page);

    private void SetHidden(string page, bool hidden)
    {
        var list = Services.Settings.Current.HiddenPages;
        if (hidden && !list.Contains(page)) list.Add(page);
        else if (!hidden) list.Remove(page);
        OnPropertyChanged(nameof(HideLaunch));
        OnPropertyChanged(nameof(HidePlay));
        OnPropertyChanged(nameof(HideDownload));
        OnPropertyChanged(nameof(HideSettings));
        OnPropertyChanged(nameof(HideMultiplayer));
        OnPropertyChanged(nameof(HideMore));
        NotifyPageVisibility();
        _ = Services.Settings.SaveAsync();
    }

    private void NotifyPageVisibility()
    {
        OnPropertyChanged(nameof(ShowHome));
        OnPropertyChanged(nameof(ShowPlay));
        OnPropertyChanged(nameof(ShowDiscover));
        OnPropertyChanged(nameof(ShowLibrary));
        OnPropertyChanged(nameof(ShowMultiplayer));
        OnPropertyChanged(nameof(ShowSettings));
        OnPropertyChanged(nameof(ShowMore));
    }

    /// <summary>F12：切换强制显示 5 秒，不写盘（定时由 MainWindow 持有）。</summary>
    public void ToggleForceShowAll()
    {
        ForceShowAll = !ForceShowAll;
        NotifyPageVisibility();
    }

    public void ClearForceShowAll() => ForceShowAll = false;

    partial void OnForceShowAllChanged(bool value) => NotifyPageVisibility();

    // ---------------- 主窗口随游戏最小化/恢复 ----------------

    public void MinimizeForGame()
    {
        if (Services.Settings.Current.LauncherVisibility == LauncherVisibility.Keep) return;
        // 最小化 与 关闭到托盘 在桌面环境都退化为最小化（未实现托盘）
        Window.WindowState = WindowState.Minimized;
        _windowMinimizedForGame = true;
    }

    public void RestoreFromGame()
    {
        if (!_windowMinimizedForGame) return;
        _windowMinimizedForGame = false;
        Window.WindowState = WindowState.Normal;
        Window.Activate();
    }
}
