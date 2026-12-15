using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.Services;

/// <summary>File destination by content type, per the isolation directory convention.</summary>
public static class KindDirs
{
    public static string ForKind(ProjectKind kind) => kind switch
    {
        ProjectKind.Mod => "mods",
        ProjectKind.ResourcePack => "resourcepacks",
        ProjectKind.Shader => "shaderpacks",
        ProjectKind.Datapack => "datapacks",
        _ => "mods",
    };
}

public sealed record ResourceInstallResult(
    IReadOnlyList<string> InstalledFiles,
    IReadOnlyList<string> OptionalDependencies,
    IReadOnlyList<string> MissingDependencies,
    IReadOnlyList<(string From, string To)> DependencyCycles);

/// <summary>
/// Community resource search + install. Both sources normalize into
/// CommunityProject before rendering; installs resolve required dependencies
/// and surface optional ones for the UI to confirm.
/// </summary>
public sealed class CommunityService
{
    private readonly ModrinthClient _modrinth;
    private readonly Func<CurseForgeClient> _curseForgeFactory;
    private readonly HttpClient _http;
    private readonly LauncherPaths _paths;

    public CommunityService(HttpClient http, Func<CurseForgeClient> curseForgeFactory, LauncherPaths paths)
    {
        _http = http;
        _modrinth = new ModrinthClient(http);
        _curseForgeFactory = curseForgeFactory;
        _paths = paths;
    }

    public async Task<List<CommunityProject>> SearchAsync(string source, ProjectKind kind,
        string? query, string? gameVersion, string? category, string? sort, int limit, int offset,
        CancellationToken ct)
    {
        var tasks = new List<Task<List<CommunityProject>>>();
        if (source is "全部" or "Modrinth")
            tasks.Add(SearchModrinthAsync(kind, query, gameVersion, category, sort, limit, offset, ct));
        var cf = _curseForgeFactory();
        if (source is "全部" or "CurseForge")
        {
            if (cf.Enabled) tasks.Add(SearchCurseForgeAsync(cf, kind, query, gameVersion, limit, offset, ct));
        }
        var results = await Task.WhenAll(tasks); // 并发查询，归一成同一模型
        var merged = results.SelectMany(r => r);
        // 单一来源时保持来源自己的排序；多来源合并时才按下载量统一排。
        return (tasks.Count > 1 ? merged.OrderByDescending(p => p.Downloads) : merged)
            .Take(limit * Math.Max(1, tasks.Count)).ToList();
    }

    private async Task<List<CommunityProject>> SearchModrinthAsync(ProjectKind kind, string? query,
        string? gameVersion, string? category, string? sort, int limit, int offset, CancellationToken ct)
    {
        var resp = await _modrinth.SearchAsync(kind, query, gameVersion, category, limit, offset, ct, sort);
        return resp.Hits.Select(h => new CommunityProject
        {
            Id = h.ProjectId,
            Slug = h.Slug,
            Source = ProjectSource.Modrinth,
            Kind = kind,
            Title = h.Title,
            Summary = h.Description,
            IconUrl = h.IconUrl,
            GameVersions = h.GameVersions,
            Loaders = h.Categories
                .Where(c => ModrinthClient.LoaderCategories.Contains(c))
                .ToList(),
            Downloads = h.Downloads,
            UpdatedAt = DateTimeOffset.TryParse(h.DateModified, out var d) ? d : DateTimeOffset.MinValue,
        }).ToList();
    }

    private static Task<List<CommunityProject>> SearchCurseForgeAsync(CurseForgeClient cf, ProjectKind kind,
        string? query, string? gameVersion, int limit, int offset, CancellationToken ct) => Task.Run(async () =>
    {
        var resp = await cf.SearchAsync(kind, query, gameVersion, limit, offset, ct);
        return resp.Data.Select(m => new CommunityProject
        {
            Id = m.Id.ToString(),
            Source = ProjectSource.CurseForge,
            Kind = kind,
            Title = m.Name,
            Summary = m.Summary,
            IconUrl = m.Logo?.ThumbnailUrl,
            Downloads = m.DownloadCount,
            UpdatedAt = DateTimeOffset.TryParse(m.DateModified, out var d) ? d : DateTimeOffset.MinValue,
        }).ToList();
    }, ct);

