using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AdbLogCat.App.Controls;
using AdbLogCat.Core;
using AdbLogCat.Core.Adb;
using AdbLogCat.Core.Config;
using AdbLogCat.Core.Export;
using AdbLogCat.Core.Filtering;
using AdbLogCat.Core.Model;

namespace AdbLogCat.App;

/// <summary>一台设备的完整会话：采集器 + 进程解析 + 日志仓库 + 视图 + 录制器。</summary>
internal sealed class DeviceSession : IAsyncDisposable
{
    private static readonly Brush StreamingBrush = Freeze("#4EC9B0");
    private static readonly Brush RetryingBrush = Freeze("#E5C07B");
    private static readonly Brush StoppedBrush = Freeze("#8B8B8B");
    private static readonly Brush FailedBrush = Freeze("#F14C4C");

    private readonly AdbClient _adb;
    private readonly AppSettings _settings;
    private readonly Ellipse _dot;
    private readonly TextBlock _title;
    private LogcatRunner? _runner;

    public DeviceSession(DeviceInfo device, AdbClient adb, AppSettings settings, LogPalette palette)
    {
        Device = device;
        _adb = adb;
        _settings = settings;

        Store = new LogStore(settings.MaxLines);
        Resolver = new ProcessResolver(adb);

        View = new LogView
        {
            Items = Store.Visible,
            ProcessLookup = pid => Resolver.NameOf(pid),
        };
        View.ApplyPalette(palette);
        View.SelectionChanged += (_, _) => UpdateSelectionText();

        _dot = new Ellipse { Width = 7, Height = 7, Fill = StoppedBrush, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        _title = new TextBlock { Text = ShortName, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };

        var close = new Button { Style = (Style)Application.Current.FindResource("CloseButton"), ToolTip = "关闭该设备" };
        close.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);

        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(_dot);
        header.Children.Add(_title);
        header.Children.Add(close);

        Tab = new TabItem { Header = header, Content = View, Tag = this };
    }

    public event EventHandler? CloseRequested;

    public event EventHandler? StateChanged;

    public DeviceInfo Device { get; set; }

    public string Serial => Device.Serial;

    public string ShortName => string.IsNullOrWhiteSpace(Device.Model) ? Device.Serial : Device.Model!;

    public LogStore Store { get; }

    public ProcessResolver Resolver { get; }

    public LogView View { get; }

    public TabItem Tab { get; }

    public LogcatState State { get; private set; } = LogcatState.Stopped;

    public string? StateMessage { get; private set; }

    public bool Paused { get; set; }

    /// <summary>过滤条件变了但还没重建可见列表（切到该标签时再重建）。</summary>
    public bool FilterDirty { get; set; }

    public LogFileWriter? Writer { get; private set; }

    public bool IsRunning => _runner is not null;

    public long Dropped => _runner?.DroppedEntries ?? 0;

    public long RateCounter;

    public long RateValue;

    public string? SelectionText { get; private set; }

    public void Start()
    {
        if (_runner is not null) return;

        Store.Clear();
        View.NotifyItemsChanged();

        _runner = new LogcatRunner(_adb, new LogcatOptions
        {
            Serial = Serial,
            Arguments = _settings.LogcatArguments,
        });
        _runner.StateChanged += OnRunnerStateChanged;
        _runner.Start();

        SetState(LogcatState.Starting, null);
    }

    public async Task StopAsync()
    {
        var runner = _runner;
        _runner = null;
        if (runner is not null)
        {
            runner.StateChanged -= OnRunnerStateChanged;
            await runner.DisposeAsync();
        }

        SetState(LogcatState.Stopped, null);
    }

    private void OnRunnerStateChanged(object? sender, LogcatStateChangedEventArgs e)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        dispatcher.BeginInvoke(() =>
        {
            if (e.State == LogcatState.Failed)
            {
                _runner = null;
            }

            SetState(e.State, e.Message, e.Attempt);
        });
    }

    private void SetState(LogcatState state, string? message, int attempt = 0)
    {
        State = state;
        StateMessage = state switch
        {
            LogcatState.Starting => "连接中…",
            LogcatState.Streaming => "实时收流",
            LogcatState.Retrying => message is null ? $"重连中（第 {attempt} 次）" : $"重连中（第 {attempt} 次）：{message}",
            LogcatState.Failed => "失败：" + message,
            _ => "已停止",
        };

        _dot.Fill = state switch
        {
            LogcatState.Streaming => StreamingBrush,
            LogcatState.Retrying or LogcatState.Starting => RetryingBrush,
            LogcatState.Failed => FailedBrush,
            _ => StoppedBrush,
        };

        _title.Text = ShortName;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>把队列里的日志搬进仓库（UI 线程调用，返回本批条数）。</summary>
    public int Pump(List<LogEntry> buffer, int maxLines)
    {
        var runner = _runner;
        if (runner is null) return 0;

        buffer.Clear();
        while (buffer.Count < maxLines && runner.Reader.TryRead(out var entry))
        {
            buffer.Add(entry);
        }

        if (buffer.Count == 0) return 0;

        Store.Add(buffer, pid => Resolver.NameOf(pid));
        RateCounter += buffer.Count;

        var writer = Writer;
        if (writer is not null)
        {
            foreach (var entry in buffer)
            {
                if (!_settings.Export.FilteredOnly || Store.Filter.Accept(entry)) writer.TryWrite(entry);
            }
        }

        if (!Paused) View.NotifyItemsChanged();
        return buffer.Count;
    }

    public async Task<bool> RefreshProcessesAsync()
    {
        if (Device is not { IsOnline: true }) return false;
        try
        {
            return await Resolver.RefreshAsync(Serial);
        }
        catch (Exception ex)
        {
            Diag.Log($"refresh-processes {Serial} failed: {ex.Message}");
            return false;
        }
    }

    public void ApplyFilter(FilterEngine engine)
    {
        Store.SetFilter(engine);
        FilterDirty = false;
        View.NotifyItemsChanged();
    }

    public void ApplyPalette(LogPalette palette) => View.ApplyPalette(palette);

    public bool StartRecording(ExportOptions options, out string? error)
    {
        error = null;
        if (Writer is not null) return true;

        try
        {
            var writer = new LogFileWriter(options);
            writer.Failed += message => Diag.Log($"record {Serial} failed: {message}");
            writer.Start();

            foreach (var entry in Store.Visible) writer.TryWrite(entry);
            Writer = writer;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public async Task<string?> StopRecordingAsync()
    {
        var writer = Writer;
        Writer = null;
        if (writer is null) return null;

        var path = writer.CurrentPath;
        await writer.DisposeAsync();
        return path;
    }

    private void UpdateSelectionText()
    {
        var entry = View.SelectedEntry;
        SelectionText = entry is null ? null : $"已选中 #{entry.Seq:N0}";
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        await StopRecordingAsync().ConfigureAwait(false);
    }

    private static Brush Freeze(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
