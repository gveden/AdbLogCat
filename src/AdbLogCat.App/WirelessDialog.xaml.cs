using System.Text.RegularExpressions;
using System.Windows;
using AdbLogCat.Core.Adb;

namespace AdbLogCat.App;

/// <summary>无线调试：adb pair / connect / disconnect，以及让 USB 设备切换到 TCP/IP 模式。</summary>
public partial class WirelessDialog : Window
{
    private static readonly Regex IpRoutePattern = new(@"src\s+(?<ip>\d{1,3}(?:\.\d{1,3}){3})", RegexOptions.Compiled);

    private readonly AdbClient _adb;

    public WirelessDialog(AdbClient adb, string? usbSerial = null)
    {
        _adb = adb;
        InitializeComponent();

        if (!string.IsNullOrWhiteSpace(usbSerial))
        {
            Append($"当前设备：{usbSerial}（可点「USB 设备开启 TCP/IP」）");
        }
    }

    /// <summary>配对/连接成功后主窗口需要刷新设备列表。</summary>
    public bool NeedsRefresh { get; private set; }

    private string Host => HostBox.Text.Trim();

    private string Port => string.IsNullOrWhiteSpace(PortBox.Text) ? "5555" : PortBox.Text.Trim();

    private void Append(string text)
    {
        OutputBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
        OutputBox.ScrollToEnd();
    }

    private async void OnPair(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Host) || string.IsNullOrWhiteSpace(PairPortBox.Text) || string.IsNullOrWhiteSpace(CodeBox.Text))
        {
            MessageBox.Show(this, "请填写主机、配对端口和配对码（手机「使用配对码配对设备」弹窗里）。",
                "无线调试", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var endpoint = $"{Host}:{PairPortBox.Text.Trim()}";
        Append($"adb pair {endpoint} …");
        var result = await _adb.RunAsync(
            new[] { "pair", endpoint, CodeBox.Text.Trim() },
            TimeSpan.FromSeconds(25));

        Append(Describe(result));

        if (result.Success && result.StandardOutput.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase))
        {
            NeedsRefresh = true;
            Append($"配对成功，开始连接 {Host}:{Port} …");
            await ConnectAsync();
        }
    }

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            MessageBox.Show(this, "请填写主机 / IP。", "无线调试", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        var endpoint = $"{Host}:{Port}";
        Append($"adb connect {endpoint} …");
        var result = await _adb.RunAsync(new[] { "connect", endpoint }, TimeSpan.FromSeconds(15));
        Append(Describe(result));

        if (result.StandardOutput.Contains("connected to", StringComparison.OrdinalIgnoreCase)
            || result.StandardOutput.Contains("already connected", StringComparison.OrdinalIgnoreCase))
        {
            NeedsRefresh = true;
            Append("已连接，回到主界面点「刷新」即可选择该设备。");
        }
    }

    private async void OnDisconnect(object sender, RoutedEventArgs e)
    {
        var endpoint = $"{Host}:{Port}";
        Append($"adb disconnect {endpoint} …");
        var result = await _adb.RunAsync(new[] { "disconnect", endpoint }, TimeSpan.FromSeconds(15));
        Append(Describe(result));
        NeedsRefresh = true;
    }

    private async void OnEnableTcpip(object sender, RoutedEventArgs e)
    {
        Append("读取已连接设备 …");
        var devices = await _adb.GetDevicesAsync();
        var usb = devices.FirstOrDefault(d => d.IsOnline && !d.Serial.Contains(':'));
        if (usb is null)
        {
            Append("没有找到通过 USB 连接的设备。请先插线，或直接用「配对并连接」。");
            return;
        }

        Append($"adb -s {usb.Serial} tcpip 5555 …");
        var result = await _adb.RunAsync(new[] { "-s", usb.Serial, "tcpip", "5555" }, TimeSpan.FromSeconds(15));
        Append(Describe(result));

        var ip = await TryGetDeviceIpAsync(usb.Serial);
        if (ip is not null)
        {
            HostBox.Text = ip;
            PortBox.Text = "5555";
            Append($"设备 IP：{ip}。拔掉数据线后点「仅连接」（Android 10 及以下需要先 root 或用无线调试配对）。");
        }
        else
        {
            Append("已切换到 TCP/IP 模式，但没解析到 IP。请在手机「关于手机 → 状态」里查看 IP 后填入。");
        }
    }

    private async Task<string?> TryGetDeviceIpAsync(string serial)
    {
        var result = await _adb.RunAsync(new[] { "-s", serial, "shell", "ip", "route" }, TimeSpan.FromSeconds(10));
        if (!result.Success) return null;

        foreach (var line in result.StandardOutput.Split('\n'))
        {
            if (!line.Contains("wlan", StringComparison.OrdinalIgnoreCase)) continue;
            var match = IpRoutePattern.Match(line);
            if (match.Success) return match.Groups["ip"].Value;
        }

        return null;
    }

    private static string Describe(AdbResult result)
    {
        var text = string.Join('\n',
            new[] { result.StandardOutput, result.StandardError }
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim()));

        return string.IsNullOrWhiteSpace(text) ? $"（无输出，退出码 {result.ExitCode}）" : text;
    }

    private void OnDetectUsbIp(object sender, RoutedEventArgs e) => OnEnableTcpip(sender, e);

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
