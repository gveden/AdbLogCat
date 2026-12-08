using AdbLogCat.Core.Export;
using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Tests;

public class ExportTests : IDisposable
{
    private readonly string _dir = TestPaths.NewDirectory("export");

    private static LogEntry Entry(int index, string? message = null)
    {
        var text = message ?? $"message {index}";
        return new LogEntry
        {
            Seq = index,
            Timestamp = DateTime.Now,
            TimeText = "12-08 11:54:04.123",
            Level = LogLevel.Info,
            Pid = 100 + index,
            Tid = 200 + index,
            Tag = "Net",
            Message = text,
            Raw = $"12-08 11:54:04.123  {100 + index} {200 + index} I Net: {text}",
            Process = "com.example.shop",
        };
    }

    [Fact]
    public async Task Writes_header_and_raw_lines()
    {
        var path = Path.Combine(_dir, "log.txt");
        await using var writer = new LogFileWriter(new ExportOptions
        {
            FilePath = path,
            Mode = ExportMode.Raw,
            Header = "ADB LogCat 导出\n设备: test",
            WriteHeader = true,
        });

        writer.Start();
        for (var i = 1; i <= 10; i++) Assert.True(writer.TryWrite(Entry(i)));
        await writer.StopAsync();

        var lines = await File.ReadAllLinesAsync(path);
        Assert.Contains("# ADB LogCat 导出", lines);
        Assert.Contains("# 设备: test", lines);
        Assert.Equal(12, lines.Length);
        Assert.Contains("I Net: message 1", lines[2]);
        Assert.Equal(10, writer.Written);
    }

    [Fact]
    public async Task Enhanced_mode_includes_process_name()
    {
        var path = Path.Combine(_dir, "enhanced.txt");
        await using var writer = new LogFileWriter(new ExportOptions
        {
            FilePath = path,
            Mode = ExportMode.Enhanced,
            WriteHeader = false,
        });

        writer.Start();
        writer.TryWrite(Entry(1));
        await writer.StopAsync();

        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("[com.example.shop]", text);
        Assert.Contains("Net:", text);
    }

    [Fact]
    public async Task Csv_mode_quotes_commas()
    {
        var path = Path.Combine(_dir, "log.csv");
        await using var writer = new LogFileWriter(new ExportOptions
        {
            FilePath = path,
            Mode = ExportMode.Csv,
            WriteHeader = false,
        });

        writer.Start();
        writer.TryWrite(Entry(1, "a,b \"quoted\""));
        await writer.StopAsync();

        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("\"a,b \"\"quoted\"\"\"", text);
    }

    [Fact]
    public async Task Rotates_when_file_exceeds_limit()
    {
        var path = Path.Combine(_dir, "rot.txt");
        await using var writer = new LogFileWriter(new ExportOptions
        {
            FilePath = path,
            Mode = ExportMode.Raw,
            RotateMegabytes = 1,
            WriteHeader = false,
        });

        writer.Start();
        var payload = new string('x', 8000);
        for (var i = 1; i <= 300; i++) writer.TryWrite(Entry(i, payload + i));
        await writer.StopAsync();

        var files = Directory.GetFiles(_dir, "rot*.txt");
        Assert.True(files.Length >= 2, $"期望至少 2 个文件，实际 {files.Length}");
        Assert.Contains(files, f => f.EndsWith("rot.1.txt", StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        TestPaths.DeleteQuietly(_dir);
    }
}
