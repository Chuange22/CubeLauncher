using System.Text.Json;

namespace CubeLauncher.Core;

/// <summary>Merges a child version json with its inheritsFrom parents (child wins).</summary>
public static class VersionMerger
{
    public static VersionJson Merge(VersionJson parent, VersionJson child)
    {
        return new VersionJson
        {
            Id = child.Id ?? parent.Id,
            InheritsFrom = child.InheritsFrom,
            Type = child.Type ?? parent.Type,
            MainClass = child.MainClass ?? parent.MainClass,
            MinecraftArguments = MergeStringArgs(parent.MinecraftArguments, child.MinecraftArguments),
            Arguments = MergeArguments(parent.Arguments, child.Arguments),
            Libraries = MergeLibraries(parent.Libraries, child.Libraries),
            Downloads = child.Downloads ?? parent.Downloads,
            AssetIndex = child.AssetIndex ?? parent.AssetIndex,
            Assets = child.Assets ?? parent.Assets,
            JavaVersion = child.JavaVersion ?? parent.JavaVersion,
            MinimumLauncherVersion = child.MinimumLauncherVersion ?? parent.MinimumLauncherVersion,
            ReleaseTime = child.ReleaseTime ?? parent.ReleaseTime,
            Time = child.Time ?? parent.Time,
            Extra = child.Extra ?? parent.Extra,
        };
    }

    /// <summary>Loads a version json and walks up its inheritsFrom chain, returning the merged root.</summary>
    public static async Task<VersionJson> LoadMergedAsync(Func<string, CancellationToken, Task<VersionJson?>> loadById,
        string versionId, CancellationToken ct = default)
    {
        var chain = new List<VersionJson>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = versionId;
        while (true)
        {
            if (!seen.Add(current))
                throw new InvalidOperationException($"inheritsFrom 链存在循环: {current}");
            var json = await loadById(current, ct)
                ?? throw new FileNotFoundException($"找不到版本 json: {current}");
            chain.Add(json);
            if (json.InheritsFrom is null) break;
            current = json.InheritsFrom;
            ct.ThrowIfCancellationRequested();
        }
        // chain[0] is the child; merge from the root parent down.
        var merged = chain[^1];
        for (var i = chain.Count - 2; i >= 0; i--)
            merged = Merge(merged, chain[i]);
        return merged;
    }

    private static string? MergeStringArgs(string? parent, string? child)
    {
        if (child is null) return parent;
        if (parent is null) return child;
        return parent + " " + child;
    }

    private static ArgumentSet? MergeArguments(ArgumentSet? parent, ArgumentSet? child)
    {
        if (parent is null) return child;
        if (child is null) return parent;
        var game = new List<JsonElement>(parent.Game); game.AddRange(child.Game);
        var jvm = new List<JsonElement>(parent.Jvm); jvm.AddRange(child.Jvm);
        return new ArgumentSet { Game = game, Jvm = jvm };
    }

    private static List<Library>? MergeLibraries(List<Library>? parent, List<Library>? child)
    {
        if (parent is null) return child;
        if (child is null) return parent;
        // Parent first, child last so a child can shadow a parent dependency
        // on the classpath, consistent with official launcher behaviour.
        var result = new List<Library>(parent);
        result.AddRange(child);
        return result;
    }
}

public sealed record ResolvedLibrary(
    LibraryArtifact Artifact,
    string LocalPath,
    bool IsNative,
    IReadOnlyList<string> ExtractExcludes)
{
    /// <summary>
    /// 1.19+ 把 natives 做成 “…:natives-windows” 这种普通坐标的 jar。官方启动器把它们放进 classpath，
    /// 由 LWJGL 自己从 classpath 里解出 dll（26.x 起 java.library.path 指向一个不存在的子目录，只靠这条路）。
    /// 我们既解压到 natives 目录（兼容老版本的 java.library.path），也保留在 classpath 上。
    /// </summary>
    public bool KeepOnClasspath { get; init; }
}

/// <summary>
/// Turns a merged version json into the concrete set of libraries, classpath
/// entries and native extraction jobs for the current platform.
/// </summary>
public sealed class VersionResolver
{
    private readonly PlatformContext _ctx;
    private readonly string _librariesRoot;

    public VersionResolver(PlatformContext ctx, string librariesRoot)
    {
        _ctx = ctx;
        _librariesRoot = librariesRoot;
    }

