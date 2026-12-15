using CubeLauncher.Core;
using Xunit;

namespace CubeLauncher.Core.Tests;

public class VersionMergeTests
{
    private static VersionJson Vanilla(string id) => new()
    {
        Id = id,
        MainClass = "net.minecraft.client.main.Main",
        Assets = "16",
        JavaVersion = new JavaVersionInfo { MajorVersion = 21 },
        Libraries = new List<Library>
        {
            new() { Name = "com.example:base:1.0", Downloads = new LibraryDownloads
            {
                Artifact = new LibraryArtifact { Path = "com/example/base/1.0/base-1.0.jar", Url = "https://x/base" },
            } },
        },
        Arguments = new ArgumentSet
        {
            Game = { System.Text.Json.JsonDocument.Parse("\"--vanilla\"").RootElement.Clone() },
        },
    };

    [Fact]
    public async Task Child_overrides_scalars_and_appends_libraries()
    {
        var parent = Vanilla("1.21");
        var child = new VersionJson
        {
            Id = "fabric-1.21",
            InheritsFrom = "1.21",
            MainClass = "net.fabricmc.loader.impl.launch.knot.KnotClient",
            Libraries = new List<Library>
            {
                new() { Name = "net.fabricmc:fabric-loader:0.15", Downloads = new LibraryDownloads
                {
                    Artifact = new LibraryArtifact { Path = "net/fabricmc/loader/0.15/loader.jar", Url = "https://x/l" },
                } },
            },
        };

        var merged = await VersionMerger.LoadMergedAsync((v, _) =>
            Task.FromResult(v == "1.21" ? parent : v == "fabric-1.21" ? child : null)!, "fabric-1.21");

        Assert.Equal("net.fabricmc.loader.impl.launch.knot.KnotClient", merged.MainClass);
        Assert.Equal("16", merged.Assets); // inherited
        Assert.Equal(21, merged.JavaVersion!.MajorVersion); // inherited
        Assert.Equal(2, merged.Libraries!.Count); // parent + child
        Assert.Equal("base", merged.Libraries![0].Name.Split(':')[1]); // parent first
    }

    [Fact]
    public async Task Circular_inheritance_is_rejected()
    {
        var a = new VersionJson { Id = "a", InheritsFrom = "b" };
        var b = new VersionJson { Id = "b", InheritsFrom = "a" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => VersionMerger.LoadMergedAsync(
            (v, _) => Task.FromResult(v == "a" ? a : b)!, "a"));
    }

    [Fact]
    public void Merged_arguments_keep_both_sides_and_substitution_works()
    {
        var parent = Vanilla("1.21");
        var child = new VersionJson
        {
            Arguments = new ArgumentSet
            {
                Game = { System.Text.Json.JsonDocument.Parse("\"--fabric\"").RootElement.Clone() },
            },
        };
        var merged = VersionMerger.Merge(parent, child);
        var vars = new Dictionary<string, string> { ["version_name"] = "测试" };
        var game = VersionResolver.ExpandArguments(merged, ArgumentSetPart.Game,
            PlatformContext.Current(), vars);
        Assert.Equal(new[] { "--vanilla", "--fabric" }, game);

        Assert.Equal("版本=测试!", VersionResolver.Substitute("版本=${version_name}!", vars));
        Assert.Equal("没有任何占位", VersionResolver.Substitute("没有任何占位", vars));
        Assert.Equal("", VersionResolver.Substitute("${missing}", vars));
    }
}

public class RuleFilterTests
{
    private static readonly PlatformContext Windows64 =
        new(OsKind.Windows, true, "x86_64", "10.0.22631", false);
    private static readonly PlatformContext MacArm =
        new(OsKind.Osx, true, "arm64", "23.1.0", true);

    [Fact]
    public void Empty_rules_always_allowed()
    {
        Assert.True(RuleEvaluator.IsAllowed(null, Windows64));
        Assert.True(RuleEvaluator.IsAllowed(new List<Rule>(), MacArm));
    }

    [Fact]
    public void Os_restricted_library_only_applies_to_matching_os()
    {
        var rules = new List<Rule>
        {
            new() { Action = "allow", Os = new OsCondition { Name = "windows" } },
        };
        Assert.True(RuleEvaluator.IsAllowed(rules, Windows64));
        Assert.False(RuleEvaluator.IsAllowed(rules, MacArm));
    }

