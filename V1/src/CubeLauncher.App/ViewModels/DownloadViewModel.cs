using System.Collections.ObjectModel;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CubeLauncher.App.Services;
using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.ViewModels;

/// <summary>下载页容器：左侧子导航 游戏 / Mod / 整合包 / 资源包 / 光影包 / 数据包。</summary>
public sealed partial class DownloadViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;

    public MainWindowViewModel Main => _main;
    public GameDownloadViewModel Game { get; }
    public CommunityBrowserViewModel Mods { get; }
    public CommunityBrowserViewModel Modpacks { get; }
    public CommunityBrowserViewModel ResourcePacks { get; }
    public CommunityBrowserViewModel Shaders { get; }
    public CommunityBrowserViewModel Datapacks { get; }

    [ObservableProperty] private int _sectionIndex = 2;
    [ObservableProperty] private object _currentSection;
    public string[] SectionNames { get; } = { "游戏", "Mod", "整合包", "资源包", "光影包", "数据包" };

    [RelayCommand]
    private void SelectSection(string index) => SectionIndex = int.Parse(index);

    public DownloadViewModel(MainWindowViewModel main)
    {
        _main = main;
        Game = new GameDownloadViewModel(main);
        Mods = new CommunityBrowserViewModel(main, ProjectKind.Mod, "Mod");
        Modpacks = new CommunityBrowserViewModel(main, ProjectKind.Modpack, "整合包");
        ResourcePacks = new CommunityBrowserViewModel(main, ProjectKind.ResourcePack, "资源包");
        Shaders = new CommunityBrowserViewModel(main, ProjectKind.Shader, "光影包");
        Datapacks = new CommunityBrowserViewModel(main, ProjectKind.Datapack, "数据包");
        _currentSection = Modpacks;
    }

    /// <summary>发现页被打开/切换时：当前分类还没数据就去加载（游戏清单或首次热门搜索）。</summary>
    public void OnShown()
    {
        if (CurrentSection is GameDownloadViewModel) Game.EnsureManifestLoaded();
        else if (CurrentSection is CommunityBrowserViewModel browser) browser.EnsureFirstSearch();
    }

    partial void OnSectionIndexChanged(int value)
    {
        CurrentSection = value switch
        {
            1 => Mods,
            2 => Modpacks,
            3 => ResourcePacks,
            4 => Shaders,
            5 => Datapacks,
            _ => Game,
        };
        OnShown();
    }

    public void NotifySelectedInstanceChanged()
    {
        foreach (var b in new[] { Mods, Modpacks, ResourcePacks, Shaders, Datapacks })
            b.SelectedInstanceChanged();
    }
}

// ---------------- 游戏安装页 ----------------

