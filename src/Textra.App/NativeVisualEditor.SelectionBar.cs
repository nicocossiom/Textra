using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    internal Dictionary<string, (string Path, string Title)> SelectionTools { get; } = [];
    private readonly Canvas _selectionLayer = new();
    private readonly Border _selectionBar = new()
    {
        Name = "SelectionTools", IsVisible = false, CornerRadius = new(8),
        BorderThickness = new(1), Padding = new(3),
        BoxShadow = BoxShadows.Parse("0 6 18 0 #2E000000")
    };
    private static readonly Cursor ToolCursor = new(StandardCursorType.Hand);
    private int _toolSize = 28;
    private bool _selectionPending;

    private static PathIcon SelectionIcon(string id) => new()
    {
        Data = Ui.Icon(id switch { "bold" => "Bold", "italic" => "Italic", "code" => "InlineCode", _ => "Link" }),
        Width = 17, Height = 17
    };

    private void InitializeSelectionBar()
    {
        _selectionLayer.Children.Add(_selectionBar);
        _selectionBar.Bind(BackgroundProperty, _selectionBar.GetResourceObservable("Canvas"));
        _selectionBar.Bind(Border.BorderBrushProperty, _selectionBar.GetResourceObservable("Line"));
        AddHandler(PointerReleasedEvent, (_, _) => QueueSelectionBar(), RoutingStrategies.Bubble, true);
        AddHandler(KeyUpEvent, (_, _) => QueueSelectionBar(), RoutingStrategies.Bubble, true);
        LostFocus += (_, _) => QueueSelectionBar();
        ScrollChanged += (_, e) => { if (e.OffsetDelta.Y != 0) QueueSelectionBar(); };
        SizeChanged += (_, _) => QueueSelectionBar();
    }

    private void QueueSelectionBar()
    {
        if (_selectionPending) return;
        _selectionPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _selectionPending = false;
            ShowSelectionBar();
        }, DispatcherPriority.Loaded);
    }

    private void ShowSelectionBar()
    {
        _selectionBar.IsVisible = false;
        if (_dragging || _selectedCells != null || VimMode == "normal" || _current is not { Box: { IsFocused: true } curBox } current ||
            current.Kind == "codeBlock") return;
        VisualField? first = curBox;
        VisualField? last = curBox;
        if (_endSelection != null)
        {
            var range = OrderedRange();
            first = _fields[range.First.Field].Box ?? curBox;
            last = _fields[range.Last.Field].Box ?? curBox;
        }
        else if (VisualMode)
        {
            int head = _fields.IndexOf(current);
            if (_anchorField < 0 || _anchorField >= _fields.Count || head < 0) return;
            first = _fields[Math.Min(head, _anchorField)].Box ?? curBox;
            last = _fields[Math.Max(head, _anchorField)].Box ?? curBox;
        }
        else if (first.SelectionStart == first.SelectionEnd) return;
        var a = first.LayoutForNavigation?.HitTestTextPosition(Math.Min(first.SelectionStart, first.SelectionEnd));
        var b = last.LayoutForNavigation?.HitTestTextPosition(Math.Max(last.SelectionStart, last.SelectionEnd));
        if (a == null || b == null || first.TranslatePoint(a.Value.TopLeft, this) is not { } top ||
            last.TranslatePoint(b.Value.BottomRight, this) is not { } bottom || bottom.Y < 0 || top.Y > Viewport.Height) return;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
        foreach (var id in new[] { "bold", "italic", "code", "link" })
        {
            var title = SelectionTools.TryGetValue(id, out var tool) ? tool.Title :
                L.Native(id == "link" ? "slash.link.label" : "tb." + id);
            var icon = SelectionIcon(id);
            var button = EditorControls.Tool("Floating_" + id, icon, title, () =>
            {
                _selectionBar.IsVisible = false;
                Format(id);
                QueueSelectionBar();
            });
            button.Width = button.Height = _toolSize;
            button.MinHeight = 0;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            button.Bind(ForegroundProperty, button.GetResourceObservable("Muted"));
            button.Padding = default;
            button.CornerRadius = new(6);
            button.Cursor = ToolCursor;
            if (id switch { "bold" => Style.Bold, "italic" => Style.Italic, "code" => Style.Code, _ => Style.Link != null })
                button.Bind(BackgroundProperty, button.GetResourceObservable("Line"));
            row.Children.Add(button);
        }
        _selectionBar.Child = row;
        double width = 4 * _toolSize + 11;
        var x = Math.Clamp(top.X, 4, Math.Max(4, Viewport.Width - width - 8));
        var y = top.Y - _toolSize - 14;
        if (y < 0) y = Math.Clamp(bottom.Y + 6, 4, Math.Max(4, Viewport.Height - _toolSize - 12));
        foreach (var slot in _realized)
        {
            if (slot.ConditionLabels == null) continue;
            foreach (var label in slot.ConditionLabels)
            {
                if (label.TranslatePoint(default, this) is not { } origin) continue;
                var bounds = new Rect(origin, label.Bounds.Size);
                if (bounds.Intersects(new Rect(x, y, width, _toolSize + 8)) && bounds.Right + width + 16 <= Viewport.Width)
                    x = bounds.Right + 8;
            }
        }
        if (y + _toolSize + 8 > Viewport.Height || this.TranslatePoint(new Point(x, y), _selectionLayer) is not { } at) return;
        Canvas.SetLeft(_selectionBar, at.X);
        Canvas.SetTop(_selectionBar, at.Y);
        _selectionBar.IsVisible = true;
    }
}
