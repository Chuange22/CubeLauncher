using System.Text;

namespace CubeLauncher.App.Services;

/// <summary>
/// 启动器自己的运行日志（logs/launcher.log）。游戏日志在各实例目录里，这里只记启动器做了什么、哪里失败了。
/// 超过 2 MB 就把旧的改名为 launcher.old.log，所以总占用不会超过约 4 MB。
/// 约定：调用方不要把令牌、密码放进消息；异常只记类型、消息和堆栈。
/// </summary>
public static class AppLog
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private static readonly object Gate = new();
    private static string? _dir;

    public static string? FilePath => _dir is null ? null : Path.Combine(_dir, "launcher.log");

    public static void Init(string logsDir)
    {
        _dir = logsDir;
        try { Directory.CreateDirectory(logsDir); } catch { /* 之后每次写入会再试，不影响启动 */ }
    }

    public static void Info(string message) => Write("INFO ", message, null);
    public static void Warn(string message) => Write("WARN ", message, null);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        var file = FilePath;
        if (file is null) return;
        try
        {
            var sb = new StringBuilder();
            sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ")
              .Append(level).Append(' ').AppendLine(message);
            if (ex is not null) sb.Append("    ").AppendLine(ex.ToString().Replace("\n", "\n    "));

            lock (Gate)
            {
                Directory.CreateDirectory(_dir!);
                Rotate(file);
                File.AppendAllText(file, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // 写日志本身失败就算了，不能因此让启动器出错。
        }
    }

    private static void Rotate(string file)
    {
        var info = new FileInfo(file);
        if (!info.Exists || info.Length < MaxBytes) return;
        var old = Path.Combine(_dir!, "launcher.old.log");
        if (File.Exists(old)) File.Delete(old);
        File.Move(file, old);
    }

    /// <summary>读取最后 <paramref name="maxLines"/> 行，给设置页显示。文件不存在时返回提示文字。</summary>
    public static string ReadTail(int maxLines = 300)
    {
        var file = FilePath;
        if (file is null || !File.Exists(file)) return "（还没有日志。启动器运行一段时间或出现问题后，这里会有内容。）";
        try
        {
            lock (Gate)
            {
                // 允许与写入共享，避免读的时候正好被占用。
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs, Encoding.UTF8);
                var queue = new Queue<string>(maxLines);
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    if (queue.Count == maxLines) queue.Dequeue();
                    queue.Enqueue(line);
                }
                return queue.Count == 0 ? "（日志是空的。）" : string.Join(Environment.NewLine, queue);
            }
        }
        catch (Exception ex)
        {
            return $"读取日志失败：{ex.Message}";
        }
    }

    /// <summary>删除运行日志与崩溃日志，返回删除的文件数。</summary>
    public static int ClearAll()
    {
        if (_dir is null || !Directory.Exists(_dir)) return 0;
        var count = 0;
        lock (Gate)
        {
            foreach (var f in Directory.GetFiles(_dir, "*.log"))
            {
                try { File.Delete(f); count++; }
                catch { /* 被占用的跳过 */ }
            }
        }
        return count;
    }
}
