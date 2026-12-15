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
}
