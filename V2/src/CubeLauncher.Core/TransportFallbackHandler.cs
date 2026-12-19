using System.IO;
using System.Net.Http;

namespace CubeLauncher.Core;

/// <summary>
/// 双通道 HTTP：先用主通道发请求，网络层失败（TLS 被掐、连接被重置、超时）时，
/// 自动换备用通道重试一次（会重新构造请求，POST 正文原样重放）。
///
/// 为什么需要它：用户开了加速器/系统代理时，代理节点经常把 Xbox Live、Minecraft
/// 这些域名的 TLS 连接中途掐断（错误是 "The SSL connection could not be established /
/// unexpected EOF"），但同一台机器直连其实完全通。反过来在企业网络里代理是唯一出口。
/// 两条通道互为备份，哪条能通走哪条。
/// </summary>
public sealed class TransportFallbackHandler : DelegatingHandler
{
    private readonly HttpMessageInvoker _fallback;

    public TransportFallbackHandler(HttpMessageHandler primary, HttpMessageHandler fallback) : base(primary)
    {
        _fallback = new HttpMessageInvoker(fallback, disposeHandler: true);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // 先把正文拷出来：重试时原始 request 的 Content 可能已经被消费。
        byte[]? body = null;
        if (request.Content is not null)
            body = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsTransportFailure(ex))
        {
            _ = ex;
            var retry = Clone(request, body);
            return await _fallback.SendAsync(retry, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsTransportFailure(Exception ex) =>
        ex is HttpRequestException or OperationCanceledException or IOException;

    private static HttpRequestMessage Clone(HttpRequestMessage request, byte[]? body)
    {
        var copy = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version,
            VersionPolicy = request.VersionPolicy,
        };

        foreach (var header in request.Headers)
            copy.Headers.TryAddWithoutValidation(header.Key, header.Value);

        if (body is not null)
        {
            copy.Content = new ByteArrayContent(body);
            if (request.Content is not null)
            {
                foreach (var header in request.Content.Headers)
                {
                    // Content-Length 由 ByteArrayContent 自己算，不重复带
                    if (string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                    copy.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }
        }

        foreach (var option in request.Options)
            copy.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);

        return copy;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _fallback.Dispose();
        base.Dispose(disposing);
    }
}
