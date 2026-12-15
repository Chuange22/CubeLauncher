using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.Services;

/// <summary>
/// Modrinth (.mrpack) modpack installation. Strictly ordered phases on one
/// progress bar: vanilla → loader → files → overrides. Nothing parallel is
/// allowed to interleave writes into the instance directory.
/// </summary>
public sealed class ModpackInstallService
{
    private readonly InstallService _installs;
    private readonly InstanceService _instances;
    private readonly LauncherPaths _paths;
    private readonly HttpClient _http;

    public ModpackInstallService(InstallService installs, InstanceService instances,
        LauncherPaths paths, HttpClient http)
    {
        _installs = installs;
        _instances = instances;
        _paths = paths;
        _http = http;
    }

    /// <summary>
    /// One-click Modrinth modpack install: download the .mrpack of <paramref name="version"/>
    /// (sha1-verified), then run the normal phased install into a brand-new instance.
    /// The download is the first 8% of the progress bar; the temp file is always removed.
    /// </summary>
    public async Task<GameInstance> InstallModpackVersionAsync(ModrinthVersion version,
        Func<string, CancellationToken, Task<string?>> resolveJava,
        FetchSourcePolicy policy, int maxThreads, IProgress<InstallProgressEvent> progress,
        Action<string> log, CancellationToken ct)
    {
        var file = ModrinthClient.PickPrimaryFile(version)
                   ?? throw new InvalidOperationException("该整合包版本没有可下载的文件。");
        if (!file.Filename.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"「{file.Filename}」不是 .mrpack 格式，暂不支持该整合包格式。");

        var tmpDir = _paths.TempDir;
        Directory.CreateDirectory(tmpDir);
        var tmpFile = Path.Combine(tmpDir, $"{Guid.NewGuid():N}.mrpack");
        try
        {
            progress.Report(new("下载整合包", 0, file.Filename));
            file.Hashes.TryGetValue("sha1", out var sha1);
            var queue = new DownloadQueue(_http, 1, 3);
            var packProgress = new Progress<DownloadProgress>(p =>
            {
                if (p.Stage != DownloadStage.Summary) return;
                var pct = p.Downloaded >= file.Size || file.Size <= 0 ? 0 : (int)(7 * p.Downloaded / file.Size);
                progress.Report(new("下载整合包", pct,
                    $"{p.Downloaded / 1024.0 / 1024:0.0} MB · {InstallService.FormatSpeed(p.BytesPerSecond)}"));
            });
            var failures = await queue.RunAsync(
                new[] { new DownloadItem(file.Filename, new[] { file.Url }, tmpFile, sha1, file.Size) },
                packProgress, ct);
            if (failures.Count > 0)
                throw new IOException($"整合包下载失败: {failures[0].Error}");

            return await InstallMrpackAsync(tmpFile, resolveJava, policy, maxThreads,
                Scale(progress, 8, 92), log, ct);
        }
        finally
        {
            // 下载中断时残留的是 .part，不是成品文件，两个都要清。
            foreach (var f in new[] { tmpFile, tmpFile + ".part" })
                try { File.Delete(f); } catch { /* 临时文件残留不影响实例 */ }
        }
    }

    public async Task<GameInstance> InstallMrpackAsync(string mrpackPath,
        Func<string, CancellationToken, Task<string?>> resolveJava,
        FetchSourcePolicy policy, int maxThreads, IProgress<InstallProgressEvent> progress,
        Action<string> log, CancellationToken ct)
    {
        progress.Report(new("解析", 1, mrpackPath));
        var plan = await ModpackParser.ParseMrpackAsync(mrpackPath, ct);

        var loaderName = plan.LoaderDep?.Loader ?? "无";
        var loaderVersion = plan.LoaderDep?.Version ?? "";
        var displayName = plan.Index.Name +
            (string.IsNullOrWhiteSpace(plan.Index.VersionId) ? "" : " " + plan.Index.VersionId);

        var instance = await _instances.CreateAsync(displayName, plan.MinecraftVersion,
            loaderName, loaderVersion, ct);
        try
        {
            // Phase 1: vanilla (5–30%)
            progress.Report(new("游戏本体", 5, plan.MinecraftVersion));
            await InstallVanillaForPack(instance, policy, maxThreads, progress, ct);

            // Phase 2: loader (30–55%)
            if (plan.LoaderDep is { } loader)
            {
                progress.Report(new("加载器", 30, $"{loader.Loader} {loader.Version}"));
                await InstallLoaderForPack(instance, loader, resolveJava, policy, maxThreads, progress, log, ct);
            }

            // Phase 3: content files (55–90%)
            progress.Report(new("文件", 55, $"{plan.Index.Files.Count} 个文件"));
            await DownloadPackFilesAsync(plan, instance, maxThreads, progress, ct);

            // Phase 4: overrides last, so explicit pack content wins (90–100%)
            progress.Report(new("覆盖文件", 90, $"{plan.Overrides.Count} 项"));
            foreach (var (entryName, relative) in plan.Overrides)
            {
                ct.ThrowIfCancellationRequested();
                var dest = Path.Combine(_paths.VersionDir(instance.Id),
                    relative.Replace('/', Path.DirectorySeparatorChar));
                ModpackParser.ExtractOverride(mrpackPath, entryName, dest);
            }

            await _instances.MarkInstallStateAsync(instance, true, null, ct);
            progress.Report(new("完成", 100, displayName));
            return instance;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Error($"整合包安装失败，已清理未完成的版本：{displayName}", ex);
            await DiscardAsync(instance);
            throw;
        }
        catch (OperationCanceledException)
        {
            AppLog.Info($"整合包安装已取消，已清理未完成的版本：{displayName}");
            await DiscardAsync(instance);
            throw;
        }
    }

