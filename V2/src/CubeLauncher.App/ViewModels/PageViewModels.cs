using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CubeLauncher.App.Services;
using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.ViewModels;

// ---------------- 主页 ----------------

/// <summary>主页：问候 + 当前实例的大启动卡 + 最近游玩 + 热门整合包。</summary>
public sealed partial class HomeViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;

    public MainWindowViewModel Main => _main;
    public ObservableCollection<CommunityProject> Featured { get; } = new();

    [ObservableProperty] private bool _featuredLoading;
    [ObservableProperty] private string _featuredStatus = "";
    [ObservableProperty] private int _feedIndex;

    // 主页“发现新内容”的四个标签：(项目类型, Modrinth 排序, 点进去后落到发现页的分类)
    private static readonly (ProjectKind Kind, string Sort)[] Feeds =
    {
        (ProjectKind.Modpack, "最新发布"),
        (ProjectKind.Modpack, "下载量"),
        (ProjectKind.Mod, "最新发布"),
        (ProjectKind.Shader, "最新发布"),
    };

    private static readonly TimeSpan FeedFreshFor = TimeSpan.FromMinutes(10);

    // 四个标签各存一份结果：切回来时当帧就换好内容，不用等网络。
    private readonly List<CommunityProject>?[] _feedCache = new List<CommunityProject>?[Feeds.Length];
    private readonly DateTimeOffset[] _feedCachedAt = new DateTimeOffset[Feeds.Length];
    // 同一个标签同时只允许一个请求在飞，切换时复用同一个 Task，避免重复打接口。
    private readonly Task<List<CommunityProject>>?[] _feedInflight = new Task<List<CommunityProject>>?[Feeds.Length];
    private readonly SemaphoreSlim _feedGate = new(3);

    public HomeViewModel(MainWindowViewModel main) => _main = main;

    public string Greeting
    {
        get
        {
            var h = DateTime.Now.Hour;
            var hello = h switch { < 5 => "夜深了", < 11 => "早上好", < 14 => "中午好", < 18 => "下午好", _ => "晚上好" };
            var name = _main.SelectedAccount?.Username;
            return string.IsNullOrEmpty(name) ? hello : $"{hello}，{name}";
        }
    }

    public string GreetingSub => _main.Instances.Count == 0
        ? "先下载一个整合包就能直接玩，也可以点「一键联机」和朋友一起。"
        : "准备好了就开始游戏，也可以逛逛有什么新东西。";

    public string FeedTitle => FeedIndex switch
    {
        0 => "刚刚发布的整合包",
        1 => "热门整合包",
        2 => "新发布的 Mod",
        _ => "新发布的光影",
    };

    /// <summary>底部“查看更多”按钮上的文案，跟着标签走。</summary>
    public string FeedMoreText => FeedIndex switch
    {
        0 => "查看更多整合包",
        1 => "查看更多热门整合包",
        2 => "查看更多 Mod",
        _ => "查看更多光影",
    };

    partial void OnFeedIndexChanged(int value)
    {
        OnPropertyChanged(nameof(FeedTitle));
        OnPropertyChanged(nameof(FeedMoreText));
    }

    public void NotifyAccountChanged() => OnPropertyChanged(nameof(Greeting));

    private bool IsFeedFresh(int index) =>
        _feedCache[index] is not null && DateTimeOffset.UtcNow - _feedCachedAt[index] < FeedFreshFor;

    /// <summary>回到主页时：当前标签没缓存或过期就刷新一次，顺手在后台把另外三个标签也备好。</summary>
    public void EnsureFeatured()
    {
        OnPropertyChanged(nameof(Greeting));
        OnPropertyChanged(nameof(GreetingSub));

        // 有缓存但页面是空的（比如刚重进主页），直接铺上，不再闪一下加载态
        if (Featured.Count == 0 && _feedCache[FeedIndex] is not null) ApplyFeed(FeedIndex);
        if (!IsFeedFresh(FeedIndex)) _ = LoadFeedAsync(FeedIndex);
        _ = WarmFeedsAsync();
    }

    [RelayCommand]
    private void SelectFeed(string index)
    {
        var i = int.Parse(index);
        FeedIndex = i;

        // 命中缓存：不 await、不发请求，这一帧就把内容换掉，点击即出结果
        if (_feedCache[i] is not null)
        {
            ApplyFeed(i);
            FeaturedLoading = false;
            _ = WarmFeedsAsync();
            return;
        }

        _ = LoadFeedAsync(i); // 没缓存：后台加载，同时把已备好的其它标签放到点子上
    }

    [RelayCommand]
    private async Task LoadFeaturedAsync()
    {
        _feedCache[FeedIndex] = null; // 手动刷新才强制回源
        await LoadFeedAsync(FeedIndex);
        _ = WarmFeedsAsync();
    }

    private async Task LoadFeedAsync(int index)
    {
        if (index == FeedIndex)
        {
            FeaturedLoading = true;
            FeaturedStatus = "";
        }
        try
        {
            var list = await FetchFeedAsync(index);
            if (index != FeedIndex) return;
            ApplyFeed(index);
            if (list.Count == 0) FeaturedStatus = "暂时没有内容。";
        }
        catch (Exception ex)
        {
            if (index != FeedIndex) return;
            _feedCache[index] = null; // 下次点回来时重试
            FeaturedStatus = "内容加载失败（网络不通时不影响使用）：" + ex.Message;
        }
        finally
        {
            if (index == FeedIndex) FeaturedLoading = false;
        }
    }

    /// <summary>把缓存里的列表整段铺到界面。同步执行，所以切换标签是即时的。</summary>
    private void ApplyFeed(int index)
    {
        if (_feedCache[index] is not { } list) return;
        Featured.Clear();
        foreach (var p in list) Featured.Add(p);
        FeaturedStatus = list.Count == 0 ? "暂时没有内容。" : "";
    }

    private Task<List<CommunityProject>> FetchFeedAsync(int index)
    {
        if (_feedInflight[index] is { } running) return running;
        var (kind, sort) = Feeds[index];
        var task = FetchFeedCoreAsync(index, kind, sort);
        _feedInflight[index] = task;
        return task;
    }

    private async Task<List<CommunityProject>> FetchFeedCoreAsync(int index, ProjectKind kind, string sort)
    {
        await _feedGate.WaitAsync();
        try
        {
            var list = await _main.Services.Community.SearchAsync("Modrinth", kind,
                null, null, null, sort, 8, 0, CancellationToken.None);
            _feedCache[index] = list;
            _feedCachedAt[index] = DateTimeOffset.UtcNow;
            return list;
        }
        finally
        {
            _feedInflight[index] = null;
            _feedGate.Release();
        }
    }

    /// <summary>后台把其它三个标签预热好。失败无所谓，用户真点过去时会重新拉。</summary>
    private async Task WarmFeedsAsync()
    {
        var pending = new List<int>();
        for (var i = 0; i < Feeds.Length; i++)
        {
            if (i == FeedIndex || IsFeedFresh(i) || _feedInflight[i] is not null) continue;
            pending.Add(i);
        }
        if (pending.Count == 0) return;
        foreach (var i in pending)
        {
            try { await FetchFeedAsync(i); }
            catch { /* 预热失败不打扰用户 */ }
        }
    }

    [RelayCommand]
    private void OpenFeatured(CommunityProject project) => _main.OpenProject(project, Feeds[FeedIndex].Kind);

    [RelayCommand]
    private void MoreOfFeed() => _main.OpenDiscover(Feeds[FeedIndex].Kind switch
    {
        ProjectKind.Mod => 1,
        ProjectKind.Shader => 4,
        _ => 2,
    });

    [RelayCommand]
    private async Task InstallLatestAsync()
    {
        if (await _main.Download.Game.InstallLatestReleaseAsync())
            _main.CurrentPageIndex = MainWindowViewModel.PageHome;
    }

    [RelayCommand]
    private void OpenMultiplayer() => _main.CurrentPageIndex = MainWindowViewModel.PageMultiplayer;

    [RelayCommand]
    private async Task OptimizeAsync()
    {
        if (_main.SelectedInstance is not { } instance)
        {
            await _main.Dialog.AlertAsync("还没有游戏版本", "先下载一个整合包或安装一个游戏版本，再来一键优化。");
            return;
        }
        OpenOptimize(_main, instance);
    }

    public static void OpenOptimize(MainWindowViewModel main, GameInstance instance)
    {
        var dialog = new OptimizeDialogViewModel(main.Dialog, main, instance);
        main.Dialog.Show(dialog);
        dialog.Start();
    }

    [RelayCommand]
    private void SelectRecent(GameInstance instance) => _main.SelectedInstance = instance;

    [RelayCommand]
    private void BrowseModpacks() => _main.OpenDiscover(2);

    [RelayCommand]
    private void InstallGame() => _main.OpenDiscover(0);

    [RelayCommand]
    private void OpenLibrary() => _main.CurrentPageIndex = MainWindowViewModel.PageLibrary;

    [RelayCommand]
    private void OpenCurrentInstance()
    {
        if (_main.SelectedInstance is { } i) _main.OpenInstance(i);
    }
}

