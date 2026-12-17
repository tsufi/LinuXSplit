using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LinuxSplit.Layout;
using LinuxSplit.Timing;

namespace LinuxSplit.Desktop;

/// <summary>
/// The spreadsheet of the splits editor: a drag handle, the icon, then the editor's columns (group, name, PB split,
/// PB segment, best segment, custom comparisons). Cells are text blocks; one in-place text box edits the cursor cell.
/// Selection is a set of rows times a column range. All changes go through <see cref="RunEditor"/>; this control only
/// draws and routes input. Keyboard: arrows (Shift extends), Home/End, Page Up/Down, Tab, Enter/F2 or typing edits,
/// Escape cancels, Delete clears, Ctrl+C/X/V, Ctrl+A, Ctrl+Z/Y, Alt+Up/Down moves segments, Insert adds a segment.
/// </summary>
internal sealed class SplitsTable : UserControl
{
    internal const double RowHeight = 26, HandleWidth = 22, IconWidth = 30, HeaderHeight = 40, MinColumnWidth = 48;

    private static readonly IBrush RowA = new SolidColorBrush(Color.Parse("#0E0E11"));
    private static readonly IBrush RowB = new SolidColorBrush(Color.Parse("#111115"));
    private static readonly IBrush DurationTint = new SolidColorBrush(Color.Parse("#0C0C14"));
    private static readonly IBrush SelectedCell = new SolidColorBrush(Color.Parse("#3A0F16"));
    private static readonly IBrush HeaderBack = new SolidColorBrush(Color.Parse("#0A0A0C"));
    private static readonly IBrush Line = new SolidColorBrush(Color.Parse("#22222A"));
    private static readonly IBrush Gold = new SolidColorBrush(Color.Parse("#FFD23F"));
    private static readonly IBrush DropLine = new SolidColorBrush(Color.Parse("#FF2A3D"));

    private sealed class RowView
    {
        public required Grid Grid;
        public required Border Handle;
        public required Image Icon;
        public required List<(Border Cell, TextBlock Text)> Cells;
    }

    private readonly RunEditor _editor;
    private readonly Func<string?, Bitmap?> _iconFor;
    private readonly Grid _header = new() { Height = HeaderHeight, Background = HeaderBack };
    private readonly StackPanel _body = new();
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private readonly Border _dropIndicator = new() { Height = 2, Background = DropLine, IsVisible = false };
    private readonly ScrollViewer _headerScroll, _bodyScroll;
    private readonly List<RowView> _rows = [];
    private readonly List<double> _widths = [];
    private string _structure = "";
    private int _anchorRow, _anchorColumn, _cursorRow, _cursorColumn = 1;
    private readonly SortedSet<int> _selected = [0];
    private TextBox? _box;
    private int _editRow, _editColumn;
    private bool _committing;
    private (int Row, double StartY, bool Moved, IPointer Pointer)? _drag;

    /// <summary>Errors and hints for the status line (null clears it).</summary>
    public event Action<string?, bool>? Status;
    /// <summary>The icon of a row was clicked (or the icon shortcut used).</summary>
    public event Action<int, Control>? IconRequested;
    /// <summary>Selection or cursor moved (toolbar states).</summary>
    public event Action? SelectionChanged;
    /// <summary>Shortcuts the window implements (undo, redo, insert, remove, move, copy, paste).</summary>
    public event Action<string>? Command;

