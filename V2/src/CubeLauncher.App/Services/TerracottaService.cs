using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.Services;

public sealed record TerracottaProfile(string Name, string Kind, string MachineId);

/// <summary>陶瓦当前状态的快照（字段含义见 Terracotta 的 HTTP API 文档）。</summary>
public sealed record TerracottaState(string State, long Index, string? Room, string? Url,
    string? Difficulty, int? ErrorType, IReadOnlyList<TerracottaProfile> Profiles);

/// <summary>
/// 一键联机的底层：集成开源的「陶瓦联机」(Terracotta, AGPL-3.0 + 允许通过进程间接口集成的例外)。
/// 我们只下载它未经修改的官方发行包、以独立进程运行，并通过它的本地 HTTP API 创建/加入房间；
/// 不链接、不修改它。界面上必须明显标注它的版权信息（见联机页底部）。
/// 固定版本 + SHA-256：即使走镜像下载，文件被替换也会校验失败。
/// </summary>
public sealed class TerracottaService : IDisposable
{
    public const string Version = "0.4.2";
    public const string ProjectUrl = "https://github.com/burningtnt/Terracotta";

    private sealed record Asset(string File, string Sha256);

    private static Asset? CurrentAsset()
    {
        var arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        if (OperatingSystem.IsWindows())
            return arm
                ? new($"terracotta-{Version}-windows-arm64-pkg.tar.gz", "acfab0a87a02dedc6dab7c05303186c8907f56f815548b693fb3324358da7d14")
                : new($"terracotta-{Version}-windows-x86_64-pkg.tar.gz", "07ebe139e3ca5f74576e58b1a96efe59abdfbe148d3f1a49bfdca8b6f70745f0");
        if (OperatingSystem.IsMacOS())
            return arm
                ? new($"terracotta-{Version}-macos-arm64-pkg.tar.gz", "13de7f9ce8733971b23493fabbe7e16d480f1e0d16a6265b4861f5a01bbecb60")
                : new($"terracotta-{Version}-macos-x86_64-pkg.tar.gz", "16306157d89423ce79fa901cdb75a6386ec1a9b1bd43a5d47c2c47cf01a16b86");
        return null;
    }

