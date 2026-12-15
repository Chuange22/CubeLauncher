namespace CubeLauncher.Core;

/// <summary>
/// Rewrites only known first-party hosts (version manifest, libraries, assets,
/// loader metadata) to the configured mirror. Arbitrary URLs are returned
/// unchanged so community content is never silently redirected.
/// </summary>
public static class MirrorUrls
{
    public sealed record MirrorRule(string OfficialHost, string MirrorPrefixForPath);

    // BMCLAPI-compatible layout. The mirror base is data, not hardcoded policy:
    // callers pass the configured base; tests exercise the whitelist behaviour.
    public static IReadOnlyList<MirrorRule> BuildRules(string mirrorBase)
    {
        var m = mirrorBase.TrimEnd('/');
        return new List<MirrorRule>
        {
            new("launchermeta.mojang.com", m),
            new("piston-meta.mojang.com", m),
            new("piston-data.mojang.com", m),
            new("launcher.mojang.com", m),
            new("resources.download.minecraft.net", m + "/assets"),
            new("libraries.minecraft.net", m + "/maven"),
            new("maven.minecraftforge.net", m + "/maven"),
            new("files.minecraftforge.net", m + "/maven")
            {
                // files.minecraftforge.net serves under /maven/... — strip it.
            },
            new("maven.neoforged.net", m + "/maven"),
            new("meta.fabricmc.net", m + "/fabric-meta"),
            new("maven.quiltmc.org", m + "/maven"),
        };
    }

    public const string DefaultMirrorBase = "https://bmclapi2.bangbang93.com";

    /// <summary>Returns the mirror URL when the host is whitelisted, otherwise null.</summary>
    public static string? TryRewrite(string url, string mirrorBase)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        foreach (var rule in BuildRules(mirrorBase))
        {
            if (!string.Equals(uri.Host, rule.OfficialHost, StringComparison.OrdinalIgnoreCase))
                continue;
            var path = uri.AbsolutePath;
            if (uri.Host.Equals("files.minecraftforge.net", StringComparison.OrdinalIgnoreCase) &&
                path.StartsWith("/maven/", StringComparison.Ordinal))
            {
                path = path["/maven".Length..];
            }
            return rule.MirrorPrefixForPath + path + uri.Query;
        }
        return null;
    }

    /// <summary>Official URL first, mirror (when whitelisted) appended as fallback.</summary>
    public static IReadOnlyList<string> Candidates(string url, bool preferMirror, string mirrorBase)
    {
        var rewritten = TryRewrite(url, mirrorBase);
        if (rewritten is null) return new[] { url };
        return preferMirror ? new[] { rewritten, url } : new[] { url, rewritten };
    }
}
