using System.Text;
using System.Threading.Channels;
using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Export;

public enum ExportMode
{
    /// <summary>原样输出 logcat 行。</summary>
    Raw,

    /// <summary>补上进程名，便于阅读。</summary>
    Enhanced,

    /// <summary>CSV（带表头），便于 Excel 打开。</summary>
    Csv,
}

public enum ExportEncoding
{
    Utf8,
    Utf8Bom,
}

public sealed class ExportOptions
{
    public required string FilePath { get; init; }

    public ExportMode Mode { get; init; } = ExportMode.Raw;

    public ExportEncoding Encoding { get; init; } = ExportEncoding.Utf8;

    public bool UseCrlf { get; init; } = true;

    /// <summary>单文件上限（MB），超出后自动切分为 name.1.txt、name.2.txt。</summary>
    public int RotateMegabytes { get; init; } = 100;

    public bool WriteHeader { get; init; } = true;

    public string? Header { get; init; }
}

/// <summary>
/// 实时落盘：后台线程消费队列写文件，调用方永远不会被磁盘阻塞。
/// 每秒 flush 一次，异常时通过 <see cref="Failed"/> 上报并停止写盘。
/// </summary>
public sealed class LogFileWriter : IAsyncDisposable
{
    private readonly ExportOptions _options;
    private readonly Channel<LogEntry> _queue;
    private readonly CancellationTokenSource _cts = new();
    private readonly Encoding _encoding;
    private readonly byte[] _newLine;

    private Task? _loop;
    private StreamWriter? _writer;
    private string _currentPath = string.Empty;
    private long _bytesThisFile;
    private long _written;
    private int _rotation;
    private DateTime _lastFlushUtc = DateTime.UtcNow;

    public LogFileWriter(ExportOptions options)
    {
        _options = options;
        _encoding = options.Encoding == ExportEncoding.Utf8Bom
            ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
            : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        var newLineText = options.UseCrlf ? "\r\n" : "\n";
        _newLine = _encoding.GetBytes(newLineText);

        _queue = Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(20_000)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    public event Action<string>? Failed;

    public long Written => Interlocked.Read(ref _written);

    public string CurrentPath => _currentPath;

    public bool IsFaulted { get; private set; }

    public void Start()
    {
        if (_loop is not null) return;
        _loop = Task.Run(WriteLoopAsync);
    }

    /// <summary>入队一行；队列满时返回 false（不阻塞调用方）。</summary>
    public bool TryWrite(LogEntry entry) => _queue.Writer.TryWrite(entry);

    private async Task WriteLoopAsync()
    {
        try
        {
            EnsureWriter();

            await foreach (var entry in _queue.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
            {
                var line = Format(entry);
                var bytes = _encoding.GetByteCount(line) + _newLine.Length;

                if (_options.RotateMegabytes > 0
                    && _bytesThisFile + bytes > (long)_options.RotateMegabytes * 1024 * 1024)
                {
                    Rotate();
                }

                _writer!.Write(line);
                _writer!.Write(_encoding.GetString(_newLine));
                _bytesThisFile += bytes;
                Interlocked.Increment(ref _written);

                if (DateTime.UtcNow - _lastFlushUtc >= TimeSpan.FromSeconds(1))
                {
                    _writer.Flush();
                    _lastFlushUtc = DateTime.UtcNow;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (Exception ex)
        {
            IsFaulted = true;
            Failed?.Invoke(ex.Message);
        }
        finally
        {
            try
            {
                _writer?.Flush();
                _writer?.Dispose();
            }
            catch (Exception)
            {
                // 关闭阶段的异常忽略
            }
        }
    }

    private void EnsureWriter()
    {
        var directory = Path.GetDirectoryName(_options.FilePath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        _writer = new StreamWriter(new FileStream(
            _options.FilePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.ReadWrite), _encoding)
        {
            AutoFlush = false,
        };

        _currentPath = _options.FilePath;
        _bytesThisFile = 0;
        _lastFlushUtc = DateTime.UtcNow;

        if (_options.WriteHeader && !string.IsNullOrEmpty(_options.Header))
        {
            foreach (var line in _options.Header.Split('\n'))
            {
                _writer.Write("# " + line.TrimEnd('\r'));
                _writer.Write(_encoding.GetString(_newLine));
                _bytesThisFile += _encoding.GetByteCount("# " + line.TrimEnd('\r')) + _newLine.Length;
            }
        }

        _writer.Flush();
    }

    private void Rotate()
    {
        _writer?.Flush();
        _writer?.Dispose();
        _writer = null;

        _rotation++;
        var directory = Path.GetDirectoryName(_options.FilePath) ?? ".";
        var name = Path.GetFileNameWithoutExtension(_options.FilePath);
        var extension = Path.GetExtension(_options.FilePath);
        var next = Path.Combine(directory, $"{name}.{_rotation}{extension}");

        _writer = new StreamWriter(new FileStream(next, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), _encoding)
        {
            AutoFlush = false,
        };
        _currentPath = next;
        _bytesThisFile = 0;
    }

    private string Format(LogEntry entry)
    {
        switch (_options.Mode)
        {
            case ExportMode.Enhanced:
                var process = string.IsNullOrEmpty(entry.Process) ? "-" : entry.Process;
                return $"{entry.TimeText} {entry.Level.ToChar()} {entry.Pid,6} {entry.Tid,6} [{process}] {entry.Tag}: {entry.Message}";
            case ExportMode.Csv:
                return string.Join(',',
                    Csv(entry.TimeText), Csv(entry.Level.ToChar().ToString()), Csv(entry.Pid.ToString()),
                    Csv(entry.Tid.ToString()), Csv(entry.Process ?? string.Empty), Csv(entry.Tag), Csv(entry.Message));
            default:
                return entry.Raw;
        }
    }

    private static string Csv(string value)
    {
        if (value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return value;
        return '"' + value.Replace("\"", "\"\"") + '"';
    }

    public async Task StopAsync()
    {
        _queue.Writer.TryComplete();
        try
        {
            if (_loop is not null) await _loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _cts.Cancel();
        }
        catch (OperationCanceledException)
        {
            // ignore
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
