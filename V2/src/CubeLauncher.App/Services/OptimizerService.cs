using System.Security.Cryptography;
using System.Text;
using CubeLauncher.Core;
using CubeLauncher.Platform;

namespace CubeLauncher.App.Services;

public sealed record OptimizePlan(
    HardwareTier Tier, long TotalMemoryMb, int Cores,
    int ModCount, bool IsModpackLike,
    int RecommendedMemoryMb, string CurrentMemoryText,
    IReadOnlyList<PerformanceTuning.OptionChange> OptionChanges, bool OptionsFileExists,
    IReadOnlyList<PerformanceTuning.PerfMod> ModsToAdd, IReadOnlyList<string> ModsAlreadyThere,
    string? ModsNote, bool AlreadyOptimized);

public sealed record OptimizeSteps(bool Settings, bool Graphics, bool Mods);

public sealed record OptimizeResult(
    bool SettingsDone, int MemoryMb,
    int GraphicsChanged,
    IReadOnlyList<string> ModsInstalled, IReadOnlyList<string> ModsSkipped);

/// <summary>撤销所需的全部信息，存在实例目录下的 optimizer-undo.json。</summary>
public sealed class OptimizerUndo
{
    public bool? OldMemoryAuto { get; set; }
    public int? OldMemoryMb { get; set; }
    public string? OldExtraJvmArgs { get; set; }
    public bool SettingsTouched { get; set; }

    public string? OptionsFile { get; set; }
    public bool OptionsExisted { get; set; }
    /// <summary>我们写入后 options.txt 的 SHA-256；撤销时若文件已被改动就不再覆盖。</summary>
    public string? OptionsWrittenHash { get; set; }

    public List<string> InstalledMods { get; set; } = new();
}

/// <summary>
/// 一键性能优化：分析 → 一次性应用 → 可撤销。
/// 三件事互相独立：内存+JVM 参数、画面选项（options.txt，先备份）、性能 Mod（Modrinth，自动匹配版本）。
/// 不碰存档、不碰用户的 Mod 配置。
/// </summary>
public sealed class OptimizerService
{
    private const string BackupSuffix = ".cube-backup";
    private readonly LauncherPaths _paths;
    private readonly SettingsService _settings;
    private readonly InstanceService _instances;
    private readonly LaunchService _launcher;
    private readonly CommunityService _community;

    public OptimizerService(LauncherPaths paths, SettingsService settings, InstanceService instances,
        LaunchService launcher, CommunityService community)
    {
        _paths = paths;
        _settings = settings;
        _instances = instances;
        _launcher = launcher;
        _community = community;
    }

    private string UndoFile(GameInstance i) => Path.Combine(_paths.VersionDir(i.Id), "optimizer-undo.json");
    private string ModsDir(GameInstance i) => Path.Combine(_launcher.GameDirFor(i), "mods");
    private string OptionsPath(GameInstance i) => Path.Combine(_launcher.GameDirFor(i), "options.txt");

    public bool HasUndo(GameInstance i) => File.Exists(UndoFile(i));

    // 超过这个数量就认为是整合包/重度 Mod 环境：作者已经配好了，不再自动往里加 Mod。
    private const int ModpackModThreshold = 15;

