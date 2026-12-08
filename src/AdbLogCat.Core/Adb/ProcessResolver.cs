using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Adb;

/// <summary>
/// 维护 PID → 进程名 的映射。优先用 <c>ps -A -o PID,NAME</c> 一次取全表，
/// 老设备依次退回 <c>ps -A</c>、<c>ps</c>。
/// </summary>
public sealed class ProcessResolver
{
    private readonly AdbClient _adb;
    private volatile Dictionary<int, string> _byPid = new();
    private volatile ProcessInfo[] _snapshot = Array.Empty<ProcessInfo>();

    public ProcessResolver(AdbClient adb) => _adb = adb;

    public IReadOnlyList<ProcessInfo> Snapshot => _snapshot;

    public DateTime LastRefreshUtc { get; private set; } = DateTime.MinValue;

    public string? NameOf(int pid) => _byPid.TryGetValue(pid, out var name) ? name : null;

    /// <summary>刷新进程表；全部命令都失败时返回 false 并保留上一次结果。</summary>
    public async Task<bool> RefreshAsync(string serial, CancellationToken cancellationToken = default)
    {
        foreach (var arguments in BuildVariants(serial))
        {
            AdbResult result;
            try
            {
                result = await _adb.RunAsync(arguments, TimeSpan.FromSeconds(8), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                continue;
            }

            if (!result.Success) continue;

            var processes = ParsePs(result.StandardOutput);
            if (processes.Count == 0) continue;

            var map = new Dictionary<int, string>(processes.Count);
            foreach (var process in processes)
            {
                map[process.Pid] = process.Name;
            }

            _byPid = map;
            _snapshot = processes.ToArray();
            LastRefreshUtc = DateTime.UtcNow;
            return true;
        }

        return false;
    }

    private static IEnumerable<IReadOnlyList<string>> BuildVariants(string serial)
    {
        yield return new[] { "-s", serial, "shell", "ps", "-A", "-o", "PID,NAME" };
        yield return new[] { "-s", serial, "shell", "ps", "-A" };
        yield return new[] { "-s", serial, "shell", "ps" };
    }

    /// <summary>解析 ps 输出，兼容三种列格式。</summary>
    public static IReadOnlyList<ProcessInfo> ParsePs(string output)
    {
        var list = new List<ProcessInfo>();
        var seen = new HashSet<int>();

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0) continue;

            var tokens = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2) continue;
            if (tokens[0].Equals("PID", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Contains("USER", StringComparison.Ordinal) && line.Contains("PID", StringComparison.Ordinal))
            {
                continue;
            }

            int pid;
            string name;

            if (int.TryParse(tokens[0], out var directPid))
            {
                // ps -A -o PID,NAME
                pid = directPid;
                name = string.Join(' ', tokens.Skip(1));
            }
            else if (int.TryParse(tokens[1], out var secondPid))
            {
                // 老式 ps: USER PID PPID ... NAME
                pid = secondPid;
                name = tokens[^1];
            }
            else
            {
                continue;
            }

            if (pid <= 0) continue;
            name = name.Trim();
            if (name.Length == 0 || name[0] == '[' || name[0] == '{') continue;
            if (!seen.Add(pid)) continue;

            list.Add(new ProcessInfo(pid, name));
        }

        list.Sort(static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }
}
