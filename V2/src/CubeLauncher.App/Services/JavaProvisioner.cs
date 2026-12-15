using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.Services;

/// <summary>
/// 让用户永远不用自己装 Java：优先用本机已有的、版本完全匹配的 Java，
/// 否则自动下载 Temurin JRE 到启动器自己的 runtime 目录（不碰系统）。
/// 下载地址按 清华镜像 → 官方 → gh-proxy 的顺序尝试，文件必须通过 Adoptium 公布的 SHA-256。
/// </summary>
public sealed class JavaProvisioner
{
    private readonly LauncherPaths _paths;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JavaProvisioner(LauncherPaths paths, HttpClient http)
    {
        _paths = paths;
        _http = http;
    }

    private string RuntimeDir => _paths.RuntimeDir;

    /// <summary>
    /// 按游戏版本估计安装器（Forge/NeoForge）该用的 Java 大版本。
    /// 启动游戏时用版本 json 里声明的值，这里只服务于“还没有 json”的场景。
    /// </summary>
    public static int MajorForGameVersion(string gameVersion)
    {
        var parts = gameVersion.Split('.', '-', ' ');
        if (parts.Length >= 2 && int.TryParse(parts[0], out var first))
        {
            if (first >= 26) return 25;                       // 新版本号（26.x）
            if (first == 1 && int.TryParse(parts[1], out var minor))
            {
                if (minor <= 16) return 8;
                if (minor <= 19) return 17;
                if (minor == 20) return parts.Length > 2 && int.TryParse(parts[2], out var patch) && patch >= 5 ? 21 : 17;
                return 21;
            }
        }
        return 21;
    }

    /// <summary>只在本机找（含启动器自己下载过的），不下载。</summary>
    public async Task<JavaInstallation?> TryFindAsync(int requiredMajor, string? overridePath, CancellationToken ct)
    {
        requiredMajor = Math.Max(8, requiredMajor);
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
        {
            var probed = await JavaDiscovery.ProbeAsync(overridePath, ct);
            if (probed is not null && probed.MajorVersion >= requiredMajor) return probed;
        }
        return await FindLocalAsync(requiredMajor, new Progress<string>(_ => { }), ct);
    }

