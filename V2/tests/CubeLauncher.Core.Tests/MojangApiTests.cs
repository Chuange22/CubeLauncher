using System.Net;
using Xunit;

namespace CubeLauncher.Core.Tests;

public sealed class MojangApiTests
{
    private const string OfficialUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

    /// <summary>镜像域名一律连接失败（模拟镜像转给了连不上的节点），官方正常返回。</summary>
    private sealed class MirrorDownHandler : HttpMessageHandler
    {
        public List<string> Hosts { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Hosts.Add(request.RequestUri!.Host);
            if (request.RequestUri.Host.Contains("bangbang93"))
                throw new HttpRequestException("连接尝试失败");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":1}") });
        }
    }

    [Fact]
    public async Task Mirror_only_still_falls_back_to_official_when_the_mirror_is_down()
    {
        var handler = new MirrorDownHandler();
        var api = new MojangApi(new HttpClient(handler), FetchSourcePolicy.MirrorOnly);

        var text = await api.FetchTextWithPolicyAsync(OfficialUrl, CancellationToken.None);

        Assert.Equal("{\"ok\":1}", text);
        Assert.Equal(new[] { "bmclapi2.bangbang93.com", "piston-meta.mojang.com" }, handler.Hosts);
    }

    [Fact]
    public async Task Official_only_never_touches_the_mirror()
    {
        var handler = new MirrorDownHandler();
        var api = new MojangApi(new HttpClient(handler), FetchSourcePolicy.OfficialOnly);

        await api.FetchTextWithPolicyAsync(OfficialUrl, CancellationToken.None);

        Assert.Equal(new[] { "piston-meta.mojang.com" }, handler.Hosts);
    }

    [Fact]
    public async Task Official_then_mirror_tries_official_first()
    {
        var handler = new MirrorDownHandler();
        var api = new MojangApi(new HttpClient(handler), FetchSourcePolicy.OfficialThenMirror);

        await api.FetchTextWithPolicyAsync(OfficialUrl, CancellationToken.None);

        Assert.Equal(new[] { "piston-meta.mojang.com" }, handler.Hosts);
    }

    [Fact]
    public async Task User_cancel_is_not_swallowed_by_the_fallback_loop()
    {
        var api = new MojangApi(new HttpClient(new MirrorDownHandler()), FetchSourcePolicy.MirrorOnly);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => api.FetchTextWithPolicyAsync(OfficialUrl, cts.Token));
    }
}