    public async Task<OptimizePlan> AnalyzeAsync(GameInstance instance, CancellationToken ct)
    {
        var total = ProcessUtil.GetTotalPhysicalMemoryMb();
        var free = ProcessUtil.GetFreePhysicalMemoryMb();
        var cores = Environment.ProcessorCount;
        var tier = PerformanceTuning.Classify(total, cores);

        var modsDir = ModsDir(instance);
        var jars = Directory.Exists(modsDir)
            ? Directory.EnumerateFiles(modsDir, "*.jar").Select(Path.GetFileName).Select(n => n!).ToList()
            : new List<string>();
        var recommended = PerformanceTuning.RecommendMemoryMb(total, free, false, jars.Count);

        var o = instance.Overrides;
        var memAuto = o.MemoryAuto ?? _settings.Current.MemoryAuto;
        var curMb = o.MemoryMb ?? _settings.Current.MemoryMb;
        var currentText = memAuto ? "自动分配" : $"{curMb} MB";

        var optionsPath = OptionsPath(instance);
        var exists = File.Exists(optionsPath);
        var original = exists ? await File.ReadAllTextAsync(optionsPath, ct) : null;
        var (_, changes) = PerformanceTuning.ApplyOptions(original, PerformanceTuning.OptionsFor(tier), addMissing: true);

        var perf = PerformanceTuning.PerfModsFor(instance.Loader);
        var there = perf.Where(m => PerformanceTuning.IsModPresent(jars, m.Slug)).ToList();
        var toAdd = perf.Except(there).ToList();
        string? note = null;
        var modpackLike = jars.Count > ModpackModThreshold;
        if (perf.Count == 0)
            note = "这是原版（没有 Mod 加载器），装不了性能 Mod。想要更高帧数，可以在「下载」里装一个 Fabric 版本。";
        else if (modpackLike)
            note = $"这个游戏里已经有 {jars.Count} 个 Mod，像是整合包。整合包作者通常已经配好了优化，随便加 Mod 反而可能出问题，所以默认不动。";
        else if (toAdd.Count == 0)
            note = "常见的性能 Mod 都已经装好了。";

        var already = HasUndo(instance);
        return new OptimizePlan(tier, total, cores, jars.Count, modpackLike, recommended, currentText,
            changes, exists, modpackLike ? Array.Empty<PerformanceTuning.PerfMod>() : toAdd,
            there.Select(m => m.Name).ToList(), note, already);
    }

    public async Task<OptimizeResult> ApplyAsync(GameInstance instance, OptimizePlan plan, OptimizeSteps steps,
        IProgress<InstallProgressEvent> progress, CancellationToken ct)
    {
        var undo = await LoadUndoAsync(instance, ct) ?? new OptimizerUndo();
        var o = instance.Overrides;
        var settingsDone = false;
        var graphics = 0;
        var installed = new List<string>();
        var skipped = new List<string>();

        if (steps.Settings)
        {
            progress.Report(new("调整内存与启动参数", 5, ""));
            if (!undo.SettingsTouched) // 只在第一次记录“优化前”的样子，重复优化不会覆盖掉真正的原值
            {
                undo.OldMemoryAuto = o.MemoryAuto;
                undo.OldMemoryMb = o.MemoryMb;
                undo.OldExtraJvmArgs = o.ExtraJvmArgs;
                undo.SettingsTouched = true;
            }
            o.MemoryAuto = false;
            o.MemoryMb = plan.RecommendedMemoryMb;
            o.ExtraJvmArgs = string.Join(' ', PerformanceTuning.JvmFlags(plan.RecommendedMemoryMb));
            await _instances.SaveAsync(instance, ct);
            await SaveUndoAsync(instance, undo, ct);
            settingsDone = true;
        }

        if (steps.Graphics)
        {
            progress.Report(new("调整画面选项", 20, ""));
            var path = OptionsPath(instance);
            var existed = File.Exists(path);
            var original = existed ? await File.ReadAllTextAsync(path, ct) : null;
            var (text, changes) = PerformanceTuning.ApplyOptions(original,
                PerformanceTuning.OptionsFor(plan.Tier), addMissing: true);
            if (changes.Count > 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (existed && undo.OptionsFile is null) // 只在第一次备份原文件
                    File.Copy(path, path + BackupSuffix, overwrite: true);
                if (undo.OptionsFile is null)
                {
                    undo.OptionsFile = path;
                    undo.OptionsExisted = existed;
                }
                var tmp = path + ".tmp";
                await File.WriteAllTextAsync(tmp, text, new UTF8Encoding(false), ct);
                File.Move(tmp, path, overwrite: true);
                undo.OptionsWrittenHash = HashText(text);
                graphics = changes.Count;
                await SaveUndoAsync(instance, undo, ct);
            }
        }

        if (steps.Mods && plan.ModsToAdd.Count > 0)
        {
            var dir = ModsDir(instance);
            Directory.CreateDirectory(dir);
            var i = 0;
            foreach (var mod in plan.ModsToAdd)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report(new($"安装 {mod.Name}", 30 + 65 * i / plan.ModsToAdd.Count, mod.Why));
                i++;
                var before = Directory.EnumerateFiles(dir).ToHashSet(StringComparer.OrdinalIgnoreCase);
                try
                {
                    await _community.InstallModrinthAsync(
                        new CommunityProject
                        {
                            Id = mod.Slug, Slug = mod.Slug, Title = mod.Name,
                            Source = ProjectSource.Modrinth, Kind = ProjectKind.Mod,
                        },
                        instance, "原名", _settings.Current.MaxDownloadThreads,
                        new Progress<InstallProgressEvent>(_ => { }), ct);
                    installed.Add(mod.Name);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    // 没有适配这个游戏版本的文件之类：跳过它，不影响其它项
                    skipped.Add($"{mod.Name}（{(ex is InvalidOperationException ? "还没有适配 " + instance.GameVersion + " 的版本" : "下载失败")}）");
                }
                // 只记录这一步新出现的文件（包含它拉进来的依赖），撤销时不会误删原本就有的
                foreach (var f in Directory.EnumerateFiles(dir).Where(f => !before.Contains(f)))
                    undo.InstalledMods.Add(f);
                await SaveUndoAsync(instance, undo, ct);
            }
        }

