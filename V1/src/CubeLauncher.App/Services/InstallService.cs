using System.Diagnostics;
using System.IO.Compression;
using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.Services;

public sealed record InstallProgressEvent(string Stage, int Percent, string Detail,
    DownloadProgress? Transfer = null);

/// <summary>
/// Application-layer install orchestration. UI only receives InstallProgressEvent
/// and a CancellationToken cancels the current step plus any running downloads.
/// A failed or cancelled install leaves InstallComplete=false so the instance can
/// never appear in the launchable list.
/// </summary>
public sealed class InstallService
{
    private readonly LauncherPaths _paths;
    private readonly InstanceService _instances;
    private readonly HttpClient _http;
    private readonly Func<FetchSourcePolicy, MojangApi> _mojangFactory;
    private readonly Func<FetchSourcePolicy?>? _filePolicy;

    /// <param name="filePolicy">
    /// “文件下载源”设置。清单/版本信息走 policy 参数（“版本清单源”），游戏文件（jar、库、资源）走这个；
    /// 不提供时两者共用 policy 参数。
    /// </param>
    public InstallService(LauncherPaths paths, InstanceService instances, HttpClient http,
        Func<FetchSourcePolicy, MojangApi> mojangFactory, Func<FetchSourcePolicy?>? filePolicy = null)
    {
        _paths = paths;
        _instances = instances;
        _http = http;
        _mojangFactory = mojangFactory;
        _filePolicy = filePolicy;
    }

    private FetchSourcePolicy FilePolicyOr(FetchSourcePolicy fallback) => _filePolicy?.Invoke() ?? fallback;

    /// <summary>官方 → 只用官方；镜像 → 镜像优先、官方兜底；官方失败再镜像 → 官方优先、镜像兜底。</summary>
    internal static IReadOnlyList<string> FileUrls(string url, FetchSourcePolicy policy) => policy switch
    {
        FetchSourcePolicy.OfficialOnly => new[] { url },
        FetchSourcePolicy.MirrorOnly => MirrorUrls.Candidates(url, true, MirrorUrls.DefaultMirrorBase),
        _ => MirrorUrls.Candidates(url, false, MirrorUrls.DefaultMirrorBase),
    };

    // ---------------- vanilla ----------------

    public async Task InstallVanillaAsync(GameInstance instance, ManifestVersion manifestEntry,
        FetchSourcePolicy policy, int maxThreads, long speedLimit,
        IProgress<InstallProgressEvent> progress, CancellationToken ct)
    {
        var mojang = _mojangFactory(policy);
        progress.Report(new("版本信息", 2, manifestEntry.Id));
        var versionJson = await mojang.GetVersionJsonAsync(manifestEntry.Url, ct);
        versionJson.Id ??= manifestEntry.Id;

        await WriteVersionJsonAsync(instance, versionJson, ct);
        await DownloadGameFilesAsync(instance, versionJson, policy, maxThreads, speedLimit, progress, ct,
            basePercent: 5, span: 90);
        progress.Report(new("完成", 100, "原版文件就绪"));
    }

    // ---------------- Fabric / Quilt ----------------

