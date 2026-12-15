using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace CubeLauncher.Core;

/// <summary>
/// DoH（DNS over HTTPS）解析：下载用到的域名优先走 HTTPS 查询，
/// 绕开可能被污染或很慢的系统 DNS。任何失败都静默回落到系统解析，绝不阻断下载。
///
/// 之所以接在 <see cref="SocketsHttpHandler.ConnectCallback"/> 上，是因为这样只换“查地址”这一步，
/// 后面的 TLS、HTTP/2、重定向、连接复用全都保持原样，不会影响已有的下载逻辑。
/// </summary>
public sealed class DohResolver
{
    /// <summary>Cloudflare：直接用 IP 访问，不需要先解析自己。</summary>
    public const string CloudflareEndpoint = "https://1.1.1.1/dns-query";

    /// <summary>阿里公共 DNS：国内访问快，作为第二选择。</summary>
    public const string AliDnsEndpoint = "https://dns.alidns.com/resolve";

    private const int TypeA = 1;
    private const int TypeAaaa = 28;

    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MinTtl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxTtl = TimeSpan.FromMinutes(10);

    /// <summary>设置页的开关。按连接生效，改完立刻管用，不需要重启。</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>
    /// 可选的磁盘缓存文件。域名解析结果存下来，下次启动直接命中，
    /// 省掉每个新域名的 DoH 往返（换页面时那几百毫秒的空白多半是它）。
    /// </summary>
    public static string? CacheFile { get; set; }

    private const int MaxDiskEntries = 64;

    private sealed record Entry(IPAddress[] Addresses, DateTimeOffset ExpiresAt);

    private sealed record CacheDto(string[] Addresses, long ExpiresAtUnix);

    private readonly string[] _endpoints;
    private readonly ConcurrentDictionary<string, Entry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HttpClient _http;
    private readonly object _loadGate = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private bool _loaded;

