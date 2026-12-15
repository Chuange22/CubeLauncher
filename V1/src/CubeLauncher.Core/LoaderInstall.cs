using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CubeLauncher.Core;

/// <summary>Fabric / Quilt meta endpoints (same schema, different host).</summary>
public sealed class LoaderMetaClient
{
    public static readonly LoaderMetaClient Fabric = new("https://meta.fabricmc.net");
    public static readonly LoaderMetaClient Quilt = new("https://meta.quiltmc.org");

    private readonly string _base;
    public LoaderMetaClient(string metaBase) => _base = metaBase.TrimEnd('/');

    public async Task<List<LoaderMetaEntry>> GetLoaderVersionsAsync(HttpClient http, string mcVersion,
        string? mirrorBase, CancellationToken ct)
    {
        var url = $"{_base}/v2/versions/loader/{Uri.EscapeDataString(mcVersion)}";
        var json = await FetchWithMirrorAsync(http, url, mirrorBase, ct);
        var entries = JsonDefaults.Deserialize<List<LoaderVersionEntry>>(json) ?? new();
        return entries.Select(e => e.Loader).ToList();
    }

    public async Task<VersionJson> GetProfileAsync(HttpClient http, string mcVersion, string loaderVersion,
        string? mirrorBase, CancellationToken ct)
    {
        var url = $"{_base}/v2/versions/loader/{Uri.EscapeDataString(mcVersion)}" +
                  $"/{Uri.EscapeDataString(loaderVersion)}/profile/json";
        var json = await FetchWithMirrorAsync(http, url, mirrorBase, ct);
        return JsonDefaults.Deserialize<VersionJson>(json)
               ?? throw new InvalidDataException("加载器 profile 解析失败");
    }

    private static async Task<string> FetchWithMirrorAsync(HttpClient http, string url,
        string? mirrorBase, CancellationToken ct)
    {
        var mirror = mirrorBase is null ? null : MirrorUrls.TryRewrite(url, mirrorBase);
        Exception? last = null;
        foreach (var candidate in mirror is null ? new[] { url } : new[] { url, mirror })
        {
            try
            {
                using var resp = await http.GetAsync(candidate, ct);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsStringAsync(ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { last = ex; }
        }
        throw last ?? new HttpRequestException("获取加载器元数据失败");
    }

    private sealed class LoaderVersionEntry
    {
        [JsonPropertyName("loader")] public LoaderMetaEntry Loader { get; set; } = new();
    }
}

// ---------------- Forge / NeoForge (1.13+) installer ----------------

public sealed class ForgeInstallProfile
{
    [JsonPropertyName("profile")] public string? Profile { get; set; }
    [JsonPropertyName("version")] public string? Version { get; set; }
    [JsonPropertyName("json")] public string Json { get; set; } = "";
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("data")] public Dictionary<string, ForgeDataValue> Data { get; set; } = new();
    [JsonPropertyName("processors")] public List<ForgeProcessor> Processors { get; set; } = new();
    [JsonPropertyName("libraries")] public List<Library> Libraries { get; set; } = new();
}

public sealed class ForgeDataValue
{
    [JsonPropertyName("client")] public string Client { get; set; } = "";
    [JsonPropertyName("server")] public string Server { get; set; } = "";
}

public sealed class ForgeProcessor
{
    [JsonPropertyName("sides")] public List<string>? Sides { get; set; }
    [JsonPropertyName("jar")] public string Jar { get; set; } = "";
    [JsonPropertyName("classpath")] public List<string> Classpath { get; set; } = new();
    [JsonPropertyName("args")] public List<string> Args { get; set; } = new();
    [JsonPropertyName("outputs")] public Dictionary<string, string>? Outputs { get; set; }
}

public sealed class ForgeInstallPlan
{
    public required VersionJson VersionJson { get; init; }
    public required string VersionJsonId { get; init; }
    public required List<Library> ExtraLibraries { get; init; }
    public required List<ForgeProcessor> ClientProcessors { get; init; }
    public required Dictionary<string, string> DataValues { get; init; }
}

/// <summary>Parses a Forge/NeoForge installer jar into an install plan.</summary>
public static class ForgeInstallerParser
{
    public static async Task<ForgeInstallPlan> ParseAsync(string installerJarPath,
        string minecraftJarPath, string librariesRoot, string extractRoot, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(installerJarPath);
        var profileEntry = zip.GetEntry("install_profile.json")
            ?? throw new InvalidDataException("安装器中缺少 install_profile.json —— 可能是 1.12 及更早的旧格式，暂不支持。");
        ForgeInstallProfile profile;
        await using (var s = profileEntry.Open())
            profile = await JsonDefaults.DeserializeAsync<ForgeInstallProfile>(s, ct)
                      ?? throw new InvalidDataException("install_profile.json 解析失败");

        var versionEntryName = profile.Json.TrimStart('/');
        var versionEntry = zip.GetEntry(versionEntryName)
            ?? throw new InvalidDataException($"安装器中缺少版本 json: {versionEntryName}");
        VersionJson versionJson;
        await using (var s = versionEntry.Open())
            versionJson = await JsonDefaults.DeserializeAsync<VersionJson>(s, ct)
                          ?? throw new InvalidDataException("嵌入版本 json 解析失败");

        // Data values: [maven] resolves inside LIBRARY_DIR, /path extracts from the
        // installer jar, {VAR} references another value, 'literal' stays literal.
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SIDE"] = "client",
            ["MINECRAFT_JAR"] = minecraftJarPath,
            ["ROOT"] = extractRoot,
            ["INSTALLER"] = installerJarPath,
            ["LIBRARY_DIR"] = librariesRoot,
        };

