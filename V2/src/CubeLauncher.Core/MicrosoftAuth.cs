using System.Net.Http.Json;
using System.Text;

namespace CubeLauncher.Core;

/// <summary>Raised when the signed-in Microsoft account does not own Minecraft Java.</summary>
public sealed class NoMinecraftOwnershipException : Exception
{
    public NoMinecraftOwnershipException()
        : base("该微软账号未拥有 Minecraft Java 版，无法进入正版启动。") { }
}

/// <summary>登录链路里某一步失败：消息是写给用户看的人话，原始状态码放在括号里方便反馈。</summary>
public sealed class AuthFailedException : Exception
{
    public AuthFailedException(string message) : base(message) { }
}

/// <summary>
/// Full Microsoft device-code auth chain:
/// device code → MSA token → Xbox Live → XSTS → Minecraft Services →
/// ownership check → profile. The Minecraft client id is configurable:
/// register a public-client Entra app with the XboxLive scope's implicit
/// permissions, or supply your own in settings.
/// </summary>
public sealed class MicrosoftAuthProvider
{
    // CubeLauncher 的 Entra 公共客户端应用 ID（signInAudience=PersonalMicrosoftAccount,
    // allowPublicClient=true）。可在设置里覆盖。
    public const string DefaultClientId = "600a2182-209a-4405-b1c6-0f6de48514e7";

    private const string Authority = "https://login.microsoftonline.com/consumers/oauth2/v2.0";
    private const string AuthScope = "XboxLive.signin offline_access";

    private readonly HttpClient _http;
    private readonly string _clientId;
    private readonly TimeSpan _requestTimeout;

    /// <summary>单个登录步骤最多等多久。之前用的是共享 HttpClient 的 60 秒，连不上时要干等很久。</summary>
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(15);

    public MicrosoftAuthProvider(HttpClient http, string? clientId = null, TimeSpan? requestTimeout = null)
    {
        _http = http;
        _clientId = string.IsNullOrWhiteSpace(clientId) ? DefaultClientId : clientId;
        _requestTimeout = requestTimeout ?? DefaultRequestTimeout;
    }