// ---------------- 实例库 ----------------

public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;

    public MainWindowViewModel Main => _main;

    public LibraryViewModel(MainWindowViewModel main) => _main = main;

    [RelayCommand]
    private void Open(GameInstance instance) => _main.OpenInstance(instance);

    [RelayCommand]
    private async Task PlayAsync(GameInstance instance)
    {
        _main.SelectedInstance = instance;
        await _main.Launch.LaunchCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void BrowseModpacks() => _main.OpenDiscover(2);

    [RelayCommand]
    private void InstallGame() => _main.OpenDiscover(0);
}

// ---------------- 实例详情（内容管理 + 日志） ----------------

public sealed partial class ContentFile : ObservableObject
{
    public required string FullPath { get; init; }
    public required string DisplayName { get; init; }
    public required string SizeText { get; init; }
    public bool Enabled { get; init; }
}

public sealed partial class InstanceDetailViewModel : ObservableObject
{
    // 与 KindDirs 一致的内容目录；下标就是界面上的分类下标
    private static readonly string[] ContentDirs = { "mods", "resourcepacks", "shaderpacks", "datapacks" };
    private static readonly string[] ContentExts = { ".jar", ".zip", ".litemod" };

    private readonly MainWindowViewModel _main;

    public MainWindowViewModel Main => _main;
    public ObservableCollection<ContentFile> Files { get; } = new();

