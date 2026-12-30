using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    private readonly record struct PointInText(int Field, int Offset);
    private PointInText? _startSelection, _endSelection;
    private bool _dragging, _wholeDocument;
    private List<Field>? _selectedCells;
    private int? _tableGoalCol;

    private void TrackSelection()
    {
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Handled || IsDragActive || _pendingTextDrag != null) return;
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.Source is Visual target && (_selectionBar.IsVisualAncestorOf(target) ||
                _blockHandle.IsVisualAncestorOf(target) || _blameCard.IsVisualAncestorOf(target) ||
                _blameButtonHost.IsVisualAncestorOf(target))) return;
            _selectionBar.IsVisible = false;
            ClearRange();
            _goalX = null;
            _tableGoalCol = null;
            if (e.Source is not Visual visual || visual.FindAncestorOfType<VisualField>(true) is not { } box) return;
            int index = _fields.FindIndex(f => f.Box == box);
            if (index < 0) return;
            if (VisualMode) Mode("normal");
            _startSelection = Hit(index, e);
            _dragging = true;
        }, RoutingStrategies.Tunnel, true);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (e.Handled || IsDragActive || _pendingTextDrag != null) return;
            if (!_dragging || _startSelection is not { } first || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var point = e.GetPosition(this);
            int i = first.Field;
            double distance = double.MaxValue;
            for (int j = 0; j < _fields.Count; j++)
            {
                var box = _fields[j].Box;
                if (box == null || !box.IsEffectivelyVisible || box.TranslatePoint(default, this) is not { } origin) continue;
                var dx = Math.Max(0, Math.Max(origin.X - point.X, point.X - origin.X - box.Bounds.Width));
                var dy = Math.Max(0, Math.Max(origin.Y - point.Y, point.Y - origin.Y - box.Bounds.Height));
                if (dx + dy >= distance) continue;
                i = j;
                distance = dx + dy;
            }
            if (i == first.Field && _endSelection == null && VimMode != "normal") return;
            var head = Hit(i, e);
            if (head == first && _endSelection == null) return;
            if (e.Pointer.Captured != this) e.Pointer.Capture(this);
            if (point.Y < 12 || point.Y > Bounds.Height - 12)
                Offset = new Vector(Offset.X, Offset.Y + (point.Y < 12 ? -20 : 20));
            Select(first, head);
            e.Handled = true;
        }, RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.Handled || IsDragActive) return;
            if (_dragging && e.Pointer.Captured == this)
            {
                e.Pointer.Capture(null);
                e.Handled = true;
                if (VimMode == "normal" && _endSelection != null && _selectedCells == null)
                {
                    var (a, b) = OrderedRange();
                    bool reverse = _startSelection != a;
                    ClearRange();
                    _anchorField = reverse ? b.Field : a.Field;
                    _anchor = reverse ? Math.Max(0, b.Offset - 1) : a.Offset;
                    Mode("visual");
                    Move(reverse ? a.Field : b.Field, reverse ? a.Offset : b.Offset - 1);
                }
            }
            _dragging = false;
            QueueSelectionBar();
            if (_endSelection == null) _startSelection = null;
        }, RoutingStrategies.Tunnel, true);
        AddHandler(TextInputEvent, (_, e) =>
        {
            if (_endSelection == null || string.IsNullOrEmpty(e.Text)) return;
            ReplaceRange(e.Text);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private PointInText Hit(int i, PointerEventArgs e)
    {
        var field = _fields[i];
        var box = field.Box;
        var presenter = box?.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        if (presenter == null) return new(i, 0);
        var point = e.GetPosition(presenter);
        var offset = point.Y < 0 ? 0 : point.Y >= presenter.Bounds.Height ? field.Model.Text.Length :
            presenter.TextLayout.HitTestPoint(point).TextPosition;
        return new(i, Math.Clamp(offset, 0, field.Model.Text.Length));
    }

    // Use the same shaped lines for keyboard motion and pointer hit testing.
    private PointInText Vertical(PointInText from, int step, ref double? x, bool normal)
    {
        var field = _fields[from.Field];
        if (field.Box == null) { EnsureRealized(field); UpdateLayout(); }
        var box = field.Box;
        var layout = box?.LayoutForNavigation;
        if (layout == null) return from;
        var rect = layout.HitTestTextPosition(from.Offset);
        x ??= rect.X;
        var y = rect.Center.Y + step * rect.Height;
        int target = from.Field;
        if (y < 0 || y >= layout.Height)
        {
            if (field.Cell is { } cell)
            {
                // Step beyond the current span, preserving the target column across horizontal merges.
                int goalCol = _tableGoalCol ?? cell.Column;
                _tableGoalCol = goalCol;
                int row = step > 0 ? cell.Row + cell.RowSpan : cell.Row - 1;
                do
                {
                    target += step;
                    if (target < 0 || target >= _fields.Count || _fields[target].Cell is not { } other ||
                        other.TableSlot != cell.TableSlot)
                    {
                        _tableGoalCol = null;
                        break;
                    }
                    if (other.Row <= row && row < other.Row + other.RowSpan &&
                        other.Column <= goalCol && goalCol < other.Column + other.ColumnSpan) break;
                } while (true);
            }
            else
            {
                _tableGoalCol = null;
                target += step;
            }
            if (target < 0 || target > (normal ? Last : _fields.Count - 1)) return from;
            field = _fields[target];
            if (field.Box == null) { EnsureRealized(field); UpdateLayout(); }
            box = field.Box;
            layout = box?.LayoutForNavigation;
            if (layout == null) return new(target, 0);
            y = step > 0 ? 0 : Math.Max(0, layout.Height - 1);
        }
        var offset = layout.HitTestPoint(new Point(x.Value, y)).TextPosition;
        if (normal && offset > 0 && (offset >= field.Model.Text.Length || field.Model.Text[offset] == '\n' ||
            layout.HitTestTextPosition(offset).Top > y)) offset--;
        return new(target, Math.Clamp(offset, 0, field.Model.Text.Length));
    }

    private void ClearRange()
    {
        _selectionBar.IsVisible = false;
        _selectedCells = null;
        if (_endSelection != null) foreach (var f in _fields) ClearFieldSelection(f);
        _startSelection = _endSelection = null;
        _wholeDocument = _dragging = false;
    }

    private (PointInText First, PointInText Last) OrderedRange()
    {
        var a = _startSelection!.Value;
        var b = _endSelection!.Value;
        return a.Field < b.Field || a.Field == b.Field && a.Offset <= b.Offset ? (a, b) : (b, a);
    }

    private void Select(PointInText anchor, PointInText head)
    {
        _startSelection = anchor;
        _endSelection = head;
        var (first, last) = OrderedRange();
        _selectedCells = null;
        if (!_wholeDocument && first.Field != last.Field && _fields[first.Field].Cell is { } a &&
            _fields[last.Field].Cell is { } b && a.TableSlot == b.TableSlot)
        {
            int minRow = Math.Min(a.Row, b.Row);
            int maxRow = Math.Max(a.Row + a.RowSpan - 1, b.Row + b.RowSpan - 1);
            int minCol = Math.Min(a.Column, b.Column);
            int maxCol = Math.Max(a.Column + a.ColumnSpan - 1, b.Column + b.ColumnSpan - 1);
            bool expanded;
            do
            {
                expanded = false;
                foreach (var f in _fields)
                {
                    if (f.Cell is not { } c || c.TableSlot != a.TableSlot) continue;
                    int cMaxRow = c.Row + c.RowSpan - 1, cMaxCol = c.Column + c.ColumnSpan - 1;
                    if (cMaxRow < minRow || c.Row > maxRow || cMaxCol < minCol || c.Column > maxCol) continue;
                    if (c.Row < minRow) { minRow = c.Row; expanded = true; }
                    if (cMaxRow > maxRow) { maxRow = cMaxRow; expanded = true; }
                    if (c.Column < minCol) { minCol = c.Column; expanded = true; }
                    if (cMaxCol > maxCol) { maxCol = cMaxCol; expanded = true; }
                }
            } while (expanded);
            _selectedCells = [];
            foreach (var f in _fields)
            {
                if (f.Cell is { } c && c.TableSlot == a.TableSlot &&
                    c.Row >= minRow && c.Row + c.RowSpan - 1 <= maxRow &&
                    c.Column >= minCol && c.Column + c.ColumnSpan - 1 <= maxCol)
                {
                    _selectedCells.Add(f);
                    SetFieldSelection(f, 0, f.Model.Text.Length);
                }
                else ClearFieldSelection(f);
            }
            return;
        }
        for (int i = 0; i < _fields.Count; i++)
        {
            var f = _fields[i];
            if (i < first.Field || i > last.Field) { ClearFieldSelection(f); continue; }
            SetFieldSelection(f, i == first.Field ? first.Offset : 0, i == last.Field ? last.Offset : f.Model.Text.Length);
        }
    }

    private void FormatRange(string id)
    {
        int first = Math.Min(_anchorField, _fields.IndexOf(_current!));
        int last = Math.Max(_anchorField, _fields.IndexOf(_current!));
        if (_endSelection != null)
        {
            var range = OrderedRange();
            first = range.First.Field;
            last = range.Last.Field;
        }
        Remember();
        bool changed = false;
        for (int i = first; i <= last; i++)
        {
            var f = _fields[i];
            int s = f.Box?.SelectionStart ?? f.SelectionStart, e = f.Box?.SelectionEnd ?? f.SelectionEnd;
            if (f.Kind == "codeBlock" || s == e) continue;
            f.Model.Toggle(id, Math.Min(s, e), Math.Max(s, e));
            Commit(f, schedule: false);
            changed = true;
        }
        if (changed) Schedule();
    }

    private void ReplaceRange(string text)
    {
        var (first, last) = OrderedRange();
        if (_selectedCells is { Count: > 0 } cells)
        {
            var target = cells[0];
            ClearRange();
            Remember();
            for (int i = cells.Count - 1; i >= 0; i--)
            {
                var cell = cells[i];
                var value = i == 0 ? text.ReplaceLineEndings(" ") : "";
                cell.Model.Change(value, 0);
                if (cell.Box != null) cell.Box.Text = value;
                Commit(cell, schedule: i == 0);
            }
            Edit(_fields.IndexOf(target), text.Length);
            return;
        }
        bool all = _wholeDocument;
        ClearRange();
        var a = _fields[first.Field];
        var b = _fields[last.Field];
        var model = new VisualText();
        model.Append(text);
        if (all) { Replace(0, Markdown.Length, model.Serialize(), 0, text.Length); return; }
        if (!CanMergeFields(first.Field, last.Field))
        {
            // Keep tables, figures, fences, directives, anchors, snippets and callouts intact.
            Remember();
            bool changed = false;
            for (int i = last.Field; i >= first.Field; i--)
            {
                var f = _fields[i];
                var m = f.Model;
                int start = i == first.Field ? first.Offset : 0, end = i == last.Field ? last.Offset : m.Text.Length;
                var piece = i == first.Field ? (f.Kind is "cell" or "figure" ? text.ReplaceLineEndings(" ") : text) : "";
                var next = m.Text[..start] + piece + m.Text[end..];
                if (m.SplitsToken(next)) continue;
                m.Change(next, start);
                if (f.Box != null) f.Box.Text = m.Text;
                Commit(f, schedule: false);
                changed = true;
            }
            if (changed) Schedule();
            Edit(first.Field, Math.Min(first.Offset + text.Length, a.Model.Text.Length));
            return;
        }
        if (a.Model.SplitsToken(a.Model.Text[..first.Offset]) || b.Model.SplitsToken(b.Model.Text[last.Offset..]))
        {
            Edit(first.Field, first.Offset);
            return;
        }
        int anchorEnd = HeadingAnchorEnd(a);
        var aAnchor = anchorEnd > a.End ? Markdown[a.End..anchorEnd] : "";
        int aLineStart = LineStart(Markdown, a.Start);
        var aCont = QuoteContinuationPrefix(Markdown.AsSpan(aLineStart, a.Start - aLineStart));
        var inserted = model.Serialize().ReplaceLineEndings(_nl + aCont);
        var tail = b.Model.Serialize(last.Offset).ReplaceLineEndings(_nl + aCont);
        Replace(a.Start, b.End, a.Model.Serialize(0, first.Offset) + inserted + tail + aAnchor,
            first.Field, first.Offset + text.Length);
    }

    private bool SelectionKey(Field f, KeyEventArgs e)
    {
        if (_selectedCells != null)
        {
            if (e.Key == Key.Escape) { ClearRange(); return true; }
            if (e.Key is Key.Delete or Key.Back || VimMode == "normal" && e.Key is Key.D or Key.X)
            {
                ReplaceRange("");
                return true;
            }
            if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.C or Key.X)
            {
                var tsv = string.Join(_nl, _selectedCells.GroupBy(item => item.Cell!.Row)
                    .Select(row => string.Join('\t', row.Select(item => item.Model.Text))));
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) _ = clipboard.SetTextAsync(tsv);
                if (e.Key == Key.X) ReplaceRange("");
                return true;
            }
            if (VimMode == "normal") ClearRange();
        }
        if (VimMode is not ("" or "insert")) return false;
        int i = _fields.IndexOf(f);
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.A)
        {
            if (f.Kind is "codeBlock" or "figure") { f.Box?.SelectAll(); return true; }
            _wholeDocument = true;
            Select(new(0, 0), new(Last, _fields[Last].Model.Text.Length));
            return true;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Key is Key.Up or Key.Down or Key.Left or Key.Right)
        {
            var anchor = _startSelection ?? new PointInText(i, f.Box?.SelectionStart ?? f.SelectionStart);
            var head = _endSelection ?? new PointInText(i, f.Box?.CaretIndex ?? f.CaretIndex);
            int offset = head.Offset, dest = head.Field;
            if (e.Key is Key.Up or Key.Down)
            {
                double? x = null;
                var next = Vertical(head, e.Key == Key.Up ? -1 : 1, ref x, false);
                dest = next.Field;
                offset = next.Offset;
            }
            if (e.Key == Key.Left && --offset < 0) { dest--; offset = int.MaxValue; }
            if (e.Key == Key.Right && ++offset > _fields[dest].Model.Text.Length) { dest++; offset = 0; }
            if (dest < 0 || dest >= _fields.Count || dest == i && _endSelection == null) return false;
            EnsureRealized(_fields[dest]);
            Select(anchor, new(dest, Math.Min(_fields[dest].Model.Text.Length, offset)));
            if (_fields[dest].Box is { } destBox)
            {
                if (!destBox.IsArrangeValid) UpdateLayout();
                destBox.BringIntoView();
                SyncViewport();
            }
            return true;
        }
        if (_endSelection == null) return false;
        if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.C or Key.X)
        {
            var (first, last) = OrderedRange();
            var value = string.Join(_nl, _fields.Skip(first.Field).Take(last.Field - first.Field + 1).Select(SelectedTextOf));
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip) _ = clip.SetTextAsync(value);
            if (e.Key == Key.X) ReplaceRange("");
            return true;
        }
        if (e.Key is Key.Delete or Key.Back or Key.Enter) { ReplaceRange(e.Key == Key.Enter ? _nl + _nl : ""); return true; }
        if (e.Key is Key.Escape or Key.Left or Key.Right or Key.Down or Key.Up) ClearRange();
        return false;
    }
}
