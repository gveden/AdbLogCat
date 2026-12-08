using System.Windows;
using System.Windows.Media;

namespace AdbLogCat.App.Controls;

/// <summary>日志视图配色与字体。切换主题时整体替换。</summary>
public sealed class LogPalette
{
    public Brush Background { get; init; } = Brush("#1E1E1E");
    public Brush HeaderBackground { get; init; } = Brush("#252526");
    public Brush Border { get; init; } = Brush("#3C3C3C");
    public Brush Foreground { get; init; } = Brush("#D4D4D4");
    public Brush Muted { get; init; } = Brush("#8B8B8B");
    public Brush Selection { get; init; } = Brush("#094771");
    public Brush AlternateRow { get; init; } = Brush("#202020");
    public Brush ErrorRow { get; init; } = Brush("#2D1618");
    public Brush FatalRow { get; init; } = Brush("#2A1B2E");
    public Brush ScrollThumb { get; init; } = Brush("#4A4A4A");
    public Brush ScrollThumbHover { get; init; } = Brush("#5F5F5F");

    /// <summary>V/D/I/W/E/F 的级别色（索引与 LogLevel 对齐）。</summary>
    public Brush[] Level { get; init; } =
    {
        Brush("#9AA0A6"), Brush("#4FC1FF"), Brush("#4EC9B0"),
        Brush("#E5C07B"), Brush("#F14C4C"), Brush("#C678DD"),
    };

    /// <summary>消息正文用稍暗的级别色。</summary>
    public Brush[] LevelMessage { get; init; } =
    {
        Brush("#C7CBD1"), Brush("#9FD8F7"), Brush("#9EDCCF"),
        Brush("#DCC08B"), Brush("#E88A8A"), Brush("#C9A0E0"),
    };

    public FontFamily FontFamily { get; set; } = new("Cascadia Mono, Consolas, Courier New");

    public double FontSize { get; set; } = 13;

    public static LogPalette Dark { get; } = new();

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
