using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AdbLogCat.App.Controls;
using AdbLogCat.Core;
using AdbLogCat.Core.Adb;
using AdbLogCat.Core.Config;
using AdbLogCat.Core.Export;
using AdbLogCat.Core.Filtering;
using AdbLogCat.Core.Model;
using Microsoft.Win32;

namespace AdbLogCat.App;

public partial class MainWindow : Window
{
    private readonly SettingsStore _settingsStore = new(AppPaths.DataDirectory);
    private readonly AppSettings _settings;
    private readonly LogStore _store;
    private readonly ObservableCollection<DeviceInfo> _devices = new();
    private readonly ObservableCollection<ProcessInfo> _processes = new();
    private readonly List<LogEntry> _batch = new(8192);

    private readonly DispatcherTimer _pumpTimer = new();
    private readonly DispatcherTimer _deviceTimer = new();
    private readonly DispatcherTimer _pidTimer = new();
    private readonly DispatcherTimer _filterTimer = new();
    private readonly DispatcherTimer _rateTimer = new();

    private AdbClient? _adb;
    private ProcessResolver? _resolver;
    private LogcatRunner? _runner;
    private LogFileWriter? _writer;
    private bool _paused;
    private bool _refreshingDevices;
    private long _rateCounter;
    private long _rateValue;
    private string _stateText = "就绪";
    private string? _errorText;

    public MainWindow()
    {
        _settings = _settingsStore.Load();
        _store = new LogStore(_settings.MaxLines);

        InitializeComponent();

        SetupTimers();
        SetupUi();
        RestoreWindowState();

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    // ───────────────────────── 初始化 ─────────────────────────

    private void SetupTimers()
    {
        _pumpTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.UiRefreshMs, 16, 500));
        _pumpTimer.Tick += OnPumpTick;

        _deviceTimer.Interval = TimeSpan.FromSeconds(3);
        _deviceTimer.Tick += async (_, _) => await RefreshDevicesAsync();

        _pidTimer.Interval = TimeSpan.FromSeconds(2);
        _pidTimer.Tick += OnPidTick;

        _filterTimer.Interval = TimeSpan.FromMilliseconds(300);
        _filterTimer.Tick += OnFilterTick;

