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
    private const int MaxEntries = 400;
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Cache = new();
    private static readonly SemaphoreSlim Gate = new(6);

    public static HttpClient? Http { get; set; }

    public static Task<Bitmap?> GetAsync(string url)
    {
        if (Http is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return Task.FromResult<Bitmap?>(null);
        if (Cache.Count > MaxEntries) Cache.Clear();
        return Cache.GetOrAdd(url, LoadAsync);
    }

    private static async Task<Bitmap?> LoadAsync(string url)
    {
        await Gate.WaitAsync();
        try
        {
            using var response = await Http!.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode) return null;
            if (response.Content.Headers.ContentLength is > MaxBytes) return null;
            var bytes = await response.Content.ReadAsByteArrayAsync();
            if (bytes.Length > MaxBytes) return null;
            using var ms = new MemoryStream(bytes);
            return Bitmap.DecodeToWidth(ms, 96);
        }
        catch
        {
            return null; // 网络/解码失败都只是没有图标
        }
        finally
        {
            Gate.Release();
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
