using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.Services;

public sealed class GameInstance
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string GameVersion { get; set; } = "";
    public string Loader { get; set; } = "无"; // 无 / Fabric / Quilt / Forge / NeoForge
    public string LoaderVersion { get; set; } = "";
    public string Icon { get; set; } = "grass";
    public DateTimeOffset? LastLaunchedAt { get; set; }
    /// <summary>False until every install step finished; incomplete instances never appear as launchable.</summary>
    public bool InstallComplete { get; set; }
    public string? InstallError { get; set; }
    public InstanceSettingsOverride Overrides { get; set; } = new();
}

public sealed class InstanceService
{
    private readonly LauncherPaths _paths;
    private List<GameInstance>? _cache;

    public InstanceService(LauncherPaths paths) => _paths = paths;

    public async Task<IReadOnlyList<GameInstance>> ListAsync(CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct);
        return _cache!.OrderByDescending(i => i.LastLaunchedAt ?? DateTimeOffset.MinValue)
                      .ThenBy(i => i.Name).ToList();
    }

    public async Task<GameInstance?> FindAsync(string instanceId, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct);
        return _cache!.FirstOrDefault(i => i.Id == instanceId);
    }

    public async Task<GameInstance> CreateAsync(string name, string gameVersion, string loader,
        string loaderVersion, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct);
        var baseId = MakeId(name, gameVersion, loader, loaderVersion);
        var id = baseId;
        var n = 2;
        while (_cache!.Any(i => i.Id == id)) id = baseId + "-" + n++;

        var instance = new GameInstance
        {
            Id = id,
            Name = name,
            GameVersion = gameVersion,
            Loader = loader,
            LoaderVersion = loaderVersion,
            InstallComplete = false,
        };
        _cache!.Add(instance);
        _paths.EnsureInstanceLayout(id);
        await SaveAsync(instance, ct);
        return instance;
    }

    public async Task RenameAsync(GameInstance instance, string newName, CancellationToken ct = default)
    {
        instance.Name = newName;
        await SaveAsync(instance, ct);
    }

    public async Task SaveAsync(GameInstance instance, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_paths.VersionDir(instance.Id));
        var file = _paths.InstanceJsonFile(instance.Id);
        var tmp = file + ".tmp";
        await File.WriteAllTextAsync(tmp, JsonDefaults.Serialize(instance), ct);
        File.Move(tmp, file, overwrite: true);
    }

    /// <summary>Deletes only this instance's own directory after caller-side confirmation.</summary>
    public async Task DeleteAsync(GameInstance instance, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct);
        var dir = _paths.VersionDir(instance.Id);
        var fullRoot = Path.GetFullPath(_paths.VersionsDir);
        var fullDir = Path.GetFullPath(dir);
        if (!fullDir.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("拒绝删除版本根目录之外的路径");
        _cache!.RemoveAll(i => i.Id == instance.Id);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    /// <summary>Marks an instance done; also used to flag it broken on failed installs.</summary>
    public async Task MarkInstallStateAsync(GameInstance instance, bool complete, string? error,
        CancellationToken ct = default)
    {
        instance.InstallComplete = complete;
        instance.InstallError = error;
        await SaveAsync(instance, ct);
    }

    private static string MakeId(string name, string gameVersion, string loader, string loaderVersion)
    {
        var raw = loader == "无" || string.IsNullOrEmpty(loaderVersion)
            ? gameVersion
            : $"{gameVersion}-{loader.ToLowerInvariant()}-{loaderVersion}";
        var cleaned = new string(raw.Where(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-').ToArray());
        return string.IsNullOrEmpty(cleaned) ? "instance" : cleaned;
    }

    private async Task EnsureLoadedAsync(CancellationToken ct)
    {
        if (_cache is not null) return;
        _cache = new List<GameInstance>();
        if (!Directory.Exists(_paths.VersionsDir)) return;
        foreach (var dir in Directory.GetDirectories(_paths.VersionsDir))
        {
            var file = Path.Combine(dir, "instance.json");
            if (!File.Exists(file)) continue;
            try
            {
                var instance = JsonDefaults.Deserialize<GameInstance>(await File.ReadAllTextAsync(file, ct));
                if (instance is null || string.IsNullOrEmpty(instance.Id)) continue;
                // 旧版本取消安装后会留下空壳文件夹；用户已经明确取消过，这里顺手清掉，
                // 只删「未完成且是被取消」的，其它失败的保留，方便用户看原因。
                if (!instance.InstallComplete && instance.InstallError == "已取消"
                    && string.Equals(Path.GetFileName(dir), instance.Id, StringComparison.OrdinalIgnoreCase))
                {
                    try { Directory.Delete(dir, recursive: true); continue; }
                    catch { /* 删不掉就留着，仍不会出现在可启动列表 */ }
                }
                _cache.Add(instance);
            }
            catch { /* 损坏的 instance.json：跳过，但目录保留供用户手动处理 */ }
        }
    }
}
