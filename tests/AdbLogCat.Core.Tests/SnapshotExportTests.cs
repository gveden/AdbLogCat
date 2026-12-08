using AdbLogCat.Core.Export;
using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Tests;

public class SnapshotExportTests : IDisposable
{
    private readonly string _dir = TestPaths.NewDirectory("snapshot");

    private static LogEntry Entry(int i, string tag = "Net", string message = "hello", string? process = "com.example.shop")
        => new()
        {
            Seq = i,
            Timestamp = DateTime.Now,
            TimeText = "12-08 11:54:04.123",
            Level = LogLevel.Warn,
            Pid = 100 + i,
            Tid = 200 + i,
            Tag = tag,
            Message = message,
            Raw = $"12-08 11:54:04.123  {100 + i} {200 + i} W {tag}: {message}",
            Process = process,
        };

    [Fact]
    public void Writes_header_and_raw_lines()
    {
        var path = Path.Combine(_dir, "view.txt");
        SnapshotExporter.Write(path, new[] { Entry(1), Entry(2) }, csv: false, device: "Pixel 7 (FAKE0001)", filter: "level>=W");

        var lines = File.ReadAllLines(path);

        Assert.Contains("# 设备: Pixel 7 (FAKE0001)", lines);
        Assert.Contains("# 过滤: level>=W", lines);
        Assert.Equal(7, lines.Length); // 5 行头 + 2 行日志
        Assert.Contains("W Net: hello", lines[5]);
    }

    [Fact]
    public void Writes_csv_with_header_and_quoting()
    {
        var path = Path.Combine(_dir, "view.csv");
        SnapshotExporter.Write(path, new[] { Entry(1, message: "a,b \"q\"") }, csv: true);

        var lines = File.ReadAllLines(path);

        Assert.Equal("时间,级别,PID,TID,进程,TAG,消息", lines[0]);
        Assert.Contains("\"a,b \"\"q\"\"\"", lines[1]);
        Assert.Contains("com.example.shop", lines[1]);
    }

    [Fact]
    public void Writes_bom_for_excel()
    {
        var path = Path.Combine(_dir, "bom.txt");
        SnapshotExporter.Write(path, new[] { Entry(1) }, bom: true);

        var bytes = File.ReadAllBytes(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
    }

    [Fact]
    public void Creates_directory_if_missing()
    {
        var path = Path.Combine(_dir, "nested", "deep", "view.txt");
        SnapshotExporter.Write(path, new[] { Entry(1) });

        Assert.True(File.Exists(path));
    }

    public void Dispose() => TestPaths.DeleteQuietly(_dir);
}
