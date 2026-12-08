using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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
    private readonly ObservableCollection<DeviceInfo> _devices = new();
    private readonly ObservableCollection<ProcessInfo> _processes = new();
    private readonly List<DeviceSession> _sessions = new();
    private readonly List<LogEntry> _batch = new(8192);

    private readonly DispatcherTimer _pumpTimer = new();
    private readonly DispatcherTimer _deviceTimer = new();
    private readonly DispatcherTimer _pidTimer = new();
    private readonly DispatcherTimer _filterTimer = new();
    private readonly DispatcherTimer _rateTimer = new();
    private readonly DispatcherTimer _flashTimer = new();

    private AdbClient? _adb;
    private FilterEngine _filter = FilterEngine.Empty;
    private bool _refreshingDevices;
    private string _stateText = "就绪";
    private string? _errorText;
    private DispatcherTimer? _saveTimer;
    private IReadOnlyList<ProcessInfo> _lastSnapshot = Array.Empty<ProcessInfo>();

    public MainWindow()
    {
        _settings = _settingsStore.Load();

        InitializeComponent();

        ThemeManager.Apply(_settings.Theme, _settings.FontFamily, _settings.FontSize);

        SetupTimers();
        SetupUi();
        RestoreWindowState();

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private DeviceSession? Active =>
        SessionTabs.SelectedItem is TabItem { Tag: DeviceSession session } ? session : null;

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

        _flashTimer.Interval = TimeSpan.FromSeconds(2.5);
        _flashTimer.Tick += (_, _) =>
        {
            _flashTimer.Stop();
            StatFlash.Text = string.Empty;
        };
    }

    /// <summary>状态栏短暂提示（复制成功等），2.5 秒后自动消失。</summary>
    private void Flash(string message)
    {
        StatFlash.Text = message;
        _flashTimer.Stop();
        _flashTimer.Start();
    }

    private void SetupUi()
    {
        DeviceCombo.ItemsSource = _devices;
        DeviceList.ItemsSource = _devices;
        ProcessList.ItemsSource = _processes;

        FilterBox.Text = _settings.FilterExpression;
        RegexCheck.IsChecked = _settings.UseRegex;
        CaseCheck.IsChecked = _settings.CaseSensitive;
        AutoScrollCheck.IsChecked = _settings.AutoScroll;
        ApplyLevelsFromSettings();

        BuildPresets();
        UpdateButtons();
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
        _pumpTimer.Start();
        _pidTimer.Start();
        UpdateStatusBar();
    }

    private void InitAdb()
    {
        var path = AdbLocator.Locate(_settings.AdbPath);
        if (path is null)
        {
            _stateText = "未找到 adb.exe，请在「设置」或「无线」里指定路径";
            StatAdb.Text = "adb 未找到";
            return;
        }

        _settings.AdbPath = path;
        _adb = new AdbClient(path);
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
            if (line is null) return;

            const string marker = "Android Debug Bridge version";
            var index = line.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            var version = index >= 0 ? line[(index + marker.Length)..].Trim() : line.Trim();
            Dispatcher.Invoke(() => StatAdb.Text = $"adb {version}");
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

            // 会话里的设备信息同步刷新（在线状态可能变化）
            foreach (var session in _sessions)
            {
                var updated = _devices.FirstOrDefault(d => d.Serial == session.Serial);
                if (updated is not null) session.Device = updated;
            }

            if (_devices.Count == 0) SetState("未检测到设备");
            else if (pick is { IsOnline: false }) SetState(pick.Detail);
            else if (_sessions.All(s => !s.IsRunning)) SetState("就绪");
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

        // 选中的设备已经有标签页 → 切过去，按钮状态与看到的标签保持一致
        var existing = FindSession(device.Serial);
        if (existing is not null && !ReferenceEquals(existing, Active))
        {
            SelectSession(existing);
        }

        if (device.IsOnline) await RefreshProcessesAsync();
        else _processes.Clear();

        UpdateButtons();
    }

    private void OnDeviceListChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingDevices) return;
        if (DeviceList.SelectedItem is DeviceInfo device && !ReferenceEquals(DeviceCombo.SelectedItem, device))
        {
            DeviceCombo.SelectedItem = device;
        }
    }

    private void OnDeviceDoubleClick(object sender, MouseButtonEventArgs e) => StartSelectedDevice();

    private async Task RefreshProcessesAsync()
    {
        var session = Active;
        if (session is null)
        {
            _processes.Clear();
            return;
        }

        await session.RefreshProcessesAsync();
        UpdateProcessList(session);
    }

    private async void OnPidTick(object? sender, EventArgs e)
    {
        foreach (var session in _sessions.Where(s => s.IsRunning).ToArray())
        {
            await session.RefreshProcessesAsync();
        }

        if (Active is { } active) UpdateProcessList(active);
    }

    private void UpdateProcessList(DeviceSession session)
    {
        var snapshot = session.Resolver.Snapshot;
        var keyword = ProcessSearch.Text.Trim();

        IEnumerable<ProcessInfo> query = snapshot;
        if (keyword.Length > 0)
        {
            query = query.Where(p => p.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }

        var next = query.Take(500).ToList();
        if (next.SequenceEqual(_processes) && ReferenceEquals(snapshot, _lastSnapshot)) return;

        _lastSnapshot = snapshot;
        _processes.Clear();
        foreach (var process in next) _processes.Add(process);
    }

    private void OnProcessSearchChanged(object sender, TextChangedEventArgs e)
    {
        ProcessSearchHint.Visibility = string.IsNullOrEmpty(ProcessSearch.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (Active is { } session) UpdateProcessList(session);
    }

    private void OnProcessSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ProcessList.SelectedItem is not ProcessInfo process) return;

        FilterBox.Text = $"pkg:{process.BasePackage}";
        ApplyFilter();
    }

    // ───────────────────────── 会话 ─────────────────────────

    private DeviceSession? FindSession(string serial) =>
        _sessions.FirstOrDefault(s => string.Equals(s.Serial, serial, StringComparison.OrdinalIgnoreCase));

    private DeviceSession CreateSession(DeviceInfo device)
    {
        var adb = _adb ?? throw new InvalidOperationException("adb 未就绪");
        var palette = ThemeManager.CreatePalette(_settings.FontFamily, _settings.FontSize);
        var session = new DeviceSession(device, adb, _settings, palette);

        session.StateChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            UpdateButtons();
            UpdateStatusBar();
        });

        session.CloseRequested += async (_, _) => await CloseSessionAsync(session);

        _sessions.Add(session);
        session.Tab.IsSelected = true;
        SessionTabs.Items.Add(session.Tab);
        SessionTabs.Visibility = Visibility.Visible;
        EmptyState.Visibility = Visibility.Collapsed;

        session.ApplyFilter(_filter);
        UpdateButtons();
        UpdateStatusBar();
        return session;
    }

    private void SelectSession(DeviceSession session)
    {
        session.Tab.IsSelected = true;
        SessionTabs.SelectedItem = session.Tab;
    }

    private void StartSelectedDevice()
    {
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

        var session = FindSession(device.Serial);
        if (session is null)
        {
            session = CreateSession(device);
            SetState($"已打开 {device.DisplayName}");
        }

        session.Paused = false;
        session.Start();
        SelectSession(session);
        _settings.LastDevice = device.Serial;
        UpdateButtons();
        UpdateStatusBar();
        _ = RefreshProcessesAsync();
    }

    private async Task CloseSessionAsync(DeviceSession session)
    {
        _sessions.Remove(session);
        SessionTabs.Items.Remove(session.Tab);
        await session.DisposeAsync();

        if (_sessions.Count == 0)
        {
            SessionTabs.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Visible;
            _processes.Clear();
            SetState("就绪");
        }

        UpdateButtons();
        UpdateStatusBar();
    }

    private void OnStartStop(object sender, RoutedEventArgs e)
    {
        var device = DeviceCombo.SelectedItem as DeviceInfo;
        var session = device is null ? Active : FindSession(device.Serial);

        if (session is { IsRunning: true })
        {
            _ = StopSessionAsync(session);
            return;
        }

        StartSelectedDevice();
    }

    private async Task StopSessionAsync(DeviceSession session)
    {
        await session.StopAsync();
        UpdateButtons();
        UpdateStatusBar();
    }

    private void OnSessionTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Active is { FilterDirty: true } session)
        {
            session.ApplyFilter(_filter);
        }

        if (Active is { } active) UpdateProcessList(active);
        UpdateButtons();
        UpdateStatusBar();
        UpdateSelectionState();
    }

    private void OnPumpTick(object? sender, EventArgs e)
    {
        var limit = Math.Max(1, _settings.MaxLinesPerTick);
        foreach (var session in _sessions)
        {
            session.Pump(_batch, limit);
        }

        UpdateStatusBar();
    }

    private void OnRateTick(object? sender, EventArgs e)
    {
        foreach (var session in _sessions)
        {
            session.RateValue = Interlocked.Exchange(ref session.RateCounter, 0);
        }
    }

    private void OnPause(object sender, RoutedEventArgs e)
    {
        var session = Active;
        if (session is null) return;

        session.Paused = !session.Paused;
        if (!session.Paused) session.View.NotifyItemsChanged();
        UpdateButtons();
        UpdateStatusBar();
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        var session = Active;
        if (session is null) return;

        session.Store.Clear();
        session.View.NotifyItemsChanged();
        SetState("已清空缓冲");
        UpdateStatusBar();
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
        var enabled = AutoScrollCheck.IsChecked == true;
        _settings.AutoScroll = enabled;
        foreach (var session in _sessions)
        {
            session.View.AutoScroll = enabled;
            if (enabled) session.View.ScrollToEnd();
        }
    }

    private void ApplyFilter()
    {
        try
        {
            var expression = FilterParser.Parse(FilterBox.Text, RegexCheck.IsChecked == true, CaseCheck.IsChecked == true);
            _filter = new FilterEngine(expression, CollectLevels());
            _errorText = null;
        }
        catch (FilterParseException ex)
        {
            _errorText = $"过滤表达式错误（第 {ex.Position + 1} 列）：{ex.Message}";
            UpdateStatusBar();
            return;
        }

        // 当前标签立即重建，其余标签切过去时再重建，避免多设备时卡顿
        foreach (var session in _sessions)
        {
            if (ReferenceEquals(session, Active))
            {
                session.ApplyFilter(_filter);
            }
            else
            {
                session.Store.SetFilter(_filter, rebuild: false);
                session.FilterDirty = true;
            }
        }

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
        var session = Active;
        if (session is null)
        {
            MessageBox.Show(this, "请先打开一台设备的日志。", "导出", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new ExportDialog(
            _settings.Export.Directory ?? string.Empty,
            BuildDefaultFileName(session.Serial, "txt"),
            session.Store.Visible.Count,
            session.Store.Raw.Count)
        {
            Owner = this,
        };

        if (dialog.ShowDialog() != true) return;

        var entries = (dialog.ExportVisibleOnly ? session.Store.Visible : session.Store.Raw).ToArray();
        var path = dialog.FilePath;
        if (string.IsNullOrWhiteSpace(path)) return;

        _settings.Export.Directory = Path.GetDirectoryName(path);
        SetState($"正在导出 {entries.Length:N0} 行…");

        try
        {
            var device = session.Device.DisplayName;
            var filter = session.Store.Filter.Describe();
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
        var session = Active;
        if (session is null)
        {
            MessageBox.Show(this, "请先打开一台设备的日志。", "录制", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (session.Writer is not null)
        {
            var saved = await session.StopRecordingAsync();
            SetState(saved is null ? "录制已停止" : $"录制已保存：{saved}");
            UpdateButtons();
            UpdateStatusBar();
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = $"实时录制：{session.Device.DisplayName}",
            FileName = BuildDefaultFileName(session.Serial, "txt"),
            Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            InitialDirectory = Directory.Exists(_settings.Export.Directory) ? _settings.Export.Directory : string.Empty,
        };

        if (dialog.ShowDialog(this) != true) return;
        _settings.Export.Directory = Path.GetDirectoryName(dialog.FileName);

        var options = new ExportOptions
        {
            FilePath = dialog.FileName,
            Mode = ExportMode.Raw,
            Encoding = _settings.Export.Utf8Bom ? ExportEncoding.Utf8Bom : ExportEncoding.Utf8,
            RotateMegabytes = _settings.Export.RotateMegabytes,
            Header = BuildRecordHeader(session),
            WriteHeader = true,
        };

        if (!session.StartRecording(options, out var error))
        {
            MessageBox.Show(this, error ?? "无法开始录制", "录制", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        SetState($"录制中：{dialog.FileName}");
        UpdateButtons();
        UpdateStatusBar();
    }

    private string BuildRecordHeader(DeviceSession session) => string.Join('\n',
        "ADB LogCat 实时录制",
        $"设备: {session.Device.DisplayName}",
        $"命令: adb -s {session.Serial} exec-out logcat {_settings.LogcatArguments}",
        $"过滤: {session.Store.Filter.Describe()}",
        $"开始: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

    private string BuildDefaultFileName(string serial, string extension)
        => $"logcat_{serial}_{DateTime.Now:yyyyMMdd_HHmmss}.{extension}";

    // ───────────────────────── 无线 ─────────────────────────

    private async void OnWireless(object sender, RoutedEventArgs e)
    {
        if (_adb is null)
        {
            MessageBox.Show(this, "未找到 adb.exe，请先在设置里指定路径。", "无线连接",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dialog = new WirelessDialog(_adb) { Owner = this };
        dialog.ShowDialog();

        if (dialog.NeedsRefresh)
        {
            await RefreshDevicesAsync();
        }
    }

    // ───────────────────────── 主题 / 设置 ─────────────────────────

    private void OnToggleTheme(object sender, RoutedEventArgs e)
    {
        _settings.Theme = ThemeManager.IsDark ? "light" : "dark";
        ApplyTheme();
        _settingsStore.Save(_settings);
    }

    private void ApplyTheme()
    {
        ThemeManager.Apply(_settings.Theme, _settings.FontFamily, _settings.FontSize);
        var palette = ThemeManager.CreatePalette(_settings.FontFamily, _settings.FontSize);
        foreach (var session in _sessions) session.ApplyPalette(palette);
        ThemeBtn.ToolTip = ThemeManager.IsDark ? "切换到浅色主题" : "切换到深色主题";
    }

    private async void OnSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsDialog(_settings) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        dialog.ApplyTo(_settings);
        _settingsStore.Save(_settings);

        foreach (var session in _sessions)
        {
            session.Store.Resize(_settings.MaxLines);
            session.View.NotifyItemsChanged();
        }

        _pumpTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.UiRefreshMs, 16, 500));
        ApplyTheme();
        InitAdb();
        await RefreshDevicesAsync();
        UpdateStatusBar();
    }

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

        foreach (var session in _sessions.ToArray())
        {
            try { session.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2)); }
            catch (Exception) { }
        }
    }

    // ───────────────────────── 状态栏 / 快捷键 ─────────────────────────

    private void UpdateButtons()
    {
        var session = Active;
        var running = session?.IsRunning == true;

        StartBtn.Content = running ? "⏹ 停止" : "▶ 开始";
        PauseBtn.IsEnabled = session is not null;
        PauseBtn.Content = session?.Paused == true ? "▶ 继续" : "⏸ 暂停";
        ClearBtn.IsEnabled = session is not null;
        RecordBtn.IsEnabled = session is not null;
        RecordBtn.Content = session?.Writer is not null ? "⏹ 停止录制" : "⏺ 录制";
        ExportBtn.IsEnabled = session is not null;
    }

    private void UpdateStatusBar()
    {
        var session = Active;

        StatSessions.Text = $"设备 {_sessions.Count}";
        StatState.Text = _errorText ?? (session?.StateMessage ?? _stateText);
        StatState.Foreground = (Brush)FindResource(_errorText is null ? "MutedBrush" : "DangerBrush");

        if (session is null)
        {
            StatLines.Text = "行数 0";
            StatBuffer.Text = "缓冲 0";
            StatRate.Text = "0 行/秒";
            StatHit.Text = "命中 0 / 0";
            StatDropped.Text = string.Empty;
            StatRecord.Text = string.Empty;
            return;
        }

        StatLines.Text = $"行数 {session.Store.Received:N0}";
        StatBuffer.Text = $"缓冲 {session.Store.Raw.Count:N0} / {session.Store.MaxLines:N0}";
        StatRate.Text = $"{session.RateValue:N0} 行/秒";
        StatHit.Text = $"命中 {session.Store.Matched:N0} / {session.Store.Received:N0}";

        var dropped = session.Dropped;
        StatDropped.Text = dropped > 0 ? $"已丢弃 {dropped:N0}" : string.Empty;
        StatRecord.Text = session.Writer is null ? string.Empty : $"● 录制 {session.Writer.Written:N0} 行";
    }

    private void UpdateSelectionState()
    {
        var text = Active?.SelectionText;
        if (!string.IsNullOrEmpty(text)) _stateText = text;
    }

    /// <summary>Ctrl+C：有文字选区就复制选区，否则复制当前行原文。</summary>
    private void CopyActiveSelection()
    {
        var view = Active?.View;
        if (view is null) return;

        var hasSelection = view.HasTextSelection;
        var text = view.BuildCopyPayload();
        if (string.IsNullOrEmpty(text))
        {
            Flash("没有可复制的内容");
            return;
        }

        try
        {
            Clipboard.SetText(text);
            var lines = text.Count(c => c == '\n') + 1;
            Flash(hasSelection ? $"已复制选区：{lines} 行 / {text.Length:N0} 字符" : $"已复制整行：{text.Length:N0} 字符");
        }
        catch (Exception ex)
        {
            Flash("复制失败：" + ex.Message);
        }
    }

    private void SetState(string text)
    {
        _stateText = text;
        UpdateStatusBar();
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
            CopyActiveSelection();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.W)
        {
            if (Active is { } session) _ = CloseSessionAsync(session);
            e.Handled = true;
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