    public SplitsTable(RunEditor editor, Func<string?, Bitmap?> iconFor)
    {
        _editor = editor;
        _iconFor = iconFor;
        Focusable = true;
        _headerScroll = new ScrollViewer
        {
            Content = _header, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        _overlay.Children.Add(_dropIndicator);
        _bodyScroll = new ScrollViewer
        {
            Content = new Panel { Children = { _body, _overlay } },
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        _bodyScroll.ScrollChanged += (_, _) => _headerScroll.Offset = new Vector(_bodyScroll.Offset.X, 0);
        Content = new Border
        {
            Child = new DockPanel { Children = { Ui.Docked(new Border { Child = _headerScroll, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1) }, Dock.Top), _bodyScroll } },
        }.Classes("table");
        KeyDown += OnKeyDown;
        TextInput += OnTextInput;
        Refresh();
    }

    // ------------------------------------------------------------------ state for the window and tests

    internal int CursorRow => _cursorRow;
    internal int CursorColumn => _cursorColumn;
    internal IReadOnlyCollection<int> SelectedRows => _selected;
    internal (int First, int Last) ColumnRange => (Math.Min(_anchorColumn, _cursorColumn), Math.Max(_anchorColumn, _cursorColumn));
    internal bool IsEditing => _box is not null;
    internal TextBox? EditBox => _box;
    internal IReadOnlyList<double> ColumnWidths => _widths;
    internal double HorizontalOffset => _bodyScroll.Offset.X;
    internal double ViewportWidth => _bodyScroll.Viewport.Width;
    internal double ExtentWidth => _bodyScroll.Extent.Width;
    internal string CellText(int row, int column) => _rows[row].Cells[column].Text.Text ?? "";
    internal IBrush? CellBackground(int row, int column) => _rows[row].Cells[column].Cell.Background;
    internal Control HandleOf(int row) => _rows[row].Handle;
    internal Control CellOf(int row, int column) => _rows[row].Cells[column].Cell;

    /// <summary>The selected cells (rows × column range).</summary>
    internal IEnumerable<(int Row, EditorColumn Column)> SelectedCells()
    {
        var columns = _editor.Columns;
        var (first, last) = ColumnRange;
        foreach (int r in _selected)
            for (int c = first; c <= last; c++) yield return (r, columns[c]);
    }

    /// <summary>Selects a rectangle (or with <paramref name="extend"/>, extends from the anchor; with <paramref name="toggle"/>, adds/removes a row).</summary>
    internal void Select(int row, int column, bool extend = false, bool toggle = false)
    {
        row = Math.Clamp(row, 0, _editor.Count - 1);
        column = Math.Clamp(column, 0, _editor.Columns.Count - 1);
        if (toggle)
        {
            if (!_selected.Remove(row) || _selected.Count == 0) _selected.Add(row);
            _anchorRow = _cursorRow = row;
            _anchorColumn = _cursorColumn = column;
        }
        else if (extend)
        {
            _cursorRow = row;
            _cursorColumn = column;
            _selected.Clear();
            for (int r = Math.Min(_anchorRow, row); r <= Math.Max(_anchorRow, row); r++) _selected.Add(r);
        }
        else
        {
            _anchorRow = _cursorRow = row;
            _anchorColumn = _cursorColumn = column;
            _selected.Clear();
            _selected.Add(row);
        }
        Paint();
        BringIntoView(_cursorRow, _cursorColumn);
        SelectionChanged?.Invoke();
    }

    /// <summary>Selects whole rows (all columns), e.g. after inserting or moving.</summary>
    internal void SelectRows(IEnumerable<int> rows, int? cursor = null)
    {
        var list = rows.Where(r => r >= 0 && r < _editor.Count).ToList();
        if (list.Count == 0) list.Add(Math.Clamp(_cursorRow, 0, _editor.Count - 1));
        _selected.Clear();
        foreach (int r in list) _selected.Add(r);
        _anchorRow = list.Min();
        _cursorRow = cursor ?? list.Max();
        Paint();
        BringIntoView(_cursorRow, _cursorColumn);
        SelectionChanged?.Invoke();
    }

    internal void SelectAll()
    {
        _selected.Clear();
        for (int r = 0; r < _editor.Count; r++) _selected.Add(r);
        _anchorRow = 0;
        _cursorRow = _editor.Count - 1;
        _anchorColumn = 0;
        _cursorColumn = _editor.Columns.Count - 1;
        Paint();
        SelectionChanged?.Invoke();
    }

    // ------------------------------------------------------------------ building and painting

    /// <summary>Redraws from the editor: rebuilds rows when the segments or columns changed, otherwise updates texts.</summary>
    public void Refresh()
    {
        var columns = _editor.Columns;
        string structure = _editor.Count + "|" + string.Join("\u001f", columns.Select(c => c.Title));
        if (structure != _structure)
        {
            _structure = structure;
            CancelEdit();
            while (_widths.Count < columns.Count) _widths.Add(DefaultWidth(columns[_widths.Count]));
            if (_widths.Count > columns.Count) _widths.RemoveRange(columns.Count, _widths.Count - columns.Count);
            BuildHeader(columns);
            BuildRows(columns);
        }
        _cursorRow = Math.Clamp(_cursorRow, 0, _editor.Count - 1);
        _anchorRow = Math.Clamp(_anchorRow, 0, _editor.Count - 1);
        _cursorColumn = Math.Clamp(_cursorColumn, 0, columns.Count - 1);
        _anchorColumn = Math.Clamp(_anchorColumn, 0, columns.Count - 1);
        _selected.RemoveWhere(r => r >= _editor.Count);
        if (_selected.Count == 0) _selected.Add(_cursorRow);
        UpdateTexts(columns);
        Paint();
    }

    private static double DefaultWidth(EditorColumn c) => c.Kind switch
    {
        EditorColumnKind.Group => 130,
        EditorColumnKind.Name => 210,
        _ => 108,
    };

    private ColumnDefinitions Definitions()
    {
        var defs = new ColumnDefinitions { new(HandleWidth, GridUnitType.Pixel), new(IconWidth, GridUnitType.Pixel) };
        foreach (double w in _widths) defs.Add(new ColumnDefinition(w, GridUnitType.Pixel));
        defs.Add(new ColumnDefinition(1, GridUnitType.Star));
        return defs;
    }

    private static string Subtitle(EditorColumn c) => c.Kind switch
    {
        EditorColumnKind.Group => "subsplit section",
        EditorColumnKind.Name => "",
        EditorColumnKind.SplitTime => "cumulative",
        EditorColumnKind.SegmentTime => "segment only",
        EditorColumnKind.BestSegment => "segment only · gold",
        _ => "comparison",
    };

    private void BuildHeader(IReadOnlyList<EditorColumn> columns)
    {
        _header.Children.Clear();
        _header.ColumnDefinitions = Definitions();
        _header.Children.Add(Place(new TextBlock { Text = "", }, 0));
        var iconHead = new TextBlock { Text = "Icon", FontSize = 11, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        _header.Children.Add(Place(iconHead, 1));
        for (int i = 0; i < columns.Count; i++)
        {
            int index = i;
            var c = columns[i];
            var title = new TextBlock
            {
                Text = c.Title, FontWeight = FontWeight.SemiBold, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = c.Kind == EditorColumnKind.BestSegment ? Gold : Ui.Text,
            };
            var sub = new TextBlock { Text = Subtitle(c), FontSize = 10, Foreground = Ui.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
            var stack = new StackPanel
            {
                Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0),
                HorizontalAlignment = c.IsTime ? HorizontalAlignment.Right : HorizontalAlignment.Left, Children = { title, sub },
            };
            var cell = new Border
            {
                Child = stack, Background = c.IsTime && !c.IsCumulative ? DurationTint : Brushes.Transparent,
                BorderBrush = Line, BorderThickness = new Thickness(0, 0, 1, 0),
            };
            ToolTip.SetTip(cell, c.Kind switch
            {
                EditorColumnKind.SplitTime => "Personal Best split time: the running total at the end of this segment.",
                EditorColumnKind.SegmentTime => "Personal Best segment time: this segment alone. Editing it moves the later PB splits with it.",
                EditorColumnKind.BestSegment => "Best segment (gold): the fastest time ever for this segment alone. Used for Sum of Best.",
                EditorColumnKind.Group => "Consecutive segments with the same group form a subsplit section (LiveSplit's -Name / {Group}Name notation).",
                EditorColumnKind.Comparison => $"Custom comparison \"{c.Comparison}\": split times (running totals).",
                _ => "Segment name",
            });
            cell.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed) return;
                Focus();
                _selected.Clear();
                for (int r = 0; r < _editor.Count; r++) _selected.Add(r);
                _anchorRow = 0;
                _cursorRow = _editor.Count - 1;
                if ((e.KeyModifiers & KeyModifiers.Shift) == 0) _anchorColumn = index;
                _cursorColumn = index;
                Paint();
                SelectionChanged?.Invoke();
                e.Handled = true;
            };
            _header.Children.Add(Place(cell, i + 2));
            var grip = new Border
            {
                Width = 7, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right, Cursor = new Cursor(StandardCursorType.SizeWestEast),
            };
            ToolTip.SetTip(grip, "Drag to resize the column");
            double startX = 0, startWidth = 0;
            grip.PointerPressed += (_, e) =>
            {
                startX = e.GetPosition(_header).X;
                startWidth = _widths[index];
                e.Pointer.Capture(grip);
                e.Handled = true;
            };
            grip.PointerMoved += (_, e) =>
            {
                if (e.Pointer.Captured != grip) return;
                ResizeColumn(index, startWidth + e.GetPosition(_header).X - startX);
            };
            grip.PointerReleased += (_, e) => e.Pointer.Capture(null);
            _header.Children.Add(Place(grip, i + 2));
        }
    }