    public async Task InstallLoaderAsync(GameInstance instance, string loader, string loaderVersion,
        FetchSourcePolicy policy, string? mirrorBase, int maxThreads, long speedLimit,
        IProgress<InstallProgressEvent> progress, CancellationToken ct, bool installFabricApi = false)
    {
        // Step 1: vanilla files for the base game version.
        var mojang = _mojangFactory(policy);
        progress.Report(new("版本清单", 2, instance.GameVersion));
        var cache = Path.Combine(_paths.MetaDir, "version_manifest_v2.json");
        var manifest = await mojang.GetManifestOfflineOrOnlineAsync(cache, ct);
        var entry = manifest.Versions.FirstOrDefault(v => v.Id == instance.GameVersion)
                    ?? throw new InvalidOperationException($"清单中不存在游戏版本 {instance.GameVersion}");
        var vanilla = await mojang.GetVersionJsonAsync(entry.Url, ct);
        vanilla.Id ??= instance.GameVersion;

        // Step 2: loader profile built on top of the vanilla json.
        var meta = loader.Equals("Quilt", StringComparison.OrdinalIgnoreCase)
            ? LoaderMetaClient.Quilt : LoaderMetaClient.Fabric;
        progress.Report(new("加载器信息", 10, $"{loader} {loaderVersion}"));
        var profile = await meta.GetProfileAsync(_http, instance.GameVersion, loaderVersion,
            policy == FetchSourcePolicy.OfficialOnly ? null : mirrorBase ?? MirrorUrls.DefaultMirrorBase, ct);
        profile.Id ??= $"{loader.ToLowerInvariant()}-loader-{loaderVersion}-{instance.GameVersion}";
        profile.InheritsFrom ??= instance.GameVersion;

        // Vanilla json is the parent: write both into the instance directory.
        var vanillaFile = Path.Combine(_paths.VersionDir(instance.Id), instance.GameVersion + ".json");
        await File.WriteAllTextAsync(vanillaFile, JsonDefaults.Serialize(vanilla), ct);
        await WriteVersionJsonAsync(instance, profile, ct);

        // Step 3: download the *merged* file set (vanilla + loader libraries).
        var merged = VersionMerger.Merge(vanilla, profile);
        await DownloadGameFilesAsync(instance, merged, policy, maxThreads, speedLimit, progress, ct,
            basePercent: 15, span: 80);
        progress.Report(new("完成", 100, $"{loader} 安装完成"));
    }

    // ---------------- Forge / NeoForge (1.13+ processors) ----------------

    public async Task InstallForgeAsync(GameInstance instance, string installerJarUrl,
        string javaPath, Action<string> log, FetchSourcePolicy policy, int maxThreads,
        long speedLimit, IProgress<InstallProgressEvent> progress, CancellationToken ct)
    {
        // 1. vanilla base
        var mojang = _mojangFactory(policy);
        progress.Report(new("原版文件", 2, instance.GameVersion));
        var cache = Path.Combine(_paths.MetaDir, "version_manifest_v2.json");
        var manifest = await mojang.GetManifestOfflineOrOnlineAsync(cache, ct);
        var entry = manifest.Versions.FirstOrDefault(v => v.Id == instance.GameVersion)
                    ?? throw new InvalidOperationException($"清单中不存在游戏版本 {instance.GameVersion}");
        var vanilla = await mojang.GetVersionJsonAsync(entry.Url, ct);
        vanilla.Id ??= instance.GameVersion;
        await DownloadGameFilesAsync(instance, vanilla, policy, maxThreads, speedLimit, progress, ct, 2, 40);

        // 2. installer jar
        progress.Report(new("安装器", 45, "下载 Forge/NeoForge 安装器"));
        var installerPath = Path.Combine(_paths.TempDir, $"installer-{instance.Id}.jar");
        var queue = new DownloadQueue(_http, 2, 3, speedLimit);
        var dl = await queue.RunAsync(new[]
        {
            new DownloadItem("forge-installer",
                FileUrls(installerJarUrl, FilePolicyOr(policy)),
                installerPath),
        }, null, ct);
        if (dl.Count > 0) throw new HttpRequestException("安装器下载失败: " + dl[0].Error);

        // 3. parse install plan
        var extractRoot = Path.Combine(_paths.TempDir, $"forge-extract-{instance.Id}");
        Directory.CreateDirectory(extractRoot);
        var plan = await ForgeInstallerParser.ParseAsync(installerPath,
            _paths.ClientJarFile(instance.GameVersion), _paths.LibrariesDir, extractRoot, ct);

        // 4. profile libraries
        progress.Report(new("profile 依赖", 50, $"{plan.ExtraLibraries.Count} 个库"));
        var libItems = new List<DownloadItem>();
        foreach (var lib in plan.ExtraLibraries)
        {
            var artifact = lib.Downloads?.Artifact;
            if (artifact is null && lib.Url is not null)
            {
                var p = VersionResolver.MavenCoordinateToPath(lib.Name);
                if (p is not null) artifact = new LibraryArtifact { Path = p, Url = lib.Url.TrimEnd('/') + "/" + p };
            }
            if (artifact is null) continue;
            libItems.Add(new DownloadItem(artifact.Path,
                FileUrls(artifact.Url, FilePolicyOr(policy)),
                Path.Combine(_paths.LibrariesDir, artifact.Path.Replace('/', Path.DirectorySeparatorChar)),
                artifact.Sha1, artifact.Size));
        }
        var libQueue = new DownloadQueue(_http, maxThreads, 3, speedLimit, adaptiveSources: FilePolicyOr(policy) == FetchSourcePolicy.Auto);
        var libFails = await libQueue.RunAsync(libItems, null, ct);
        if (libFails.Count > 0) throw new IOException($"依赖下载失败: {string.Join(", ", libFails.Select(f => f.Item.DisplayName))}");

        // 5. run client processors in a child process with the resolved Java
        var total = Math.Max(1, plan.ClientProcessors.Count);
        for (var i = 0; i < plan.ClientProcessors.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var proc = plan.ClientProcessors[i];
            progress.Report(new("处理器", 50 + (i * 40 / total), proc.Jar));
            await RunProcessorAsync(plan, proc, javaPath, log, ct);
        }

        // 6. write the final version json chain
        var vanillaFile = Path.Combine(_paths.VersionDir(instance.Id), instance.GameVersion + ".json");
        await File.WriteAllTextAsync(vanillaFile, JsonDefaults.Serialize(vanilla), ct);
        await WriteVersionJsonAsync(instance, plan.VersionJson, ct);
        progress.Report(new("完成", 100, "Forge/NeoForge 安装完成"));
    }

