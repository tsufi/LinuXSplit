using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace LinuxSplit.Desktop;

/// <summary>A column of a <see cref="VirtualTable"/>: text and colour per row, and an optional sort key.</summary>
internal sealed record TableColumn(string Title, double Width, Func<int, string> Text, bool Right = false,
    Func<int, IBrush?>? Color = null, Comparison<int>? Sort = null, string? Tip = null);

/// <summary>
/// A compact, sortable, multi-select table that draws only the rows in view, so histories with tens of thousands of
/// attempts stay responsive. Rows are item numbers (0…count-1) supplied by the owner, shown in a filtered and sorted
/// order. Keyboard: arrows, Page Up/Down, Home/End (Shift extends, Ctrl+A selects all, Ctrl+Space toggles), Enter
/// activates, Delete asks the owner to delete, Left/Right scroll sideways. Mouse: click, Ctrl+click, Shift+click,
/// header click sorts, dragging a header edge resizes the column, Shift+wheel scrolls sideways. Columns wider than the
/// table get a horizontal scroll bar (nothing is cut off at small window sizes).
/// </summary>
internal sealed class VirtualTable : Control
{
    public const double RowHeight = 24, HeaderHeight = 28;
    private static readonly IBrush RowA = new SolidColorBrush(Color.Parse("#0E0E11"));
    private static readonly IBrush RowB = new SolidColorBrush(Color.Parse("#111115"));
    private static readonly IBrush HeaderBack = new SolidColorBrush(Color.Parse("#0A0A0C"));
    private static readonly IBrush Selected = new SolidColorBrush(Color.Parse("#3A0F16"));
    private static readonly IBrush CursorMark = new SolidColorBrush(Color.Parse("#FF2A3D"));
    private static readonly Avalonia.Input.Cursor ResizeCursor = new(StandardCursorType.SizeWestEast);
    private static readonly IPen LinePen = new Pen(new SolidColorBrush(Color.Parse("#22222A")), 1);
    private static readonly Typeface Face = Typeface.Default;
    private static readonly Typeface Mono = new(Branding.MonoFont);
    private static readonly Typeface Bold = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);

    public const double BarSize = 12, MinColumnWidth = 36;
    private readonly ScrollBar _scroll = new() { Orientation = Orientation.Vertical, AllowAutoHide = false };
    private readonly ScrollBar _hscroll = new() { Orientation = Orientation.Horizontal, AllowAutoHide = false, IsVisible = false };
    private List<TableColumn> _columns = [];
    private double[] _widths = [];
    private int _resizing = -1;
    private double _resizeX, _resizeWidth;
    private int[] _order = [];
    private readonly HashSet<int> _selected = [];
    private int _cursor = -1, _anchor = -1;
    private int _sortColumn = -1;
    private bool _descending;

    public VirtualTable()
    {
        Focusable = true;
        ClipToBounds = true;
        VisualChildren.Add(_scroll);
        LogicalChildren.Add(_scroll);
        VisualChildren.Add(_hscroll);
        LogicalChildren.Add(_hscroll);
        foreach (var bar in new[] { _scroll, _hscroll })
        {
            bar.Scroll += (_, _) => InvalidateVisual();
            bar.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty) InvalidateVisual(); };
        }
    }

    /// <summary>Shown when there are no rows.</summary>
    public string EmptyText { get; set; } = "Nothing to show.";

    public event Action? SelectionChanged;
    /// <summary>Enter or double-click on a row (item number).</summary>
    public event Action<int>? Activated;
    /// <summary>The Delete key with rows selected.</summary>
    public event Action? DeleteRequested;

    public IReadOnlyList<TableColumn> Columns => _columns;
    /// <summary>Item numbers in display order.</summary>
    public IReadOnlyList<int> Rows => _order;
    public IReadOnlyCollection<int> SelectedItems => _selected;
    public int CurrentItem => _cursor >= 0 && _cursor < _order.Length ? _order[_cursor] : -1;
    /// <summary>For tests: rows drawn in the last render.</summary>
    internal int DrawnRows { get; private set; }

    public void SetColumns(IEnumerable<TableColumn> columns)
    {
        _columns = [.. columns];
        _widths = [.. _columns.Select(c => c.Width)];
        _sortColumn = -1;
        InvalidateArrange();
        InvalidateVisual();
    }

    /// <summary>The current width of a column (after resizing).</summary>
    public double ColumnWidth(int column) => _widths[column];

    /// <summary>Resizes a column (at least <see cref="MinColumnWidth"/>).</summary>
    public void SetColumnWidth(int column, double width)
    {
        _widths[column] = Math.Max(MinColumnWidth, width);
        UpdateScroll();
        InvalidateVisual();
    }

    /// <summary>The width of all columns together.</summary>
    public double ContentWidth => _widths.Sum();

    /// <summary>How far the columns are scrolled sideways.</summary>
    public double HorizontalOffset
    {
        get => _hscroll.IsVisible ? _hscroll.Value : 0;
        set => _hscroll.Value = Math.Clamp(value, 0, _hscroll.Maximum);
    }

    /// <summary>True when the columns are wider than the table (the horizontal scroll bar is shown).</summary>
    public bool ScrollsHorizontally => _hscroll.IsVisible;

    private double ViewWidth => Math.Max(0, Bounds.Width - BarSize);

    /// <summary>Sets the items to show (already filtered); the current sort is kept, selection keeps the items still shown.</summary>
    public void SetRows(IEnumerable<int> items)
    {
        int current = CurrentItem;
        _order = [.. items];
        ApplySort();
        var shown = _order.ToHashSet();
        _selected.IntersectWith(shown);
        _cursor = current >= 0 ? Array.IndexOf(_order, current) : -1;
        if (_cursor < 0 && _order.Length > 0) _cursor = 0;
        _anchor = _cursor;
        UpdateScroll();
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    public void SortBy(int column, bool descending)
    {
        _sortColumn = column;
        _descending = descending;
        int current = CurrentItem;
        ApplySort();
        _cursor = current >= 0 ? Array.IndexOf(_order, current) : _cursor;
        InvalidateVisual();
    }

    private void ApplySort()
    {
        if (_sortColumn < 0 || _sortColumn >= _columns.Count || _columns[_sortColumn].Sort is not { } compare) return;
        var keyed = _order.Select((item, position) => (item, position)).ToArray();
        Array.Sort(keyed, (a, b) =>
        {
            int c = compare(a.item, b.item);
            if (_descending) c = -c;
            return c != 0 ? c : a.position.CompareTo(b.position); // stable
        });
        _order = [.. keyed.Select(k => k.item)];
    }

    public void SelectItems(IEnumerable<int> items)
    {
        _selected.Clear();
        foreach (int i in items) _selected.Add(i);
        int first = Array.FindIndex(_order, _selected.Contains);
        if (first >= 0) { _cursor = _anchor = first; EnsureVisible(first); }
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    private double BodyHeight => Math.Max(0, Bounds.Height - HeaderHeight - (_hscroll.IsVisible ? BarSize : 0));

    private int VisibleRows => Math.Max(1, (int)(BodyHeight / RowHeight));

    private void UpdateScroll()
    {
        bool wide = ContentWidth > ViewWidth + 0.5 && Bounds.Width > 0;
        if (_hscroll.IsVisible != wide) { _hscroll.IsVisible = wide; InvalidateArrange(); }
        _hscroll.Maximum = Math.Max(0, ContentWidth - ViewWidth);
        _hscroll.ViewportSize = ViewWidth;
        _hscroll.LargeChange = Math.Max(20, ViewWidth * 0.8);
        _hscroll.SmallChange = 40;
        if (_hscroll.Value > _hscroll.Maximum) _hscroll.Value = _hscroll.Maximum;
        _scroll.Maximum = Math.Max(0, _order.Length - VisibleRows);
        _scroll.ViewportSize = VisibleRows;
        _scroll.LargeChange = VisibleRows;
        _scroll.SmallChange = 1;
        if (_scroll.Value > _scroll.Maximum) _scroll.Value = _scroll.Maximum;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        UpdateScroll();
        double bottom = _hscroll.IsVisible ? BarSize : 0;
        _scroll.Arrange(new Rect(finalSize.Width - BarSize, HeaderHeight, BarSize, Math.Max(0, finalSize.Height - HeaderHeight - bottom)));
        _hscroll.Arrange(new Rect(0, finalSize.Height - BarSize, Math.Max(0, finalSize.Width - BarSize), BarSize));
        UpdateScroll();
        return finalSize;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _scroll.Measure(new Size(BarSize, availableSize.Height));
        _hscroll.Measure(new Size(availableSize.Width, BarSize));
        return new Size(double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 400 : availableSize.Height);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        double width = ViewWidth, offset = HorizontalOffset;
        context.FillRectangle(RowA, new Rect(0, 0, bounds.Width, bounds.Height));
        context.FillRectangle(HeaderBack, new Rect(0, 0, width, HeaderHeight));
        using (context.PushClip(new Rect(0, 0, width, HeaderHeight)))
        {
            double hx = -offset;
            for (int c = 0; c < _columns.Count; c++)
            {
                var col = _columns[c];
                string title = col.Title + (c == _sortColumn ? (_descending ? " ▼" : " ▲") : "");
                if (hx + _widths[c] > 0 && hx < width) DrawText(context, title, Bold, 12, Ui.Secondary, new Rect(hx + 6, 0, _widths[c] - 12, HeaderHeight), col.Right);
                hx += _widths[c];
                context.DrawLine(LinePen, new Point(hx, 4), new Point(hx, HeaderHeight - 4));
            }
        }
        context.DrawLine(LinePen, new Point(0, HeaderHeight - 0.5), new Point(width, HeaderHeight - 0.5));
        using var clip = context.PushClip(new Rect(0, HeaderHeight, width, BodyHeight));
        double x;
        if (_order.Length == 0)
        {
            DrawText(context, EmptyText, Face, 13, Ui.Muted, new Rect(12, HeaderHeight + 12, width - 24, RowHeight), false);
            DrawnRows = 0;
            return;
        }
        int first = (int)_scroll.Value, drawn = 0;
        for (int row = first; row < _order.Length && row < first + VisibleRows + 1; row++, drawn++)
        {
            int item = _order[row];
            double y = HeaderHeight + (row - first) * RowHeight;
            var rect = new Rect(0, y, width, RowHeight);
            context.FillRectangle(_selected.Contains(item) ? Selected : row % 2 == 0 ? RowA : RowB, rect);
            if (row == _cursor && IsFocused) context.FillRectangle(CursorMark, new Rect(0, y, 3, RowHeight));
            x = -offset;
            for (int c = 0; c < _columns.Count; c++)
            {
                var col = _columns[c];
                if (x + _widths[c] > 0 && x < width) // only the columns in view
                    DrawText(context, col.Text(item), col.Right ? Mono : Face, col.Right ? 12.5 : 13, col.Color?.Invoke(item) ?? Ui.Text, new Rect(x + 6, y, _widths[c] - 12, RowHeight), col.Right);
                x += _widths[c];
            }
        }
        DrawnRows = drawn;
    }

    private static void DrawText(DrawingContext context, string text, Typeface face, double size, IBrush brush, Rect rect, bool right)
    {
        if (text.Length == 0 || rect.Width <= 4) return;
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush)
        {
            MaxTextWidth = rect.Width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
        };
        double x = right ? rect.Right - Math.Min(ft.Width, rect.Width) : rect.X;
        context.DrawText(ft, new Point(x, rect.Y + (rect.Height - ft.Height) / 2));
    }

    // ------------------------------------------------------------------ input

    private int RowAt(Point p) => p.Y < HeaderHeight ? -1 : (int)((p.Y - HeaderHeight) / RowHeight) + (int)_scroll.Value;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var p = e.GetPosition(this);
        if (p.X > ViewWidth || p.Y > HeaderHeight + BodyHeight) return;
        if (p.Y < HeaderHeight)
        {
            if (EdgeAt(p.X) is int edge and >= 0)
            {
                _resizing = edge;
                _resizeX = p.X;
                _resizeWidth = _widths[edge];
                e.Pointer.Capture(this);
                e.Handled = true;
                return;
            }
            double x = -HorizontalOffset;
            for (int c = 0; c < _columns.Count; c++)
            {
                if (p.X >= x && p.X < x + _widths[c] && _columns[c].Sort is not null)
                {
                    SortBy(c, _sortColumn == c && !_descending);
                    break;
                }
                x += _widths[c];
            }
            return;
        }
        int row = RowAt(p);
        if (row < 0 || row >= _order.Length) return;
        var mods = e.KeyModifiers;
        if (e.ClickCount == 2) { Activated?.Invoke(_order[row]); return; }
        Move(row, extend: mods.HasFlag(KeyModifiers.Shift), toggle: mods.HasFlag(KeyModifiers.Control));
        e.Handled = true;
    }

    /// <summary>The column whose right edge is under <paramref name="x"/> (within 4 px), or -1.</summary>
    private int EdgeAt(double x)
    {
        double edge = -HorizontalOffset;
        for (int c = 0; c < _columns.Count; c++)
        {
            edge += _widths[c];
            if (Math.Abs(x - edge) <= 4) return c;
        }
        return -1;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_resizing >= 0)
        {
            SetColumnWidth(_resizing, _resizeWidth + p.X - _resizeX);
            e.Handled = true;
            return;
        }
        var want = p.Y < HeaderHeight && EdgeAt(p.X) >= 0 ? ResizeCursor : null;
        if (!ReferenceEquals(Cursor, want)) Cursor = want;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_resizing < 0) return;
        _resizing = -1;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        double sideways = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? e.Delta.Y : -e.Delta.X;
        if (sideways != 0 && _hscroll.IsVisible) HorizontalOffset -= sideways * 40;
        else _scroll.Value = Math.Clamp(_scroll.Value - e.Delta.Y * 3, 0, _scroll.Maximum);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_order.Length == 0) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        int target = e.Key switch
        {
            Key.Down => _cursor + 1, Key.Up => _cursor - 1, Key.PageDown => _cursor + VisibleRows, Key.PageUp => _cursor - VisibleRows,
            Key.Home => 0, Key.End => _order.Length - 1, _ => int.MinValue,
        };
        if (target != int.MinValue)
        {
            Move(Math.Clamp(target, 0, _order.Length - 1), extend: shift, toggle: false, keepSelection: ctrl);
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Left or Key.Right && _hscroll.IsVisible)
        {
            HorizontalOffset += (e.Key == Key.Right ? 1 : -1) * (ctrl ? ViewWidth * 0.8 : 40);
            e.Handled = true;
        }
        else if (e.Key == Key.A && ctrl) { SelectItems(_order); e.Handled = true; }
        else if (e.Key == Key.Space && ctrl && _cursor >= 0) { Move(_cursor, extend: false, toggle: true); e.Handled = true; }
        else if (e.Key == Key.Enter && CurrentItem >= 0) { Activated?.Invoke(CurrentItem); e.Handled = true; }
        else if (e.Key == Key.Delete && _selected.Count > 0) { DeleteRequested?.Invoke(); e.Handled = true; }
    }

    private void Move(int row, bool extend, bool toggle, bool keepSelection = false)
    {
        if (extend && _anchor >= 0)
        {
            _selected.Clear();
            for (int r = Math.Min(_anchor, row); r <= Math.Max(_anchor, row); r++) _selected.Add(_order[r]);
        }
        else if (toggle)
        {
            if (!_selected.Remove(_order[row])) _selected.Add(_order[row]);
            _anchor = row;
        }
        else if (!keepSelection)
        {
            _selected.Clear();
            _selected.Add(_order[row]);
            _anchor = row;
        }
        _cursor = row;
        EnsureVisible(row);
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    private void EnsureVisible(int row)
    {
        if (row < _scroll.Value) _scroll.Value = row;
        else if (row >= _scroll.Value + VisibleRows) _scroll.Value = Math.Min(_scroll.Maximum, row - VisibleRows + 1);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); InvalidateVisual(); }
    protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); InvalidateVisual(); }

    static VirtualTable() => AutomationProperties.NameProperty.OverrideDefaultValue<VirtualTable>("Table");
}
