using System.Net;
using System.Text;
using Xunit;

namespace CubeLauncher.Core.Tests;

public class SkinTests
{
    /// <summary>造一个只有 PNG 头的最小文件（校验只看文件头）。</summary>
    private static byte[] PngHeader(int w, int h, int extra = 0)
    {
        var b = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };
        b.AddRange("IHDR"u8.ToArray());
        foreach (var n in new[] { w, h })
            b.AddRange(new[] { (byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n });
        b.AddRange(new byte[] { 8, 6, 0, 0, 0 });
        b.AddRange(new byte[extra]);
        return b.ToArray();
    }

    [Theory]
    [InlineData(64, 64, true)]
    [InlineData(64, 32, true)]
    [InlineData(128, 128, false)]
    [InlineData(64, 48, false)]
    [InlineData(32, 64, false)]
    public void Validate_accepts_only_standard_sizes(int w, int h, bool ok) =>
        Assert.Equal(ok, SkinFile.Validate(PngHeader(w, h)) is null);

    [Fact]
    public void Validate_rejects_non_png_truncated_and_oversized()
    {
        Assert.NotNull(SkinFile.Validate(Encoding.ASCII.GetBytes("GIF89a....................................")));
        Assert.NotNull(SkinFile.Validate(new byte[5]));
        Assert.NotNull(SkinFile.Validate(PngHeader(64, 64, SkinFile.MaxBytes)));
    }

    [Fact]
    public void Validate_message_names_the_actual_size()
    {
        var msg = SkinFile.Validate(PngHeader(256, 128));
        Assert.Contains("256×128", msg);
    }

    private static string SessionJson(string textures)
    {
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(textures));
        return $"{{\"id\":\"x\",\"name\":\"n\",\"properties\":[{{\"name\":\"textures\",\"value\":\"{b64}\"}}]}}";
    }

    [Fact]
    public void ParseSessionProfile_reads_url_and_model_and_upgrades_to_https()
    {
        var json = SessionJson("{\"textures\":{\"SKIN\":{\"url\":\"http://textures.minecraft.net/texture/abc123\",\"metadata\":{\"model\":\"slim\"}}}}");
        var skin = MojangSkinApi.ParseSessionProfile(json);
        Assert.NotNull(skin);
        Assert.Equal("https://textures.minecraft.net/texture/abc123", skin!.Url);
        Assert.True(skin.Slim);
    }

    [Fact]
    public void ParseSessionProfile_defaults_to_classic_when_no_metadata()
    {
        var json = SessionJson("{\"textures\":{\"SKIN\":{\"url\":\"http://textures.minecraft.net/texture/abc\"}}}");
        Assert.False(MojangSkinApi.ParseSessionProfile(json)!.Slim);
    }

    [Theory]
    [InlineData("{\"textures\":{}}")]                                                          // 没设置过皮肤
    [InlineData("{\"textures\":{\"SKIN\":{\"url\":\"http://evil.example/texture/abc\"}}}")]    // 不是 Mojang 的服务器
    public void ParseSessionProfile_returns_null_for_default_or_untrusted(string textures) =>
        Assert.Null(MojangSkinApi.ParseSessionProfile(SessionJson(textures)));

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"properties\":[{\"name\":\"textures\",\"value\":\"!!!notbase64\"}]}")]
    public void ParseSessionProfile_never_throws_on_garbage(string json) =>
        Assert.Null(MojangSkinApi.ParseSessionProfile(json));

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string Body = "";
        public HttpStatusCode Status = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(Status);
        }
    }

    [Fact]
    public async Task Upload_sends_bearer_variant_and_png_part()
    {
        var h = new CaptureHandler();
        await MojangSkinApi.UploadAsync(new HttpClient(h), "TOKEN123", PngHeader(64, 64), slim: true);

        Assert.Equal(HttpMethod.Post, h.Request!.Method);
        Assert.Equal(MojangSkinApi.UploadUrl, h.Request.RequestUri!.ToString());
        Assert.Equal("Bearer", h.Request.Headers.Authorization!.Scheme);
        Assert.Equal("TOKEN123", h.Request.Headers.Authorization.Parameter);
        Assert.StartsWith("multipart/form-data", h.Request.Content!.Headers.ContentType!.MediaType);
        Assert.Contains("name=variant", h.Body.Replace("\"", ""));
        Assert.Contains("slim", h.Body);
        Assert.Contains("name=file", h.Body.Replace("\"", ""));
        Assert.Contains("image/png", h.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "重新登录")]
    [InlineData(HttpStatusCode.BadRequest, "不接受")]
    [InlineData(HttpStatusCode.TooManyRequests, "太频繁")]
    public async Task Upload_translates_errors_without_leaking_the_token(HttpStatusCode status, string expected)
    {
        var h = new CaptureHandler { Status = status };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            MojangSkinApi.UploadAsync(new HttpClient(h), "SECRET-TOKEN", PngHeader(64, 64), slim: false));
        Assert.Contains(expected, ex.Message);
        Assert.DoesNotContain("SECRET-TOKEN", ex.Message);
    }

    [Fact]
    public async Task Upload_refuses_invalid_file_before_touching_the_network()
    {
        var h = new CaptureHandler();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            MojangSkinApi.UploadAsync(new HttpClient(h), "T", PngHeader(100, 100), slim: false));
        Assert.Null(h.Request);
    }

    [Fact]
    public async Task FetchCurrent_ignores_malformed_uuid_without_a_request()
    {
        var h = new CaptureHandler();
        Assert.Null(await MojangSkinApi.FetchCurrentAsync(new HttpClient(h), "../../etc?x=1"));
        Assert.Null(h.Request);
    }

    [Fact]
    public async Task Download_only_trusts_mojang_texture_host()
    {
        var h = new CaptureHandler();
        Assert.Null(await MojangSkinApi.DownloadAsync(new HttpClient(h), "https://evil.example/a.png"));
        Assert.Null(await MojangSkinApi.DownloadAsync(new HttpClient(h), "http://textures.minecraft.net/texture/a"));
        Assert.Null(h.Request);
    }
}