    [Fact]
    public void Last_matching_rule_wins()
    {
        var rules = new List<Rule>
        {
            new() { Action = "allow" },
            new() { Action = "disallow", Os = new OsCondition { Name = "osx" } },
        };
        Assert.True(RuleEvaluator.IsAllowed(rules, Windows64));
        Assert.False(RuleEvaluator.IsAllowed(rules, MacArm));
    }

    [Fact]
    public void Arch_x86_rule_blocks_64_bit()
    {
        var rules = new List<Rule>
        {
            new() { Action = "allow", Os = new OsCondition { Name = "windows", Arch = "x86" } },
        };
        Assert.False(RuleEvaluator.IsAllowed(rules, Windows64));
        Assert.True(RuleEvaluator.IsAllowed(rules,
            new PlatformContext(OsKind.Windows, false, "x86", "10", false)));
    }

    [Fact]
    public void Feature_rules_respect_feature_map()
    {
        var rules = new List<Rule>
        {
            new() { Action = "allow", Features = new Dictionary<string, bool> { ["has_custom_resolution"] = true } },
        };
        Assert.False(RuleEvaluator.IsAllowed(rules, Windows64, new Dictionary<string, bool>()));
        Assert.True(RuleEvaluator.IsAllowed(rules, Windows64,
            new Dictionary<string, bool> { ["has_custom_resolution"] = true }));
    }

    [Fact]
    public void Embedded_natives_classifier_picks_host_arch_variant()
    {
        Library LwjglNatives(string classifier)
        {
            var name = $"org.lwjgl:lwjgl:3.3.3:{classifier}";
            return new Library
            {
                Name = name,
                Rules = new List<Rule>
                {
                    new() { Action = "allow", Os = new OsCondition { Name = "windows" } },
                    new() { Action = "allow", Os = new OsCondition { Name = "osx" } },
                },
                Downloads = new LibraryDownloads
                {
                    Artifact = new LibraryArtifact
                    {
                        Path = $"org/lwjgl/lwjgl/3.3.3/lwjgl-3.3.3-{classifier}.jar",
                        Url = "https://libraries.minecraft.net/x",
                    },
                },
            };
        }
        var merged = new VersionJson
        {
            Libraries = new List<Library>
            {
                LwjglNatives("natives-windows"),
                LwjglNatives("natives-windows-arm64"),
                LwjglNatives("natives-windows-x86"),
                LwjglNatives("natives-macos"),
                LwjglNatives("natives-macos-arm64"),
            },
        };

        var win64 = new VersionResolver(Windows64, "libs").ResolveLibraries(merged);
        Assert.Single(win64);
        Assert.True(win64[0].IsNative);
        Assert.EndsWith("natives-windows.jar", win64[0].LocalPath);
        // 26.x 的 java.library.path 指向不存在的子目录，LWJGL 只能从 classpath 里的 natives jar 取 dll
        var cp = new VersionResolver(Windows64, "libs").BuildClasspath(win64, "client.jar");
        Assert.Contains("natives-windows.jar", cp);

        var macArm = new VersionResolver(MacArm, "libs").ResolveLibraries(merged);
        Assert.Single(macArm);
        Assert.EndsWith("natives-macos-arm64.jar", macArm[0].LocalPath);

        var win32 = new VersionResolver(
            new PlatformContext(OsKind.Windows, false, "x86", "10", false), "libs")
            .ResolveLibraries(merged);
        Assert.Single(win32);
        Assert.EndsWith("natives-windows-x86.jar", win32[0].LocalPath);
    }

    [Fact]
    public void Library_resolution_picks_platform_native_classifier()
    {
        var lib = new Library
        {
            Name = "org.lwjgl:lwjgl:3.3.1",
            Downloads = new LibraryDownloads
            {
                Artifact = new LibraryArtifact { Path = "lwjgl/lwjgl-3.3.1.jar", Url = "https://m/a" },
                Classifiers = new Dictionary<string, LibraryArtifact>
                {
                    ["natives-windows"] = new() { Path = "lwjgl/n-win.jar", Url = "https://m/nw" },
                    ["natives-macos"] = new() { Path = "lwjgl/n-mac.jar", Url = "https://m/nm" },
                },
            },
            Natives = new Dictionary<string, string>
            {
                ["windows"] = "natives-windows",
                ["osx"] = "natives-macos",
            },
        };
        var mergedVanilla = new VersionJson { Libraries = new List<Library> { lib } };

        var win = new VersionResolver(Windows64, "libs").ResolveLibraries(mergedVanilla);
        Assert.Equal(2, win.Count);
        Assert.Contains(win, l => l.IsNative && l.LocalPath.EndsWith("n-win.jar"));

        var mac = new VersionResolver(MacArm, "libs").ResolveLibraries(mergedVanilla);
        Assert.Contains(mac, l => l.IsNative && l.LocalPath.EndsWith("n-mac.jar"));
        Assert.DoesNotContain(mac, l => l.LocalPath.Contains("n-win"));
    }
}

