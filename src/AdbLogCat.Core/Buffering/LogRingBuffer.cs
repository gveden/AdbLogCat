using System.Collections;

namespace AdbLogCat.Core.Buffering;

/// <summary>定长环形缓冲：写满后覆盖最旧的元素，索引 0 始终是最旧的一条。</summary>
public sealed class LogRingBuffer : IReadOnlyList<Model.LogEntry>
{
    private Model.LogEntry[] _items;
    private int _start;
    private int _count;
    private long _written;

    public LogRingBuffer(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _items = new Model.LogEntry[capacity];
    }

    public int Capacity => _items.Length;

    public int Count => _count;

    /// <summary>累计写入条数（含已被覆盖的）。</summary>
    public long TotalWritten => _written;

    /// <summary>因容量不足被覆盖的条数。</summary>
    public long Overwritten => _written - _count;

    public Model.LogEntry this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            return _items[(_start + index) % _items.Length];
        }
    }

    public void Add(Model.LogEntry entry)
    {
        if (_count < _items.Length)
        {
            _items[(_start + _count) % _items.Length] = entry;
            _count++;
        }
        else
        {
            _items[_start] = entry;
            _start = (_start + 1) % _items.Length;
        }

        _written++;
    }

    public void Clear()
    {
        Array.Clear(_items);
        _start = 0;
        _count = 0;
    }

    /// <summary>调整容量，保留最新的 min(旧条数, 新容量) 条。</summary>
    public void Resize(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (capacity == _items.Length) return;

        var keep = Math.Min(_count, capacity);
        var next = new Model.LogEntry[capacity];
        for (var i = 0; i < keep; i++)
        {
            next[i] = this[_count - keep + i];
        }

        _items = next;
        _start = 0;
        _count = keep;
    }

    public Model.LogEntry[] ToArray()
    {
        var result = new Model.LogEntry[_count];
        for (var i = 0; i < _count; i++) result[i] = this[i];
        return result;
    }

    public IEnumerator<Model.LogEntry> GetEnumerator()
    {
        for (var i = 0; i < _count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
