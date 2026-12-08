using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Channels;
using AdbLogCat.Core.Model;
using AdbLogCat.Core.Parsing;

namespace AdbLogCat.Core.Adb;

/// <summary>
/// 持续运行 logcat：退出/断线后按指数退避自动重连，并把解析后的日志写入有界队列。
/// 队列满时丢弃新行并计数，绝不阻塞读取线程。
/// </summary>
public sealed class LogcatRunner : IAsyncDisposable
{
    private readonly AdbClient _adb;
    private readonly LogcatOptions _options;
    private readonly Channel<LogEntry> _channel;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private long _dropped;

    public LogcatRunner(AdbClient adb, LogcatOptions options)
    {
        _adb = adb;
        _options = options;
        _channel = Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(options.ChannelCapacity)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false,
        });
    }

    public event EventHandler<LogcatStateChangedEventArgs>? StateChanged;

    public ChannelReader<LogEntry> Reader => _channel.Reader;

    public bool IsRunning => _loop is { IsCompleted: false };

    /// <summary>因队列满而丢弃的行数。</summary>
    public long DroppedEntries => Interlocked.Read(ref _dropped);

    /// <summary>最近一次状态。</summary>
    public LogcatState State { get; private set; } = LogcatState.Stopped;

    public void Start()
    {
        if (_loop is { IsCompleted: false }) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        var cts = _cts;
        var loop = _loop;
        if (cts is null || loop is null) return;

        try { cts.Cancel(); } catch (ObjectDisposedException) { }

        try { await loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (TimeoutException) { }
        catch (OperationCanceledException) { }

        cts.Dispose();
        _cts = null;
        _loop = null;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var attempt = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Raise(LogcatState.Starting, attempt, null);
                Process? process = null;
                try
                {
                    process = _adb.StartLogcatStream(_options.Serial, _options.Arguments);
                    using var registration = ct.Register(() => AdbClient.TryKill(process));

                    var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
                    Raise(LogcatState.Streaming, 0, null);
                    attempt = 0;

                    var parser = new LogcatLineParser(_options.YearOverride);
                    while (true)
                    {
                        var line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                        if (line is null) break;

                        var entry = parser.Parse(line);
                        if (entry is null) continue;
                        if (!_channel.Writer.TryWrite(entry)) Interlocked.Increment(ref _dropped);
                    }

                    if (ct.IsCancellationRequested) break;

                    var message = "logcat 输出已结束";
                    if (process.WaitForExit(500))
                    {
                        var stderr = await SafeReadAsync(stderrTask).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(stderr)) message = Summarize(stderr);
                    }

                    attempt++;
                    Raise(LogcatState.Retrying, attempt, message);
                }
                catch (Win32Exception ex)
                {
                    // adb 不存在或无权限：不再重试，直接失败
                    Raise(LogcatState.Failed, attempt, ex.Message);
                    break;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    attempt++;
                    Raise(LogcatState.Retrying, attempt, ex.Message);
                }
                finally
                {
                    AdbClient.TryKill(process);
                    process?.Dispose();
                }

                if (ct.IsCancellationRequested) break;

                var delay = TimeSpan.FromSeconds(Math.Min(
                    _options.MaxRetryDelaySeconds,
                    Math.Pow(2, Math.Min(attempt, 5))));

                try { await Task.Delay(delay, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            Raise(LogcatState.Stopped, 0, null);
        }
    }

    private void Raise(LogcatState state, int attempt, string? message)
    {
        State = state;
        StateChanged?.Invoke(this, new LogcatStateChangedEventArgs(state, attempt, message));
    }

    private static async Task<string> SafeReadAsync(Task<string> task)
    {
        try { return await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (Exception) { return string.Empty; }
    }

    private static string Summarize(string stderr)
    {
        var line = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;
        return line.Length <= 200 ? line : line[..200];
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }
}