public class MemoryCalcTests
{
    [Fact]
    public void Auto_leaves_headroom_for_the_system()
    {
        var r = MemoryCalculator.Auto(totalMb: 16_384, freeMb: 10_000, is32BitJava: false);
        Assert.True(r.ReserveMb >= 1536 && r.ReserveMb <= 4096);
        Assert.True(r.AllocMb <= 16_384 - r.ReserveMb);
    }

    [Fact]
    public void Bit32_java_is_capped_at_1_5_gb()
    {
        var r = MemoryCalculator.Auto(32_768, 20_000, is32BitJava: true);
        Assert.Equal(MemoryCalculator.Max32BitMb, r.AllocMb);
        Assert.True(r.CappedBy32Bit);
    }

    [Fact]
    public void Low_free_memory_still_yields_minimum_alloc()
    {
        var r = MemoryCalculator.Auto(8_192, 1_000, is32BitJava: false);
        Assert.True(r.AllocMb >= MemoryCalculator.MinAllocatableMb);
    }
}

public class DependencyResolverTests
{
    [Fact]
    public void Required_chain_resolves_in_dependency_order()
    {
        var graph = new Dictionary<string, DependencyResolver.Node>
        {
            ["A"] = new("A", new List<DependencyResolver.Dep> { new("B", true), new("C", true) }),
            ["B"] = new("B", new List<DependencyResolver.Dep> { new("D", true) }),
            ["C"] = new("C", new List<DependencyResolver.Dep>()),
            ["D"] = new("D", new List<DependencyResolver.Dep>()),
        };
        var result = DependencyResolver.Resolve("A", graph);
        Assert.Equal(3, result.OrderedRequired.Count);
        var order = result.OrderedRequired.ToList();
        Assert.True(order.IndexOf("D") < order.IndexOf("B"));
        Assert.Empty(result.Missing);
        Assert.Empty(result.Cycles);
    }

    [Fact]
    public void Optional_deps_are_listed_but_not_installed()
    {
        var graph = new Dictionary<string, DependencyResolver.Node>
        {
            ["A"] = new("A", new List<DependencyResolver.Dep> { new("O", false) }),
            ["O"] = new("O", new List<DependencyResolver.Dep>()),
        };
        var result = DependencyResolver.Resolve("A", graph);
        Assert.Contains("O", result.Optional);
        Assert.DoesNotContain("O", result.OrderedRequired);
    }

    [Fact]
    public void Cycles_are_reported_not_looped()
    {
        var graph = new Dictionary<string, DependencyResolver.Node>
        {
            ["A"] = new("A", new List<DependencyResolver.Dep> { new("B", true) }),
            ["B"] = new("B", new List<DependencyResolver.Dep> { new("A", true) }),
        };
        var result = DependencyResolver.Resolve("A", graph);
        Assert.NotEmpty(result.Cycles); // detected
        Assert.Contains("B", result.OrderedRequired); // and still resolved once
    }

    [Fact]
    public void Missing_deps_are_reported()
    {
        var graph = new Dictionary<string, DependencyResolver.Node>
        {
            ["A"] = new("A", new List<DependencyResolver.Dep> { new("GONE", true) }),
        };
        var result = DependencyResolver.Resolve("A", graph);
        Assert.Contains("GONE", result.Missing);
    }
}

public class MirrorWhitelistTests
{
    private const string Mirror = "https://mirror.example.com";

    [Fact]
    public void Mojang_manifest_host_is_rewritten()
    {
        var url = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
        Assert.Equal(Mirror + "/mc/game/version_manifest_v2.json",
            MirrorUrls.TryRewrite(url, Mirror));
    }

    [Fact]
    public void Asset_host_maps_to_assets_prefix()
    {
        var url = "https://resources.download.minecraft.net/ab/abcdef";
        Assert.Equal(Mirror + "/assets/ab/abcdef", MirrorUrls.TryRewrite(url, Mirror));
    }

