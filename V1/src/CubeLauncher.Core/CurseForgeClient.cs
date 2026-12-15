using System.Text.Json;
using System.Text.Json.Serialization;

namespace CubeLauncher.Core;

/// <summary>
/// CurseForge API. Requires the user's own API key supplied in settings —
/// this launcher ships no key. When the key is empty the client reports
/// itself as disabled and every call throws.
/// </summary>
public sealed class CurseForgeClient
{
    public const string Base = "https://api.curseforge.com/v1";
    public const int MinecraftGameId = 432;

    private readonly HttpClient _http;
    private readonly string _apiKey;

    public CurseForgeClient(HttpClient http, string apiKey)
    {
        _http = http;
        _apiKey = apiKey;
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
        var url = $"{Base}/mods/search?gameId={MinecraftGameId}&classId={classId}" +
                  $"&pageSize={limit}&index={offset}&sortField=2&sortOrder=desc";
        if (!string.IsNullOrWhiteSpace(query)) url += $"&searchFilter={Uri.EscapeDataString(query)}";
        if (!string.IsNullOrWhiteSpace(gameVersion)) url += $"&gameVersion={Uri.EscapeDataString(gameVersion)}";
        return await GetAsync<CfSearchResponse>(url, ct);
    }

    public Task<CfFilesResponse> GetFilesAsync(int modId, string? gameVersion, CancellationToken ct)
    {
        var url = $"{Base}/mods/{modId}/files?pageSize=50";
        if (!string.IsNullOrWhiteSpace(gameVersion)) url += $"&gameVersion={Uri.EscapeDataString(gameVersion)}";
        return GetAsync<CfFilesResponse>(url, ct);
    }

    public Task<CfDownloadUrlResponse> GetDownloadUrlAsync(int modId, int fileId, CancellationToken ct) =>
        GetAsync<CfDownloadUrlResponse>($"{Base}/mods/{modId}/files/{fileId}/download-url", ct);

    private void EnsureEnabled()
    {
        if (!Enabled)
            throw new InvalidOperationException("未配置 CurseForge API Key，请在「设置 → 其他」中填写你自己的 Key。");
    }

    private async Task<T> GetAsync<T>(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("x-api-key", _apiKey);
        using var response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonDefaults.Deserialize<T>(json)
               ?? throw new InvalidDataException($"CurseForge 响应解析失败: {url}");
    }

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
