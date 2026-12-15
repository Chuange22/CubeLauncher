using System.Text;

namespace CubeLauncher.Core;

public enum HardwareTier { Low, Medium, High }

/// <summary>
/// 一键优化的“知识”部分：纯函数，不碰磁盘/网络，便于测试。
/// 取舍：只做稳妥、可撤销的事（内存、成熟的 GC 参数、画面选项、公认的性能 Mod），
/// 不搞“玄学”参数，也不动用户已经调好的选项以外的东西。
/// </summary>
public static class PerformanceTuning
{
    public static HardwareTier Classify(long totalMemoryMb, int logicalCores)
    {
        if (totalMemoryMb <= 6 * 1024 || logicalCores <= 4) return HardwareTier.Low;
        if (totalMemoryMb >= 15 * 1024 && logicalCores >= 8) return HardwareTier.High;
        return HardwareTier.Medium;
    }

    public static string TierName(HardwareTier tier) => tier switch
    {
        HardwareTier.Low => "入门",
        HardwareTier.High => "高配",
        _ => "主流",
    };

    /// <summary>
    /// 按“装了多少 Mod”给游戏内存，而不是一味给满：给太多会让垃圾回收卡顿。
    /// 结果不会超过 <see cref="MemoryCalculator.Auto"/> 算出的上限（要给系统留余地）。
    /// </summary>
    public static int RecommendMemoryMb(long totalMb, long freeMb, bool is32BitJava, int modCount)
    {
        var want = modCount switch
        {
            0 => 3072,
            <= 40 => 4096,
            <= 150 => 6144,
            _ => 8192,
        };
        var ceiling = MemoryCalculator.Auto(totalMb, freeMb, is32BitJava).AllocMb;
        var mb = Math.Min(want, ceiling);
        if (mb >= 1024) mb = mb / 256 * 256; // 取整到 256 MB，界面上更好看
        return Math.Max(MemoryCalculator.MinAllocatableMb, mb);
    }

    /// <summary>
    /// G1 参数集（Aikar flags 的稳妥子集，Java 8~21 通用）：压低 GC 停顿，减少“卡一下”。
    /// 不含 AlwaysPreTouch（会明显拖慢启动）。
    /// </summary>
    public static IReadOnlyList<string> JvmFlags(int allocMb)
    {
        var region = allocMb >= 12 * 1024 ? "16M" : "8M";
        return new[]
        {
            "-XX:+UseG1GC",
            "-XX:+ParallelRefProcEnabled",
            "-XX:MaxGCPauseMillis=200",
            "-XX:+UnlockExperimentalVMOptions",
            "-XX:+DisableExplicitGC",
            "-XX:G1NewSizePercent=30",
            "-XX:G1MaxNewSizePercent=40",
            $"-XX:G1HeapRegionSize={region}",
            "-XX:G1ReservePercent=20",
            "-XX:G1HeapWastePercent=5",
            "-XX:G1MixedGCCountTarget=4",
            "-XX:InitiatingHeapOccupancyPercent=15",
            "-XX:G1MixedGCLiveThresholdPercent=90",
            "-XX:G1RSetUpdatingPauseTimePercent=5",
            "-XX:SurvivorRatio=32",
            "-XX:+PerfDisableSharedMem",
            "-XX:MaxTenuringThreshold=1",
        };
    }

