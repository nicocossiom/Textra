using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    private const double DragThresholdPixels = 5.0;

    private readonly record struct PendingTextDrag(PointInText First, PointInText Last, Point Origin, PointInText ClickHit);

    private readonly Border _blockHandle = new()
    {
        Name = "BlockDragHandle",
        Width = 26,
        Height = 26,
        CornerRadius = new CornerRadius(4),
        IsVisible = false,
        Cursor = new Cursor(StandardCursorType.Hand),
        Background = Brushes.Transparent
    };
    private readonly Border _blockHighlight = new()
    {
        Name = "BlockDragHighlight", IsHitTestVisible = false, IsVisible = false,
        CornerRadius = new(5), BorderThickness = new(1)
    };

    private readonly Border _blockDropLine = new()
    {
        Name = "BlockDropLine",
        Height = 2,
        CornerRadius = new CornerRadius(1),
        IsHitTestVisible = false,
        IsVisible = false
    };
    private readonly Border _textDropCaret = new()
    {
        Name = "TextDropCaret",
        Width = 2,
        Height = 20,
        CornerRadius = new CornerRadius(1),
        IsHitTestVisible = false,
        IsVisible = false
    };

    private PendingTextDrag? _pendingTextDrag;
    private bool _draggingText;
    private PointInText? _textDropTarget;
    private int _hoveredSlot = -1;
    private IPointer? _dragPointer;
    private bool _draggingBlock;
    private (int Slot, Point At)? _figurePress;
    private int _dragBlockSource = -1;
    private int _dragBlockTarget = -1;

    private bool IsDragActive => _draggingText || _draggingBlock;

    private void InitializeDragDrop()
    {
        // Scale the visible grip independently of the pointer target.
        var dots = new Canvas { Width = 8, Height = 13 };
        for (int i = 0; i < 6; i++)
        {
            var dot = new Border { Width = 3, Height = 3, CornerRadius = new(1.5) };
            dot.Bind(Border.BackgroundProperty, dot.GetResourceObservable("Ink"));
            Canvas.SetLeft(dot, i % 2 * 5);
            Canvas.SetTop(dot, i / 2 * 5);
            dots.Children.Add(dot);
        }
        var grip = new Border
        {
            Width = 20, CornerRadius = new(4), IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new Viewbox { Child = dots, Opacity = .88, VerticalAlignment = VerticalAlignment.Center }
        };
        _blockHandle.Child = grip;
        _blockHandle.PointerEntered += (_, _) =>
        {
            grip.Background = this.FindResource("Raised") as IBrush;
            HighlightBlock(_hoveredSlot);
        };
        _blockHandle.PointerExited += (_, _) =>
        {
            grip.Background = Brushes.Transparent;
            if (!_draggingBlock) _blockHighlight.IsVisible = false;
        };
        ToolTip.SetTip(_blockHandle, Label("Drag to move · Ctrl to copy · Hover over a topic to open it", "Arrastra para mover · Ctrl para copiar · Mantén sobre un tema para abrirlo"));
        _blockHandle.ContextRequested += (_, e) =>
        {
            if (_hoveredSlot < 0) return;
            var menu = new ContextMenu();
            BlockActions(menu, _hoveredSlot);
            menu.Open(_blockHandle);
            e.Handled = true;
        };
        AutomationProperties.SetName(_blockHandle, Label("Reorder block", "Reordenar bloque"));
        _blockDropLine.Bind(Border.BackgroundProperty, _blockDropLine.GetResourceObservable("Accent"));
        _textDropCaret.Bind(Border.BackgroundProperty, _textDropCaret.GetResourceObservable("Accent"));

        _blockHighlight.Bind(Border.BackgroundProperty, _blockHighlight.GetResourceObservable("Accent"));
        _blockHighlight.Bind(Border.BorderBrushProperty, _blockHighlight.GetResourceObservable("Accent"));
        _selectionLayer.Children.Insert(0, _blockHighlight);
        _selectionLayer.Children.Add(_blockHandle);
        _selectionLayer.Children.Add(_blockDropLine);
        _selectionLayer.Children.Add(_textDropCaret);

        AddHandler(PointerPressedEvent, OnDragPointerPressed, RoutingStrategies.Tunnel, true);
        AddHandler(PointerMovedEvent, OnDragPointerMoved, RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, OnDragPointerReleased, RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, OnDragKeyDown, RoutingStrategies.Tunnel);
        PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == _dragPointer && e.Source == this) CancelDrag();
        };
        PointerExited += (_, _) =>
        {
            if (!_draggingBlock && !_blockHandle.IsPointerOver) HideBlockHandle();
        };
        ScrollChanged += (_, _) =>
        {
            if (!_draggingBlock) HideBlockHandle();
        };
    }

    private void HighlightBlock(int index)
    {
        if (index < 0 || index >= _slots.Count ||
            _page.TranslatePoint(default, _selectionLayer) is not { } origin) return;
        var slot = _slots[index];
        Canvas.SetLeft(_blockHighlight, origin.X - 4);
        Canvas.SetTop(_blockHighlight, origin.Y + slot.Top);
        _blockHighlight.Width = _page.Bounds.Width + 8;
        _blockHighlight.Height = slot.Height;
        _blockHighlight.Opacity = _draggingBlock ? .18 : .11;
        _blockHighlight.IsVisible = true;
    }

    private void HideBlockHandle()
    {
        _blockHighlight.IsVisible = false;
        _blockHandle.IsVisible = false;
        _hoveredSlot = -1;
    }

    private void CancelDrag(IPointer? pointer = null)
    {
        _figurePress = null;
        pointer ??= _dragPointer;
        _dragPointer = null;
        _pendingTextDrag = null;
        _draggingText = false;
        _textDropTarget = null;
        _textDropCaret.IsVisible = false;
        _blockHighlight.IsVisible = false;
        _draggingBlock = false;
        _dragBlockSource = -1;
        _dragBlockTarget = -1;
        _blockDropLine.IsVisible = false;
        if (pointer?.Captured == this) pointer.Capture(null);
    }

    private void OnDragKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (_draggingText || _draggingBlock || _pendingTextDrag != null))
        {
            CancelDrag();
            e.Handled = true;
        }
    }

    private bool IsPointOverSelection(int fieldIndex, PointerEventArgs e, PointInText first, PointInText last)
    {
        if (fieldIndex < first.Field || fieldIndex > last.Field) return false;
        var field = _fields[fieldIndex];
        var presenter = field.Box?.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        if (presenter == null) return false;
        int selStart = fieldIndex == first.Field ? first.Offset : 0;
        int selEnd = fieldIndex == last.Field ? last.Offset : field.Model.Text.Length;
        if (selEnd <= selStart) return false;
        var point = e.GetPosition(presenter);
        foreach (var rect in presenter.TextLayout.HitTestTextRange(selStart, selEnd - selStart))
        {
            if (rect.Inflate(2).Contains(point)) return true;
        }
        return false;
    }

    private PointInText HitNearestField(PointerEventArgs e, int fallbackField)
    {
        var point = e.GetPosition(this);
        int best = fallbackField;
        double distance = double.MaxValue;
        for (int j = 0; j < _fields.Count; j++)
        {
            var box = _fields[j].Box;
            if (box == null || !box.IsEffectivelyVisible || box.TranslatePoint(default, this) is not { } origin) continue;
            var dx = Math.Max(0, Math.Max(origin.X - point.X, point.X - origin.X - box.Bounds.Width));
            var dy = Math.Max(0, Math.Max(origin.Y - point.Y, point.Y - origin.Y - box.Bounds.Height));
            if (dx + dy >= distance) continue;
            best = j;
            distance = dx + dy;
        }
        return Hit(best, e);
    }

    private void OnDragPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_preview || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual src && src == _blockHandle)
        {
            int nonTail = NonTailSlotCount();
            if (_hoveredSlot >= 0 && _hoveredSlot < nonTail)
            {
                HideDiagnostic();
                HideBlameCard();
                _selectionBar.IsVisible = false;
                ClearRange();
                _draggingBlock = true;
                _dragBlockSource = _hoveredSlot;
                HighlightBlock(_dragBlockSource);
                _dragBlockTarget = _hoveredSlot;
                _dragPointer = e.Pointer;
                e.Pointer.Capture(this);
                UpdateBlockDropLine(e);
                e.Handled = true;
            }
            return;
        }
        if (VimMode == "normal") return;
        if (e.Source is not Visual visual || visual.FindAncestorOfType<VisualField>(true) is not { } box) return;
        int index = _fields.FindIndex(f => f.Box == box);
        if (index < 0) return;

        PointInText first, last;
        if (_endSelection != null && _selectedCells == null && !_wholeDocument)
            (first, last) = OrderedRange();
        else if (box.SelectionStart != box.SelectionEnd)
            (first, last) = (new(index, Math.Min(box.SelectionStart, box.SelectionEnd)),
                new(index, Math.Max(box.SelectionStart, box.SelectionEnd)));
        else
            return;

        if (!IsPointOverSelection(index, e, first, last)) return;
        _selectionBar.IsVisible = false;
        _pendingTextDrag = new(first, last, e.GetPosition(this), Hit(index, e));
        e.Handled = true;
    }

    private void OnDragPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_preview) return;
        if (_figurePress is { } pendingFigure)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { _figurePress = null; return; }
            if (((Vector)(e.GetPosition(this) - pendingFigure.At)).Length < DragThresholdPixels) return;
            _figurePress = null;
            _draggingBlock = true;
            _dragBlockSource = pendingFigure.Slot;
            _dragPointer = e.Pointer;
            e.Pointer.Capture(this);
            HighlightBlock(_dragBlockSource);
        }
        if (_draggingBlock)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                CancelDrag(e.Pointer);
                return;
            }
            var point = e.GetPosition(this);
            if (!new Rect(Bounds.Size).Contains(point) && TopLevel.GetTopLevel(this) is MainWindow shell &&
                shell.ActiveEditor is EditorHost active && active.Visual == this &&
                CaptureBlock(_dragBlockSource) is { } transfer && !Topic.StartsWith(TopicDocument.Shared))
            {
                BeginTopicDrag(shell, transfer, e);
                e.Handled = true;
                return;
            }
            if (point.Y < 16 || point.Y > Bounds.Height - 16)
                Offset = new Vector(Offset.X, Math.Max(0, Offset.Y + (point.Y < 16 ? -24 : 24)));
            UpdateBlockDropLine(e);
            e.Handled = true;
            return;
        }
        if (_pendingTextDrag is { } pending)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                CancelDrag(e.Pointer);
                return;
            }
            var point = e.GetPosition(this);
            if (!_draggingText)
            {
                var delta = point - pending.Origin;
                if (Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y) < DragThresholdPixels)
                {
                    e.Handled = true;
                    return;
                }
                _draggingText = true;
                HideDiagnostic();
                HideBlameCard();
                _dragPointer = e.Pointer;
                e.Pointer.Capture(this);
            }
            if (point.Y < 12 || point.Y > Bounds.Height - 12)
                Offset = new Vector(Offset.X, Math.Max(0, Offset.Y + (point.Y < 12 ? -20 : 20)));
            var target = HitNearestField(e, pending.First.Field);
            _textDropTarget = target;
            ShowTextDropCaret(target);
            e.Handled = true;
            return;
        }
        if (_dragging || _slots.Count == 0) return;
        if (e.Source is Visual s && (s == _blockHandle || _selectionBar.IsVisualAncestorOf(s) ||
            _diagnosticCard.IsVisualAncestorOf(s) || _blameCard.IsVisualAncestorOf(s)))
            return;
        UpdateHoveredBlockHandle(e);
    }

    private void OnDragPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _figurePress = null;
        if (_draggingBlock)
        {
            if (!new Rect(Bounds.Size).Contains(e.GetPosition(this))) { CancelDrag(); e.Handled = true; return; }
            UpdateBlockDropLine(e);
            int from = _dragBlockSource;
            int to = _dragBlockTarget;
            CancelDrag(e.Pointer);
            HideBlockHandle();
            if (from >= 0 && to >= 0)
            {
                if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && CaptureBlock(from) is { } copy)
                    InsertBlock(to, copy.Text, copy.Folder);
                else MoveBlock(from, to);
            }
            e.Handled = true;
            return;
        }
        if (_pendingTextDrag is not { } pending) return;
        bool wasDragging = _draggingText;
        var target = _textDropTarget;
        CancelDrag(e.Pointer);
        if (!wasDragging)
        {
            ClearRange();
            Edit(pending.ClickHit.Field, pending.ClickHit.Offset);
            e.Handled = true;
            return;
        }
        if (target is { } dest)
        {
            bool copy = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            DropTextRange(pending.First, pending.Last, dest, copy);
        }
        e.Handled = true;
    }

    private int NonTailSlotCount() => _slots.Count > 0 && _slots[^1].IsTail ? _slots.Count - 1 : _slots.Count;

    private void UpdateHoveredBlockHandle(PointerEventArgs e)
    {
        int nonTail = NonTailSlotCount();
        if (nonTail == 0) { HideBlockHandle(); return; }
        var inPage = e.GetPosition(_page);
        if (inPage.Y < -8 || inPage.X < -30 || inPage.X > _page.Bounds.Width + 20)
        {
            HideBlockHandle();
            return;
        }
        int found = -1;
        for (int i = 0; i < nonTail; i++)
        {
            var slot = _slots[i];
            if (slot.Control == null) continue;
            if (inPage.Y >= slot.Top - 4 && inPage.Y <= slot.Top + slot.Height + 4)
            {
                found = i;
                break;
            }
        }
        if (found < 0) { HideBlockHandle(); return; }
        var targetSlot = _slots[found];
        if (targetSlot.Control?.TranslatePoint(default, _selectionLayer) is not { } origin ||
            _page.TranslatePoint(default, _selectionLayer) is not { } pageOrigin)
        {
            HideBlockHandle();
            return;
        }
        _hoveredSlot = found;
        double x = Math.Max(2, pageOrigin.X - _blockHandle.Width - 2);
        Canvas.SetLeft(_blockHandle, x);
        var first = targetSlot.FieldCount > 0 ? _fields[targetSlot.FirstField].Box : null;
        var lineHeight = first?.LayoutForNavigation?.TextLines.FirstOrDefault()?.Height ?? _size * 1.4;
        var center = origin.Y + lineHeight / 2;
        if (first?.TranslatePoint(default, _selectionLayer) is { } textOrigin &&
            textOrigin.Y >= origin.Y && textOrigin.Y < origin.Y + lineHeight)
            center = textOrigin.Y + lineHeight / 2;
        // Match the visible text, leaving room for the line's leading.
        if (_blockHandle.Child is Border { Child: Viewbox dots } grip)
        {
            grip.Height = Math.Min(lineHeight, _blockHandle.Height);
            dots.Height = Math.Min(grip.Height - 2, Math.Clamp((first?.FontSize ?? _size) * .8, 9, 14));
        }
        Canvas.SetTop(_blockHandle, center - _blockHandle.Height / 2);
        _blockHandle.IsVisible = true;
    }

    private void UpdateBlockDropLine(PointerEventArgs e) => ShowBlockDrop(e.GetPosition(_page).Y);

    private void ShowBlockDrop(double yInPage)
    {
        int nonTail = NonTailSlotCount();
        if (_page.TranslatePoint(default, _selectionLayer) is not { } pageOrigin)
        {
            _blockDropLine.IsVisible = false;
            return;
        }

        int target = nonTail;
        for (int i = 0; i < nonTail; i++)
        {
            var slot = _slots[i];
            if (yInPage < slot.Top + slot.Height * 0.5)
            {
                target = i;
                break;
            }
        }
        _dragBlockTarget = target;
        double lineY;
        if (nonTail == 0) lineY = 0;
        else if (target == 0) lineY = _slots[0].Top - 4;
        else if (target >= nonTail) lineY = _slots[nonTail - 1].Top + _slots[nonTail - 1].Height + 4;
        else lineY = (_slots[target - 1].Top + _slots[target - 1].Height + _slots[target].Top) * 0.5;
        Canvas.SetLeft(_blockDropLine, pageOrigin.X);
        Canvas.SetTop(_blockDropLine, pageOrigin.Y + lineY);
        _blockDropLine.Width = Math.Max(80, _page.Bounds.Width);
        _blockDropLine.IsVisible = true;
    }

    private void ShowTextDropCaret(PointInText target)
    {
        var field = _fields[target.Field];
        if (field.Box?.LayoutForNavigation is not { } layout)
        {
            _textDropCaret.IsVisible = false;
            return;
        }
        int offset = Math.Clamp(target.Offset, 0, field.Model.Text.Length);
        var rect = layout.HitTestTextPosition(offset);
        if (field.Box.TranslatePoint(rect.TopLeft, _selectionLayer) is not { } pos)
        {
            _textDropCaret.IsVisible = false;
            return;
        }
        Canvas.SetLeft(_textDropCaret, Math.Max(0, pos.X - 1));
        Canvas.SetTop(_textDropCaret, pos.Y);
        _textDropCaret.Height = Math.Max(14, rect.Height);
        _textDropCaret.IsVisible = true;
    }

    private (int Start, int End) SlotByteRange(BlockSlot slot)
    {
        if (slot.IsTail) return (-1, -1);
        if (slot.FieldCount == 1 && slot.FirstField < _fields.Count && _fields[slot.FirstField] is { Kind: "figure" } figure)
            return (figure.Block, figure.End + figure.FigureEndDelta);
        if (slot.IsSimpleText && slot.FieldCount == 1 && slot.FirstField < _fields.Count)
        {
            var f = _fields[slot.FirstField];
            int s = LineStart(Markdown, f.Block);
            int rawE = Math.Min(Markdown.Length, HeadingAnchorEnd(f));
            int e = LineEnd(Markdown, rawE > s ? rawE - 1 : s);
            if (e > s && Markdown[e - 1] == '\r') e--;
            return (s, e);
        }
        if (slot.Blocks.Length == 0) return (-1, -1);
        int start = LineStart(Markdown, slot.Blocks[0].Span.Start);
        int rawEnd = Math.Min(Markdown.Length, slot.Blocks[^1].Span.End + 1);
        int end = LineEnd(Markdown, rawEnd > 0 ? rawEnd - 1 : 0);
        if (end > start && Markdown[end - 1] == '\r') end--;
        return (start, end);
    }

    internal bool MoveBlock(int fromSlot, int toSlot)
    {
        int nonTail = NonTailSlotCount();
        if (fromSlot < 0 || fromSlot >= nonTail || toSlot < 0 || toSlot > nonTail) return false;
        if (toSlot == fromSlot || toSlot == fromSlot + 1) return false;
        var (fromStart, fromEnd) = SlotByteRange(_slots[fromSlot]);
        if (fromStart < 0 || fromEnd <= fromStart || fromEnd > Markdown.Length) return false;
        var moved = Markdown[fromStart..fromEnd];

        int remStart, remEnd;
        if (fromSlot == 0)
        {
            var (nextStart, _) = SlotByteRange(_slots[1]);
            if (nextStart < fromEnd) return false;
            remStart = fromStart;
            remEnd = nextStart;
        }
        else
        {
            var (_, prevEnd) = SlotByteRange(_slots[fromSlot - 1]);
            if (prevEnd < 0 || prevEnd > fromStart) return false;
            remStart = prevEnd;
            remEnd = fromEnd;
        }

        int rawInsertAt;
        string insertion;
        if (toSlot == 0)
        {
            var (firstStart, _) = SlotByteRange(_slots[0]);
            if (firstStart < 0) return false;
            rawInsertAt = firstStart;
            insertion = moved + _nl + _nl;
        }
        else
        {
            var (_, beforeEnd) = SlotByteRange(_slots[toSlot - 1]);
            if (beforeEnd < 0) return false;
            rawInsertAt = beforeEnd;
            insertion = _nl + _nl + moved;
        }

        var without = Markdown[..remStart] + Markdown[remEnd..];
        int removedLen = remEnd - remStart;
        int adjustedInsertAt = rawInsertAt > remStart ? rawInsertAt - removedLen : rawInsertAt;
        if (adjustedInsertAt < 0 || adjustedInsertAt > without.Length) return false;
        var nextMarkdown = without.Insert(adjustedInsertAt, insertion);
        if (nextMarkdown == Markdown) return false;
        if (!TryStructuralEdit(nextMarkdown)) return false;

        int destSlot = toSlot > fromSlot ? toSlot - 1 : toSlot;
        int focusField = destSlot >= 0 && destSlot < _slots.Count && _slots[destSlot].FieldCount > 0
            ? _slots[destSlot].FirstField
            : 0;
        Edit(Math.Clamp(focusField, 0, Math.Max(0, _fields.Count - 1)));
        Schedule();
        return true;
    }

    internal bool DropTextRange(int firstField, int firstOffset, int lastField, int lastOffset, int targetField, int targetOffset, bool copy = false) =>
        DropTextRange(new(firstField, firstOffset), new(lastField, lastOffset), new(targetField, targetOffset), copy);

    private bool DropTextRange(PointInText first, PointInText last, PointInText target, bool copy)
    {
        if (first.Field < 0 || last.Field >= _fields.Count || target.Field < 0 || target.Field >= _fields.Count)
            return false;
        if (first.Field > last.Field || (first.Field == last.Field && first.Offset >= last.Offset))
            return false;
        bool insideSource = (target.Field > first.Field && target.Field < last.Field) ||
            (target.Field == first.Field && target.Field == last.Field && target.Offset >= first.Offset && target.Offset <= last.Offset) ||
            (target.Field == first.Field && first.Field < last.Field && target.Offset >= first.Offset) ||
            (target.Field == last.Field && first.Field < last.Field && target.Offset <= last.Offset);
        if (!copy && insideSource) return false;

        var dest = _fields[target.Field];
        int destOffset = Math.Clamp(target.Offset, 0, dest.Model.Text.Length);
        if (dest.Model.SplitsToken(dest.Model.Text.Insert(destOffset, "X"))) return false;

        // Same-field move or copy: preserve inline marks and keep single-step Undo.
        if (first.Field == last.Field && first.Field == target.Field)
        {
            var f = _fields[first.Field];
            var model = f.Model;
            int a = Math.Clamp(first.Offset, 0, model.Text.Length);
            int b = Math.Clamp(last.Offset, a, model.Text.Length);
            if (b <= a) return false;
            if (!copy && model.SplitsToken(model.Text.Remove(a, b - a))) return false;

            var sliceText = model.Text[a..b];
            var sliceMarks = f.Kind == "codeBlock" ? null : Enumerable.Range(a, b - a).Select(model.At).ToArray();
            bool hasTokens = sliceMarks != null && Array.Exists(sliceMarks, m => m.Token != null);

            ClearRange();
            if (!hasTokens)
            {
                Remember();
                int insertAt = !copy && destOffset > a ? destOffset - sliceText.Length : destOffset;
                var updated = copy
                    ? model.Text.Insert(destOffset, sliceText)
                    : model.Text.Remove(a, b - a).Insert(insertAt, sliceText);
                model.Change(updated, insertAt);
                if (sliceMarks != null) model.RestoreMarks(insertAt, sliceMarks);
                if (f.Box != null) f.Box.Text = model.Text;
                Commit(f);
                Edit(first.Field, insertAt + sliceText.Length);
                SetFieldSelection(f, insertAt, insertAt + sliceText.Length);
                return true;
            }
            // Token-containing single-field move/copy via Markdown splice (single-step Undo).
            var sliceMd = model.Serialize(a, b, cell: f.Kind == "cell");
            string nextMd;
            int finalCaret;
            if (copy)
            {
                nextMd = model.Serialize(0, destOffset, cell: f.Kind == "cell") + sliceMd +
                    model.Serialize(destOffset, cell: f.Kind == "cell");
                finalCaret = destOffset + sliceText.Length;
            }
            else if (destOffset <= a)
            {
                nextMd = model.Serialize(0, destOffset, cell: f.Kind == "cell") + sliceMd +
                    model.Serialize(destOffset, a, cell: f.Kind == "cell") +
                    model.Serialize(b, cell: f.Kind == "cell");
                finalCaret = destOffset + sliceText.Length;
            }
            else
            {
                nextMd = model.Serialize(0, a, cell: f.Kind == "cell") +
                    model.Serialize(b, destOffset, cell: f.Kind == "cell") + sliceMd +
                    model.Serialize(destOffset, cell: f.Kind == "cell");
                finalCaret = destOffset;
            }
            var prefix = f.Tail ? Separator(f.Start) : "";
            Replace(f.Start, f.End, prefix + nextMd, first.Field, finalCaret);
            return true;
        }

        // Cross-field move or copy.
        if (first.Field == last.Field)
        {
            var src = _fields[first.Field];
            int a = Math.Clamp(first.Offset, 0, src.Model.Text.Length);
            int b = Math.Clamp(last.Offset, a, src.Model.Text.Length);
            if (b <= a) return false;
            if (!copy && src.Model.SplitsToken(src.Model.Text.Remove(a, b - a))) return false;

            var rawText = src.Model.Text[a..b];
            var insertPlain = dest.Kind is "cell" or "figure" ? rawText.ReplaceLineEndings(" ") : rawText;
            var sliceMarks = src.Kind == "codeBlock" || dest.Kind == "codeBlock"
                ? null
                : Enumerable.Range(a, b - a).Select(src.Model.At).ToArray();
            bool hasTokens = sliceMarks != null && Array.Exists(sliceMarks, m => m.Token != null);

            ClearRange();
            if (!hasTokens && insertPlain.Length == rawText.Length)
            {
                Remember();
                void ApplyDest()
                {
                    var updated = dest.Model.Text.Insert(destOffset, insertPlain);
                    dest.Model.Change(updated, destOffset);
                    if (sliceMarks != null) dest.Model.RestoreMarks(destOffset, sliceMarks);
                    if (dest.Box != null) dest.Box.Text = dest.Model.Text;
                    Commit(dest, schedule: false);
                }
                void ApplySrc()
                {
                    if (copy) return;
                    var updated = src.Model.Text.Remove(a, b - a);
                    src.Model.Change(updated, a);
                    if (src.Box != null) src.Box.Text = src.Model.Text;
                    Commit(src, schedule: false);
                }
                // Commit higher offset field first so lower field offsets remain valid.
                if (target.Field > first.Field) { ApplyDest(); ApplySrc(); }
                else { ApplySrc(); ApplyDest(); }
                Schedule();
                Edit(target.Field, destOffset + insertPlain.Length);
                SetFieldSelection(dest, destOffset, destOffset + insertPlain.Length);
                return true;
            }
        }

        // Multi-field or token-bearing cross-field drag: safely preserve protected blocks & single-step Undo.
        var parts = new List<string>(last.Field - first.Field + 1);
        for (int i = first.Field; i <= last.Field; i++)
        {
            var f = _fields[i];
            int s = i == first.Field ? Math.Clamp(first.Offset, 0, f.Model.Text.Length) : 0;
            int e = i == last.Field ? Math.Clamp(last.Offset, 0, f.Model.Text.Length) : f.Model.Text.Length;
            if (e <= s) continue;
            parts.Add(dest.Kind == "codeBlock" ? f.Model.Text[s..e] : f.Model.Serialize(s, e, cell: dest.Kind == "cell"));
        }
        if (parts.Count == 0) return false;
        var sep = dest.Kind is "cell" or "figure" ? " " : dest.Kind == "codeBlock" ? _nl : " ";
        var payload = string.Join(sep, parts);
        if (dest.Kind is "cell" or "figure") payload = payload.ReplaceLineEndings(" ");

        ClearRange();
        Remember();
        // Perform mutations in reverse field order so earlier field spans stay valid.
        bool destInserted = false;
        void InsertIntoDest()
        {
            if (destInserted) return;
            destInserted = true;
            if (dest.Kind == "codeBlock")
            {
                var updated = dest.Model.Text.Insert(destOffset, payload);
                dest.Model.Change(updated, destOffset);
                if (dest.Box != null) dest.Box.Text = dest.Model.Text;
                Commit(dest, schedule: false);
            }
            else
            {
                var lineStart = LineStart(Markdown, dest.Start);
                var quoteCont = dest.Kind is "quote" or "callout"
                    ? (QuoteContinuationPrefix(Markdown.AsSpan(lineStart, Math.Max(0, dest.Start - lineStart))) is { Length: > 0 } q ? q : "> ")
                    : "";
                var prefix = dest.Tail ? Separator(dest.Start) : "";
                var spliced = (dest.Model.Serialize(0, destOffset, cell: dest.Kind == "cell") + payload +
                    dest.Model.Serialize(destOffset, cell: dest.Kind == "cell")).ReplaceLineEndings(_nl + quoteCont);
                int delta = prefix.Length + spliced.Length - (dest.End - dest.Start);
                Markdown = Markdown[..dest.Start] + prefix + spliced + Markdown[dest.End..];
                dest.Start += prefix.Length;
                dest.End = dest.Start + spliced.Length;
                ShiftFields(target.Field + 1, dest.Start, delta);
            }
        }

        if (target.Field > last.Field) InsertIntoDest();
        if (!copy)
        {
            for (int i = last.Field; i >= first.Field; i--)
            {
                var f = _fields[i];
                int s = i == first.Field ? Math.Clamp(first.Offset, 0, f.Model.Text.Length) : 0;
                int e = i == last.Field ? Math.Clamp(last.Offset, 0, f.Model.Text.Length) : f.Model.Text.Length;
                if (e <= s) continue;
                var next = f.Model.Text[..s] + f.Model.Text[e..];
                if (f.Model.SplitsToken(next)) continue;
                f.Model.Change(next, s);
                if (f.Box != null) f.Box.Text = f.Model.Text;
                Commit(f, schedule: false);
            }
        }
        if (target.Field < first.Field) InsertIntoDest();

        Render(Markdown);
        Edit(Math.Clamp(target.Field, 0, Math.Max(0, _fields.Count - 1)));
        Schedule();
        return true;
    }
}