    [Fact]
    public void Forge_files_host_strips_maven_prefix()
    {
        var url = "https://files.minecraftforge.net/maven/net/minecraftforge/forge/1.20-46/forge-1.20-46-installer.jar";
        Assert.Equal(Mirror + "/maven/net/minecraftforge/forge/1.20-46/forge-1.20-46-installer.jar",
            MirrorUrls.TryRewrite(url, Mirror));
    }

    [Theory]
    [InlineData("https://cdn.modrinth.com/data/abc/versions/1/mod.jar")]
    [InlineData("https://mediafilez.forgecdn.net/files/1/2/file.jar")]
    [InlineData("https://example.com/anything.jar")]
    public void Third_party_hosts_are_never_rewritten(string url)
    {
        Assert.Null(MirrorUrls.TryRewrite(url, Mirror));
    }

    [Fact]
    public void Non_whitelisted_urls_have_single_candidate()
    {
        var candidates = MirrorUrls.Candidates("https://cdn.example.com/x.zip", preferMirror: false, Mirror);
        Assert.Single(candidates);
    }
}

public class MavenCoordinateTests
{
    [Fact]
    public void Basic_coordinate_maps_to_path()
    {
        Assert.Equal("net/fabricmc/fabric-loader/0.15.11/fabric-loader-0.15.11.jar",
            VersionResolver.MavenCoordinateToPath("net.fabricmc:fabric-loader:0.15.11"));
    }

    [Fact]
    public void Classifier_is_appended()
    {
        Assert.Equal("a/b/c/1/c-1-client.jar",
            VersionResolver.MavenCoordinateToPath("a.b:c:1:client"));
    }
}

public class ModrinthCompatibilityTests
{
    private static ModrinthVersion V(string type, string date, string[] games, string[] loaders) => new()
    {
        Id = date, Name = date, VersionType = type, DatePublished = date,
        GameVersions = games.ToList(), Loaders = loaders.ToList(),
    };

    [Theory]
    [InlineData(ProjectKind.Mod, "Fabric", "fabric")]
    [InlineData(ProjectKind.Mod, "NeoForge", "neoforge")]
    [InlineData(ProjectKind.Mod, "无", null)]
    [InlineData(ProjectKind.Mod, "", null)]
    // 资源包/光影/数据包/整合包的文件 loaders 是 minecraft/iris/datapack，不能按 Fabric 过滤
    [InlineData(ProjectKind.ResourcePack, "Fabric", null)]
    [InlineData(ProjectKind.Shader, "Forge", null)]
    [InlineData(ProjectKind.Datapack, "Quilt", null)]
    public void Loader_filter_only_applies_to_mods(ProjectKind kind, string instanceLoader, string? expected)
    {
        Assert.Equal(expected, ModrinthClient.ResolveLoaderFilter(kind, instanceLoader));
    }

    [Fact]
    public void Resource_pack_is_compatible_without_loader_filter()
    {
        var pack = V("release", "2025-01-01T00:00:00Z", new[] { "1.21.1" }, new[] { "minecraft" });
        Assert.True(ModrinthClient.IsCompatible(pack, "1.21.1", ModrinthClient.ResolveLoaderFilter(ProjectKind.ResourcePack, "Fabric")));
        // 同一文件若当成 mod 过滤则被拒——这正是修掉的 bug
        Assert.False(ModrinthClient.IsCompatible(pack, "1.21.1", "fabric"));
    }

    [Fact]
    public void PickBest_prefers_newest_release_and_never_returns_incompatible()
    {
        var versions = new List<ModrinthVersion>
        {
            V("beta",    "2025-03-01T00:00:00Z", new[] { "1.21.1" }, new[] { "fabric" }),
            V("release", "2025-02-01T00:00:00Z", new[] { "1.21.1" }, new[] { "fabric" }),
            V("release", "2025-04-01T00:00:00Z", new[] { "1.20.4" }, new[] { "fabric" }),
            V("release", "2025-05-01T00:00:00Z", new[] { "1.21.1" }, new[] { "forge" }),
        };
        var best = ModrinthClient.PickBestVersion(versions, "1.21.1", "fabric");
        Assert.Equal("2025-02-01T00:00:00Z", best?.Id);
        Assert.Null(ModrinthClient.PickBestVersion(versions, "1.19.2", "fabric"));
    }

