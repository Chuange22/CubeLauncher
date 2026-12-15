using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.Services;

public sealed record SkinData(byte[] Png, bool Slim);

/// <summary>
/// 皮肤的本地存放与同步。
/// · 离线账号：皮肤只存在本机（skins/&lt;账号Id&gt;.png），只用于启动器里的显示，游戏里看不到。
/// · 正版账号：以 Mojang 为准。读取时缓存到 skins/mj-&lt;uuid&gt;.png（6 小时内不重复联网，
///   sessionserver 对同一玩家有请求频率限制）；“导入”就是上传到 Mojang，成功后直接把上传的图当作缓存。
/// 令牌只在上传请求头里出现，不写日志。
/// </summary>
public sealed class SkinService
{
    private static readonly TimeSpan CacheLife = TimeSpan.FromHours(6);

    private readonly LauncherPaths _paths;
    private readonly HttpClient _http;
    private readonly AccountStore _accounts;
    private readonly object _gate = new();

    public SkinService(LauncherPaths paths, HttpClient http, AccountStore accounts)
    {
        _paths = paths;
        _http = http;
        _accounts = accounts;
    }

    private string Dir => Path.Combine(_paths.DataRoot, "skins");

    /// <summary>离线账号用本地 Id；正版账号用 UUID（同一个玩家换设备/重新登录也能复用缓存）。</summary>
    public static string KeyFor(MinecraftAccount a) =>
        a.IsOffline ? a.Id : "mj-" + a.Uuid.Replace("-", "");

    private string PngPath(string key) => Path.Combine(Dir, key + ".png");
    private string MetaPath(string key) => Path.Combine(Dir, key + ".json");

    private sealed class Meta
    {
        public bool Slim { get; set; }
        public DateTimeOffset FetchedAt { get; set; }
        /// <summary>Mojang 那边是默认皮肤（没设置过）。</summary>
        public bool None { get; set; }
    }

    /// <summary>
    /// 取账号当前皮肤；没有（默认皮肤、离线账号没导入过、网络不通又没缓存）返回 null。
    /// 联网失败只返回旧缓存，不抛异常——头像显示不能因为网络问题报错。
    /// </summary>
    public async Task<SkinData?> GetAsync(MinecraftAccount account, bool allowNetwork, CancellationToken ct = default)
    {
        var key = KeyFor(account);
        var cached = ReadCache(key, out var meta);
        if (account.IsOffline) return cached;

        var fresh = meta is not null && DateTimeOffset.UtcNow - meta.FetchedAt < CacheLife;
        if (fresh || !allowNetwork) return cached;

        try
        {
            var remote = await MojangSkinApi.FetchCurrentAsync(_http, account.Uuid, ct);
            if (remote is null)
            {
                Write(key, null, new Meta { None = true, FetchedAt = DateTimeOffset.UtcNow });
                return null;
            }
            var png = await MojangSkinApi.DownloadAsync(_http, remote.Url, ct);
            if (png is null) return cached;
            Write(key, png, new Meta { Slim = remote.Slim, FetchedAt = DateTimeOffset.UtcNow });
            return new SkinData(png, remote.Slim);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.Warn("读取正版皮肤失败（网络问题时不影响使用）：" + ex.Message);
            return cached;
        }
    }

    /// <summary>离线账号：把皮肤存到本机。</summary>
    public void SaveLocal(MinecraftAccount offlineAccount, byte[] png, bool slim)
    {
        if (!offlineAccount.IsOffline) throw new InvalidOperationException("正版账号的皮肤要上传到 Mojang，不能只存在本机。");
        if (SkinFile.Validate(png) is { } problem) throw new InvalidOperationException(problem);
        Write(KeyFor(offlineAccount), png, new Meta { Slim = slim, FetchedAt = DateTimeOffset.UtcNow });
    }

    /// <summary>离线账号：删掉本机皮肤，回到没有皮肤的状态。</summary>
    public void ClearLocal(MinecraftAccount offlineAccount) => Write(KeyFor(offlineAccount), null, null);