    /// <summary>Sets a column's width (at least <see cref="MinColumnWidth"/>) in the header and every row.</summary>
    internal void ResizeColumn(int column, double width)
    {
        _widths[column] = Math.Max(MinColumnWidth, Math.Round(width));
        var def = new GridLength(_widths[column], GridUnitType.Pixel);
        _header.ColumnDefinitions[column + 2].Width = def;
        foreach (var row in _rows) row.Grid.ColumnDefinitions[column + 2].Width = def;
    }

    private static T Place<T>(T control, int column) where T : Control
    {
        Grid.SetColumn(control, column);
        return control;
    }

    private void BuildRows(IReadOnlyList<EditorColumn> columns)
    {
        _body.Children.Clear();
        _rows.Clear();
        for (int r = 0; r < _editor.Count; r++)
        {
            int row = r;
            var grid = new Grid { Height = RowHeight, ColumnDefinitions = Definitions(), Background = r % 2 == 0 ? RowA : RowB };
            var handle = new Border
            {
                Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeNorthSouth),
                Child = new TextBlock { Text = "⋮⋮", FontSize = 11, Foreground = Ui.Muted, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            ToolTip.SetTip(handle, "Drag to move the selected segments (Alt+Up / Alt+Down)");
            handle.PointerPressed += (_, e) => HandlePressed(row, e);
            handle.PointerMoved += (_, e) => HandleMoved(e);
            handle.PointerReleased += (_, e) => HandleReleased(e);
            grid.Children.Add(Place(handle, 0));
            var image = new Image { Width = 18, Height = 18, Stretch = Stretch.Uniform };
            var iconCell = new Border { Background = Brushes.Transparent, Child = image, Cursor = new Cursor(StandardCursorType.Hand) };
            ToolTip.SetTip(iconCell, "Segment icon: click to choose or remove");
            iconCell.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(iconCell).Properties.IsLeftButtonPressed) return;
                Focus();
                if (!_selected.Contains(row)) Select(row, _cursorColumn);
                IconRequested?.Invoke(row, iconCell);
                e.Handled = true;
            };
            grid.Children.Add(Place(iconCell, 1));
            var cells = new List<(Border, TextBlock)>();
            for (int c = 0; c < columns.Count; c++)
            {
                int column = c;
                var text = new TextBlock
                {
                    VerticalAlignment = VerticalAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = columns[c].IsTime ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    FontFamily = columns[c].IsTime ? Branding.MonoFont : FontFamily.Default,
                };
                var cell = new Border { Child = text, Padding = new Thickness(6, 0), BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent };
                cell.PointerPressed += (_, e) => CellPressed(row, column, e);
                cell.DoubleTapped += (_, _) => BeginEdit(null);
                grid.Children.Add(Place(cell, c + 2));
                cells.Add((cell, text));
            }
            _rows.Add(new RowView { Grid = grid, Handle = handle, Icon = image, Cells = cells });
            _body.Children.Add(grid);
        }
    }

    private void UpdateTexts(IReadOnlyList<EditorColumn> columns)
    {
        var outOfOrder = _editor.OutOfOrder(_editor.Method).ToHashSet();
        for (int r = 0; r < _rows.Count; r++)
        {
            var view = _rows[r];
            view.Icon.Source = _iconFor(_editor.Icon(r));
            for (int c = 0; c < columns.Count; c++)
            {
                var col = columns[c];
                var (_, text) = view.Cells[c];
                if (col.Kind == EditorColumnKind.Group)
                {
                    string group = _editor.Group(r);
                    bool continues = r > 0 && group.Length > 0 && _editor.Group(r - 1) == group;
                    text.Text = group;
                    text.Foreground = continues ? Ui.Muted : Ui.Secondary;
                    continue;
                }
                if (col.Kind == EditorColumnKind.Name)
                {
                    text.Text = _editor.Name(r);
                    text.Foreground = Ui.Text;
                    continue;
                }
                var value = _editor.Get(r, col);
                text.Text = value is null ? "—" : TimeText.Format(value);
                text.Foreground = value is null ? Ui.Muted
                    : col.Kind is EditorColumnKind.SplitTime or EditorColumnKind.SegmentTime && outOfOrder.Contains(r) ? Ui.Warning
                    : col.Kind == EditorColumnKind.BestSegment ? Gold
                    : col.IsCumulative ? Ui.Text : Ui.Secondary;
                ToolTip.SetTip(view.Cells[c].Cell, value is null ? "No time (missing)" : TimeText.Format(value, exact: true));
            }
        }
    }

    private void Paint()
    {
        var columns = _editor.Columns;
        var (first, last) = ColumnRange;
        for (int r = 0; r < _rows.Count; r++)
        {
            bool rowSelected = _selected.Contains(r);
            _rows[r].Handle.Background = rowSelected ? SelectedCell : Brushes.Transparent;
            for (int c = 0; c < _rows[r].Cells.Count; c++)
            {
                var cell = _rows[r].Cells[c].Cell;
                bool selected = rowSelected && c >= first && c <= last;
                cell.Background = selected ? SelectedCell : columns[c].IsTime && !columns[c].IsCumulative ? DurationTint : Brushes.Transparent;
                cell.BorderBrush = r == _cursorRow && c == _cursorColumn ? DropLine : Brushes.Transparent;
            }
        }
    }

    private void BringIntoView(int row, int column)
    {
        if (row < 0 || row >= _rows.Count) return;
        double top = row * RowHeight, viewport = _bodyScroll.Viewport.Height;
        double y = _bodyScroll.Offset.Y;
        if (top < y) y = top;
        else if (viewport > 0 && top + RowHeight > y + viewport) y = top + RowHeight - viewport;
        // The first column also brings the drag handle and icon into view.
        double left = column == 0 ? 0 : HandleWidth + IconWidth + _widths.Take(column).Sum(), width = column < _widths.Count ? _widths[column] : 0, viewW = _bodyScroll.Viewport.Width;
        double x = _bodyScroll.Offset.X;
        if (left < x) x = left;
        else if (viewW > 0 && left + width > x + viewW) x = left + width - viewW;
        _bodyScroll.Offset = new Vector(Math.Max(0, x), Math.Max(0, y));
    }

    // ------------------------------------------------------------------ pointer

    private void CellPressed(int row, int column, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (_box is not null && (row != _editRow || column != _editColumn) && !Commit()) { e.Handled = true; return; }
        if (_box is not null) return; // clicks inside the edited cell go to the text box
        Focus();
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0, ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        if (point.Properties.IsRightButtonPressed)
        {
            if (!(_selected.Contains(row) && column >= ColumnRange.First && column <= ColumnRange.Last)) Select(row, column);
            return; // the context menu opens on release
        }
        if (point.Properties.IsLeftButtonPressed) Select(row, column, extend: shift, toggle: ctrl && !shift);
        e.Handled = true;
    }

    private void HandlePressed(int row, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (_box is not null && !Commit()) return;
        Focus();
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0, ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        if (ctrl) Select(row, _cursorColumn, toggle: true);
        else if (shift) Select(row, _cursorColumn, extend: true);
        else if (!_selected.Contains(row)) Select(row, _cursorColumn);
        _drag = (row, e.GetPosition(_body).Y, false, e.Pointer);
        e.Pointer.Capture(_rows[row].Handle);
        e.Handled = true;
    }

    private void HandleMoved(PointerEventArgs e)
    {
        if (_drag is not { } d || e.Pointer != d.Pointer) return;
        double y = e.GetPosition(_body).Y;
        if (!d.Moved && Math.Abs(y - d.StartY) < 4) return;
        _drag = d with { Moved = true };
        int slot = DropSlot(y);
        _dropIndicator.IsVisible = true;
        _dropIndicator.Width = Math.Max(_body.Bounds.Width, 200);
        Canvas.SetTop(_dropIndicator, slot * RowHeight - 1);
    }

    private void HandleReleased(PointerReleasedEventArgs e)
    {
        if (_drag is not { } d || e.Pointer != d.Pointer) return;
        _drag = null;
        _dropIndicator.IsVisible = false;
        e.Pointer.Capture(null);
        if (d.Moved) DropAt(DropSlot(e.GetPosition(_body).Y));
    }

    private int DropSlot(double y) => Math.Clamp((int)Math.Round(y / RowHeight), 0, _editor.Count);

    /// <summary>Moves the selected rows so they sit before row slot <paramref name="slot"/> (0…Count), as a drop does.</summary>
    internal void DropAt(int slot)
    {
        var rows = _selected.ToList();
        int target = slot - rows.Count(r => r < slot);
        if (_editor.Move(rows, target) is { } error) { Status?.Invoke(error, true); return; }
        SelectRows(Enumerable.Range(target, rows.Count));
    }

    // ------------------------------------------------------------------ keyboard

    private void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (_box is not null || string.IsNullOrEmpty(e.Text) || e.Text.Any(char.IsControl)) return;
        BeginEdit(e.Text);
        e.Handled = true;
    }

    internal void HandleKey(Key key, KeyModifiers modifiers) => OnKeyDown(this, new KeyEventArgs { Key = key, KeyModifiers = modifiers, RoutedEvent = KeyDownEvent });

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_box is not null) return; // the text box handles its own keys
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0, ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0, alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
        int lastRow = _editor.Count - 1, lastColumn = _editor.Columns.Count - 1;
        bool handled = true;
        switch (e.Key)
        {
            case Key.Up when alt: Command?.Invoke("moveup"); break;
            case Key.Down when alt: Command?.Invoke("movedown"); break;
            case Key.Up: Select(_cursorRow - 1, _cursorColumn, extend: shift); break;
            case Key.Down: Select(_cursorRow + 1, _cursorColumn, extend: shift); break;
            case Key.Left: Select(_cursorRow, _cursorColumn - 1, extend: shift); break;
            case Key.Right: Select(_cursorRow, _cursorColumn + 1, extend: shift); break;
            case Key.Home: Select(ctrl ? 0 : _cursorRow, 0, extend: shift); break;
            case Key.End: Select(ctrl ? lastRow : _cursorRow, lastColumn, extend: shift); break;
            case Key.PageUp: Select(_cursorRow - PageRows(), _cursorColumn, extend: shift); break;
            case Key.PageDown: Select(_cursorRow + PageRows(), _cursorColumn, extend: shift); break;
            case Key.Tab when !shift && !(_cursorRow == lastRow && _cursorColumn == lastColumn):
                if (_cursorColumn < lastColumn) Select(_cursorRow, _cursorColumn + 1); else Select(_cursorRow + 1, 0);
                break;
            case Key.Tab when shift && !(_cursorRow == 0 && _cursorColumn == 0):
                if (_cursorColumn > 0) Select(_cursorRow, _cursorColumn - 1); else Select(_cursorRow - 1, lastColumn);
                break;
            case Key.Enter or Key.F2: BeginEdit(null); break;
            case Key.Delete when ctrl: Command?.Invoke("remove"); break;
            case Key.Delete or Key.Back: ClearSelection(); break;
            case Key.Insert: Command?.Invoke(shift ? "insertabove" : "insertbelow"); break;
            case Key.A when ctrl: SelectAll(); break;
            case Key.C when ctrl: Command?.Invoke("copy"); break;
            case Key.X when ctrl: Command?.Invoke("cut"); break;
            case Key.V when ctrl: Command?.Invoke("paste"); break;
            case Key.Z when ctrl && shift: Command?.Invoke("redo"); break;
            case Key.Z when ctrl: Command?.Invoke("undo"); break;
            case Key.Y when ctrl: Command?.Invoke("redo"); break;
            default: handled = false; break;
        }
        if (handled) e.Handled = true;
    }

    private int PageRows() => Math.Max(1, (int)(_bodyScroll.Viewport.Height / RowHeight) - 1);

    internal void ClearSelection()
    {
        if (_editor.Clear(SelectedCells()) is { } error) Status?.Invoke(error, true);
    }

    // ------------------------------------------------------------------ in-place editing

    /// <summary>Edits the cursor cell; <paramref name="typed"/> replaces its text (typing starts editing).</summary>
    internal void BeginEdit(string? typed)
    {
        if (_box is not null || _rows.Count == 0) return;
        _editRow = _cursorRow;
        _editColumn = _cursorColumn;
        var column = _editor.Columns[_editColumn];
        var cell = _rows[_editRow].Cells[_editColumn].Cell;
        var box = new TextBox
        {
            Text = typed ?? _editor.Text(_editRow, column, exact: true),
            FontFamily = column.IsTime ? Branding.MonoFont : FontFamily.Default,
            TextAlignment = column.IsTime ? TextAlignment.Right : TextAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            Height = RowHeight,
        }.Classes("cell");
        if (column.IsTime) ToolTip.SetTip(box, TimeText.Help);
        box.KeyDown += BoxKeyDown;
        box.LostFocus += (_, _) => { if (_box == box && !_committing) Commit(cancelOnError: true); };
        cell.Padding = new Thickness(0);
        cell.Child = box;
        _box = box;
        void FocusBox()
        {
            if (_box != box) return;
            box.Focus(NavigationMethod.Tab);
            if (typed is null) box.SelectAll(); else { box.ClearSelection(); box.CaretIndex = box.Text?.Length ?? 0; }
        }
        FocusBox();
        Avalonia.Threading.Dispatcher.UIThread.Post(FocusBox, Avalonia.Threading.DispatcherPriority.Loaded);
        Status?.Invoke(column.IsTime ? "Editing: " + TimeText.Help + " Enter saves, Escape cancels." : "Editing. Enter saves, Escape cancels.", false);
    }

    private void BoxKeyDown(object? sender, KeyEventArgs e)
    {
        bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
        switch (e.Key)
        {
            case Key.Enter:
                if (Commit()) Select(_cursorRow + (shift ? -1 : 1), _cursorColumn);
                e.Handled = true;
                break;
            case Key.Tab:
                if (Commit())
                {
                    if (shift) Select(_cursorRow, _cursorColumn - 1); else Select(_cursorRow, _cursorColumn + 1);
                }
                e.Handled = true;
                break;
            case Key.Escape:
                CancelEdit();
                Focus();
                e.Handled = true;
                break;
            case Key.Up or Key.Down when !shift:
                if (Commit()) Select(_cursorRow + (e.Key == Key.Up ? -1 : 1), _cursorColumn);
                e.Handled = true;
                break;
        }
    }

    /// <summary>Commits the edited cell. On an invalid value the text box stays open (or is closed with <paramref name="cancelOnError"/>).</summary>
    internal bool Commit(bool cancelOnError = false)
    {
        if (_box is not { } box) return true;
        _committing = true;
        try
        {
            string text = box.Text ?? "";
            int row = _editRow, column = _editColumn;
            var col = _editor.Columns[column];
            CloseBox();
            string? error = _editor.SetTexts([(row, col, text)]);
            if (error is null)
            {
                Status?.Invoke(null, false);
                Focus();
                return true;
            }
            Status?.Invoke(error, true);
            if (cancelOnError) return false;
            _cursorRow = row;
            _cursorColumn = column;
            BeginEdit(text);
            if (_box is { } again) { again.Classes.Add("invalid"); again.BorderBrush = Ui.Warning; }
            Status?.Invoke(error, true);
            return false;
        }
        finally { _committing = false; }
    }

    internal void CancelEdit()
    {
        if (_box is null) return;
        CloseBox();
        Status?.Invoke(null, false);
    }

    private void CloseBox()
    {
        if (_box is null) return;
        var box = _box;
        _box = null;
        if (_editRow < _rows.Count && _editColumn < _rows[_editRow].Cells.Count)
        {
            var (cell, text) = _rows[_editRow].Cells[_editColumn];
            cell.Child = text;
            cell.Padding = new Thickness(6, 0);
        }
        box.KeyDown -= BoxKeyDown;
    }
}