    public DohResolver(HttpClient? http = null, params string[] endpoints)
    {
        _endpoints = endpoints.Length > 0 ? endpoints : new[] { CloudflareEndpoint, AliDnsEndpoint };
        if (http is not null)
        {
            _http = http;
            return;
        }
        // 查 DNS 本身要用系统解析（Cloudflare 是 IP，阿里是域名），所以这里绝不能复用被接管的那条连接链。
        _http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = QueryTimeout,
        })
        {
            Timeout = QueryTimeout,
        };
    }

    /// <summary>给 SocketsHttpHandler 用的连接回调：先查 DoH，查不到再交回系统。</summary>
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = await ResolveAsync(endpoint.Host, ct);

        // IPv4 优先：不少网络是「有 IPv6 地址但走不通」，先连 v4 成功率最高。
        var ordered = addresses
            .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ToArray();

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(ordered, endpoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch when (!ct.IsCancellationRequested && ordered.Length > 0)
        {
            // 解析出来的地址一个都连不上（典型：只拿到 IPv6，而这台机器没有 IPv6 出口）。
            // 丢掉这条缓存，改用系统解析重试一次，绝不让一份坏缓存把网络堵死。
            socket.Dispose();
            _cache.TryRemove(endpoint.Host, out _);
            PersistAsync();

            var fallback = await SystemResolveAsync(endpoint.Host, ct);
            var retry = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await retry.ConnectAsync(fallback, endpoint.Port, ct);
                return new NetworkStream(retry, ownsSocket: true);
            }
            catch
            {
                retry.Dispose();
                throw;
            }
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>把主机名解析成地址。已是 IP 直接返回；DoH 全部失败时回落到系统解析。</summary>
    public async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal)) return new[] { literal };
        if (string.IsNullOrWhiteSpace(host)) return Array.Empty<IPAddress>();

        if (!Enabled) return await SystemResolveAsync(host, ct);

        LoadDiskCacheOnce();

        if (_cache.TryGetValue(host, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
            return cached.Addresses;

        var resolved = await TryDohAsync(host, ct);
        if (resolved.Length > 0) return resolved;

        // DoH 没结果（断网、被墙、接口改了）：退回系统解析，下载照常。
        return await SystemResolveAsync(host, ct);
    }

    /// <summary>
    /// 并发问所有接口，谁先给出记录就用谁。
    /// 之前是挨个试：Cloudflare 在很多网络里根本连不通，等于每个新域名都白等一次超时。
    /// </summary>
    private async Task<IPAddress[]> TryDohAsync(string host, CancellationToken ct)
    {
        var pending = new List<Task<(IPAddress[] Addresses, TimeSpan Ttl)>>();
        foreach (var endpoint in _endpoints)
        {
            pending.Add(QueryAsync(endpoint, host, TypeA, ct));
            pending.Add(QueryAsync(endpoint, host, TypeAaaa, ct));
        }

        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending);
            pending.Remove(done);

            var (addresses, ttl) = await done;
            if (addresses.Length == 0) continue;

            var life = ttl < MinTtl ? MinTtl : ttl > MaxTtl ? MaxTtl : ttl;
            _cache[host] = new Entry(addresses, DateTimeOffset.UtcNow + life);
            PersistAsync();
            return addresses;
        }
        return Array.Empty<IPAddress>();
    }

    private void LoadDiskCacheOnce()
    {
        if (_loaded) return;
        lock (_loadGate)
        {
            if (_loaded) return;
            _loaded = true;

            var path = CacheFile;
            if (string.IsNullOrEmpty(path)) return;

            var now = DateTimeOffset.UtcNow;
            foreach (var item in ReadCacheFile(path))
            {
                if (item.ExpiresAt <= now) continue;
                _cache[item.Host] = new Entry(item.Addresses, item.ExpiresAt);
            }
        }
    }

    private void PersistAsync()
    {
        var path = CacheFile;
        if (string.IsNullOrEmpty(path)) return;

        // 写盘放到后台，绝不挡连接；同一时刻只允许一个写入者，抢不到就直接跳过。
        _ = Task.Run(async () =>
        {
            if (!await _saveGate.WaitAsync(0).ConfigureAwait(false)) return;
            try
            {
                var now = DateTimeOffset.UtcNow;
                var items = _cache
                    .Where(kv => kv.Value.ExpiresAt > now)
                    .OrderByDescending(kv => kv.Value.ExpiresAt)
                    .Take(MaxDiskEntries)
                    .Select(kv => (kv.Key, kv.Value.Addresses, kv.Value.ExpiresAt))
                    .ToList();
                WriteCacheFile(path, items);
            }
            finally
            {
                _saveGate.Release();
            }
        });
    }

    /// <summary>读磁盘缓存。文件不存在、内容坏掉、字段缺一律跳过，不影响下载。</summary>
    public static List<(string Host, IPAddress[] Addresses, DateTimeOffset ExpiresAt)> ReadCacheFile(string path)
    {
        var result = new List<(string, IPAddress[], DateTimeOffset)>();
        try
        {
            if (!File.Exists(path)) return result;
            var map = JsonSerializer.Deserialize<Dictionary<string, CacheDto>>(File.ReadAllText(path));
            if (map is null) return result;

            foreach (var (host, dto) in map)
            {
                if (string.IsNullOrWhiteSpace(host) || dto?.Addresses is null || dto.Addresses.Length == 0) continue;

                var addresses = new List<IPAddress>();
                foreach (var text in dto.Addresses)
                {
                    if (IPAddress.TryParse(text, out var ip) && !addresses.Contains(ip)) addresses.Add(ip);
                }
                if (addresses.Count == 0) continue;

                result.Add((host, addresses.ToArray(), DateTimeOffset.FromUnixTimeSeconds(dto.ExpiresAtUnix)));
            }
        }
        catch
        {
            // 缓存坏了等于没有缓存
        }
        return result;
    }

    /// <summary>写磁盘缓存。先写临时文件再替换，避免写到一半断电留下半个 JSON。</summary>
    public static void WriteCacheFile(
        string path, IEnumerable<(string Host, IPAddress[] Addresses, DateTimeOffset ExpiresAt)> items)
    {
        try
        {
            var map = new Dictionary<string, CacheDto>(StringComparer.OrdinalIgnoreCase);
            foreach (var (host, addresses, expiresAt) in items)
            {
                if (string.IsNullOrWhiteSpace(host) || addresses.Length == 0) continue;
                map[host] = new CacheDto(addresses.Select(a => a.ToString()).ToArray(), expiresAt.ToUnixTimeSeconds());
            }

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(map));
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            // 写不进去也无所谓，下次照样现场查
        }
    }

    private async Task<(IPAddress[] Addresses, TimeSpan Ttl)> QueryAsync(string endpoint, string host,
        int type, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(QueryTimeout);
            var url = $"{endpoint}?name={Uri.EscapeDataString(host)}&type={(type == TypeA ? "A" : "AAAA")}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "application/dns-json");
            using var response = await _http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode) return (Array.Empty<IPAddress>(), MinTtl);
            var json = await response.Content.ReadAsStringAsync(timeout.Token);
            return ParseAnswer(json, type);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return (Array.Empty<IPAddress>(), MinTtl);
        }
    }

    private static async Task<IPAddress[]> SystemResolveAsync(string host, CancellationToken ct)
    {
        try
        {
            return await Dns.GetHostAddressesAsync(host, ct);
        }
        catch
        {
            return Array.Empty<IPAddress>();
        }
    }

    /// <summary>
    /// 解析 DoH 的 JSON 响应（Cloudflare 与阿里云格式一致）。
    /// 只取类型匹配且确实是合法 IP 的记录，逐条校验，避免把 CNAME 之类混进来。
    /// </summary>
    public static (IPAddress[] Addresses, TimeSpan Ttl) ParseAnswer(string json, int type)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // Status 非 0 表示 NXDOMAIN / SERVFAIL 等，当作没有结果
            if (root.TryGetProperty("Status", out var status) && status.TryGetInt32(out var code) && code != 0)
                return (Array.Empty<IPAddress>(), MinTtl);

            if (!root.TryGetProperty("Answer", out var answer) || answer.ValueKind != JsonValueKind.Array)
                return (Array.Empty<IPAddress>(), MinTtl);

            var list = new List<IPAddress>();
            var ttl = MinTtl;

            foreach (var item in answer.EnumerateArray())
            {
                if (!item.TryGetProperty("type", out var t) || !t.TryGetInt32(out var recordType)) continue;
                if (recordType != type) continue;
                if (!item.TryGetProperty("data", out var data)) continue;
                if (!IPAddress.TryParse(data.GetString(), out var ip)) continue;

                // 查 A 时不该收到 IPv6，反之亦然；NetworkToHostOrder 式的误判在这里直接排除
                var isV6 = ip.AddressFamily == AddressFamily.InterNetworkV6;
                if (type == TypeA && isV6) continue;
                if (type == TypeAaaa && !isV6) continue;

                if (!list.Contains(ip)) list.Add(ip);

                if (item.TryGetProperty("TTL", out var ttlElement) && ttlElement.TryGetInt32(out var seconds) && seconds > 0)
                {
                    var candidate = TimeSpan.FromSeconds(seconds);
                    if (candidate < ttl || ttl == MinTtl) ttl = candidate;
                }
            }

            return (list.ToArray(), ttl);
        }
        catch
        {
            return (Array.Empty<IPAddress>(), MinTtl);
        }
    }
}
