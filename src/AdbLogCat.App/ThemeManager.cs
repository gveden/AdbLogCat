using System.Windows;
using System.Windows.Media;
using AdbLogCat.App.Controls;

namespace AdbLogCat.App;

/// <summary>深/浅主题切换：整体替换 App 资源里的颜色字典（两套字典的键完全一致）。</summary>
internal static class ThemeManager
{
    private static readonly Uri DarkUri = new("pack://application:,,,/AdbLogCat;component/Themes/Dark.xaml");
    private static readonly Uri LightUri = new("pack://application:,,,/AdbLogCat;component/Themes/Light.xaml");

    public static bool IsDark { get; private set; } = true;

    public static event EventHandler? Changed;

    public static void Apply(string? theme, string fontFamily, double fontSize)
    {
        var dark = !string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase);
        var resources = Application.Current?.Resources;

        if (resources is not null)
        {
            var dictionaries = resources.MergedDictionaries;
            var uri = dark ? DarkUri : LightUri;

            // 先清空再挂载：单纯替换第 0 项在部分 WPF 版本上不会触发 DynamicResource 重解析
            dictionaries.Clear();
            dictionaries.Add(new ResourceDictionary { Source = uri });
        }

        IsDark = dark;

        var resolved = Application.Current?.TryFindResource("WindowBg") as SolidColorBrush;
        Diag.Log($"theme={Name} dicts={Application.Current?.Resources.MergedDictionaries.Count} windowBg={resolved?.Color}");

        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static LogPalette CreatePalette(string fontFamily, double fontSize)
        => LogPalette.Create(IsDark, fontFamily, fontSize);

    public static string Name => IsDark ? "dark" : "light";
}
