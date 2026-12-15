namespace CubeLauncher.Platform;

/// <summary>
/// Platform data-root and canonical subdirectory layout:
///   %APPDATA%/CubeLauncher / ~/Library/Application Support/CubeLauncher   (DataRoot)
///     config/, logs/（默认）, location.json
///   &lt;GameRoot&gt;   默认等于 DataRoot，用户可在设置里改到别的盘
///     meta/, libraries/, assets/, versions/&lt;id&gt;/, runtime/, temp/
/// 设置文件本身放在 DataRoot 下，没法记录"自己在哪"，所以 GameRoot 和日志目录的自定义位置单独存在 location.json 里。
/// </summary>
public sealed class LauncherPaths
{
    public const string AppFolderName = "CubeLauncher";

    /// <summary>启动器自己的数据：设置、账号。位置固定。</summary>
    public string DataRoot { get; }

    /// <summary>游戏文件（版本、库、资源、Java）所在目录，本次运行生效的值。默认与 DataRoot 相同。</summary>
    public string GameRoot { get; }

    /// <summary>用户是否把游戏目录改到了别处。</summary>
    public bool HasCustomGameRoot => !SamePath(GameRoot, DataRoot);

    /// <summary>已保存、但要重启才会用上的游戏目录；没改过时等于 <see cref="GameRoot"/>。</summary>
    public string SavedGameRoot => ReadDto().GameRoot is { Length: > 0 } p && IsUsable(p) ? Path.GetFullPath(p) : DataRoot;

    /// <summary>已保存的游戏目录与当前运行用的不一致，说明在等重启。</summary>
    public bool GameRootChangePending => !SamePath(SavedGameRoot, GameRoot);

    public string ConfigDir => Path.Combine(DataRoot, "config");
    public string SettingsFile => Path.Combine(ConfigDir, "settings.json");
    public string AccountsFile => Path.Combine(ConfigDir, "accounts.json");
    public string DefaultLogsDir => Path.Combine(DataRoot, "logs");

    /// <summary>启动器日志目录。改动后立即生效（日志本来就在随时写，不需要重启）。</summary>
    public string LogsDir { get; private set; }
    public bool HasCustomLogsDir => !SamePath(LogsDir, DefaultLogsDir);

    public string LocationFile => Path.Combine(DataRoot, "location.json");
    public string MetaDir => Path.Combine(GameRoot, "meta");
    public string LibrariesDir => Path.Combine(GameRoot, "libraries");
    public string AssetsDir => Path.Combine(GameRoot, "assets");
    public string VersionsDir => Path.Combine(GameRoot, "versions");
    public string TempDir => Path.Combine(GameRoot, "temp");
    public string RuntimeDir => Path.Combine(GameRoot, "runtime");
    public string SharedGameDir => Path.Combine(GameRoot, "shared-minecraft");

    public LauncherPaths(string? overrideRoot = null)
    {
        DataRoot = overrideRoot ?? DefaultDataRoot();
        var dto = ReadDto();

        var game = dto.GameRoot is { Length: > 0 } g && IsUsable(g) ? Path.GetFullPath(g) : null;
        // 自定义位置所在的盘不在了（比如拔掉的移动硬盘）：本次先用默认位置，别让启动器在启动时就崩。
        if (game is not null && !Directory.Exists(Path.GetPathRoot(game)))
        {
            GameRootUnavailable = game;
            game = null;
        }
        GameRoot = game ?? DataRoot;

        var logs = dto.LogsDir is { Length: > 0 } l && IsUsable(l) ? Path.GetFullPath(l) : null;
        if (logs is not null && !Directory.Exists(Path.GetPathRoot(logs))) logs = null;
        LogsDir = logs ?? DefaultLogsDir;
    }

    /// <summary>设置的游戏目录所在的盘当前不可用时，记录那个路径（本次运行已回落到默认位置）；否则为 null。</summary>
    public string? GameRootUnavailable { get; }

    /// <summary>
    /// 设置文件本身放在 DataRoot 下，没法记录"自己在哪"，所以自定义位置单独存在 location.json 里。
    /// </summary>
    private sealed class LocationDto
    {
        [System.Text.Json.Serialization.JsonPropertyName("gameRoot")]
        public string? GameRoot { get; set; }

