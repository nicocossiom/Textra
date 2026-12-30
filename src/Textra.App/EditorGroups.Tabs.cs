using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// Outside the tab bar, the target depends on where the mouse is, and a translucent rectangle shows where it will land: over a
/// bar, as a tab at that spot; in the middle of a group, as one of its tabs; near an edge of a group, in a new group on
/// that side (half and half); in the 28 px band along the edge of the whole editing area (with two groups or more), in a
/// new group along that whole edge (a third). Escape or the right button cancel. No animations: the cursor and the
/// rectangle are the feedback.
/// </summary>
internal sealed partial class EditorGroups
{
    private readonly List<string> _recent = [];
    private readonly HashSet<string> _pinned = [];
    internal IReadOnlyList<string> Recent => _recent;

    private const double DragThreshold = 6;
    private const double EdgeBand = 28;

    internal sealed class Drag(Group from, string path, Point start)
    {
        public Group From { get; } = from;
        public string RelativePath { get; } = path;
        public Point Origin { get; } = start;
        public bool Started;
        public Target? Target;
    }

    /// <summary>
    /// Where a new separate window goes (in main window coordinates), kept inside the working area of the screen the
    /// mouse is on: not past its edges nor under the taskbar.
    /// </summary>
    private Rect OnScreen(Rect r, Point mouse)
    {
        var screen = shell.Screens.ScreenFromPoint(shell.PointToScreen(mouse)) ?? shell.Screens.Primary;
        if (screen == null) return r;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var width = Math.Min((int)Math.Round(r.Width * scale), area.Width);
        var height = Math.Min((int)Math.Round(r.Height * scale), area.Height);
        var corner = shell.PointToScreen(r.TopLeft);
        var x = Math.Clamp(corner.X, area.X, area.Right - width);
        var y = Math.Clamp(corner.Y, area.Y, area.Bottom - height);
        var inside = shell.PointToClient(new PixelPoint(x, y));
        return new Rect(inside, new Size(width / scale, height / scale));
    }

    /// <summary>
    /// Where the tab would land: in a group (with or without a spot in its bar), beside a group, on an edge or, outside
    /// the main window, in a separate window. The shadow is in main window coordinates.
    /// </summary>
    internal sealed record Target(Group? Group, int? Index, Side? Side, bool Edge, Rect Shadow, bool Float = false);

    private Drag? _drag;
    private TargetShadow? _shadow;
    /// <summary>For the tests: where the shadow was shown last (screen pixels).</summary>
    internal string LastShadow { get; private set; } = "";
    private Task _tabOpening = Task.CompletedTask;

    /// <summary>A mouse point in main window coordinates, whichever window it comes from.</summary>
    private Point Point(PointerEventArgs e)
    {
        if (e.Source is Visual v && TopLevel.GetTopLevel(v) is { } root && root != shell)
            return shell.PointToClient(root.PointToScreen(e.GetPosition(root)));
        return e.GetPosition(shell);
    }