    public async Task<JavaInstallation> EnsureAsync(int requiredMajor, string? overridePath,
        IProgress<string> progress, CancellationToken ct)
    {
        requiredMajor = Math.Max(8, requiredMajor);

        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
        {
            var probed = await JavaDiscovery.ProbeAsync(overridePath, ct);
            if (probed is not null && probed.MajorVersion >= requiredMajor) return probed;
        }

        var found = await FindLocalAsync(requiredMajor, progress, ct);
        if (found is not null) return found;

        await _gate.WaitAsync(ct); // 同时只下载一份，避免两个任务互相踩目录
        try
        {
            found = await FindLocalAsync(requiredMajor, progress, ct);
            if (found is not null) return found;
            try
            {
                return await DownloadAsync(requiredMajor, progress, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 下载失败：退而求其次，用任何够新的本机 Java，总比什么都不做强
                var any = await FindAnyAtLeastAsync(requiredMajor, ct);
                if (any is not null) return any;
                throw new IOException($"需要 Java {requiredMajor}，自动下载没有成功：{ex.Message}\n请检查网络后重试。", ex);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // 版本完全匹配：启动器自己下载的 → 系统里的。完全匹配最稳（老版本 Forge 在新 Java 上常常起不来）。
    private async Task<JavaInstallation?> FindLocalAsync(int major, IProgress<string> progress, CancellationToken ct)
    {
        var managed = FindManaged(major);
        if (managed is not null)
        {
            var probed = await JavaDiscovery.ProbeAsync(managed, ct);
            if (probed is not null && probed.MajorVersion == major) return probed;
        }
        progress.Report("搜索本机 Java…");
        var all = await JavaDiscovery.DiscoverAsync(ct);
        var arm = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        return JavaDiscovery.PickBest(all.Where(j => j.MajorVersion == major).ToList(), major, arm);
    }

    private async Task<JavaInstallation?> FindAnyAtLeastAsync(int major, CancellationToken ct)
    {
        var all = await JavaDiscovery.DiscoverAsync(ct);
        return JavaDiscovery.PickBest(all, major, false);
    }

    private string? FindManaged(int major)
    {
        var dir = Path.Combine(RuntimeDir, $"java-{major}");
        if (!Directory.Exists(dir)) return null;
        var name = OperatingSystem.IsWindows() ? "javaw.exe" : "java";
        return Directory.EnumerateFiles(dir, name, SearchOption.AllDirectories)
            .FirstOrDefault(f => string.Equals(Path.GetFileName(Path.GetDirectoryName(f)), "bin",
                StringComparison.OrdinalIgnoreCase));
    }

    private async Task<JavaInstallation> DownloadAsync(int major, IProgress<string> progress, CancellationToken ct)
    {
        var os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "mac" : throw new PlatformNotSupportedException();
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "aarch64" : "x64";
        var ext = OperatingSystem.IsWindows() ? ".zip" : ".tar.gz";

        progress.Report($"正在查询 Java {major} 下载信息…");
        var api = $"https://api.adoptium.net/v3/assets/latest/{major}/hotspot?architecture={arch}&image_type=jre&os={os}&vendor=eclipse";
        var json = await _http.GetStringAsync(api, ct);
        using var doc = JsonDocument.Parse(json);
        string? link = null, name = null, sha256 = null;
        foreach (var asset in doc.RootElement.EnumerateArray())
        {
            var pkg = asset.GetProperty("binary").GetProperty("package");
            var n = pkg.GetProperty("name").GetString() ?? "";
            if (!n.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) continue;
            link = pkg.GetProperty("link").GetString();
            name = n;
            sha256 = pkg.GetProperty("checksum").GetString();
            break;
        }
        if (link is null || name is null || sha256 is null)
            throw new InvalidDataException($"Adoptium 没有适合本机的 Java {major}。");

        Directory.CreateDirectory(_paths.TempDir);
        var archive = Path.Combine(_paths.TempDir, name);
        var urls = new List<string>
        {
            $"https://mirrors.tuna.tsinghua.edu.cn/Adoptium/{major}/jre/{arch}/{os}/{name}",
            link,
            "https://gh-proxy.com/" + link,
        };

        progress.Report($"正在下载 Java {major}（约 50 MB，只需要下载一次）…");
        var queue = new DownloadQueue(_http, 1, 3);
        var failures = await queue.RunAsync(new[] { new DownloadItem(name, urls, archive) }, null, ct);
        if (failures.Count > 0) throw new IOException(failures[0].Error);

        progress.Report("正在校验…");
        await using (var fs = File.OpenRead(archive))
        {
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
            if (!string.Equals(hash, sha256, StringComparison.OrdinalIgnoreCase))
            {
                fs.Close();
                File.Delete(archive);
                throw new InvalidDataException("Java 校验失败（下载损坏或被篡改），已删除。");
            }
        }

        progress.Report("正在解压…");
        var target = Path.Combine(RuntimeDir, $"java-{major}");
        var staging = target + ".tmp";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);
        if (OperatingSystem.IsWindows())
        {
            await Task.Run(() => ZipFile.ExtractToDirectory(archive, staging), ct);
        }
        else
        {
            await using var fs = File.OpenRead(archive);
            await using var gz = new GZipStream(fs, CompressionMode.Decompress);
            await TarFile.ExtractToDirectoryAsync(gz, staging, overwriteFiles: true, ct);
        }
        if (Directory.Exists(target)) Directory.Delete(target, true);
        Directory.Move(staging, target);
        File.Delete(archive);

        var exe = FindManaged(major) ?? throw new FileNotFoundException("解压后没有找到 Java。");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                      UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        return await JavaDiscovery.ProbeAsync(exe, ct)
               ?? throw new InvalidDataException("下载的 Java 无法运行。");
    }
}
