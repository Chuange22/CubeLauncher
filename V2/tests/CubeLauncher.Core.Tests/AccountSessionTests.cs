using System.Net;
using CubeLauncher.Core;
using Xunit;

namespace CubeLauncher.Core.Tests;

public class AccountSessionTests
{
    private sealed class MemoryCredentialStore : ICredentialStore
    {
        private readonly Dictionary<string, string> _items = new();
        public string? Get(string key) => _items.TryGetValue(key, out var v) ? v : null;
        public void Set(string key, string secret) => _items[key] = secret;
        public void Delete(string key) => _items.Remove(key);
        public bool Contains(string key) => _items.ContainsKey(key);
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private static MinecraftAccount PremiumAccount(DateTimeOffset expiresAt) => new()
    {
        Username = "Steve",
        Uuid = "069a79f4-44e9-4726-a5be-fca90e38aaf5",
        AccessToken = "mc-access-token",
        TokenExpiresAt = expiresAt,
        OwnershipVerified = true,
    };

    [Fact]
    public async Task Session_survives_restart_and_skips_the_network_refresh()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var file = Path.Combine(dir, "accounts.json");
            var credentials = new MemoryCredentialStore();
            var account = PremiumAccount(DateTimeOffset.UtcNow.AddHours(12));

            var firstRun = new AccountStore(file, credentials, null!);
            await firstRun.UpsertAsync(account, "refresh-token");

            // 重启：accounts.json 里没有 token，要靠凭据库里的会话接回来
            var secondRun = new AccountStore(file, credentials, null!);
            var reloaded = Assert.Single(await secondRun.ListAsync());
            Assert.Equal("mc-access-token", reloaded.AccessToken);

            // 令牌未过期：GetFreshAsync 直接返回，auth 传 null 也不能碰
            var fresh = await secondRun.GetFreshAsync(reloaded, CancellationToken.None);
            Assert.Equal("mc-access-token", fresh.AccessToken);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Expired_session_is_not_restored()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var file = Path.Combine(dir, "accounts.json");
            var credentials = new MemoryCredentialStore();
            var account = PremiumAccount(DateTimeOffset.UtcNow.AddMinutes(-1));

            var firstRun = new AccountStore(file, credentials, null!);
            await firstRun.UpsertAsync(account, "refresh-token");

            var secondRun = new AccountStore(file, credentials, null!);
            var reloaded = Assert.Single(await secondRun.ListAsync());
            Assert.Equal("", reloaded.AccessToken);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Removing_an_account_deletes_its_cached_session()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var file = Path.Combine(dir, "accounts.json");
            var credentials = new MemoryCredentialStore();
            var store = new AccountStore(file, credentials, null!);
            var account = PremiumAccount(DateTimeOffset.UtcNow.AddHours(12));
            await store.UpsertAsync(account, "refresh-token");
            Assert.True(credentials.Contains(AccountStore.SessionCredentialPrefix + account.Id));

            await store.RemoveAsync(account.Id);

            Assert.False(credentials.Contains(AccountStore.SessionCredentialPrefix + account.Id));
            Assert.False(credentials.Contains(AccountStore.CredentialPrefix + account.Id));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Refresh_timeout_becomes_a_friendly_auth_error()
    {
        using var http = new HttpClient(new HangingHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        var auth = new MicrosoftAuthProvider(http, "test-client", TimeSpan.FromMilliseconds(150));

        var ex = await Assert.ThrowsAsync<AuthFailedException>(
            () => auth.RefreshAsync("refresh-token", CancellationToken.None));

        Assert.Contains("超时", ex.Message);
        Assert.DoesNotContain("refresh-token", ex.Message);
    }
}
