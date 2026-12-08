using System.IO;

namespace AdbLogCat.App;

/// <summary>
/// 轻量诊断日志：在数据目录下放一个 <c>debug.on</c> 文件即可开启，输出到同目录的 <c>debug.log</c>。
/// 用于排查「进程名不刷新」「收不到日志」这类问题。
/// </summary>
internal static class Diag
{
    private static readonly bool Enabled = File.Exists(Path.Combine(AppPaths.DataDirectory, "debug.on"));

    public static string LogPath { get; } = Path.Combine(AppPaths.DataDirectory, "debug.log");

    public static void Log(string message)
    {
        if (!Enabled) return;
        try
        {
            File.AppendAllText(
                LogPath,
                $"{DateTime.Now:HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // 诊断日志失败不影响主流程
        }
    }
}
