using AdbLogCat.Core.Buffering;
using AdbLogCat.Core.Filtering;
using AdbLogCat.Core.Model;

namespace AdbLogCat.Core;

/// <summary>
/// 日志仓库：原始环形缓冲 + 当前过滤后的可见列表。
/// 只在 UI 线程上访问（<see cref="LogRingBuffer"/> 本身不是线程安全的）。
/// </summary>
public sealed class LogStore
{
    private readonly LogRingBuffer _raw;
    private readonly List<LogEntry> _visible = new(4096);

    public LogStore(int maxLines = 200_000)
    {
        if (maxLines < 1000) maxLines = 1000;
        _raw = new LogRingBuffer(maxLines);
    }

    /// <summary>当前过滤条件下、供界面显示的列表。</summary>
    public IReadOnlyList<LogEntry> Visible => _visible;

    /// <summary>全部日志（包括被过滤掉的），导出「全部缓冲区」用。</summary>
    public IReadOnlyList<LogEntry> Raw => _raw;

    public FilterEngine Filter { get; private set; } = FilterEngine.Empty;

    public int MaxLines => _raw.Capacity;

    /// <summary>累计收到的行数。</summary>
    public long Received { get; private set; }

    /// <summary>累计通过过滤的行数。</summary>
    public long Matched { get; private set; }

    /// <summary>因容量不足被覆盖的行数。</summary>
    public long Overwritten => _raw.Overwritten;

    public int VisibleCount => _visible.Count;

    /// <summary>追加一批日志并应用过滤；返回追加到可见列表的条数。</summary>
    public int Add(IReadOnlyList<LogEntry> batch, Func<int, string?>? processLookup = null)
    {
        if (batch.Count == 0) return 0;

        var filter = Filter;
        var appended = 0;

        for (var i = 0; i < batch.Count; i++)
        {
            var entry = batch[i];
            Received++;

            if (entry.Process is null && processLookup is not null && entry.Pid > 0)
            {
                entry.Process = processLookup(entry.Pid);
            }

            _raw.Add(entry);

            if (filter.IsActive && !filter.Accept(entry)) continue;

            _visible.Add(entry);
            appended++;
            Matched++;
        }

        if (_visible.Count > _raw.Capacity)
        {
            TrimVisible();
        }

        return appended;
    }

    /// <summary>切换过滤条件；<paramref name="rebuild"/> 为 false 时只记录条件，等切换标签时再重建。</summary>
    public void SetFilter(FilterEngine filter, bool rebuild = true)
    {
        Filter = filter;
        if (rebuild) RebuildVisible();
    }

    public void RebuildVisible()
    {
        var filter = Filter;
        _visible.Clear();

        if (!filter.IsActive)
        {
            for (var i = 0; i < _raw.Count; i++) _visible.Add(_raw[i]);
            return;
        }

        for (var i = 0; i < _raw.Count; i++)
        {
            var entry = _raw[i];
            if (filter.Accept(entry)) _visible.Add(entry);
        }
    }

    /// <summary>清空缓冲；累计计数保留（用于状态栏「本次共收到」）。</summary>
    public void Clear()
    {
        _raw.Clear();
        _visible.Clear();
        Received = 0;
        Matched = 0;
    }

    /// <summary>调整缓冲容量并重建可见列表（设置里改「最大缓冲行数」时调用）。</summary>
    public void Resize(int maxLines)
    {
        _raw.Resize(Math.Max(1000, maxLines));
        RebuildVisible();
    }

    private void TrimVisible()
    {
        var overflow = _visible.Count - _raw.Capacity;
        if (overflow <= 0) return;

        // 批量裁剪，避免每来一行就移除一次
        var chunk = Math.Min(_visible.Count, Math.Max(overflow, 2048));
        _visible.RemoveRange(0, chunk);
    }
}