    [Theory]
    [InlineData(null, "downloads")]
    [InlineData("下载量", "downloads")]
    [InlineData("相关度", "relevance")]
    [InlineData("最近更新", "updated")]
    [InlineData("最新发布", "newest")]
    public void Sort_labels_map_to_modrinth_index(string? label, string expected)
    {
        Assert.Equal(expected, ModrinthClient.SortIndex(label));
    }
}

public class OfflineAccountTests
{
    [Fact]
    public void Offline_uuid_is_deterministic_v3()
    {
        var a = OfflineAccount.CreateUuid("Steve");
        Assert.Equal(a, OfflineAccount.CreateUuid("Steve"));
        Assert.NotEqual(a, OfflineAccount.CreateUuid("Alex"));
        Assert.Equal(32, a.Length);
        Assert.Equal('3', a[12]);                      // UUID version 3
        Assert.Contains(a[16], "89ab");                // IETF variant
        Assert.True(Guid.TryParseExact(a, "N", out _));
    }

    [Theory]
    [InlineData("Steve", true)]
    [InlineData("a_b_3", true)]
    [InlineData("ab", false)]                          // 太短
    [InlineData("abcdefghijklmnopq", false)]           // 17 位
    [InlineData("名字", false)]
    [InlineData("a b c", false)]
    [InlineData("", false)]
    public void Name_validation(string name, bool ok) => Assert.Equal(ok, OfflineAccount.IsValidName(name));

    [Fact]
    public async Task Store_adds_offline_account_once_and_never_persists_a_token()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var file = Path.Combine(dir, "accounts.json");
            var store = new AccountStore(file, new NullCredentialStore(), null!);
            var first = await store.AddOfflineAsync(" Steve ");
            var again = await store.AddOfflineAsync("Steve");
            Assert.Same(first, again);
            Assert.True(first.IsOffline);
            Assert.Single(await store.ListAsync());
            await Assert.ThrowsAsync<ArgumentException>(() => store.AddOfflineAsync("x"));
            var json = await File.ReadAllTextAsync(file);
            Assert.DoesNotContain("accessToken", json, StringComparison.OrdinalIgnoreCase);
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class NullCredentialStore : ICredentialStore
    {
        public string? Get(string key) => null;
        public void Set(string key, string value) { }
        public void Delete(string key) { }
    }
}

public class PerformanceTuningTests
{
    [Theory]
    [InlineData(4096, 8, HardwareTier.Low)]
    [InlineData(16384, 4, HardwareTier.Low)]
    [InlineData(8192, 8, HardwareTier.Medium)]
    [InlineData(32768, 16, HardwareTier.High)]
    public void Classify_by_memory_and_cores(long mb, int cores, HardwareTier expected) =>
        Assert.Equal(expected, PerformanceTuning.Classify(mb, cores));

    [Theory]
    [InlineData(0, 3072)]
    [InlineData(30, 4096)]
    [InlineData(100, 6144)]
    [InlineData(300, 8192)]
    public void Memory_follows_mod_count_on_a_big_machine(int mods, int expected) =>
        Assert.Equal(expected, PerformanceTuning.RecommendMemoryMb(65536, 50000, false, mods));

    [Fact]
    public void Memory_never_exceeds_what_the_machine_can_spare()
    {
        var mb = PerformanceTuning.RecommendMemoryMb(8192, 6000, false, 300);
        Assert.True(mb <= MemoryCalculator.Auto(8192, 6000, false).AllocMb);
        Assert.True(mb >= MemoryCalculator.MinAllocatableMb);
    }

    [Fact]
    public void Jvm_flags_use_bigger_regions_only_for_big_heaps()
    {
        Assert.Contains("-XX:G1HeapRegionSize=8M", PerformanceTuning.JvmFlags(4096));
        Assert.Contains("-XX:G1HeapRegionSize=16M", PerformanceTuning.JvmFlags(16384));
        Assert.DoesNotContain(PerformanceTuning.JvmFlags(4096), f => f.StartsWith("-Xm"));
    }

    [Fact]
    public void Extra_jvm_args_keep_only_dash_options()
    {
        var args = PerformanceTuning.ParseExtraJvmArgs("  -XX:+UseG1GC   notanoption  -Dfoo=bar ");
        Assert.Equal(new[] { "-XX:+UseG1GC", "-Dfoo=bar" }, args);
        Assert.Empty(PerformanceTuning.ParseExtraJvmArgs(null));
    }

