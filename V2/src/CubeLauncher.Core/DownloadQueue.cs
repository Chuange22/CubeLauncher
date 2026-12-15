using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace CubeLauncher.Core;

public static class HashUtil
{
    public static async Task<string> Sha1OfFileAsync(string path, CancellationToken ct = default)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, true);
        var bytes = await SHA1.HashDataAsync(fs, ct);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}

public sealed record DownloadItem(
    string DisplayName,
    IReadOnlyList<string> Urls,   // ordered candidates: official first, mirror(s) after
    string Destination,
    string? Sha1 = null,
    long Size = 0);

public enum DownloadStage
{
    Pending, Downloading, Verifying, Done, Failed, SkippedExisting,
    /// <summary>每 0.5 秒一次的整体进度：Downloaded=累计字节，BytesPerSecond=整体速度，没有具体文件名。</summary>
    Summary,
}

public sealed record DownloadProgress(
    string DisplayName, DownloadStage Stage, long Downloaded, long Total,
    double BytesPerSecond, int CompletedItems, int TotalItems, string? Error = null);

/// <summary>
/// Bounded-concurrency downloader with retries, .part resume, sha1 verification
/// and optional global speed cap. UI threads only ever see progress events.
/// </summary>
public sealed class DownloadQueue
{
    private readonly HttpClient _http;
    private readonly int _maxConcurrent;
    private readonly int _maxRetries;
    private readonly long _maxBytesPerSecond; // 0 = unlimited
    private readonly TimeSpan _stallTimeout;
    private readonly bool _adaptive;
    private long _totalBytes;

    /// <param name="stallTimeout">
    /// 连接/等待数据的最长空窗。HttpClient.Timeout 只管到收到响应头，之后数据流停住会永远等下去，
    /// 所以每次读取都要重新计时；超时按失败处理，换下一个候选地址重试。
    /// </param>
    /// <param name="adaptiveSources">
    /// 一个文件有多个候选源时，不按给定顺序，而是边下边测：先各试几次，之后优先用实测更快的那个
    /// （偶尔还会回头测一下另一个，防止网络变化）。官方和镜像哪个快因网络而异，不该让用户去猜。
    /// </param>
    public DownloadQueue(HttpClient http, int maxConcurrent = 8, int maxRetries = 3,
        long maxBytesPerSecond = 0, TimeSpan? stallTimeout = null, bool adaptiveSources = false)
    {
        _stallTimeout = stallTimeout ?? TimeSpan.FromSeconds(20);
        _adaptive = adaptiveSources;
        _http = http;
        _maxConcurrent = Math.Max(1, maxConcurrent);
        _maxRetries = Math.Max(1, maxRetries);
        _maxBytesPerSecond = Math.Max(0, maxBytesPerSecond);
    }