    /// <summary>正版账号：上传到 Mojang。成功后缓存这张图，界面立刻显示新皮肤，不用再联网读一遍。</summary>
    public async Task UploadAsync(MinecraftAccount premium, byte[] png, bool slim, CancellationToken ct = default)
    {
        if (premium.IsOffline) throw new InvalidOperationException("离线账号没有 Minecraft 账号可上传。");
        var fresh = await _accounts.GetFreshAsync(premium, ct);
        await MojangSkinApi.UploadAsync(_http, fresh.AccessToken, png, slim, ct);
        Write(KeyFor(premium), png, new Meta { Slim = slim, FetchedAt = DateTimeOffset.UtcNow });
        AppLog.Info("已上传新皮肤到正版账号");
    }

    private SkinData? ReadCache(string key, out Meta? meta)
    {
        meta = null;
        try
        {
            lock (_gate)
            {
                if (File.Exists(MetaPath(key)))
                    meta = JsonDefaults.Deserialize<Meta>(File.ReadAllText(MetaPath(key)));
                if (!File.Exists(PngPath(key))) return null;
                var png = File.ReadAllBytes(PngPath(key));
                // 文件被改坏/换成别的东西时当作没有，不让界面去解码未知内容
                return SkinFile.Validate(png) is null ? new SkinData(png, meta?.Slim ?? false) : null;
            }
        }
        catch
        {
            return null;
        }
    }

    private void Write(string key, byte[]? png, Meta? meta)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Dir);
            if (png is null) TryDelete(PngPath(key));
            else AtomicWrite(PngPath(key), png);
            if (meta is null) TryDelete(MetaPath(key));
            else AtomicWrite(MetaPath(key), System.Text.Encoding.UTF8.GetBytes(JsonDefaults.Serialize(meta)));
        }
    }

    private static void AtomicWrite(string path, byte[] data)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* 被占用就下次覆盖 */ }
    }
}

/// <summary>
/// 启动器自己的头像（显示在左下角账号图标上），和游戏皮肤无关。
/// 原图复制到 config/avatar.&lt;扩展名&gt;，设置里只记文件名。
/// </summary>
public sealed class AvatarService
{
    public const long MaxBytes = 8 * 1024 * 1024;
    private static readonly string[] Allowed = { ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".gif" };

    private readonly LauncherPaths _paths;
    private readonly SettingsService _settings;

    public AvatarService(LauncherPaths paths, SettingsService settings)
    {
        _paths = paths;
        _settings = settings;
    }

    /// <summary>当前头像文件的完整路径；没设置或文件已丢失返回 null。</summary>
    public string? CurrentPath
    {
        get
        {
            var name = _settings.Current.CustomAvatarFile;
            if (string.IsNullOrWhiteSpace(name)) return null;
            // 设置文件可能被手改：只认 config 目录里的纯文件名
            if (name != Path.GetFileName(name)) return null;
            var path = Path.Combine(_paths.ConfigDir, name);
            return File.Exists(path) ? path : null;
        }
    }

    /// <summary>校验并导入。失败抛 <see cref="InvalidOperationException"/>，消息可直接展示。</summary>
    public async Task ImportAsync(string source, CancellationToken ct = default)
    {
        var ext = Path.GetExtension(source).ToLowerInvariant();
        if (!Allowed.Contains(ext))
            throw new InvalidOperationException("请选择 png、jpg、webp、bmp 或 gif 图片。");
        var info = new FileInfo(source);
        if (!info.Exists) throw new InvalidOperationException("找不到这个文件。");
        if (info.Length > MaxBytes)
            throw new InvalidOperationException($"图片有 {info.Length / 1024 / 1024} MB，太大了，请选 8 MB 以内的。");

        Directory.CreateDirectory(_paths.ConfigDir);
        var name = "avatar" + ext;
        var dest = Path.Combine(_paths.ConfigDir, name);
        var tmp = dest + ".tmp";
        File.Copy(source, tmp, overwrite: true);
        RemoveOld(except: tmp);
        File.Move(tmp, dest, overwrite: true);

        _settings.Current.CustomAvatarFile = name;
        await _settings.SaveAsync(ct);
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        RemoveOld(except: null);
        _settings.Current.CustomAvatarFile = null;
        await _settings.SaveAsync(ct);
    }

    private void RemoveOld(string? except)
    {
        foreach (var ext in Allowed)
        {
            var p = Path.Combine(_paths.ConfigDir, "avatar" + ext);
            if (p == except) continue;
            try { if (File.Exists(p)) File.Delete(p); } catch { /* 下次导入会覆盖 */ }
        }
    }
}
