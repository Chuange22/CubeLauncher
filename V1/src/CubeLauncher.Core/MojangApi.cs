namespace CubeLauncher.Core;

/// <summary>Fetch policy for manifest/version json and files. Auto = 官方与镜像都用，边下边测，哪个快用哪个。</summary>
public enum FetchSourcePolicy { OfficialOnly, MirrorOnly, OfficialThenMirror, Auto }

/// <summary>Mojang launchermeta / piston-meta endpoints.</summary>
public sealed class MojangApi
{
    public const string ManifestUrl =
        "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

    private readonly HttpClient _http;
    private readonly FetchSourcePolicy _policy;
    private readonly string _mirrorBase;

    public MojangApi(HttpClient http, FetchSourcePolicy policy = FetchSourcePolicy.OfficialThenMirror,
        string mirrorBase = MirrorUrls.DefaultMirrorBase)
    {
        _http = http;
        _policy = policy;
        _mirrorBase = mirrorBase;
    }

    public async Task<VersionManifest> GetManifestAsync(string? cachePath, CancellationToken ct = default)
    {
        var json = await FetchTextWithPolicyAsync(ManifestUrl, ct);
        if (cachePath is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            await File.WriteAllTextAsync(cachePath, json, ct);
        }
        return JsonDefaults.Deserialize<VersionManifest>(json)
               ?? throw new InvalidDataException("版本清单解析失败");
    }

    public async Task<VersionManifest> GetManifestOfflineOrOnlineAsync(string cachePath, CancellationToken ct = default)
    {
        try
        {
            return await GetManifestAsync(cachePath, ct);
        }
        catch (Exception) when (File.Exists(cachePath))
        {
            return JsonDefaults.Deserialize<VersionManifest>(await File.ReadAllTextAsync(cachePath, ct))
                   ?? throw new InvalidDataException("缓存的版本清单已损坏");
        }
    }

    public Task<VersionJson> GetVersionJsonAsync(string manifestUrl, CancellationToken ct = default) =>
        FetchJsonWithPolicyAsync<VersionJson>(manifestUrl, ct);

    public async Task<T> FetchJsonWithPolicyAsync<T>(string officialUrl, CancellationToken ct)
    {
        var text = await FetchTextWithPolicyAsync(officialUrl, ct);
        return JsonDefaults.Deserialize<T>(text)
               ?? throw new InvalidDataException($"解析失败: {officialUrl}");
    }

    public async Task<string> FetchTextWithPolicyAsync(string officialUrl, CancellationToken ct)
    {
        var mirror = MirrorUrls.TryRewrite(officialUrl, _mirrorBase);
        // 选“镜像”只是镜像优先：镜像会把请求转给它的各地节点，节点连不上时（如台湾节点）整个下载就卡死，
        // 所以官方永远留作最后的退路；只有明确选“官方”才不碰镜像。
        var order = (_policy, mirror) switch
        {
            (FetchSourcePolicy.OfficialOnly, _) => new[] { officialUrl },
            (_, null) => new[] { officialUrl },
            (FetchSourcePolicy.MirrorOnly, _) => new[] { mirror, officialUrl },
            _ => new[] { officialUrl, mirror },
        };

        Exception? last = null;
        for (var i = 0; i < order.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            // 还有备用地址时，前面的别等太久；最后一个才给足时间。
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (i < order.Length - 1) attemptCts.CancelAfter(AttemptTimeoutWithFallback);
            try
            {
                using var response = await _http.GetAsync(order[i], attemptCts.Token);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(attemptCts.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                last = ex is OperationCanceledException
                    ? new TimeoutException($"{AttemptTimeoutWithFallback.TotalSeconds:0} 秒内没有响应: {order[i]}")
                    : ex;
            }
        }
        throw last ?? new HttpRequestException("获取失败");
    }

    private static readonly TimeSpan AttemptTimeoutWithFallback = TimeSpan.FromSeconds(15);
}
