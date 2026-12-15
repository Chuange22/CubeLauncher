using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace CubeLauncher.App.Views;

/// <summary>
/// 社区资源图标的内存缓存加载器：只接受 https，限制并发与体积，解码到小尺寸，
/// 失败返回 null（卡片回落到首字母占位，不报错）。
/// </summary>
public static class IconCache
{
    private const int MaxBytes = 2 * 1024 * 1024;
    private const int MaxEntries = 600;
    private const int MaxDiskFiles = 1200;

    /// <summary>单个图标的超时。共用客户端是 60 秒，一个卡住的 CDN 请求会把并发名额占满。</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Cache = new();
    private static readonly SemaphoreSlim Gate = new(12);
    private static int _pruned;

    public static HttpClient? Http { get; set; }

    /// <summary>图标磁盘缓存目录。设了之后第二启动就不再重新下载。</summary>
    public static string? CacheDir { get; set; }

    public static Task<Bitmap?> GetAsync(string url)
    {
        if (Http is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return Task.FromResult<Bitmap?>(null);
        if (Cache.Count > MaxEntries) Cache.Clear();
        return Cache.GetOrAdd(url, LoadAsync);
    }

    private static async Task<Bitmap?> LoadAsync(string url)
    {
        var file = DiskPath(url);

        // 1) 磁盘缓存命中：不占并发名额，启动后第一屏就能立刻出图
        var bytes = await ReadDiskAsync(file);

        // 2) 没缓存才下载，并限制并发与超时
        if (bytes is null)
        {
            await Gate.WaitAsync();
            try
            {
                bytes = await DownloadAsync(url);
            }
            finally
            {
                Gate.Release();
            }
            if (bytes is not null) _ = WriteDiskAsync(file, bytes);
        }

        if (bytes is null) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            return Bitmap.DecodeToWidth(ms, 96);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<byte[]?> DownloadAsync(string url)
    {
        try
        {
            using var cts = new CancellationTokenSource(Timeout);
            using var response = await Http!.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!response.IsSuccessStatusCode) return null;
            if (response.Content.Headers.ContentLength is > MaxBytes) return null;
            var bytes = await response.Content.ReadAsByteArrayAsync(cts.Token);
            return bytes.Length > MaxBytes ? null : bytes;
        }
        catch
        {
            return null; // 网络/超时/解码失败都只是没有图标
        }
    }

    private static string? DiskPath(string url)
    {
        if (CacheDir is null) return null;
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(url)))[..32];
        return Path.Combine(CacheDir, hash + ".img");
    }

    private static async Task<byte[]?> ReadDiskAsync(string? file)
    {
        if (file is null || !File.Exists(file)) return null;
        try
        {
            return await File.ReadAllBytesAsync(file);
        }
        catch
        {
            return null;
        }
    }

    private static async Task WriteDiskAsync(string? file, byte[] bytes)
    {
        if (file is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, bytes);
            PruneDisk();
        }
        catch
        {
            // 写不进缓存不影响显示
        }
    }

    /// <summary>缓存文件太多时删掉最旧的一半，避免无限膨胀。</summary>
    private static void PruneDisk()
    {
        if (Interlocked.Exchange(ref _pruned, 1) == 1) return;
        try
        {
            var dir = new DirectoryInfo(CacheDir!);
            var files = dir.GetFiles("*.img");
            if (files.Length <= MaxDiskFiles) return;
            foreach (var old in files.OrderBy(f => f.LastWriteTimeUtc).Take(files.Length - MaxDiskFiles / 2))
            {
                try { old.Delete(); } catch { }
            }
        }
        catch
        {
            // 清理失败可以忽略
        }
    }
}

/// <summary>绑定 Url 即异步显示远程图标；换 Url 时先清空，避免复用控件时闪出上一张图。</summary>
public sealed class RemoteImage : Image
{
    public static readonly StyledProperty<string?> UrlProperty =
        AvaloniaProperty.Register<RemoteImage, string?>(nameof(Url));

    static RemoteImage()
    {
        UrlProperty.Changed.AddClassHandler<RemoteImage>((x, e) => x.OnUrlChanged(e.NewValue as string));
    }

    protected override Type StyleKeyOverride => typeof(Image);

    public string? Url
    {
        get => GetValue(UrlProperty);
        set => SetValue(UrlProperty, value);
    }

    private async void OnUrlChanged(string? url)
    {
        Source = null;
        if (string.IsNullOrWhiteSpace(url)) return;
        var bitmap = await IconCache.GetAsync(url);
        // 加载期间 Url 可能又变了
        if (bitmap is not null && Url == url) Dispatcher.UIThread.Post(() => Source = bitmap);
    }
}
