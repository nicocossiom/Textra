using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace Textra.App;

/// <summary>A separate window with an editor group: its tabs and its editor, like any other group.</summary>
internal sealed class GroupWindow : Window
{
    public GroupWindow(Group group)
    {
        Group = group;
        Content = group.Root;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        MinWidth = 320;
        MinHeight = 240;
        FontFamily = new FontFamily("fonts:Inter#Inter");
        FontSize = 13;
        Name = "FloatingWindow" + group.Id;
        this.Bind(BackgroundProperty, this.GetResourceObservable("Panel"));
    }

    public Group Group { get; }
    /// <summary>The app closes it (the group is already gone): nothing to ask and nothing to remove.</summary>
    public bool IsClosing;
}

/// <summary>What is saved of a separate window: its group and where it was.</summary>
public sealed record SavedWindow(string Group, int X, int Y, double Width, double Height);

/// <summary>
/// Dropping a tab outside the editor or choosing «Move into New Window» opens a window with its own group. With a single tab the window shows no bar (the system
/// title carries the topic's); the bars appear as soon as a tab is dragged, so it can be dropped on them. Moving the
/// window by its title docks it where it is dropped, with the same zones and the same shadow as a tab (holding Ctrl
/// prevents it; Escape cancels). A double click on the title sends it back to the main window instead of maximizing
/// it. Closing the window closes its tabs.
/// </summary>
internal sealed partial class EditorGroups
{
    internal GroupWindow? FloatingWindow => _floating.GetValueOrDefault(_group);
    private readonly Dictionary<Group, GroupWindow> _floating = [];
    private DispatcherTimer? _saveWindows;

    private static readonly Size FloatingSize = new(760, 640);
    /// <summary>Separate windows in order of activation, the last one first: the one on top gets what is dropped.</summary>
    private readonly List<Group> _floatingOrder = [];
    /// <summary>A tab is being dragged or a separate window moved: hidden bars are shown.</summary>
    private bool _dragging;
    private Group? _movingWindow;

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    private const uint WmEnterSizeMove = 0x0231, WmExitSizeMove = 0x0232, WmMoving = 0x0216, WmNcLButtonDblClk = 0x00A3;
    private const int HtCaption = 2, EscapeKey = 0x1B;

    private IEnumerable<Group> FloatingByOrder => _floatingOrder.Where(_floating.ContainsKey).Concat(_floating.Keys).Distinct();

    /// <summary>A separate window with a single tab shows no bar, except while something else is dragged.</summary>
    private void RenderHeaders()
    {
        foreach (var g in _floating.Keys)
            g.Header.IsVisible = !(g.Tabs.Count <= 1 && (!_dragging || g == _movingWindow));
    }

    private void Dragging(bool on, Group? window = null)
    {
        _dragging = on;
        _movingWindow = on ? window : null;
        RenderHeaders();
    }

    /// <summary>
    /// Moving the window by its title: the system moves it and, on each WM_MOVING, we look at what is under the cursor
    /// (not under the window). On release (WM_EXITSIZEMOVE) it docks if there is a target. Escape puts the window back
    /// where it was and also ends with WM_EXITSIZEMOVE: if it is where it started, it does not dock.
    /// </summary>
    private void PrepareMove(GroupWindow v)
    {
        if (!OperatingSystem.IsWindows()) return;
        var g = v.Group;
        var start = default(PixelPoint);
        var moving = false;
        Target? target = null;
        Win32Properties.AddWndProcHookCallback(v, (IntPtr _, uint message, IntPtr w, IntPtr _, ref bool done) =>
        {
            switch (message)
            {
                case WmEnterSizeMove:
                    start = v.Position;
                    moving = false;
                    target = null;
                    break;
                case WmMoving:
                    if (!moving) Dragging(true, g);
                    moving = true;
                    target = !CtrlPressed && GetCursorPos(out var c) ? WindowTarget(g, shell.PointToClient(new PixelPoint(c.X, c.Y))) : null;
                    SetShadow(target);
                    break;
                case WmExitSizeMove:
                    _shadow?.Hide();
                    var d = target;
                    var canceled = (GetAsyncKeyState(EscapeKey) & 0x8000) != 0 || v.Position == start;
                    target = null;
                    if (moving) Dragging(false);
                    if (moving && d != null && !canceled) Dispatcher.UIThread.Post(() => _ = shell.Try(() => DockIn(g, d)));
                    moving = false;
                    break;
                case WmNcLButtonDblClk when w == HtCaption:
                    done = true;
                    Dispatcher.UIThread.Post(() => _ = shell.Try(() => DockGroup(g)));
                    break;
            }
            return IntPtr.Zero;
        });
    }