    public async Task<IReadOnlyList<(DownloadItem Item, string Error)>> RunAsync(
        IReadOnlyList<DownloadItem> items,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var failures = new ConcurrentBag<(DownloadItem, string)>();
        var queue = new ConcurrentQueue<DownloadItem>(items);
        var completed = 0;
        Interlocked.Exchange(ref _totalBytes, 0);

        async Task WorkerAsync()
        {
            while (queue.TryDequeue(out var item))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var status = await DownloadWithRetriesAsync(item, completed, items.Count, progress, ct);
                    if (status is not null)
                        failures.Add((item, status));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failures.Add((item, ex.Message));
                }
                finally
                {
                    Interlocked.Increment(ref completed);
                }
            }
        }

        using var tickCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ticker = progress is null ? Task.CompletedTask : Task.Run(async () =>
        {
            long lastBytes = 0;
            var lastTick = Environment.TickCount64;
            while (!tickCts.IsCancellationRequested)
            {
                try { await Task.Delay(500, tickCts.Token); }
                catch (OperationCanceledException) { break; }
                var now = Environment.TickCount64;
                var bytes = Interlocked.Read(ref _totalBytes);
                var speed = (bytes - lastBytes) * 1000.0 / Math.Max(1, now - lastTick);
                lastBytes = bytes;
                lastTick = now;
                progress.Report(new DownloadProgress("", DownloadStage.Summary, bytes, 0, speed,
                    Volatile.Read(ref completed), items.Count));
            }
        });

        try
        {
            var workers = Enumerable.Range(0, Math.Min(_maxConcurrent, Math.Max(1, items.Count)))
                .Select(_ => WorkerAsync()).ToArray();
            await Task.WhenAll(workers);
        }
        finally
        {
            tickCts.Cancel();
            await ticker;
        }
        return failures.ToList();
    }

    private async Task<string?> DownloadWithRetriesAsync(DownloadItem item, int completed, int total,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        // Already-present file: verify sha1 once and skip the transfer.
        if (File.Exists(item.Destination) && item.Sha1 is not null &&
            await VerifyAsync(item, ct))
        {
            progress?.Report(new DownloadProgress(item.DisplayName, DownloadStage.SkippedExisting,
                item.Size, item.Size, 0, completed, total));
            return null;
        }
        if (File.Exists(item.Destination) && item.Sha1 is null && item.Size > 0 &&
            new FileInfo(item.Destination).Length == item.Size)
        {
            return null;
        }

        string? lastError = null;
        var tried = new HashSet<string>(StringComparer.Ordinal);
        for (var attempt = 0; attempt < _maxRetries; attempt++)
        {
            // 每次重试都重新挑：别的文件刚把某个源判成坏的，或者测出另一个源更快，这个文件就直接用更好的。
            var url = PickSource(item.Urls, tried);
            // 还有别的源可换时，连接/等响应头别傻等 20 秒。
            var headerTimeout = item.Urls.Count > 1 && _stallTimeout > HeaderTimeoutWithFallback
                ? HeaderTimeoutWithFallback : _stallTimeout;
            var started = Environment.TickCount64;
            try
            {
                var bytes = await DownloadOnceAsync(url, item, completed, total, progress, headerTimeout, ct);
                EndAttempt(url, Environment.TickCount64 - started, bytes, failed: false);
                if (item.Sha1 is null || await VerifyAsync(item, ct))
                {
                    progress?.Report(new DownloadProgress(item.DisplayName, DownloadStage.Done,
                        item.Size, item.Size, 0, completed, total));
                    return null;
                }
                lastError = "sha1 校验失败";
                TryDelete(item.Destination);
            }
            catch (OperationCanceledException)
            {
                EndAttempt(url, 0, 0, failed: false, countSample: false); // 用户取消不算源的问题
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                EndAttempt(url, Environment.TickCount64 - started, 0, failed: IsSourceProblem(ex),
                    countSample: IsSourceProblem(ex));
            }
            // 稍等再换下一个地址重试，避免对着刚出问题的服务器连环请求。
            if (attempt < _maxRetries - 1) await Task.Delay(400 * (attempt + 1), ct);
        }
        return lastError ?? "下载失败";
    }

    // ---- 下载源选择：坏的往后排；开了 adaptive 时，按实测速度挑更快的 ----

    private const int DemoteAfterFailures = 3;   // 连续失败这么多次，这一轮里就把该源排到最后
    private const int ExploreQuota = 6;          // 每个源先各试这么多次，再比较快慢
    private const int RecheckEvery = 50;         // 之后每 50 次挑选，让第二名也试一次，防止网络变化
    private const int DecayAbove = 400;          // 样本太多就减半，让旧数据慢慢淡出
    private static readonly TimeSpan HeaderTimeoutWithFallback = TimeSpan.FromSeconds(10);

    private sealed class HostStat
    {
        public int Samples;
        public long Ms;
        public long Bytes;
        public int InFlight;
        public int Failures; // 连续失败
        public double Cost => Samples == 0 ? double.MaxValue : (double)Ms / Math.Max(1, Bytes); // 每字节耗时，越小越快
    }

    private readonly Dictionary<string, HostStat> _stats = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _statLock = new();
    private int _pickCalls;

    private static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;

    private HostStat StatFor(string host)
    {
        if (!_stats.TryGetValue(host, out var s)) _stats[host] = s = new HostStat();
        return s;
    }

    /// <summary>
    /// 挑这次要用的地址并登记“正在用”（挑选和登记在同一把锁里，几十个线程同时开跑时才不会全挤到同一个源上探路）。
    /// 优先没试过的；全试过一轮后从头再来。
    /// </summary>
    internal string PickSource(IReadOnlyList<string> urls, HashSet<string> tried)
    {
        if (urls.Count == 1)
        {
            lock (_statLock) StatFor(HostOf(urls[0])).InFlight++;
            return urls[0];
        }
        lock (_statLock)
        {
            var all = urls.Select((u, i) => (Url: u, Idx: i, S: StatFor(HostOf(u)))).ToList();
            var healthy = all.Where(x => x.S.Failures < DemoteAfterFailures).ToList();
            var bad = all.Where(x => x.S.Failures >= DemoteAfterFailures).ToList();

            List<(string Url, int Idx, HostStat S)> ordered;
            if (_adaptive && healthy.Count >= 2)
            {
                var explore = healthy.Where(x => x.S.Samples + x.S.InFlight < ExploreQuota)
                    .OrderBy(x => x.S.Samples + x.S.InFlight).ThenBy(x => x.Idx).Cast<(string, int, HostStat)?>()
                    .FirstOrDefault();
                ordered = healthy.OrderBy(x => x.S.Cost).ThenBy(x => x.Idx).ToList();
                if (explore is { } e)
                {
                    ordered.RemoveAll(x => x.Url == e.Item1);
                    ordered.Insert(0, (e.Item1, e.Item2, e.Item3));
                }
                else if (++_pickCalls % RecheckEvery == 0)
                {
                    (ordered[0], ordered[1]) = (ordered[1], ordered[0]);
                }
            }
            else
            {
                ordered = healthy; // 原有顺序
            }
            ordered.AddRange(bad);

            var chosen = ordered.FirstOrDefault(x => !tried.Contains(x.Url));
            if (chosen.Url is null)
            {
                tried.Clear();
                chosen = ordered[0];
            }
            tried.Add(chosen.Url);
            chosen.S.InFlight++;
            return chosen.Url;
        }
    }

    private void EndAttempt(string url, long elapsedMs, long bytes, bool failed, bool countSample = true)
    {
        lock (_statLock)
        {
            var s = StatFor(HostOf(url));
            s.InFlight = Math.Max(0, s.InFlight - 1);
            if (failed) s.Failures++;
            else if (countSample) s.Failures = 0;
            if (!countSample) return;
            s.Samples++;
            s.Ms += Math.Max(1, elapsedMs);
            s.Bytes += bytes;
            if (s.Samples > DecayAbove)
            {
                s.Samples /= 2;
                s.Ms /= 2;
                s.Bytes /= 2;
            }
        }
    }

    /// <summary>只有“这个源本身有问题”才算：404、校验失败是文件的问题，不该连累整个源。</summary>
    private static bool IsSourceProblem(Exception ex) => ex switch
    {
        TimeoutException => true,
        HttpRequestException h => h.StatusCode is null || (int)h.StatusCode >= 500,
        IOException => true,
        _ => false,
    };

    private async Task<long> DownloadOnceAsync(string url, DownloadItem item, int completed, int total,
        IProgress<DownloadProgress>? progress, TimeSpan headerTimeout, CancellationToken userCt)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(item.Destination)!);
        var partPath = item.Destination + ".part";
        long existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        if (File.Exists(item.Destination)) { File.Delete(item.Destination); existing = 0; }

        // 每收到一次数据就重新计时；超时会取消这个 token，下面再翻译成 TimeoutException。
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(userCt);
        stall.CancelAfter(headerTimeout);
        var ct = stall.Token;
        var gotHeaders = false;
        long bytesThisAttempt = 0;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (existing > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            stall.CancelAfter(_stallTimeout);
            gotHeaders = true;
            if (response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // 续传的残片和服务器文件对不上（比如文件已更新），丢掉残片，下一次重试从头来。
                TryDelete(partPath);
                throw new HttpRequestException($"416 续传位置无效，已丢弃残片: {url}", null, response.StatusCode);
            }
            if (!response.IsSuccessStatusCode &&
                response.StatusCode != System.Net.HttpStatusCode.PartialContent)
            {
                throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}: {url}",
                    null, response.StatusCode);
            }
            var resume = response.StatusCode == System.Net.HttpStatusCode.PartialContent && existing > 0;
            if (!resume) existing = 0;

            var totalBytes = (response.Content.Headers.ContentLength ?? 0) + existing;
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            var mode = resume ? FileMode.Append : FileMode.Create;
            await using (var sink = new FileStream(partPath, mode, FileAccess.Write, FileShare.None, 1 << 16, true))
            {
                var buffer = new byte[1 << 16];
                var downloaded = existing;
                var windowBytes = 0L;
                var windowStart = Environment.TickCount64;
                var throttleWindowStart = windowStart;
                var throttleBytes = 0L;

                while (true)
                {
                    var read = await source.ReadAsync(buffer, ct);
                    if (read == 0) break;
                    stall.CancelAfter(_stallTimeout);
                    await sink.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;
                    bytesThisAttempt = downloaded;
                    windowBytes += read;
                    throttleBytes += read;
                    Interlocked.Add(ref _totalBytes, read);

                    var now = Environment.TickCount64;
                    if (now - windowStart >= 400)
                    {
                        var speed = windowBytes * 1000.0 / Math.Max(1, now - windowStart);
                        progress?.Report(new DownloadProgress(item.DisplayName, DownloadStage.Downloading,
                            downloaded, Math.Max(totalBytes, item.Size), speed, completed, total));
                        windowBytes = 0;
                        windowStart = now;
                    }

                    if (_maxBytesPerSecond > 0)
                    {
                        var elapsedMs = Math.Max(1, now - throttleWindowStart);
                        var allowed = _maxBytesPerSecond * elapsedMs / 1000;
                        if (throttleBytes > allowed)
                        {
                            var delayMs = (int)((throttleBytes - allowed) * 1000 / _maxBytesPerSecond);
                            await Task.Delay(Math.Min(delayMs, 1000), ct);
                        }
                        if (now - throttleWindowStart > 4000)
                        {
                            throttleWindowStart = now;
                            throttleBytes = 0;
                        }
                    }
                }
            }
            File.Move(partPath, item.Destination, overwrite: true);
            return bytesThisAttempt;
        }
        catch (OperationCanceledException) when (!userCt.IsCancellationRequested)
        {
            // 不是用户取消，而是 stall 计时器触发：连不上或数据流停住了。
            throw new TimeoutException($"{(gotHeaders ? _stallTimeout : headerTimeout).TotalSeconds:0} 秒内没有收到数据: {url}");
        }
    }

    private async Task<bool> VerifyAsync(DownloadItem item, CancellationToken ct)
    {
        if (item.Sha1 is null) return true;
        if (!File.Exists(item.Destination)) return false;
        if (item.Size > 0 && new FileInfo(item.Destination).Length != item.Size) return false;
        var actual = await HashUtil.Sha1OfFileAsync(item.Destination, ct);
        return string.Equals(actual, item.Sha1, StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