    /// <summary>
    /// Installs a Modrinth project version to the instance, resolving required
    /// dependencies breadth-first with cycle detection. Optional dependencies
    /// are returned for the caller to ask about — never auto-installed.
    /// </summary>
    public async Task<ResourceInstallResult> InstallModrinthAsync(CommunityProject project,
        GameInstance instance, string modFileNaming, int maxThreads,
        IProgress<InstallProgressEvent> progress, CancellationToken ct,
        ModrinthVersion? chosenVersion = null)
    {
        // 只有 Mod 才按加载器过滤；资源包/光影/数据包的 loaders 是 minecraft/iris/datapack 等伪加载器。
        var loader = ModrinthClient.ResolveLoaderFilter(project.Kind, instance.Loader);
        // Build the dependency graph lazily: visit node → fetch its version → enqueue deps.
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var toInstall = new List<(string ProjectId, ModrinthVersion Version)>();
        var optional = new List<string>();
        var missing = new List<string>();
        var cycles = new List<(string, string)>();
        var visiting = new Stack<string>();

        async Task VisitAsync(string? projectId, ModrinthVersion? version)
        {
            if (projectId is null || version is null) return;
            if (visited.Contains(projectId)) return;
            if (visiting.Contains(projectId)) { cycles.Add((visiting.Peek(), projectId)); return; }
            visiting.Push(projectId);
            visited.Add(projectId);
            toInstall.Add((projectId, version));

            foreach (var dep in version.Dependencies ?? new List<ModrinthDependency>())
            {
                ct.ThrowIfCancellationRequested();
                var depProjectId = dep.ProjectId;
                ModrinthVersion? depVersion = null;
                try
                {
                    depVersion = dep.VersionId is not null
                        ? await _modrinth.GetVersionAsync(dep.VersionId, ct)
                        : dep.ProjectId is not null
                            ? ModrinthClient.PickBestVersion(
                                await _modrinth.GetVersionsAsync(dep.ProjectId, ct),
                                instance.GameVersion, loader)
                            : null;
                    depProjectId ??= depVersion?.ProjectId;
                }
                catch (HttpRequestException)
                {
                    depVersion = null;
                }

                if (dep.DependencyType == "required")
                {
                    if (depVersion is null)
                    {
                        missing.Add(depProjectId ?? dep.VersionId ?? "未知依赖");
                    }
                    else
                    {
                        await VisitAsync(depProjectId, depVersion);
                    }
                }
                else if (dep.DependencyType == "optional" && depProjectId is not null &&
                         !optional.Contains(depProjectId))
                {
                    optional.Add(depProjectId);
                }
            }
            visiting.Pop();
        }

        // Root version: the user's pick from the detail page, else the best compatible release.
        // A picked version that doesn't match the instance is refused, never silently swapped.
        if (chosenVersion is not null &&
            !ModrinthClient.IsCompatible(chosenVersion, instance.GameVersion, loader))
            throw new InvalidOperationException(
                $"「{chosenVersion.Name}」与实例 {instance.GameVersion}/{instance.Loader} 不兼容，未安装。");
        var rootVersion = chosenVersion ?? ModrinthClient.PickBestVersion(
            await _modrinth.GetVersionsAsync(project.Id, ct), instance.GameVersion, loader)
            ?? throw new InvalidOperationException(
                $"「{project.Title}」没有兼容 {instance.GameVersion}/{instance.Loader} 的文件，未安装。");

        await VisitAsync(project.Id, rootVersion);

        // Download files (deps first so a partial failure leaves deps, not orphans).
        var targetDir = Path.Combine(_paths.VersionDir(instance.Id), KindDirs.ForKind(project.Kind));
        Directory.CreateDirectory(targetDir);
        var items = new List<DownloadItem>();
        var installed = new List<string>();
        foreach (var (projectId, version) in toInstall.AsEnumerable().Reverse())
        {
            var file = ModrinthClient.PickPrimaryFile(version);
            if (file is null) { missing.Add(projectId); continue; }
            var fileName = modFileNaming == "译名前缀" && !string.IsNullOrEmpty(project.Title)
                ? $"{SanitizeFileName(project.Title)}__{file.Filename}"
                : file.Filename;
            var dest = Path.Combine(targetDir, fileName);
            installed.Add(dest);
            file.Hashes.TryGetValue("sha1", out var sha1);
            items.Add(new DownloadItem(file.Filename, new[] { file.Url }, dest, sha1, file.Size));
        }

        progress.Report(new("下载文件", 60, $"{items.Count} 个文件"));
        var queue = new DownloadQueue(_http, maxThreads, 3);
        var failures = await queue.RunAsync(items, null, ct);
        if (failures.Count > 0)
            throw new IOException($"下载失败: {string.Join(", ", failures.Select(f => f.Item.DisplayName))}");

        progress.Report(new("完成", 100, $"已安装 {installed.Count} 个文件"));
        return new ResourceInstallResult(installed, optional, missing, cycles);
    }

