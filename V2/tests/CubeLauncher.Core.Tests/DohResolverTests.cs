using System.Net;
using System.Net.Sockets;
using CubeLauncher.Core;
using Xunit;

namespace CubeLauncher.Core.Tests;

public class DohResolverTests
{
    private const string ARecordJson = """
        {"Status":0,"Answer":[
          {"name":"bmclapi2.bangbang93.com","type":5,"TTL":60,"data":"cdn.example.net."},
          {"name":"bmclapi2.bangbang93.com","type":1,"TTL":120,"data":"104.21.32.1"},
          {"name":"bmclapi2.bangbang93.com","type":1,"TTL":120,"data":"172.67.1.1"}
        ]}
        """;

    private const string AaaaRecordJson = """
        {"Status":0,"Answer":[
          {"name":"example.com","type":28,"TTL":300,"data":"2606:4700::6810:1"}
        ]}
        """;

    [Fact]
    public void Parses_only_matching_A_records()
    {
        var (addresses, ttl) = DohResolver.ParseAnswer(ARecordJson, 1);

        Assert.Equal(2, addresses.Length);
        Assert.All(addresses, a => Assert.Equal(AddressFamily.InterNetwork, a.AddressFamily));
        Assert.Contains(IPAddress.Parse("104.21.32.1"), addresses);
        Assert.Equal(TimeSpan.FromSeconds(120), ttl); // 跳过 type=5 的 CNAME
    }

    [Fact]
    public void Parses_AAAA_records()
    {
        var (addresses, _) = DohResolver.ParseAnswer(AaaaRecordJson, 28);

        var only = Assert.Single(addresses);
        Assert.Equal(AddressFamily.InterNetworkV6, only.AddressFamily);
    }

    [Fact]
    public void Ignores_ipv6_when_asking_for_a()
    {
        var (addresses, _) = DohResolver.ParseAnswer(AaaaRecordJson, 1);

        Assert.Empty(addresses);
    }

    [Theory]
    [InlineData("""{"Status":3}""")]                                       // NXDOMAIN
    [InlineData("""{"Status":0}""")]                                       // 没有 Answer 字段
    [InlineData("""{"Status":0,"Answer":[]}""")]                           // 空结果
    [InlineData("not json at all")]                                        // 接口返回了别的东西
    [InlineData("""{"Status":0,"Answer":[{"type":1,"data":"not-an-ip"}]}""")] // 脏数据
    public void Bad_response_yields_no_addresses(string json)
    {
        var (addresses, ttl) = DohResolver.ParseAnswer(json, 1);

        Assert.Empty(addresses);
        Assert.True(ttl > TimeSpan.Zero); // 即使没结果也要给出一个可用的缓存时长
    }

    [Fact]
    public void Duplicate_addresses_are_collapsed()
    {
        const string json = """
            {"Status":0,"Answer":[
              {"type":1,"TTL":60,"data":"1.2.3.4"},
              {"type":1,"TTL":60,"data":"1.2.3.4"}
            ]}
            """;

        var (addresses, _) = DohResolver.ParseAnswer(json, 1);

        Assert.Single(addresses);
    }

    [Fact]
    public async Task Literal_ip_is_returned_without_a_lookup()
    {
        var resolver = new DohResolver();

        var addresses = await resolver.ResolveAsync("203.0.113.9", CancellationToken.None);

        var only = Assert.Single(addresses);
        Assert.Equal(IPAddress.Parse("203.0.113.9"), only);
    }

    [Fact]
    public async Task Empty_host_resolves_to_nothing()
    {
        var resolver = new DohResolver();

        Assert.Empty(await resolver.ResolveAsync("  ", CancellationToken.None));
    }

    [Fact]
    public void Cache_file_round_trips_addresses_and_expiry()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cube-dns-{Guid.NewGuid():N}.json");
        var expires = DateTimeOffset.UtcNow.AddMinutes(5);
        try
        {
            DohResolver.WriteCacheFile(path,
                new[] { ("cdn.example.net", new[] { IPAddress.Parse("104.21.32.1") }, expires) });

            var loaded = DohResolver.ReadCacheFile(path);

            var entry = Assert.Single(loaded);
            Assert.Equal("cdn.example.net", entry.Host);
            Assert.Equal(IPAddress.Parse("104.21.32.1"), Assert.Single(entry.Addresses));
            Assert.Equal(expires.ToUnixTimeSeconds(), entry.ExpiresAt.ToUnixTimeSeconds());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Cache_file_skips_garbage_entries()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cube-dns-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {
                  "good.example": { "Addresses": ["10.0.0.1"], "ExpiresAtUnix": 4102444800 },
                  "bad.example":  { "Addresses": [], "ExpiresAtUnix": 4102444800 },
                  "junk.example": { "Addresses": ["not-an-ip"], "ExpiresAtUnix": 4102444800 },
                  "":             { "Addresses": ["10.0.0.2"], "ExpiresAtUnix": 4102444800 }
                }
                """);

            var loaded = DohResolver.ReadCacheFile(path);

            var entry = Assert.Single(loaded);
            Assert.Equal("good.example", entry.Host);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_cache_file_reads_as_empty()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cube-dns-{Guid.NewGuid():N}.json");

        Assert.Empty(DohResolver.ReadCacheFile(path));
    }

    [Fact]
    public async Task Fresh_disk_cache_answers_without_any_lookup()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cube-dns-{Guid.NewGuid():N}.json");
        var previous = DohResolver.CacheFile;
        try
        {
            DohResolver.WriteCacheFile(path,
                new[] { ("cached.example", new[] { IPAddress.Parse("198.51.100.7") }, DateTimeOffset.UtcNow.AddMinutes(5)) });
            DohResolver.CacheFile = path;
            DohResolver.Enabled = true;

            // 接口故意指向一个连不通的地址：只要还去查 DNS 就必然拿不到结果。
            var resolver = new DohResolver(new HttpClient(), "http://127.0.0.1:1/dns-query");

            var addresses = await resolver.ResolveAsync("cached.example", CancellationToken.None);

            Assert.Equal(IPAddress.Parse("198.51.100.7"), Assert.Single(addresses));
        }
        finally
        {
            DohResolver.CacheFile = previous;
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Expired_disk_cache_entry_is_not_used()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cube-dns-{Guid.NewGuid():N}.json");
        var previous = DohResolver.CacheFile;
        try
        {
            DohResolver.WriteCacheFile(path,
                new[] { ("expired.example", new[] { IPAddress.Parse("198.51.100.7") }, DateTimeOffset.UtcNow.AddMinutes(-5)) });
            DohResolver.CacheFile = path;

            var resolver = new DohResolver(new HttpClient(), "http://127.0.0.1:1/dns-query");

            // 过期记录必须被丢弃，于是走 DoH（连不上）→ 回落系统解析（该域名不存在）。
            var addresses = await resolver.ResolveAsync("expired.example", CancellationToken.None);

            Assert.DoesNotContain(IPAddress.Parse("198.51.100.7"), addresses);
        }
        finally
        {
            DohResolver.CacheFile = previous;
            File.Delete(path);
        }
    }
}
