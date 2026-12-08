namespace AdbLogCat.Core.Model;

/// <summary>日志等级，数值越大越严重。</summary>
public enum LogLevel
{
    Verbose = 0,
    Debug = 1,
    Info = 2,
    Warn = 3,
    Error = 4,
    Fatal = 5,
}

public static class LogLevelExtensions
{
    /// <summary>把 logcat 的单字母等级转换为枚举（A=Assert 归入 Fatal）。</summary>
    public static LogLevel FromChar(char c) => char.ToUpperInvariant(c) switch
    {
        'V' => LogLevel.Verbose,
        'D' => LogLevel.Debug,
        'I' => LogLevel.Info,
        'W' => LogLevel.Warn,
        'E' => LogLevel.Error,
        'F' => LogLevel.Fatal,
        'A' => LogLevel.Fatal,
        _ => LogLevel.Verbose,
    };

    public static char ToChar(this LogLevel level) => level switch
    {
        LogLevel.Verbose => 'V',
        LogLevel.Debug => 'D',
        LogLevel.Info => 'I',
        LogLevel.Warn => 'W',
        LogLevel.Error => 'E',
        _ => 'F',
    };

    public static string ToName(this LogLevel level) => level switch
    {
        LogLevel.Verbose => "Verbose",
        LogLevel.Debug => "Debug",
        LogLevel.Info => "Info",
        LogLevel.Warn => "Warn",
        LogLevel.Error => "Error",
        _ => "Fatal",
    };

    /// <summary>解析等级名，接受 V/D/I/W/E/F/A 与常见全称。</summary>
    public static bool TryParse(string text, out LogLevel level)
    {
        level = LogLevel.Verbose;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var t = text.Trim();
        if (t.Length == 1) { level = FromChar(t[0]); return char.IsLetter(t[0]); }

        switch (t.ToLowerInvariant())
        {
            case "verbose": level = LogLevel.Verbose; return true;
            case "debug": level = LogLevel.Debug; return true;
            case "info": level = LogLevel.Info; return true;
            case "warn":
            case "warning": level = LogLevel.Warn; return true;
            case "error": level = LogLevel.Error; return true;
            case "fatal":
            case "assert": level = LogLevel.Fatal; return true;
            default: return false;
        }
    }
}
