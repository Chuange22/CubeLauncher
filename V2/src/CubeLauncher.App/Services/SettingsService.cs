using CubeLauncher.Core;

namespace CubeLauncher.App.Services;

/// <summary>Global launcher settings. Written with tmp-file + atomic replace.</summary>
public sealed class LauncherSettings
{
    // --- 启动 ---
    public VersionIsolation Isolation { get; set; } = VersionIsolation.Full;
    public string? GameWindowTitle { get; set; }
    public string? CustomVersionInfo { get; set; }
    public LauncherVisibility LauncherVisibility { get; set; } = LauncherVisibility.Keep;
    public GameProcessPriority ProcessPriority { get; set; } = GameProcessPriority.Normal;
    public int WindowWidth { get; set; } = 1280;
    public int WindowHeight { get; set; } = 720;
    public bool MemoryAuto { get; set; } = true;
    public int MemoryMb { get; set; } = 4096;
    public bool ReleaseRamBeforeLaunch { get; set; }
    /// <summary>额外的 JVM 参数（空格分隔）。一键优化写在实例上，这里是全局默认。</summary>
    public string? ExtraJvmArgs { get; set; }
    // --- 个性化 ---
    public double UiOpacity { get; set; } = 1.0;
    public string Theme { get; set; } = "跟随系统"; // 深色 / 浅色 / 跟随系统
    public string? LauncherIconPath { get; set; }
    /// <summary>自定义头像文件名（在 config 目录里），显示在左下角账号图标上。</summary>
    public string? CustomAvatarFile { get; set; }
    public string? BackgroundImagePath { get; set; }
    public string? BackgroundMusicPath { get; set; }
    public bool CustomTitleBar { get; set; } = true;
    public string HomePage { get; set; } = "空白"; // 空白 / 内置预设 / 本地文件
    public string? CustomHomePagePath { get; set; }
    public List<string> HiddenPages { get; set; } = new(); // 功能隐藏（不写盘覆盖由 F12 处理）
    // --- 其他 ---
    public const string AutoSource = "自动（推荐）";
    public const int CurrentVersion = 3;
    public string VersionManifestSource { get; set; } = AutoSource; // 自动（推荐） / 官方 / 镜像 / 官方失败再镜像
    public string FileDownloadSource { get; set; } = AutoSource;
    /// <summary>用 DoH 解析下载域名，绕开被污染或很慢的系统 DNS。默认开启。</summary>
    public bool DohEnabled { get; set; } = true;
    public int MaxDownloadThreads { get; set; } = 32;
    /// <summary>设置文件的迁移版本。1→2：下载线程默认值 8 改为 32（几千个小文件时 8 路几乎全耗在等待上）。</summary>
    public int SettingsVersion { get; set; } = CurrentVersion;
    public long SpeedLimitBytesPerSecond { get; set; } = 0; // 0 = 不限
    public string CommunitySource { get; set; } = "全部"; // 全部 / Modrinth / CurseForge
    public string CurseForgeApiKey { get; set; } = ""; // 用户自备，不内置
    public string ModFileNaming { get; set; } = "原名"; // 原名 / 译名前缀
    public string ModListStyle { get; set; } = "详细";
    public bool GameUpdateNotice { get; set; } = true;
    public bool ForceChinese { get; set; } = false;
    public string LauncherUpdatePolicy { get; set; } = "提示后更新";
    public bool TelemetryEnabled { get; set; } = false; // 遥测默认关闭，且永不回传 token
    /// <summary>Entra public-client app id for Microsoft login. Configured by the distributor.</summary>
    public string MicrosoftClientId { get; set; } = "";
    // --- Java ---
    public string? JavaPathOverride { get; set; }
    // --- 上次状态 ---
    public string? LastInstanceId { get; set; }
    public string? LastAccountId { get; set; }
}

public enum VersionIsolation { Full, SavesOnly, Shared }
public enum LauncherVisibility { Keep, Minimize, CloseToTray }
public enum GameProcessPriority { Normal, AboveNormal, High }

public sealed class SettingsService
{
    private readonly string _file;
    public LauncherSettings Current { get; private set; } = new();

    public SettingsService(string file) => _file = file;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_file))
        {
            await SaveAsync(ct);
            return;
        }
        var json = await File.ReadAllTextAsync(_file, ct);
        Current = JsonDefaults.Deserialize<LauncherSettings>(json) ?? new LauncherSettings();
        await MigrateAsync(json, ct);
    }

    /// <summary>
    /// 老文件里没有 SettingsVersion，反序列化后会被默认值顶成最新，所以要看原始 JSON 里有没有这个字段。
    /// 1→2：旧默认下载线程 8 很可能不是用户主动选的，升到 32。
    /// 2→3：下载源新增“自动”（边下边测，哪个快用哪个）。之前选“镜像”或默认的“官方失败再镜像”的，都改成自动：
    /// 实测在不少网络上镜像比官方慢好几倍；只有明确选“官方”的保持不变。用户之后自己选的不会再被动。
    /// </summary>
    private async Task MigrateAsync(string rawJson, CancellationToken ct)
    {
        var stored = StoredVersion(rawJson);
        if (stored >= LauncherSettings.CurrentVersion) return;
        if (stored < 2 && Current.MaxDownloadThreads == 8) Current.MaxDownloadThreads = 32;
        if (stored < 3)
        {
            if (Current.VersionManifestSource != "官方") Current.VersionManifestSource = LauncherSettings.AutoSource;
            if (Current.FileDownloadSource != "官方") Current.FileDownloadSource = LauncherSettings.AutoSource;
        }
        Current.SettingsVersion = LauncherSettings.CurrentVersion;
        await SaveAsync(ct);
    }

    private static int StoredVersion(string rawJson)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(rawJson,
                new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Name.Equals("SettingsVersion", StringComparison.OrdinalIgnoreCase) && p.Value.TryGetInt32(out var v))
                    return v;
        }
        catch (System.Text.Json.JsonException) { /* 文件坏了就按最老版本处理，下面会写回一份好的 */ }
        return 1;
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var tmp = _file + ".tmp";
        await File.WriteAllTextAsync(tmp, JsonDefaults.Serialize(Current), ct);
        File.Move(tmp, _file, overwrite: true); // atomic replace on the same volume
    }
}

/// <summary>
/// Per-instance override set. A null field means "follow the global value".
/// </summary>
public sealed class InstanceSettingsOverride
{
    public string? JavaPath { get; set; }
    public bool? MemoryAuto { get; set; }
    public int? MemoryMb { get; set; }
    public string? GameWindowTitle { get; set; }
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }
    public VersionIsolation? Isolation { get; set; }
    public GameProcessPriority? ProcessPriority { get; set; }
    public string? ExtraJvmArgs { get; set; }
}
