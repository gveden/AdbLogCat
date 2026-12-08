using AdbLogCat.Core;
using AdbLogCat.Core.Buffering;
using AdbLogCat.Core.Filtering;
using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Tests;

public class BufferTests
{
    private static LogEntry Make(long seq, LogLevel level = LogLevel.Info, string message = "m", string? process = null)
        => new()
        {
            Seq = seq,
            Timestamp = DateTime.Now,
            TimeText = "12-08 00:00:00.000",
            Level = level,
            Pid = (int)seq,
            Tid = (int)seq,
            Tag = "T",
            Message = message,
            Raw = message,
            Process = process,
        };

    [Fact]
    public void Ring_overwrites_oldest_and_keeps_order()
    {
        var ring = new LogRingBuffer(3);
        for (var i = 1; i <= 5; i++) ring.Add(Make(i));

        Assert.Equal(3, ring.Count);
        Assert.Equal(3, ring[0].Seq);
        Assert.Equal(5, ring[2].Seq);
        Assert.Equal(5, ring.TotalWritten);
        Assert.Equal(2, ring.Overwritten);
    }

    [Fact]
    public void Ring_resize_keeps_newest()
    {
        var ring = new LogRingBuffer(5);
        for (var i = 1; i <= 5; i++) ring.Add(Make(i));

        ring.Resize(3);

        Assert.Equal(3, ring.Count);
        Assert.Equal(3, ring[0].Seq);
        Assert.Equal(5, ring[2].Seq);
    }

    [Fact]
    public void Ring_to_array_preserves_order()
    {
        var ring = new LogRingBuffer(4);
        for (var i = 1; i <= 6; i++) ring.Add(Make(i));

        var array = ring.ToArray();
        Assert.Equal(new long[] { 3, 4, 5, 6 }, array.Select(e => e.Seq));
    }

    [Fact]
    public void Store_applies_filter_on_add()
    {
        var store = new LogStore(1000);
        store.SetFilter(new FilterEngine(FilterParser.Parse("level>=W"), LevelFilter.All));

        store.Add(new[] { Make(1, LogLevel.Info), Make(2, LogLevel.Warn), Make(3, LogLevel.Error) });

        Assert.Equal(2, store.VisibleCount);
        Assert.Equal(3, store.Received);
        Assert.Equal(2, store.Matched);
        Assert.Equal(3, store.Raw.Count);
    }

    [Fact]
    public void Store_rebuilds_when_filter_changes()
    {
        var store = new LogStore(1000);
        store.Add(new[] { Make(1, LogLevel.Info), Make(2, LogLevel.Warn), Make(3, LogLevel.Error) });
        Assert.Equal(3, store.VisibleCount);

        store.SetFilter(new FilterEngine(FilterParser.Parse("level>=E"), LevelFilter.All));
        Assert.Equal(1, store.VisibleCount);

        store.SetFilter(FilterEngine.Empty);
        Assert.Equal(3, store.VisibleCount);
    }

    [Fact]
    public void Store_fills_process_name_via_lookup()
    {
        var store = new LogStore(1000);
        store.Add(new[] { Make(1) }, pid => pid == 1 ? "com.example.shop" : null);

        Assert.Equal("com.example.shop", store.Visible[0].Process);
    }

    [Fact]
    public void Store_never_exceeds_capacity()
    {
        var store = new LogStore(1000);
        var batch = Enumerable.Range(1, 6000).Select(i => Make(i)).ToArray();
        store.Add(batch);

        Assert.True(store.VisibleCount <= 1000);
        Assert.Equal(6000, store.Received);
    }
}

