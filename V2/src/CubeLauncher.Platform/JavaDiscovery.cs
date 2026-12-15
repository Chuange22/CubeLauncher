using System.Diagnostics;
using System.Text.RegularExpressions;

namespace CubeLauncher.Platform;

public sealed record JavaInstallation(string Path, int MajorVersion, bool Is64Bit, string Arch);

/// <summary>
/// Finds local Java runtimes: PATH scan and common install roots on Windows;
/// /usr/libexec/java_home plus Temurin conventions on macOS.
/// </summary>
public static class JavaDiscovery
{
    public static async Task<List<JavaInstallation>> DiscoverAsync(CancellationToken ct = default)
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exeName = OperatingSystem.IsWindows() ? "javaw.exe" : "java";

        void AddIfExists(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) candidates.Add(Path.GetFullPath(path));
        }

        // PATH
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            AddIfExists(Path.Combine(dir.Trim(), exeName));

        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (javaHome is not null)
            AddIfExists(Path.Combine(javaHome, "bin", exeName));

        if (OperatingSystem.IsWindows())
        {
            foreach (var rootDir in WindowsJavaRoots())
            {
                if (!Directory.Exists(rootDir)) continue;
                foreach (var sub in SafeEnumerate(rootDir))
                {
                    AddIfExists(Path.Combine(sub, "bin", "javaw.exe"));
                    foreach (var nested in SafeEnumerate(sub))
                        AddIfExists(Path.Combine(nested, "bin", "javaw.exe"));
                }
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            foreach (var home in await MacJavaHomesAsync(ct))
                AddIfExists(Path.Combine(home, "bin", "java"));
            // Adoptium / Temurin / Zulu convention.
            var jvms = "/Library/Java/JavaVirtualMachines";
            if (Directory.Exists(jvms))
                foreach (var dir in SafeEnumerate(jvms))
                    AddIfExists(Path.Combine(dir, "Contents", "Home", "bin", "java"));
        }

        var result = new List<JavaInstallation>();
        foreach (var exe in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var info = await ProbeAsync(exe, ct);
            if (info is not null) result.Add(info);
        }
        return result.OrderByDescending(j => j.MajorVersion).ToList();
    }

    private static IEnumerable<string> WindowsJavaRoots()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        foreach (var baseDir in new[] { pf, pf86 })
        {
            if (string.IsNullOrEmpty(baseDir)) continue;
            yield return Path.Combine(baseDir, "Java");
            yield return Path.Combine(baseDir, "Eclipse Adoptium");
            yield return Path.Combine(baseDir, "Eclipse Foundation");
            yield return Path.Combine(baseDir, "Zulu");
            yield return Path.Combine(baseDir, "Microsoft");
        }
    }

    private static async Task<List<string>> MacJavaHomesAsync(CancellationToken ct)
    {
        var homes = new List<string>();
        try
        {
            var psi = new ProcessStartInfo("/usr/libexec/java_home", "-V")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var p = Process.Start(psi)!;
            var output = await p.StandardError.ReadToEndAsync(ct) + await p.StandardOutput.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            foreach (Match match in Regex.Matches(output, @"\s(/Library[^\s]+/Home)"))
                homes.Add(match.Groups[1].Value);
        }
        catch { /* java_home missing ≙ no system JDKs */ }
        return homes;
    }

    private static IEnumerable<string> SafeEnumerate(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch { return Array.Empty<string>(); }
    }

    public static async Task<JavaInstallation?> ProbeAsync(string javaExe, CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo(javaExe, "-XshowSettings:properties -version")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi)!;
            var stderrTask = p.StandardError.ReadToEndAsync(ct);
            var stdoutTask = p.StandardOutput.ReadToEndAsync(ct);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            try { await p.WaitForExitAsync(timeoutCts.Token); }
            catch (OperationCanceledException) { try { p.Kill(); } catch { } return null; }

            var text = await stdoutTask + await stderrTask;
            var versionMatch = Regex.Match(text, "version \"([^\"]+)\"");
            if (!versionMatch.Success) return null;
            var major = ParseMajor(versionMatch.Groups[1].Value);
            var archMatch = Regex.Match(text, @"os\.arch\s*=\s*(\S+)");
            var arch = archMatch.Success ? archMatch.Groups[1].Value : "";
            var is64 = !arch.Contains("x86", StringComparison.OrdinalIgnoreCase) ||
                       arch.Contains("64", StringComparison.OrdinalIgnoreCase);
            return new JavaInstallation(javaExe, major, is64, arch);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>"1.8.0_345" → 8; "17.0.8" → 17.</summary>
    public static int ParseMajor(string version)
    {
        var parts = version.Split('.');
        if (parts.Length == 0) return 0;
        if (parts[0] == "1" && parts.Length > 1) // legacy 1.x scheme
            return int.TryParse(parts[1], out var m) ? m : 0;
        return int.TryParse(parts[0], out var major) ? major : 0;
    }

    /// <summary>
    /// Picks the best Java for a Minecraft version: exact/exceeding major version,
    /// 64-bit preferred; on Apple Silicon arm64 first unless told otherwise.
    /// </summary>
    public static JavaInstallation? PickBest(IReadOnlyList<JavaInstallation> candidates,
        int requiredMajor, bool preferArm64)
    {
        var usable = candidates.Where(j => j.MajorVersion >= Math.Max(8, requiredMajor));
        if (preferArm64)
        {
            var arm = usable.Where(j => j.Arch.Contains("aarch64", StringComparison.OrdinalIgnoreCase))
                .OrderBy(j => j.MajorVersion).FirstOrDefault();
            if (arm is not null) return arm;
        }
        return usable.OrderBy(j => j.MajorVersion).FirstOrDefault(j => j.Is64Bit)
               ?? usable.FirstOrDefault();
    }
}
