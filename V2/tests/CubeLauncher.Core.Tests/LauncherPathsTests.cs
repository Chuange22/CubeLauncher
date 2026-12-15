using CubeLauncher.Platform;
using Xunit;

namespace CubeLauncher.Core.Tests;

public sealed class LauncherPathsTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "cl-paths-" + Guid.NewGuid().ToString("N"));
    private readonly string _game = Path.Combine(Path.GetTempPath(), "cl-game-" + Guid.NewGuid().ToString("N"));
    private readonly string _logs = Path.Combine(Path.GetTempPath(), "cl-logs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        foreach (var d in new[] { _data, _game, _logs })
            if (Directory.Exists(d)) Directory.Delete(d, recursive: true);
    }

    [Fact]
    public void GameRoot_defaults_to_data_root()
    {
        var paths = new LauncherPaths(_data);
        Assert.Equal(_data, paths.GameRoot);
        Assert.False(paths.HasCustomGameRoot);
        Assert.Equal(Path.Combine(_data, "versions"), paths.VersionsDir);
        Assert.Equal(Path.Combine(_data, "logs"), paths.LogsDir);
        Assert.False(paths.HasCustomLogsDir);
    }

    [Fact]
    public void Saved_game_root_moves_game_files_but_not_config_or_logs()
    {
        new LauncherPaths(_data).SaveGameRoot(_game);

        var paths = new LauncherPaths(_data);
        Assert.True(paths.HasCustomGameRoot);
        Assert.Equal(Path.GetFullPath(_game), paths.GameRoot);
        Assert.Equal(Path.Combine(Path.GetFullPath(_game), "libraries"), paths.LibrariesDir);
        Assert.Equal(Path.Combine(Path.GetFullPath(_game), "runtime"), paths.RuntimeDir);
        Assert.Equal(Path.Combine(_data, "config", "settings.json"), paths.SettingsFile);
        Assert.Equal(Path.Combine(_data, "logs"), paths.LogsDir);
    }

    [Fact]
    public void Game_root_change_is_pending_until_restart()
    {
        var paths = new LauncherPaths(_data);
        Assert.False(paths.GameRootChangePending);

        paths.SaveGameRoot(_game);

        // 当前运行用的还是旧位置，已保存的是新位置。
        Assert.Equal(_data, paths.GameRoot);
        Assert.Equal(Path.GetFullPath(_game), paths.SavedGameRoot);
        Assert.True(paths.GameRootChangePending);
    }

    [Fact]
    public void Saving_null_restores_default()
    {
        var paths = new LauncherPaths(_data);
        paths.SaveGameRoot(_game);
        paths.SaveGameRoot(null);

        Assert.False(new LauncherPaths(_data).HasCustomGameRoot);
        Assert.False(File.Exists(paths.LocationFile));
    }

    [Fact]
    public void Logs_dir_change_applies_immediately_and_persists()
    {
        var paths = new LauncherPaths(_data);
        paths.SaveLogsDir(_logs);

        Assert.Equal(Path.GetFullPath(_logs), paths.LogsDir);
        Assert.True(paths.HasCustomLogsDir);
        Assert.Equal(Path.GetFullPath(_logs), new LauncherPaths(_data).LogsDir);

        paths.SaveLogsDir(null);
        Assert.Equal(Path.Combine(_data, "logs"), paths.LogsDir);
        Assert.False(new LauncherPaths(_data).HasCustomLogsDir);
    }

    [Fact]
    public void Saving_one_location_keeps_the_other()
    {
        var paths = new LauncherPaths(_data);
        paths.SaveGameRoot(_game);
        paths.SaveLogsDir(_logs);
        paths.SaveGameRoot(null);

        var reloaded = new LauncherPaths(_data);
        Assert.False(reloaded.HasCustomGameRoot);
        Assert.Equal(Path.GetFullPath(_logs), reloaded.LogsDir);
    }

    [Fact]
    public void Rejects_relative_path_and_drive_root_without_writing_pointer()
    {
        var paths = new LauncherPaths(_data);
        Assert.Throws<InvalidOperationException>(() => paths.SaveGameRoot("relative/folder"));
        Assert.Throws<InvalidOperationException>(() => paths.SaveGameRoot(Path.GetPathRoot(_data)));
        Assert.Throws<InvalidOperationException>(() => paths.SaveLogsDir("relative/folder"));
        Assert.False(File.Exists(paths.LocationFile));
        Assert.Equal(Path.Combine(_data, "logs"), paths.LogsDir);
    }

    [Fact]
    public void Corrupt_pointer_file_falls_back_to_default()
    {
        Directory.CreateDirectory(_data);
        File.WriteAllText(Path.Combine(_data, "location.json"), "{ not json");

        var paths = new LauncherPaths(_data);
        Assert.Equal(_data, paths.GameRoot);
        Assert.Equal(Path.Combine(_data, "logs"), paths.LogsDir);
    }

    [Fact]
    public void Missing_drive_falls_back_to_default_and_reports_it()
    {
        if (!OperatingSystem.IsWindows()) return; // 盘符只有 Windows 才有
        var missing = Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => $"{(char)c}:\\")
            .FirstOrDefault(d => !Directory.Exists(d));
        if (missing is null) return;

        Directory.CreateDirectory(_data);
        var gone = Path.Combine(missing, "games");
        File.WriteAllText(Path.Combine(_data, "location.json"),
            $"{{\"gameRoot\":{System.Text.Json.JsonSerializer.Serialize(gone)},\"logsDir\":{System.Text.Json.JsonSerializer.Serialize(Path.Combine(missing, "logs"))}}}");

        var paths = new LauncherPaths(_data);
        Assert.Equal(_data, paths.GameRoot);
        Assert.Equal(Path.GetFullPath(gone), paths.GameRootUnavailable);
        Assert.Equal(Path.Combine(_data, "logs"), paths.LogsDir);
        paths.EnsureBaseLayout(); // 不能抛
    }

    [Fact]
    public void EnsureBaseLayout_creates_game_dirs_under_game_root_and_logs_under_logs_dir()
    {
        var p = new LauncherPaths(_data);
        p.SaveGameRoot(_game);
        p.SaveLogsDir(_logs);
        var paths = new LauncherPaths(_data);
        paths.EnsureBaseLayout();

        Assert.True(Directory.Exists(Path.Combine(paths.GameRoot, "versions")));
        Assert.True(Directory.Exists(paths.LogsDir));
        Assert.Equal(Path.GetFullPath(_logs), paths.LogsDir);
        Assert.False(Directory.Exists(Path.Combine(_data, "versions")));
        Assert.False(Directory.Exists(Path.Combine(_data, "logs")));
    }

    // ---------------- 多游戏目录 ----------------

    [Fact]
    public void Saved_roots_always_start_with_the_default_location()
    {
        var paths = new LauncherPaths(_data);

        var roots = paths.SavedGameRoots;

        Assert.Equal(_data, roots[0]);
        Assert.Single(roots);
    }

    [Fact]
    public void Added_roots_persist_and_are_deduplicated()
    {
        var first = new LauncherPaths(_data);
        first.AddSavedGameRoot(_game);
        first.AddSavedGameRoot(_game); // 重复添加不应出现两次

        var paths = new LauncherPaths(_data);
        Assert.Equal(2, paths.SavedGameRoots.Count);
        Assert.Contains(Path.GetFullPath(_game), paths.SavedGameRoots);
    }

    [Fact]
    public void Removing_a_root_keeps_the_default_one()
    {
        var paths = new LauncherPaths(_data);
        paths.AddSavedGameRoot(_game);
        paths.RemoveSavedGameRoot(_game);
        Assert.Single(paths.SavedGameRoots);

        // 默认位置不能被移除
        paths.RemoveSavedGameRoot(_data);
        Assert.Equal(_data, new LauncherPaths(_data).SavedGameRoots[0]);
        Assert.Single(new LauncherPaths(_data).SavedGameRoots);
    }

    [Fact]
    public void Adding_a_root_does_not_switch_to_it()
    {
        var paths = new LauncherPaths(_data);
        paths.AddSavedGameRoot(_game);

        var reloaded = new LauncherPaths(_data);
        Assert.Equal(_data, reloaded.GameRoot);          // 仍然用默认位置
        Assert.False(reloaded.GameRootChangePending);
    }

    [Fact]
    public void Current_root_is_listed_even_when_written_by_an_older_version()
    {
        // 模拟升级前只存了 gameRoot、没有 gameRoots 数组的配置
        Directory.CreateDirectory(Path.Combine(_data, "config"));
        File.WriteAllText(Path.Combine(_data, "location.json"),
            $"{{\"gameRoot\":{System.Text.Json.JsonSerializer.Serialize(_game)}}}");

        var paths = new LauncherPaths(_data);

        Assert.Equal(2, paths.SavedGameRoots.Count);
        Assert.Contains(Path.GetFullPath(_game), paths.SavedGameRoots);
    }

    [Fact]
    public void Counts_existing_minecraft_versions()
    {
        var versions = Path.Combine(_game, "versions");
        Directory.CreateDirectory(Path.Combine(versions, "1.21.1"));
        Directory.CreateDirectory(Path.Combine(versions, "fabric-loader-0.16.5-1.21.1"));
        Directory.CreateDirectory(Path.Combine(versions, "半成品")); // 没有同名 json，不算
        File.WriteAllText(Path.Combine(versions, "1.21.1", "1.21.1.json"), "{}");
        File.WriteAllText(Path.Combine(versions, "fabric-loader-0.16.5-1.21.1",
            "fabric-loader-0.16.5-1.21.1.json"), "{}");

        Assert.Equal(2, LauncherPaths.CountMinecraftVersions(_game));
        Assert.Equal(0, LauncherPaths.CountMinecraftVersions(Path.Combine(_game, "nope")));
    }
}