    public Task<DeviceCodeResponse> BeginDeviceCodeAsync(CancellationToken ct) =>
        PostFormAsync<DeviceCodeResponse>($"{Authority}/devicecode", new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["scope"] = AuthScope,
        }, ct);

    /// <summary>
    /// Polls the token endpoint until the user finishes, the code expires, or ct
    /// fires. Returns the raw MSA token response containing the refresh token.
    /// </summary>
    public async Task<TokenResponse> PollDeviceCodeAsync(DeviceCodeResponse device,
        IProgress<string>? status = null, CancellationToken ct = default)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(device.ExpiresIn);
        var interval = Math.Max(3, device.Interval);
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var token = await PostFormOrNullAsync<TokenResponse>($"{Authority}/token",
                new Dictionary<string, string>
                {
                    ["client_id"] = _clientId,
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                    ["device_code"] = device.DeviceCode,
                }, ct);

            if (token is not null && !string.IsNullOrEmpty(token.AccessToken))
                return token;

            if (token?.Error == "slow_down") interval += 5;
            else if (token?.Error is "expired_token") throw new TimeoutException("设备码已过期，请重新发起登录。");
            else if (token?.Error is not null and not "authorization_pending")
                throw new AuthFailedException(token.Error switch
                {
                    "authorization_declined" => "你在浏览器里拒绝了授权。",
                    "bad_verification_code" => "设备码无效，请关掉窗口重新登录。",
                    "invalid_client" or "unauthorized_client" => "这个启动器的微软应用 ID 不被接受（invalid_client）。",
                    _ => $"微软返回了错误：{token.Error}",
                });
            status?.Report("等待你在浏览器中完成授权…");
            await Task.Delay(TimeSpan.FromSeconds(interval), ct);
        }
        throw new TimeoutException("设备码登录超时。");
    }

    public async Task<TokenResponse> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_requestTimeout);
        try
        {
            using var response = await _http.PostAsync($"{Authority}/token",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = _clientId,
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = refreshToken,
                    ["scope"] = AuthScope,
                }), timeout.Token);
            var body = await response.Content.ReadAsStringAsync(timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                TokenResponse? error = null;
                try { error = JsonDefaults.Deserialize<TokenResponse>(body); } catch { /* 非 JSON 正文 */ }
                throw new AuthFailedException(error?.Error switch
                {
                    "invalid_grant" => "登录凭据已失效，请重新登录微软账号。",
                    _ => $"微软登录服务器拒绝了刷新请求（HTTP {(int)response.StatusCode}）。",
                });
            }
            return JsonDefaults.Deserialize<TokenResponse>(body)
                   ?? throw new AuthFailedException("微软登录服务器返回了无法识别的内容。");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AuthFailedException(
                $"刷新登录超时了（等了 {_requestTimeout.TotalSeconds:0} 秒没有响应），请检查网络（或开了代理/加速器的话先关掉再试）。");
        }
        catch (HttpRequestException ex)
        {
            throw new AuthFailedException(
                $"连不上微软登录服务器，请检查网络（或开了代理/加速器的话先关掉再试）。（{ex.Message}）");
        }
    }

    /// <summary>Runs Xbox Live + XSTS + Minecraft Services login, validates ownership, returns the account.</summary>
    public async Task<MinecraftAccount> CompleteLoginAsync(string msaAccessToken, CancellationToken ct)
    {
        var xblToken = await AuthenticateXboxLiveAsync(msaAccessToken, ct);
        var (xstsToken, userHash) = await AuthorizeXstsAsync(xblToken, ct);
        var mc = await LoginMinecraftAsync(userHash, xstsToken, ct);

        if (!await OwnsMinecraftAsync(mc.AccessToken, ct))
            throw new NoMinecraftOwnershipException();

        var profile = await GetProfileAsync(mc.AccessToken, ct);
        return new MinecraftAccount
        {
            Username = profile.Name,
            Uuid = ToDashedUuid(profile.Id),
            AccessToken = mc.AccessToken,
            TokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(mc.ExpiresIn),
            OwnershipVerified = true,
            LastValidatedAt = DateTimeOffset.UtcNow,
        };
    }

    private async Task<string> AuthenticateXboxLiveAsync(string msaAccessToken, CancellationToken ct)
    {
        var body = new
        {
            Properties = new
            {
                AuthMethod = "RPS",
                SiteName = "user.auth.xboxlive.com",
                RpsTicket = "d=" + msaAccessToken,
            },
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT",
        };
        var json = await SendStepAsync("Xbox Live 登录", HttpMethod.Post,
            "https://user.auth.xboxlive.com/user/authenticate", body, null, ct);
        return (JsonDefaults.Deserialize<XboxResponse>(json)
                ?? throw new AuthFailedException("Xbox Live 返回了无法识别的内容。")).Token;
    }

    private async Task<(string Token, string UserHash)> AuthorizeXstsAsync(string xblToken, CancellationToken ct)
    {
        var body = new
        {
            Properties = new { SandboxId = "RETAIL", UserTokens = new[] { xblToken } },
            RelyingParty = "rp://api.minecraftservices.com/",
            TokenType = "JWT",
        };
        var json = await SendStepAsync("Xbox 授权", HttpMethod.Post,
            "https://xsts.auth.xboxlive.com/xsts/authorize", body, null, ct, explainXsts: true);
        var parsed = JsonDefaults.Deserialize<XboxResponse>(json)
                     ?? throw new InvalidDataException("XSTS 响应解析失败");
        var userHash = parsed.DisplayClaims.GetProperty("xui")[0].GetProperty("uhs").GetString()
                       ?? throw new InvalidDataException("XSTS 响应缺少用户哈希");
        return (parsed.Token, userHash);
    }

    private async Task<MinecraftLoginResponse> LoginMinecraftAsync(string userHash, string xstsToken, CancellationToken ct)
    {
        var json = await SendStepAsync("Minecraft 登录", HttpMethod.Post,
            "https://api.minecraftservices.com/authentication/login_with_xbox",
            new { identityToken = $"XBL3.0 x={userHash};{xstsToken}" }, null, ct);
        return JsonDefaults.Deserialize<MinecraftLoginResponse>(json)
               ?? throw new AuthFailedException("Minecraft 服务返回了无法识别的内容。");
    }

    private async Task<bool> OwnsMinecraftAsync(string mcAccessToken, CancellationToken ct)
    {
        var json = await SendStepAsync("检查是否拥有 Minecraft", HttpMethod.Get,
            "https://api.minecraftservices.com/entitlements/mcstore", null, mcAccessToken, ct);
        var entitlements = JsonDefaults.Deserialize<EntitlementsResponse>(json);
        // Java edition ownership is expressed by either of these two items.
        return entitlements is not null && entitlements.Items.Any(i =>
            i.Name is "game_minecraft" or "product_minecraft");
    }

    private async Task<MinecraftProfileResponse> GetProfileAsync(string mcAccessToken, CancellationToken ct)
    {
        var json = await SendStepAsync("读取玩家资料", HttpMethod.Get,
            "https://api.minecraftservices.com/minecraft/profile", null, mcAccessToken, ct, notFoundMeansNoGame: true);
        return JsonDefaults.Deserialize<MinecraftProfileResponse>(json)
               ?? throw new AuthFailedException("Minecraft 资料解析失败。");
    }

    /// <summary>
    /// 发一次请求；失败时按步骤和状态码翻译成人话。成功返回响应正文。
    /// 绝不把请求体/令牌放进异常消息。
    /// </summary>
    private async Task<string> SendStepAsync(string step, HttpMethod method, string url, object? body,
        string? bearer, CancellationToken ct, bool explainXsts = false, bool notFoundMeansNoGame = false)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
            request.Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        if (bearer is not null)
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        request.Headers.Accept.ParseAdd("application/json");

        HttpResponseMessage response;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_requestTimeout);
        try { response = await _http.SendAsync(request, timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AuthFailedException(
                $"「{step}」超时了（等了 {_requestTimeout.TotalSeconds:0} 秒没有响应），请检查网络（或开了代理/加速器的话先关掉再试）。");
        }
        catch (HttpRequestException ex)
        {
            throw new AuthFailedException($"「{step}」连不上服务器，请检查网络（或开了代理/加速器的话先关掉再试）。（{ex.Message}）");
        }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode) return text;
            var code = (int)response.StatusCode;

            if (notFoundMeansNoGame && code == 404) throw new NoMinecraftOwnershipException();

            if (explainXsts)
            {
                var xerr = ExtractXErr(text);
                var explain = xerr switch
                {
                    2148916233 => "这个微软账号还没有 Xbox 账号。到 xbox.com 用同一个账号免费创建一个（起个玩家标签就行），再回来登录。",
                    2148916235 => "Xbox 服务在你所在的国家/地区不可用，这个账号没法登录。",
                    2148916236 or 2148916237 => "这个账号需要先完成成人身份验证，请到 xbox.com 的账号设置里处理。",
                    2148916238 => "这是未成年人账号，需要家长在 account.microsoft.com/family 把它加入家庭组并允许在线游戏。",
                    _ => null,
                };
                if (explain is not null) throw new AuthFailedException(explain);
                if (xerr is not null)
                    throw new AuthFailedException($"「{step}」被 Xbox 拒绝了，错误码 XErr={xerr}（HTTP {code}）。把这个错误码告诉开发者。");
            }

            var reason = (step, code) switch
            {
                ("Minecraft 登录", 403) => "Mojang 拒绝了这个启动器的应用 ID（尚未获得批准）。第三方启动器需要向 Mojang 申请把自己的 Azure 应用 ID 加入允许名单；在批准之前，正版登录无法完成。",
                (_, 429) => "请求太频繁，等一两分钟再试。",
                (_, 401) => "登录凭据被服务器拒绝。",
                (_, >= 500) => "对方服务器暂时出问题了，稍后再试。",
                _ => "服务器拒绝了请求。",
            };
            throw new AuthFailedException($"「{step}」这一步失败：{reason}（HTTP {code}）");
        }
    }

    private static long? ExtractXErr(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("XErr", out var e) && e.TryGetInt64(out var n) ? n : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static string ToDashedUuid(string id) =>
        id.Length == 32
            ? $"{id[..8]}-{id.Substring(8, 4)}-{id.Substring(12, 4)}-{id.Substring(16, 4)}-{id.Substring(20)}"
            : id;

    private async Task<T> PostFormAsync<T>(string url, IReadOnlyDictionary<string, string> form, CancellationToken ct)
    {
        using var response = await _http.PostAsync(url, new FormUrlEncodedContent(form), ct);
        response.EnsureSuccessStatusCode();
        return JsonDefaults.Deserialize<T>(await response.Content.ReadAsStringAsync(ct))
               ?? throw new InvalidDataException($"响应解析失败: {url}");
    }

    private async Task<T?> PostFormOrNullAsync<T>(string url, IReadOnlyDictionary<string, string> form, CancellationToken ct)
        where T : class
    {
        using var response = await _http.PostAsync(url, new FormUrlEncodedContent(form), ct);
        // 400 with an error payload is part of the device-code polling contract.
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.BadRequest)
            throw new HttpRequestException($"{(int)response.StatusCode}: {url}");
        return JsonDefaults.Deserialize<T>(body);
    }

    private async Task<T> PostJsonAsync<T>(string url, object body, CancellationToken ct)
    {
        using var response = await _http.PostAsync(url,
            new StringContent(System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"), ct);
        response.EnsureSuccessStatusCode();
        return JsonDefaults.Deserialize<T>(await response.Content.ReadAsStringAsync(ct))
               ?? throw new InvalidDataException($"响应解析失败: {url}");
    }
}

/// <summary>
/// Account registry: metadata in accounts.json (no tokens), refresh tokens in
/// the OS credential store. Handles "is the access token about to expire?"
/// refresh before launch and the gated offline-session path.
/// </summary>
public sealed class AccountStore
{
    private readonly string _accountsPath;
    private readonly ICredentialStore _credentials;
    private readonly MicrosoftAuthProvider _auth;
    private List<MinecraftAccount>? _cache;

    public const string CredentialPrefix = "CubeLauncher/refresh/";

    /// <summary>
    /// 最近一次拿到的 Minecraft 会话令牌（access token + 到期时间）。
    /// Minecraft 的 access token 本身有效约 24 小时，但它在 accounts.json 里是 [JsonIgnore]，
    /// 之前每次重启都会因为「内存里没有 AccessToken」而强制走一遍完整的刷新链路
    /// （微软 token → Xbox Live → XSTS → Minecraft → 所有权检查，5 个串行请求）。
    /// 把会话存进系统凭据库，重启后未过期就直接复用，不用联网。
    /// </summary>
    public const string SessionCredentialPrefix = "CubeLauncher/session/";

    private sealed record SessionDto(string AccessToken, DateTimeOffset ExpiresAt);

    public AccountStore(string accountsPath, ICredentialStore credentials, MicrosoftAuthProvider auth)
    {
        _accountsPath = accountsPath;
        _credentials = credentials;
        _auth = auth;
    }

    public async Task<IReadOnlyList<MinecraftAccount>> ListAsync(CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct);
        return _cache!;
    }

    public async Task UpsertAsync(MinecraftAccount account, string refreshToken, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct);
        var existing = _cache!.FindIndex(a => !a.IsOffline && a.Uuid == account.Uuid);
        if (existing >= 0)
        {
            account.Id = _cache[existing].Id;
            account.OwnershipVerified = _cache[existing].OwnershipVerified || account.OwnershipVerified;
            _cache[existing] = account;
        }
        else
        {
            _cache.Add(account);
        }
        _credentials.Set(CredentialPrefix + account.Id, refreshToken);
        SaveSession(account);
        await SaveAsync(ct);
    }

    /// <summary>添加离线账号（昵称 3-16 位字母/数字/下划线）。同昵称已存在则直接返回已有的那个。</summary>
    public async Task<MinecraftAccount> AddOfflineAsync(string name, CancellationToken ct = default)
    {
        name = name.Trim();
        if (!OfflineAccount.IsValidName(name))
            throw new ArgumentException("昵称需要 3-16 位，只能用英文字母、数字和下划线。");
        await EnsureLoadedAsync(ct);
        var uuid = OfflineAccount.CreateUuid(name);
        var existing = _cache!.FirstOrDefault(a => a.IsOffline && a.Uuid == uuid);
        if (existing is not null) return existing;
        var account = new MinecraftAccount
        {
            Username = name,
            Uuid = uuid,
            IsOffline = true,
            AccessToken = "0",
            OwnershipVerified = false,
        };
        _cache!.Add(account);
        await SaveAsync(ct);
        return account;
    }

    public async Task RemoveAsync(string accountId, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct);
        _cache!.RemoveAll(a => a.Id == accountId);
        _credentials.Delete(CredentialPrefix + accountId);
        _credentials.Delete(SessionCredentialPrefix + accountId);
        await SaveAsync(ct);
    }

    /// <summary>
    /// 修改离线账号的昵称。离线 UUID 由昵称算出来，所以 UUID 也会变（存档里的玩家数据会按新 UUID 重新算）；
    /// 账号的本地 Id 不变，皮肤等跟着 Id 走的东西不丢。昵称不合法或已被别的离线账号占用时抛 <see cref="ArgumentException"/>。
    /// </summary>
    public async Task<MinecraftAccount> RenameOfflineAsync(string accountId, string newName, CancellationToken ct = default)
    {
        newName = newName.Trim();
        if (!OfflineAccount.IsValidName(newName))
            throw new ArgumentException("昵称需要 3-16 位，只能用英文字母、数字和下划线。");
        await EnsureLoadedAsync(ct);
        var account = _cache!.FirstOrDefault(a => a.Id == accountId && a.IsOffline)
                      ?? throw new ArgumentException("找不到这个离线账号。");
        var uuid = OfflineAccount.CreateUuid(newName);
        if (_cache.Any(a => a.IsOffline && a.Id != accountId && a.Uuid == uuid))
            throw new ArgumentException($"已经有一个叫 {newName} 的离线账号了。");
        account.Username = newName;
        account.Uuid = uuid;
        await SaveAsync(ct);
        return account;
    }

    /// <summary>
    /// Returns a launch-ready token: refreshes via the stored refresh token when
    /// the cached Minecraft token is missing or expires within 5 minutes.
    /// Throws when refresh fails; offline launch is a separate explicit path.
    /// </summary>
    public async Task<MinecraftAccount> GetFreshAsync(MinecraftAccount account, CancellationToken ct)
    {
        if (account.IsOffline) return account; // 离线账号没有令牌可刷新
        if (!string.IsNullOrEmpty(account.AccessToken) &&
            account.TokenExpiresAt > DateTimeOffset.UtcNow.AddMinutes(5))
        {
            return account;
        }
        var refresh = _credentials.Get(CredentialPrefix + account.Id)
                      ?? throw new InvalidOperationException("该账号没有可用的登录凭据，请重新登录。");
        var token = await _auth.RefreshAsync(refresh, ct);
        var fresh = await _auth.CompleteLoginAsync(token.AccessToken, ct);
        fresh.Id = account.Id;
        fresh.OwnershipVerified = true;

        if (!string.IsNullOrEmpty(token.RefreshToken) && token.RefreshToken != refresh)
            _credentials.Set(CredentialPrefix + account.Id, token.RefreshToken);
        SaveSession(fresh);

        var list = _cache!;
        var idx = list.FindIndex(a => a.Id == account.Id);
        if (idx >= 0) list[idx] = fresh;
        await SaveAsync(ct);
        return fresh;
    }

    /// <summary>
    /// Offline launch gate: only an account that previously passed ownership
    /// verification on this machine may start without a fresh network check.
    /// The uuid is never modified and no arbitrary names are accepted.
    /// </summary>
    public MinecraftAccount BeginOfflineSession(MinecraftAccount account)
    {
        if (!account.OwnershipVerified)
            throw new InvalidOperationException("离线启动仅适用于本机已完成正版校验的账号。");
        var copy = new MinecraftAccount
        {
            Id = account.Id,
            Username = account.Username,
            Uuid = account.Uuid,
            AccessToken = "0", // placeholder; flagged as offline by the caller
            TokenExpiresAt = DateTimeOffset.MinValue,
            OwnershipVerified = true,
            LastValidatedAt = account.LastValidatedAt,
        };
        return copy;
    }

    private async Task EnsureLoadedAsync(CancellationToken ct)
    {
        if (_cache is not null) return;
        if (File.Exists(_accountsPath))
        {
            var json = await File.ReadAllTextAsync(_accountsPath, ct);
            _cache = JsonDefaults.Deserialize<List<MinecraftAccount>>(json) ?? new List<MinecraftAccount>();
        }
        else
        {
            _cache = new List<MinecraftAccount>();
        }

        // AccessToken 不落 accounts.json，这里从系统凭据库把未过期的会话接回来。
        foreach (var account in _cache)
        {
            if (account.IsOffline || !string.IsNullOrEmpty(account.AccessToken)) continue;
            if (ReadSession(account.Id) is not { } session) continue;
            account.AccessToken = session.AccessToken;
            account.TokenExpiresAt = session.ExpiresAt;
        }
    }

    private SessionDto? ReadSession(string accountId)
    {
        try
        {
            var raw = _credentials.Get(SessionCredentialPrefix + accountId);
            if (string.IsNullOrEmpty(raw)) return null;
            var dto = JsonDefaults.Deserialize<SessionDto>(raw);
            if (dto is null || string.IsNullOrEmpty(dto.AccessToken)) return null;
            return dto.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(5) ? dto : null;
        }
        catch
        {
            return null;
        }
    }

    private void SaveSession(MinecraftAccount account)
    {
        if (account.IsOffline || string.IsNullOrEmpty(account.AccessToken)) return;
        try
        {
            _credentials.Set(SessionCredentialPrefix + account.Id,
                JsonDefaults.Serialize(new SessionDto(account.AccessToken, account.TokenExpiresAt)));
        }
        catch
        {
            // 凭据库写不进去就下次再刷新，不阻断登录
        }
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_accountsPath)!);
        var tmp = _accountsPath + ".tmp";
        // Tokens are [JsonIgnore]; only uuid/username/ownership flags land on disk.
        await File.WriteAllTextAsync(tmp, JsonDefaults.Serialize(_cache), ct);
        File.Move(tmp, _accountsPath, overwrite: true);
    }
}