    /// <summary>
    /// For the tests: the same as dropping separate window <paramref name="id"/> after moving it by its title with the
    /// cursor at that point of the editing area (in fractions of its width and height). The system's move loop cannot
    /// be simulated from outside; what it does on release can. Returns whether there was a target.
    /// </summary>
    internal async Task<bool> DropWindow(int id, double fx, double fy)
    {
        if (_floating.Keys.FirstOrDefault(g => g.Id == id) is not { } g) return false;
        var area = InWindow(_groupsPanel);
        var d = WindowTarget(g, new Point(area.X + area.Width * fx, area.Y + area.Height * fy));
        if (d == null) return false;
        await DockIn(g, d);
        return true;
    }

    /// <summary>Where the whole separate window would land if dropped with the cursor at <paramref name="p"/>.</summary>
    private Target? WindowTarget(Group g, Point p) =>
        g.Tabs.Count == 0 ? null : ComputeTarget(new Drag(g, g.Active ?? g.Tabs[0], p), p, window: true);

    /// <summary>Docks a separate window at the target: all its tabs go to one group, the active one stays active.</summary>
    internal async Task DockIn(Group g, Target d)
    {
        if (!_floating.ContainsKey(g)) return;
        await shell.Session.Flush();
        Group to;
        if (d.Edge) to = await NewGroup(n => _tiling.Edge(n, d.Side!.Value));
        else if (d.Side is { } side) to = await NewGroup(n => _tiling.Split(d.Group!, n, side));
        else to = d.Group!;
        await Join(g, to, d.Index);
    }

    internal bool IsFloating(Group g) => _floating.ContainsKey(g);
    private bool IsAlive(Group g) => _tiling.Contains(g) || _floating.ContainsKey(g);
    /// <summary>A group can be closed if it is in a separate window or if another one is left in the main window.</summary>
    private bool CanClose(Group g) => _floating.ContainsKey(g) || (_tiling.Contains(g) && _tiling.Count > 1);

    /// <summary>Opens a window with a new group; returns when its editor is ready.</summary>
    private async Task<Group> NewFloating(PixelPoint corner, Size size)
    {
        var view = new EditorHost();
        var g = new Group(shell, view, _nextGroup++);
        PrepareBar(g);
        var v = new GroupWindow(g)
        {
            Width = Math.Max(320, size.Width), Height = Math.Max(240, size.Height), Position = corner,
            RequestedThemeVariant = shell.RequestedThemeVariant,
        };
        v.Bind(Window.IconProperty, v.GetResourceObservable("TextraWindowIcon"));
        _floating[g] = v;
        PrepareDrag(v);
        PrepareMove(v);
        v.AddHandler(InputElement.KeyDownEvent, (_, e) => shell.Actions.KeyboardShortcut(e), RoutingStrategies.Tunnel);
        v.Activated += (_, _) =>
        {
            _floatingOrder.Remove(g);
            _floatingOrder.Insert(0, g);
        };
        v.Closing += (_, e) =>
        {
            if (v.IsClosing || shell.ClosingWindow) return;
            // the user closes it: first what was typed is flushed and another group takes over
            e.Cancel = true;
            _ = shell.Try(() => CloseGroup(g));
        };
        v.PositionChanged += (_, _) => SaveWindowsLater();
        v.SizeChanged += (_, _) => SaveWindowsLater();
        RenderHeaders();
        FloatingTitle(g);
        v.Show(shell);
        // the shadow showed the whole window: the system title and border come out of the requested height, so it does
        // not go past where it was shown (nor end up under the taskbar)
        if (v.FrameSize is { } frame && frame.Height > v.ClientSize.Height)
            v.Height = Math.Max(240, v.Height - (frame.Height - v.ClientSize.Height));
        RenderGroups();
        await Launch(g);
        return g;
    }

