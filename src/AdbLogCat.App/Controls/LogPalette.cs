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

    /// <summary>行内文字选区底色（与整行选中的蓝色区分开）。</summary>
    public Brush TextSelection { get; init; } = Brush("#2F5D8A");

    /// <summary>V/D/I/W/E/F 的级别色（索引与 LogLevel 对齐）。</summary>
    public Brush[] Level { get; init; } =
    {
        Brush("#9AA0A6"), Brush("#4FC1FF"), Brush("#4EC9B0"),
        Brush("#E5C07B"), Brush("#F14C4C"), Brush("#C678DD"),
    };

    /// <summary>消息正文用的稍暗级别色。</summary>
    public Brush[] LevelMessage { get; init; } =
    {
        Brush("#C7CBD1"), Brush("#9FD8F7"), Brush("#9EDCCF"),
        Brush("#DCC08B"), Brush("#E88A8A"), Brush("#C9A0E0"),
    };

    public FontFamily FontFamily { get; set; } = new("Cascadia Mono, Consolas, Courier New");

    public double FontSize { get; set; } = 13;

    public static LogPalette Dark { get; } = new();

    /// <summary>按主题与字体创建设置好的配色实例。</summary>
    public static LogPalette Create(bool dark, string fontFamily, double fontSize)
    {
        var palette = dark ? new LogPalette() : CreateLight();
        palette.FontFamily = new FontFamily(
            string.IsNullOrWhiteSpace(fontFamily) ? "Cascadia Mono, Consolas, Courier New" : $"{fontFamily}, Consolas, Courier New");
        palette.FontSize = Math.Clamp(fontSize, 9, 22);
        return palette;
    }

    private static LogPalette CreateLight() => new()
    {
        Background = Brush("#FFFFFF"),
        HeaderBackground = Brush("#F3F3F3"),
        Border = Brush("#D8D8D8"),
        Foreground = Brush("#1F1F1F"),
        Muted = Brush("#6B6B6B"),
        Selection = Brush("#CCE4F7"),
        AlternateRow = Brush("#F7F7F7"),
        ErrorRow = Brush("#FDECEA"),
        FatalRow = Brush("#F5EAF9"),
        ScrollThumb = Brush("#BDBDBD"),
        TextSelection = Brush("#B4D7F5"),
        Level = new[]
        {
            Brush("#6E7781"), Brush("#0969DA"), Brush("#1A7F37"),
            Brush("#9A6700"), Brush("#CF222E"), Brush("#8250DF"),
        },
        LevelMessage = new[]
        {
            Brush("#5B6169"), Brush("#0B5FBF"), Brush("#1A7F37"),
            Brush("#8A5C00"), Brush("#C0392B"), Brush("#7A3EB1"),
        },
    };

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
