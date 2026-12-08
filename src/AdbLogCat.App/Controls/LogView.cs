using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AdbLogCat.Core.Model;

namespace AdbLogCat.App.Controls;

/// <summary>
/// 自绘的虚拟化日志列表：只渲染视口内的行，10 万行量级也能保持流畅。
/// 支持等级配色、堆栈续行、纵向/横向滚动，以及行内文字拖选后复制。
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

    private readonly List<Segment> _segments = new(8);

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

    private CaretPos _selectionAnchor;
    private CaretPos _selectionCaret;
    private bool _hasSelection;
    private bool _draggingText;
    private bool _dragExceededThreshold;
    private Point _textDragOrigin;

    private double _pixelsPerDip = 1;
    private Typeface _typeface = new("Consolas");
    private Typeface _boldTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private MenuItem? _copySelectionItem;
    private MenuItem? _copyRowItem;

    public LogView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        BuildContextMenu();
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
            ClearTextSelectionInternal();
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

    /// <summary>是否已有行内文字选区。</summary>
    public bool HasTextSelection => _hasSelection;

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

    private int FirstVisibleRow => Math.Max(0, (int)Math.Floor(_offset));

    // ───────────────────────── 公共操作 ─────────────────────────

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
            ClearTextSelectionInternal();
        }
        else if (_hasSelection && _selectionCaret.Row >= _items.Count)
        {
            ClearTextSelectionInternal();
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

    /// <summary>按像素横向滚动（正数向右）。</summary>
    public void ScrollHorizontally(double delta) => SetHOffset(_horizontalOffset + delta);

    public void ClearSelection()
    {
        var changed = _selectedIndex != -1 || _hasSelection;
        _selectedIndex = -1;
        ClearTextSelectionInternal();
        if (!changed) return;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>选中当前可见的所有行，便于一键复制。</summary>
    public void SelectAllVisible()
    {
        var items = _items;
        if (items is null || items.Count == 0) return;

        var first = Math.Min(FirstVisibleRow, items.Count - 1);
        var last = Math.Min(items.Count - 1, FirstVisibleRow + (int)ViewportRows);

        BuildSegments(items[first], _segments);
        _selectionAnchor = new CaretPos(first, 0, 0);

        BuildSegments(items[last], _segments);
        _selectionCaret = new CaretPos(last, Math.Max(0, _segments.Count - 1), _segments.Count > 0 ? _segments[^1].Text.Length : 0);

        _hasSelection = true;
        _selectedIndex = first;
        InvalidateVisual();
    }

    /// <summary>取当前选中的文字；没有选区时返回空串。</summary>
    public string GetSelectedText()
    {
        var items = _items;
        if (!_hasSelection || items is null || items.Count == 0) return string.Empty;

        var (start, end) = OrderedSelection();
        start = ClampCaret(start, items.Count);
        end = ClampCaret(end, items.Count);

        var builder = new StringBuilder();
        for (var row = start.Row; row <= end.Row; row++)
        {
            BuildSegments(items[row], _segments);
            builder.Append(BuildRowSelection(items[row], row, start, end));
            if (row != end.Row) builder.Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>Ctrl+C 用：有选区取选区，否则取选中行原文。</summary>
    public string BuildCopyPayload()
    {
        var selected = GetSelectedText();
        if (!string.IsNullOrEmpty(selected)) return selected;

        var entry = SelectedEntry;
        return entry is null ? string.Empty : (string.IsNullOrEmpty(entry.Raw) ? entry.ToString() : entry.Raw);
    }

    /// <summary>可见区域内的所有行（用于「复制可见行」）。</summary>
    public string GetVisibleText()
    {
        var items = _items;
        if (items is null || items.Count == 0) return string.Empty;

        var first = Math.Min(FirstVisibleRow, items.Count - 1);
        var last = Math.Min(items.Count - 1, FirstVisibleRow + (int)ViewportRows);

        var builder = new StringBuilder();
        for (var row = first; row <= last; row++)
        {
            var entry = items[row];
            builder.Append(string.IsNullOrEmpty(entry.Raw) ? entry.ToString() : entry.Raw);
            if (row != last) builder.Append('\n');
        }

        return builder.ToString();
    }

    // ───────────────────────── 渲染 ─────────────────────────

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

        if (index == _selectedIndex && !_hasSelection)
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
            var markerX = 22 - _horizontalOffset;
            dc.DrawRectangle(Palette.Level[(int)entry.Level], null, new Rect(markerX, y + 2, 2, RowHeight - 4));
        }

        BuildSegments(entry, _segments);

        if (TryGetRowHighlight(index, out var highlightStart, out var highlightEnd))
        {
            var left = Math.Max(0, highlightStart);
            var right = Math.Min(width, highlightEnd);
            if (right > left)
            {
                dc.DrawRectangle(Palette.TextSelection, null, new Rect(left, y, right - left, RowHeight));
            }
        }

        for (var i = 0; i < _segments.Count; i++)
        {
            var segment = _segments[i];
            if (string.IsNullOrEmpty(segment.Text) || segment.MaxWidth <= 4) continue;

            var text = CreateFormatted(segment, out var naturalWidth);
            var textY = y + Math.Max(0, (RowHeight - text.Height) / 2);

            dc.DrawText(text, new Point(segment.X, textY));

            if (segment.IsMessage) GrowContent(segment.X + naturalWidth);
        }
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

    // ───────────────────────── 行内容切分 ─────────────────────────

    private void BuildSegments(LogEntry entry, List<Segment> segments)
    {
        segments.Clear();
        var offset = _horizontalOffset;

        if (entry.IsContinuation)
        {
            var x = 30 - offset;
            segments.Add(new Segment(
                entry.Message,
                x,
                Math.Max(0, ContentWidth - x),
                Math.Max(10, Palette.FontSize - 1.5),
                false,
                Palette.LevelMessage[(int)entry.Level],
                true));
            return;
        }

        var cx = 6.0 - offset;

        void AddColumn(string text, double columnWidth, Brush brush, double fontSize, bool bold)
        {
            segments.Add(new Segment(text, cx, Math.Max(0, columnWidth - 6), fontSize, bold, brush, false));
            cx += columnWidth;
        }

        AddColumn(entry.TimeText, ColumnWidths[0], Palette.Muted, Palette.FontSize - 1.5, false);
        AddColumn(entry.Level.ToChar().ToString(), ColumnWidths[1], Palette.Level[(int)entry.Level], Palette.FontSize, true);
        AddColumn(entry.Pid == 0 ? "-" : entry.Pid.ToString(CultureInfo.InvariantCulture), ColumnWidths[2], Palette.Muted, Palette.FontSize - 1.5, false);
        AddColumn(entry.Tid == 0 ? "-" : entry.Tid.ToString(CultureInfo.InvariantCulture), ColumnWidths[3], Palette.Muted, Palette.FontSize - 1.5, false);
        AddColumn(entry.Process ?? ProcessLookup?.Invoke(entry.Pid) ?? string.Empty, ColumnWidths[4], Palette.Muted, Palette.FontSize - 1.5, false);
        AddColumn(entry.Tag, ColumnWidths[5], Palette.Foreground, Palette.FontSize - 1.5, false);

        segments.Add(new Segment(
            entry.Message,
            cx,
            Math.Max(0, ContentWidth - cx),
            Palette.FontSize,
            false,
            Palette.LevelMessage[(int)entry.Level],
            true));
    }

    private FormattedText CreateFormatted(Segment segment, out double naturalWidth)
    {
        var text = new FormattedText(
            segment.Text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            segment.Bold ? _boldTypeface : _typeface,
            segment.FontSize,
            segment.Brush,
            _pixelsPerDip);

        naturalWidth = text.WidthIncludingTrailingWhitespace;
        text.MaxTextWidth = Math.Max(1, segment.MaxWidth);
        text.MaxLineCount = 1;
        text.Trimming = TextTrimming.CharacterEllipsis;
        return text;
    }

    /// <summary>消息更宽时扩展横向内容宽度（只增不减），下一帧即可完整显示。</summary>
    private void GrowContent(double needed)
    {
        var capped = Math.Min(MaxContentWidth, needed + MessagePadding);
        if (capped <= _contentWidth + 0.5) return;

        _contentWidth = capped;
        InvalidateVisual();
    }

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

    // ───────────────────────── 选区 ─────────────────────────

    private (CaretPos Start, CaretPos End) OrderedSelection()
        => CompareCaret(_selectionAnchor, _selectionCaret) <= 0
            ? (_selectionAnchor, _selectionCaret)
            : (_selectionCaret, _selectionAnchor);

    private static int CompareCaret(CaretPos a, CaretPos b)
    {
        if (a.Row != b.Row) return a.Row.CompareTo(b.Row);
        if (a.Segment != b.Segment) return a.Segment.CompareTo(b.Segment);
        return a.Offset.CompareTo(b.Offset);
    }

    private CaretPos ClampCaret(CaretPos caret, int rowCount)
    {
        var row = Math.Clamp(caret.Row, 0, Math.Max(0, rowCount - 1));
        return caret with { Row = row };
    }

    /// <summary>按行计算选区的左右边界（连续填充，跨列不出现空隙）。</summary>
    private bool TryGetRowHighlight(int row, out double startX, out double endX)
    {
        startX = 0;
        endX = 0;

        if (!_hasSelection || _segments.Count == 0) return false;

        var (first, last) = OrderedSelection();
        if (row < first.Row || row > last.Row) return false;

        var firstSegment = row == first.Row ? Math.Clamp(first.Segment, 0, _segments.Count - 1) : 0;
        var firstOffset = row == first.Row ? Math.Clamp(first.Offset, 0, _segments[firstSegment].Text.Length) : 0;
        var lastSegment = row == last.Row ? Math.Clamp(last.Segment, 0, _segments.Count - 1) : _segments.Count - 1;
        var lastOffset = row == last.Row ? Math.Clamp(last.Offset, 0, _segments[lastSegment].Text.Length) : _segments[^1].Text.Length;

        if (firstOffset == lastOffset && firstSegment == lastSegment) return false;

        var startSegment = _segments[firstSegment];
        var endSegment = _segments[lastSegment];

        startX = startSegment.X + MeasurePrefixWidth(startSegment.Text, firstOffset, startSegment);
        endX = endSegment.X + MeasurePrefixWidth(endSegment.Text, lastOffset, endSegment);

        return endX > startX;
    }

    private string BuildRowSelection(LogEntry entry, int row, CaretPos first, CaretPos last)
    {
        if (_segments.Count == 0) return string.Empty;

        var isFirstRow = row == first.Row;
        var isLastRow = row == last.Row;

        var fromSegment = isFirstRow ? Math.Clamp(first.Segment, 0, _segments.Count - 1) : 0;
        var fromOffset = isFirstRow ? Math.Clamp(first.Offset, 0, _segments[fromSegment].Text.Length) : 0;
        var toSegment = isLastRow ? Math.Clamp(last.Segment, 0, _segments.Count - 1) : _segments.Count - 1;
        var toOffset = isLastRow ? Math.Clamp(last.Offset, 0, _segments[toSegment].Text.Length) : _segments[^1].Text.Length;

        // 整行都选中：直接给原始行，保留 adb 原始空格
        var wholeRow = fromSegment == 0 && fromOffset == 0
                       && toSegment == _segments.Count - 1 && toOffset >= _segments[^1].Text.Length;

        if (wholeRow)
        {
            return string.IsNullOrEmpty(entry.Raw) ? JoinSegments(_segments, 0, 0, _segments.Count - 1, _segments[^1].Text.Length) : entry.Raw;
        }

        return JoinSegments(_segments, fromSegment, fromOffset, toSegment, toOffset);
    }

    private static string JoinSegments(List<Segment> segments, int fromSegment, int fromOffset, int toSegment, int toOffset)
    {
        var builder = new StringBuilder();

        for (var i = fromSegment; i <= toSegment && i < segments.Count; i++)
        {
            var text = segments[i].Text;
            var start = i == fromSegment ? Math.Clamp(fromOffset, 0, text.Length) : 0;
            var end = i == toSegment ? Math.Clamp(toOffset, 0, text.Length) : text.Length;
            if (end <= start) continue;

            if (builder.Length > 0) builder.Append(' ');
            builder.Append(text, start, end - start);
        }

        return builder.ToString();
    }

    // ───────────────────────── 命中测试 ─────────────────────────

    private CaretPos HitTestCaret(int row, double x)
    {
        var items = _items;
        if (items is null || row < 0 || row >= items.Count) return new CaretPos(0, 0, 0);

        BuildSegments(items[row], _segments);
        if (_segments.Count == 0) return new CaretPos(row, 0, 0);

        if (x <= _segments[0].X) return new CaretPos(row, 0, 0);

        for (var i = 0; i < _segments.Count; i++)
        {
            var segment = _segments[i];
            var isLast = i == _segments.Count - 1;
            var right = segment.X + segment.MaxWidth;

            if (x > right && !isLast) continue;

            if (string.IsNullOrEmpty(segment.Text)) return new CaretPos(row, i, 0);

            var offset = HitTestOffset(segment, x - segment.X);
            return new CaretPos(row, i, offset);
        }

        return new CaretPos(row, _segments.Count - 1, _segments[^1].Text.Length);
    }

    /// <summary>
    /// 把“段内横坐标”映射到字符下标：对前缀宽度做二分查找。
    /// FormattedText 没有公开的命中测试 API，前缀宽度在等宽字体下单调且精确。
    /// </summary>
    private int HitTestOffset(Segment segment, double contentX)
    {
        var text = segment.Text;
        if (text.Length == 0 || contentX <= 0) return 0;

        var low = 0;
        var high = text.Length;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (MeasurePrefixWidth(text, mid, segment) <= contentX) low = mid;
            else high = mid - 1;
        }

        if (low < text.Length)
        {
            var left = MeasurePrefixWidth(text, low, segment);
            var right = MeasurePrefixWidth(text, low + 1, segment);
            if (contentX - left > right - contentX) return low + 1;
        }

        return low;
    }

    private double MeasurePrefixWidth(string text, int length, Segment segment)
    {
        if (length <= 0) return 0;
        if (length > text.Length) length = text.Length;

        var formatted = new FormattedText(
            text[..length],
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            segment.Bold ? _boldTypeface : _typeface,
            segment.FontSize,
            segment.Brush,
            _pixelsPerDip);

        return formatted.WidthIncludingTrailingWhitespace;
    }

    private CaretPos HitTestCaretAt(double x, double y)    {
        var row = RowAt(y);
        if (row < 0)
        {
            var items = _items;
            if (items is null || items.Count == 0) return new CaretPos(0, 0, 0);

            row = y < HeaderHeight ? 0 : items.Count - 1;
        }

        return HitTestCaret(row, x);
    }

    private int RowAt(double y)
    {
        if (_items is null || y < HeaderHeight) return -1;
        var index = (int)Math.Floor((y - HeaderHeight) / RowHeight + _offset);
        return index >= 0 && index < _items.Count ? index : -1;
    }

    // ───────────────────────── 交互 ─────────────────────────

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

    private void ClearTextSelectionInternal()
    {
        _hasSelection = false;
        _draggingText = false;
    }

    private void ClearTextSelection()
    {
        if (!_hasSelection) return;
        ClearTextSelectionInternal();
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

        var row = RowAt(point.Y);
        if (row < 0)
        {
            ClearSelection();
            return;
        }

        SelectedIndex = row;

        if (e.ClickCount == 2)
        {
            SelectWordAt(row, point.X);
            e.Handled = true;
            return;
        }

        _selectionAnchor = HitTestCaret(row, point.X);
        _selectionCaret = _selectionAnchor;
        _hasSelection = false;
        _draggingText = true;
        _dragExceededThreshold = false;
        _textDragOrigin = point;
        CaptureMouse();
        InvalidateVisual();
        e.Handled = true;
    }

    private void SelectWordAt(int row, double x)
    {
        var caret = HitTestCaret(row, x);
        BuildSegments(_items![row], _segments);

        if (caret.Segment < 0 || caret.Segment >= _segments.Count)
        {
            return;
        }

        var text = _segments[caret.Segment].Text;
        if (string.IsNullOrEmpty(text)) return;

        var start = Math.Clamp(caret.Offset, 0, text.Length);
        var end = start;

        while (start > 0 && IsWordChar(text[start - 1])) start--;
        while (end < text.Length && IsWordChar(text[end])) end++;

        if (end == start)
        {
            // 落在分隔符上：至少选中该字符
            end = Math.Min(text.Length, start + 1);
        }

        _selectionAnchor = new CaretPos(row, caret.Segment, start);
        _selectionCaret = new CaretPos(row, caret.Segment, end);
        _hasSelection = true;
        InvalidateVisual();
    }

    private static bool IsWordChar(char c)
        => char.IsLetterOrDigit(c) || c is '_' or '.' or '-' or '/' or ':' or '=' or '@' or '#' or '%' or '&' or '?' or '+' or '~' or '\\';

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

        var point = e.GetPosition(this);

        if (_draggingText)
        {
            if (!_dragExceededThreshold)
            {
                if (Math.Abs(point.X - _textDragOrigin.X) < 3 && Math.Abs(point.Y - _textDragOrigin.Y) < 3) return;
                _dragExceededThreshold = true;
            }

            _selectionCaret = HitTestCaretAt(point.X, point.Y);
            _hasSelection = CompareCaret(_selectionAnchor, _selectionCaret) != 0;
            InvalidateVisual();
            return;
        }

        // 光标反馈：滚动条区域给出可拖拽提示
        if (NeedsHorizontalScroll && point.Y >= ContentHeight - 2)
        {
            Cursor = Cursors.SizeWE;
        }
        else if (point.X >= ActualWidth - ScrollBarWidth && point.Y > HeaderHeight && point.Y < ContentHeight)
        {
            Cursor = Cursors.SizeNS;
        }
        else if (point.Y > HeaderHeight)
        {
            Cursor = Cursors.IBeam;
        }
        else
        {
            Cursor = null;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        if (_draggingScroll || _draggingScrollHorizontal)
        {
            _draggingScroll = false;
            _draggingScrollHorizontal = false;
            ReleaseMouseCapture();
            return;
        }

        if (!_draggingText) return;

        _draggingText = false;
        ReleaseMouseCapture();

        if (!_dragExceededThreshold)
        {
            // 单纯点击：清掉可能残留的选区，回到整行选择
            ClearTextSelection();
        }
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        Focus();

        var point = e.GetPosition(this);
        var row = RowAt(point.Y);

        if (row >= 0 && !IsInsideSelection(row, point.X))
        {
            SelectedIndex = row;
            _selectionAnchor = HitTestCaret(row, point.X);
            _selectionCaret = _selectionAnchor;
            _hasSelection = false;
        }

        InvalidateVisual();
    }

    private bool IsInsideSelection(int row, double x)
    {
        if (!_hasSelection) return false;

        var (first, last) = OrderedSelection();
        if (row < first.Row || row > last.Row) return false;
        if (_items is null || row >= _items.Count) return false;

        BuildSegments(_items[row], _segments);

        var firstSegment = row == first.Row ? first.Segment : 0;
        var lastSegment = row == last.Row ? last.Segment : _segments.Count - 1;

        var left = firstSegment < _segments.Count ? _segments[firstSegment].X : 0;
        var right = lastSegment < _segments.Count ? _segments[lastSegment].X + _segments[lastSegment].MaxWidth : ActualWidth;

        return x >= left && x <= right;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);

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

        if (e.Key == Key.Escape)
        {
            ClearSelection();
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.A)
        {
            SelectAllVisible();
            e.Handled = true;
            return;
        }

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
        ClearTextSelection();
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

    // ───────────────────────── 右键菜单 ─────────────────────────

    private void BuildContextMenu()
    {
        _copySelectionItem = new MenuItem { Header = "复制选中内容" };
        _copySelectionItem.Click += (_, _) => CopyToClipboard(GetSelectedText());

        _copyRowItem = new MenuItem { Header = "复制整行" };
        _copyRowItem.Click += (_, _) =>
        {
            var entry = SelectedEntry;
            if (entry is not null) CopyToClipboard(string.IsNullOrEmpty(entry.Raw) ? entry.ToString() : entry.Raw);
        };

        var copyVisible = new MenuItem { Header = "复制可见行" };
        copyVisible.Click += (_, _) => CopyToClipboard(GetVisibleText());

        var selectAll = new MenuItem { Header = "全选可见行 (Ctrl+A)" };
        selectAll.Click += (_, _) => SelectAllVisible();

        var clear = new MenuItem { Header = "清除选择 (Esc)" };
        clear.Click += (_, _) => ClearSelection();

        var menu = new ContextMenu();
        menu.Items.Add(_copySelectionItem);
        menu.Items.Add(_copyRowItem);
        menu.Items.Add(copyVisible);
        menu.Items.Add(new Separator());
        menu.Items.Add(selectAll);
        menu.Items.Add(clear);

        menu.Opened += (_, _) =>
        {
            if (_copySelectionItem is not null) _copySelectionItem.IsEnabled = _hasSelection;
            if (_copyRowItem is not null) _copyRowItem.IsEnabled = SelectedEntry is not null;
        };

        ContextMenu = menu;
    }

    private static void CopyToClipboard(string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception)
        {
            // 剪贴板被其他程序占用时忽略
        }
    }

    /// <summary>
    /// 自绘元素没有子控件，默认命中测试在部分场景下拿不到命中，
    /// 这里把整个可视区域都视为命中，保证点击/滚轮可靠。
    /// </summary>
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters)
        => new PointHitTestResult(this, hitTestParameters.HitPoint);

    private readonly record struct CaretPos(int Row, int Segment, int Offset);

    private readonly record struct Segment(
        string Text,
        double X,
        double MaxWidth,
        double FontSize,
        bool Bold,
        Brush Brush,
        bool IsMessage);
}
