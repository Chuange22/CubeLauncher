using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.Services;

public sealed record LaunchResult(int? ExitCode, string? Error, string LogFile, string[] CrashTail)
{
    public bool Started => Error is null;
}

/// <summary>
/// Application-layer launch orchestration: merge global settings with instance
/// overrides (null = follow global), resolve Java, expand the version json,
/// spawn the game, capture logs, apply Windows-only priority.
/// </summary>
public sealed class LaunchService
{
    /// <summary>进度文本以此开头，表示游戏进程已经启动成功（之后只剩运行/退出）。</summary>
    public const string RunningPrefix = "运行中 ";
    private readonly LauncherPaths _paths;
    private readonly SettingsService _settings;
    private readonly InstanceService _instances;
    private readonly JavaProvisioner _java;

    public LaunchService(LauncherPaths paths, SettingsService settings, InstanceService instances, JavaProvisioner java)
    {
        _paths = paths;
        _settings = settings;
        _instances = instances;
        _java = java;
    }

    /// <summary>Required Java major version from the merged version json (fallback 17).</summary>
    public static int RequiredJavaMajor(VersionJson merged) =>
        merged.JavaVersion?.MajorVersion ?? 17;

    public async Task<VersionJson> LoadMergedVersionAsync(GameInstance instance, CancellationToken ct)
    {
        return await VersionMerger.LoadMergedAsync((id, token) =>
        {
            // The instance directory holds both the child and the vanilla parent json.
            var file = Path.Combine(_paths.VersionDir(instance.Id), id + ".json");
            if (!File.Exists(file)) file = _paths.VersionJsonFile(id);
            return Task.FromResult(File.Exists(file)
                ? JsonDefaults.Deserialize<VersionJson>(File.ReadAllText(file))
                : null)!;
        }, instance.Id, ct);
    }

    /// <summary>游戏实际运行的目录（mods、saves、options.txt 都在这里）。</summary>
    public string GameDirFor(GameInstance instance) =>
        (instance.Overrides.Isolation ?? _settings.Current.Isolation) == VersionIsolation.Shared
            ? _paths.SharedGameDir
            : _paths.VersionDir(instance.Id);

