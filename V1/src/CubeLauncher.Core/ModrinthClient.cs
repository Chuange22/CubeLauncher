using System.Net;
using System.Text;
using System.Text.Json;

namespace CubeLauncher.Core;

/// <summary>Modrinth Labrinth API v2 — public endpoints, no key required.</summary>
public sealed class ModrinthClient
{
    public const string Base = "https://api.modrinth.com/v2";
    private readonly HttpClient _http;

    public ModrinthClient(HttpClient http) => _http = http;

    /// <summary>Loader names Modrinth uses as search categories on mods and modpacks.</summary>
    public static readonly string[] LoaderCategories = { "fabric", "quilt", "forge", "neoforge" };

    /// <summary>Modrinth search sort keys exposed in the UI.</summary>
    public static string SortIndex(string? sort) => sort switch
    {
        "相关度" => "relevance",
        "最近更新" => "updated",
        "最新发布" => "newest",
        _ => "downloads",
    };

    public async Task<ModrinthSearchResponse> SearchAsync(ProjectKind kind, string? query,
        string? gameVersion, string? category, int limit, int offset, CancellationToken ct,
        string? sort = null)
    {
        // Datapacks are mods with an extra project type; "project_type:datapack" matches them directly.
        var projectType = kind switch
        {
            ProjectKind.Mod => "mod",
            ProjectKind.Modpack => "modpack",
            ProjectKind.ResourcePack => "resourcepack",
            ProjectKind.Shader => "shader",
            _ => "datapack",
        };
        var facets = new List<List<string>> { new() { $"project_type:{projectType}" } };
        if (!string.IsNullOrWhiteSpace(gameVersion)) facets.Add(new() { $"versions:{gameVersion}" });
        if (!string.IsNullOrWhiteSpace(category)) facets.Add(new() { $"categories:{category}" });

        var facetsJson = JsonSerializer.Serialize(facets);
        var url = $"{Base}/search?limit={limit}&offset={offset}&index={SortIndex(sort)}" +
                  $"&facets={Uri.EscapeDataString(facetsJson)}";
        if (!string.IsNullOrWhiteSpace(query)) url += $"&query={Uri.EscapeDataString(query)}";
        return await GetAsync<ModrinthSearchResponse>(url, ct);
    }

    public Task<List<ModrinthVersion>> GetVersionsAsync(string projectIdOrSlug, CancellationToken ct) =>
        GetAsync<List<ModrinthVersion>>($"{Base}/project/{Uri.EscapeDataString(projectIdOrSlug)}/version", ct);

    public Task<ModrinthVersion> GetVersionAsync(string versionId, CancellationToken ct) =>
        GetAsync<ModrinthVersion>($"{Base}/version/{Uri.EscapeDataString(versionId)}", ct);

    /// <summary>Bulk project lookup (/projects?ids=[...]) used to show names instead of raw ids.</summary>
    public async Task<Dictionary<string, string>> GetProjectTitlesAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return new();
        var idsJson = JsonSerializer.Serialize(ids);
        var projects = await GetAsync<List<ModrinthProjectBrief>>(
            $"{Base}/projects?ids={Uri.EscapeDataString(idsJson)}", ct);
        return projects.Where(p => p.Id.Length > 0)
            .ToDictionary(p => p.Id, p => p.Title, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Which loader a file must declare to be installable into an instance. Only mods carry
    /// a real loader; resource packs ("minecraft"), shaders ("iris"/"optifine") and datapacks
    /// ("datapack") use other pseudo-loaders, so filtering them by Fabric/Forge would reject
    /// every file. Returns null when no loader filtering should apply.
    /// </summary>
    public static string? ResolveLoaderFilter(ProjectKind kind, string? instanceLoader)
    {
        if (kind != ProjectKind.Mod || string.IsNullOrWhiteSpace(instanceLoader)) return null;
        var l = instanceLoader.Trim().ToLowerInvariant();
        return LoaderCategories.Contains(l) ? l : null;
    }

    /// <summary>True when the version can be installed into an instance (game version + loader).</summary>
    public static bool IsCompatible(ModrinthVersion v, string? gameVersion, string? loader) =>
        (gameVersion is null || v.GameVersions.Contains(gameVersion)) &&
        (loader is null || v.Loaders.Count == 0 ||
         v.Loaders.Any(l => LoaderAccepts(loader, l)));

    /// <summary>Quilt 能直接加载 Fabric 的 Mod（Modrinth 站内也是这样展示的）；其余加载器必须一致。</summary>
    private static bool LoaderAccepts(string instanceLoader, string fileLoader) =>
        string.Equals(instanceLoader, fileLoader, StringComparison.OrdinalIgnoreCase) ||
        (string.Equals(instanceLoader, "quilt", StringComparison.OrdinalIgnoreCase) &&
         string.Equals(fileLoader, "fabric", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Picks the best file set for an instance: filters versions by game version and
    /// loader, prefers the newest release. Returns null when nothing is compatible
    /// ( caller must surface that instead of installing something incompatible).
    /// </summary>
    public static ModrinthVersion? PickBestVersion(IReadOnlyList<ModrinthVersion> versions,
        string? gameVersion, string? loader)
    {
        var compatible = versions.Where(v => IsCompatible(v, gameVersion, loader));
        var ordered = compatible
            .OrderByDescending(v => loader is null || v.Loaders.Any(l => string.Equals(l, loader, StringComparison.OrdinalIgnoreCase)))
            .ThenByDescending(v => v.VersionType == "release")
            .ThenByDescending(v => DateTimeOffset.Parse(v.DatePublished));
        return ordered.FirstOrDefault();
    }

    public static ModrinthFile? PickPrimaryFile(ModrinthVersion version) =>
        version.Files.FirstOrDefault(f => f.Primary) ?? version.Files.FirstOrDefault();

    private async Task<T> GetAsync<T>(string url, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new HttpRequestException("Modrinth 请求过于频繁，请稍后重试 (429)");
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonDefaults.Deserialize<T>(json)
               ?? throw new InvalidDataException($"Modrinth 响应解析失败: {url}");
    }
}
