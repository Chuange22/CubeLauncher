using System.Text.RegularExpressions;

namespace CubeLauncher.Core;

public enum OsKind { Windows, Osx, Linux }

/// <summary>Immutable description of the machine a rule is evaluated against.</summary>
public sealed record PlatformContext(
    OsKind Os,
    bool Is64Bit,
    string ArchClassifier,   // e.g. "x86_64", "arm64" — used for ${arch} substitution
    string OsVersion,        // passed to the optional version regex
    bool IsAppleSilicon)
{
    public string OsRuleName => Os switch
    {
        OsKind.Windows => "windows",
        OsKind.Osx => "osx",
        _ => "linux",
    };

    public string ClasspathSeparatorChar => Os == OsKind.Windows ? ";" : ":";

    public static PlatformContext Current()
    {
        var os = OperatingSystem.IsWindows() ? OsKind.Windows
            : OperatingSystem.IsMacOS() ? OsKind.Osx
            : OsKind.Linux;
        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture;
        var classifier = arch == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x86_64";
        var is64 = arch != System.Runtime.InteropServices.Architecture.X86;
        return new PlatformContext(os, is64, classifier, Environment.OSVersion.VersionString,
            OperatingSystem.IsMacOS() && arch == System.Runtime.InteropServices.Architecture.Arm64);
    }
}

public static class RuleEvaluator
{
    /// <summary>
    /// Minecraft rule semantics: an item without rules always applies; with rules,
    /// evaluate in order and the verdict of the last matching rule wins; if none
    /// match the item is disallowed.
    /// </summary>
    public static bool IsAllowed(IReadOnlyList<Rule>? rules, PlatformContext ctx,
        IReadOnlyDictionary<string, bool>? features = null)
    {
        if (rules is null || rules.Count == 0) return true;
        var allowed = false;
        foreach (var rule in rules)
        {
            if (!MatchesOs(rule.Os, ctx)) continue;
            if (!MatchesFeatures(rule.Features, features)) continue;
            allowed = rule.Action == "allow";
        }
        return allowed;
    }

    private static bool MatchesOs(OsCondition? os, PlatformContext ctx)
    {
        if (os is null) return true;
        if (os.Name is not null && !string.Equals(os.Name, ctx.OsRuleName, StringComparison.OrdinalIgnoreCase))
            return false;
        if (os.Arch is not null)
        {
            // The rule json only ever uses "x86" to mean a 32-bit host.
            var wants32 = os.Arch.Equals("x86", StringComparison.OrdinalIgnoreCase);
            if (wants32 == ctx.Is64Bit) return false;
        }
        if (os.Version is not null)
        {
            try
            {
                if (!Regex.IsMatch(ctx.OsVersion, os.Version, RegexOptions.None, TimeSpan.FromSeconds(1)))
                    return false;
            }
            catch (ArgumentException)
            {
                return false; // malformed regex in a rule: treat as non-match
            }
        }
        return true;
    }

    private static bool MatchesFeatures(IReadOnlyDictionary<string, bool>? wanted,
        IReadOnlyDictionary<string, bool>? actual)
    {
        if (wanted is null) return true;
        foreach (var (key, value) in wanted)
        {
            var have = actual is not null && actual.TryGetValue(key, out var v) && v;
            if (have != value) return false;
        }
        return true;
    }
}