        /// <summary>用户添加过的所有游戏目录。可以有好几份 .minecraft 并存，切换只是换指针。</summary>
        [System.Text.Json.Serialization.JsonPropertyName("gameRoots")]
        public List<string>? GameRoots { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("logsDir")]
        public string? LogsDir { get; set; }
    }

    /// <summary>
    /// 记住的所有游戏目录（含默认位置），去重后返回，第一项固定是默认位置。
    /// 只做字符串层面的整理，不检查盘符是否存在——列表要能显示“拔掉的移动硬盘”这种暂时不可用的目录。
    /// </summary>
    public IReadOnlyList<string> SavedGameRoots
    {
        get
        {
            var list = new List<string> { DataRoot };
            foreach (var raw in ReadDto().GameRoots ?? new List<string>())
            {
                if (!IsUsable(raw)) continue;
                string full;
                try { full = Path.GetFullPath(raw); }
                catch { continue; }
                if (list.Any(p => SamePath(p, full))) continue;
                list.Add(full);
            }
            // 当前生效但不在列表里（升级前存的老配置）：补进去，免得用户看不到自己正在用的那份
            if (!list.Any(p => SamePath(p, SavedGameRoot))) list.Add(SavedGameRoot);
            return list;
        }
    }

    /// <summary>把一个目录加入列表（不会切换）。已存在时原样返回。</summary>
    public string AddSavedGameRoot(string path)
    {
        var full = ValidateFolder(path);
        var dto = ReadDto();
        var roots = dto.GameRoots ?? new List<string>();
        if (!roots.Any(p => IsUsable(p) && SamePath(p, full))) roots.Add(full);
        dto.GameRoots = roots;
        WriteDto(dto);
        return full;
    }

    /// <summary>从列表移除。默认位置不能移除；移除的如果正是当前目录，调用方需要自己先切走。</summary>
    public void RemoveSavedGameRoot(string path)
    {
        if (!IsUsable(path)) return;
        var full = Path.GetFullPath(path);
        if (SamePath(full, DataRoot)) return;

        var dto = ReadDto();
        var roots = dto.GameRoots ?? new List<string>();
        roots.RemoveAll(p => IsUsable(p) && SamePath(p, full));
        dto.GameRoots = roots;
        WriteDto(dto);
    }

