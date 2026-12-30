using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Textra.Engine;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    // Capture on the window: loading a hovered topic rebuilds the editor's visual tree.
    void BeginTopicDrag(MainWindow shell, BlockTransfer block, PointerEventArgs press)
    {
        var pointer = press.Pointer;
        var session = shell.Session;
        var manual = session.ActiveManual;
        var tree = shell.C<TreeView>("Tree");
        var scroller = tree.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        var position = press.GetPosition(shell);
        var previousCursor = shell.Cursor;
        var move = new Cursor(StandardCursorType.DragMove);
        var copy = new Cursor(StandardCursorType.DragCopy);
        string? hover = null;
        long since = 0;
        bool done = false;
        Task opening = Task.CompletedTask;
        TreeViewItem? highlighted = null;
        var ctrl = press.KeyModifiers.HasFlag(KeyModifiers.Control);
        pointer.Capture(shell);
        CancelDrag();
        HideBlockHandle();
        if (pointer.Captured != shell) return;
        shell.AddHandler(PointerMovedEvent, Moved, RoutingStrategies.Tunnel, true);
        shell.AddHandler(PointerReleasedEvent, Released, RoutingStrategies.Tunnel, true);
        shell.AddHandler(PointerPressedEvent, Pressed, RoutingStrategies.Tunnel, true);
        shell.AddHandler(PointerWheelChangedEvent, Wheel, RoutingStrategies.Tunnel, true);
        shell.AddHandler(KeyDownEvent, Key, RoutingStrategies.Tunnel, true);
        shell.PointerCaptureLost += Lost;
        timer.Tick += Tick;
        timer.Start();
        Update(false);

        bool Active() => shell.ActiveEditor is EditorHost host && host.Visual == this && IsEffectivelyVisible &&
            manual?.Docs == session.ActiveManual?.Docs && Topic == session.TopicPath;
        bool Over(Control c, out Point point)
        {
            point = shell.TranslatePoint(position,c) ?? new Point(-1,-1);
            return c.IsEffectivelyVisible && new Rect(c.Bounds.Size).Contains(point);
        }
        void Scroll(ScrollViewer target, double delta)
        {
            target.Offset = new Vector(target.Offset.X, Math.Clamp(target.Offset.Y + delta, 0, Math.Max(0,target.Extent.Height-target.Viewport.Height)));
        }
        void Edge(ScrollViewer target, double y)
        {
            if (y < 30) Scroll(target,-Math.Max(3,30-y));
            else if (target.Bounds.Height-y < 30) Scroll(target,Math.Max(3,30-target.Bounds.Height+y));
        }
        void Update(bool tick)
        {
            if (done) return;
            shell.Cursor = ctrl ? copy : move;
            TreeViewItem? item = null;
            _blockDropLine.IsVisible = false;
            _dragBlockTarget = -1;
            if (Over(tree,out var p))
            {
                if (tick && scroller != null && Over(scroller,out var local)) Edge(scroller,local.Y);
                item = (tree.InputHitTest(p) as Visual)?.FindAncestorOfType<TreeViewItem>(true);
            }
            else if (Active() && Over(this,out var at) && shell.TranslatePoint(position,_page) is { } page)
            {
                if (tick) Edge(this,at.Y);
                ShowBlockDrop(page.Y);
            }
            if (highlighted != item)
            {
                highlighted?.ClearValue(OpacityProperty);
                highlighted = item;
                if (item != null) item.Opacity = .65;
            }
            var topic = (item?.DataContext as TopicNode)?.RelativePath;
            if (hover != topic) { hover = topic; since = Environment.TickCount64; }
            if (topic != null && topic != Topic && opening.IsCompleted && Environment.TickCount64 - since >= 450)
            {
                since = Environment.TickCount64;
                opening = shell.Try(() => session.OpenTopic(topic, hover:true));
            }
        }
        void Tick(object? sender, EventArgs e) => Update(true);
        void Moved(object? sender, PointerEventArgs e)
        {
            if (e.Pointer != pointer) return;
            position = e.GetPosition(shell);
            ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            Update(false); e.Handled = true;
        }
        void Wheel(object? sender, PointerWheelEventArgs e)
        {
            if (Over(tree,out _) && scroller != null) Scroll(scroller,-e.Delta.Y*48);
            else if (Over(this,out _)) Scroll(this,-e.Delta.Y*48);
            Update(false); e.Handled = true;
        }
        void Pressed(object? sender, PointerPressedEventArgs e) { e.Handled = true; End(-1); }
        void Lost(object? sender, PointerCaptureLostEventArgs e) { if (e.Pointer == pointer) End(-1); }
        void Key(object? sender, KeyEventArgs e)
        {
            if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; End(-1); }
        }
        void Released(object? sender, PointerReleasedEventArgs e)
        {
            if (e.Pointer != pointer) return;
            position = e.GetPosition(shell); ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            Update(false); e.Handled = true;
            End(_dragBlockTarget);
        }
        void End(int target)
        {
            if (done) return;
            done = true;
            timer.Stop();
            highlighted?.ClearValue(OpacityProperty);
            shell.RemoveHandler(PointerMovedEvent, Moved);
            shell.RemoveHandler(PointerReleasedEvent, Released);
            shell.RemoveHandler(PointerPressedEvent, Pressed);
            shell.RemoveHandler(PointerWheelChangedEvent, Wheel);
            shell.RemoveHandler(KeyDownEvent, Key);
            shell.PointerCaptureLost -= Lost;
            if (pointer.Captured == shell) pointer.Capture(null);
            shell.Cursor = previousCursor;
            move.Dispose(); copy.Dispose();
            _blockDropLine.IsVisible = false;
            var destination = Topic;
            _ = shell.Try(async () =>
            {
                await opening;
                if (!Active()) return;
                if (target < 0 || Topic != destination)
                {
                    if (Topic != block.Topic) await session.OpenTopic(block.Topic);
                    return;
                }
                if (Topic == block.Topic && Markdown != block.Body) throw new IOException(L.T("Recovery_Changed"));
                if (ctrl)
                {
                    InsertBlock(target,block.Text,block.Folder);
                    shell.TabGroups.PromoteHover(Topic);
                }
                else if (Topic == block.Topic) MoveBlock(block.Index,target);
                else if (InsertedBlock(target,block.Text,block.Folder) is { } next)
                {
                    if (Markdown != session.SavedBody) throw new IOException(L.T("Recovery_Changed"));
                    session.Documents.TransferBlock(block.Topic,block.Body,block.Without,Topic,Markdown,next);
                    session.UpdateSavedBody(next);
                    shell.TabGroups.PromoteHover(Topic);
                    var source = TopicDocument.ForEditor(SourceText.Analyze(Text.Read(session.FileOf(Topic))),next);
                    await shell.ActiveEditor.Load(session.EditorData(Topic,source));
                    if (target < _slots.Count) Edit(_slots[target].FirstField);
                    await session.Refresh();
                }
            });
        }
    }
}
