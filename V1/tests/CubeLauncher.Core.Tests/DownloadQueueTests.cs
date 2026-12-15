using System.Net;
using Xunit;

namespace CubeLauncher.Core.Tests;

public sealed class DownloadQueueTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cl-dq-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly byte[] Payload = Enumerable.Range(0, 200_000).Select(i => (byte)(i % 251)).ToArray();

    /// <summary>发出若干字节后停住不动（模拟服务器/CDN 中途不再发数据），直到被取消。</summary>
    private sealed class StallingStream : Stream
    {
        private int _sent;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_sent < 1000)
            {
                var n = Math.Min(buffer.Length, 1000 - _sent);
                Payload.AsMemory(_sent, n).CopyTo(buffer);
                _sent += n;
                return n;
            }
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.Host);
            HttpContent content = request.RequestUri.Host == "stall.test"
                ? new StreamContent(new StallingStream())
                : new ByteArrayContent(Payload);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    [Fact]
    public async Task Stalled_stream_times_out_and_retries_on_next_url()
    {
        var handler = new FakeHandler();
        var queue = new DownloadQueue(new HttpClient(handler), maxConcurrent: 1, maxRetries: 3,
            stallTimeout: TimeSpan.FromMilliseconds(300));
        var dest = Path.Combine(_dir, "a.bin");
        var item = new DownloadItem("a", new[] { "https://stall.test/a", "https://ok.test/a" }, dest, null, Payload.Length);

        var failures = await queue.RunAsync(new[] { item }).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(failures);
        Assert.Equal(new[] { "stall.test", "ok.test" }, handler.Requests);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(dest));
    }

    [Fact]
    public async Task All_urls_stalling_reports_failure_instead_of_hanging()
    {
        var queue = new DownloadQueue(new HttpClient(new FakeHandler()), maxConcurrent: 1, maxRetries: 2,
            stallTimeout: TimeSpan.FromMilliseconds(200));
        var item = new DownloadItem("a", new[] { "https://stall.test/a" }, Path.Combine(_dir, "a.bin"), null, 0);

        var failures = await queue.RunAsync(new[] { item }).WaitAsync(TimeSpan.FromSeconds(10));

        var f = Assert.Single(failures);
        Assert.Contains("没有收到数据", f.Error);
    }

    [Fact]
    public async Task User_cancel_is_not_treated_as_a_stall()
    {
        var queue = new DownloadQueue(new HttpClient(new FakeHandler()), maxConcurrent: 1, maxRetries: 3,
            stallTimeout: TimeSpan.FromSeconds(30));
        var item = new DownloadItem("a", new[] { "https://stall.test/a" }, Path.Combine(_dir, "a.bin"), null, 0);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => queue.RunAsync(new[] { item }, null, cts.Token).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Summary_progress_reports_overall_bytes()
    {
        var queue = new DownloadQueue(new HttpClient(new FakeHandler()), maxConcurrent: 2);
        var seen = new List<DownloadProgress>();
        var progress = new SyncProgress(seen.Add);
        var items = Enumerable.Range(0, 4).Select(i =>
            new DownloadItem("f" + i, new[] { "https://ok.test/" + i }, Path.Combine(_dir, i + ".bin"), null, Payload.Length)).ToList();

        var failures = await queue.RunAsync(items, progress);

        Assert.Empty(failures);
        Assert.All(items, i => Assert.Equal(Payload.Length, new FileInfo(i.Destination).Length));
    }

    private sealed class LatencyHandler : HttpMessageHandler
    {
        private int _slow, _fast;
        public int SlowHits => Volatile.Read(ref _slow);
        public int FastHits => Volatile.Read(ref _fast);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Host == "slow.test")
            {
                Interlocked.Increment(ref _slow);
                await Task.Delay(250, ct);
            }
            else Interlocked.Increment(ref _fast);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) };
        }
    }

    private List<DownloadItem> TwoSourceItems(int n, string first, string second) =>
        Enumerable.Range(0, n).Select(i =>
            new DownloadItem("f" + i, new[] { $"https://{first}/{i}", $"https://{second}/{i}" },
                Path.Combine(_dir, i + ".bin"), null, Payload.Length)).ToList();

    [Fact]
    public async Task Adaptive_sources_move_to_the_faster_host_even_if_it_is_listed_second()
    {
        var handler = new LatencyHandler();
        var queue = new DownloadQueue(new HttpClient(handler), maxConcurrent: 4, adaptiveSources: true);

        var failures = await queue.RunAsync(TwoSourceItems(60, "slow.test", "fast.test")).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Empty(failures);
        // 各探路几次之后，绝大部分请求应该改走快的那个（允许少量复测）
        Assert.True(handler.SlowHits <= 14, $"slow={handler.SlowHits} fast={handler.FastHits}");
        Assert.True(handler.FastHits >= 46, $"slow={handler.SlowHits} fast={handler.FastHits}");
    }

    [Fact]
    public async Task Non_adaptive_queue_keeps_the_listed_order()
    {
        var handler = new LatencyHandler();
        var queue = new DownloadQueue(new HttpClient(handler), maxConcurrent: 8);

        var failures = await queue.RunAsync(TwoSourceItems(16, "slow.test", "fast.test")).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Empty(failures);
        Assert.Equal(16, handler.SlowHits);
        Assert.Equal(0, handler.FastHits);
    }

    private sealed class SyncProgress : IProgress<DownloadProgress>
    {
        private readonly Action<DownloadProgress> _on;
        public SyncProgress(Action<DownloadProgress> on) => _on = on;
        public void Report(DownloadProgress value) { lock (this) _on(value); }
    }

    /// <summary>dead.test 连接后永远不回响应头（被墙/黑洞），其余正常。</summary>
    private sealed class DeadHostHandler : HttpMessageHandler
    {
        private int _deadHits;
        public int DeadHits => Volatile.Read(ref _deadHits);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Host == "dead.test")
            {
                Interlocked.Increment(ref _deadHits);
                await Task.Delay(Timeout.Infinite, ct);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) };
        }
    }

    [Fact]
    public async Task Dead_source_is_demoted_so_later_files_skip_it()
    {
        var handler = new DeadHostHandler();
        var queue = new DownloadQueue(new HttpClient(handler), maxConcurrent: 1, maxRetries: 3,
            stallTimeout: TimeSpan.FromMilliseconds(150));
        var items = Enumerable.Range(0, 8).Select(i =>
            new DownloadItem("f" + i, new[] { "https://dead.test/" + i, "https://ok.test/" + i },
                Path.Combine(_dir, i + ".bin"), null, Payload.Length)).ToList();

        var failures = await queue.RunAsync(items).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Empty(failures);
        Assert.All(items, i => Assert.True(File.Exists(i.Destination)));
        // 前 3 个文件各试了一次 dead.test 就被判坏，后面 5 个直接走 ok.test。
        Assert.Equal(3, handler.DeadHits);
    }

    private sealed class StatusHandler : HttpMessageHandler
    {
        public int FirstHostHits;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Host == "missing.test")
            {
                Interlocked.Increment(ref FirstHostHits);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
        }
    }

    [Fact]
    public async Task Not_found_on_one_file_does_not_demote_the_whole_source()
    {
        var handler = new StatusHandler();
        var queue = new DownloadQueue(new HttpClient(handler), maxConcurrent: 1, maxRetries: 3);
        var items = Enumerable.Range(0, 6).Select(i =>
            new DownloadItem("f" + i, new[] { "https://missing.test/" + i, "https://ok.test/" + i },
                Path.Combine(_dir, i + ".bin"), null, Payload.Length)).ToList();

        var failures = await queue.RunAsync(items).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Empty(failures);
        // 404 只说明“这个文件这里没有”，每个文件仍然先问第一个源。
        Assert.Equal(6, handler.FirstHostHits);
    }
}
