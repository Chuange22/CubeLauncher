using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CubeLauncher.App.Services;
using CubeLauncher.App.Views;
using CubeLauncher.Core;

namespace CubeLauncher.App.ViewModels;

/// <summary>
/// 「启动」页：按“正版 / 离线”两个标签显示当前账号的头像（皮肤的脸）和昵称，
/// 底部是启动游戏、选版本、版本设置。账号和实例的选中状态都在 MainWindowViewModel 里，这里只是另一个入口。
/// </summary>
public sealed partial class PlayViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;
    private bool _offlineTab;
    private int _skinGeneration;

    public PlayViewModel(MainWindowViewModel main)
    {
        _main = main;
        main.Launch.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LaunchViewModel.IsLaunching)) LaunchHereCommand.NotifyCanExecuteChanged();
        };
    }

    // ---------------- 标签 ----------------

    public bool IsPremiumTab { get => !_offlineTab; set { if (value) SwitchTab(false); } }
    public bool IsOfflineTab { get => _offlineTab; set { if (value) SwitchTab(true); } }

    private void SwitchTab(bool offline)
    {
        if (_offlineTab == offline) return;
        SetTab(offline);
        // 切标签 = 换到该类型的账号；已经选着该类型的账号就不动
        var target = _main.SelectedAccount is { } s && s.IsOffline == offline
            ? s
            : _main.Accounts.FirstOrDefault(a => a.IsOffline == offline);
        if (target is not null && !ReferenceEquals(target, _main.SelectedAccount))
            _main.SelectedAccount = target; // 会回调 NotifyAccountChanged
        Recompute();
    }

    private void SetTab(bool offline)
    {
        _offlineTab = offline;
        OnPropertyChanged(nameof(IsPremiumTab));
        OnPropertyChanged(nameof(IsOfflineTab));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(AccountHint));
    }

    // ---------------- 当前账号 ----------------

    [ObservableProperty] private MinecraftAccount? _currentAccount;
    [ObservableProperty] private Bitmap? _skinBitmap;
    [ObservableProperty] private string _offlineName = "";
    [ObservableProperty] private string _offlineError = "";

    public bool HasAccount => CurrentAccount is not null;
    public bool HasSkin => SkinBitmap is not null;
    public bool NoSkin => SkinBitmap is null;
    public string DisplayName => CurrentAccount?.Username ?? "";
    public bool CanEditName => CurrentAccount?.IsOffline == true;
    public string EmptyTitle => _offlineTab ? "还没有离线账号" : "还没有正版账号";
    public string AccountHint => CurrentAccount is null ? ""
        : CurrentAccount.IsOffline
            ? "离线账号：能玩单人和局域网，进不了正版服务器"
            : "正版账号：可以进正版服务器";

    partial void OnCurrentAccountChanged(MinecraftAccount? value) => RaiseAccountProperties();

    partial void OnSkinBitmapChanged(Bitmap? value)
    {
        OnPropertyChanged(nameof(HasSkin));
        OnPropertyChanged(nameof(NoSkin));
    }

    private void RaiseAccountProperties()
    {
        OnPropertyChanged(nameof(HasAccount));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(CanEditName));
        OnPropertyChanged(nameof(AccountHint));
        EditSkinCommand.NotifyCanExecuteChanged();
        EditNameCommand.NotifyCanExecuteChanged();
        LaunchHereCommand.NotifyCanExecuteChanged();
    }

    private void Recompute()
    {
        var sel = _main.SelectedAccount;
        var next = sel is not null && sel.IsOffline == _offlineTab ? sel : null;
        var changed = !ReferenceEquals(next, CurrentAccount);
        CurrentAccount = next;
        if (!changed) RaiseAccountProperties(); // 同一个账号改了昵称
        _ = ReloadSkinAsync();
    }

    /// <summary>账号选中变化：标签跟着选中账号的类型走。</summary>
    public void NotifyAccountChanged()
    {
        if (_main.SelectedAccount is { } s && s.IsOffline != _offlineTab) SetTab(s.IsOffline);
        Recompute();
    }

    public void NotifyInstanceChanged()
    {
        OnPropertyChanged(nameof(HasInstance));
        OnPropertyChanged(nameof(VersionText));
        LaunchHereCommand.NotifyCanExecuteChanged();
        InstanceSettingsCommand.NotifyCanExecuteChanged();
    }

    public void OnShown()
    {
        if (_main.SelectedAccount is { } s) SetTab(s.IsOffline);
        Recompute();
    }

    // ---------------- 皮肤 ----------------

    /// <summary>先用缓存立刻出图，再在后台联网更新（正版账号）。账号切换过快时丢弃过期结果。</summary>
    public async Task ReloadSkinAsync()
    {
        var account = CurrentAccount;
        var generation = ++_skinGeneration;
        if (account is null)
        {
            SkinBitmap = null;
            return;
        }
        try
        {
            var skins = _main.Services.Skins;
            var cached = await skins.GetAsync(account, allowNetwork: false);
            if (generation != _skinGeneration) return;
            SkinBitmap = Decode(cached);
            if (account.IsOffline) return;

            var latest = await skins.GetAsync(account, allowNetwork: true);
            if (generation != _skinGeneration) return;
            SkinBitmap = Decode(latest);
        }
        catch (Exception ex)
        {
            AppLog.Warn("加载皮肤失败：" + ex.Message);
        }
    }

    public static Bitmap? Decode(SkinData? data)
    {
        if (data is null) return null;
        try
        {
            using var ms = new MemoryStream(data.Png);
            return new Bitmap(ms);
        }
        catch
        {
            return null;
        }
    }

    // ---------------- 版本 ----------------

    public bool HasInstance => _main.SelectedInstance is not null;
    public string VersionText => _main.SelectedInstance?.Name ?? "还没有游戏版本";

    // ---------------- 命令 ----------------

    private bool CanLaunchHere() => CurrentAccount is not null && _main.SelectedInstance is not null
                                    && !_main.Launch.IsLaunching;

    [RelayCommand(CanExecute = nameof(CanLaunchHere))]
    private async Task LaunchHereAsync()
    {
        // 启动用的是全局选中的账号；这里保证它就是页面上显示的这个
        if (CurrentAccount is { } account && !ReferenceEquals(_main.SelectedAccount, account))
            _main.SelectedAccount = account;
        await _main.Launch.LaunchCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void PickInstance() =>
        _main.Dialog.Show(new InstancePickerDialogViewModel(_main.Dialog, _main));

    [RelayCommand(CanExecute = nameof(HasInstance))]
    private void InstanceSettings() =>
        _main.Launch.EditInstanceOverridesCommand.Execute(_main.SelectedInstance);

    [RelayCommand(CanExecute = nameof(HasAccount))]
    private void EditSkin() => _main.OpenSkinDialog(CurrentAccount);

    [RelayCommand(CanExecute = nameof(CanEditName))]
    private async Task EditNameAsync()
    {
        if (CurrentAccount is not { IsOffline: true } account) return;
        var name = await _main.Dialog.InputAsync("修改昵称",
            "新的游戏昵称（3-16 位英文/数字/下划线）。\n改昵称后单人存档里的玩家数据可能对不上，进游戏会像换了个新玩家。",
            account.Username);
        if (string.IsNullOrWhiteSpace(name) || name.Trim() == account.Username) return;
        try
        {
            await _main.Services.Accounts.RenameOfflineAsync(account.Id, name);
            await _main.RefreshAccountsAsync(account.Id);
            Recompute();
        }
        catch (ArgumentException ex)
        {
            await _main.Dialog.AlertAsync("没能改昵称", ex.Message);
        }
    }

    [RelayCommand]
    private void SwitchAccount() => _main.OpenAccountsCommand.Execute(null);

    [RelayCommand]
    private void LoginMicrosoft() => _main.Launch.AddAccountCommand.Execute(null);

    [RelayCommand]
    private async Task AddOfflineAsync()
    {
        OfflineError = "";
        try
        {
            var account = await _main.Services.Accounts.AddOfflineAsync(OfflineName);
            OfflineName = "";
            await _main.RefreshAccountsAsync(account.Id);
        }
        catch (ArgumentException ex)
        {
            OfflineError = ex.Message;
        }
    }
}

