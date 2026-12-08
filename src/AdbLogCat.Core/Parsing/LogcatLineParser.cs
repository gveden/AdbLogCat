using System.Globalization;
using System.Text.RegularExpressions;
using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Parsing;

/// <summary>
/// 把 logcat <c>-v threadtime</c> 的每一行解析成 <see cref="LogEntry"/>。
/// 有状态（记录上一条），因此每个日志流使用独立实例，且只在读取线程上调用。
/// </summary>
public sealed class LogcatLineParser
{
    /// <summary>单条消息的最大保留长度，超出部分截断并加标记，避免超长行撑爆内存。</summary>
    public const int MaxMessageLength = 32 * 1024;

    // 12-08 11:54:04.123  12841 12902 I ActivityManager: Start proc ...
    // 2026-12-08 11:54:04.123 ...  (-v year)
    private static readonly Regex ThreadTimePattern = new(
        @"^(?:(?<year>\d{4})-)?(?<month>\d{2})-(?<day>\d{2})\s+(?<hour>\d{2}):(?<minute>\d{2}):(?<second>\d{2})\.(?<ms>\d{3})\s+(?<pid>\d+)\s+(?<tid>\d+)\s+(?<level>[VDIWEFA])\s+(?<tag>[^:]*?)\s*:\s?(?<msg>[\s\S]*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly int? _yearOverride;
    private long _seq;
    private LogEntry? _last;

    public LogcatLineParser(int? yearOverride = null) => _yearOverride = yearOverride;

    public long LastSeq => _seq;

    /// <summary>解析一行；返回 null 表示这行不是日志（空行、缓冲区分隔行）。</summary>
    public LogEntry? Parse(string? line)
    {
        if (line is null) return null;
        if (line.Length == 0) return null;
        if (line[0] == '-' && line.StartsWith("---------", StringComparison.Ordinal))
        {
            // "--------- beginning of main" / "switch to crash"：缓冲区切换，切断续行关联
            _last = null;
            return null;
        }

        var match = ThreadTimePattern.Match(line);
        if (match.Success)
        {
            var timestamp = BuildTimestamp(match);
            var message = match.Groups["msg"].Value;
            var entry = new LogEntry
            {
                Seq = ++_seq,
                Timestamp = timestamp,
                TimeText = timestamp.ToString("MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                Level = LogLevelExtensions.FromChar(match.Groups["level"].Value[0]),
                Pid = int.Parse(match.Groups["pid"].Value, CultureInfo.InvariantCulture),
                Tid = int.Parse(match.Groups["tid"].Value, CultureInfo.InvariantCulture),
                Tag = match.Groups["tag"].Value.Trim(),
                Message = Truncate(message),
                Raw = line,
            };
            _last = entry;
            return entry;
        }

        // 崩溃堆栈续行：只有上一条是高等级日志时才归并，否则按原样兜底
        if (_last is not null && _last.Level >= LogLevel.Warn && LooksLikeContinuation(line))
        {
            var continuation = new LogEntry
            {
                Seq = ++_seq,
                Timestamp = _last.Timestamp,
                TimeText = string.Empty,
                Level = _last.Level,
                Pid = _last.Pid,
                Tid = _last.Tid,
                Tag = _last.Tag,
                Message = Truncate(line.TrimEnd()),
                Raw = line,
                IsContinuation = true,
                Process = _last.Process,
            };
            return continuation;
        }

        // 无法识别的行：不丢数据，按 Raw 行显示
        return new LogEntry
        {
            Seq = ++_seq,
            Timestamp = DateTime.Now,
            TimeText = DateTime.Now.ToString("MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            Level = _last?.Level ?? LogLevel.Info,
            Pid = _last?.Pid ?? 0,
            Tid = _last?.Tid ?? 0,
            Tag = string.Empty,
            Message = Truncate(line.TrimEnd()),
            Raw = line,
        };
    }

    private DateTime BuildTimestamp(Match match)
    {
        try
        {
            var year = _yearOverride
                ?? (match.Groups["year"].Success
                    ? int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture)
                    : DateTime.Now.Year);

            var value = new DateTime(
                year,
                int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["second"].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups["ms"].Value, CultureInfo.InvariantCulture),
                DateTimeKind.Local);

            // 设备不输出年份时，跨年边界用「比当前时间超前 1 天以上即去年」修正
            if (_yearOverride is null && !match.Groups["year"].Success && value > DateTime.Now.AddDays(1))
            {
                value = value.AddYears(-1);
            }

            return value;
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTime.Now;
        }
    }

    private static bool LooksLikeContinuation(string line)
    {
        var first = line.Length > 0 ? line[0] : ' ';
        if (char.IsWhiteSpace(first)) return true;

        return line.StartsWith("at ", StringComparison.Ordinal)
               || line.StartsWith("Caused by:", StringComparison.Ordinal)
               || line.StartsWith("Suppressed:", StringComparison.Ordinal)
               || line.StartsWith("...", StringComparison.Ordinal)
               || line.StartsWith("java.", StringComparison.Ordinal)
               || line.StartsWith("android.", StringComparison.Ordinal)
               || line.StartsWith("kotlin.", StringComparison.Ordinal);
    }

    private static string Truncate(string message)
    {
        if (message.Length <= MaxMessageLength) return message;
        return string.Concat(message.AsSpan(0, MaxMessageLength), " …[已截断]");
    }
}