    /// <summary>规则的 os.name 到 classifier 基础名的映射（lwjgl 用 macos 而不是 osx）。</summary>
    private string NativesBaseClassifier => _ctx.Os switch
    {
        OsKind.Windows => "natives-windows",
        OsKind.Osx => "natives-macos",
        _ => "natives-linux",
    };

    public List<ResolvedLibrary> ResolveLibraries(VersionJson merged,
        IReadOnlyDictionary<string, bool>? features = null)
    {
        var result = new List<ResolvedLibrary>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Modern (1.19+) natives: coordinate-embedded classifier such as
        // "...:3.3.3:natives-windows-arm64". Rules only filter OS; the host-arch
        // variant among the siblings must be chosen here.
        var nativeGroups = new Dictionary<string, List<(string Classifier, Library Lib, LibraryArtifact Artifact)>>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var lib in merged.Libraries ?? new List<Library>())
        {
            if (!RuleEvaluator.IsAllowed(lib.Rules, _ctx, features)) continue;

            var parts = lib.Name.Split(':');
            string? embeddedNatives = parts.Length >= 4 &&
                parts[3].StartsWith("natives-", StringComparison.Ordinal) ? parts[3] : null;

            LibraryArtifact? main = lib.Downloads?.Artifact;
            if (main is null && lib.Downloads is null && lib.Url is not null)
            {
                // Legacy maven style: derive path from the coordinate.
                var path = MavenCoordinateToPath(lib.Name);
                if (path is not null)
                    main = new LibraryArtifact { Path = path, Url = lib.Url.TrimEnd('/') + "/" + path };
            }
            if (main is not null)
            {
                if (embeddedNatives is not null)
                {
                    var baseCoord = string.Join(":", parts.Take(3));
                    if (!nativeGroups.TryGetValue(baseCoord, out var list))
                        nativeGroups[baseCoord] = list = new List<(string, Library, LibraryArtifact)>();
                    list.Add((embeddedNatives, lib, main));
                }
                else if (seenPaths.Add(main.Path))
                {
                    result.Add(ToResolved(main, isNative: false, lib.Extract));
                }
            }

            if (lib.Natives is not null &&
                lib.Natives.TryGetValue(_ctx.OsRuleName, out var classifierTemplate))
            {
                var classifier = classifierTemplate.Replace("${arch}", _ctx.Is64Bit ? "64" : "32");
                if (lib.Downloads?.Classifiers is not null &&
                    lib.Downloads.Classifiers.TryGetValue(classifier, out var native) &&
                    seenPaths.Add(native.Path))
                {
                    result.Add(ToResolved(native, isNative: true, lib.Extract));
                }
            }
        }

