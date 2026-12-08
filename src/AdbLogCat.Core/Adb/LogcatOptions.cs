namespace AdbLogCat.Core.Adb;

/// <summary>一次 logcat 采集的参数。</summary>
public sealed class LogcatOptions
{
    public const string DefaultArguments = "-v threadtime -T 200 -b main,system,crash";

    public required string Serial { get; init; }

    /// <summary>传给 <c>adb exec-out logcat</c> 的参数。</summary>
    public string Arguments { get; init; } = DefaultArguments;

    /// <summary>强制年份；null 表示使用设备行里的年份或主机当前年份。</summary>
    public int? YearOverride { get; init; }

    /// <summary>采集线程到 UI 的队列容量，满了就丢最旧并计数。</summary>
    public int ChannelCapacity { get; init; } = 50_000;

    /// <summary>断线重连的最大退避秒数。</summary>
    public int MaxRetryDelaySeconds { get; init; } = 30;
}

public enum LogcatState
{
    Stopped,
    Starting,
    Streaming,
    Retrying,
    Failed,
}

public sealed record LogcatStateChangedEventArgs(LogcatState State, int Attempt, string? Message);
