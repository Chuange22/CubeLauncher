using System.Net;
using System.Text;
using CubeLauncher.Core;
using Xunit;

namespace CubeLauncher.Core.Tests;

public class TransportFallbackHandlerTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public int Calls { get; private set; }
        public HttpMethod? LastMethod { get; private set; }
        public Uri? LastUri { get; private set; }
        public string? LastBody { get; private set; }

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            LastMethod = request.Method;
            LastUri = request.RequestUri;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return _respond(request);
        }
    }

    [Fact]
    public async Task Fallback_is_used_when_primary_fails_at_tls_level()
    {
        var primary = new StubHandler(_ => throw new HttpRequestException("The SSL connection could not be established"));
        var fallback = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("ok"),
        });
        using var http = new HttpClient(new TransportFallbackHandler(primary, fallback));

        var response = await http.GetAsync("https://example.test/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, primary.Calls);
        Assert.Equal(1, fallback.Calls);
    }

    [Fact]
    public async Task Successful_primary_never_touches_the_fallback()
    {
        var primary = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var fallback = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var http = new HttpClient(new TransportFallbackHandler(primary, fallback));

        await http.GetAsync("https://example.test/");

        Assert.Equal(1, primary.Calls);
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task Post_body_and_content_headers_survive_the_retry()
    {
        var primary = new StubHandler(_ => throw new HttpRequestException("unexpected EOF"));
        var fallback = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = new HttpClient(new TransportFallbackHandler(primary, fallback));

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://example.test/token")
        {
            Content = new StringContent("grant_type=refresh_token&refresh_token=abc", Encoding.UTF8, "application/x-www-form-urlencoded"),
        };
        request.Headers.TryAddWithoutValidation("Accept", "application/json");

        await http.SendAsync(request);

        Assert.Equal(HttpMethod.Post, fallback.LastMethod);
        Assert.Equal("https://example.test/token", fallback.LastUri?.ToString());
        Assert.Equal("grant_type=refresh_token&refresh_token=abc", fallback.LastBody);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_retried()
    {
        var primary = new StubHandler(_ => throw new OperationCanceledException());
        var fallback = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = new HttpClient(new TransportFallbackHandler(primary, fallback));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => http.GetAsync("https://example.test/", cts.Token));
        Assert.Equal(0, fallback.Calls);
    }
}