        foreach (var group in nativeGroups.Values)
        {
            var chosen = PickNativeVariant(group);
            if (chosen.Artifact is not null && seenPaths.Add(chosen.Artifact.Path))
                result.Add(ToResolved(chosen.Artifact, isNative: true, chosen.Lib?.Extract) with { KeepOnClasspath = true });
        }
        return result;
    }

    /// <summary>
    /// Chooses the natives variant for this host: arch-qualified variant when one
    /// exists for the host arch (e.g. natives-windows-arm64 on ARM64,
    /// natives-windows-x86 on 32-bit), otherwise the plain os variant.
    /// </summary>
    private (string? Classifier, Library? Lib, LibraryArtifact? Artifact) PickNativeVariant(
        List<(string Classifier, Library Lib, LibraryArtifact Artifact)> group)
    {
        var baseClassifier = NativesBaseClassifier;
        if (!_ctx.Is64Bit)
        {
            var x86 = group.FirstOrDefault(g =>
                g.Classifier.Equals(baseClassifier + "-x86", StringComparison.OrdinalIgnoreCase));
            if (x86.Artifact is not null) return x86;
        }
        else if (_ctx.ArchClassifier == "arm64")
        {
            var arm = group.FirstOrDefault(g =>
                g.Classifier.Equals(baseClassifier + "-arm64", StringComparison.OrdinalIgnoreCase));
            if (arm.Artifact is not null) return arm;
        }
        var plain = group.FirstOrDefault(g =>
            g.Classifier.Equals(baseClassifier, StringComparison.OrdinalIgnoreCase));
        if (plain.Artifact is not null) return plain;
        // Fallback: whatever variant exists for this OS (e.g. only plain names).
        var any = group.FirstOrDefault(g =>
            g.Classifier.StartsWith(baseClassifier, StringComparison.OrdinalIgnoreCase));
        return any.Artifact is not null ? any : (null, null, null);
    }

    private ResolvedLibrary ToResolved(LibraryArtifact artifact, bool isNative, ExtractRule? extract) =>
        new(artifact,
            Path.Combine(_librariesRoot, artifact.Path.Replace('/', Path.DirectorySeparatorChar)),
            isNative,
            extract?.Exclude ?? (isNative ? new List<string> { "META-INF/" } : new List<string>()));

    public string BuildClasspath(IEnumerable<ResolvedLibrary> libs, string clientJarPath)
    {
        var sep = _ctx.ClasspathSeparatorChar;
        var entries = libs.Where(l => !l.IsNative || l.KeepOnClasspath).Select(l => l.LocalPath).Append(clientJarPath);
        return string.Join(sep, entries);
    }

    /// <summary>Converts "group:artifact:version[:classifier]" to a maven path.</summary>
    public static string? MavenCoordinateToPath(string coordinate)
    {
        var parts = coordinate.Split(':');
        if (parts.Length < 3) return null;
        var groupPath = parts[0].Replace('.', '/');
        var artifact = parts[1];
        var version = parts[2];
        var classifier = parts.Length >= 4 ? "-" + parts[3] : "";
        var file = $"{artifact}-{version}{classifier}.jar";
        return $"{groupPath}/{artifact}/{version}/{file}";
    }

    /// <summary>
    /// Expands modern (arguments) and legacy (minecraftArguments) argument lists
    /// into plain strings, applying rule evaluation and ${var} substitution.
    /// </summary>
    public static List<string> ExpandArguments(VersionJson merged, ArgumentSetPart part,
        PlatformContext ctx, IReadOnlyDictionary<string, string> variables,
        IReadOnlyDictionary<string, bool>? features = null)
    {
        var result = new List<string>();
        if (merged.Arguments is not null)
        {
            var raw = part == ArgumentSetPart.Game ? merged.Arguments.Game : merged.Arguments.Jvm;
            foreach (var element in raw)
                result.AddRange(ExpandArgumentElement(element, ctx, features));
        }
        else if (part == ArgumentSetPart.Game && merged.MinecraftArguments is not null)
        {
            result.AddRange(merged.MinecraftArguments.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }

        for (var i = 0; i < result.Count; i++)
            result[i] = Substitute(result[i], variables);
        return result;
    }

    private static IEnumerable<string> ExpandArgumentElement(JsonElement element, PlatformContext ctx,
        IReadOnlyDictionary<string, bool>? features)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            if (element.GetString() is { } s) yield return s;
            yield break;
        }
        if (element.ValueKind != JsonValueKind.Object) yield break;

        List<Rule>? rules = null;
        if (element.TryGetProperty("rules", out var rulesEl))
            rules = JsonDefaults.Deserialize<List<Rule>>(rulesEl.GetRawText());
        if (!RuleEvaluator.IsAllowed(rules, ctx, features)) yield break;

        if (element.TryGetProperty("value", out var valueEl))
        {
            if (valueEl.ValueKind == JsonValueKind.String)
            {
                if (valueEl.GetString() is { } s) yield return s;
            }
            else if (valueEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in valueEl.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
                        yield return s;
            }
        }
    }

    public static string Substitute(string input, IReadOnlyDictionary<string, string> variables)
    {
        var start = input.IndexOf("${", StringComparison.Ordinal);
        if (start < 0) return input;
        var sb = new System.Text.StringBuilder(input.Length + 32);
        var i = 0;
        while (i < input.Length)
        {
            if (input[i] == '$' && i + 1 < input.Length && input[i + 1] == '{')
            {
                var end = input.IndexOf('}', i + 2);
                if (end < 0) { sb.Append(input, i, input.Length - i); break; }
                var key = input.Substring(i + 2, end - i - 2);
                sb.Append(variables.TryGetValue(key, out var value) ? value : "");
                i = end + 1;
            }
            else
            {
                sb.Append(input[i]);
                i++;
            }
        }
        return sb.ToString();
    }
}

public enum ArgumentSetPart { Game, Jvm }