    /// <summary>Project ids → "名称（id）" for dialogs; falls back to the raw id if the lookup fails.</summary>
    public async Task<List<string>> ResolveTitlesAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        Dictionary<string, string> titles;
        try { titles = await _modrinth.GetProjectTitlesAsync(ids, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { titles = new(); }
        return ids.Select(id => titles.TryGetValue(id, out var t) ? $"{t}（{id}）" : id).ToList();
    }

    /// <summary>
    /// 详情页的文件列表。同一个项目 10 分钟内只请求一次；鼠标停在列表项上时就可以提前请求（Prefetch），
    /// 点进去时数据多半已经到了。共享的请求不绑定调用方的取消令牌，免得一次取消连累别人。
    /// </summary>
    public Task<List<ModrinthVersion>> GetModrinthVersionsAsync(string projectId, CancellationToken ct) =>
        VersionsTask(projectId).WaitAsync(ct);

    public void PrefetchModrinthVersions(string projectId)
    {
        // 预取失败不打扰用户：真点进去时会重新请求并显示错误
        _ = VersionsTask(projectId).ContinueWith(static t => _ = t.Exception,
            TaskContinuationOptions.OnlyOnFaulted);
    }

    private sealed class VersionsEntry
    {
        public DateTimeOffset At { get; } = DateTimeOffset.UtcNow;
        public required Task<List<ModrinthVersion>> Task { get; init; }
    }

    private const int MaxCachedVersionLists = 12; // 每份都是几 MB 的解析结果，别攒太多
    private static readonly TimeSpan VersionCacheLife = TimeSpan.FromMinutes(10);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, VersionsEntry> _versionCache = new();

    private Task<List<ModrinthVersion>> VersionsTask(string projectId)
    {
        if (_versionCache.TryGetValue(projectId, out var hit) &&
            DateTimeOffset.UtcNow - hit.At < VersionCacheLife &&
            !hit.Task.IsFaulted && !hit.Task.IsCanceled)
            return hit.Task;

        var entry = new VersionsEntry { Task = _modrinth.GetVersionsAsync(projectId, CancellationToken.None) };
        _versionCache[projectId] = entry;
        // 失败的请求不留在缓存里，下次点进去重新来
        _ = entry.Task.ContinueWith(_ => _versionCache.TryRemove(new KeyValuePair<string, VersionsEntry>(projectId, entry)),
            TaskContinuationOptions.OnlyOnFaulted);

        if (_versionCache.Count > MaxCachedVersionLists)
            foreach (var old in _versionCache.OrderBy(kv => kv.Value.At).Take(_versionCache.Count - MaxCachedVersionLists))
                _versionCache.TryRemove(old);
        return entry.Task;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Where(c => !invalid.Contains(c)).ToArray());
    }
}

/// <summary>Temurin JRE/JDK download via Adoptium's public API — no opaque JRE sources.</summary>
public sealed class TemurinDownloadService
{
    private readonly HttpClient _http;
    public TemurinDownloadService(HttpClient http) => _http = http;

    public string BuildApiUrl(int majorVersion)
    {
        var os = OperatingSystem.IsWindows() ? "windows" : "mac";
        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
                   System.Runtime.InteropServices.Architecture.Arm64 ? "aarch64" : "x64";
        var imageType = "jre"; // 运行游戏 JRE 足够
        return $"https://api.adoptium.net/v3/binary/latest/{majorVersion}/ga/{os}/{arch}/{imageType}/hotspot/normal/eclipse";
    }

    public async Task<string> DownloadAsync(int majorVersion, string destDir,
        IProgress<InstallProgressEvent> progress, CancellationToken ct)
    {
        var url = BuildApiUrl(majorVersion);
        var file = Path.Combine(destDir, $"temurin-{majorVersion}.zip");
        var queue = new DownloadQueue(_http, 2, 3);
        var failures = await queue.RunAsync(new[] { new DownloadItem($"Temurin {majorVersion}", new[] { url }, file) }, null, ct);
        if (failures.Count > 0) throw new IOException("Temurin 下载失败: " + failures[0].Error);
        progress.Report(new("解压", 90, "Temurin"));
        var extractDir = Path.Combine(destDir, $"temurin-{majorVersion}");
        if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
        System.IO.Compression.ZipFile.ExtractToDirectory(file, extractDir);
        return extractDir; // 调用方在其中寻找 bin/java 并登记到设置
    }
}