public sealed partial class GameDownloadViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;
    private List<ManifestVersion> _all = new();
    private bool _manifestRequested;

    public MainWindowViewModel Main => _main;

    public ObservableCollection<ManifestVersion> Versions { get; } = new();
    public ObservableCollection<string> LoaderVersions { get; } = new();

    [ObservableProperty] private bool _showRelease = true;
    [ObservableProperty] private bool _showSnapshot;
    [ObservableProperty] private ManifestVersion? _selectedVersion;
    [ObservableProperty] private string _selectedLoader = "无";
    [ObservableProperty] private string? _selectedLoaderVersion;
    [ObservableProperty] private string _loaderVersionText = "";
    [ObservableProperty] private string _instanceName = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _versionFilter = "";

    public string[] Loaders { get; } = { "无", "Fabric", "Quilt", "NeoForge", "Forge" };

    public bool UsesLoaderVersionList => SelectedLoader is "Fabric" or "Quilt";
    public bool UsesLoaderVersionText => SelectedLoader is "NeoForge" or "Forge";
    /// <summary>加载器版本区域的说明：没选游戏版本、正在获取、没有可用版本时给出人话，而不是留一个空下拉框。</summary>
    [ObservableProperty] private string _loaderStatus = "";
    [ObservableProperty] private bool _loaderLoading;
    public bool HasLoaderStatus => !string.IsNullOrEmpty(LoaderStatus);
    public bool ShowLoaderPicker => UsesLoaderVersionList && LoaderVersions.Count > 0;
    partial void OnLoaderStatusChanged(string value) => OnPropertyChanged(nameof(HasLoaderStatus));

    private void RefreshLoaderStatus()
    {
        OnPropertyChanged(nameof(ShowLoaderPicker));
        if (!UsesLoaderVersionList) { LoaderStatus = ""; return; }
        if (SelectedVersion is null) LoaderStatus = "先在左边选一个游戏版本，这里会列出可用的 " + SelectedLoader + " 版本。";
        else if (LoaderLoading) LoaderStatus = "正在获取 " + SelectedLoader + " 版本…";
        else if (LoaderVersions.Count == 0)
            LoaderStatus = $"{SelectedLoader} 暂时没有支持 {SelectedVersion.Id} 的版本。换一个游戏版本，或者选别的加载器试试。";
        else LoaderStatus = "";
    }

    public string LoaderVersionHint => SelectedLoader == "NeoForge" ? "例如：21.1.65" : "例如：52.0.9";

    public GameDownloadViewModel(MainWindowViewModel main) => _main = main;

    public void EnsureManifestLoaded()
    {
        if (_manifestRequested) return;
        _manifestRequested = true;
        _ = LoadManifestAsync();
    }

    [RelayCommand]
    private async Task LoadManifestAsync()
    {
        IsLoading = true;
        StatusText = "";
        try
        {
            var services = _main.Services;
            var mojang = new MojangApi(services.Http, services.ManifestPolicy());
            var cache = Path.Combine(services.Paths.MetaDir, "version_manifest_v2.json");
            var manifest = await mojang.GetManifestOfflineOrOnlineAsync(cache, CancellationToken.None);
            _all = manifest.Versions;
            ApplyFilter();
            StatusText = $"共 {_all.Count} 个版本";
        }
        catch (Exception ex)
        {
            StatusText = "版本清单加载失败：" + ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ApplyFilter()
    {
        Versions.Clear();
        foreach (var v in _all)
        {
            var show = v.Type switch
            {
                "release" => ShowRelease,
                "snapshot" => ShowSnapshot,
                _ => ShowSnapshot, // old_alpha/old_beta 与快照归为一档
            };
            if (show && (string.IsNullOrWhiteSpace(VersionFilter) ||
                         v.Id.Contains(VersionFilter.Trim(), StringComparison.OrdinalIgnoreCase)))
                Versions.Add(v);
        }
    }

    partial void OnShowReleaseChanged(bool value) => ApplyFilter();
    partial void OnShowSnapshotChanged(bool value) => ApplyFilter();
    partial void OnVersionFilterChanged(string value) => ApplyFilter();

    partial void OnSelectedVersionChanged(ManifestVersion? value)
    {
        if (value is not null) InstanceName = DefaultName();
        LoaderVersions.Clear();
        SelectedLoaderVersion = null;
        RefreshLoaderStatus();
        _ = LoadLoaderVersionsAsync();
        InstallCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedLoaderChanged(string value)
    {
        OnPropertyChanged(nameof(UsesLoaderVersionList));
        OnPropertyChanged(nameof(UsesLoaderVersionText));
        OnPropertyChanged(nameof(LoaderVersionHint));
        LoaderVersions.Clear();
        SelectedLoaderVersion = null;
        var v = SelectedVersion;
        if (v is not null) InstanceName = DefaultName();
        RefreshLoaderStatus();
        _ = LoadLoaderVersionsAsync();
        InstallCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedLoaderVersionChanged(string? value) => InstallCommand.NotifyCanExecuteChanged();
    partial void OnLoaderVersionTextChanged(string value) => InstallCommand.NotifyCanExecuteChanged();

    private string DefaultName()
    {
        var v = SelectedVersion?.Id ?? "新实例";
        return SelectedLoader is "无" or "" ? v : $"{v}-{SelectedLoader}";
    }

    private int _loaderRequest;

    private async Task LoadLoaderVersionsAsync()
    {
        var version = SelectedVersion;
        var loader = SelectedLoader;
        if (version is null) { RefreshLoaderStatus(); return; }

        if (loader == "Forge")
        {
            await PrefillForgeVersionAsync(version.Id);
            return;
        }
        if (!UsesLoaderVersionList) { RefreshLoaderStatus(); return; }

        var request = ++_loaderRequest;
        LoaderLoading = true;
        RefreshLoaderStatus();
        var meta = loader == "Quilt" ? LoaderMetaClient.Quilt : LoaderMetaClient.Fabric;
        var mirror = _main.Services.ManifestPolicy() == FetchSourcePolicy.OfficialOnly
            ? null : MirrorUrls.DefaultMirrorBase;
        try
        {
            var versions = await meta.GetLoaderVersionsAsync(_main.Services.Http, version.Id, mirror, CancellationToken.None);
            if (request != _loaderRequest) return; // 期间用户又换了选择，丢掉旧结果
            LoaderVersions.Clear();
            foreach (var lv in versions) LoaderVersions.Add(lv.Version);
            SelectedLoaderVersion = LoaderVersions.FirstOrDefault();
        }
        catch (Exception ex)
        {
            if (request != _loaderRequest) return;
            LoaderVersions.Clear();
            StatusText = $"{loader} 版本列表加载失败：{ex.Message}";
        }
        finally
        {
            if (request == _loaderRequest)
            {
                LoaderLoading = false;
                RefreshLoaderStatus();
                InstallCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Forge 官方每个游戏版本都有“推荐版”，自动填上，用户不用去查版本号。查不到就保持手填。</summary>
    private async Task PrefillForgeVersionAsync(string mcVersion)
    {
        try
        {
            var json = await _main.Services.Http.GetStringAsync(
                "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json");
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var promos = doc.RootElement.GetProperty("promos");
            foreach (var key in new[] { $"{mcVersion}-recommended", $"{mcVersion}-latest" })
            {
                if (promos.TryGetProperty(key, out var v) && v.GetString() is { Length: > 0 } ver
                    && SelectedVersion?.Id == mcVersion && SelectedLoader == "Forge")
                {
                    LoaderVersionText = ver;
                    return;
                }
            }
            if (SelectedVersion?.Id == mcVersion && SelectedLoader == "Forge")
                StatusText = $"Forge 没有 {mcVersion} 的版本，换个游戏版本试试。";
        }
        catch { /* 网络不通就让用户手填 */ }
    }

    private bool CanInstall()
    {
        if (_main.Busy.IsBusy || IsLoading || SelectedVersion is null) return false;
        if (UsesLoaderVersionList) return !string.IsNullOrEmpty(SelectedLoaderVersion);
        if (UsesLoaderVersionText) return !string.IsNullOrWhiteSpace(LoaderVersionText);
        return true;
    }

    /// <summary>主页的“一键安装最新版”：不用选任何东西，装最新正式版原版。成功返回 true。</summary>
    public async Task<bool> InstallLatestReleaseAsync()
    {
        if (_main.Busy.IsBusy) return false;
        if (_all.Count == 0) await LoadManifestAsync();
        var latest = _all.FirstOrDefault(v => v.Type == "release");
        if (latest is null)
        {
            await _main.Dialog.AlertAsync("没能获取版本列表", "请检查网络后再试一次。");
            return false;
        }
        ShowRelease = true;
        SelectedLoader = "无";
        SelectedVersion = Versions.FirstOrDefault(v => v.Id == latest.Id) ?? latest;
        var before = _main.Instances.Count;
        await InstallAsync();
        return _main.Instances.Count > before;
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        var version = SelectedVersion;
        if (version is null || _main.Busy.IsBusy) return;
        var services = _main.Services;
        var s = services.Settings.Current;
        var loader = SelectedLoader;
        var loaderVersion = SelectedLoader is "Fabric" or "Quilt"
            ? SelectedLoaderVersion ?? ""
            : SelectedLoader is "NeoForge" or "Forge" ? LoaderVersionText.Trim() : "";
        var name = string.IsNullOrWhiteSpace(InstanceName) ? DefaultName() : InstanceName.Trim();

        var instance = await services.Instances.CreateAsync(name, version.Id, loader, loaderVersion);
        try
        {
            await _main.Busy.RunAsync($"安装 {name}", async (progress, ct) =>
            {
                if (loader == "无")
                {
                    await services.Installs.InstallVanillaAsync(instance, version,
                        services.ManifestPolicy(), s.MaxDownloadThreads, s.SpeedLimitBytesPerSecond,
                        progress, ct);
                }
                else if (loader is "Fabric" or "Quilt")
                {
                    await services.Installs.InstallLoaderAsync(instance, loader, loaderVersion,
                        services.ManifestPolicy(), MirrorUrls.DefaultMirrorBase,
                        s.MaxDownloadThreads, s.SpeedLimitBytesPerSecond, progress, ct);
                }
                else
                {
                    var java = await services.Java.EnsureAsync(JavaProvisioner.MajorForGameVersion(instance.GameVersion), null,
                        new Progress<string>(t => progress.Report(new InstallProgressEvent("Java", 0, t))), ct);
                    var url = loader == "NeoForge"
                        ? $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{loaderVersion}/neoforge-{loaderVersion}-installer.jar"
                        : $"https://maven.minecraftforge.net/net/minecraftforge/forge/{instance.GameVersion}-{loaderVersion}/forge-{instance.GameVersion}-{loaderVersion}-installer.jar";
                    await services.Installs.InstallForgeAsync(instance, url, java.Path, _ => { },
                        services.ManifestPolicy(), s.MaxDownloadThreads, s.SpeedLimitBytesPerSecond,
                        progress, ct);
                }
            });
            await services.Instances.MarkInstallStateAsync(instance, true, null);

            // Fabric：多数模组依赖 Fabric API，询问自动安装
            if (loader == "Fabric")
            {
                var yes = await _main.Dialog.ConfirmAsync("安装 Fabric API",
                    "多数 Fabric 模组需要 Fabric API，是否自动安装到该实例？");
                if (yes)
                {
                    var api = new CommunityProject
                    {
                        Id = "fabric-api",
                        Title = "Fabric API",
                        Source = ProjectSource.Modrinth,
                        Kind = ProjectKind.Mod,
                    };
                    await _main.Busy.RunAsync("安装 Fabric API", (progress, ct) =>
                        services.Community.InstallModrinthAsync(api, instance, s.ModFileNaming,
                            s.MaxDownloadThreads, progress, ct));
                }
            }

            await _main.RefreshInstancesAsync(instance.Id);
            StatusText = $"「{name}」安装完成，可在启动页启动。";
            _main.CurrentPageIndex = MainWindowViewModel.PageLibrary;
        }
        catch (OperationCanceledException)
        {
            await services.Instances.MarkInstallStateAsync(instance, false, "已取消");
            StatusText = "安装已取消。";
        }
        catch (Exception ex)
        {
            await services.Instances.MarkInstallStateAsync(instance, false, ex.Message);
            AppLog.Error("安装失败", ex);
            StatusText = "安装失败：" + ex.Message;
            await _main.Dialog.AlertAsync("安装失败", ex.Message);
        }
    }
}

// ---------------- 社区资源浏览（Mod/整合包/资源包/光影包/数据包 共用） ----------------

public sealed record CategoryOption(string Label, string Value);

public sealed class VersionRow
{
    public ModrinthVersion Version { get; }
    public bool IsRecommended { get; }
    /// <summary>与当前实例的游戏版本（Mod 还要加载器）兼容；整合包恒为 true（它自己创建实例）。</summary>
    public bool IsCompatible { get; }

    public bool IsRelease => Version.VersionType == "release";
    public string TypeLabel => Version.VersionType switch
    {
        "release" => "正式版",
        "beta" => "测试版",
        "alpha" => "早期版",
        var other => other,
    };
    public string GameVersionsText => string.Join(", ", Version.GameVersions.Take(6))
        + (Version.GameVersions.Count > 6 ? "…" : "");
    public string LoadersText => Version.Loaders.Count == 0
        ? "任意" : string.Join(", ", Version.Loaders.Select(l => char.ToUpperInvariant(l[0]) + l[1..]));
    public string DateText => DateTimeOffset.TryParse(Version.DatePublished, out var d)
        ? d.LocalDateTime.ToString("yyyy-MM-dd") : "";
    public string SizeText
    {
        get
        {
            var size = ModrinthClient.PickPrimaryFile(Version)?.Size ?? 0;
            return size <= 0 ? "" : size >= 1 << 20 ? $"{size / 1048576.0:F1} MB" : $"{size / 1024.0:F0} KB";
        }
    }

    public VersionRow(ModrinthVersion version, bool isRecommended, bool isCompatible)
    {
        Version = version;
        IsRecommended = isRecommended;
        IsCompatible = isCompatible;
    }
}

public sealed partial class CommunityBrowserViewModel : ObservableObject
{
    private const int PageSize = 30;

    private readonly MainWindowViewModel _main;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _detailCts;
    private int _nextOffset;
    private bool _firstSearchStarted;
    private List<ModrinthVersion> _lastVersions = new();

    public MainWindowViewModel Main => _main;
    public ProjectKind Kind { get; }
    public string KindName { get; }
    public bool IsModpackKind => Kind == ProjectKind.Modpack;
    public string InstallButtonText => IsModpackKind ? "下载整合包" : "下载并安装";
    public bool NeedsTargetInstance => !IsModpackKind;
    private DateTimeOffset _lastSearchAt = DateTimeOffset.MinValue;

    /// <summary>排序小标签：0 热门 / 1 最新 / 2 最近更新（其余排序方式只在“更多筛选”里）。</summary>
    public int SortChip => SearchSort switch { "下载量" => 0, "最新发布" => 1, "最近更新" => 2, _ => -1 };
    partial void OnSearchSortChanged(string value) => OnPropertyChanged(nameof(SortChip));

    [RelayCommand]
    private async Task SetSortAsync(string sort)
    {
        SearchSort = sort;
        await SearchAsync();
    }

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _searchSource = "全部";
    [ObservableProperty] private string _searchGameVersion = "";
    [ObservableProperty] private CategoryOption _searchCategory;
    [ObservableProperty] private string _searchSort = "下载量";
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private CommunityProject? _detailProject;
    [ObservableProperty] private bool _detailLoading;
    [ObservableProperty] private string _detailNote = "";
    [ObservableProperty] private bool _hasCompatibleVersion;
    [ObservableProperty] private VersionRow? _selectedVersionRow;

    public ObservableCollection<CommunityProject> Results { get; } = new();
    public ObservableCollection<VersionRow> DetailVersions { get; } = new();

    public string[] Sources { get; } = { "全部", "Modrinth", "CurseForge" };
    public string[] Sorts { get; } = { "下载量", "相关度", "最近更新", "最新发布" };
    public CategoryOption[] Categories { get; }

    public CommunityBrowserViewModel(MainWindowViewModel main, ProjectKind kind, string kindName)
    {
        _main = main;
        Kind = kind;
        KindName = kindName;
        Categories = CategoriesFor(kind);
        _searchCategory = Categories[0];
    }

    // value 是 Modrinth categories 里的 slug
    private static CategoryOption[] CategoriesFor(ProjectKind kind)
    {
        var all = new CategoryOption("全部分类", "");
        return kind switch
        {
            ProjectKind.Mod => new[]
            {
                all, new("优化", "optimization"), new("冒险", "adventure"), new("世界生成", "worldgen"),
                new("科技", "technology"), new("魔法", "magic"), new("存储", "storage"),
                new("装饰", "decoration"), new("实用工具", "utility"), new("前置库", "library"),
                new("其他", "misc"),
            },
            ProjectKind.Modpack => new[]
            {
                all, new("轻量", "lightweight"), new("优化", "optimization"), new("冒险", "adventure"),
                new("科技", "technology"), new("魔法", "magic"), new("大杂烩", "kitchen-sink"),
                new("任务", "quests"), new("战斗", "combat"), new("多人联机", "multiplayer"),
            },
            ProjectKind.ResourcePack => new[]
            {
                all, new("类原版", "vanilla-like"), new("写实", "realistic"), new("简约", "simplistic"),
                new("主题", "themed"), new("战斗", "combat"), new("装饰", "decoration"),
            },
            ProjectKind.Shader => new[]
            {
                all, new("类原版", "vanilla-like"), new("写实", "realistic"), new("半写实", "semi-realistic"),
                new("幻想风", "fantasy"), new("卡通", "cartoon"),
            },
            _ => new[]
            {
                all, new("冒险", "adventure"), new("机制", "game-mechanics"), new("生物", "mobs"),
                new("世界生成", "worldgen"), new("实用工具", "utility"), new("魔法", "magic"),
            },
        };
    }

    public bool InDetail => DetailProject is not null;
    public bool HasSelectedInstance => _main.SelectedInstance is not null;
    public bool CanUseInstanceVersion => !IsModpackKind && !string.IsNullOrEmpty(_main.SelectedInstance?.GameVersion);
    public string InstanceVersionLabel => $"使用当前实例（{_main.SelectedInstance?.GameVersion}）";
    public bool IsCurseForgeProject => DetailProject?.Source == ProjectSource.CurseForge;

    /// <summary>详情页安装区的说明：兼容性、目标实例、无法安装的原因都写清楚。</summary>
    public string InstallHint
    {
        get
        {
            if (DetailProject is null) return "";
            if (IsCurseForgeProject) return "CurseForge 来源目前只支持搜索与浏览，暂不支持安装其文件。";
            if (DetailLoading) return "正在读取文件列表…";
            if (IsModpackKind)
                return SelectedVersionRow is null
                    ? "该整合包没有可安装的版本。"
                    : "将创建一个全新的游戏版本，不会改动已有版本。";
            if (!HasSelectedInstance) return "请先在「启动」页选择一个实例，再安装。";
            var inst = _main.SelectedInstance!;
            var target = Kind == ProjectKind.Mod
                ? $"{inst.GameVersion} / {(inst.Loader is "无" or "" ? "原版" : inst.Loader)}"
                : inst.GameVersion;
            if (!HasCompatibleVersion)
                return $"该项目没有兼容当前实例（{target}）的文件，已禁止安装。";
            if (SelectedVersionRow is { IsCompatible: false })
                return $"所选文件与当前实例（{target}）不兼容，请选择带「兼容」标记的版本。";
            return $"将安装到「{inst.Name}」（{target}）。";
        }
    }

    public void SelectedInstanceChanged()
    {
        OnPropertyChanged(nameof(HasSelectedInstance));
        OnPropertyChanged(nameof(CanUseInstanceVersion));
        OnPropertyChanged(nameof(InstanceVersionLabel));
        OnPropertyChanged(nameof(InstallHint));
        InstallCommand.NotifyCanExecuteChanged();
        // 详情页打开时换了实例：兼容性要重新算
        if (DetailProject is not null && !IsCurseForgeProject && !DetailLoading)
            RebuildRows(_lastVersions);
    }

    partial void OnDetailProjectChanged(CommunityProject? value)
    {
        OnPropertyChanged(nameof(InDetail));
        OnPropertyChanged(nameof(IsCurseForgeProject));
        OnPropertyChanged(nameof(InstallHint));
    }

    partial void OnHasCompatibleVersionChanged(bool value) => OnPropertyChanged(nameof(InstallHint));
    partial void OnDetailLoadingChanged(bool value) => OnPropertyChanged(nameof(InstallHint));

    partial void OnSelectedVersionRowChanged(VersionRow? value)
    {
        OnPropertyChanged(nameof(InstallHint));
        InstallCommand.NotifyCanExecuteChanged();
    }

    private static string? EmptyToNull(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>切到该分类时自动搜一次热门，不用先点搜索才有内容。</summary>
    public void EnsureFirstSearch()
    {
        // 已经搜过的，隔 10 分钟再回来时静默刷新，保证“最新”真的是最新（正在看详情或搜索时不打扰）
        if (_firstSearchStarted)
        {
            if (!InDetail && !IsSearching && DateTimeOffset.UtcNow - _lastSearchAt > TimeSpan.FromMinutes(10))
                _ = SearchAsync();
            return;
        }
        _firstSearchStarted = true;
        _ = SearchAsync();
    }

    [RelayCommand]
    private async Task UseInstanceVersionAsync()
    {
        SearchGameVersion = _main.SelectedInstance?.GameVersion ?? "";
        await SearchAsync();
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        _firstSearchStarted = true;
        DetailProject = null;
        await RunSearchAsync(reset: true);
    }

    [RelayCommand]
    private async Task LoadMoreAsync() => await RunSearchAsync(reset: false);

    private async Task RunSearchAsync(bool reset)
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        IsSearching = true;
        StatusText = "";
        if (reset)
        {
            Results.Clear();
            _nextOffset = 0;
            HasMore = false;
        }
        try
        {
            var s = _main.Services.Settings.Current;
            // 只在用户明确选了 CurseForge 却没配 Key 时提示；默认“全部”下静默只搜 Modrinth，不打扰
            var cfMissing = SearchSource == "CurseForge" && string.IsNullOrWhiteSpace(s.CurseForgeApiKey);
            var list = await _main.Services.Community.SearchAsync(SearchSource, Kind,
                EmptyToNull(SearchText), EmptyToNull(SearchGameVersion),
                EmptyToNull(SearchCategory.Value), SearchSort, PageSize, _nextOffset, cts.Token);
            if (cts.IsCancellationRequested) return;
            _lastSearchAt = DateTimeOffset.UtcNow;

            var known = Results.Select(p => (p.Source, p.Id)).ToHashSet();
            foreach (var p in list)
                if (known.Add((p.Source, p.Id))) Results.Add(p);
            _nextOffset += PageSize;
            HasMore = list.Count >= PageSize;
            // 前几项最可能被点开：先在后台把文件列表取回来，点进去时直接就有
            if (reset)
                foreach (var p in list.Take(PrefetchTop)) Prefetch(p);
            if (Results.Count == 0) StatusText = "没有找到结果，换个关键词或放宽版本/分类试试。";
            if (cfMissing)
                StatusText += (StatusText.Length > 0 ? "\n" : "")
                              + "提示：未配置 CurseForge API Key，已只搜索 Modrinth（可在设置→其他填写你自己的 Key）。";
        }
        catch (OperationCanceledException) { /* 被新的搜索取代 */ }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) StatusText = "搜索失败：" + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts)) IsSearching = false;
        }
    }

    [RelayCommand]
    private async Task ResetAsync()
    {
        SearchText = "";
        SearchGameVersion = "";
        SearchCategory = Categories[0];
        SearchSort = "下载量";
        SearchSource = "全部";
        await SearchAsync();
    }

    // ---------------- 详情 ----------------

    private const int PrefetchTop = 5;

    /// <summary>鼠标移到某个项目上（或搜索结果刚出来）时提前取它的文件列表；重复调用不会重复请求。</summary>
    public void Prefetch(CommunityProject project)
    {
        if (project.Source == ProjectSource.Modrinth)
            _main.Services.Community.PrefetchModrinthVersions(project.Id);
    }

    // 允许并发：加载文件列表期间，列表里其它项目的“查看”按钮不能变灰；连点别的项目时由 _detailCts 取消上一个。
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenDetailAsync(CommunityProject project)
    {
        _detailCts?.Cancel();
        var cts = _detailCts = new CancellationTokenSource();
        DetailProject = project;
        StatusText = "";
        DetailNote = "";
        DetailVersions.Clear();
        SelectedVersionRow = null;
        LoaderFilter = 0; // 换项目时回到“全部”，免得上一个项目的筛选把新项目的列表藏起来
        HasCompatibleVersion = false;
        _lastVersions = new();
        InstallCommand.NotifyCanExecuteChanged();

        if (project.Source == ProjectSource.CurseForge)
        {
            DetailNote = "CurseForge 的文件列表需要单独的接口，目前仅支持 Modrinth 来源的安装；"
                         + "可以搜索同名的 Modrinth 项目。";
            return;
        }

        DetailLoading = true;
        try
        {
            _lastVersions = await _main.Services.Community.GetModrinthVersionsAsync(project.Id, cts.Token);
            if (cts.IsCancellationRequested) return;
            RebuildRows(_lastVersions);
            if (_lastVersions.Count == 0) DetailNote = "这个项目还没有发布任何文件。";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) DetailNote = "版本列表加载失败：" + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_detailCts, cts)) DetailLoading = false;
            InstallCommand.NotifyCanExecuteChanged();
        }
    }

    // ---------------- 加载器筛选（文件列表右上角） ----------------

    private static readonly string[] LoaderNames = { "全部", "Fabric", "NeoForge", "Forge" };
    private static readonly string?[] LoaderSlugs = { null, "fabric", "neoforge", "forge" };

    /// <summary>0 全部 / 1 Fabric / 2 NeoForge / 3 Forge。</summary>
    [ObservableProperty] private int _loaderFilter;

    /// <summary>整合包和 Mod 才有加载器之分；资源包、光影、数据包不显示这排按钮。</summary>
    public bool ShowLoaderFilter => IsModpackKind || Kind == ProjectKind.Mod;

    [RelayCommand]
    private void SetLoaderFilter(string index) => LoaderFilter = int.Parse(index);

    partial void OnLoaderFilterChanged(int value)
    {
        if (DetailProject is not null && !IsCurseForgeProject && !DetailLoading)
            RebuildRows(_lastVersions);
    }

    private void RebuildRows(List<ModrinthVersion> allVersions)
    {
        var slug = LoaderSlugs[Math.Clamp(LoaderFilter, 0, LoaderSlugs.Length - 1)];
        var versions = slug is null || !ShowLoaderFilter
            ? allVersions
            : allVersions.Where(v => v.Loaders.Contains(slug, StringComparer.OrdinalIgnoreCase)).ToList();
        if (allVersions.Count > 0)
            DetailNote = versions.Count == 0 ? $"这个项目没有使用 {LoaderNames[LoaderFilter]} 的文件，换一个加载器试试。" : "";

        var instance = _main.SelectedInstance;
        string? gv = null, loader = null;
        if (!IsModpackKind)
        {
            gv = instance?.GameVersion;
            loader = ModrinthClient.ResolveLoaderFilter(Kind, instance?.Loader);
        }
        var ordered = versions.OrderByDescending(v =>
            DateTimeOffset.TryParse(v.DatePublished, out var d) ? d : DateTimeOffset.MinValue).ToList();
        // 整合包不依赖实例：默认最新正式版；其余按实例过滤出最新兼容的正式版
        var best = IsModpackKind
            ? ordered.FirstOrDefault(v => v.VersionType == "release") ?? ordered.FirstOrDefault()
            : ModrinthClient.PickBestVersion(versions, gv, loader);

        var keep = SelectedVersionRow?.Version.Id;
        DetailVersions.Clear();
        // 兼容的排前面（各自按发布时间倒序），不兼容的沉底置灰
        var rows = ordered.Select(v => new VersionRow(v, ReferenceEquals(v, best),
                IsModpackKind || ModrinthClient.IsCompatible(v, gv, loader)))
            .OrderByDescending(r => r.IsCompatible);
        foreach (var r in rows) DetailVersions.Add(r);

        HasCompatibleVersion = best is not null;
        SelectedVersionRow = DetailVersions.FirstOrDefault(r => r.Version.Id == keep && r.IsCompatible)
                             ?? DetailVersions.FirstOrDefault(r => r.IsRecommended);
        OnPropertyChanged(nameof(InstallHint));
    }

    [RelayCommand]
    private void BackToResults() => DetailProject = null;

    [RelayCommand]
    private void OpenOnWebsite()
    {
        var p = DetailProject;
        if (p is null || p.Source != ProjectSource.Modrinth) return;
        var type = Kind switch
        {
            ProjectKind.Modpack => "modpack",
            ProjectKind.ResourcePack => "resourcepack",
            ProjectKind.Shader => "shader",
            ProjectKind.Datapack => "datapack",
            _ => "mod",
        };
        ProcessUtil.OpenUrl($"https://modrinth.com/{type}/{Uri.EscapeDataString(string.IsNullOrEmpty(p.Slug) ? p.Id : p.Slug)}");
    }

    // ---------------- 安装 ----------------

    private bool CanInstall()
    {
        if (DetailProject is null || IsCurseForgeProject || DetailLoading || SelectedVersionRow is null)
            return false;
        return IsModpackKind || (HasSelectedInstance && SelectedVersionRow.IsCompatible);
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (_main.Busy.IsBusy) return;
        var project = DetailProject;
        var row = SelectedVersionRow;
        if (project is null || row is null) return;
        if (IsModpackKind) await InstallModpackAsync(project, row.Version, closeDetail: true);
        else if (_main.SelectedInstance is { } inst) await InstallResourceAsync(project, inst, row.Version);
    }

    private async Task InstallModpackAsync(CommunityProject project, ModrinthVersion version, bool closeDetail)
    {
        var services = _main.Services;
        var s = services.Settings.Current;
        GameInstance? created = null;
        try
        {
            await _main.Busy.RunAsync($"安装整合包 {project.Title}", async (progress, ct) =>
            {
                created = await services.Modpacks.InstallModpackVersionAsync(version,
                    async (gv, token) => (await services.Java.EnsureAsync(JavaProvisioner.MajorForGameVersion(gv), null,
                        new Progress<string>(t => progress.Report(new InstallProgressEvent("Java", 0, t))), token)).Path,
                    services.ManifestPolicy(), s.MaxDownloadThreads, progress, _ => { }, ct);
            });
            if (created is null) return;
            await _main.RefreshInstancesAsync(created.Id);
            StatusText = $"整合包「{project.Title}」安装完成。";
            if (closeDetail) DetailProject = null;
            _main.CurrentPageIndex = MainWindowViewModel.PageLibrary;
        }
        catch (OperationCanceledException)
        {
            StatusText = "整合包安装已取消，未完成的版本不会出现在启动列表。";
        }
        catch (Exception ex)
        {
            AppLog.Error("整合包安装失败", ex);
            StatusText = "整合包安装失败：" + ex.Message;
            await _main.Dialog.AlertAsync("整合包安装失败", ex.Message);
        }
    }

    private async Task InstallResourceAsync(CommunityProject project, GameInstance instance, ModrinthVersion? version)
    {
        var services = _main.Services;
        var s = services.Settings.Current;
        try
        {
            ResourceInstallResult? result = null;
            await _main.Busy.RunAsync($"安装 {project.Title}", async (progress, ct) =>
                result = await services.Community.InstallModrinthAsync(project, instance,
                    s.ModFileNaming, s.MaxDownloadThreads, progress, ct, version));
            if (result is null) return;

            var installedCount = result.InstalledFiles.Count;
            if (result.MissingDependencies.Count > 0 || result.DependencyCycles.Count > 0)
            {
                var missing = await services.Community.ResolveTitlesAsync(result.MissingDependencies, CancellationToken.None);
                var text = "";
                if (missing.Count > 0)
                    text += "以下必需依赖未能安装，模组可能无法运行：\n  " + string.Join("\n  ", missing) + "\n\n";
                if (result.DependencyCycles.Count > 0)
                    text += "检测到依赖循环：\n  " + string.Join("\n  ",
                        result.DependencyCycles.Select(c => $"{c.From} → {c.To}"));
                await _main.Dialog.AlertAsync("依赖警告", text);
            }
            if (result.OptionalDependencies.Count > 0)
                installedCount += await OfferOptionalDependenciesAsync(result.OptionalDependencies, project.Kind, instance);

            StatusText = $"已安装 {installedCount} 个文件到「{instance.Name}」。";
        }
        catch (OperationCanceledException)
        {
            StatusText = "安装已取消。";
        }
        catch (Exception ex)
        {
            AppLog.Error("安装失败", ex);
            StatusText = "安装失败：" + ex.Message;
            await _main.Dialog.AlertAsync("安装失败", ex.Message);
        }
    }

    /// <summary>可选依赖永不自动安装：列出名称并询问；同意后逐个装，找不到兼容文件的单独报告。</summary>
    private async Task<int> OfferOptionalDependenciesAsync(IReadOnlyList<string> ids, ProjectKind kind,
        GameInstance instance)
    {
        var services = _main.Services;
        var s = services.Settings.Current;
        var titles = await services.Community.ResolveTitlesAsync(ids, CancellationToken.None);
        var yes = await _main.Dialog.ConfirmAsync("可选依赖",
            "该项目有以下可选依赖，是否一并安装？\n  " + string.Join("\n  ", titles));
        if (!yes) return 0;

        var installed = 0;
        var failed = new List<string>();
        try
        {
            await _main.Busy.RunAsync("安装可选依赖", async (progress, ct) =>
            {
                foreach (var id in ids)
                {
                    try
                    {
                        var dep = new CommunityProject { Id = id, Title = id, Source = ProjectSource.Modrinth, Kind = kind };
                        var r = await services.Community.InstallModrinthAsync(dep, instance,
                            s.ModFileNaming, s.MaxDownloadThreads, progress, ct);
                        installed += r.InstalledFiles.Count;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        failed.Add($"{id}：{ex.Message}");
                    }
                }
            });
        }
        catch (OperationCanceledException)
        {
            return installed;
        }
        if (failed.Count > 0)
            await _main.Dialog.AlertAsync("部分可选依赖未安装", string.Join("\n", failed));
        return installed;
    }

    [RelayCommand]
    private async Task ImportMrpackAsync()
    {
        if (_main.Busy.IsBusy) return;
        var options = new FilePickerOpenOptions
        {
            Title = "选择 .mrpack 整合包",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Modrinth 整合包") { Patterns = new[] { "*.mrpack" } } },
        };
        var files = await _main.Window.StorageProvider.OpenFilePickerAsync(options);
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (string.IsNullOrEmpty(path)) return;

        var services = _main.Services;
        var s = services.Settings.Current;
        try
        {
            await _main.Busy.RunAsync("导入整合包", async (progress, ct) =>
            {
                var instance = await services.Modpacks.InstallMrpackAsync(path,
                    async (gv, token) => (await services.Java.EnsureAsync(JavaProvisioner.MajorForGameVersion(gv), null,
                        new Progress<string>(t => progress.Report(new InstallProgressEvent("Java", 0, t))), token)).Path,
                    services.ManifestPolicy(), s.MaxDownloadThreads, progress, _ => { }, ct);
                await _main.RefreshInstancesAsync(instance.Id);
            });
            StatusText = "整合包导入完成，可在启动页启动。";
            _main.CurrentPageIndex = MainWindowViewModel.PageLibrary;
        }
        catch (OperationCanceledException)
        {
            StatusText = "导入已取消。";
        }
        catch (Exception ex)
        {
            AppLog.Error("导入失败", ex);
            StatusText = "导入失败：" + ex.Message;
            await _main.Dialog.AlertAsync("导入失败", ex.Message);
        }
    }
}