        _rateTimer.Interval = TimeSpan.FromSeconds(1);
        _rateTimer.Tick += OnRateTick;
    }

    private void SetupUi()
    {
        var palette = new LogPalette
        {
            FontFamily = new FontFamily(string.IsNullOrWhiteSpace(_settings.FontFamily)
                ? "Cascadia Mono, Consolas, Courier New"
                : $"{_settings.FontFamily}, Consolas, Courier New"),
            FontSize = Math.Clamp(_settings.FontSize, 9, 22),
        };
        Log.ApplyPalette(palette);
        Log.Items = _store.Visible;
        Log.ProcessLookup = pid => _resolver?.NameOf(pid);
        Log.SelectionChanged += (_, _) => UpdateSelection();
        Log.EmptyText = "点击「开始」获取日志";

        DeviceCombo.ItemsSource = _devices;
        DeviceList.ItemsSource = _devices;
        ProcessList.ItemsSource = _processes;

        FilterBox.Text = _settings.FilterExpression;
        RegexCheck.IsChecked = _settings.UseRegex;
        CaseCheck.IsChecked = _settings.CaseSensitive;
        AutoScrollCheck.IsChecked = _settings.AutoScroll;
        Log.AutoScroll = _settings.AutoScroll;
        ApplyLevelsFromSettings();

        BuildPresets();
        UpdateStatusBar();
    }

    private void ApplyLevelsFromSettings()
    {
        var levels = string.IsNullOrEmpty(_settings.Levels) ? "VDIWEF" : _settings.Levels;
        LvlV.IsChecked = levels.Contains('V');
        LvlD.IsChecked = levels.Contains('D');
        LvlI.IsChecked = levels.Contains('I');
        LvlW.IsChecked = levels.Contains('W');
        LvlE.IsChecked = levels.Contains('E');
        LvlF.IsChecked = levels.Contains('F');
    }

    private void BuildPresets()
    {
        AddPreset("全部日志", string.Empty);
        AddPreset("仅崩溃", "level>=E");
        AddPreset("网络请求", "tag:OkHttp || tag:Net || msg~\"timeout\"");
    }

    private void AddPreset(string name, string expression)
    {
        var button = new Button
        {
            Content = name,
            Style = (Style)FindResource("ToolButton"),
            FontSize = 11,
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(0, 0, 6, 6),
        };
        button.Click += (_, _) =>
        {
            FilterBox.Text = expression;
            ApplyFilter();
        };
        PresetPanel.Children.Add(button);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        InitAdb();
        await RefreshDevicesAsync();
        ApplyFilter();
        _deviceTimer.Start();
        _rateTimer.Start();
        UpdateStatusBar();
    }

    private void InitAdb()
    {
        var path = AdbLocator.Locate(_settings.AdbPath);
        if (path is null)
        {
            _stateText = "未找到 adb.exe，请在「设置」中指定路径";
            StatAdb.Text = "adb 未找到";
            return;
        }

        _settings.AdbPath = path;
        _adb = new AdbClient(path);
        _resolver = new ProcessResolver(_adb);
        StatAdb.Text = "adb " + Path.GetFileName(Path.GetDirectoryName(path));
        _ = LoadAdbVersionAsync();
    }

    private async Task LoadAdbVersionAsync()
    {
        var adb = _adb;
        if (adb is null) return;
        try
        {
            var result = await adb.RunAsync("version");
            var line = result.StandardOutput
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(l => l.Contains("Android Debug Bridge version", StringComparison.OrdinalIgnoreCase));
            if (line is not null)
            {
                const string marker = "Android Debug Bridge version";
                var index = line.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                var version = index >= 0 ? line[(index + marker.Length)..].Trim() : line.Trim();
                Dispatcher.Invoke(() => StatAdb.Text = $"adb {version}");
            }
        }
        catch (Exception)
        {
            // 版本号取不到不影响使用
        }
    }

    // ───────────────────────── 设备 ─────────────────────────

    private async Task RefreshDevicesAsync()
    {
        if (_adb is null || _refreshingDevices) return;

        IReadOnlyList<DeviceInfo> list;
        try
        {
            list = await _adb.GetDevicesAsync();
        }
        catch (Exception ex)
        {
            SetState("adb 连接失败：" + ex.Message);
            return;
        }

        _refreshingDevices = true;
        try
        {
            var currentSerial = (DeviceCombo.SelectedItem as DeviceInfo)?.Serial ?? _settings.LastDevice;
            _devices.Clear();
            foreach (var device in list) _devices.Add(device);

            var pick = _devices.FirstOrDefault(d => d.Serial == currentSerial)
                       ?? _devices.FirstOrDefault(d => d.IsOnline)
                       ?? _devices.FirstOrDefault();

            DeviceCombo.SelectedItem = pick;
            DeviceList.SelectedItem = pick;

            Log.EmptyText = _devices.Count == 0
                ? "未检测到设备：请连接 USB 并开启 USB 调试"
                : "点击「开始」获取日志";

            if (_devices.Count == 0) SetState("未检测到设备");
            else if (pick is { IsOnline: false }) SetState(pick.Detail);
            else if (_runner is null) SetState("就绪");
        }
        finally
        {
            _refreshingDevices = false;
        }

        UpdateStatusBar();
    }

    private async void OnRefreshDevices(object sender, RoutedEventArgs e)
    {
        await RefreshDevicesAsync();
        if (_adb is not null) await RefreshProcessesAsync();
    }

    private async void OnDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingDevices) return;

        var device = DeviceCombo.SelectedItem as DeviceInfo;
        DeviceList.SelectedItem = device;
        if (device is null) return;

        _settings.LastDevice = device.Serial;

        if (_runner is not null)
        {
            await StopStreamingAsync();
            if (device.IsOnline) StartStreaming();
        }

        if (device.IsOnline) await RefreshProcessesAsync();
        else _processes.Clear();
    }

    private void OnDeviceListChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingDevices) return;
        if (DeviceList.SelectedItem is DeviceInfo device && !ReferenceEquals(DeviceCombo.SelectedItem, device))
        {
            DeviceCombo.SelectedItem = device;
        }
    }

    private async Task RefreshProcessesAsync()
    {
        var device = DeviceCombo.SelectedItem as DeviceInfo;
        if (_resolver is null || device is not { IsOnline: true }) return;

        try
        {
            var ok = await _resolver.RefreshAsync(device.Serial);
            Diag.Log($"refresh-processes serial={device.Serial} ok={ok} count={_resolver.Snapshot.Count}");
            UpdateProcessList();
        }
        catch (Exception ex)
        {
            Diag.Log("refresh-processes failed: " + ex);
        }
    }

    private async void OnPidTick(object? sender, EventArgs e)
    {
        Diag.Log("pid-tick");
        await RefreshProcessesAsync();
    }

    private void UpdateProcessList()
    {
        if (_resolver is null) return;

        var keyword = ProcessSearch.Text.Trim();
        IEnumerable<ProcessInfo> query = _resolver.Snapshot;
        if (keyword.Length > 0)
        {
            query = query.Where(p => p.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }

        var next = query.Take(500).ToList();
        if (next.Count == _processes.Count && next.SequenceEqual(_processes)) return;

        _processes.Clear();
        foreach (var process in next) _processes.Add(process);
    }

    private void OnProcessSearchChanged(object sender, TextChangedEventArgs e)
    {
        ProcessSearchHint.Visibility = string.IsNullOrEmpty(ProcessSearch.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateProcessList();
    }

    private void OnProcessSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingDevices) return;
        if (ProcessList.SelectedItem is not ProcessInfo process) return;

        FilterBox.Text = $"pkg:{process.BasePackage}";
        ApplyFilter();
    }

    // ───────────────────────── 采集 ─────────────────────────

    private void OnStartStop(object sender, RoutedEventArgs e)
    {
        if (_runner is not null)
        {
            _ = StopStreamingAsync();
        }
        else
        {
            StartStreaming();
        }
    }

    private void StartStreaming()
    {
        Diag.Log($"start-streaming device={(DeviceCombo.SelectedItem as DeviceInfo)?.Serial} adb={_adb?.AdbPath} resolver={_resolver is not null}");
        if (_adb is null)
        {
            SetState("未找到 adb.exe，无法开始");
            return;
        }

        if (DeviceCombo.SelectedItem is not DeviceInfo device)
        {
            SetState("请先选择设备");
            return;
        }

        if (!device.IsOnline)
        {
            SetState(device.Detail);
            return;
        }

        _store.Clear();
        Log.NotifyItemsChanged();

        _runner = new LogcatRunner(_adb, new LogcatOptions
        {
            Serial = device.Serial,
            Arguments = _settings.LogcatArguments,
        });
        _runner.StateChanged += OnRunnerStateChanged;
        _runner.Start();

        _pumpTimer.Start();
        _pidTimer.Start();

        StartBtn.Content = "⏹ 停止";
        PauseBtn.IsEnabled = true;
        _paused = false;
        PauseBtn.Content = "⏸ 暂停";
        SetState("连接中…");
        _settings.LastDevice = device.Serial;
    }

    private async Task StopStreamingAsync()
    {
        _pumpTimer.Stop();
        _pidTimer.Stop();

        var runner = _runner;
        _runner = null;
        if (runner is not null)
        {
            runner.StateChanged -= OnRunnerStateChanged;
            await runner.DisposeAsync();
        }

        StartBtn.Content = "▶ 开始";
        PauseBtn.IsEnabled = false;
        _paused = false;
        PauseBtn.Content = "⏸ 暂停";
        SetState("已停止");
        UpdateStatusBar();
    }

    private void OnRunnerStateChanged(object? sender, LogcatStateChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _stateText = e.State switch
            {
                LogcatState.Starting => "连接中…",
                LogcatState.Streaming => "已连接 · 实时收流",
                LogcatState.Retrying => e.Message is null
                    ? $"重连中（第 {e.Attempt} 次）"
                    : $"重连中（第 {e.Attempt} 次）：{e.Message}",
                LogcatState.Failed => "失败：" + e.Message,
                _ => "已停止",
            };

            if (e.State == LogcatState.Failed)
            {
                _pumpTimer.Stop();
                StartBtn.Content = "▶ 开始";
                PauseBtn.IsEnabled = false;
                _runner = null;
            }

            UpdateStatusBar();
        });
    }

    private void OnPumpTick(object? sender, EventArgs e)
    {
        var runner = _runner;
        if (runner is null) return;

        _batch.Clear();
        var limit = Math.Max(1, _settings.MaxLinesPerTick);
        while (_batch.Count < limit && runner.Reader.TryRead(out var entry))
        {
            _batch.Add(entry);
        }

        if (_batch.Count == 0)
        {
            UpdateStatusBar();
            return;
        }

        _store.Add(_batch, pid => _resolver?.NameOf(pid));
        _rateCounter += _batch.Count;

        if (_writer is not null)
        {
            foreach (var entry in _batch)
            {
                if (!_settings.Export.FilteredOnly || _store.Filter.Accept(entry)) _writer.TryWrite(entry);
            }
        }

        if (!_paused) Log.NotifyItemsChanged();
        UpdateStatusBar();
    }

    private void OnPause(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        PauseBtn.Content = _paused ? "▶ 继续" : "⏸ 暂停";

        if (!_paused)
        {
            Log.NotifyItemsChanged();
        }
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        _store.Clear();
        Log.NotifyItemsChanged();
        SetState("已清空缓冲");
        UpdateStatusBar();
    }

    private void OnRateTick(object? sender, EventArgs e)
    {
        _rateValue = Interlocked.Exchange(ref _rateCounter, 0);
    }

    // ───────────────────────── 过滤 ─────────────────────────

    private void OnFilterTextChanged(object sender, TextChangedEventArgs e)
    {
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    private void OnFilterTick(object? sender, EventArgs e)
    {
        _filterTimer.Stop();
        ApplyFilter();
    }

    private void OnFilterOptionChanged(object sender, RoutedEventArgs e) => ApplyFilter();

    private void OnLevelChanged(object sender, RoutedEventArgs e) => ApplyFilter();

    private void OnAutoScrollChanged(object sender, RoutedEventArgs e)
    {
        Log.AutoScroll = AutoScrollCheck.IsChecked == true;
        _settings.AutoScroll = Log.AutoScroll;
        if (Log.AutoScroll) Log.ScrollToEnd();
    }

    private void ApplyFilter()
    {
        try
        {
            var expression = FilterParser.Parse(FilterBox.Text, RegexCheck.IsChecked == true, CaseCheck.IsChecked == true);
            _store.SetFilter(new FilterEngine(expression, CollectLevels()));
            _errorText = null;
        }
        catch (FilterParseException ex)
        {
            _errorText = $"过滤表达式错误（第 {ex.Position + 1} 列）：{ex.Message}";
            UpdateStatusBar();
            return;
        }

        Log.NotifyItemsChanged();
        UpdateStatusBar();
        ScheduleSettingsSave();
    }

    private LevelFilter CollectLevels()
    {
        var levels = LevelFilter.None;
        if (LvlV.IsChecked == true) levels |= LevelFilter.Verbose;
        if (LvlD.IsChecked == true) levels |= LevelFilter.Debug;
        if (LvlI.IsChecked == true) levels |= LevelFilter.Info;
        if (LvlW.IsChecked == true) levels |= LevelFilter.Warn;
        if (LvlE.IsChecked == true) levels |= LevelFilter.Error;
        if (LvlF.IsChecked == true) levels |= LevelFilter.Fatal;
        return levels;
    }

    private string LevelsToString()
    {
        var text = string.Empty;
        if (LvlV.IsChecked == true) text += "V";
        if (LvlD.IsChecked == true) text += "D";
        if (LvlI.IsChecked == true) text += "I";
        if (LvlW.IsChecked == true) text += "W";
        if (LvlE.IsChecked == true) text += "E";
        if (LvlF.IsChecked == true) text += "F";
        return text;
    }

    // ───────────────────────── 导出 / 录制 ─────────────────────────

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ExportDialog(
            _settings.Export.Directory ?? string.Empty,
            BuildDefaultFileName("txt"),
            _store.Visible.Count,
            _store.Raw.Count)
        {
            Owner = this,
        };

        if (dialog.ShowDialog() != true) return;

        var entries = (dialog.ExportVisibleOnly ? _store.Visible : _store.Raw).ToArray();
        var path = dialog.FilePath;
        if (string.IsNullOrWhiteSpace(path)) return;

        _settings.Export.Directory = Path.GetDirectoryName(path);
        SetState($"正在导出 {entries.Length:N0} 行…");

        try
        {
            var device = DeviceCombo.SelectedItem?.ToString();
            var filter = _store.Filter.Describe();
            var csv = dialog.AsCsv;
            var bom = dialog.WithBom;
            await Task.Run(() => SnapshotExporter.Write(path, entries, csv, device, filter, bom));
            SetState($"已导出 {entries.Length:N0} 行 → {path}");
        }
        catch (Exception ex)
        {
            SetState("导出失败：" + ex.Message);
            MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnRecord(object sender, RoutedEventArgs e)
    {
        if (_writer is not null)
        {
            await StopRecordingAsync();
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "实时录制到文件",
            FileName = BuildDefaultFileName("txt"),
            Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            InitialDirectory = Directory.Exists(_settings.Export.Directory) ? _settings.Export.Directory : string.Empty,
        };

        if (dialog.ShowDialog(this) != true) return;
        _settings.Export.Directory = Path.GetDirectoryName(dialog.FileName);

        var writer = new LogFileWriter(new ExportOptions
        {
            FilePath = dialog.FileName,
            Mode = ExportMode.Raw,
            Encoding = _settings.Export.Utf8Bom ? ExportEncoding.Utf8Bom : ExportEncoding.Utf8,
            RotateMegabytes = _settings.Export.RotateMegabytes,
            Header = BuildRecordHeader(),
            WriteHeader = true,
        });

        writer.Failed += message => Dispatcher.BeginInvoke(() =>
        {
            _errorText = "写盘失败：" + message;
            UpdateStatusBar();
        });

        writer.Start();

        // 先把当前缓冲区写进去，避免录制前的内容丢失
        foreach (var entry in _store.Visible) writer.TryWrite(entry);

        _writer = writer;
        RecordBtn.Content = "⏹ 停止录制";
        SetState($"录制中：{dialog.FileName}");
        UpdateStatusBar();
    }

    private async Task StopRecordingAsync()
    {
        var writer = _writer;
        _writer = null;
        if (writer is null) return;

        RecordBtn.Content = "⏺ 录制";
        var path = writer.CurrentPath;
        await writer.DisposeAsync();
        SetState($"录制已保存：{path}（{writer.Written:N0} 行）");
        UpdateStatusBar();
    }

    private string BuildRecordHeader()
    {
        var device = DeviceCombo.SelectedItem as DeviceInfo;
        return string.Join('\n',
            "ADB LogCat 实时录制",
            $"设备: {(device is null ? "-" : device.DisplayName)}",
            $"命令: adb -s {device?.Serial} exec-out logcat {_settings.LogcatArguments}",
            $"过滤: {_store.Filter.Describe()}",
            $"开始: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
    }

    private string BuildDefaultFileName(string extension)
    {
        var device = DeviceCombo.SelectedItem as DeviceInfo;
        var serial = device?.Serial ?? "device";
        return $"logcat_{serial}_{DateTime.Now:yyyyMMdd_HHmmss}.{extension}";
    }

    // ───────────────────────── 设置 ─────────────────────────

    private async void OnSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsDialog(_settings) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        dialog.ApplyTo(_settings);
        _settingsStore.Save(_settings);

        var palette = Log.Palette;
        palette.FontFamily = new FontFamily($"{_settings.FontFamily}, Consolas, Courier New");
        palette.FontSize = Math.Clamp(_settings.FontSize, 9, 22);
        Log.ApplyPalette(palette);

        _pumpTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.UiRefreshMs, 16, 500));
        _store.Resize(_settings.MaxLines);
        Log.NotifyItemsChanged();

        InitAdb();
        await RefreshDevicesAsync();
        UpdateStatusBar();
    }

    private DispatcherTimer? _saveTimer;

    private void ScheduleSettingsSave()
    {
        _saveTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _saveTimer.Tick -= OnSaveTimerTick;
        _saveTimer.Tick += OnSaveTimerTick;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void OnSaveTimerTick(object? sender, EventArgs e)
    {
        _saveTimer?.Stop();
        PersistSettings();
    }

    private void PersistSettings()
    {
        _settings.FilterExpression = FilterBox.Text;
        _settings.Levels = LevelsToString();
        _settings.UseRegex = RegexCheck.IsChecked == true;
        _settings.CaseSensitive = CaseCheck.IsChecked == true;
        _settings.Export.FilteredOnly = _settings.Export.FilteredOnly;
        _settings.Window.Width = ActualWidth;
        _settings.Window.Height = ActualHeight;
        _settings.Window.Left = Left;
        _settings.Window.Top = Top;
        _settings.Window.Maximized = WindowState == WindowState.Maximized;
        _settingsStore.Save(_settings);
    }

    private void RestoreWindowState()
    {
        var window = _settings.Window;
        Width = Math.Max(900, window.Width);
        Height = Math.Max(600, window.Height);

        if (window.Left is { } left && window.Top is { } top)
        {
            var virtualLeft = SystemParameters.VirtualScreenLeft;
            var virtualTop = SystemParameters.VirtualScreenTop;
            var virtualWidth = SystemParameters.VirtualScreenWidth;
            var virtualHeight = SystemParameters.VirtualScreenHeight;

            Left = Math.Clamp(left, virtualLeft, virtualLeft + virtualWidth - 200);
            Top = Math.Clamp(top, virtualTop, virtualTop + virtualHeight - 150);
            WindowStartupLocation = WindowStartupLocation.Manual;
        }

        if (window.Maximized) WindowState = WindowState.Maximized;
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        PersistSettings();

        if (_writer is not null)
        {
            try { _writer.StopAsync().Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        }

        if (_runner is not null)
        {
            try { _runner.StopAsync().Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { }
        }
    }

    // ───────────────────────── 状态栏 / 快捷键 ─────────────────────────

    private void UpdateStatusBar()
    {
        StatLines.Text = $"行数 {_store.Received:N0}";
        StatBuffer.Text = $"缓冲 {_store.Raw.Count:N0} / {_store.MaxLines:N0}";
        StatRate.Text = $"{_rateValue:N0} 行/秒";
        StatHit.Text = $"命中 {_store.Matched:N0} / {_store.Received:N0}";

        var dropped = _runner?.DroppedEntries ?? 0;
        StatDropped.Text = dropped > 0 ? $"已丢弃 {dropped:N0}" : string.Empty;

        StatState.Text = _errorText ?? _stateText;
        StatState.Foreground = (Brush)FindResource(_errorText is null ? "MutedBrush" : "DangerBrush");

        StatRecord.Text = _writer is null
            ? string.Empty
            : $"● 录制 {_writer.Written:N0} 行";
    }

    private void SetState(string text)
    {
        _stateText = text;
        UpdateStatusBar();
    }

    private void UpdateSelection()
    {
        var entry = Log.SelectedEntry;
        if (entry is not null && !_paused) _stateText = $"已选中第 {entry.Seq:N0} 行";
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var inTextBox = Keyboard.FocusedElement is TextBox;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        if (ctrl && e.Key == Key.F)
        {
            FilterBox.Focus();
            FilterBox.SelectAll();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.L)
        {
            OnClear(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.C && !inTextBox)
        {
            var entry = Log.SelectedEntry;
            if (entry is not null)
            {
                try { Clipboard.SetText(entry.Raw); } catch (Exception) { }
                e.Handled = true;
            }

            return;
        }

        if (e.Key == Key.F5)
        {
            _ = RefreshDevicesAsync();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Space && !inTextBox)
        {
            if (PauseBtn.IsEnabled) OnPause(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }
}