public class OfflineRenameTests
{
    private sealed class NullCredentialStore : ICredentialStore
    {
        public string? Get(string key) => null;
        public void Set(string key, string value) { }
        public void Delete(string key) { }
    }

    [Fact]
    public async Task Rename_keeps_local_id_and_recomputes_uuid()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var store = new AccountStore(Path.Combine(dir, "a.json"), new NullCredentialStore(), null!);
            var acc = await store.AddOfflineAsync("Steve");
            var oldId = acc.Id;
            var oldUuid = acc.Uuid;

            var renamed = await store.RenameOfflineAsync(oldId, "Alex_2");

            Assert.Equal(oldId, renamed.Id);
            Assert.Equal("Alex_2", renamed.Username);
            Assert.Equal(OfflineAccount.CreateUuid("Alex_2"), renamed.Uuid);
            Assert.NotEqual(oldUuid, renamed.Uuid);
            Assert.Contains("Alex_2", await File.ReadAllTextAsync(Path.Combine(dir, "a.json")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Rename_rejects_bad_names_duplicates_and_unknown_accounts()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var store = new AccountStore(Path.Combine(dir, "a.json"), new NullCredentialStore(), null!);
            var a = await store.AddOfflineAsync("Steve");
            await store.AddOfflineAsync("Alex");

            await Assert.ThrowsAsync<ArgumentException>(() => store.RenameOfflineAsync(a.Id, "x"));
            await Assert.ThrowsAsync<ArgumentException>(() => store.RenameOfflineAsync(a.Id, "Alex"));
            await Assert.ThrowsAsync<ArgumentException>(() => store.RenameOfflineAsync("nope", "Valid_Name"));
            // 改成自己现在的名字不算冲突
            Assert.Equal("Steve", (await store.RenameOfflineAsync(a.Id, "Steve")).Username);
        }
        finally { Directory.Delete(dir, true); }
    }
}
