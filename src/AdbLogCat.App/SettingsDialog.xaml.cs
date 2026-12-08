using System.Globalization;
using System.Windows;
using AdbLogCat.Core.Config;
using Microsoft.Win32;

namespace AdbLogCat.App;

public partial class SettingsDialog : Window
{
    public SettingsDialog(AppSettings settings)
    {
        InitializeComponent();

        AdbPathBox.Text = settings.AdbPath ?? string.Empty;
        LogcatArgsBox.Text = settings.LogcatArguments;
        MaxLinesBox.Text = settings.MaxLines.ToString(CultureInfo.InvariantCulture);
        RefreshBox.Text = settings.UiRefreshMs.ToString(CultureInfo.InvariantCulture);
        PerTickBox.Text = settings.MaxLinesPerTick.ToString(CultureInfo.InvariantCulture);
        FontFamilyBox.Text = settings.FontFamily;
        FontSizeBox.Text = settings.FontSize.ToString(CultureInfo.InvariantCulture);
        ExportDirBox.Text = settings.Export.Directory ?? string.Empty;
        BomCheck.IsChecked = settings.Export.Utf8Bom;
    }

    public void ApplyTo(AppSettings settings)
    {
        settings.AdbPath = string.IsNullOrWhiteSpace(AdbPathBox.Text) ? null : AdbPathBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(LogcatArgsBox.Text)) settings.LogcatArguments = LogcatArgsBox.Text.Trim();

        settings.MaxLines = Clamp(Parse(MaxLinesBox.Text, settings.MaxLines), 10_000, 2_000_000);
        settings.UiRefreshMs = Clamp(Parse(RefreshBox.Text, settings.UiRefreshMs), 16, 500);
        settings.MaxLinesPerTick = Clamp(Parse(PerTickBox.Text, settings.MaxLinesPerTick), 200, 50_000);

        if (!string.IsNullOrWhiteSpace(FontFamilyBox.Text)) settings.FontFamily = FontFamilyBox.Text.Trim();
        settings.FontSize = Clamp(Parse(FontSizeBox.Text, (int)settings.FontSize), 9, 22);

        settings.Export.Directory = string.IsNullOrWhiteSpace(ExportDirBox.Text) ? null : ExportDirBox.Text.Trim();
        settings.Export.Utf8Bom = BomCheck.IsChecked == true;
    }

    private static int Parse(string text, int fallback) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static int Clamp(int value, int min, int max) => Math.Min(max, Math.Max(min, value));

    private void OnBrowseAdb(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 adb.exe",
            Filter = "adb (adb.exe)|adb.exe|可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*",
        };

        if (dialog.ShowDialog(this) == true) AdbPathBox.Text = dialog.FileName;
    }

    private void OnBrowseExportDir(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择默认导出目录" };
        if (dialog.ShowDialog(this) == true) ExportDirBox.Text = dialog.FolderName;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
