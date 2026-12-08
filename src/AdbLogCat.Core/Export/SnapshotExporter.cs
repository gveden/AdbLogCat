using System.Text;
using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Export;

/// <summary>一次性导出（把当前缓冲/当前视图写成文件）。实时录制用 <see cref="LogFileWriter"/>。</summary>
public static class SnapshotExporter
{
    public static void Write(
        string path,
        IReadOnlyList<LogEntry> entries,
        bool csv = false,
        string? device = null,
        string? filter = null,
        bool bom = true)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        using var writer = new StreamWriter(path, append: false, new UTF8Encoding(bom));
        var lineEnding = Environment.NewLine;

        if (csv)
        {
            writer.Write("时间,级别,PID,TID,进程,TAG,消息" + lineEnding);
        }
        else
        {
            writer.Write("# ADB LogCat 导出" + lineEnding);
            writer.Write($"# 设备: {device ?? "-"}" + lineEnding);
            writer.Write($"# 过滤: {filter ?? "全部"}" + lineEnding);
            writer.Write($"# 时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}  共 {entries.Count} 行" + lineEnding);
            writer.Write(new string('-', 80) + lineEnding);
        }

        foreach (var entry in entries)
        {
            if (csv)
            {
                writer.Write(string.Join(',',
                    Csv(entry.TimeText),
                    Csv(entry.Level.ToChar().ToString()),
                    Csv(entry.Pid.ToString()),
                    Csv(entry.Tid.ToString()),
                    Csv(entry.Process ?? string.Empty),
                    Csv(entry.Tag),
                    Csv(entry.Message)) + lineEnding);
            }
            else
            {
                writer.Write(entry.Raw + lineEnding);
            }
        }
    }

    private static string Csv(string value) =>
        value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0
            ? value
            : '"' + value.Replace("\"", "\"\"") + '"';
}