        string ResolveToken(string raw)
        {
            if (raw.Length >= 2 && raw.StartsWith('{') && raw.EndsWith('}'))
            {
                var key = raw[1..^1];
                if (!values.TryGetValue(key, out var v))
                    throw new InvalidDataException($"install_profile 引用了未知变量 {raw}");
                return v;
            }
            if (raw.StartsWith('[') && raw.EndsWith(']'))
            {
                var path = VersionResolver.MavenCoordinateToPath(raw[1..^1])
                           ?? throw new InvalidDataException($"无法解析 maven 坐标 {raw}");
                return Path.Combine(librariesRoot, path.Replace('/', Path.DirectorySeparatorChar));
            }
            if (raw.StartsWith('/'))
            {
                var entry = zip.GetEntry(raw.TrimStart('/'))
                            ?? throw new InvalidDataException($"安装器中缺少文件 {raw}");
                var dest = Path.Combine(extractRoot, raw.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                if (!File.Exists(dest))
                    entry.ExtractToFile(dest, overwrite: true);
                return dest;
            }
            if (raw.Length >= 2 && raw.StartsWith('\'') && raw.EndsWith('\''))
                return raw[1..^1];
            return raw;
        }

        // Forge data values may themselves reference {VAR}s.
        foreach (var (key, value) in profile.Data)
            values[key] = ResolveToken(value.Client);
        // Re-resolve in case ordering produced forward references.
        var keys = values.Keys.ToList();
        foreach (var key in keys)
        {
            var v = values[key];
            if (v.StartsWith('{') && v.EndsWith('}'))
                values[key] = ResolveToken(v);
        }

        var clientProcessors = profile.Processors
            .Where(p => p.Sides is null || p.Sides.Count == 0 ||
                        p.Sides.Any(s => s.Equals("client", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        return new ForgeInstallPlan
        {
            VersionJson = versionJson,
            VersionJsonId = versionJson.Id ?? profile.Version ?? throw new InvalidDataException("profile 缺少版本 id"),
            ExtraLibraries = profile.Libraries,
            ClientProcessors = clientProcessors,
            DataValues = values,
        };
    }

    /// <summary>Resolves processor args against the data table.</summary>
    public static List<string> ResolveProcessorArgs(ForgeProcessor processor, IReadOnlyDictionary<string, string> values,
        string librariesRoot)
    {
        return processor.Args.Select(a =>
        {
            if (a.Length >= 2 && a.StartsWith('{') && a.EndsWith('}'))
                return values.TryGetValue(a[1..^1], out var v) ? v : a;
            if (a.StartsWith('[') && a.EndsWith(']'))
            {
                var path = VersionResolver.MavenCoordinateToPath(a[1..^1]);
                if (path is not null)
                    return Path.Combine(librariesRoot, path.Replace('/', Path.DirectorySeparatorChar));
            }
            if (a.Length >= 2 && a.StartsWith('\'') && a.EndsWith('\''))
                return a[1..^1];
            return a;
        }).ToList();
    }
}