    [Fact]
    public void Options_only_move_toward_lighter_settings_and_keep_other_lines()
    {
        var original = "version:3955\r\nrenderDistance:24\r\nsimulationDistance:5\r\nparticles:0\r\nlang:zh_cn\r\n";
        var (text, changes) = PerformanceTuning.ApplyOptions(original,
            PerformanceTuning.OptionsFor(HardwareTier.Low), addMissing: false);

        Assert.Contains("renderDistance:8", text);          // 24 → 8，调低
        Assert.Contains("simulationDistance:5", text);      // 用户已经更低，保留
        Assert.Contains("particles:2", text);               // 粒子 0(全部) → 2(最少)
        Assert.Contains("lang:zh_cn", text);                // 无关行原样保留
        Assert.Contains("\r\n", text);                      // 保留 CRLF
        Assert.DoesNotContain(changes, c => c.Key == "simulationDistance");
        Assert.DoesNotContain("maxFps", text);              // addMissing=false 不新增
    }

    [Fact]
    public void Options_never_raise_distance_on_high_tier()
    {
        var (text, changes) = PerformanceTuning.ApplyOptions("renderDistance:10\n",
            PerformanceTuning.OptionsFor(HardwareTier.High), addMissing: false);
        Assert.Empty(changes);
        Assert.Contains("renderDistance:10", text);
    }

    [Fact]
    public void Missing_keys_are_only_written_when_lighter_than_the_game_default()
    {
        var (low, lowChanges) = PerformanceTuning.ApplyOptions(null,
            PerformanceTuning.OptionsFor(HardwareTier.Low), addMissing: true);
        Assert.Contains("renderDistance:8", low);
        Assert.NotEmpty(lowChanges);

        // 高配档的渲染距离目标（16）比默认（12）还高：不写，不让画面“变重”；模拟距离 10 < 12 可以写
        var (high, highChanges) = PerformanceTuning.ApplyOptions(null,
            PerformanceTuning.OptionsFor(HardwareTier.High), addMissing: true);
        Assert.DoesNotContain("renderDistance", high);
        Assert.Single(highChanges);
    }

    [Theory]
    [InlineData("Fabric", "sodium")]
    [InlineData("Quilt", "sodium")]
    [InlineData("Forge", "embeddium")]
    [InlineData("NeoForge", "embeddium")]
    public void Perf_mods_by_loader(string loader, string expectedSlug) =>
        Assert.Contains(PerformanceTuning.PerfModsFor(loader), m => m.Slug == expectedSlug);

    [Fact]
    public void Vanilla_has_no_perf_mods() => Assert.Empty(PerformanceTuning.PerfModsFor("无"));

    [Fact]
    public void Mod_presence_matches_by_filename_prefix_not_substring()
    {
        Assert.True(PerformanceTuning.IsModPresent(new[] { "sodium-fabric-0.5.11+mc1.21.jar" }, "sodium"));
        Assert.True(PerformanceTuning.IsModPresent(new[] { "ferritecore-7.0.0-fabric.jar" }, "ferrite-core"));
        Assert.False(PerformanceTuning.IsModPresent(new[] { "reeses-sodium-options-1.8.jar" }, "sodium"));
        Assert.False(PerformanceTuning.IsModPresent(new[] { "sodium-fabric.jar.disabled" }, "sodium"));
    }
}

public class QuiltCompatibilityTests
{
    private static ModrinthVersion V(string date, params string[] loaders) => new()
    {
        Id = date, Name = date, VersionType = "release", DatePublished = date,
        GameVersions = new List<string> { "1.21.1" }, Loaders = loaders.ToList(),
    };

    [Fact]
    public void Quilt_instances_accept_fabric_mods_but_not_forge()
    {
        Assert.True(ModrinthClient.IsCompatible(V("2025-01-01T00:00:00Z", "fabric"), "1.21.1", "quilt"));
        Assert.False(ModrinthClient.IsCompatible(V("2025-01-01T00:00:00Z", "forge"), "1.21.1", "quilt"));
        Assert.False(ModrinthClient.IsCompatible(V("2025-01-01T00:00:00Z", "quilt"), "1.21.1", "fabric"));
    }

    [Fact]
    public void Native_quilt_file_wins_over_newer_fabric_file()
    {
        var quilt = V("2025-01-01T00:00:00Z", "quilt");
        var fabric = V("2025-06-01T00:00:00Z", "fabric");
        Assert.Same(quilt, ModrinthClient.PickBestVersion(new[] { fabric, quilt }, "1.21.1", "quilt"));
    }
}
