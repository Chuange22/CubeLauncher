using System.Collections.ObjectModel;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CubeLauncher.App.Services;
using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.ViewModels;

/// <summary>设置页。所有修改即时写回 LauncherSettings 并 SaveAsync。</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;
    private bool _loading;

    public MainWindowViewModel Main => _main;

    // 子导航：0 启动 / 1 个性化 / 2 其他 / 3 日志
    [ObservableProperty] private int _sectionIndex;
    public string[] SectionNames { get; } = { "启动", "个性化", "其他", "日志" };

    [RelayCommand]
    private void SelectSection(string index) => SectionIndex = int.Parse(index);

    public bool SectionLaunch => SectionIndex == 0;
    public bool SectionPersonalize => SectionIndex == 1;
    public bool SectionOther => SectionIndex == 2;
    public bool SectionLog => SectionIndex == 3;

    partial void OnSectionIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SectionLaunch));
        OnPropertyChanged(nameof(SectionPersonalize));
        OnPropertyChanged(nameof(SectionOther));
        OnPropertyChanged(nameof(SectionLog));
        RefreshStorage();
    }

    // ---- 下载路径 / 日志路径（在「其他」页）与日志查看（「日志」页）----
    [ObservableProperty] private string _gameRootText = "";
    [ObservableProperty] private bool _gameRootCustom;
    [ObservableProperty] private string _gameRootHint = "";
    [ObservableProperty] private string _logsDirText = "";
    [ObservableProperty] private bool _logsDirCustom;
    [ObservableProperty] private string _storageNotice = "";
    [ObservableProperty] private string _logNotice = "";
    [ObservableProperty] private string _logText = "";

    public string LogFileText => AppLog.FilePath ?? "";

    private void RefreshStorage()
    {
        var paths = _main.Services.Paths;
        GameRootText = paths.SavedGameRoot;
        GameRootCustom = !string.Equals(paths.SavedGameRoot, paths.DataRoot, StringComparison.OrdinalIgnoreCase);
        GameRootHint = paths.GameRootUnavailable is { } gone
            ? $"上次设置的位置现在用不了（{gone}），这次先用默认位置。把那个盘接回来后重新打开启动器即可。"
            : paths.GameRootChangePending
                ? "已保存，重新打开启动器后生效。"
                : "";

        // 目录列表：标注哪一份正在用、哪一份里有现成的游戏版本
        GameRoots.Clear();
        foreach (var root in paths.SavedGameRoots)
        {
            var isDefault = string.Equals(root, paths.DataRoot, StringComparison.OrdinalIgnoreCase);
            var isActive = string.Equals(root, paths.SavedGameRoot, StringComparison.OrdinalIgnoreCase);
            var versions = LauncherPaths.CountMinecraftVersions(root);
            var bits = new List<string>();
            if (isActive) bits.Add(paths.GameRootChangePending ? "当前（待重启生效）" : "当前在用");
            if (isDefault) bits.Add("默认位置");
            if (versions > 0) bits.Add($"含 {versions} 个游戏版本");

            GameRoots.Add(new GameRootEntry
            {
                Path = root,
                Name = isDefault ? "默认位置" : Path.GetFileName(root.TrimEnd('\\', '/')),
                Detail = string.Join(" · ", bits),
                IsActive = isActive,
                CanRemove = !isDefault,
            });
        }
        OnPropertyChanged(nameof(HasMultipleGameRoots));

        LogsDirText = paths.LogsDir;
        LogsDirCustom = paths.HasCustomLogsDir;
        OnPropertyChanged(nameof(LogFileText));
        if (SectionLog) LogText = AppLog.ReadTail();
    }

    // ---- 启动 ----
    [ObservableProperty] private int _isolationIndex; // 0 隔离全部 / 1 仅隔离存档 / 2 共享
    [ObservableProperty] private string _gameWindowTitle = "";
    [ObservableProperty] private string _customVersionInfo = "";
    [ObservableProperty] private int _visibilityIndex; // 0 保持 / 1 最小化 / 2 关闭到托盘
    [ObservableProperty] private int _priorityIndex;   // 0 Normal / 1 AboveNormal / 2 High
    [ObservableProperty] private decimal? _windowWidth = 1280m;
    [ObservableProperty] private decimal? _windowHeight = 720m;
    [ObservableProperty] private bool _memoryAuto = true;
    [ObservableProperty] private double _memoryMb = 4096;
    [ObservableProperty] private string _memoryInfoText = "";
    [ObservableProperty] private bool _releaseRamBeforeLaunch;

    public bool IsSharedIsolation => IsolationIndex == 2;
    public bool IsCustomMemory => !MemoryAuto;

    // ---- 个性化 ----
    [ObservableProperty] private double _uiOpacity = 1.0;
    [ObservableProperty] private string _theme = "跟随系统";
    [ObservableProperty] private string _backgroundImagePath = "";
    [ObservableProperty] private int _homePageIndex; // 0 空白 / 1 内置预设 / 2 本地文件

    public string[] Themes { get; } = { "深色", "浅色", "跟随系统" };
    public string[] HomePages { get; } = { "空白", "内置预设", "本地文件" };

    // ---- 其他 ----
    [ObservableProperty] private int _manifestSourceIndex; // 0 官方 / 1 镜像 / 2 官方失败再镜像
    [ObservableProperty] private int _fileSourceIndex;
    [ObservableProperty] private bool _dohEnabled = true;
    [ObservableProperty] private decimal? _maxThreads = 32m;
    [ObservableProperty] private decimal? _speedLimitKb = 0m;
    [ObservableProperty] private string _communitySource = "全部";
    [ObservableProperty] private string _curseForgeApiKey = "";
    [ObservableProperty] private int _modFileNamingIndex; // 0 原名 / 1 译名前缀
    [ObservableProperty] private bool _gameUpdateNotice = true;
    [ObservableProperty] private bool _forceChinese;
    [ObservableProperty] private bool _telemetryEnabled;

    public string[] CommunitySources { get; } = { "全部", "Modrinth", "CurseForge" };

    private static readonly string[] SourceNames = { LauncherSettings.AutoSource, "官方", "镜像", "官方失败再镜像" };
    private static readonly string[] ModFileNamings = { "原名", "译名前缀" };
    private static readonly string[] IsolationNames = { "隔离全部", "仅隔离存档", "共享" };
    private static readonly string[] VisibilityNames = { "保持", "最小化", "关闭到托盘" };
    private static readonly string[] PriorityNames = { "Normal", "AboveNormal", "High" };

    public string[] IsolationItems => IsolationNames;
    public string[] VisibilityItems => VisibilityNames;
    public string[] PriorityItems => PriorityNames;
    public string[] SourceItems => SourceNames;
    public string[] ModFileNamingItems => ModFileNamings;

    public SettingsViewModel(MainWindowViewModel main) => _main = main;

    // ---------------- 读入 / 保存 ----------------

    public void ReloadFromSettings()
    {
        var s = _main.Services.Settings.Current;
        _loading = true;
        IsolationIndex = (int)s.Isolation;
        GameWindowTitle = s.GameWindowTitle ?? "";
        CustomVersionInfo = s.CustomVersionInfo ?? "";
        VisibilityIndex = (int)s.LauncherVisibility;
        PriorityIndex = (int)s.ProcessPriority;
        WindowWidth = s.WindowWidth;
        WindowHeight = s.WindowHeight;
        MemoryAuto = s.MemoryAuto;
        MemoryMb = s.MemoryMb;
        ReleaseRamBeforeLaunch = s.ReleaseRamBeforeLaunch;
        UiOpacity = s.UiOpacity;
        Theme = s.Theme;
        BackgroundImagePath = s.BackgroundImagePath ?? "";
        HomePageIndex = s.HomePage switch { "内置预设" => 1, "本地文件" => 2, _ => 0 };
        ManifestSourceIndex = IndexOf(SourceNames, s.VersionManifestSource, 0);
        FileSourceIndex = IndexOf(SourceNames, s.FileDownloadSource, 0);
        DohEnabled = s.DohEnabled;
        MaxThreads = s.MaxDownloadThreads;
        SpeedLimitKb = s.SpeedLimitBytesPerSecond / 1024m;
        CommunitySource = s.CommunitySource;
        CurseForgeApiKey = s.CurseForgeApiKey;
        ModFileNamingIndex = IndexOf(ModFileNamings, s.ModFileNaming, 0);
        GameUpdateNotice = s.GameUpdateNotice;
        ForceChinese = s.ForceChinese;
        TelemetryEnabled = s.TelemetryEnabled;
        _loading = false;
        UpdateMemoryInfo();
        RefreshStorage();
    }

    private void Save()
    {
        if (_loading) return;
        var s = _main.Services.Settings.Current;
        s.Isolation = (VersionIsolation)Math.Clamp(IsolationIndex, 0, 2);
        s.GameWindowTitle = Empty(GameWindowTitle);
        s.CustomVersionInfo = Empty(CustomVersionInfo);
        s.LauncherVisibility = (LauncherVisibility)Math.Clamp(VisibilityIndex, 0, 2);
        s.ProcessPriority = (GameProcessPriority)Math.Clamp(PriorityIndex, 0, 2);
        s.WindowWidth = (int)(WindowWidth ?? 1280m);
        s.WindowHeight = (int)(WindowHeight ?? 720m);
        s.MemoryAuto = MemoryAuto;
        s.MemoryMb = (int)MemoryMb;
        s.ReleaseRamBeforeLaunch = ReleaseRamBeforeLaunch;
        s.UiOpacity = Math.Clamp(UiOpacity, 0.5, 1.0);
        s.Theme = Theme;
        s.BackgroundImagePath = Empty(BackgroundImagePath);
        s.HomePage = HomePageIndex switch { 1 => "内置预设", 2 => "本地文件", _ => "空白" };
        s.VersionManifestSource = SourceNames[Math.Clamp(ManifestSourceIndex, 0, SourceNames.Length - 1)];
        s.FileDownloadSource = SourceNames[Math.Clamp(FileSourceIndex, 0, SourceNames.Length - 1)];
        s.DohEnabled = DohEnabled;
        s.MaxDownloadThreads = (int)(MaxThreads ?? 8m);
        s.SpeedLimitBytesPerSecond = (long)((SpeedLimitKb ?? 0m) * 1024m);
        s.CommunitySource = CommunitySource;
        s.CurseForgeApiKey = CurseForgeApiKey.Trim();
        s.ModFileNaming = ModFileNamings[Math.Clamp(ModFileNamingIndex, 0, 1)];
        s.GameUpdateNotice = GameUpdateNotice;
        s.ForceChinese = ForceChinese;
        s.TelemetryEnabled = TelemetryEnabled;
        _ = _main.Services.Settings.SaveAsync();
    }

    private static string? Empty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static int IndexOf(string[] items, string value, int fallback)
    {
        var i = Array.IndexOf(items, value);
        return i < 0 ? fallback : i;
    }

    partial void OnIsolationIndexChanged(int value) { OnPropertyChanged(nameof(IsSharedIsolation)); Save(); }
    partial void OnGameWindowTitleChanged(string value) => Save();
    partial void OnCustomVersionInfoChanged(string value) => Save();
    partial void OnVisibilityIndexChanged(int value) => Save();
    partial void OnPriorityIndexChanged(int value) => Save();
    partial void OnWindowWidthChanged(decimal? value) => Save();
    partial void OnWindowHeightChanged(decimal? value) => Save();
    partial void OnReleaseRamBeforeLaunchChanged(bool value) => Save();
    partial void OnUiOpacityChanged(double value) => Save();
    partial void OnBackgroundImagePathChanged(string value) => Save();
    partial void OnHomePageIndexChanged(int value) => Save();
    partial void OnManifestSourceIndexChanged(int value) => Save();
    partial void OnFileSourceIndexChanged(int value) => Save();
    partial void OnDohEnabledChanged(bool value)
    {
        // 立即生效：新建的连接就会走（或不再走）DoH，不用重启启动器
        DohResolver.Enabled = value;
        Save();
    }
    partial void OnMaxThreadsChanged(decimal? value) => Save();
    partial void OnSpeedLimitKbChanged(decimal? value) => Save();
    partial void OnCommunitySourceChanged(string value) => Save();
    partial void OnCurseForgeApiKeyChanged(string value) => Save();
    partial void OnModFileNamingIndexChanged(int value) => Save();
    partial void OnGameUpdateNoticeChanged(bool value) => Save();
    partial void OnForceChineseChanged(bool value) => Save();
    partial void OnTelemetryEnabledChanged(bool value) => Save();

    partial void OnMemoryAutoChanged(bool value)
    {
        OnPropertyChanged(nameof(IsCustomMemory));
        UpdateMemoryInfo();
        Save();
    }

    partial void OnMemoryMbChanged(double value)
    {
        UpdateMemoryInfo();
        Save();
    }

    partial void OnThemeChanged(string value)
    {
        App.SetTheme(value);
        Save();
    }

    private void UpdateMemoryInfo()
    {
        long used = 0;
        long alloc;
        try
        {
            var total = ProcessUtil.GetTotalPhysicalMemoryMb();
            var free = ProcessUtil.GetFreePhysicalMemoryMb();
            used = Math.Max(0, total - free);
            alloc = MemoryAuto
                ? MemoryCalculator.Auto(total, free, false).AllocMb
                : Math.Max(MemoryCalculator.MinAllocatableMb, (int)MemoryMb);
        }
        catch
        {
            alloc = MemoryAuto ? 4096 : (int)MemoryMb;
        }
        MemoryInfoText = $"已用 {used} MB / 将分配 {alloc} MB";
    }

    // ---------------- 命令 ----------------

    [RelayCommand]
    private void EditInstanceOverrides()
    {
        if (_main.SelectedInstance is { } instance)
            _main.Dialog.Show(new InstanceOverridesDialogViewModel(_main.Dialog, _main, instance));
    }

    [RelayCommand]
    private async Task ExportSettingsAsync()
    {
        var file = await _main.Window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出设置",
            SuggestedFileName = "cubelauncher-settings.json",
            FileTypeChoices = new[] { new FilePickerFileType("JSON") { Patterns = new[] { "*.json" } } },
        });
        var path = file?.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;
        await File.WriteAllTextAsync(path,
            JsonDefaults.Serialize(_main.Services.Settings.Current));
    }

    [RelayCommand]
    private async Task ImportSettingsAsync()
    {
        var files = await _main.Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "导入设置",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("JSON") { Patterns = new[] { "*.json" } } },
        });
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            File.Copy(path, _main.Services.Paths.SettingsFile, overwrite: true);
            await _main.Services.Settings.LoadAsync();
            ReloadFromSettings();
            App.SetTheme(_main.Services.Settings.Current.Theme);
            await _main.Dialog.AlertAsync("导入完成", "设置已导入并生效。");
        }
        catch (Exception ex)
        {
            await _main.Dialog.AlertAsync("导入失败", ex.Message);
        }
    }

    // ---------------- 存储与日志 ----------------

    /// <summary>游戏目录列表里的一行。</summary>
    public sealed class GameRootEntry
    {
        public required string Path { get; init; }
        public required string Name { get; init; }
        public required string Detail { get; init; }
        public bool IsActive { get; init; }
        public bool CanRemove { get; init; }
    }

    [ObservableProperty] private bool _hasMultipleGameRoots;
    public ObservableCollection<GameRootEntry> GameRoots { get; } = new();

    /// <summary>添加一个游戏目录。</summary>
    [RelayCommand]
    private async Task ChooseGameRootAsync()
    {
        var folders = await _main.Window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择游戏目录（可以选一份现成的 .minecraft 文件夹）",
            AllowMultiple = false,
        });
        var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (string.IsNullOrEmpty(path)) return;

        var paths = _main.Services.Paths;
        string full;
        try
        {
            full = paths.AddSavedGameRoot(path);
        }
        catch (InvalidOperationException ex)
        {
            StorageNotice = ex.Message;
            await _main.Dialog.AlertAsync("这个目录不能用", ex.Message);
            return;
        }

        // 里面已经有现成游戏的话，直接问要不要现在就切过去
        var versions = LauncherPaths.CountMinecraftVersions(full);
        if (versions > 0)
        {
            var use = await _main.Dialog.ConfirmAsync("发现现成的游戏",
                $"这个目录里有 {versions} 个游戏版本，可以直接接管，不用重新下载。\n\n{full}\n\n"
                + "现在就切换到它吗？切换后重启启动器生效，文件不会被复制或移动。");
            RefreshStorage();
            if (use) await ApplyGameRootAsync(full);
            return;
        }

        StorageNotice = "";
        RefreshStorage();
        AppLog.Info($"已添加游戏目录：{full}");
    }

    [RelayCommand]
    private async Task SetActiveGameRootAsync(GameRootEntry entry)
    {
        if (entry.IsActive)
        {
            StorageNotice = "这一份已经在用了。";
            return;
        }
        await ApplyGameRootAsync(entry.Path);
    }

    [RelayCommand]
    private async Task RemoveGameRootAsync(GameRootEntry entry)
    {
        if (!entry.CanRemove) return;
        var ok = await _main.Dialog.ConfirmAsync("从列表移除？",
            $"只会从启动器的列表里移除，不会删除任何游戏文件。\n\n{entry.Path}");
        if (!ok) return;

        try
        {
            _main.Services.Paths.RemoveSavedGameRoot(entry.Path);
            StorageNotice = "";
            RefreshStorage();
        }
        catch (Exception ex)
        {
            StorageNotice = "移除失败：" + ex.Message;
        }
    }

    [RelayCommand]
    private void OpenGameRootOf(GameRootEntry entry) => ProcessUtil.OpenFolder(entry.Path);

    [RelayCommand]
    private async Task ResetGameRootAsync()
    {
        if (!GameRootCustom)
        {
            StorageNotice = "现在用的已经是默认位置。";
            return;
        }
        await ApplyGameRootAsync(null);
    }

    private async Task ApplyGameRootAsync(string? path)
    {
        var paths = _main.Services.Paths;
        var target = path ?? paths.DataRoot;
        if (string.Equals(Path.GetFullPath(target), paths.SavedGameRoot, StringComparison.OrdinalIgnoreCase))
        {
            StorageNotice = "这就是当前设置的位置，没有改动。";
            return;
        }

        var ok = await _main.Dialog.ConfirmAsync("更换游戏下载位置？",
            $"之后下载的游戏、整合包、Mod 和 Java 都会放到：\n{target}\n\n"
            + "· 需要重新打开启动器才会生效。\n"
            + $"· 现有的游戏不会自动搬过去，仍然留在：\n{paths.GameRoot}\n"
            + "  换位置后它们在启动器里会暂时看不到；想继续用，把旧位置的 versions、libraries、assets 等文件夹复制到新位置即可。\n"
            + "· 路径里最好不要有中文、空格或特殊符号，部分旧版本 Mod 在这类路径下会出问题。");
        if (!ok) return;

        try
        {
            paths.SaveGameRoot(path);
            AppLog.Info($"游戏下载位置设置为：{target}（重启后生效）");
            StorageNotice = "";
            RefreshStorage();
        }
        catch (InvalidOperationException ex)
        {
            StorageNotice = ex.Message;
            await _main.Dialog.AlertAsync("没能更换位置", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ChooseLogsDirAsync()
    {
        var folders = await _main.Window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择启动器日志的存放位置",
            AllowMultiple = false,
        });
        var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (!string.IsNullOrEmpty(path)) ApplyLogsDir(path);
    }

    [RelayCommand]
    private void ResetLogsDir()
    {
        if (!LogsDirCustom)
        {
            StorageNotice = "现在用的已经是默认位置。";
            return;
        }
        ApplyLogsDir(null);
    }

    /// <summary>日志位置立即生效：不需要重启，旧位置的日志留在原处。</summary>
    private void ApplyLogsDir(string? path)
    {
        var paths = _main.Services.Paths;
        var old = paths.LogsDir;
        try
        {
            paths.SaveLogsDir(path);
        }
        catch (InvalidOperationException ex)
        {
            StorageNotice = ex.Message;
            return;
        }
        AppLog.Init(paths.LogsDir);
        AppLog.Info($"日志位置已改为：{paths.LogsDir}（之前的日志在 {old}）");
        StorageNotice = $"已改为 {paths.LogsDir}，立即生效。之前的日志仍在：{old}";
        RefreshStorage();
    }

    [RelayCommand]
    private void OpenGameRoot() => ProcessUtil.OpenFolder(_main.Services.Paths.SavedGameRoot);

    [RelayCommand]
    private void OpenLogsFolder() => ProcessUtil.OpenFolder(_main.Services.Paths.LogsDir);

    [RelayCommand]
    private void RefreshLog() => LogText = AppLog.ReadTail();

    [RelayCommand]
    private async Task CopyLogAsync()
    {
        if (_main.Window.Clipboard is not { } cb) return;
        await cb.SetTextAsync(AppLog.ReadTail(1000));
        LogNotice = "日志已复制，可以直接粘贴发给别人。";
    }

    [RelayCommand]
    private async Task ClearLogsAsync()
    {
        var ok = await _main.Dialog.ConfirmAsync("清理日志？", "会删除启动器的运行日志和崩溃记录，游戏本身的日志不受影响。");
        if (!ok) return;
        var n = AppLog.ClearAll();
        AppLog.Info("日志已清理");
        LogText = AppLog.ReadTail();
        LogNotice = $"已清理 {n} 个日志文件。";
    }

    // ---------------- 头像与皮肤 ----------------

    [RelayCommand]
    private async Task ChooseAvatarAsync()
    {
        var files = await _main.Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择头像图片",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("图片") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif" } },
            },
        });
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            await _main.Services.Avatar.ImportAsync(path);
        }
        catch (InvalidOperationException ex)
        {
            await _main.Dialog.AlertAsync("没能设置头像", ex.Message);
            return;
        }
        _main.ReloadCustomAvatar();
        if (_main.CustomAvatar is null)
        {
            // 复制成功但解码失败：图片已损坏，别留着
            await _main.Services.Avatar.ClearAsync();
            await _main.Dialog.AlertAsync("没能设置头像", "这张图片打不开，可能已损坏，换一张试试。");
            return;
        }
        AppLog.Info("已设置自定义头像");
    }

    [RelayCommand]
    private async Task ResetAvatarAsync()
    {
        await _main.Services.Avatar.ClearAsync();
        _main.ReloadCustomAvatar();
    }

    [RelayCommand]
    private void ImportSkin() => _main.OpenSkinDialog(_main.SelectedAccount);

    [RelayCommand]
    private async Task CheckUpdatesAsync() =>
        await _main.Dialog.AlertAsync("检查更新", "当前为本地构建 0.1.0。");
}
