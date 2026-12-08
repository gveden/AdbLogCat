using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace AdbLogCat.App;

public partial class ExportDialog : Window
{
    private readonly string _defaultDirectory;
    private readonly string _defaultFileName;
    private readonly int _visibleCount;
    private readonly int _allCount;

    public ExportDialog(string defaultDirectory, string defaultFileName, int visibleCount, int allCount)
    {
        InitializeComponent();

        _defaultDirectory = defaultDirectory;
        _defaultFileName = defaultFileName;
        _visibleCount = visibleCount;
        _allCount = allCount;

        var path = Path.Combine(
            string.IsNullOrWhiteSpace(defaultDirectory) ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : defaultDirectory,
            defaultFileName);
        PathBox.Text = path;

        SummaryText.Text = $"当前视图 {visibleCount:N0} 行；全部缓冲区 {allCount:N0} 行。";
    }

    public bool ExportVisibleOnly => VisibleRadio.IsChecked == true;

    public bool AsCsv => CsvCheck.IsChecked == true;

    public bool WithBom => BomCheck.IsChecked == true;

    public string FilePath => PathBox.Text.Trim();

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出日志",
            FileName = Path.GetFileName(PathBox.Text),
            Filter = "文本文件 (*.txt)|*.txt|CSV (*.csv)|*.csv|所有文件 (*.*)|*.*",
            InitialDirectory = Directory.Exists(Path.GetDirectoryName(PathBox.Text)) is true
                ? Path.GetDirectoryName(PathBox.Text)!
                : _defaultDirectory,
        };

        if (dialog.ShowDialog(this) == true)
        {
            PathBox.Text = dialog.FileName;
            CsvCheck.IsChecked = dialog.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        }
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(FilePath))
        {
            MessageBox.Show(this, "请先选择保存位置。", "导出", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (ExportVisibleOnly && _visibleCount == 0)
        {
            MessageBox.Show(this, "当前视图没有日志可导出。", "导出", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!ExportVisibleOnly && _allCount == 0)
        {
            MessageBox.Show(this, "缓冲区没有日志可导出。", "导出", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
