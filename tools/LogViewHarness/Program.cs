using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AdbLogCat.App.Controls;
using AdbLogCat.Core.Model;

// 无界面验证 LogView：命中测试 + 横向滚动渲染，不需要桌面窗口。
// 用法：dotnet run --project tools/LogViewHarness -- <输出目录>

var output = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "out");
Directory.CreateDirectory(output);

var thread = new Thread(() => Run(output));
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();

static void Run(string output)
{
    _ = new Application();

    const int width = 1100;
    const int height = 620;

    var view = new LogView { Width = width, Height = height };
    view.ApplyPalette(LogPalette.Create(dark: true, "Consolas", 13));
    view.Items = BuildEntries(40);
    view.AutoScroll = false;

    view.Measure(new Size(width, height));
    view.Arrange(new Rect(0, 0, width, height));
    view.UpdateLayout();

    Console.WriteLine($"render-size: {view.RenderSize.Width:0}x{view.RenderSize.Height:0}, hit-test-visible={view.IsHitTestVisible}");

    var inputHit = view.InputHitTest(new Point(500, 300));
    Console.WriteLine($"InputHitTest: {(inputHit is null ? "null" : inputHit.GetType().Name)}");

    var visualHit = VisualTreeHelper.HitTest(view, new Point(500, 300));
    Console.WriteLine($"VisualTreeHelper.HitTest: {(visualHit?.VisualHit is null ? "null" : visualHit.VisualHit.GetType().Name)}");

    // 首帧：长行把内容宽度撑开
    Render(view, Path.Combine(output, "01-initial.png"));
    Report(view, "after 01");

    // 模拟主循环的一次刷新（50ms tick）后再截：此时应出现横向滚动条
    view.NotifyItemsChanged();
    Render(view, Path.Combine(output, "02-scrollbar.png"));
    Report(view, "after 02");

    // 横向滚动 420px 后的样子
    view.ScrollHorizontally(420);
    Render(view, Path.Combine(output, "03-scrolled.png"));

    // 回到最左
    view.ResetHorizontalScroll();
    Render(view, Path.Combine(output, "04-reset.png"));

    // 选区：全选可见行 → 渲染高亮 + 取文本
    view.SelectAllVisible();
    var selected = view.GetSelectedText();
    Console.WriteLine($"selection: has={view.HasTextSelection} chars={selected.Length} lines={selected.Split('\n').Length}");
    Console.WriteLine($"first line: {(selected.Length > 100 ? selected[..100] : selected)}");
    Render(view, Path.Combine(output, "05-selected.png"));

    Console.WriteLine($"images -> {output}");
}

static void Render(LogView view, string path)
{
    // 让 InvalidateVisual 触发的重绘真正执行完，再截图
    view.UpdateLayout();
    Pump();

    var bitmap = new RenderTargetBitmap(1100, 620, 96, 96, PixelFormats.Pbgra32);
    bitmap.Render(view);

    var encoder = new PngBitmapEncoder();
    encoder.Frames.Add(BitmapFrame.Create(bitmap));
    using var stream = File.Create(path);
    encoder.Save(stream);
}

static void Pump()
{
    var frame = new DispatcherFrame();
    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => frame.Continue = false));
    Dispatcher.PushFrame(frame);
}

static void Report(LogView view, string stage)
{
    var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
    var content = typeof(LogView).GetProperty("ContentWidth", flags)?.GetValue(view);
    var maxH = typeof(LogView).GetProperty("MaxHOffset", flags)?.GetValue(view);
    var needH = typeof(LogView).GetProperty("NeedsHorizontalScroll", flags)?.GetValue(view);
    Console.WriteLine($"{stage}: content={content:0} maxH={maxH:0} needH={needH}");
}

static List<LogEntry> BuildEntries(int count)
{
    var entries = new List<LogEntry>(count);
    var levels = new[] { LogLevel.Verbose, LogLevel.Debug, LogLevel.Info, LogLevel.Warn, LogLevel.Error, LogLevel.Fatal };

    for (var i = 0; i < count; i++)
    {
        var isLong = i == 2;
        var message = isLong
            ? "resp {\"code\":0,\"msg\":\"ok\",\"data\":{\"feed\":[{\"id\":1001,\"title\":\"限时秒杀 · 全场五折\",\"price\":\"￥199.00\"},{\"id\":1002,\"title\":\"新品首发 · 智能手表\",\"price\":\"￥1299.00\"}],\"cursor\":\"eyJvZmZzZXQiOjIwLCJsaW1pdCI6MjAsInRzIjoxNzY1MjE4MDAwfQ==\",\"hasMore\":true},\"traceId\":\"a1b2c3d4e5f60718\"}"
            : $"Start proc {12841 + i}:com.example.shop/u0a312 for activity (frame {i})";

        entries.Add(new LogEntry
        {
            Seq = i + 1,
            Timestamp = DateTime.Now,
            TimeText = $"12-08 15:{i:00}:00.123",
            Level = levels[i % levels.Length],
            Pid = 12841 + i,
            Tid = 12872 + i,
            Tag = isLong ? "ApiTrace" : "ActivityManager",
            Message = message,
            Raw = message,
            Process = "com.example.shop",
        });
    }

    return entries;
}
