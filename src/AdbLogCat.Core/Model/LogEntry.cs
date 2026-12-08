namespace AdbLogCat.Core.Model;

/// <summary>一条日志（或崩溃堆栈的续行）。创建后除 <see cref="Process"/> 外不可变。</summary>
public sealed class LogEntry
{
    /// <summary>全局自增序号，从 1 开始；用于排序、渲染缓存与跳转。</summary>
    public long Seq { get; init; }

    /// <summary>设备本地时间（无年份的由解析器按主机时钟补年）。</summary>
    public DateTime Timestamp { get; init; }

    /// <summary>预格式化的时间文本 <c>MM-dd HH:mm:ss.fff</c>，避免每帧重复格式化。</summary>
    public string TimeText { get; init; } = string.Empty;

    public LogLevel Level { get; init; }

    public int Pid { get; init; }

    public int Tid { get; init; }

    public string Tag { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    /// <summary>原始行，导出与复制用。</summary>
    public string Raw { get; init; } = string.Empty;

    /// <summary>是否为上一条高等级日志的堆栈续行。</summary>
    public bool IsContinuation { get; init; }

    /// <summary>由 PID 解析器补全的进程名；解析不到时为 null。</summary>
    public string? Process { get; set; }

    public override string ToString() =>
        IsContinuation ? Message : $"{TimeText} {Level.ToChar()} {Pid} {Tid} {Tag}: {Message}";
}