    [ObservableProperty] private GameInstance? _instance;
    [ObservableProperty] private int _tabIndex;
    [ObservableProperty] private int _kindIndex;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _logText = "";

    public bool IsContentTab => TabIndex == 0;
    public bool IsLogTab => TabIndex == 1;
    public bool IsEmpty => Files.Count == 0;
    public string DirHint => Instance is null ? "" : $"versions/{Instance.Id}/{ContentDirs[KindIndex]}";

    public InstanceDetailViewModel(MainWindowViewModel main)
    {
        _main = main;
        Files.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));
    }

    public void Load(GameInstance instance)
    {
        // 先置空再赋值，让页面里按实例创建的头部重新生成
        Instance = null;
        Instance = instance;
        TabIndex = 0;
        KindIndex = 0;
        StatusText = "";
        Reload();
    }

    partial void OnTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsContentTab));
        OnPropertyChanged(nameof(IsLogTab));
        if (value == 1) ReadLog();
    }

    partial void OnKindIndexChanged(int value)
    {
        OnPropertyChanged(nameof(DirHint));
        Reload();
    }

    [RelayCommand]
    private void SelectTab(string index) => TabIndex = int.Parse(index);

    [RelayCommand]
    private void SelectKind(string index) => KindIndex = int.Parse(index);

    private string ContentDir() =>
        Path.Combine(_main.Services.Paths.VersionDir(Instance!.Id), ContentDirs[KindIndex]);

    private void Reload()
    {
        Files.Clear();
        if (Instance is null) return;
        var dir = ContentDir();
        if (!Directory.Exists(dir)) return;
        foreach (var path in Directory.EnumerateFiles(dir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(path);
            var enabled = !name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            var baseName = enabled ? name : name[..^".disabled".Length];
            if (!ContentExts.Contains(Path.GetExtension(baseName), StringComparer.OrdinalIgnoreCase)) continue;
            var size = new FileInfo(path).Length;
            Files.Add(new ContentFile
            {
                FullPath = path,
                DisplayName = baseName,
                Enabled = enabled,
                SizeText = size >= 1 << 20 ? $"{size / 1048576.0:F1} MB" : $"{Math.Max(1, size / 1024)} KB",
            });
        }
    }

    /// <summary>启用/停用：给文件加或去掉 .disabled 后缀（Fabric/Forge/资源包列表都会忽略这种文件）。</summary>
    [RelayCommand]
    private void Toggle(ContentFile file)
    {
        try
        {
            var target = file.Enabled ? file.FullPath + ".disabled" : file.FullPath[..^".disabled".Length];
            if (File.Exists(target)) throw new IOException("同名文件已存在：" + Path.GetFileName(target));
            File.Move(file.FullPath, target);
            StatusText = file.Enabled ? $"已停用 {file.DisplayName}" : $"已启用 {file.DisplayName}";
        }
        catch (Exception ex)
        {
            StatusText = "操作失败：" + ex.Message;
        }
        Reload();
    }

    [RelayCommand]
    private async Task DeleteFileAsync(ContentFile file)
    {
        var ok = await _main.Dialog.ConfirmAsync("删除文件", $"确认删除「{file.DisplayName}」？\n\n只会删除这一个文件。");
        if (!ok) return;
        try
        {
            File.Delete(file.FullPath);
            StatusText = $"已删除 {file.DisplayName}";
        }
        catch (Exception ex)
        {
            StatusText = "删除失败：" + ex.Message;
        }
        Reload();
    }

    [RelayCommand]
    private void AddMore()
    {
        // 分类下标与发现页分区下标的对应：mods→1、资源包→3、光影→4、数据包→5
        _main.OpenDiscover(KindIndex switch { 0 => 1, 1 => 3, 2 => 4, _ => 5 });
    }

    [RelayCommand]
    private void Refresh()
    {
        Reload();
        if (TabIndex == 1) ReadLog();
    }

    private void ReadLog()
    {
        if (Instance is null) return;
        var file = Path.Combine(_main.Services.Paths.VersionDir(Instance.Id), "logs", "launcher-output.log");
        if (!File.Exists(file))
        {
            LogText = "还没有日志。启动一次游戏后，这里会显示最后 400 行。";
            return;
        }
        try
        {
            // 游戏运行中日志文件被占用，需要允许共享读
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            var queue = new Queue<string>();
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                queue.Enqueue(line);
                if (queue.Count > 400) queue.Dequeue();
            }
            LogText = string.Join('\n', queue);
        }
        catch (Exception ex)
        {
            LogText = "读取日志失败：" + ex.Message;
        }
    }

    // ---- 实例级操作：转交给已有的启动 VM，保证行为一致 ----

    [RelayCommand]
    private async Task PlayAsync()
    {
        if (Instance is null) return;
        _main.SelectedInstance = Instance;
        await _main.Launch.LaunchCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (Instance is not null) _main.Launch.OpenInstanceFolderCommand.Execute(Instance);
    }

    [RelayCommand]
    private void Optimize()
    {
        if (Instance is not null) HomeViewModel.OpenOptimize(_main, Instance);
    }

    [RelayCommand]
    private void EditOverrides()
    {
        if (Instance is not null) _main.Launch.EditInstanceOverridesCommand.Execute(Instance);
    }

    [RelayCommand]
    private async Task RenameAsync()
    {
        if (Instance is null) return;
        var instance = Instance;
        await _main.Launch.RenameInstanceCommand.ExecuteAsync(instance);
        Load(instance);
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (Instance is null) return;
        var instance = Instance;
        await _main.Launch.DeleteInstanceCommand.ExecuteAsync(instance);
        if (_main.Instances.All(i => i.Id != instance.Id))
            _main.CurrentPageIndex = MainWindowViewModel.PageLibrary;
    }

    [RelayCommand]
    private void Back() => _main.CurrentPageIndex = MainWindowViewModel.PageLibrary;
}

