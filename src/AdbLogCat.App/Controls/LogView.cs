using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AdbLogCat.Core.Model;

namespace AdbLogCat.App.Controls;

/// <summary>
/// 自绘的虚拟化日志列表：只渲染视口内的行，10 万行量级也能保持流畅。
/// 同时绘制表头、选中行、等级配色、堆栈续行与自定义滚动条（纵向 + 横向）。
/// </summary>
public sealed class LogView : FrameworkElement
{
    private const double ScrollBarWidth = 10;
    private const double HorizontalBarHeight = 12;
    private const double HeaderHeightValue = 28;
    private const double RowHeightValue = 22;
    private const double MessagePadding = 12;

    /// <summary>横向内容上限，避免个别超长行（base64/JSON）把滚动条拉成一根线。</summary>
    private const double MaxContentWidth = 40_000;

    // 时间 / 级别 / PID / TID / 进程 / TAG 的列宽，剩余给消息
    private static readonly double[] ColumnWidths = { 138, 40, 62, 56, 148, 168 };

    private IReadOnlyList<LogEntry>? _items;
    private double _offset;
    private double _horizontalOffset;
    private double _contentWidth;
    private int _selectedIndex = -1;
    private bool _draggingScroll;
    private bool _draggingScrollHorizontal;
    private double _dragStartY;
    private double _dragStartX;
    private double _dragStartOffset;
    private double _dragStartHOffset;
    private double _pixelsPerDip = 1;
    private Typeface _typeface = new("Consolas");
    private Typeface _boldTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    public LogView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
    }

    public LogPalette Palette { get; private set; } = LogPalette.Dark;

    public bool AutoScroll { get; set; } = true;

    public string EmptyText { get; set; } = "暂无日志";

    /// <summary>渲染时按 PID 反查进程名；缓冲里没解析到时用它兜底。</summary>
    public Func<int, string?>? ProcessLookup { get; set; }

    public event EventHandler? SelectionChanged;

    public IReadOnlyList<LogEntry>? Items
    {
        get => _items;
        set
        {
            _items = value;
            _selectedIndex = -1;
            _offset = 0;
            _horizontalOffset = 0;
            _contentWidth = 0;
            InvalidateVisual();
        }
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (_selectedIndex == value) return;
            _selectedIndex = value;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        }
    }

    public LogEntry? SelectedEntry =>
        _items is not null && _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

    private double HeaderHeight => HeaderHeightValue;

    private double RowHeight => RowHeightValue;

    /// <summary>内容宽度：至少是视口宽度，最长行更宽时取最长行。</summary>
    private double ContentWidth => Math.Max(ActualWidth, _contentWidth);

    private bool NeedsHorizontalScroll => _contentWidth > ActualWidth + 0.5;

    private bool NeedsVerticalScroll => (_items?.Count ?? 0) > ViewportRows;

    private double ContentHeight => Math.Max(HeaderHeight, ActualHeight - (NeedsHorizontalScroll ? HorizontalBarHeight : 0));

    private double ViewportRows => Math.Max(1, Math.Floor((ContentHeight - HeaderHeight) / RowHeight));

    private double MaxOffset => Math.Max(0, (_items?.Count ?? 0) - ViewportRows);

    private double MaxHOffset => Math.Max(0, ContentWidth - ActualWidth);

    private bool IsAtBottom => _offset >= MaxOffset - 0.01;

    public void ApplyPalette(LogPalette palette)
    {
        Palette = palette;
        var family = palette.FontFamily;
        _typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _boldTypeface = new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        _contentWidth = 0;
        _horizontalOffset = 0;
        InvalidateVisual();
    }

    /// <summary>数据变化后调用：跟随到底部并重绘。</summary>
    public void NotifyItemsChanged()
    {
        if (AutoScroll)
        {
            _offset = MaxOffset;
        }
        else if (_offset > MaxOffset)
        {
            _offset = MaxOffset;
        }

        if (_items is not null && _selectedIndex >= _items.Count) _selectedIndex = -1;

        if (_items is null || _items.Count == 0)
        {
            _contentWidth = 0;
            _horizontalOffset = 0;
        }

        InvalidateVisual();
    }

    public void ScrollToEnd()
    {
        AutoScroll = true;
        _offset = MaxOffset;
        InvalidateVisual();
    }

    public void ScrollToStart()
    {
        AutoScroll = false;
        _offset = 0;
        InvalidateVisual();
    }

    /// <summary>回到最左侧（横向滚动复原）。</summary>
    public void ResetHorizontalScroll() => SetHOffset(0);

    /// <summary>按像素横向滚动（正数向右）。键盘、测试与外部按钮共用。</summary>
    public void ScrollHorizontally(double delta) => SetHOffset(_horizontalOffset + delta);

    /// <summary>
    /// 自绘元素没有子控件，默认命中测试在部分场景下拿不到命中，
    /// 这里把整个可视区域都视为命中，保证点击/滚轮可靠。
    /// </summary>
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters)
        => new PointHitTestResult(this, hitTestParameters.HitPoint);

    public void ClearSelection()
    {
        if (_selectedIndex == -1) return;
        _selectedIndex = -1;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;

        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var contentHeight = ContentHeight;
        dc.DrawRectangle(Palette.Background, null, new Rect(0, 0, width, height));

        var items = _items;
        if (items is null || items.Count == 0)
        {
            DrawHeader(dc, width);
            DrawCentered(dc, EmptyText, width, contentHeight);
            DrawScrollBars(dc, width, height, contentHeight);
            return;
        }

        var first = Math.Max(0, (int)Math.Floor(_offset));
        var last = Math.Min(items.Count, first + (int)Math.Ceiling(ViewportRows) + 1);

        dc.PushClip(new RectangleGeometry(new Rect(0, HeaderHeight, width, Math.Max(0, contentHeight - HeaderHeight))));
        for (var i = first; i < last; i++)
        {
            var y = HeaderHeight + (i - _offset) * RowHeight;
            DrawRow(dc, items[i], i, y, width);
        }

        dc.Pop();

        DrawHeader(dc, width);
        DrawScrollBars(dc, width, height, contentHeight);
    }

    private void DrawHeader(DrawingContext dc, double width)
    {
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, HeaderHeight)));
        dc.DrawRectangle(Palette.HeaderBackground, null, new Rect(0, 0, width, HeaderHeight));
        dc.DrawLine(new Pen(Palette.Border, 1), new Point(0, HeaderHeight - 0.5), new Point(width, HeaderHeight - 0.5));

        var headers = new[] { "时间", "级别", "PID", "TID", "进程", "TAG" };
        var x = 6.0 - _horizontalOffset;
        for (var i = 0; i < headers.Length; i++)
        {
            DrawString(dc, headers[i], x, 0, ColumnWidths[i] - 6, HeaderHeight, Palette.Muted, false, 11, out _);
            x += ColumnWidths[i];
        }

        DrawString(dc, "消息", x, 0, Math.Max(0, ContentWidth - x), HeaderHeight, Palette.Muted, false, 11, out _);
        dc.Pop();
    }

    private void DrawRow(DrawingContext dc, LogEntry entry, int index, double y, double width)
    {
        var rect = new Rect(0, y, width, RowHeight);

        if (index == _selectedIndex)
        {
            dc.DrawRectangle(Palette.Selection, null, rect);
        }
        else if (!entry.IsContinuation && entry.Level >= LogLevel.Error)
        {
            dc.DrawRectangle(entry.Level == LogLevel.Fatal ? Palette.FatalRow : Palette.ErrorRow, null, rect);
        }
        else if ((index & 1) == 1)
        {
            dc.DrawRectangle(Palette.AlternateRow, null, rect);
        }

        if (entry.IsContinuation)
        {
            var color = Palette.LevelMessage[(int)entry.Level];
            var markerX = 22 - _horizontalOffset;
            var textX = 30 - _horizontalOffset;
            dc.DrawRectangle(Palette.Level[(int)entry.Level], null, new Rect(markerX, y + 2, 2, RowHeight - 4));
            DrawString(dc, entry.Message, textX, y, Math.Max(0, ContentWidth - textX), RowHeight, color, false,
                Math.Max(10, Palette.FontSize - 1.5), out var natural);
            GrowContent(textX + natural);
            return;
        }

        var x = 6.0 - _horizontalOffset;

        DrawString(dc, entry.TimeText, x, y, ColumnWidths[0] - 6, RowHeight, Palette.Muted, false,
            Palette.FontSize - 1.5, out _);
        x += ColumnWidths[0];

        DrawString(dc, entry.Level.ToChar().ToString(), x, y, ColumnWidths[1] - 6, RowHeight,
            Palette.Level[(int)entry.Level], true, Palette.FontSize, out _);
        x += ColumnWidths[1];

        DrawString(dc, entry.Pid == 0 ? "-" : entry.Pid.ToString(CultureInfo.InvariantCulture),
            x, y, ColumnWidths[2] - 6, RowHeight, Palette.Muted, false, Palette.FontSize - 1.5, out _);
        x += ColumnWidths[2];

        DrawString(dc, entry.Tid == 0 ? "-" : entry.Tid.ToString(CultureInfo.InvariantCulture),
            x, y, ColumnWidths[3] - 6, RowHeight, Palette.Muted, false, Palette.FontSize - 1.5, out _);
        x += ColumnWidths[3];

        DrawString(dc, entry.Process ?? ProcessLookup?.Invoke(entry.Pid) ?? string.Empty,
            x, y, ColumnWidths[4] - 6, RowHeight, Palette.Muted, false, Palette.FontSize - 1.5, out _);
        x += ColumnWidths[4];

        DrawString(dc, entry.Tag, x, y, ColumnWidths[5] - 6, RowHeight,
            Palette.Foreground, false, Palette.FontSize - 1.5, out _);
        x += ColumnWidths[5];

        DrawString(dc, entry.Message, x, y, Math.Max(0, ContentWidth - x), RowHeight,
            Palette.LevelMessage[(int)entry.Level], false, Palette.FontSize, out var messageWidth);
        GrowContent(x + messageWidth);
    }

    /// <summary>消息更宽时扩展横向内容宽度（只增不减），下一帧即可完整显示。</summary>
    private void GrowContent(double needed)
    {
        var capped = Math.Min(MaxContentWidth, needed + MessagePadding);
        if (capped <= _contentWidth + 0.5) return;

        _contentWidth = capped;
        InvalidateVisual();
    }

    /// <summary>绘制单行文本（超宽自动省略号截断），返回文本的自然宽度。</summary>
    private void DrawString(
        DrawingContext dc,
        string text,
        double x,
        double rowTop,
        double maxWidth,
        double rowHeight,
        Brush brush,
        bool bold,
        double fontSize,
        out double naturalWidth)
    {
        naturalWidth = 0;
        if (string.IsNullOrEmpty(text) || maxWidth <= 4) return;

        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            bold ? _boldTypeface : _typeface,
            fontSize,
            brush,
            _pixelsPerDip);

        naturalWidth = formatted.WidthIncludingTrailingWhitespace;

        formatted.MaxTextWidth = Math.Max(1, maxWidth);
        formatted.MaxLineCount = 1;
        formatted.Trimming = TextTrimming.CharacterEllipsis;

        var y = rowTop + Math.Max(0, (rowHeight - formatted.Height) / 2);
        dc.DrawText(formatted, new Point(x, y));
    }

    private void DrawCentered(DrawingContext dc, string text, double width, double height)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            _typeface,
            Math.Max(12, Palette.FontSize),
            Palette.Muted,
            _pixelsPerDip);

        dc.DrawText(formatted, new Point((width - formatted.Width) / 2, HeaderHeight + (height - HeaderHeight - formatted.Height) / 2));
    }

    private void DrawScrollBars(DrawingContext dc, double width, double height, double contentHeight)
    {
        var total = _items?.Count ?? 0;
        if (total == 0) return;

        var hasHorizontal = NeedsHorizontalScroll;
        var trackWidth = width - (NeedsVerticalScroll ? ScrollBarWidth : 0);

        // 纵向
        var trackHeight = contentHeight - HeaderHeight;
        var viewport = ViewportRows;
        if (trackHeight > 0 && total > viewport)
        {
            var thumbHeight = Math.Max(24, trackHeight * viewport / total);
            var max = MaxOffset;
            var ratio = max <= 0 ? 0 : Math.Clamp(_offset / max, 0, 1);
            var thumbTop = HeaderHeight + (trackHeight - thumbHeight) * ratio;
            dc.DrawRoundedRectangle(Palette.ScrollThumb, null,
                new Rect(width - ScrollBarWidth, thumbTop, ScrollBarWidth - 3, thumbHeight), 3, 3);
        }

        // 横向
        if (hasHorizontal)
        {
            dc.DrawRectangle(Palette.HeaderBackground, null,
                new Rect(0, height - HorizontalBarHeight, width, HorizontalBarHeight));

            var content = ContentWidth;
            var viewportWidth = Math.Max(1, width);
            var thumbWidth = Math.Max(40, trackWidth * viewportWidth / content);
            var max = MaxHOffset;
            var ratio = max <= 0 ? 0 : Math.Clamp(_horizontalOffset / max, 0, 1);
            var thumbLeft = Math.Max(0, (trackWidth - thumbWidth) * ratio);

            dc.DrawRoundedRectangle(Palette.ScrollThumb, null,
                new Rect(thumbLeft, height - HorizontalBarHeight + 1, thumbWidth, HorizontalBarHeight - 2), 3, 3);
        }
    }

    // ───────────────────────── 交互 ─────────────────────────

    private int RowAt(double y)
    {
        if (_items is null || y < HeaderHeight) return -1;
        var index = (int)Math.Floor((y - HeaderHeight) / RowHeight + _offset);
        return index >= 0 && index < _items.Count ? index : -1;
    }

    private void SetOffset(double value)
    {
        var clamped = Math.Clamp(value, 0, MaxOffset);
        if (Math.Abs(clamped - _offset) < 0.001) return;
        _offset = clamped;
        AutoScroll = IsAtBottom;
        InvalidateVisual();
    }

    private void SetHOffset(double value)
    {
        var clamped = Math.Clamp(value, 0, MaxHOffset);
        if (Math.Abs(clamped - _horizontalOffset) < 0.001) return;
        _horizontalOffset = clamped;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var point = e.GetPosition(this);
        var contentHeight = ContentHeight;

        if (NeedsHorizontalScroll && point.Y >= contentHeight - 2)
        {
            BeginHorizontalDrag(point.X);
            e.Handled = true;
            return;
        }

        if (point.X >= ActualWidth - ScrollBarWidth && point.Y > HeaderHeight && point.Y < contentHeight)
        {
            BeginScrollDrag(point.Y);
            e.Handled = true;
            return;
        }

        var index = RowAt(point.Y);
        if (index < 0) return;

        SelectedIndex = index;
        e.Handled = true;
    }

    private void BeginScrollDrag(double y)
    {
        _draggingScroll = true;
        _dragStartY = y;
        _dragStartOffset = _offset;
        CaptureMouse();
    }

    private void BeginHorizontalDrag(double x)
    {
        _draggingScrollHorizontal = true;
        _dragStartX = x;
        _dragStartHOffset = _horizontalOffset;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (_draggingScroll)
        {
            var trackHeight = Math.Max(1, ContentHeight - HeaderHeight);
            var total = _items?.Count ?? 0;
            var thumb = Math.Max(24, trackHeight * ViewportRows / Math.Max(1, total));
            var travel = Math.Max(1, trackHeight - thumb);
            SetOffset(_dragStartOffset + (e.GetPosition(this).Y - _dragStartY) / travel * MaxOffset);
            return;
        }

        if (_draggingScrollHorizontal)
        {
            var trackWidth = Math.Max(1, ActualWidth - (NeedsVerticalScroll ? ScrollBarWidth : 0));
            var thumb = Math.Max(40, trackWidth * ActualWidth / ContentWidth);
            var travel = Math.Max(1, trackWidth - thumb);
            SetHOffset(_dragStartHOffset + (e.GetPosition(this).X - _dragStartX) / travel * MaxHOffset);
            return;
        }

        // 光标反馈：滚动条区域给出可拖拽提示
        var point = e.GetPosition(this);
        if (NeedsHorizontalScroll && point.Y >= ContentHeight - 2)
        {
            Cursor = Cursors.SizeWE;
        }
        else if (point.X >= ActualWidth - ScrollBarWidth && point.Y > HeaderHeight && point.Y < ContentHeight)
        {
            Cursor = Cursors.SizeNS;
        }
        else
        {
            Cursor = null;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_draggingScroll && !_draggingScrollHorizontal) return;

        _draggingScroll = false;
        _draggingScrollHorizontal = false;
        ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);

        // Shift + 滚轮 = 横向滚动
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            SetHOffset(_horizontalOffset - e.Delta / 120.0 * 80);
            e.Handled = true;
            return;
        }

        SetOffset(_offset - e.Delta / 120.0 * 3);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_items is null || _items.Count == 0) return;

        // 左右键横向滚动
        if (e.Key == Key.Left)
        {
            SetHOffset(_horizontalOffset - 48);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Right)
        {
            SetHOffset(_horizontalOffset + 48);
            e.Handled = true;
            return;
        }

        var page = Math.Max(1, (int)ViewportRows - 1);
        var next = _selectedIndex;

        switch (e.Key)
        {
            case Key.Up:
                next = _selectedIndex <= 0 ? 0 : _selectedIndex - 1;
                break;
            case Key.Down:
                next = _selectedIndex < 0 ? 0 : Math.Min(_items.Count - 1, _selectedIndex + 1);
                break;
            case Key.PageUp:
                next = Math.Max(0, (_selectedIndex < 0 ? 0 : _selectedIndex) - page);
                break;
            case Key.PageDown:
                next = Math.Min(_items.Count - 1, (_selectedIndex < 0 ? 0 : _selectedIndex) + page);
                break;
            case Key.Home:
                next = 0;
                break;
            case Key.End:
                next = _items.Count - 1;
                break;
            default:
                return;
        }

        SelectedIndex = next;
        EnsureVisible(next);
        e.Handled = true;
    }

    private void EnsureVisible(int index)
    {
        if (index < _offset)
        {
            SetOffset(index);
        }
        else if (index >= _offset + ViewportRows)
        {
            SetOffset(index - ViewportRows + 1);
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (AutoScroll) _offset = MaxOffset;
        if (_horizontalOffset > MaxHOffset) _horizontalOffset = MaxHOffset;
        InvalidateVisual();
    }
}