    /// <summary>Tab dragging in a window: the main one or a separate one.</summary>
    internal void PrepareDrag(TopLevel window)
    {
        window.AddHandler(InputElement.PointerMovedEvent, (_, e) => MoveDrag(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (_drag is not { } a) return;
            _drag = null;
            if (!a.Started) return;
            FinishDrag();
            e.Handled = true;
            if (a.Target is { } d) _ = shell.Try(() => Drop(a, d));
            else SaveGroups();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (_drag is { Started: true } && !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed) CancelDrag();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || _drag is not { Started: true }) return;
            CancelDrag();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private void CancelDrag()
    {
        _drag = null;
        FinishDrag();
        RenderTabs();
    }

    private void FinishDrag()
    {
        shell.ReleaseMouse();
        Dragging(false);
        _shadow?.Hide();
        shell.Cursor = null;
    }

    private void MoveDrag(PointerEventArgs e)
    {
        if (_drag is not { } a) return;
        var p = Point(e);
        if (!a.Started)
        {
            if (!e.GetCurrentPoint(null).Properties.IsLeftButtonPressed) { _drag = null; return; }
            var threshold = Math.Max(DragThreshold, 4);
            if (Math.Abs(p.X - a.Origin.X) < threshold && Math.Abs(p.Y - a.Origin.Y) < threshold) return;
            a.Started = true;
            Dragging(true);
            // the editors are native windows: without capturing the mouse, they would take it when it passes over them
            if ((TopLevel.GetTopLevel(a.From.Root) ?? shell).TryGetPlatformHandle()?.Handle is { } h) shell.CaptureMouse(h);
        }
        // inside its own bar, the tab moves into place at once
        if (Contains(a.From.Header, p) && IsAlive(a.From))
        {
            a.Target = null;
            _shadow?.Hide();
            shell.Cursor = new Cursor(StandardCursorType.SizeWestEast);
            var i = IndexInBar(a.From, p);
            var before = a.From.Tabs.IndexOf(a.RelativePath);
            if (before >= 0 && i != before && i != before + 1)
            {
                a.From.Tabs.RemoveAt(before);
                a.From.Tabs.Insert(i > before ? i - 1 : i, a.RelativePath);
                RenderBar(a.From);
            }
            return;
        }
        a.Target = ComputeTarget(a, p);
        shell.Cursor = new Cursor(a.Target == null ? StandardCursorType.No : StandardCursorType.SizeAll);
        SetShadow(a.Target);
    }

    /// <summary>The translucent rectangle where the dragged item would land; with no target, nothing.</summary>
    private void SetShadow(Target? d)
    {
        if (d == null)
        {
            _shadow?.Hide();
            return;
        }
        _shadow ??= new TargetShadow();
        var color = (shell.FindResource("Accent") as ISolidColorBrush)?.Color ?? Colors.SteelBlue;
        var corner = shell.PointToScreen(d.Shadow.TopLeft);
        var scale = shell.RenderScaling;
        _shadow.Set(new PixelRect(corner.X, corner.Y, (int)(d.Shadow.Width * scale), (int)(d.Shadow.Height * scale)), color);
        LastShadow = $"{corner.X},{corner.Y},{(int)(d.Shadow.Width * scale)},{(int)(d.Shadow.Height * scale)}";
    }

    private bool Contains(Control c, Point inWindow) => c.IsVisible && InWindow(c).Contains(inWindow);

    /// <summary>Where a control is in main window coordinates, even if it is in a separate window.</summary>
    private Rect InWindow(Control c)
    {
        if (TopLevel.GetTopLevel(c) is not { } root || c.TranslatePoint(default, root) is not { } o) return default;
        if (root == shell) return new Rect(o, c.Bounds.Size);
        return new Rect(shell.PointToClient(root.PointToScreen(o)), c.Bounds.Size);
    }

    /// <summary>Spot in the bar: before the first tab whose middle is to the right of the mouse.</summary>
    private int IndexInBar(Group g, Point inWindow)
    {
        var x = inWindow.X - InWindow(g.Bar).X;
        var tabs = g.Bar.Children.ToList();
        for (var i = 0; i < tabs.Count; i++)
            if (tabs[i].Bounds.Center.X > x) return i;
        return tabs.Count;
    }

    /// <summary>With <paramref name="window"/>, what moves is a whole separate window (its entire group).</summary>
    private Target? ComputeTarget(Drag a, Point p, bool window = false)
    {
        var alone = !window && a.From.Tabs.Count == 1 && a.From.Tabs[0] == a.RelativePath;
        // separate windows are above the main one: they go first, on their bar or anywhere on the editor
        foreach (var g in FloatingByOrder)
        {
            if (window && g == a.From) continue;
            var r = InWindow(g.Root);
            if (!r.Contains(p)) continue;
            if (Contains(g.Header, p)) return alone && g == a.From ? null : new Target(g, IndexInBar(g, p), null, false, r);
            return g == a.From ? null : new Target(g, null, null, false, r);
        }
        foreach (var g in _tiling.Leaves)
        {
            if (!Contains(g.Header, p)) continue;
            return new Target(g, IndexInBar(g, p), null, false, InWindow(g.Root));
        }
        var area = InWindow(_groupsPanel);
        if (!area.Contains(p))
        {
            // outside every target (other panels or outside the window): a separate window, except for the only tab
            // of a separate window and for a window being moved, which only moves
            if (window || (alone && _floating.ContainsKey(a.From))) return null;
            var source = InWindow(a.From.Root).Size;
            var size = new Size(Math.Clamp(source.Width, 480, FloatingSize.Width), Math.Clamp(source.Height, 360, FloatingSize.Height));
            return new Target(null, null, null, false, OnScreen(new Rect(p - new Point(60, 16), size), p), Float: true);
        }
        if (_tiling.Count > 1)
        {
            var side = NearestSide(area, p, out var distance);
            if (distance < EdgeBand)
                return new Target(null, null, side, true, Part(area, side, 1.0 / 3));
        }
        foreach (var g in _tiling.Leaves)
        {
            var r = InWindow(g.Root);
            if (!r.Contains(p)) continue;
            var side = NearestSide(r, p, out _);
            var (nx, ny) = ((p.X - r.X) / r.Width, (p.Y - r.Y) / r.Height);
            var center = Math.Min(Math.Min(nx, 1 - nx), Math.Min(ny, 1 - ny)) >= 0.25;
            // dropping a whole group onto itself changes nothing
            if (g == a.From && (center || alone)) return null;
            return center ? new Target(g, null, null, false, r) : new Target(g, null, side, false, Part(r, side, 0.5));
        }
        return null;
    }

    private static Side NearestSide(Rect r, Point p, out double distance)
    {
        var sides = new (Side Side, double D)[] { (Side.Left, p.X - r.X), (Side.Right, r.Right - p.X), (Side.Top, p.Y - r.Y), (Side.Bottom, r.Bottom - p.Y) };
        var best = sides.MinBy(l => l.D);
        distance = best.D;
        return best.Side;
    }

    private static Rect Part(Rect r, Side side, double fraction) => side switch
    {
        Side.Left => new Rect(r.X, r.Y, r.Width * fraction, r.Height),
        Side.Right => new Rect(r.Right - r.Width * fraction, r.Y, r.Width * fraction, r.Height),
        Side.Top => new Rect(r.X, r.Y, r.Width, r.Height * fraction),
        _ => new Rect(r.X, r.Bottom - r.Height * fraction, r.Width, r.Height * fraction),
    };

    private async Task Drop(Drag a, Target d)
    {
        if (!IsAlive(a.From)) return;
        await _tabOpening;
        Group to;
        if (d.Float) to = await NewFloating(shell.PointToScreen(d.Shadow.TopLeft), d.Shadow.Size);
        else if (d.Edge) to = await NewGroup(n => _tiling.Edge(n, d.Side!.Value));
        else if (d.Side is { } side) to = await NewGroup(n => _tiling.Split(d.Group!, n, side));
        else to = d.Group!;
        await MoveTab(a.RelativePath, a.From, to, d.Index);
    }

    /// <summary>
    /// Takes a tab from one group to another (or to another spot in the same one). The group left without tabs goes
    /// away; otherwise it shows the tab that now holds that spot.
    /// </summary>
    private async Task MoveTab(string path, Group from, Group to, int? index = null)
    {
        await shell.Session.Flush();
        var i = from.Tabs.IndexOf(path);
        if (from == to)
        {
            if (i < 0) return;
            from.Tabs.RemoveAt(i);
            var j = Math.Clamp(index is { } k && k > i ? k - 1 : index ?? from.Tabs.Count, 0, from.Tabs.Count);
            from.Tabs.Insert(j, path);
            RenderTabs();
            SaveGroups();
            return;
        }
        if (i >= 0) from.Tabs.RemoveAt(i);
        var existing = to.Tabs.IndexOf(path);
        if (existing >= 0) to.Tabs.RemoveAt(existing);
        to.Tabs.Insert(Math.Clamp(index ?? to.Tabs.Count, 0, to.Tabs.Count), path);
        await Activate(to);
        await shell.Session.OpenTopic(path);
        if (from.Tabs.Count == 0)
        {
            if (CanClose(from)) Remove(from);
            else Clear(from);
        }
        // a command run meanwhile (joining the groups) may have taken the group away
        else if (IsAlive(from) && (from.Active == path || from.Topic == path)) await LoadWhenIdle(from, from.Tabs[Math.Clamp(i, 0, from.Tabs.Count - 1)]);
        RenderTabs();
        SaveGroups();
        // the tab is seen where it went: its window comes to the front
        if (_floating.TryGetValue(to, out var window)) window.Activate();
        else if (_floating.ContainsKey(from)) shell.Activate();
    }

    /// <summary>Moves the active tab to the next group (or to a new one, if there is none), like «Move into Next Group».</summary>
    internal async Task MoveToGroup(Side side)
    {
        if (_active is not { } path) return;
        var list = Groups.ToList();
        var i = list.IndexOf(_group);
        var next = side is Side.Right or Side.Bottom ? i + 1 : i - 1;
        if (next >= 0 && next < list.Count) await MoveTab(path, _group, list[next]);
        else if (_tabs.Count > 1 && _tiling.Contains(_group))
        {
            var from = _group;
            var created = await NewGroup(n => _tiling.Split(from, n, side));
            await MoveTab(path, from, created);
        }
    }

    // ---------------------------------------------------------------- each group's tabs

    internal void PromoteHover(string topic)
    {
        if (_group.HoverTab == topic) MarkTab(topic);
    }

    internal void MarkTab(string path, bool hover = false)
    {
        if (_group.HoverTab is { } previous && previous != path && !_pinned.Contains(previous))
            _tabs.Remove(previous);
        _group.HoverTab = hover && (!_tabs.Contains(path) || path == _group.HoverTab) ? path : null;
        if (!_tabs.Contains(path)) _tabs.Add(path);
        _active = path;
        if (!hover) { _recent.Remove(path); _recent.Insert(0, path); }
        RenderTabs();
        SaveGroups();
    }

    internal void CloseTabs()
    {
        foreach (var g in Groups)
        {
            g.HoverTab = null;
            g.Tabs.Clear();
            g.Active = null;
        }
        _pinned.Clear();
        RenderTabs();
    }

    internal void PruneTabs()
    {
        foreach (var g in Groups) g.Tabs.RemoveAll(p => !shell.Session.Exists(p));
        _pinned.RemoveWhere(p => !Groups.Any(g => g.Tabs.Contains(p)));
        RenderTabs();
    }

    // the manual's cover page already names the window: in the tree and the tabs it is «Home»
    private string TabTitle(string path) => path.StartsWith(MainWindow.Shared) ? path[MainWindow.Shared.Length..] : shell.Session.ActiveManual?.Topic(path) is { } t ? t.IsStart ? L.T("Tabs_Home") : t.Title : path;

    private void PrepareBar(Group g)
    {
        // with no tabs, in the editor's place: what to do to open a topic
        var icon = Ui.Render("Topic", "muted");
        icon.Width = icon.Height = 40;
        icon.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        var text = new TextBlock { Text = L.T("Tabs_NoTopicOpen"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        text.Classes.Add("muted");
        var hint = new TextBlock { Text = L.F("Tabs_NoTopicOpenHint", shell.Actions.GestureOf("search.topics")), FontSize = 12, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        hint.Classes.Add("muted");
        g.Empty.Children.Add(icon);
        g.Empty.Children.Add(text);
        g.Empty.Children.Add(hint);
        // a click on the empty part of the bar activates the group
        g.Header.PointerPressed += (_, e) =>
        {
            if (g != _group && e.GetCurrentPoint(g.Header).Properties.IsLeftButtonPressed) _ = shell.Try(() => Activate(g));
        };
    }

    internal void RenderTabs()
    {
        if (_tiling == null) return;
        foreach (var g in Groups)
        {
            RenderBar(g);
            FloatingTitle(g);
        }
        RenderHeaders();
    }

    private void RenderBar(Group g)
    {
        var bar = g.Bar;
        var empty = shell.Session.ActiveManual != null && g.Tabs.Count == 0;
        g.Editor.Control.IsVisible = !empty;
        g.Controls.Root.IsVisible = !empty;
        g.Inspector.Root.IsVisible = !empty && shell.Session.ActiveManual != null;
        g.Empty.IsVisible = empty;
        // unchanged tabs are not rebuilt: a menu open on a tab would close, and switching active tab updates classes in place
        var structure = $"{g.HoverTab}|{g == _group}|{CanClose(g)}|{_floating.ContainsKey(g)}|" +
            string.Join('|', g.Tabs.Select(p => $"{p}:{TabTitle(p)}:{_pinned.Contains(p)}:{shell.Navigation.Changes.GetValueOrDefault(p)}"));
        if (shell.Session.ActiveManual != null && structure == g.Signature && bar.Children.Count == g.Tabs.Count)
        {
            Control? activeTab = null;
            foreach (var child in bar.Children)
            {
                bool isActive = child is Border b && (string?)b.Tag == g.Active;
                child.Classes.Set("active", isActive);
                if (isActive) activeTab = child;
            }
            if (activeTab != null)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => activeTab.BringIntoView(), Avalonia.Threading.DispatcherPriority.Loaded);
            return;
        }
        g.Signature = structure;
        bar.Children.Clear();
        if (shell.Session.ActiveManual == null) return;
        foreach (var path in g.Tabs)
        {
            var pinned = _pinned.Contains(path);
            var changed = shell.Navigation.Changes.TryGetValue(path, out var change);
            // pinned, a dot instead of the cross; with changes, the change's letter before the cross (as in VS Code)
            var idle = pinned ? "Dot" : "Close";
            var close = Ui.Button(idle, pinned ? L.T("Tabs_PinnedTab") : shell.Actions.Help("tab.close"), () => _ = shell.Try(() => CloseTabOf(g, path)));
            close.Classes.Add("tab-close");
            close.Width = 22;
            close.Height = 22;
            close.MinHeight = 0;
            var title = TabTitle(path);
            var content = Ui.TextIcon(path.StartsWith(MainWindow.Shared) ? "Shared" : "Topic", title, "small muted");
            ((TextBlock)content.Children[1]).MaxWidth = 190;
            if (path == g.HoverTab) ((TextBlock)content.Children[1]).FontStyle = FontStyle.Italic;
            if (changed)
            {
                content.Children[1].Classes.Add("change-" + change);
                var letter = new TextBlock { Text = change.ToString(), Name = "TabChange" };
                letter.Classes.Add("change-letter");
                letter.Classes.Add("change-" + change);
                content.Children.Add(letter);
            }
            content.Children.Add(close);
            var tab = new Border { Child = content, Height = 32, Tag = path };
            tab.Classes.Add("editor-tab");
            if (path == g.Active) tab.Classes.Add("active");
            if (pinned || changed) tab.Classes.Add("marked");
            if (idle == "Dot" && !pinned)
            {
                tab.PointerEntered += (_, _) => ((PathIcon)close.Content!).Data = Ui.Icon("Close");
                tab.PointerExited += (_, _) => ((PathIcon)close.Content!).Data = Ui.Icon("Dot");
            }
            ToolTip.SetTip(tab, !changed ? shell.Session.FileOf(path) : L.F(change == 'A' ? "Tabs_TipAddedSinceCommit" : "Tabs_TipModifiedSinceCommit", shell.Session.FileOf(path)));
            Avalonia.Automation.AutomationProperties.SetName(tab, L.F("Tabs_TabName", title));
            tab.PointerPressed += async (_, e) =>
            {
                var properties = e.GetCurrentPoint(tab).Properties;
                if (properties.IsMiddleButtonPressed) await shell.Try(() => CloseTabOf(g, path));
                else if (properties.IsLeftButtonPressed)
                {
                    _drag = new Drag(g, path, Point(e));
                    _tabOpening = shell.Try(async () =>
                    {
                        if (g != _group) await Activate(g);
                        await shell.Session.OpenTopic(path);
                    });
                    await _tabOpening;
                }
            };
            var closeGroup = Ui.Entry(L.T("Tabs_CloseGroup"), "Close", () => _ = shell.Try(() => CloseGroup(g)), shell.Actions.GestureOf("group.close"));
            closeGroup.IsVisible = CanClose(g);
            var toWindow = Ui.Entry(L.T("Tabs_MoveIntoNewWindow"), "Window", () => _ = shell.Try(() => MoveToWindow(path, g)), shell.Actions.GestureOf("group.toWindow"));
            toWindow.IsVisible = g.Tabs.Count > 1 || !_floating.ContainsKey(g);
            var dock = Ui.Entry(L.T("Tabs_MoveBackToMainWindow"), "Window", () => _ = shell.Try(() => DockGroup(g)), shell.Actions.GestureOf("group.dock"));
            dock.IsVisible = _floating.ContainsKey(g);
            tab.ContextMenu = Ui.Menu(
                Ui.Entry(L.T("Common_Close"), "Close", () => _ = shell.Try(() => CloseTabOf(g, path)), shell.Actions.GestureOf("tab.close")),
                Ui.Entry(L.T("Tabs_CloseOthers"), null, () => _ = shell.Try(async () => { if (g != _group) await Activate(g); await CloseOthers(path); })),
                new Separator(),
                Ui.Entry(L.T("Tabs_OpenToTheRight"), "Split", () => _ = shell.Try(() => OpenToSide(path, Side.Right, g)), shell.Actions.GestureOf("editor.splitRight")),
                Ui.Entry(L.T("Tabs_OpenBelow"), "SplitDown", () => _ = shell.Try(() => OpenToSide(path, Side.Bottom, g))),
                Ui.Entry(L.T("Tabs_MoveIntoNextGroup"), "Right", () => _ = shell.Try(async () => { if (g != _group) await Activate(g); await shell.Session.OpenTopic(path); await MoveToGroup(Side.Right); })),
                toWindow,
                dock,
                Ui.Entry(L.T(pinned ? "Tabs_UnpinTab" : "Tabs_PinTab"), null, () =>
                {
                    if (!_pinned.Remove(path)) _pinned.Add(path);
                    RenderTabs();
                }),
                new Separator(),
                closeGroup,
                Ui.Entry(L.T("Tabs_RevealInContents"), "Topics", () => { shell.ShowPanel("topics"); shell.Navigation.Select(path); }),
                Ui.Entry(L.T("Tabs_CopyPath"), "Copy", () => _ = shell.CopyText(shell.Session.FileOf(path))));
            bar.Children.Add(tab);
        }
        // the active tab always in view, even if the bar is narrow
        if (bar.Children.FirstOrDefault(c => c.Classes.Contains("active")) is { } active)
            Avalonia.Threading.Dispatcher.UIThread.Post(() => active.BringIntoView(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private async Task CloseTabOf(Group g, string path)
    {
        if (g != _group) await Activate(g);
        await CloseTab(path);
    }

    /// <summary>Closes a tab of the active group; the last one of a group closes the group (if another one is left).</summary>
    internal async Task CloseTab(string? path)
    {
        if (path == null) return;
        var i = _tabs.IndexOf(path);
        if (i < 0) return;
        if (_tabs.Count <= 1)
        {
            if (CanClose(_group)) await CloseGroup();
            else
            {
                // the last group of the main window stays, empty
                await shell.Session.Flush();
                _tabs.Clear();
                _pinned.Remove(path);
                Clear(_group);
                SaveGroups();
            }
            return;
        }
        await shell.Session.Flush();
        _tabs.RemoveAt(i);
        if (!Groups.Any(g => g.Tabs.Contains(path))) _pinned.Remove(path);
        if (path == _active) await shell.Session.OpenTopic(_tabs[Math.Min(i, _tabs.Count - 1)]);
        else RenderTabs();
        SaveGroups();
    }

    private async Task CloseOthers(string path)
    {
        await shell.Session.OpenTopic(path);
        _tabs.RemoveAll(p => p != path && !_pinned.Contains(p));
        RenderTabs();
        SaveGroups();
    }

    internal async Task SwitchTab(int step)
    {
        if (_tabs.Count < 2 || _active == null) return;
        await shell.Session.OpenTopic(_tabs[(_tabs.IndexOf(_active) + step + _tabs.Count) % _tabs.Count]);
    }
}
