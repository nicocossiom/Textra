using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Textra.Engine;
using Markdig.Extensions.Tables;
using Markdig.Syntax;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    private const int TableVirtualizationThreshold = 16;
    private static readonly IBrush TableHighlightBrush = new ImmutableSolidColorBrush(Color.FromArgb(48, 65, 145, 225));
    private sealed record Cell(int Row, int Column, int Rows, int Columns, BlockSlot TableSlot, int RowSpan, int ColumnSpan);

    private sealed class TableBand
    {
        internal int StartRow;
        internal int RowCount;
        internal int FirstField;
        internal int FieldCount;
        internal double Top;
        internal double EstimatedHeight;
        internal double Height;
        internal bool HasMeasuredHeight;
        internal Control? Control;
        internal List<(Control Target, string Key, bool IsBackground)>? Themed;
    }

    private sealed class VirtualTableState
    {
        internal required Table Table;
        internal required List<List<Tables.Span>> LayoutRows;
        internal required int Columns;
        internal required int[] ColumnWeights;
        internal required int StartOffset;
        internal required List<TableBand> Bands;
        internal readonly List<TableBand> RealizedBands = [];
        internal VirtualTablePanel? Panel;
        internal Border? Highlight;
        internal bool HighlightIsRow;
        internal int HighlightRow;
        internal int HighlightCol;
        internal bool MenuOpen;
        internal int MenuRow = -1;
        internal double TotalHeight;
        internal int RowCount => LayoutRows.Count;

        internal TableBand BandForRow(int row)
        {
            row = Math.Clamp(row, 0, Math.Max(0, RowCount - 1));
            int lo = 0, hi = Bands.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) >>> 1;
                var b = Bands[mid];
                if (b.StartRow + b.RowCount - 1 < row) lo = mid + 1;
                else hi = mid;
            }
            return Bands[lo];
        }

        internal int FindBandIndexAtY(double y)
        {
            if (Bands.Count == 0) return 0;
            int lo = 0, hi = Bands.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) >>> 1;
                var b = Bands[mid];
                if (b.Top + b.Height < y) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        internal int FindRowAtY(double y)
        {
            if (Bands.Count == 0) return 0;
            var band = Bands[FindBandIndexAtY(Math.Max(0, y))];
            if (band.RowCount <= 1 || band.Height <= 0) return band.StartRow;
            int offset = (int)Math.Floor((y - band.Top) / (band.Height / band.RowCount));
            return band.StartRow + Math.Clamp(offset, 0, band.RowCount - 1);
        }

        internal (double Top, double Height) RowBounds(int row)
        {
            var band = BandForRow(row);
            if (band.RowCount <= 1) return (band.Top, band.Height);
            double single = band.Height / band.RowCount;
            return (band.Top + (row - band.StartRow) * single, single);
        }

        internal (double Left, double Width) ColumnBounds(int column, double totalWidth)
        {
            double sum = 0;
            for (int i = 0; i < Columns; i++) sum += Math.Max(8, ColumnWeights[i]);
            if (sum <= 0 || totalWidth <= 0) return (0, 0);
            double left = 0;
            for (int i = 0; i < column; i++) left += totalWidth * Math.Max(8, ColumnWeights[i]) / sum;
            return (left, totalWidth * Math.Max(8, ColumnWeights[column]) / sum);
        }

        internal int FindColumnAtX(double x, double totalWidth)
        {
            double sum = 0;
            for (int i = 0; i < Columns; i++) sum += Math.Max(8, ColumnWeights[i]);
            if (sum <= 0 || totalWidth <= 0) return 0;
            double left = 0;
            for (int i = 0; i < Columns - 1; i++)
            {
                double w = totalWidth * Math.Max(8, ColumnWeights[i]) / sum;
                if (x < left + w) return i;
                left += w;
            }
            return Columns - 1;
        }

        internal void RecomputePositions()
        {
            double y = 0;
            for (int i = 0; i < Bands.Count; i++)
            {
                Bands[i].Top = y;
                y += Bands[i].Height;
            }
            TotalHeight = y;
        }
    }

    private sealed class VirtualTablePanel(NativeVisualEditor owner, BlockSlot slot, VirtualTableState state) : Panel
    {
        internal double LastWidth { get; private set; } = owner._page.LastAvailableWidth > 0 ? owner._page.LastAvailableWidth : 760;

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsFinite(availableSize.Width) && availableSize.Width > 0 ? availableSize.Width : LastWidth;
            if (!double.IsFinite(width) || width <= 0) width = 760;
            if (Math.Abs(width - LastWidth) > 2)
            {
                LastWidth = width;
                owner.EstimateAllTableBands(state, width);
            }
            var constraint = new Size(width, double.PositiveInfinity);
            double viewTop = owner.Offset.Y - owner._page.Margin.Top;
            bool compensateInsideTable = slot.Top + slot.Height > viewTop;
            double localViewTop = viewTop - (slot.Top + 18);
            double y = 0;
            double aboveDelta = 0;
            for (int i = 0; i < state.Bands.Count; i++)
            {
                var band = state.Bands[i];
                band.Top = y;
                if (band.Control is { } control)
                {
                    double oldHeight = band.Height;
                    bool wasAbove = compensateInsideTable && band.HasMeasuredHeight && y + oldHeight <= localViewTop;
                    control.Measure(constraint);
                    double measured = control.DesiredSize.Height;
                    if (measured > 0 || !band.HasMeasuredHeight)
                    {
                        band.Height = measured;
                        band.HasMeasuredHeight = true;
                        if (wasAbove && Math.Abs(measured - oldHeight) > 0.5)
                            aboveDelta += measured - oldHeight;
                    }
                }
                y += band.Height;
            }
            state.TotalHeight = y;
            if (state.Highlight is { IsVisible: true } hl)
                hl.Measure(new Size(width, y));
            if (Math.Abs(aboveDelta) > 0.5 && !owner._adjustingScroll && owner.Offset.Y > 0)
                owner.QueueScrollAnchorAdjustment(aboveDelta);
            return new Size(width, y);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double width = finalSize.Width;
            double y = 0;
            for (int i = 0; i < state.Bands.Count; i++)
            {
                var band = state.Bands[i];
                band.Top = y;
                if (band.Control is { } control)
                {
                    double h = band.HasMeasuredHeight ? band.Height : control.DesiredSize.Height;
                    band.Height = h;
                    control.Arrange(new Rect(0, y, width, h));
                }
                y += band.Height;
            }
            state.TotalHeight = y;
            if (state.Highlight is { IsVisible: true } hl)
            {
                if (state.HighlightIsRow)
                {
                    var (top, height) = state.RowBounds(state.HighlightRow);
                    hl.Arrange(new Rect(0, top, width, height));
                }
                else
                {
                    var (left, colWidth) = state.ColumnBounds(state.HighlightCol, width);
                    hl.Arrange(new Rect(left, 0, colWidth, y));
                }
            }
            return new Size(width, Math.Max(finalSize.Height, y));
        }
    }

    private VirtualTableState BuildVirtualTableState(Table table, List<List<Tables.Span>> rows, int columns,
        int[] columnWeights, int startOffset, int[] rowFieldStart, int[] rowFieldEnd, double width)
    {
        var bands = new List<TableBand>(rows.Count);
        int rowCursor = 0;
        while (rowCursor < rows.Count)
        {
            int bandStart = rowCursor;
            int bandEnd = rowCursor;
            for (int r = bandStart; r <= bandEnd && r < rows.Count; r++)
                foreach (var span in rows[r])
                    bandEnd = Math.Max(bandEnd, Math.Min(rows.Count - 1, r + span.Rows - 1));
            int firstF = rowFieldStart[bandStart];
            int lastF = rowFieldEnd[bandEnd];
            bands.Add(new TableBand
            {
                StartRow = bandStart,
                RowCount = bandEnd - bandStart + 1,
                FirstField = firstF,
                FieldCount = lastF - firstF
            });
            rowCursor = bandEnd + 1;
        }
        var state = new VirtualTableState
        {
            Table = table,
            LayoutRows = rows,
            Columns = columns,
            ColumnWeights = columnWeights,
            StartOffset = startOffset,
            Bands = bands
        };
        EstimateAllTableBands(state, width);
        return state;
    }

    private double EstimateTableBandHeight(VirtualTableState state, TableBand band, double width)
    {
        double fontSize = SizeFor("cell");
        double lineHeight = fontSize * 1.5;
        double minRowHeight = fontSize * 1.4 + 14;
        double sumWeight = 0;
        for (int i = 0; i < state.Columns; i++) sumWeight += Math.Max(8, state.ColumnWeights[i]);
        double total = 0;
        int fieldIdx = band.FirstField;
        int bandEndField = band.FirstField + band.FieldCount;
        for (int r = band.StartRow; r < band.StartRow + band.RowCount; r++)
        {
            double rowH = minRowHeight;
            foreach (var span in state.LayoutRows[r])
            {
                while (fieldIdx < bandEndField &&
                    (_fields[fieldIdx].Cell is not { } c || c.Row < r || (c.Row == r && c.Column < span.Column)))
                    fieldIdx++;
                if (fieldIdx < bandEndField && _fields[fieldIdx].Cell is { } cm && cm.Row == r && cm.Column == span.Column)
                {
                    var text = _fields[fieldIdx].Model.Text;
                    if (text.Length > 0 && sumWeight > 0)
                    {
                        double spanWeight = 0;
                        for (int k = 0; k < span.Columns && span.Column + k < state.Columns; k++)
                            spanWeight += Math.Max(8, state.ColumnWeights[span.Column + k]);
                        double colWidth = Math.Max(40, width * spanWeight / sumWeight - 20);
                        double charsPerLine = Math.Max(6, colWidth / (fontSize * 0.56));
                        int lines = 0;
                        int pos = 0;
                        while (pos <= text.Length)
                        {
                            int nl = text.IndexOf('\n', pos);
                            int len = (nl < 0 ? text.Length : nl) - pos;
                            lines += Math.Max(1, (int)Math.Ceiling(len / charsPerLine));
                            if (nl < 0) break;
                            pos = nl + 1;
                        }
                        if (span.Rows == 1)
                            rowH = Math.Max(rowH, lines * lineHeight + 14);
                    }
                    fieldIdx++;
                }
            }
            total += rowH;
        }
        return total;
    }

    private void EstimateAllTableBands(VirtualTableState state, double width)
    {
        for (int i = 0; i < state.Bands.Count; i++)
        {
            var band = state.Bands[i];
            if (band.Control != null) continue;
            band.HasMeasuredHeight = false;
            band.Height = band.EstimatedHeight = EstimateTableBandHeight(state, band, width);
        }
        state.RecomputePositions();
    }

    private bool IsBandPinned(BlockSlot slot, VirtualTableState vt, TableBand band)
    {
        if (vt.MenuOpen && vt.MenuRow >= band.StartRow && vt.MenuRow < band.StartRow + band.RowCount) return true;
        if (_current != null && _current.Slot == slot && _current.Cell is { } cur &&
            cur.Row >= band.StartRow && cur.Row < band.StartRow + band.RowCount) return true;
        if (band.Control?.IsKeyboardFocusWithin == true) return true;
        if (_dragging && _startSelection is { } s && s.Field >= band.FirstField && s.Field < band.FirstField + band.FieldCount) return true;
        return false;
    }

    private void RealizeTableBand(BlockSlot slot, VirtualTableState vt, TableBand band)
    {
        if (band.Control != null || vt.Panel == null) return;
        var savedSlot = _realizingSlot;
        var savedBand = _realizingBand;
        var savedCursor = _realizeCursor;
        _realizingSlot = slot;
        _realizingBand = band;
        _realizeCursor = band.FirstField;
        Grid grid;
        try
        {
            grid = new Grid();
            for (int i = 0; i < vt.Columns; i++)
                grid.ColumnDefinitions.Add(new(new GridLength(Math.Max(8, vt.ColumnWeights[i]), GridUnitType.Star)));
            for (int i = 0; i < band.RowCount; i++)
                grid.RowDefinitions.Add(new(GridLength.Auto));
            var borders = new List<Control>(band.RowCount * vt.Columns);
            for (int r = band.StartRow; r < band.StartRow + band.RowCount; r++)
            {
                foreach (var span in vt.LayoutRows[r])
                {
                    var c = span.Column;
                    var before = _realizeCursor;
                    Control? child = span.Cell != null ? Draw(span.Cell, "cell", vt.StartOffset) : null;
                    if (_realizeCursor == before && _realizeCursor < _fields.Count &&
                        _fields[_realizeCursor].Cell is { } cm && cm.Row == r && cm.Column == c && cm.TableSlot == slot)
                    {
                        child = BindNextField();
                    }
                    var border = Frame(child ?? new Border(), "Line", new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1));
                    if (r == 0) ApplyThemeBackground(border, "Raised");
                    Grid.SetRow(border, r - band.StartRow);
                    Grid.SetColumn(border, c);
                    Grid.SetColumnSpan(border, span.Columns);
                    Grid.SetRowSpan(border, span.Rows);
                    borders.Add(border);
                }
            }
            grid.Children.AddRange(borders);
        }
        finally
        {
            _realizingSlot = savedSlot;
            _realizingBand = savedBand;
            _realizeCursor = savedCursor;
        }
        band.Control = grid;
        int insertAt = 0;
        while (insertAt < vt.RealizedBands.Count && vt.RealizedBands[insertAt].StartRow < band.StartRow)
            insertAt++;
        vt.RealizedBands.Insert(insertAt, band);
        // Keep the highlight overlay as the last child of VirtualTablePanel.
        vt.Panel.Children.Insert(insertAt, grid);
    }

    private void UnrealizeTableBand(VirtualTableState vt, TableBand band)
    {
        if (band.Control == null) return;
        for (int i = 0; i < band.FieldCount; i++)
        {
            int idx = band.FirstField + i;
            if (idx < 0 || idx >= _fields.Count) continue;
            var f = _fields[idx];
            if (f.Box is { } box)
            {
                f.SelectionStart = box.SelectionStart;
                f.SelectionEnd = box.SelectionEnd;
                f.CaretIndex = box.CaretIndex;
                box.Editor = null;
                box.FieldHandle = null;
                f.Box = null;
            }
            f.Expand = f.Zoom = f.FocusChanged = f.SelectionUpdated = f.RefreshTheme = null;
            f.RefreshDrawing = null;
            f.CaptionLabel = null;
        }
        vt.Panel?.Children.Remove(band.Control);
        band.Control = null;
        band.Themed = null;
        vt.RealizedBands.Remove(band);
    }

    private void UnrealizeTable(VirtualTableState vt)
    {
        for (int i = vt.RealizedBands.Count - 1; i >= 0; i--)
            UnrealizeTableBand(vt, vt.RealizedBands[i]);
        vt.Panel?.Children.Clear();
        vt.Panel = null;
        vt.Highlight = null;
        vt.MenuOpen = false;
        vt.MenuRow = -1;
    }

    private (bool Changed, double AboveDelta) SyncTableViewport(BlockSlot slot, VirtualTableState vt, double viewTop, double viewHeight, bool initial)
    {
        if (vt.Panel == null || vt.Bands.Count == 0) return (false, 0);
        double tableTopInDoc = slot.Top + 18;
        double localViewTop = viewTop - tableTopInDoc;
        double localRealizeTop = Math.Max(0, localViewTop - OverscanPixels);
        double localRealizeBottom = localViewTop + viewHeight + OverscanPixels;
        double localKeepTop = localViewTop - RecycleMarginPixels;
        double localKeepBottom = localViewTop + viewHeight + RecycleMarginPixels;
        bool compensateInsideTable = slot.Top + slot.Height > viewTop;

        bool changed = false;
        double aboveDelta = 0;
        double width = vt.Panel.LastWidth > 0 ? vt.Panel.LastWidth : (_page.LastAvailableWidth > 0 ? _page.LastAvailableWidth : 760);
        var constraint = new Size(width, double.PositiveInfinity);

        if (localRealizeBottom >= 0 && localRealizeTop <= vt.TotalHeight)
        {
            int firstBand = vt.FindBandIndexAtY(localRealizeTop);
            for (int i = firstBand; i < vt.Bands.Count; i++)
            {
                var band = vt.Bands[i];
                if (band.Top > localRealizeBottom) break;
                if (band.Control == null)
                {
                    double oldHeight = band.Height;
                    bool strictlyAbove = !initial && compensateInsideTable && band.Top + oldHeight <= localViewTop;
                    RealizeTableBand(slot, vt, band);
                    changed = true;
                    if (strictlyAbove && band.Control != null && Bounds.Width > 0)
                    {
                        band.Control.Measure(constraint);
                        double measured = band.Control.DesiredSize.Height;
                        if (measured > 0)
                        {
                            band.Height = measured;
                            band.HasMeasuredHeight = true;
                            aboveDelta += measured - oldHeight;
                        }
                    }
                }
            }
        }

        if (initial && _slots.Count > 0 && _slots[0] == slot && vt.Bands[0].Control == null)
        {
            RealizeTableBand(slot, vt, vt.Bands[0]);
            changed = true;
        }

        if (!initial && vt.RealizedBands.Count > 0)
        {
            for (int i = vt.RealizedBands.Count - 1; i >= 0; i--)
            {
                var band = vt.RealizedBands[i];
                if (band.Top + band.Height < localKeepTop || band.Top > localKeepBottom)
                {
                    if (!IsBandPinned(slot, vt, band))
                    {
                        UnrealizeTableBand(vt, band);
                        changed = true;
                    }
                }
            }
        }

        if (changed)
        {
            vt.RecomputePositions();
            slot.Height = 36 + vt.TotalHeight;
            vt.Panel.InvalidateMeasure();
        }
        return (changed, aboveDelta);
    }

    private void EnsureTableBandRealized(BlockSlot slot, VirtualTableState vt, int row, bool aroundViewport = false)
    {
        if (vt.Panel == null || vt.Bands.Count == 0) return;
        var target = vt.BandForRow(row);
        bool changed = false;
        if (target.Control == null)
        {
            RealizeTableBand(slot, vt, target);
            changed = true;
        }
        if (aroundViewport)
        {
            double viewHeight = Viewport.Height > 1 ? Viewport.Height : Bounds.Height > 1 ? Bounds.Height : 760;
            double top = Math.Max(0, target.Top - viewHeight * 0.5 - OverscanPixels);
            double bottom = target.Top + target.Height + viewHeight * 0.5 + OverscanPixels;
            int idx = vt.FindBandIndexAtY(top);
            for (int i = idx; i < vt.Bands.Count; i++)
            {
                var band = vt.Bands[i];
                if (band.Top > bottom) break;
                if (band.Control == null)
                {
                    RealizeTableBand(slot, vt, band);
                    changed = true;
                }
            }
        }
        if (changed)
        {
            vt.RecomputePositions();
            slot.Height = 36 + vt.TotalHeight;
            vt.Panel.InvalidateMeasure();
            _page.RecomputePositions();
            _page.InvalidateMeasure();
        }
    }

    private Field? FindTableField(BlockSlot slot, int? row = null, int? column = null)
    {
        int end = Math.Min(_fields.Count, slot.FirstField + slot.FieldCount);
        for (int i = slot.FirstField; i < end; i++)
        {
            var f = _fields[i];
            if (f.Cell is not { } c || c.TableSlot != slot) continue;
            if (row != null && c.Row != row.Value) continue;
            if (column != null && c.Column != column.Value) continue;
            return f;
        }
        return null;
    }

    private Control DrawVirtualTable(BlockSlot slot, VirtualTableState vt)
    {
        var chrome = new Grid { Background = Brushes.Transparent, Margin = new Thickness(-20, 0), ColumnDefinitions = new("20,*,20"), RowDefinitions = new("18,*,18") };
        var firstField = slot.FirstField;
        var handleId = firstField < _fields.Count ? _fields[firstField].Id : _nextFieldId;
        _realizeCursor = slot.FirstField + slot.FieldCount;
        var panel = new VirtualTablePanel(this, slot, vt);
        vt.Panel = panel;
        var highlight = new Border
        {
            Name = "TableHighlight" + handleId, IsHitTestVisible = false,
            IsVisible = false, Background = TableHighlightBrush
        };
        vt.Highlight = highlight;
        panel.Children.Add(highlight);
        Grid.SetColumn(panel, 1);
        Grid.SetRow(panel, 1);
        chrome.Children.Add(panel);

        var handles = new List<Button>();
        Button Handle(string type, string icon, string label, int col, int row)
        {
            var button = EditorControls.Tool(type + handleId, icon, L.Native("table." + label), () => { });
            button.Padding = default;
            button.MinHeight = 0;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.VerticalAlignment = VerticalAlignment.Stretch;
            button.Opacity = 0;
            Grid.SetRow(button, row);
            Grid.SetColumn(button, col);
            handles.Add(button);
            chrome.Children.Add(button);
            return button;
        }
        int clickedRow = 0;
        var addRow = Handle("TableAddRow", "+", "addRow", 1, 2);
        addRow.Click += (_, _) =>
        {
            var last = FindTableField(slot, row: vt.RowCount - 1) ?? FindTableField(slot);
            if (last != null) TableAction(last, "rowAfter");
        };
        var addColumn = Handle("TableAddColumn", "+", "addColumn", 2, 1);
        addColumn.AddHandler(PointerPressedEvent, (_, e) =>
        {
            clickedRow = vt.FindRowAtY(e.GetPosition(panel).Y);
        }, RoutingStrategies.Tunnel);
        addColumn.Click += (_, _) =>
        {
            var target = FindTableField(slot, row: clickedRow) ?? FindTableField(slot);
            if (target != null) TableAction(target, "appendColumn");
        };
        var rowMenu = Handle("TableRow", "⋮", "row", 0, 1);
        var columnMenu = Handle("TableColumn", "···", "column", 1, 0);
        var rowGlyph = new TextBlock { Text = "⋮", FontSize = 15, TextAlignment = TextAlignment.Center, Width = 20 };
        var columnGlyph = new TextBlock { Text = "···", FontSize = 15, TextAlignment = TextAlignment.Center, Width = 24 };
        rowMenu.Content = new Canvas { Children = { rowGlyph } };
        columnMenu.Content = new Canvas { Children = { columnGlyph } };
        foreach (var handle in handles)
        {
            handle.BorderThickness = default;
            handle.Background = Brushes.Transparent;
            handle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            handle.VerticalContentAlignment = VerticalAlignment.Stretch;
        }
        foreach (var plus in new[] { addColumn, addRow })
        {
            plus.HorizontalContentAlignment = HorizontalAlignment.Center;
            plus.VerticalContentAlignment = VerticalAlignment.Center;
        }

        int rowIndex = 0, colIndex = 0;
        double TableWidth() => panel.Bounds.Width > 0 ? panel.Bounds.Width : panel.LastWidth;
        void Position(double x, double y)
        {
            if (vt.MenuOpen) return;
            rowIndex = vt.FindRowAtY(y);
            colIndex = vt.FindColumnAtX(x, TableWidth());
            var (rowTop, rowHeight) = vt.RowBounds(rowIndex);
            var (colLeft, colWidth) = vt.ColumnBounds(colIndex, TableWidth());
            Canvas.SetTop(rowGlyph, rowTop + (rowHeight - 18) / 2);
            Canvas.SetLeft(columnGlyph, colLeft + (colWidth - 24) / 2);
        }
        void Highlight(bool row)
        {
            vt.HighlightIsRow = row;
            vt.HighlightRow = rowIndex;
            vt.HighlightCol = colIndex;
            Grid.SetRow(highlight, row ? rowIndex : 0);
            Grid.SetColumn(highlight, row ? 0 : colIndex);
            Grid.SetRowSpan(highlight, row ? 1 : vt.RowCount);
            Grid.SetColumnSpan(highlight, row ? vt.Columns : 1);
            highlight.IsVisible = true;
            panel.InvalidateArrange();
        }
        void Track(PointerEventArgs e)
        {
            if (vt.MenuOpen) return;
            var point = e.GetPosition(panel);
            Position(point.X, point.Y);
            if (point.X < 0 && point.Y >= 0 && point.Y < panel.Bounds.Height) Highlight(true);
            else if (point.Y < 0 && point.X >= 0 && point.X < panel.Bounds.Width) Highlight(false);
            else highlight.IsVisible = false;
        }
        void Show(bool row, string[] actions)
        {
            var target = row ? FindTableField(slot, row: rowIndex) : FindTableField(slot, column: colIndex);
            if (target == null) return;
            var menu = EditorControls.ToolbarMenu();
            foreach (var action in actions) menu.Items.Add(TableItem(target, action));
            vt.MenuOpen = true;
            vt.MenuRow = rowIndex;
            Highlight(row);
            menu.Closed += (_, _) =>
            {
                vt.MenuOpen = false;
                vt.MenuRow = -1;
                highlight.IsVisible = false;
                if (!chrome.IsPointerOver) foreach (var h in handles) h.Opacity = 0;
            };
            menu.ShowAt(row ? rowGlyph : columnGlyph);
        }
        rowMenu.Click += (_, _) => Show(true, RowActions);
        columnMenu.Click += (_, _) => Show(false, ColumnActions);
        chrome.AddHandler(PointerMovedEvent, (_, e) => Track(e), RoutingStrategies.Tunnel, true);
        chrome.AddHandler(PointerPressedEvent, (_, e) => Track(e), RoutingStrategies.Tunnel, true);
        chrome.PointerEntered += (_, e) =>
        {
            foreach (var h in handles) h.Opacity = 1;
            Track(e);
        };
        chrome.PointerExited += (_, _) =>
        {
            if (vt.MenuOpen) return;
            highlight.IsVisible = false;
            foreach (var h in handles) h.Opacity = 0;
        };
        return chrome;
    }

    // Keep literal and escaped pipes separate so editing a column never changes
    // the meaning of inline code or links in neighbouring cells.
    private static List<(int Start, int End)> CellRanges(string line)
    {
        var ranges = new List<(int, int)>();
        int start = 0;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\') { i++; continue; }
            if (line[i] != '|') continue;
            if (start > 0 || !string.IsNullOrWhiteSpace(line[..i])) ranges.Add((start, i));
            start = i + 1;
        }
        if (!string.IsNullOrWhiteSpace(line[start..])) ranges.Add((start, line.Length));
        return ranges;
    }

    private Control DrawTable(Table table)
    {
        if (!_preview && _realizingSlot?.TableState is { } vt)
            return DrawVirtualTable(_realizingSlot, vt);
        var chrome = new Grid { Background = Brushes.Transparent, Margin = new Thickness(-20, 0), ColumnDefinitions = new("20,*,20"), RowDefinitions = new("18,*,18") };
        var grid = new Grid();
        var firstField = _realizeCursor;
        var handleId = firstField < _fields.Count ? _fields[firstField].Id : _nextFieldId;
        var rows = Tables.Layout(table);
        int columns = 0;
        foreach (var child in table)
            if (child is TableRow row && row.Count > columns) columns = row.Count;
        if (columns == 0) return grid;
        if (!(_realizeCursor < _fields.Count && _fields[_realizeCursor].Cell?.TableSlot == _realizingSlot))
            return Badge(Label("Table", "Tabla"));
        var start = _fields[_realizeCursor].Block;
        var widths = new int[columns];
        for (int r = 0; r < rows.Count; r++)
            foreach (var span in rows[r])
                if (span.Cell != null) widths[span.Column] = Math.Max(widths[span.Column], Math.Clamp(Manual.PlainText(span.Cell).Length, 8, 52));
        for (int i = 0; i < columns; i++)
            grid.ColumnDefinitions.Add(new(new GridLength(Math.Max(8, widths[i]), GridUnitType.Star)));
        for (int r = 0; r < rows.Count; r++) grid.RowDefinitions.Add(new(GridLength.Auto));
        var cellBorders = new List<Control>(rows.Count * columns + 1);
        for (int r = 0; r < rows.Count; r++)
        {
            foreach (var span in rows[r])
            {
                var c = span.Column;
                var before = _realizeCursor;
                Control? child = span.Cell != null ? Draw(span.Cell, "cell", start) : null;
                if (_realizeCursor == before && _realizeCursor < _fields.Count &&
                    _fields[_realizeCursor].Cell is { } cm && cm.Row == r && cm.Column == c && cm.TableSlot == _realizingSlot)
                {
                    child = BindNextField();
                }
                var border = Frame(child ?? new Border(), "Line", new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1));
                if (r == 0) ApplyThemeBackground(border, "Raised");
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                Grid.SetColumnSpan(border, span.Columns);
                Grid.SetRowSpan(border, span.Rows);
                cellBorders.Add(border);
            }
        }
        grid.Children.AddRange(cellBorders);
        var cells = new List<Field>(_realizeCursor - firstField);
        for (int i = firstField; i < _realizeCursor; i++)
            if (_fields[i].Cell != null) cells.Add(_fields[i]);
        if (cells.Count == 0) return grid;
        Grid.SetColumn(grid, 1);
        Grid.SetRow(grid, 1);
        chrome.Children.Add(grid);
        if (_preview) return chrome;
        var handles = new List<Button>();
        Button Handle(string type, string icon, string label, int col, int row)
        {
            var button = EditorControls.Tool(type + handleId, icon, L.Native("table." + label), () => { });
            button.Padding = default;
            button.MinHeight = 0;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.VerticalAlignment = VerticalAlignment.Stretch;
            button.Opacity = 0;
            Grid.SetRow(button, row);
            Grid.SetColumn(button, col);
            handles.Add(button);
            chrome.Children.Add(button);
            return button;
        }
        var current = cells[0];
        var addRow = Handle("TableAddRow", "+", "addRow", 1, 2);
        addRow.Click += (_, _) => TableAction(cells.MaxBy(f => f.Cell!.Row)!, "rowAfter");
        var addColumn = Handle("TableAddColumn", "+", "addColumn", 2, 1);
        addColumn.AddHandler(PointerPressedEvent, (_, e) =>
        {
            // The edge handle spans every row, including when approached from outside the table.
            double y = e.GetPosition(grid).Y;
            current = cells.MinBy(f => f.Box?.TranslatePoint(new Point(0, f.Box.Bounds.Height / 2), grid)
                is { } center ? Math.Abs(center.Y - y) : double.MaxValue)!;
        }, RoutingStrategies.Tunnel);
        addColumn.Click += (_, _) => TableAction(current, "appendColumn");
        var rowMenu = Handle("TableRow", "⋮", "row", 0, 1);
        var columnMenu = Handle("TableColumn", "···", "column", 1, 0);
        // Keep the entire gutter hit-testable. Move the glyphs, never the buttons
        // or their margins, so crossing cell borders cannot change table layout.
        var rowGlyph = new TextBlock { Text = "⋮", FontSize = 15, TextAlignment = TextAlignment.Center, Width = 20 };
        var columnGlyph = new TextBlock { Text = "···", FontSize = 15, TextAlignment = TextAlignment.Center, Width = 24 };
        rowMenu.Content = new Canvas { Children = { rowGlyph } };
        columnMenu.Content = new Canvas { Children = { columnGlyph } };
        foreach (var handle in handles)
        {
            handle.BorderThickness = default;
            handle.Background = Brushes.Transparent;
            handle.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            handle.VerticalContentAlignment = VerticalAlignment.Stretch;
        }
        foreach (var plus in new[] { addColumn, addRow })
        {
            plus.HorizontalContentAlignment = HorizontalAlignment.Center;
            plus.VerticalContentAlignment = VerticalAlignment.Center;
        }
        var highlight = new Border { Name = "TableHighlight" + handleId, IsHitTestVisible = false,
            IsVisible = false, Background = TableHighlightBrush };
        grid.Children.Add(highlight);
        bool menuOpen = false;
        int rowIndex = 0, colIndex = 0;
        void Position(double x, double y)
        {
            if (menuOpen) return;
            double top = 0, left = 0;
            rowIndex = colIndex = 0;
            while (rowIndex < rows.Count - 1 && y >= top + grid.RowDefinitions[rowIndex].ActualHeight)
                top += grid.RowDefinitions[rowIndex++].ActualHeight;
            while (colIndex < columns - 1 && x >= left + grid.ColumnDefinitions[colIndex].ActualWidth)
                left += grid.ColumnDefinitions[colIndex++].ActualWidth;
            Canvas.SetTop(rowGlyph, top + (grid.RowDefinitions[rowIndex].ActualHeight - 18) / 2);
            Canvas.SetLeft(columnGlyph, left + (grid.ColumnDefinitions[colIndex].ActualWidth - 24) / 2);
        }
        void Highlight(bool row)
        {
            Grid.SetRow(highlight, row ? rowIndex : 0);
            Grid.SetColumn(highlight, row ? 0 : colIndex);
            Grid.SetRowSpan(highlight, row ? 1 : rows.Count);
            Grid.SetColumnSpan(highlight, row ? columns : 1);
            highlight.IsVisible = true;
        }
        void Track(PointerEventArgs e)
        {
            if (menuOpen) return;
            var point = e.GetPosition(grid);
            Position(point.X, point.Y);
            if (point.X < 0 && point.Y >= 0 && point.Y < grid.Bounds.Height) Highlight(true);
            else if (point.Y < 0 && point.X >= 0 && point.X < grid.Bounds.Width) Highlight(false);
            else highlight.IsVisible = false;
        }
        void Show(bool row, string[] actions)
        {
            var target = cells.FirstOrDefault(f => row ? f.Cell!.Row == rowIndex : f.Cell!.Column == colIndex);
            if (target == null) return;
            var menu = EditorControls.ToolbarMenu();
            foreach (var action in actions) menu.Items.Add(TableItem(target, action));
            menuOpen = true;
            Highlight(row);
            menu.Closed += (_, _) =>
            {
                menuOpen = false;
                highlight.IsVisible = false;
                if (!chrome.IsPointerOver) foreach (var h in handles) h.Opacity = 0;
            };
            menu.ShowAt(row ? rowGlyph : columnGlyph);
        }
        rowMenu.Click += (_, _) => Show(true, RowActions);
        columnMenu.Click += (_, _) => Show(false, ColumnActions);
        chrome.AddHandler(PointerMovedEvent, (_, e) => Track(e), RoutingStrategies.Tunnel, true);
        chrome.AddHandler(PointerPressedEvent, (_, e) => Track(e), RoutingStrategies.Tunnel, true);
        chrome.PointerEntered += (_, e) =>
        {
            foreach (var h in handles) h.Opacity = 1;
            Track(e);
        };
        chrome.PointerExited += (_, _) =>
        {
            if (menuOpen) return;
            highlight.IsVisible = false;
            foreach (var h in handles) h.Opacity = 0;
        };
        return chrome;
    }

    private List<(int At, string Text)> TableLines(int start, int count)
    {
        var lines = new List<(int, string)>();
        while (start < Markdown.Length && lines.Count < count)
        {
            int end = LineEnd(Markdown, start);
            lines.Add((start, Markdown[start..end].TrimEnd('\r')));
            start = end + 1;
        }
        return lines;
    }

    private static string PipeRow(IEnumerable<string> cells) => "| " + string.Join(" | ", cells) + " |";

    private void MergeSelectedCells()
    {
        if (_selectedCells is not { Count: > 1 } selected) return;
        var ordered = selected.Where(f => f.Cell != null).OrderBy(f => f.Cell!.Row).ThenBy(f => f.Cell!.Column).ToList();
        if (ordered.Count < 2) return;
        var anchor = ordered[0];
        var anchorCell = anchor.Cell!;
        var tableSlot = anchorCell.TableSlot;
        int minRow = ordered.Min(f => f.Cell!.Row);
        int maxRow = ordered.Max(f => f.Cell!.Row + f.Cell!.RowSpan - 1);
        int minCol = ordered.Min(f => f.Cell!.Column);
        int maxCol = ordered.Max(f => f.Cell!.Column + f.Cell!.ColumnSpan - 1);
        // Header row (0) cannot be merged vertically with body rows (>= 1).
        if (minRow == 0 && maxRow > 0) return;
        ClearRange();
        TableAction(anchor, "mergeRect", null, (minRow, maxRow, minCol, maxCol));
    }

    private void TableAction(Field f, string action, string[][]? paste = null, (int MinRow, int MaxRow, int MinCol, int MaxCol)? mergeRect = null)
    {
        if (f.Cell is not { } cell || !_fields.Contains(f)) return;
        var lines = TableLines(f.Block, cell.Rows + 1);
        if (lines.Count != cell.Rows + 1) return;
        var rows = lines.Select(line => CellRanges(line.Text).Select(range => line.Text[range.Start..range.End].Trim()).ToList()).ToList();
        foreach (var row in rows) while (row.Count < cell.Columns) row.Add("");
        int r = cell.Row == 0 ? 0 : cell.Row + 1, c = cell.Column;
        var empty = Enumerable.Repeat("", cell.Columns).ToList();
        switch (action)
        {
            case "rowBefore":
                if (r >= 2 && r < rows.Count)
                {
                    for (int colIdx = 0; colIdx < cell.Columns; colIdx++)
                        if (rows[r][colIdx] == Tables.MergeUp) empty[colIdx] = Tables.MergeUp;
                }
                rows.Insert(r, empty);
                if (r == 0) (rows[1], rows[2]) = (rows[2], rows[1]);
                break;
            case "row": case "rowAfter":
                r = Math.Max(2, r + Math.Max(1, cell.RowSpan));
                if (r < rows.Count)
                {
                    for (int colIdx = 0; colIdx < cell.Columns; colIdx++)
                        if (rows[r][colIdx] == Tables.MergeUp) empty[colIdx] = Tables.MergeUp;
                }
                rows.Insert(Math.Min(r, rows.Count), empty);
                break;
            case "rowDelete":
                if (rows.Count == 2) rows.Clear();
                else
                {
                    if (r >= 2 && r + 1 < rows.Count)
                    {
                        for (int colIdx = 0; colIdx < cell.Columns; colIdx++)
                            if (rows[r + 1][colIdx] == Tables.MergeUp) rows[r + 1][colIdx] = "";
                    }
                    rows.RemoveAt(r);
                    if (r == 0) (rows[0], rows[1]) = (rows[1], rows[0]);
                }
                break;
            case "column": case "columnBefore": case "columnAfter": case "appendColumn":
                if (action == "appendColumn") c = cell.Columns;
                else if (action != "columnBefore") c += Math.Max(1, cell.ColumnSpan);
                for (int i = 0; i < rows.Count; i++)
                {
                    string filler = i == 1 ? "---"
                        : (c > 0 && c < rows[i].Count && rows[i][c] == Tables.MergeLeft ? Tables.MergeLeft : "");
                    rows[i].Insert(Math.Min(c, rows[i].Count), filler);
                }
                break;
            case "columnDelete":
                if (cell.Columns == 1) rows.Clear();
                else
                {
                    for (int i = 0; i < rows.Count; i++)
                    {
                        if (i != 1 && c + 1 < rows[i].Count && rows[i][c + 1] == Tables.MergeLeft)
                            rows[i][c + 1] = "";
                        rows[i].RemoveAt(c);
                    }
                }
                break;
            case "rowUp" or "rowDown":
                int target = r + (action == "rowUp" ? -1 : 1);
                if (r <= 1 || target < 2 || target >= rows.Count) return;
                if (rows[r].Contains(Tables.MergeUp) || rows[target].Contains(Tables.MergeUp) ||
                    (r + 1 < rows.Count && rows[r + 1].Contains(Tables.MergeUp)) ||
                    (target + 1 < rows.Count && rows[target + 1].Contains(Tables.MergeUp)))
                    return;
                (rows[r], rows[target]) = (rows[target], rows[r]);
                r = target;
                break;
            case "columnLeft" or "columnRight":
                int col = c + (action == "columnLeft" ? -1 : 1);
                if (col < 0 || col >= cell.Columns) return;
                int leftCol = Math.Min(c, col), rightCol = Math.Max(c, col);
                if (rows.Where((_, idx) => idx != 1).Any(row =>
                    row[rightCol] == Tables.MergeLeft || (leftCol > 0 && row[leftCol] == Tables.MergeLeft) ||
                    (rightCol + 1 < row.Count && row[rightCol + 1] == Tables.MergeLeft)))
                    return;
                foreach (var row in rows) (row[c], row[col]) = (row[col], row[c]);
                c = col;
                break;
            case "tableDelete": rows.Clear(); break;
            case "alignLeft": rows[1][c] = ":---"; break;
            case "alignRight": rows[1][c] = "---:"; break;
            case "alignCenter": rows[1][c] = ":---:"; break;
            case "mergeLeft" when c > 0:
                int leftOwner = c - 1;
                while (leftOwner > 0 && rows[r][leftOwner] == Tables.MergeLeft) leftOwner--;
                if (rows[r][leftOwner] == Tables.MergeUp) return;
                rows[r][leftOwner] = (rows[r][leftOwner] + " " + rows[r][c]).Trim();
                rows[r][c] = Tables.MergeLeft;
                break;
            case "mergeUp" when r > 2:
                int upOwner = r - 1;
                while (upOwner > 2 && rows[upOwner][c] == Tables.MergeUp) upOwner--;
                if (rows[upOwner][c] == Tables.MergeLeft) return;
                rows[upOwner][c] = (rows[upOwner][c] + " " + rows[r][c]).Trim();
                rows[r][c] = Tables.MergeUp;
                break;
            case "mergeRect" when mergeRect is { } rect:
                int rStart = rect.MinRow == 0 ? 0 : rect.MinRow + 1;
                int rEnd = rect.MaxRow == 0 ? 0 : rect.MaxRow + 1;
                var collected = new List<string>();
                for (int ri = rStart; ri <= rEnd && ri < rows.Count; ri++)
                {
                    if (ri == 1) continue;
                    for (int ci = rect.MinCol; ci <= rect.MaxCol && ci < cell.Columns; ci++)
                    {
                        var val = rows[ri][ci];
                        if (!string.IsNullOrWhiteSpace(val) && val != Tables.MergeLeft && val != Tables.MergeUp)
                            collected.Add(val);
                    }
                }
                rows[rStart][rect.MinCol] = string.Join(" ", collected);
                for (int ri = rStart; ri <= rEnd && ri < rows.Count; ri++)
                {
                    if (ri == 1) continue;
                    for (int ci = rect.MinCol; ci <= rect.MaxCol && ci < cell.Columns; ci++)
                    {
                        if (ri == rStart && ci == rect.MinCol) continue;
                        rows[ri][ci] = ri == rStart ? Tables.MergeLeft : Tables.MergeUp;
                    }
                }
                r = rStart;
                c = rect.MinCol;
                break;
            case "splitCell":
                int maxSplitRow = Math.Min(rows.Count - 1, r + Math.Max(1, cell.RowSpan) - 1);
                int maxSplitCol = Math.Min(cell.Columns - 1, c + Math.Max(1, cell.ColumnSpan) - 1);
                for (int i = r; i <= maxSplitRow; i++)
                {
                    if (i == 1) continue;
                    for (int j = c; j <= maxSplitCol; j++)
                    {
                        if (i == r && j == c) continue;
                        if (rows[i][j] is Tables.MergeLeft or Tables.MergeUp) rows[i][j] = "";
                    }
                }
                break;
            case "deleteCells": rows[r][c] = ""; break;
            case "paste" when paste != null:
                int width = Math.Max(cell.Columns, c + paste.Max(row => row.Length));
                for (int i = 0; i < rows.Count; i++)
                    while (rows[i].Count < width) rows[i].Add(i == 1 ? "---" : "");
                for (int i = 0; i < paste.Length; i++)
                {
                    int dest = r == 0 && i > 0 ? i + 1 : r + i;
                    while (rows.Count <= dest) rows.Add(Enumerable.Repeat("", width).ToList());
                    for (int j = 0; j < paste[i].Length; j++) rows[dest][c + j] = paste[i][j];
                }
                break;
            default: return;
        }
        var end = lines[^1].At + lines[^1].Text.Length;
        var replacement = string.Join(_nl, rows.Select(PipeRow));
        var start = f.Block;
        var tableSlot = cell.TableSlot;
        var index = _fields.FindIndex(item => item.Cell?.TableSlot == tableSlot);
        var text = Markdown[..start] + replacement + Markdown[end..];
        var document = Markdig.Markdown.Parse(text, Pipeline);
        var table = document.Descendants<Table>().FirstOrDefault(t => t.Span.Start == start);
        Remember();
        // Keep the surrounding controls mounted. Rebuilding the page also resets
        // image layout and can briefly scroll the viewport to the table header.
        int slotIdx = _slots.IndexOf(tableSlot);
        if (slotIdx >= 0 && tableSlot.Blocks.Length == 1 && (rows.Count == 0 || table != null) &&
            !_fields.Any(item => item.Cell?.TableSlot == tableSlot && item.Kind != "cell"))
        {
            double[]? prevRowHeights = null;
            bool[]? prevRowMeasured = null;
            double defaultMeasuredRowHeight = SizeFor("cell") * 1.5 + 14;
            bool anyPrevMeasured = false;
            if (tableSlot.TableState is { } oldVt)
            {
                prevRowHeights = new double[oldVt.RowCount];
                prevRowMeasured = new bool[oldVt.RowCount];
                double sumMeasured = 0;
                int countMeasured = 0;
                foreach (var band in oldVt.Bands)
                {
                    double perRow = band.Height / Math.Max(1, band.RowCount);
                    for (int ri = 0; ri < band.RowCount && band.StartRow + ri < prevRowHeights.Length; ri++)
                    {
                        prevRowHeights[band.StartRow + ri] = perRow;
                        prevRowMeasured[band.StartRow + ri] = band.HasMeasuredHeight;
                    }
                    if (band.HasMeasuredHeight && band.RowCount == 1)
                    {
                        sumMeasured += band.Height;
                        countMeasured++;
                    }
                }
                if (countMeasured > 0)
                {
                    defaultMeasuredRowHeight = sumMeasured / countMeasured;
                    anyPrevMeasured = true;
                }
                UnrealizeTable(oldVt);
                tableSlot.TableState = null;
            }
            ClearRange();
            int after = index;
            while (after < _fields.Count && _fields[after].Cell?.TableSlot == tableSlot) after++;
            int oldCount = after - index;
            ShiftFields(after, end, text.Length - Markdown.Length);
            var following = _fields.GetRange(after, _fields.Count - after);
            for (int i = index; i < after; i++)
            {
                if (_fields[i].Box is { } b) { b.Editor = null; b.FieldHandle = null; _fields[i].Box = null; }
            }
            _fields.RemoveRange(index, _fields.Count - index);
            if (tableSlot.Control != null)
            {
                _page.Children.Remove(tableSlot.Control);
                tableSlot.Control = null;
                tableSlot.Themed = null;
                _realized.Remove(tableSlot);
            }
            Markdown = text;
            ReadMarkers(document);
            int newCount = 0;
            if (rows.Count == 0)
            {
                _slots.RemoveAt(slotIdx);
                ShiftSlotFieldIndices(slotIdx, -oldCount);
            }
            else
            {
                tableSlot.Blocks = [table!];
                tableSlot.FirstField = index;
                _indexingSlot = tableSlot;
                try { IndexTable(table!); }
                finally { _indexingSlot = null; }
                newCount = _fields.Count - index;
                tableSlot.FieldCount = newCount;
                ShiftSlotFieldIndices(slotIdx + 1, newCount - oldCount);
                if (tableSlot.TableState is { } newVt && prevRowHeights != null && prevRowMeasured != null)
                {
                    int editRow = cell.Row;
                    foreach (var band in newVt.Bands)
                    {
                        double h = 0;
                        bool allPreserved = true;
                        for (int ri = 0; ri < band.RowCount; ri++)
                        {
                            int nr = band.StartRow + ri;
                            int mapped = action switch
                            {
                                "rowBefore" => nr < editRow ? nr : nr == editRow ? -1 : nr - 1,
                                "row" or "rowAfter" => nr <= editRow ? nr : nr == editRow + 1 ? -1 : nr - 1,
                                "rowDelete" => nr < editRow ? nr : nr + 1,
                                _ => nr
                            };
                            if (mapped >= 0 && mapped < prevRowHeights.Length && prevRowMeasured[mapped])
                                h += prevRowHeights[mapped];
                            else if (anyPrevMeasured)
                                h += defaultMeasuredRowHeight;
                            else
                            {
                                allPreserved = false;
                                break;
                            }
                        }
                        if (allPreserved && h > 0)
                        {
                            band.Height = band.EstimatedHeight = h;
                            band.HasMeasuredHeight = true;
                        }
                    }
                    newVt.RecomputePositions();
                    tableSlot.Height = 36 + newVt.TotalHeight;
                    tableSlot.HasMeasuredHeight = true;
                }
            }
            _fields.AddRange(following);
            if (rows.Count > 0)
            {
                RealizeSlot(tableSlot);
                if (tableSlot.TableState is { } realizedVt)
                {
                    double vh = Viewport.Height > 1 ? Viewport.Height : Bounds.Height > 1 ? Bounds.Height : 760;
                    SyncTableViewport(tableSlot, realizedVt, Math.Max(0, Offset.Y - _page.Margin.Top), vh, initial: false);
                }
            }
            _page.RecomputePositions();
            _page.InvalidateMeasure();
            if (_problems.ValueKind == System.Text.Json.JsonValueKind.Array) DecorateProblems();
        }
        else Render(text);

        // Only focus once, after layout has assigned the new cell its real bounds.
        // Deleted rows, columns and merged cells fall back to their nearest neighbour.
        var targetRow = Math.Max(0, r - 1);
        var next = _fields.Skip(index).TakeWhile(item => item.Block == start && item.Cell != null)
            .MinBy(item => (Math.Abs(item.Cell!.Row - targetRow), Math.Abs(item.Cell.Column - c)));
        UpdateLayout();
        Edit(next == null ? index : _fields.IndexOf(next));
        Schedule();
    }

    internal bool PasteTable(string text)
    {
        var rows = text.TrimEnd('\r', '\n').ReplaceLineEndings("\n").Split('\n')
            .Select(line => line.Split('\t').Select(cell => cell.Replace("|", "\\|")).ToArray()).ToArray();
        if (_current?.Cell != null) { TableAction(_current, "paste", rows); return true; }
        var width = rows[0].Length;
        if (rows.Length < 2 || width < 2 || rows.Any(row => row.Length != width)) return false;
        var lines = rows.Select(row => PipeRow(row.Concat(Enumerable.Repeat("", width - row.Length)))).ToList();
        lines.Insert(1, PipeRow(Enumerable.Repeat("---", width)));
        Insert(string.Join(_nl, lines), false);
        return true;
    }

    private void Tab(Field field, bool back)
    {
        int index = _fields.IndexOf(field);
        if (field.Cell != null)
        {
            if (!back && (index + 1 == _fields.Count || _fields[index + 1].Block != field.Block)) TableAction(field, "rowAfter");
            else Edit(index + (back ? -1 : 1));
        }
        else if (field.Kind == "codeBlock") { EnsureRealized(field); field.Box!.SelectedText = "    "; }
        else Indent(field, back);
    }

    private void Indent(Field f, bool back)
    {
        if (f.Kind is not ("bulletList" or "numberedList")) return;
        int line = LineStart(Markdown, f.Start);
        var (quote, indent, marker) = ParseLineContainer(f);
        int insertAt = line + quote.Length;
        if (back)
        {
            if (indent.Length == 0)
            {
                if (!UnwrapLinePrefix(f)) Format("paragraph");
                return;
            }
            int remove = indent.EndsWith('\t') ? 1 : Math.Min(indent.Length, f.Kind == "numberedList" ? 3 : 2);
            // If the parent list item uses a different step (e.g. 3 spaces under "1. " or 2 under "- "), align cleanly.
            int idx = _fields.IndexOf(f);
            if (idx > 0 && _fields[idx - 1].Slot == f.Slot)
            {
                var prev = ParseLineContainer(_fields[idx - 1]);
                if (prev.Indent.Length < indent.Length && indent.Length - prev.Indent.Length <= 4)
                    remove = indent.Length - prev.Indent.Length;
            }
            Replace(insertAt, insertAt + remove, "", idx, f.Box?.CaretIndex ?? f.CaretIndex);
            return;
        }
        int spaces = indent.Sum(ch => ch == '\t' ? 4 : 1);
        int fieldIdx = _fields.IndexOf(f);
        if (line == 0 || spaces > 20) return;
        int step = 2;
        if (fieldIdx > 0 && _fields[fieldIdx - 1].Slot == f.Slot)
        {
            var prev = ParseLineContainer(_fields[fieldIdx - 1]);
            if (prev.Marker.Length > 0 && prev.Indent.Length == indent.Length)
                step = Math.Clamp(prev.Marker.Length + 1, 2, 4);
        }
        // In CommonMark, a nested ordered list interrupting a list item must start at "1." (or "1)").
        if (f.Kind == "numberedList" && marker.Length >= 2 && marker[..^1] != "1")
        {
            int markerStart = insertAt + indent.Length;
            Replace(insertAt, markerStart + marker.Length, new string(' ', step) + indent + "1" + marker[^1],
                fieldIdx, f.Box?.CaretIndex ?? f.CaretIndex);
            return;
        }
        Replace(insertAt, insertAt, new string(' ', step), fieldIdx, f.Box?.CaretIndex ?? f.CaretIndex);
    }
}
