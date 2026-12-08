namespace AdbLogCat.Core.Config;

public sealed class AppSettings
{
    public string? AdbPath { get; set; }

    public string? LastDevice { get; set; }

    public string LogcatArguments { get; set; } = "-v threadtime -T 200 -b main,system,crash";

    public int MaxLines { get; set; } = 200_000;

    public int UiRefreshMs { get; set; } = 50;

    public int MaxLinesPerTick { get; set; } = 4000;

    public string Theme { get; set; } = "dark";

    public string FontFamily { get; set; } = "Cascadia Mono";

    public double FontSize { get; set; } = 13;

    public bool AutoScroll { get; set; } = true;

    public string FilterExpression { get; set; } = string.Empty;

    public string Levels { get; set; } = "VDIWEF";

    public bool UseRegex { get; set; }

    public bool CaseSensitive { get; set; }

    public ExportSettings Export { get; set; } = new();

    public WindowSettings Window { get; set; } = new();
}

public sealed class ExportSettings
{
    public string? Directory { get; set; }

    public string NameTemplate { get; set; } = "logcat_{serial}_{yyyyMMdd_HHmmss}.txt";

    public bool FilteredOnly { get; set; } = true;

    public int RotateMegabytes { get; set; } = 100;

    public bool Utf8Bom { get; set; }
}

public sealed class WindowSettings
{
    public double Width { get; set; } = 1440;

    public double Height { get; set; } = 900;

    public double? Left { get; set; }

    public double? Top { get; set; }

    public bool Maximized { get; set; }

    public double SidebarWidth { get; set; } = 280;
}
