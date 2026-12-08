namespace AdbLogCat.Core.Model;

/// <summary>adb devices 中的一台设备。</summary>
public sealed record DeviceInfo
{
    public required string Serial { get; init; }

    /// <summary>device / unauthorized / offline / recovery / unknown ...</summary>
    public required string State { get; init; }

    public string? Model { get; init; }

    public string? Product { get; init; }

    public string? Device { get; init; }

    public bool IsOnline => string.Equals(State, "device", StringComparison.OrdinalIgnoreCase);

    public bool IsUnauthorized => string.Equals(State, "unauthorized", StringComparison.OrdinalIgnoreCase);

    public bool IsOffline => string.Equals(State, "offline", StringComparison.OrdinalIgnoreCase);

    /// <summary>界面上显示的一行标题。</summary>
    public string DisplayName
    {
        get
        {
            var name = Model ?? Device ?? Serial;
            return $"{name} ({Serial})";
        }
    }

    /// <summary>界面上显示的副标题。</summary>
    public string Detail => State switch
    {
        "device" => "已连接",
        "unauthorized" => "未授权 · 请在设备上允许 USB 调试",
        "offline" => "离线 · 请重新插拔数据线",
        "recovery" => "Recovery 模式",
        _ => State,
    };

    public override string ToString() => DisplayName;
}
