using System.Diagnostics;
using System.Text;
using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Adb;

public sealed record AdbResult(int ExitCode, string StandardOutput, string StandardError)
{
    public bool Success => ExitCode == 0;
}

/// <summary>对 adb.exe 的薄封装：统一进程创建、编码、超时与错误读取。</summary>
public sealed class AdbClient
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    public AdbClient(string adbPath)
    {
        if (string.IsNullOrWhiteSpace(adbPath)) throw new ArgumentException("adb 路径不能为空", nameof(adbPath));
        AdbPath = adbPath;
    }

    public string AdbPath { get; }

    /// <summary>启动一个 adb 进程（stdout 为 UTF-8，无窗口）。</summary>
    public ProcessStartInfo CreateStartInfo(IEnumerable<string> arguments, bool redirectStdErr = true)
    {
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = redirectStdErr,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        var isScript = AdbPath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                       || AdbPath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

        if (isScript)
        {
            psi.FileName = "cmd.exe";
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(AdbPath);
        }
        else
        {
            psi.FileName = AdbPath;
        }

        foreach (var argument in arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        return psi;
    }

    public Task<AdbResult> RunAsync(string arguments, CancellationToken cancellationToken = default)
        => RunAsync(SplitArguments(arguments), DefaultTimeout, cancellationToken);

    public async Task<AdbResult> RunAsync(
        IEnumerable<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        using var process = new Process { StartInfo = CreateStartInfo(arguments) };
        if (!process.Start())
        {
            return new AdbResult(-1, string.Empty, "无法启动 adb 进程");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            return new AdbResult(-1, string.Empty, $"adb 命令超时（{timeout.TotalSeconds:0.#}s）");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new AdbResult(process.ExitCode, stdout, stderr);
    }

    /// <summary>解析 <c>adb devices -l</c>。</summary>
    public async Task<IReadOnlyList<DeviceInfo>> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(new[] { "devices", "-l" }, DefaultTimeout, cancellationToken)
            .ConfigureAwait(false);
        if (!result.Success)
        {
            throw new AdbException(result.StandardError.Trim() is { Length: > 0 } err ? err : "adb devices 执行失败");
        }

        return ParseDevices(result.StandardOutput);
    }

    public static IReadOnlyList<DeviceInfo> ParseDevices(string output)
    {
        var devices = new List<DeviceInfo>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("*", StringComparison.Ordinal)) continue;

            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            string? model = null, product = null, device = null;
            for (var i = 2; i < parts.Length; i++)
            {
                var p = parts[i];
                if (p.StartsWith("model:", StringComparison.Ordinal)) model = p["model:".Length..];
                else if (p.StartsWith("product:", StringComparison.Ordinal)) product = p["product:".Length..];
                else if (p.StartsWith("device:", StringComparison.Ordinal)) device = p["device:".Length..];
            }

            devices.Add(new DeviceInfo
            {
                Serial = parts[0],
                State = parts[1],
                Model = model,
                Product = product,
                Device = device,
            });
        }

        return devices;
    }

    /// <summary>启动 <c>adb -s &lt;serial&gt; exec-out logcat ...</c> 并返回持续输出的进程。</summary>
    public Process StartLogcatStream(string serial, string logcatArguments)
    {
        var arguments = new List<string> { "-s", serial, "exec-out", "logcat" };
        arguments.AddRange(SplitArguments(logcatArguments));

        var startInfo = CreateStartInfo(arguments);
        var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new AdbException("无法启动 logcat 进程");
        }

        return process;
    }

    /// <summary>按空格切分命令行参数，支持双引号包裹。</summary>
    public static IReadOnlyList<string> SplitArguments(string text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;

        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;

        foreach (var c in text)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }

            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }

                continue;
            }

            current.Append(c);
            hasToken = true;
        }

        if (hasToken) result.Add(current.ToString());
        return result;
    }

    internal static void TryKill(Process? process)
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // 已经退出
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // 无权结束（已退出），忽略
        }
    }
}

public sealed class AdbException : Exception
{
    public AdbException(string message) : base(message) { }
    public AdbException(string message, Exception inner) : base(message, inner) { }
}