    private readonly LauncherPaths _paths;
    private readonly HttpClient _download;
    private readonly HttpClient _local = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(5),
    };
    private Uri? _baseUri;

    public TerracottaService(LauncherPaths paths, HttpClient downloadClient)
    {
        _paths = paths;
        _download = downloadClient;
    }

    public bool IsSupported => CurrentAsset() is not null;
    public bool IsRunning => _baseUri is not null;

    private string InstallDir => Path.Combine(_paths.DataRoot, "tools", "terracotta", Version);

    private string? FindExecutable()
    {
        if (!Directory.Exists(InstallDir)) return null;
        return Directory.EnumerateFiles(InstallDir)
            .FirstOrDefault(f =>
            {
                var n = Path.GetFileName(f);
                return n.StartsWith("terracotta", StringComparison.OrdinalIgnoreCase)
                       && !n.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
                       && !n.EndsWith(".part", StringComparison.OrdinalIgnoreCase);
            });
    }

    public bool IsInstalled => FindExecutable() is not null;

    /// <summary>下载并解压陶瓦（已装则直接返回）。下载源：GitHub 官方，失败再走镜像；文件必须通过 SHA-256。</summary>
    public async Task EnsureInstalledAsync(IProgress<string> progress, CancellationToken ct)
    {
        if (IsInstalled) return;
        var asset = CurrentAsset() ?? throw new PlatformNotSupportedException("当前系统暂不支持一键联机。");

        Directory.CreateDirectory(InstallDir);
        var archive = Path.Combine(InstallDir, asset.File);
        var official = $"{ProjectUrl}/releases/download/v{Version}/{asset.File}";
        // 镜像只是为了国内下得动；内容靠固定的 SHA-256 兜底，不信任镜像。
        var urls = new[] { official, "https://gh-proxy.com/" + official };

        progress.Report("正在下载联机组件（约 8 MB，只需要下载一次）…");
        var queue = new DownloadQueue(_download, 1, 3);
        var failures = await queue.RunAsync(new[] { new DownloadItem(asset.File, urls, archive) }, null, ct);
        if (failures.Count > 0)
            throw new IOException("联机组件下载失败，请检查网络后重试。（" + failures[0].Error + "）");

        progress.Report("正在校验文件…");
        await using (var fs = File.OpenRead(archive))
        {
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
            if (!string.Equals(hash, asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                fs.Close();
                File.Delete(archive);
                throw new InvalidDataException("联机组件校验失败（文件被篡改或下载损坏），已删除，请重试。");
            }
        }

        progress.Report("正在解压…");
        await using (var fs = File.OpenRead(archive))
        await using (var gz = new GZipStream(fs, CompressionMode.Decompress))
        {
            // TarFile 会拒绝跳出目标目录的路径
            await TarFile.ExtractToDirectoryAsync(gz, InstallDir, overwriteFiles: true, ct);
        }
        File.Delete(archive);

        var exe = FindExecutable() ?? throw new FileNotFoundException("解压后没有找到联机程序。");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>启动陶瓦进程，等它把本地端口写进文件。</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        if (_baseUri is not null && await TryPingAsync(ct)) return;
        _baseUri = null;

        var exe = FindExecutable() ?? throw new FileNotFoundException("联机组件还没有安装。");
        var portFile = Path.Combine(InstallDir, "port.json");
        if (File.Exists(portFile)) File.Delete(portFile);

        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = InstallDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
        };
        psi.ArgumentList.Add("--hmcl");
        psi.ArgumentList.Add(portFile);
        Process.Start(psi);  // Windows 下它只是引导进程，真正的工作进程是它 fork 出来的

        for (var i = 0; i < 60; i++) // 最多等 15 秒
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(portFile))
            {
                try
                {
                    using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(portFile, ct));
                    var port = doc.RootElement.GetProperty("port").GetInt32();
                    _baseUri = new Uri($"http://127.0.0.1:{port}");
                    if (await TryPingAsync(ct)) return;
                }
                catch (Exception ex) when (ex is JsonException or IOException or KeyNotFoundException) { }
            }
            await Task.Delay(250, ct);
        }
        throw new TimeoutException("联机组件启动超时。可能被杀毒软件或防火墙拦截了，请放行后重试。");
    }

    private async Task<bool> TryPingAsync(CancellationToken ct)
    {
        try
        {
            using var r = await _local.GetAsync(new Uri(_baseUri!, "/meta"), ct);
            return r.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; }
    }

    public async Task<TerracottaState> GetStateAsync(CancellationToken ct)
    {
        if (_baseUri is null) throw new InvalidOperationException("联机组件未运行。");
        var json = await _local.GetStringAsync(new Uri(_baseUri, "/state"), ct);
        return ParseState(json);
    }

    public static TerracottaState ParseState(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string? Str(string name) =>
            root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        var profiles = new List<TerracottaProfile>();
        if (root.TryGetProperty("profiles", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in arr.EnumerateArray())
            {
                string Get(string n) => p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString() ?? "" : "";
                profiles.Add(new TerracottaProfile(Get("name"), Get("kind"), Get("machine_id")));
            }
        }
        return new TerracottaState(
            Str("state") ?? "waiting",
            root.TryGetProperty("index", out var idx) && idx.TryGetInt64(out var i) ? i : 0,
            Str("room"), Str("url"), Str("difficulty"),
            root.TryGetProperty("type", out var t) && t.TryGetInt32(out var ti) ? ti : null,
            profiles);
    }

    public async Task HostAsync(string player, CancellationToken ct) =>
        await GetAsync("/state/scanning?player=" + Uri.EscapeDataString(player), ct);

    /// <summary>加入房间。邀请码不合法时陶瓦返回 400，这里转成 ArgumentException。</summary>
    public async Task JoinAsync(string room, string player, CancellationToken ct)
    {
        if (_baseUri is null) throw new InvalidOperationException("联机组件未运行。");
        var url = new Uri(_baseUri, $"/state/guesting?room={Uri.EscapeDataString(room)}&player={Uri.EscapeDataString(player)}");
        using var r = await _local.GetAsync(url, ct);
        if (r.StatusCode == System.Net.HttpStatusCode.BadRequest)
            throw new ArgumentException("邀请码不对，请检查有没有复制完整（形如 U/XXXX-XXXX-XXXX-XXXX）。");
        r.EnsureSuccessStatusCode();
    }

    public async Task ResetAsync(CancellationToken ct) => await GetAsync("/state/ide", ct);

    private async Task GetAsync(string pathAndQuery, CancellationToken ct)
    {
        if (_baseUri is null) throw new InvalidOperationException("联机组件未运行。");
        using var r = await _local.GetAsync(new Uri(_baseUri, pathAndQuery), ct);
        r.EnsureSuccessStatusCode();
    }

    /// <summary>退出陶瓦（启动器关闭时调用，避免留下后台进程）。</summary>
    public async Task StopAsync()
    {
        var uri = _baseUri;
        _baseUri = null;
        if (uri is null) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var r = await _local.GetAsync(new Uri(uri, "/panic?peaceful=true"), cts.Token);
        }
        catch { /* 已经退出就算了 */ }
    }

    public void Dispose() => _local.Dispose();
}
