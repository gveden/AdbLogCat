using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace AdbLogCat.App;

public partial class App : Application
{
    private string? _crashLogPath;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        Diag.Log($"startup data={AppPaths.DataDirectory} portable={AppPaths.IsPortable}");
        base.OnStartup(e);
    }

    private string CrashLogPath
    {
        get
        {
            if (_crashLogPath is not null) return _crashLogPath;
            Directory.CreateDirectory(AppPaths.DataDirectory);
            return _crashLogPath = Path.Combine(AppPaths.DataDirectory, "crash.log");
        }
    }

    private void WriteCrashLog(string source, Exception exception)
    {
        try
        {
            File.AppendAllText(
                CrashLogPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // 写日志失败不再抛
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteCrashLog("Dispatcher", e.Exception);
        MessageBox.Show(
            $"程序遇到未处理的错误：{Environment.NewLine}{e.Exception.Message}{Environment.NewLine}{Environment.NewLine}" +
            $"详细信息已写入：{CrashLogPath}",
            "ADB LogCat",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception) WriteCrashLog("Domain", exception);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteCrashLog("Task", e.Exception);
        e.SetObserved();
    }
}