    public async Task<LaunchResult> LaunchAsync(GameInstance instance, MinecraftAccount account,
        bool offlineSession, IProgress<string> progress, CancellationToken ct)
    {
        if (!instance.InstallComplete)
            return new(null, "该实例安装未完成，不能启动。", "", Array.Empty<string>());

        var s = _settings.Current;
        var o = instance.Overrides;

        // 1. merged settings: instance override wins when set
        var title = o.GameWindowTitle ?? s.GameWindowTitle;
        var width = o.WindowWidth ?? s.WindowWidth;
        var height = o.WindowHeight ?? s.WindowHeight;
        var priority = o.ProcessPriority ?? s.ProcessPriority;
        var javaOverride = o.JavaPath ?? s.JavaPathOverride;

        progress.Report("加载版本 json…");
        var merged = await LoadMergedVersionAsync(instance, ct);

        // 2. Java resolution: instance first, then discovered
        var requiredMajor = RequiredJavaMajor(merged);
        JavaInstallation java;
        try { java = await _java.EnsureAsync(requiredMajor, javaOverride, progress, ct); }
        catch (IOException ex) { return new(null, ex.Message, "", Array.Empty<string>()); }

        var ctx = PlatformContext.Current();
        var resolver = new VersionResolver(ctx, _paths.LibrariesDir);
        var libraries = resolver.ResolveLibraries(merged);
        var clientJar = _paths.ClientJarFile(instance.Id);

        // Sanity: half-installed instances must not launch.
        var missing = libraries.Where(l => !File.Exists(l.LocalPath)).Take(3).ToList();
        if (missing.Count > 0 || !File.Exists(clientJar))
            return new(null, "游戏文件不完整，请重新安装该实例。", "", Array.Empty<string>());

        // 3. game directory per isolation mode
        var gameDir = GameDirFor(instance);
        Directory.CreateDirectory(gameDir);

        // 4. natives
        var nativesDir = _paths.NativesDir(instance.Id);
        await ExtractNativesAsync(libraries, nativesDir, ct);

        // 5. memory
        int memoryMb;
        var memAuto = o.MemoryAuto ?? s.MemoryAuto;
        if (memAuto)
        {
            var total = ProcessUtil.GetTotalPhysicalMemoryMb();
            memoryMb = MemoryCalculator.Auto(total, ProcessUtil.GetFreePhysicalMemoryMb(), !java.Is64Bit).AllocMb;
            // 现代版本给太少会卡成幻灯片：只要机器本身撑得住，就保底 2 GB（32 位 Java 除外）
            if (java.Is64Bit) memoryMb = Math.Max(memoryMb, (int)Math.Min(2048, total / 2));
        }
        else
        {
            memoryMb = Math.Max(MemoryCalculator.MinAllocatableMb, o.MemoryMb ?? s.MemoryMb);
        }

        // 6. argument expansion
        var assetIndexName = merged.AssetIndex?.Id ?? merged.Assets ?? "legacy";
        var variables = new Dictionary<string, string>
        {
            ["natives_directory"] = nativesDir,
            ["launcher_name"] = "CubeLauncher",
            ["launcher_version"] = "0.1.0",
            ["classpath_separator"] = ctx.ClasspathSeparatorChar,
            ["classpath"] = resolver.BuildClasspath(libraries, clientJar),
            ["library_directory"] = _paths.LibrariesDir,
            ["auth_player_name"] = account.Username,
            ["version_name"] = s.CustomVersionInfo is { Length: > 0 } info
                ? $"{instance.GameVersion} | {info}" : instance.GameVersion,
            ["game_directory"] = gameDir,
            ["assets_root"] = _paths.AssetsDir,
            ["assets_index_name"] = assetIndexName,
            ["auth_uuid"] = account.Uuid.Replace("-", ""),
            ["auth_access_token"] = offlineSession ? "0" : account.AccessToken,
            ["user_type"] = account.IsOffline ? "legacy" : "msa",
            ["version_type"] = "CubeLauncher",
            ["game_assets"] = Path.Combine(_paths.AssetsDir, "virtual", assetIndexName),
            ["auth_session"] = offlineSession ? "offline" : account.AccessToken,
            ["clientid"] = "0",
            ["auth_xuid"] = "0",
        };
        if (width > 0 && height > 0)
        {
            variables["resolution_width"] = width.ToString();
            variables["resolution_height"] = height.ToString();
        }

        var features = new Dictionary<string, bool>
        {
            ["is_demo_user"] = false,
            ["has_custom_resolution"] = width > 0 && height > 0,
        };

        var jvmArgs = VersionResolver.ExpandArguments(merged, ArgumentSetPart.Jvm, ctx, variables, features);
        var gameArgs = VersionResolver.ExpandArguments(merged, ArgumentSetPart.Game, ctx, variables, features);

        var finalArgs = new List<string>
        {
            $"-Xms{Math.Min(memoryMb, 1024)}m",
            $"-Xmx{memoryMb}m",
        };
        // 游戏日志按 UTF-8 输出，否则中文系统上日志里的设备名等会变成乱码
        finalArgs.Add("-Dstdout.encoding=UTF-8");
        finalArgs.Add("-Dstderr.encoding=UTF-8");
        finalArgs.Add("-Dsun.stdout.encoding=UTF-8");
        finalArgs.Add("-Dsun.stderr.encoding=UTF-8");
        if (s.ForceChinese) finalArgs.Add("-Duser.language=zh");
        if (s.ForceChinese) finalArgs.Add("-Duser.country=CN");
        if (ctx.Os == OsKind.Osx) finalArgs.Add("-XstartOnFirstThread"); // LWJGL on macOS
        // 额外参数放在版本自带参数之前；用户/优化器给的 -Xmx/-Xms 不在这里生效，内存只由上面的设置决定。
        finalArgs.AddRange(PerformanceTuning.ParseExtraJvmArgs(o.ExtraJvmArgs ?? s.ExtraJvmArgs)
            .Where(a => !a.StartsWith("-Xmx") && !a.StartsWith("-Xms")));
        finalArgs.AddRange(jvmArgs.Where(a => !a.StartsWith("-Xmx") && !a.StartsWith("-Xms")));
        if (title is { Length: > 0 }) finalArgs.Add($"-Dminecraft.launcher.brand={title}");
        finalArgs.Add(merged.MainClass ?? throw new InvalidOperationException("版本 json 缺少 mainClass"));
        finalArgs.AddRange(gameArgs);

        // 7. spawn
        var logsDir = _paths.InstanceLogsDir(instance.Id);
        Directory.CreateDirectory(logsDir);
        var logFile = Path.Combine(logsDir, "launcher-output.log");
        var psi = new ProcessStartInfo(java.Path, finalArgs)
        {
            WorkingDirectory = gameDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        progress.Report($"启动 {instance.Name}（Java {java.MajorVersion}, {memoryMb} MB）…");
        // 不记录命令行：正版会话的参数里有访问令牌。
        AppLog.Info($"启动游戏：{instance.Name}（{(offlineSession ? "离线" : "正版")}账号，Java {java.MajorVersion}，{memoryMb} MB）");
        Process process;
        try
        {
            process = Process.Start(psi)
                      ?? throw new InvalidOperationException("无法启动 Java 进程。");
        }
        catch (Exception ex)
        {
            AppLog.Error($"无法启动 Java 进程：{instance.Name}", ex);
            return new(null, ex.Message, logFile, Array.Empty<string>());
        }

        if (priority != GameProcessPriority.Normal)
        {
            ProcessUtil.TrySetPriority(process, priority switch
            {
                GameProcessPriority.AboveNormal => Platform.GamePriority.AboveNormal,
                GameProcessPriority.High => Platform.GamePriority.High,
                _ => Platform.GamePriority.Normal,
            });
        }

        // 进程已经起来了：界面据此把“启动中”换成“运行中”，不要一直挂到游戏退出。
        progress.Report(RunningPrefix + instance.Name);

        instance.LastLaunchedAt = DateTimeOffset.UtcNow;
        await _instances.SaveAsync(instance, ct);

        // Log capture: ring buffer of the last 200 lines for crash reporting.
        var ring = new string[200];
        var ringIndex = 0;
        var logLock = new object();
        var logStream = new StreamWriter(new FileStream(logFile, FileMode.Create, FileAccess.Write, FileShare.Read))
        { AutoFlush = true };

        void HandleLine(string? line)
        {
            if (line is null) return;
            // Never forward tokens: access tokens must not be persisted to disk logs.
            if (!offlineSession && line.Contains(account.AccessToken, StringComparison.Ordinal))
                line = line.Replace(account.AccessToken, "<token>");
            lock (logLock)
            {
                logStream.WriteLine(line);
                ring[ringIndex % 200] = line;
                ringIndex++;
            }
        }

        process.OutputDataReceived += (_, e) => HandleLine(e.Data);
        process.ErrorDataReceived += (_, e) => HandleLine(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await process.WaitForExitAsync(ct);
        await Task.Delay(300); // let remaining async log lines drain
        lock (logLock) logStream.Dispose();

        string[] tail;
        lock (logLock)
        {
            var count = Math.Min(ringIndex, 200);
            tail = Enumerable.Range(0, count)
                .Select(i => ring[(ringIndex - count + i) % 200])
                .Where(l => l is not null).ToArray()!;
        }

        AppLog.Info($"游戏退出：{instance.Name}，退出码 {process.ExitCode}；游戏日志 {logFile}");
        return new LaunchResult(process.ExitCode, null, logFile, tail);
    }

    /// <summary>本机没有合适的 Java、需要先下载时返回要下载的大版本；否则返回 null。</summary>
    public async Task<int?> JavaDownloadNeededAsync(GameInstance instance, CancellationToken ct)
    {
        var merged = await LoadMergedVersionAsync(instance, ct);
        var major = Math.Max(8, RequiredJavaMajor(merged));
        var overridePath = instance.Overrides.JavaPath ?? _settings.Current.JavaPathOverride;
        var found = await _java.TryFindAsync(major, overridePath, ct);
        return found is null ? major : null;
    }

    public async Task EnsureJavaAsync(GameInstance instance, IProgress<string> progress, CancellationToken ct)
    {
        var merged = await LoadMergedVersionAsync(instance, ct);
        await _java.EnsureAsync(RequiredJavaMajor(merged),
            instance.Overrides.JavaPath ?? _settings.Current.JavaPathOverride, progress, ct);
    }

    private static async Task ExtractNativesAsync(IReadOnlyList<ResolvedLibrary> libraries,
        string nativesDir, CancellationToken ct)
    {
        Directory.CreateDirectory(nativesDir);
        foreach (var lib in libraries.Where(l => l.IsNative))
        {
            ct.ThrowIfCancellationRequested();
            using var zip = ZipFile.OpenRead(lib.LocalPath);
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                if (lib.ExtractExcludes.Any(ex => entry.FullName.StartsWith(ex, StringComparison.Ordinal)))
                    continue;
                var dest = Path.Combine(nativesDir, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(dest)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                await Task.Run(() => entry.ExtractToFile(dest), ct);
            }
        }
    }
}
