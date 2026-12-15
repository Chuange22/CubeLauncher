using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CubeLauncher.Core;

/// <summary>皮肤 PNG 的基本校验：只看文件头，不解码像素。</summary>
public static class SkinFile
{
    /// <summary>正常皮肤只有几 KB；放宽到 128 KB 是为了挡住误选的大图。</summary>
    public const int MaxBytes = 128 * 1024;

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <returns>通过返回 null；否则返回可以直接展示给用户的原因。</returns>
    public static string? Validate(ReadOnlySpan<byte> png)
    {
        if (png.Length > MaxBytes)
            return $"这个文件有 {png.Length / 1024} KB，太大了。皮肤文件通常只有几 KB，请确认选的是皮肤图。";
        // 8 字节签名 + IHDR 块（长度 4 + 类型 4 + 宽 4 + 高 4）
        if (png.Length < 24 || !png[..8].SequenceEqual(PngSignature))
            return "这不是 PNG 图片。皮肤必须是 .png 文件。";
        if (!png.Slice(12, 4).SequenceEqual("IHDR"u8))
            return "PNG 文件头损坏，无法读取。";

        var width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        var height = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
        if (width == 64 && height is 64 or 32) return null;
        return $"皮肤必须是 64×64 或 64×32 像素，这张是 {width}×{height}。";
    }
}

/// <summary>Mojang 的皮肤接口：读取玩家当前皮肤（公开）、上传新皮肤（需要登录令牌）。</summary>
public static class MojangSkinApi
{
    public const string UploadUrl = "https://api.minecraftservices.com/minecraft/profile/skins";
    private static readonly Regex UuidRx = new("^[0-9a-fA-F]{32}$", RegexOptions.Compiled);

    public sealed record RemoteSkin(string Url, bool Slim);

    /// <summary>
    /// 上传皮肤到玩家的 Minecraft 账号。令牌只放在请求头里，不会进入任何异常消息或日志。
    /// 失败时抛 <see cref="InvalidOperationException"/>，消息是给用户看的。
    /// </summary>
    public static async Task UploadAsync(HttpClient http, string accessToken, byte[] png, bool slim,
        CancellationToken ct = default)
    {
        if (SkinFile.Validate(png) is { } problem) throw new InvalidOperationException(problem);

        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(slim ? "slim" : "classic"), "variant");
        var file = new ByteArrayContent(png);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        content.Add(file, "file", "skin.png");

        using var request = new HttpRequestMessage(HttpMethod.Post, UploadUrl) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return;

        throw new InvalidOperationException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "登录已过期，请在账号里重新登录这个账号后再试。",
            HttpStatusCode.BadRequest => "Mojang 不接受这张皮肤（格式或内容不符合要求）。",
            HttpStatusCode.Forbidden => "Mojang 拒绝了这次更换皮肤的请求，账号可能被限制。",
            HttpStatusCode.TooManyRequests => "更换太频繁了，Mojang 要求先等几分钟再试。",
            _ => $"上传失败（HTTP {(int)response.StatusCode}）。",
        });
    }

    /// <summary>读取玩家当前皮肤地址。默认皮肤（没设置过）返回 null。</summary>
    public static async Task<RemoteSkin?> FetchCurrentAsync(HttpClient http, string uuid, CancellationToken ct = default)
    {
        var id = uuid.Replace("-", "");
        if (!UuidRx.IsMatch(id)) return null; // 不把奇怪的字符拼进网址

        using var response = await http.GetAsync(
            $"https://sessionserver.mojang.com/session/minecraft/profile/{id}", ct);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return ParseSessionProfile(await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>解析 sessionserver 的玩家资料：properties 里 textures 是 base64 的 JSON。</summary>
    public static RemoteSkin? ParseSessionProfile(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("properties", out var props)) return null;
            foreach (var p in props.EnumerateArray())
            {
                if (p.GetProperty("name").GetString() != "textures") continue;
                var raw = Convert.FromBase64String(p.GetProperty("value").GetString() ?? "");
                using var tex = JsonDocument.Parse(raw);
                if (!tex.RootElement.TryGetProperty("textures", out var textures) ||
                    !textures.TryGetProperty("SKIN", out var skin))
                    return null;

                var url = skin.GetProperty("url").GetString();
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    !uri.Host.Equals("textures.minecraft.net", StringComparison.OrdinalIgnoreCase))
                    return null; // 只信任 Mojang 的贴图服务器

                var slim = skin.TryGetProperty("metadata", out var meta) &&
                           meta.TryGetProperty("model", out var model) &&
                           model.GetString() == "slim";
                return new RemoteSkin($"https://textures.minecraft.net{uri.AbsolutePath}", slim);
            }
            return null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or KeyNotFoundException
                                       or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>下载皮肤 PNG，并按 <see cref="SkinFile"/> 的规则校验；不合格返回 null。</summary>
    public static async Task<byte[]?> DownloadAsync(HttpClient http, string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("textures.minecraft.net", StringComparison.OrdinalIgnoreCase))
            return null;
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return null;
        if (response.Content.Headers.ContentLength > SkinFile.MaxBytes) return null;
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return SkinFile.Validate(bytes) is null ? bytes : null;
    }
}