    /// <summary>这个目录看起来是不是一份能直接接管的 .minecraft：里面有 versions 目录，且至少有一个版本。</summary>
    public static int CountMinecraftVersions(string path)
    {
        try
        {
            var versions = Path.Combine(path, "versions");
            if (!Directory.Exists(versions)) return 0;
            return Directory.GetDirectories(versions)
                .Count(d => File.Exists(Path.Combine(d, Path.GetFileName(d) + ".json")));
        }
        catch
        {
            return 0;
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'),
            StringComparison.OrdinalIgnoreCase);

    // 指针坏了或指向相对路径就当没设置，宁可回到默认也别在奇怪的地方建目录。
    private static bool IsUsable(string path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathRooted(path);

    private LocationDto ReadDto()
    {
        try
        {
            if (!File.Exists(LocationFile)) return new LocationDto();
            return System.Text.Json.JsonSerializer.Deserialize<LocationDto>(File.ReadAllText(LocationFile))
                   ?? new LocationDto();
        }
        catch
        {
            return new LocationDto();
        }
    }

    private void WriteDto(LocationDto dto)
    {
        Directory.CreateDirectory(DataRoot);
        if (string.IsNullOrWhiteSpace(dto.GameRoot) && string.IsNullOrWhiteSpace(dto.LogsDir)
            && (dto.GameRoots is null || dto.GameRoots.Count == 0))
        {
            if (File.Exists(LocationFile)) File.Delete(LocationFile);
            return;
        }
        File.WriteAllText(LocationFile, System.Text.Json.JsonSerializer.Serialize(dto));
    }

    /// <summary>检查并规范化用户选的文件夹。失败时抛 <see cref="InvalidOperationException"/>，消息可直接展示。</summary>
    private static string ValidateFolder(string path)
    {
        if (!Path.IsPathRooted(path))
            throw new InvalidOperationException("请选择一个完整的文件夹路径。");
        var full = Path.GetFullPath(path);
        if (string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("不要直接用磁盘根目录，请在里面新建一个文件夹，比如在 D 盘新建“小菜园”。");

        try
        {
            Directory.CreateDirectory(full);
            var probe = Path.Combine(full, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"这个文件夹没法写入（{ex.Message}），请换一个。");
        }
        return full;
    }

    /// <summary>保存新的游戏目录；传 null 表示恢复默认。下次启动生效，已有文件不会被移动。</summary>
    public void SaveGameRoot(string? newRoot)
    {
        var dto = ReadDto();
        dto.GameRoot = string.IsNullOrWhiteSpace(newRoot) ? null : ValidateFolder(newRoot);
        WriteDto(dto);
    }

    /// <summary>保存新的日志目录；传 null 表示恢复默认。立即生效，旧日志留在原处。</summary>
    public void SaveLogsDir(string? newDir)
    {
        var dto = ReadDto();
        var full = string.IsNullOrWhiteSpace(newDir) ? null : ValidateFolder(newDir);
        dto.LogsDir = full;
        WriteDto(dto);
        LogsDir = full ?? DefaultLogsDir;
    }

    public static string DefaultDataRoot()
    {
        // 开发/测试用：指向一个临时目录即可隔离出一份全新的启动器数据，不碰真实数据。
        var overridden = Environment.GetEnvironmentVariable("CUBELAUNCHER_DATA");
        if (!string.IsNullOrWhiteSpace(overridden)) return Path.GetFullPath(overridden);
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, AppFolderName);
        }
        if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", AppFolderName);
        }
        // Linux is out of scope; fall back to a dot-folder so nothing extra is abstracted.
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return Path.Combine(string.IsNullOrEmpty(xdg)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share")
                : xdg, AppFolderName);
    }

    public string VersionDir(string instanceId) => Path.Combine(VersionsDir, instanceId);
    public string VersionJsonFile(string instanceId) => Path.Combine(VersionDir(instanceId), instanceId + ".json");
    public string InstanceJsonFile(string instanceId) => Path.Combine(VersionDir(instanceId), "instance.json");
    public string ClientJarFile(string instanceId) => Path.Combine(VersionDir(instanceId), instanceId + ".jar");
    public string NativesDir(string instanceId) => Path.Combine(VersionDir(instanceId), "natives");
    public string InstanceLogsDir(string instanceId) => Path.Combine(VersionDir(instanceId), "logs");
    public string InstanceSubDir(string instanceId, string kind) => Path.Combine(VersionDir(instanceId), kind);

    public void EnsureBaseLayout()
    {
        Directory.CreateDirectory(ConfigDir);
        try
        {
            Directory.CreateDirectory(LogsDir);
        }
        catch
        {
            // 自定义的日志目录建不出来（权限、网络盘等）就退回默认位置，日志不是启动的前提。
            LogsDir = DefaultLogsDir;
            Directory.CreateDirectory(LogsDir);
        }
        Directory.CreateDirectory(GameRoot);
        Directory.CreateDirectory(MetaDir);
        Directory.CreateDirectory(LibrariesDir);
        Directory.CreateDirectory(AssetsDir);
        Directory.CreateDirectory(Path.Combine(AssetsDir, "indexes"));
        Directory.CreateDirectory(Path.Combine(AssetsDir, "objects"));
        Directory.CreateDirectory(VersionsDir);
        Directory.CreateDirectory(TempDir);
    }

    public static readonly string[] InstanceContentDirs =
        { "mods", "resourcepacks", "shaderpacks", "saves", "config", "datapacks" };

    public void EnsureInstanceLayout(string instanceId)
    {
        Directory.CreateDirectory(VersionDir(instanceId));
        foreach (var dir in InstanceContentDirs)
            Directory.CreateDirectory(InstanceSubDir(instanceId, dir));
        Directory.CreateDirectory(InstanceLogsDir(instanceId));
    }
}
