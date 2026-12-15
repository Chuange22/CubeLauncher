using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CubeLauncher.Core;

/// <summary>
/// CurseForge API. Requires the user's own API key supplied in settings —
/// this launcher ships no key. When the key is empty the client reports
/// itself as disabled and every call throws.
/// 官方接口超时或 5xx 时自动回退到 MCIM 镜像（仍要求用户先配置 Key 才会启用）。
/// </summary>
public sealed class CurseForgeClient
{
    public const string OfficialBase = "https://api.curseforge.com/v1";
    public const string DefaultMirrorBase = "https://mod.mcimirror.top/curseforge/v1";
    /// <summary>兼容旧调用。</summary>
    public const string Base = OfficialBase;
    public const int MinecraftGameId = 432;

    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly string _base;
    private readonly string? _mirrorBase;

    public CurseForgeClient(HttpClient http, string apiKey, string? baseUrl = null,
        string? mirrorBase = DefaultMirrorBase)
    {
        _http = http;
        _apiKey = apiKey;
        _base = (baseUrl ?? OfficialBase).TrimEnd('/');
        _mirrorBase = string.IsNullOrWhiteSpace(mirrorBase) ? null : mirrorBase.TrimEnd('/');
    }

    public bool Enabled => !string.IsNullOrWhiteSpace(_apiKey);

    public async Task<CfSearchResponse> SearchAsync(ProjectKind kind, string? query,
        string? gameVersion, int limit, int offset, CancellationToken ct)
    {
        EnsureEnabled();
        // CurseForge class ids for Minecraft.
        var classId = kind switch
        {
            ProjectKind.Mod => 6,
            ProjectKind.Modpack => 4471,
            ProjectKind.ResourcePack => 12,
            ProjectKind.Shader => 6552,
            ProjectKind.Datapack => 6945,
            _ => 6,
        };
        var path = $"/mods/search?gameId={MinecraftGameId}&classId={classId}" +
                   $"&pageSize={limit}&index={offset}&sortField=2&sortOrder=desc";
        if (!string.IsNullOrWhiteSpace(query)) path += $"&searchFilter={Uri.EscapeDataString(query)}";
        if (!string.IsNullOrWhiteSpace(gameVersion)) path += $"&gameVersion={Uri.EscapeDataString(gameVersion)}";
        return await GetAsync<CfSearchResponse>(path, ct);
    }

    public Task<CfFilesResponse> GetFilesAsync(int modId, string? gameVersion, CancellationToken ct)
    {
        var path = $"/mods/{modId}/files?pageSize=50";
        if (!string.IsNullOrWhiteSpace(gameVersion)) path += $"&gameVersion={Uri.EscapeDataString(gameVersion)}";
        return GetAsync<CfFilesResponse>(path, ct);
    }

    public Task<CfDownloadUrlResponse> GetDownloadUrlAsync(int modId, int fileId, CancellationToken ct) =>
        GetAsync<CfDownloadUrlResponse>($"/mods/{modId}/files/{fileId}/download-url", ct);

    private void EnsureEnabled()
    {
        if (!Enabled)
            throw new InvalidOperationException("未配置 CurseForge API Key，请在「设置 → 其他」中填写你自己的 Key。");
    }

    private static readonly TimeSpan PrimaryTimeout = TimeSpan.FromSeconds(8);

    private async Task<T> GetAsync<T>(string path, CancellationToken ct)
    {
        try
        {
            return await GetOnceAsync<T>(_base + path, ct, PrimaryTimeout, withKey: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (_mirrorBase is not null && _mirrorBase != _base && ShouldFallback(ex))
        {
            // 镜像端是公开代理，不需要（也不应该收到）用户的 Key。
            return await GetOnceAsync<T>(_mirrorBase + path, ct, timeout: null, withKey: false);
        }
    }

    private async Task<T> GetOnceAsync<T>(string url, CancellationToken ct, TimeSpan? timeout, bool withKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (withKey && !string.IsNullOrWhiteSpace(_apiKey))
            request.Headers.Add("x-api-key", _apiKey);

        using var attemptCts = timeout is null ? null : CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (attemptCts is not null) attemptCts.CancelAfter(timeout!.Value);
        var token = attemptCts?.Token ?? ct;

        using var response = await _http.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new HttpRequestException("CurseForge 请求过于频繁，请稍后重试 (429)", null,
                HttpStatusCode.TooManyRequests);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(token);
        return JsonDefaults.Deserialize<T>(json)
               ?? throw new InvalidDataException($"CurseForge 响应解析失败: {url}");
    }

    private static bool ShouldFallback(Exception ex) => ex switch
    {
        HttpRequestException h => h.StatusCode is null ||
                                  (int)h.StatusCode >= 500 ||
                                  h.StatusCode == HttpStatusCode.TooManyRequests,
        TaskCanceledException => true, // 单次尝试超时；用户取消已在上面排除
        IOException => true,
        _ => false,
    };

    public sealed class CfSearchResponse
    {
        [JsonPropertyName("data")] public List<CfMod> Data { get; set; } = new();
    }

    public sealed class CfMod
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("summary")] public string Summary { get; set; } = "";
        [JsonPropertyName("downloadCount")] public long DownloadCount { get; set; }
        [JsonPropertyName("dateModified")] public string DateModified { get; set; } = "";
        [JsonPropertyName("logo")] public CfLogo? Logo { get; set; }
        [JsonPropertyName("latestFilesIndexes")] public List<CfFileIndex> LatestFilesIndexes { get; set; } = new();
    }

    public sealed class CfLogo
    {
        [JsonPropertyName("thumbnailUrl")] public string? ThumbnailUrl { get; set; }
    }

    public sealed class CfFileIndex
    {
        [JsonPropertyName("gameVersion")] public string GameVersion { get; set; } = "";
        [JsonPropertyName("modLoader")] public int ModLoader { get; set; }
    }

    public sealed class CfFilesResponse
    {
        [JsonPropertyName("data")] public List<CfFile> Data { get; set; } = new();
    }

    public sealed class CfFile
    {
        [JsonPropertyName("id")] public int Id { get; set; }
        [JsonPropertyName("modId")] public int ModId { get; set; }
        [JsonPropertyName("fileName")] public string FileName { get; set; } = "";
        [JsonPropertyName("downloadUrl")] public string? DownloadUrl { get; set; }
        [JsonPropertyName("fileDate")] public string FileDate { get; set; } = "";
        [JsonPropertyName("releaseType")] public int ReleaseType { get; set; } // 1=release
        [JsonPropertyName("gameVersions")] public List<string> GameVersions { get; set; } = new();
        [JsonPropertyName("dependencies")] public List<CfDependency> Dependencies { get; set; } = new();
        [JsonPropertyName("hashes")] public List<CfHash> Hashes { get; set; } = new();
        [JsonPropertyName("fileLength")] public long FileLength { get; set; }
    }

    public sealed class CfDependency
    {
        [JsonPropertyName("modId")] public int ModId { get; set; }
        [JsonPropertyName("relationType")] public int RelationType { get; set; } // 3=required, 4=optional
    }

    public sealed class CfHash
    {
        [JsonPropertyName("value")] public string Value { get; set; } = "";
        [JsonPropertyName("algo")] public int Algo { get; set; } // 1=sha1
    }

    public sealed class CfDownloadUrlResponse
    {
        [JsonPropertyName("data")] public string Data { get; set; } = "";
    }
}