    /// <summary>
    /// 整合包安装失败或取消：直接删掉这个新建的版本文件夹，否则每重试一次就多一个 xxx-2、xxx-3 的空壳。
    /// 游戏本体、库和资源文件在共享目录里，不受影响，下次安装会直接复用已下好的部分。
    /// </summary>
    private async Task DiscardAsync(GameInstance instance)
    {
        try { await _instances.DeleteAsync(instance); }
        catch (Exception ex)
        {
            // 删不掉（文件被占用等）就退回到标记未完成，至少不会出现在可启动列表里。
            AppLog.Warn("清理未完成版本失败，已标记为未完成：" + ex.Message);
            try { await _instances.MarkInstallStateAsync(instance, false, "安装未完成", CancellationToken.None); }
            catch { /* 尽力而为 */ }
        }
    }

    private async Task InstallVanillaForPack(GameInstance instance, FetchSourcePolicy policy,
        int maxThreads, IProgress<InstallProgressEvent> progress, CancellationToken ct)
    {
        var mojang = new MojangApi(_http, policy);
        var cache = Path.Combine(_paths.MetaDir, "version_manifest_v2.json");
        var manifest = await mojang.GetManifestOfflineOrOnlineAsync(cache, ct);
        var entry = manifest.Versions.FirstOrDefault(v => v.Id == instance.GameVersion)
                    ?? throw new InvalidOperationException($"清单中没有 {instance.GameVersion}");
        await _installs.InstallVanillaAsync(instance, entry, policy, maxThreads, 0,
            Scale(progress, 5, 25), ct);
    }

    private async Task InstallLoaderForPack(GameInstance instance, (string Loader, string Version) loader,
        Func<string, CancellationToken, Task<string?>> resolveJava, FetchSourcePolicy policy, int maxThreads,
        IProgress<InstallProgressEvent> progress, Action<string> log, CancellationToken ct)
    {
        var scaled = Scale(progress, 30, 25);
        if (loader.Loader is "Fabric" or "Quilt")
        {
            await _installs.InstallLoaderAsync(instance, loader.Loader, loader.Version, policy,
                MirrorUrls.DefaultMirrorBase, maxThreads, 0, scaled, ct);
        }
        else // Forge / NeoForge — run the installer processors; only these need a local Java
        {
            var javaPath = await resolveJava(instance.GameVersion, ct)
                           ?? throw new InvalidOperationException(
                               "未找到本机 Java，无法运行 Forge/NeoForge 安装器。请先安装 Temurin 后重试。");
            var url = loader.Loader == "NeoForge"
                ? $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{loader.Version}/neoforge-{loader.Version}-installer.jar"
                : $"https://maven.minecraftforge.net/net/minecraftforge/forge/{instance.GameVersion}-{loader.Version}/forge-{instance.GameVersion}-{loader.Version}-installer.jar";
            await _installs.InstallForgeAsync(instance, url, javaPath, log, policy, maxThreads, 0, scaled, ct);
        }
    }

    private async Task DownloadPackFilesAsync(ModrinthPackPlan plan, GameInstance instance,
        int maxThreads, IProgress<InstallProgressEvent> progress, CancellationToken ct)
    {
        var root = _paths.VersionDir(instance.Id);
        var items = new List<DownloadItem>();
        foreach (var f in plan.Index.Files)
        {
            var dest = Path.Combine(root, f.Path.Replace('/', Path.DirectorySeparatorChar));
            f.Hashes.TryGetValue("sha1", out var sha1);
            items.Add(new DownloadItem(f.Path, f.Downloads, dest, sha1, f.FileSize));
        }
        var queue = new DownloadQueue(_http, maxThreads, 3);
        var scaled = Scale(progress, 55, 35);
        var inner = new Progress<DownloadProgress>(p =>
        {
            if (p.Stage != DownloadStage.Summary) return;
            ((IProgress<InstallProgressEvent>)scaled).Report(
                new("文件", 55 + 35 * p.CompletedItems / Math.Max(1, p.TotalItems),
                    $"{p.CompletedItems}/{p.TotalItems} 个文件 · {InstallService.FormatSpeed(p.BytesPerSecond)}"));
        });
        var failures = await queue.RunAsync(items, inner, ct);
        if (failures.Count > 0)
            throw new IOException($"整合包文件下载失败: {string.Join(", ", failures.Take(3).Select(f => f.Item.DisplayName))}");
    }

    private static Progress<InstallProgressEvent> Scale(IProgress<InstallProgressEvent> outer,
        int basePercent, int span) => new(e =>
        outer.Report(e with { Percent = Math.Min(basePercent + e.Percent * span / 100, basePercent + span) }));
}