    /// <summary>The separate window carries the title of the topic it shows.</summary>
    private void FloatingTitle(Group g)
    {
        if (!_floating.TryGetValue(g, out var v)) return;
        var topic = g == _group ? shell.Session.TopicPath : g.Topic;
        v.Title = (topic != null && shell.Session.ActiveManual != null ? TabTitle(topic) + " - " : "") + (shell.Session.ActiveManual?.Config.Document.Title is { Length: > 0 } t ? t : "Textra");
    }

    /// <summary>
    /// Leaves a group with no topic: the last one of the main window does not go away, it shows «No topic open». If it
    /// is the active one, the panels are left with no topic.
    /// </summary>
    private void Clear(Group g)
    {
        g.Tabs.Clear();
        g.Topic = g.Active = null;
        g.Body = "";
        if (g == _group)
        {
            shell.Session.InvalidateTopic();
            shell.Session.UpdateSavedBody("");
            shell.Diagnostics.ShowProblems();
        }
        RenderTabs();
    }

    private void RemoveFloating(Group g)
    {
        if (!_floating.Remove(g, out var v)) return;
        _groupUsage.Remove(g);
        _floatingOrder.Remove(g);
        g.DetachEditor();
        v.IsClosing = true;
        v.Close();
        RenderGroups();
    }

    /// <summary>Takes the tab to a new window, next to the main one.</summary>
    internal async Task MoveToWindow(string? path = null, Group? from = null)
    {
        from ??= _group;
        path ??= from == _group ? _active : from.Active;
        if (path == null || shell.Session.ActiveManual == null) return;
        // the only tab of a separate window is already separate
        if (from.Tabs.Count == 1 && _floating.ContainsKey(from)) return;
        var scale = shell.RenderScaling;
        var corner = new PixelPoint(shell.Position.X + (int)(80 * scale), shell.Position.Y + (int)(80 * scale));
        var to = await NewFloating(corner, FloatingSize);
        await MoveTab(path, from, to);
    }

    /// <summary>Puts the tabs of a separate window back in the main window's last used group and closes it.</summary>
    internal async Task DockGroup(Group? g = null)
    {
        g ??= _group;
        if (!_floating.ContainsKey(g)) return;
        await shell.Session.Flush();
        await Join(g, _groupUsage.FirstOrDefault(_tiling.Contains) ?? _tiling.Leaves.First(), null);
    }

    /// <summary>Moves all the tabs of a separate window to another group (at that spot of its bar) and closes it.</summary>
    private async Task Join(Group g, Group to, int? index)
    {
        var active = g == _group ? _active : g.Active;
        var i = Math.Clamp(index ?? to.Tabs.Count, 0, to.Tabs.Count);
        foreach (var p in g.Tabs.ToList())
        {
            var existing = to.Tabs.IndexOf(p);
            if (existing >= 0)
            {
                to.Tabs.RemoveAt(existing);
                if (existing < i) i--;
            }
            to.Tabs.Insert(i++, p);
        }
        await Activate(to);
        RemoveFloating(g);
        if (active != null) await shell.Session.OpenTopic(active);
        if (_floating.TryGetValue(to, out var window)) window.Activate();
        else shell.Activate();
        RenderTabs();
        SaveGroups();
    }

    private void SaveWindowsLater()
    {
        if (_saveWindows == null)
        {
            _saveWindows = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _saveWindows.Tick += (_, _) => { _saveWindows.Stop(); SaveGroups(); };
        }
        _saveWindows.Stop();
        _saveWindows.Start();
    }

    internal void Dispose()
    {
        _saveWindows?.Stop();
        _saveGroupsTimer?.Stop();
        _shadow?.Dispose();
        _shadow = null;
        foreach (var g in Groups.ToList()) g.DetachEditor();
    }

    private List<SavedWindow> WindowsToSave() => _floating.Select(f =>
        new SavedWindow(f.Key.Id.ToString(), f.Value.Position.X, f.Value.Position.Y, f.Value.Width, f.Value.Height)).ToList();

    /// <summary>A saved window only comes back if it falls on some screen; otherwise, next to the main one.</summary>
    private PixelPoint VisiblePosition(SavedWindow w)
    {
        var screens = shell.Screens.All;
        var inside = screens.Any(s => s.WorkingArea.Contains(new PixelPoint(w.X + 40, w.Y + 20)));
        return inside ? new PixelPoint(w.X, w.Y) : new PixelPoint(shell.Position.X + 80, shell.Position.Y + 80);
    }
}