// ---------------- 账号管理对话框 ----------------

public sealed partial class AccountDialogViewModel : ObservableObject
{
    private readonly DialogService _dialog;
    private readonly MainWindowViewModel _main;

    public MainWindowViewModel Main => _main;

    /// <summary>本机是否已经有一个通过所有权校验的微软正版账号。</summary>
    public bool HasMicrosoftAccount =>
        _main.Accounts.Any(a => !a.IsOffline && a.OwnershipVerified);

    public string MicrosoftAccountName =>
        _main.Accounts.FirstOrDefault(a => !a.IsOffline && a.OwnershipVerified)?.Username ?? "";

    public string MicrosoftHint => HasMicrosoftAccount
        ? $"已登录：{MicrosoftAccountName}。可以进正版服务器、用自己的皮肤；要换号或再加一个，点「添加账号」。"
        : "已购买 Minecraft Java 版的账号。可以进正版服务器、用自己的皮肤。";

    [ObservableProperty] private string _offlineName = "";
    [ObservableProperty] private string _errorText = "";

    public AccountDialogViewModel(DialogService dialog, MainWindowViewModel main)
    {
        _dialog = dialog;
        _main = main;
    }

    [RelayCommand]
    private void Close() => _dialog.Close();

    /// <summary>微软正版登录：沿用原来的设备码流程（登录 → Xbox → XSTS → 所有权检查）。</summary>
    [RelayCommand]
    private void AddMicrosoft()
    {
        _dialog.Close();
        _main.Launch.AddAccountCommand.Execute(null);
    }

    [RelayCommand]
    private async Task AddOfflineAsync()
    {
        ErrorText = "";
        try
        {
            var account = await _main.Services.Accounts.AddOfflineAsync(OfflineName);
            await _main.RefreshAccountsAsync(account.Id);
            OfflineName = "";
        }
        catch (ArgumentException ex)
        {
            ErrorText = ex.Message;
        }
    }

    [RelayCommand]
    private async Task RemoveAsync(MinecraftAccount account)
    {
        _main.SelectedAccount = account;
        _dialog.Close();
        await _main.Launch.RemoveAccountCommand.ExecuteAsync(null);
    }
}