    private async Task RunProcessorAsync(ForgeInstallPlan plan, ForgeProcessor processor,
        string javaPath, Action<string> log, CancellationToken ct)
    {
        // Skip processors whose declared outputs already exist.
        if (processor.Outputs is { Count: > 0 })
        {
            var allExist = processor.Outputs.Values.All(v =>
            {
                var resolved = ForgeInstallerParser.ResolveProcessorArgs(
                    new ForgeProcessor { Args = new List<string> { v } }, plan.DataValues, _paths.LibrariesDir)[0];
                return File.Exists(resolved);
            });
            if (allExist) return;
        }

        var jarPath = Path.Combine(_paths.LibrariesDir,
            (VersionResolver.MavenCoordinateToPath(processor.Jar)
             ?? throw new InvalidDataException($"无法解析 processor 坐标 {processor.Jar}"))
            .Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(jarPath))
            throw new FileNotFoundException($"processor 输入缺失: {jarPath}");

        var classpathEntries = processor.Classpath
            .Select(c => VersionResolver.MavenCoordinateToPath(c))
            .Where(p => p is not null)
            .Select(p => Path.Combine(_paths.LibrariesDir, p!.Replace('/', Path.DirectorySeparatorChar)))
            .Append(jarPath);
        var sep = OperatingSystem.IsWindows() ? ";" : ":"; // mac 必须冒号，windows 分号
        var classpath = string.Join(sep, classpathEntries);

        // main class comes from the processor jar manifest
        string mainClass;
        using (var zip = ZipFile.OpenRead(jarPath))
        {
            var manifest = zip.GetEntry("META-INF/MANIFEST.MF")
                           ?? throw new InvalidDataException($"processor 缺少 MANIFEST.MF: {processor.Jar}");
            using var reader = new StreamReader(manifest.Open());
            var text = await reader.ReadToEndAsync();
            var line = text.Split('\n').FirstOrDefault(l => l.StartsWith("Main-Class:", StringComparison.Ordinal));
            mainClass = line?.Substring("Main-Class:".Length).Trim() ?? "";
            if (mainClass.Length == 0)
                throw new InvalidDataException($"processor 未声明 Main-Class: {processor.Jar}");
        }

        var args = ForgeInstallerParser.ResolveProcessorArgs(processor, plan.DataValues, _paths.LibrariesDir);
        var psi = new ProcessStartInfo(javaPath, new[] { "-cp", classpath, mainClass }.Concat(args))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        log($"运行处理器 {processor.Jar}");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 Java 子进程");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            await p.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { p.Kill(true); } catch { }
            throw new TimeoutException($"处理器超时: {processor.Jar}");
        }
        if (p.ExitCode != 0)
        {
            var tail = (await stderr).Split('\n').TakeLast(20);
            throw new InvalidOperationException(
                $"处理器退出码 {p.ExitCode}: {processor.Jar}\n{string.Join('\n', tail)}");
        }
    }

    // ---------------- shared vanilla/merged download ----------------

    private async Task WriteVersionJsonAsync(GameInstance instance, VersionJson json, CancellationToken ct)
    {
        Directory.CreateDirectory(_paths.VersionDir(instance.Id));
        var file = _paths.VersionJsonFile(instance.Id);
        var tmp = file + ".tmp";
        await File.WriteAllTextAsync(tmp, JsonDefaults.Serialize(json), ct);
        File.Move(tmp, file, overwrite: true);
    }

    private async Task DownloadGameFilesAsync(GameInstance instance, VersionJson merged,
        FetchSourcePolicy policy, int maxThreads, long speedLimit,
        IProgress<InstallProgressEvent> progress, CancellationToken ct, int basePercent, int span)
    {
        var ctx = PlatformContext.Current();
        var resolver = new VersionResolver(ctx, _paths.LibrariesDir);
        var filePolicy = FilePolicyOr(policy);
        var items = new List<DownloadItem>();

        void Add(string name, string url, string dest, string? sha1, long size)
        {
            items.Add(new DownloadItem(name, FileUrls(url, filePolicy), dest, sha1, size));
        }

        // client jar
        if (merged.Downloads?.Client is { } client)
        {
            var jarDest = _paths.ClientJarFile(instance.Id);
            Add("client.jar", client.Url, jarDest, client.Sha1, client.Size);
        }

        // libraries (+ natives)
        foreach (var lib in resolver.ResolveLibraries(merged))
            Add(Path.GetFileName(lib.LocalPath), lib.Artifact.Url, lib.LocalPath,
                lib.Artifact.Sha1, lib.Artifact.Size);

        // asset index + objects
        AssetIndex? assetIndex = null;
        if (merged.AssetIndex is not null)
        {
            var indexDest = Path.Combine(_paths.AssetsDir, "indexes", merged.AssetIndex.Id + ".json");
            var mojang = _mojangFactory(policy);
            progress.Report(new("资源索引", basePercent + 2, merged.AssetIndex.Id));
            var indexJson = await mojang.FetchTextWithPolicyAsync(merged.AssetIndex.Url, ct);
            Directory.CreateDirectory(Path.GetDirectoryName(indexDest)!);
            await File.WriteAllTextAsync(indexDest, indexJson, ct);
            assetIndex = JsonDefaults.Deserialize<AssetIndex>(indexJson);
        }
        if (assetIndex is not null)
        {
            foreach (var (name, obj) in assetIndex.Objects)
            {
                var sub = obj.Hash[..2];
                Add(name, $"https://resources.download.minecraft.net/{sub}/{obj.Hash}",
                    Path.Combine(_paths.AssetsDir, "objects", sub, obj.Hash), obj.Hash, obj.Size);
            }
        }

        progress.Report(new("下载文件", basePercent, $"{items.Count} 个文件"));
        var queue = new DownloadQueue(_http, maxThreads, 3, speedLimit, adaptiveSources: filePolicy == FetchSourcePolicy.Auto);
        var progressAdapter = new Progress<DownloadProgress>(p =>
        {
            // 只用每 0.5 秒一次的整体进度：大文件下载中途也会刷新，并且能看到速度，不会像卡住一样。
            if (p.Stage != DownloadStage.Summary) return;
            var pct = basePercent + span * p.CompletedItems / Math.Max(1, p.TotalItems);
            progress.Report(new("下载文件", Math.Min(pct, basePercent + span),
                $"{p.CompletedItems}/{p.TotalItems} 个文件 · {FormatSpeed(p.BytesPerSecond)}", p));
        });
        var failures = await queue.RunAsync(items, progressAdapter, ct);
        if (failures.Count > 0)
            throw new IOException($"{failures.Count} 个文件下载失败，首个: {failures[0].Item.DisplayName} ({failures[0].Error})");
    }

    public static string FormatSpeed(double bytesPerSecond) => bytesPerSecond switch
    {
        >= 1024 * 1024 => $"{bytesPerSecond / 1024 / 1024:0.0} MB/s",
        >= 1024 => $"{bytesPerSecond / 1024:0} KB/s",
        _ => "0 KB/s",
    };
}