// ---------------- 选择游戏版本 ----------------

public sealed record InstancePickItem(GameInstance Instance, bool IsCurrent)
{
    public string Subtitle => Instance.Loader is "无" or "" or null
        ? $"{Instance.GameVersion} · 原版"
        : $"{Instance.GameVersion} · {Instance.Loader} {Instance.LoaderVersion}";
}

public sealed partial class InstancePickerDialogViewModel : ObservableObject
{
    private readonly DialogService _dialog;
    private readonly MainWindowViewModel _main;

    public IReadOnlyList<InstancePickItem> Items { get; }
    public bool HasItems => Items.Count > 0;
    public bool IsEmpty => !HasItems;

    public InstancePickerDialogViewModel(DialogService dialog, MainWindowViewModel main)
    {
        _dialog = dialog;
        _main = main;
        var current = main.SelectedInstance?.Id;
        Items = main.Instances.Select(i => new InstancePickItem(i, i.Id == current)).ToList();
    }

    [RelayCommand]
    private void Choose(InstancePickItem item)
    {
        _main.SelectedInstance = item.Instance;
        _dialog.Close();
    }

    [RelayCommand]
    private void Close() => _dialog.Close();

    [RelayCommand]
    private void GoDownload()
    {
        _dialog.Close();
        _main.OpenDiscover(2);
    }
}

// ---------------- 皮肤对话框 ----------------