        progress.Report(new("完成", 100, ""));
        return new OptimizeResult(settingsDone, plan.RecommendedMemoryMb, graphics, installed, skipped);
    }

    /// <summary>撤销上一次优化。返回无法还原的部分的说明（为空表示全部还原）。</summary>
    public async Task<List<string>> UndoAsync(GameInstance instance, CancellationToken ct)
    {
        var notes = new List<string>();
        var undo = await LoadUndoAsync(instance, ct);
        if (undo is null) return notes;

        if (undo.SettingsTouched)
        {
            var o = instance.Overrides;
            o.MemoryAuto = undo.OldMemoryAuto;
            o.MemoryMb = undo.OldMemoryMb;
            o.ExtraJvmArgs = undo.OldExtraJvmArgs;
            await _instances.SaveAsync(instance, ct);
        }

        if (undo.OptionsFile is { } path)
        {
            var current = File.Exists(path) ? await File.ReadAllTextAsync(path, ct) : null;
            if (current is not null && HashText(current) != undo.OptionsWrittenHash)
            {
                notes.Add("你在优化之后又改过画面设置，所以画面部分没有还原。");
            }
            else if (undo.OptionsExisted && File.Exists(path + BackupSuffix))
            {
                File.Move(path + BackupSuffix, path, overwrite: true);
            }
            else if (!undo.OptionsExisted && current is not null)
            {
                File.Delete(path);
            }
        }

        foreach (var f in undo.InstalledMods)
        {
            try { if (File.Exists(f)) File.Delete(f); }
            catch (IOException) { notes.Add($"{Path.GetFileName(f)} 正在使用，没能删除。"); }
        }

        File.Delete(UndoFile(instance));
        return notes;
    }

    private static string HashText(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private async Task<OptimizerUndo?> LoadUndoAsync(GameInstance i, CancellationToken ct)
    {
        var f = UndoFile(i);
        if (!File.Exists(f)) return null;
        try { return JsonDefaults.Deserialize<OptimizerUndo>(await File.ReadAllTextAsync(f, ct)); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { return null; }
    }

    private async Task SaveUndoAsync(GameInstance i, OptimizerUndo undo, CancellationToken ct)
    {
        var f = UndoFile(i);
        var tmp = f + ".tmp";
        await File.WriteAllTextAsync(tmp, JsonDefaults.Serialize(undo), ct);
        File.Move(tmp, f, overwrite: true);
    }
}