    /// <summary>用户填写的额外参数：按空白切开，只接受以 - 开头的片段（防止误填路径/命令）。</summary>
    public static IReadOnlyList<string> ParseExtraJvmArgs(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? Array.Empty<string>()
            : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                  .Where(t => t.StartsWith('-')).ToList();

    // ---------------- options.txt ----------------

    /// <summary>各档位的画面选项。键名取自 Minecraft 的 options.txt。</summary>
    public static IReadOnlyDictionary<string, string> OptionsFor(HardwareTier tier) => tier switch
    {
        HardwareTier.Low => new Dictionary<string, string>
        {
            ["renderDistance"] = "8",
            ["simulationDistance"] = "6",
            ["entityDistanceScaling"] = "0.75",
            ["particles"] = "2",          // 最少
            ["biomeBlendRadius"] = "1",
            ["mipmapLevels"] = "2",
            ["maxFps"] = "60",
            ["entityShadows"] = "false",
        },
        HardwareTier.Medium => new Dictionary<string, string>
        {
            ["renderDistance"] = "12",
            ["simulationDistance"] = "8",
            ["entityDistanceScaling"] = "1.0",
            ["particles"] = "1",          // 减少
            ["biomeBlendRadius"] = "3",
        },
        _ => new Dictionary<string, string>
        {
            ["renderDistance"] = "16",
            ["simulationDistance"] = "10",
        },
    };

    // Minecraft 的默认值（options.txt 缺键时游戏使用的值）
    private static readonly Dictionary<string, string> GameDefaults = new()
    {
        ["renderDistance"] = "12",
        ["simulationDistance"] = "12",
        ["entityDistanceScaling"] = "1.0",
        ["particles"] = "0",
        ["biomeBlendRadius"] = "2",
        ["mipmapLevels"] = "4",
        ["maxFps"] = "120",
        ["entityShadows"] = "true",
    };

    public sealed record OptionChange(string Key, string? Old, string New);

    /// <summary>
    /// 把调整合并进 options.txt 的文本，保留其余行与换行风格。
    /// <paramref name="addMissing"/> 为 false 时只改已存在的键（旧版本里不存在的键不去乱加）。
    /// 数值型选项只会往更省资源的方向改，用户自己调得更低的保留。
    /// </summary>
    public static (string Text, IReadOnlyList<OptionChange> Changes) ApplyOptions(
        string? original, IReadOnlyDictionary<string, string> tweaks, bool addMissing)
    {
        var newline = original?.Contains("\r\n") == true ? "\r\n" : "\n";
        var lines = (original ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);

        var changes = new List<OptionChange>();
        foreach (var (key, value) in tweaks)
        {
            var idx = lines.FindIndex(l => l.StartsWith(key + ":", StringComparison.Ordinal));
            if (idx < 0)
            {
                // 文件里没有这个键 = 游戏用默认值；只有新值比默认值更省资源才写入
                if (!addMissing || (GameDefaults.TryGetValue(key, out var def) && !WouldHelp(key, def, value))) continue;
                lines.Add($"{key}:{value}");
                changes.Add(new OptionChange(key, null, value));
                continue;
            }
            var old = lines[idx][(key.Length + 1)..];
            if (old == value) continue;
            if (!WouldHelp(key, old, value)) continue; // 用户自己已经调得更省资源，保留
            lines[idx] = $"{key}:{value}";
            changes.Add(new OptionChange(key, old, value));
        }

        var sb = new StringBuilder();
        foreach (var l in lines) sb.Append(l).Append(newline);
        return (sb.ToString(), changes);
    }

    // 数值型选项只往“更省资源”的方向改：距离类取更小的；粒子是数字越大越少；其余（布尔、帧率）直接设置。
    private static bool WouldHelp(string key, string old, string value)
    {
        if (!double.TryParse(old, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var o) ||
            !double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n))
            return true;
        return key switch
        {
            "particles" => n > o,
            "renderDistance" or "simulationDistance" or "entityDistanceScaling"
                or "biomeBlendRadius" or "mipmapLevels" => n < o,
            _ => true,
        };
    }

    public static string DescribeOption(string key) => key switch
    {
        "renderDistance" => "渲染距离",
        "simulationDistance" => "模拟距离",
        "entityDistanceScaling" => "实体渲染距离",
        "particles" => "粒子效果",
        "biomeBlendRadius" => "生物群系过渡",
        "mipmapLevels" => "Mipmap 级别",
        "maxFps" => "最大帧率",
        "entityShadows" => "实体阴影",
        _ => key,
    };

    // ---------------- 性能 Mod ----------------

    public sealed record PerfMod(string Slug, string Name, string Why);

    /// <summary>各加载器上公认、互相兼容的性能 Mod（Modrinth slug）。原版没有加载器，返回空。</summary>
    public static IReadOnlyList<PerfMod> PerfModsFor(string loader) => loader switch
    {
        "Fabric" or "Quilt" => new PerfMod[]
        {
            new("sodium", "Sodium", "重写渲染引擎，帧数提升最明显"),
            new("lithium", "Lithium", "优化游戏逻辑，降低服务端/单人卡顿"),
            new("ferrite-core", "FerriteCore", "减少内存占用"),
            new("modernfix", "ModernFix", "加快启动，修复内存浪费"),
            new("immediatelyfast", "ImmediatelyFast", "加速界面与文字绘制"),
            new("entityculling", "Entity Culling", "不渲染看不见的实体"),
        },
        "Forge" or "NeoForge" => new PerfMod[]
        {
            new("embeddium", "Embeddium", "重写渲染引擎，帧数提升最明显"),
            new("ferrite-core", "FerriteCore", "减少内存占用"),
            new("modernfix", "ModernFix", "加快启动，修复内存浪费"),
            new("entityculling", "Entity Culling", "不渲染看不见的实体"),
        },
        _ => Array.Empty<PerfMod>(),
    };

    /// <summary>mods 目录里是否已经有这个 Mod（按文件名前缀判断，避免把 “xx-sodium-options” 当成 sodium）。</summary>
    public static bool IsModPresent(IEnumerable<string> fileNames, string slug)
    {
        static string Norm(string s) => new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        var key = Norm(slug);
        return fileNames.Any(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                                  && Norm(Path.GetFileName(f)).StartsWith(key, StringComparison.Ordinal));
    }
}