public sealed partial class SkinDialogViewModel : ObservableObject
{
    private readonly DialogService _dialog;
    private readonly MainWindowViewModel _main;
    private byte[]? _pendingPng;

    public MinecraftAccount Account { get; }
    public bool IsPremium => !Account.IsOffline;
    public bool IsOffline => Account.IsOffline;
    public string Title => $"皮肤 — {Account.Username}";
    public string ApplyText => IsPremium ? "上传到我的 Minecraft 账号" : "保存";
    public string NoteText => IsPremium
        ? "皮肤会上传到你的 Minecraft 账号，进游戏和别的启动器里也会变；之后想改回去，可以再导入一张，或到 minecraft.net 修改。Mojang 对更换皮肤有频率限制。"
        : "离线账号的皮肤只保存在这台电脑，用于在启动器里显示。游戏里看到自己的皮肤需要另外安装皮肤类 Mod（如 CustomSkinLoader）。";

    [ObservableProperty] private Bitmap? _currentBitmap;
    [ObservableProperty] private Bitmap? _pendingBitmap;
    [ObservableProperty] private string _fileName = "";
    [ObservableProperty] private int _modelIndex; // 0 经典 / 1 纤细
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private bool _isBusy;

    public Bitmap? PreviewBitmap => PendingBitmap ?? CurrentBitmap;
    public bool HasPending => PendingBitmap is not null;
    public bool CanReset => IsOffline && CurrentBitmap is not null && !IsBusy;
    public bool NotBusy => !IsBusy;

    public SkinDialogViewModel(DialogService dialog, MainWindowViewModel main, MinecraftAccount account)
    {
        _dialog = dialog;
        _main = main;
        Account = account;
    }

    partial void OnCurrentBitmapChanged(Bitmap? value)
    {
        OnPropertyChanged(nameof(PreviewBitmap));
        OnPropertyChanged(nameof(CanReset));
    }

    partial void OnPendingBitmapChanged(Bitmap? value)
    {
        OnPropertyChanged(nameof(PreviewBitmap));
        OnPropertyChanged(nameof(HasPending));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(NotBusy));
        OnPropertyChanged(nameof(CanReset));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    public async void Start()
    {
        try
        {
            var data = await _main.Services.Skins.GetAsync(Account, allowNetwork: false);
            CurrentBitmap = PlayViewModel.Decode(data);
            if (data is not null) ModelIndex = data.Slim ? 1 : 0;
        }
        catch (Exception ex)
        {
            AppLog.Warn("打开皮肤对话框时读取当前皮肤失败：" + ex.Message);
        }
    }

    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        Error = "";
        var files = await _main.Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择皮肤图片",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("皮肤 PNG 图片") { Patterns = new[] { "*.png" } } },
        });
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            // 先看大小再读，避免误选了一个几百 MB 的文件
            if (new FileInfo(path).Length > SkinFile.MaxBytes)
            {
                Error = "这个文件太大了，皮肤文件通常只有几 KB，请确认选的是皮肤图。";
                return;
            }
            var bytes = await File.ReadAllBytesAsync(path);
            if (SkinFile.Validate(bytes) is { } problem)
            {
                Error = problem;
                return;
            }
            var bitmap = PlayViewModel.Decode(new SkinData(bytes, false));
            if (bitmap is null)
            {
                Error = "这张图片打不开，可能已损坏。";
                return;
            }
            _pendingPng = bytes;
            PendingBitmap = bitmap;
            FileName = Path.GetFileName(path);
            ModelIndex = SkinModel.LooksSlim(bitmap) ? 1 : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = "读取文件失败：" + ex.Message;
        }
    }

    private bool CanApply() => HasPending && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        if (_pendingPng is null) return;
        Error = "";
        var slim = ModelIndex == 1;
        IsBusy = true;
        try
        {
            if (IsPremium) await _main.Services.Skins.UploadAsync(Account, _pendingPng, slim);
            else _main.Services.Skins.SaveLocal(Account, _pendingPng, slim);
            AppLog.Info($"皮肤已更换（{(IsPremium ? "正版，已上传" : "离线，仅本机")}）");
        }
        catch (InvalidOperationException ex)
        {
            Error = ex.Message;
            return;
        }
        catch (Exception ex)
        {
            // 网络错误等：消息里不会有令牌
            AppLog.Warn("更换皮肤失败：" + ex.Message);
            Error = "没能完成：" + ex.Message;
            return;
        }
        finally
        {
            IsBusy = false;
        }
        _dialog.Close();
        await _main.Play.ReloadSkinAsync();
    }

    [RelayCommand]
    private async Task ResetAsync()
    {
        if (!IsOffline) return;
        _main.Services.Skins.ClearLocal(Account);
        _dialog.Close();
        await _main.Play.ReloadSkinAsync();
    }

    [RelayCommand]
    private void Close()
    {
        if (!IsBusy) _dialog.Close();
    }
}
