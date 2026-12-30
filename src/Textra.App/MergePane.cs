using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using DiffPlex.DiffBuilder;
using Textra.Engine;

namespace Textra.App;

/// <summary>One draft per file. Only the result document is ever written to Git.</summary>
internal sealed class MergePane : Grid
{
    internal TextEditor Result { get; } = Editor("MergeResult", false);
    private readonly TextEditor[] _views;
    private readonly Chunk[] _conflicts;
    private readonly List<Region>[] _regions = [[], [], [], []];
    private readonly TextBlock _count = Dialogs.Text("", "label");
    private readonly TextBlock _remaining = Dialogs.Text("", "muted");
    private readonly Button _acceptEdit;
    private readonly Button[] _whole = new Button[2];
    internal sealed class ScrollSettings
    {
        public bool Editors = true;
        public bool Preview;
    }
    private readonly ScrollSettings _links;
    internal CheckBox PreviewOption { get; }
    private int _wholeSide = -1;
    private readonly Action _changed;
    private int _current, _applying = -1;
    private bool _sync;
    private sealed class Region(int start, int end)
    {
        public int Start = start, End = end;
        public Choice? Choice;
        public bool Edited;
    }
    internal int Remaining => _regions[3].Count(r => r.Choice == null);
    private readonly TextBlock _scope = Dialogs.Text("", "label");
    internal bool HasEdits { get; private set; }
    internal bool Complete => _regions[3].All(r => r.Choice != null);

    private static TextEditor Editor(string name, bool readOnly = true) => new()
    {
        Name = name, ShowLineNumbers = true, WordWrap = true, IsReadOnly = readOnly,
        FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"), FontSize = 14, FontWeight = FontWeight.Normal,
        Padding = new Thickness(6), Background = Brushes.Transparent
    };

    internal MergePane(string file, List<Chunk> chunks, string original, string mine, string server,
        string mineLabel, string serverLabel, Action changed, ScrollSettings? links = null)
    {
        _links = links ?? new();
        _changed = changed;
        _conflicts = chunks.Where(c => c.IsConflict).ToArray();
        _views = [Editor("MergeMine"), Editor("MergeIncoming"), Editor("MergeBase"), Result];
        Margin = new Thickness(12, 0, 12, 0);
        RowDefinitions = new("Auto,*,6,Auto,*");
        var top = new Grid { ColumnDefinitions = new("*,*,0"), ColumnSpacing = 6 };
        var nav = new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Margin = new Thickness(0, 4) };
        _count.VerticalAlignment = _remaining.VerticalAlignment = VerticalAlignment.Center;
        Button ActionButton(string name, string label, Action click)
        {
            var button = Dialogs.Button(label);
            button.Name = name;
            button.Click += (_, _) => click();
            return button;
        }
        var ancestor = new CheckBox { Content = L.T("Merge_Base"), Name = "ShowAncestor" };
        ancestor.IsCheckedChanged += (_, _) =>
        {
            top.ColumnDefinitions[2].Width = ancestor.IsChecked == true ? GridLength.Star : new GridLength(0);
            top.Children[2].IsVisible = ancestor.IsChecked == true;
            Dispatcher.UIThread.Post(() => Go(_current), DispatcherPriority.Loaded);
        };
        nav.Children.AddRange([
            EditorControls.Tool("PreviousConflict", Ui.Render("ArrowUp"), L.T("Merge_Previous"), () => Go(_current - 1)),
            EditorControls.Tool("NextConflict", Ui.Render("ArrowDown"), L.T("Merge_Next"), () => Go(_current + 1)),
            _count, _remaining, ancestor]);
        var scope = Dialogs.Text(L.T("Merge_File"), "label");
        scope.Margin = new Thickness(14, 0, 0, 0);
        scope.VerticalAlignment = VerticalAlignment.Center;
        var fileActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        fileActions.Children.Add(scope);
        nav.Children.Add(fileActions);
        for (int i = 0; i < 2; i++)
        {
            int side = i;
            var button = _whole[i] = ActionButton(side == 0 ? "WholeYours" : "WholeIncoming",
                L.T(side == 0 ? "Merge_Yours" : "Merge_Incoming"), () => _ = ConfirmFile(side));
            button.Content = Ui.TextIcon(side == 0 ? "PanelLeft" : "PanelRight", L.T(side == 0 ? "Merge_Yours" : "Merge_Incoming"));
            ToolTip.SetTip(button, L.T(side == 0 ? "Merge_FileMine" : "Merge_FileIncoming"));
            fileActions.Children.Add(button);
        }
        var syncEditors = new CheckBox { Name = "SyncEditors", Content = L.T("Merge_SyncEditors") };
        var syncPreview = PreviewOption = new CheckBox { Name = "SyncPreview", Content = L.T("Merge_SyncPreview"),
            IsVisible = file.EndsWith(".md", StringComparison.OrdinalIgnoreCase) };
        var options = new Flyout { Content = syncPreview };
        var more = EditorControls.Tool("SyncOptions", Ui.Render("Down"), L.T("Merge_SyncPreview"),
            () => options.ShowAt(syncEditors));
        more.IsVisible = syncPreview.IsVisible;
        var syncOptions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 0, Margin = new Thickness(10, 0, 0, 0),
            Children = { syncEditors, more }
        };
        var toolbar = new DockPanel();
        DockPanel.SetDock(syncOptions, Dock.Right);
        toolbar.Children.AddRange([syncOptions, nav]);
        Children.Add(toolbar);
        Loaded += (_, _) =>
        {
            syncEditors.IsChecked = _links.Editors;
            syncPreview.IsChecked = _links.Preview;
        };
        syncEditors.IsCheckedChanged += (_, _) =>
        {
            _links.Editors = syncEditors.IsChecked == true;
            if (_links.Editors) SyncScroll(3);
        };
        syncPreview.IsCheckedChanged += (_, _) =>
        {
            _links.Preview = syncPreview.IsChecked == true;
            if (_links.Preview) SyncScroll(3);
        };
        SetRow(top, 1);
        Children.Add(top);
        string[] labels = [mineLabel, serverLabel, L.T("Merge_Base")];
        string[] texts = [mine, server, original];
        for (int i = 0; i < 4; i++)
        {
            int side = i;
            var editor = _views[i];
            var projected = new StringBuilder();
            foreach (var chunk in chunks)
            {
                if (!chunk.IsConflict) { projected.Append(chunk.Shared); continue; }
                int start = projected.Length;
                projected.Append(i switch { 1 => chunk.Server, 2 => chunk.Base, _ => chunk.Mine });
                _regions[i].Add(new(start, projected.Length));
            }
            editor.Text = i == 3 ? projected.ToString() : texts[i].Replace("\r\n", "\n");
            if (i != 3)
            {
                Align(_regions[i], projected.ToString(), editor.Document);
                var header = Dialogs.Text(labels[i], "label");
                header.TextWrapping = TextWrapping.NoWrap;
                header.TextTrimming = TextTrimming.CharacterEllipsis;
                header.Margin = new Thickness(8, 5);
                ToolTip.SetTip(header, labels[i]);
                var frame = new DockPanel();
                DockPanel.SetDock(header, Dock.Top);
                frame.Children.AddRange([header, i == 2 ? editor : WithActions(i)]);
                var box = Frame(frame);
                box.IsVisible = i != 2;
                SetColumn(box, i);
                top.Children.Add(box);
            }
            var view = editor.TextArea.TextView;
            view.LineTransformers.Add(new Highlight(this, side));
            editor.Loaded += (_, _) =>
            {
                if (editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
                    Link(scroll, side);
            };
            editor.TextArea.Caret.PositionChanged += (_, _) =>
            {
                if (_applying >= 0 || _sync || !editor.IsKeyboardFocusWithin) return;
                int index = _regions[side].FindIndex(r => editor.CaretOffset >= r.Start &&
                    (editor.CaretOffset < r.End || editor.CaretOffset == r.Start));
                if (index >= 0 && index != _current) { _current = index; Refresh(); }
            };
        }
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows };
        SetRow(splitter, 2);
        Children.Add(splitter);
        var actions = new WrapPanel { ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(0, 5) };
        var title = Dialogs.Text(L.T("Merge_Result"), "label");
        title.VerticalAlignment = VerticalAlignment.Center;
        _scope.VerticalAlignment = VerticalAlignment.Center;
        actions.Children.AddRange([title, _scope]);
        _acceptEdit = ActionButton("AcceptMark", L.T("Merge_Mark"), () => Accept(Choice.Custom));
        _acceptEdit.Content = Ui.TextIcon("Check", L.T("Merge_Mark"));
        ToolTip.SetTip(_acceptEdit, L.T("Merge_MarkTip"));
        actions.Children.Add(_acceptEdit);
        var tools = new DockPanel();
        SetRow(tools, 3);
        Children.Add(tools);
        var bottom = new Grid { ColumnDefinitions = new("*,0,0") };
        bottom.Children.Add(Frame(WithActions(3)));
        SetRow(bottom, 4);
        Children.Add(bottom);
        if (file.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            AddPreview(file, tools, bottom);
        tools.Children.Add(actions);
        Result.Document.Changed += (_, e) => Track(e.Offset, e.RemovalLength, e.InsertionLength);
        Refresh();
        bool initial = true;
        Loaded += (_, _) => { if (initial) Go(0); initial = false; };
    }

    private Action? _followConflict;

    private void AddPreview(string file, DockPanel tools, Grid bottom)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        // A topic in docs/chapter may reference a sibling docs/images folder.
        Uri? docsRoot = null;
        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
        {
            if (!dir.Name.Equals("docs", StringComparison.OrdinalIgnoreCase)) continue;
            docsRoot = new Uri(dir.FullName + Path.DirectorySeparatorChar);
            break;
        }
        var split = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, IsVisible = false };
        SetColumn(split, 1);
        bottom.Children.Add(split);
        var preview = new ScrollViewer { Name = "MergePreviewContent", Padding = new Thickness(16, 8) };
        Link(preview, 4);
        var busy = Ui.TextIcon("Refresh", L.T("Reviews_Loading"), "spin muted");
        busy.HorizontalAlignment = HorizontalAlignment.Center;
        busy.VerticalAlignment = VerticalAlignment.Center;
        var surface = new Grid { Children = { preview, busy } };
        var frame = Frame(surface);
        frame.IsVisible = false;
        SetColumn(frame, 2);
        bottom.Children.Add(frame);
        var timer = new DispatcherTimer();
        NativeVisualEditor? renderer = null;
        bool follow = false;
        _followConflict = () =>
        {
            if (!_links.Preview || _conflicts.Length == 0 || !preview.IsLoaded) return;
            var region = _regions[3][_current];
            var line = Result.Document.GetLineByOffset(region.Start).LineNumber;
            var ratio = (line - 1.0) / Math.Max(1, Result.Document.LineCount - 1);
            preview.Offset = new Vector(0, Math.Max(0, ratio * preview.Extent.Height - preview.Viewport.Height / 2));
        };
        Window? window = null;
        bool visible = false;
        GridLength left = GridLength.Star, right = GridLength.Star;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        DockPanel.SetDock(buttons, Dock.Right);
        tools.Children.Add(buttons);
        int generation = 0;
        Button toggle = null!;
        toggle = EditorControls.Tool("PreviewMerge", Ui.TextIcon("View", L.T("Merge_Preview")),
            L.T("Merge_Preview"), () => SetVisible(!visible));
        var detach = EditorControls.Tool("PopOutMerge", Ui.Render("Window"), L.T("Shell_OpenInNewWindow"), PopOut);
        buttons.Children.AddRange([toggle, detach]);

        void Schedule(bool initial)
        {
            timer.Stop();
            int request = ++generation;
            if (!visible && window == null) return;
            follow |= initial;
            busy.IsVisible = initial || preview.Content == null;
            if (initial)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (generation == request) RenderPreview();
                }, DispatcherPriority.Loaded);
                return;
            }
            timer.Interval = TimeSpan.FromMilliseconds(240);
            timer.Start();
        }
        timer.Tick += (_, _) => RenderPreview();
        void RenderPreview()
        {
            timer.Stop();
            try
            {
                var old = preview.Offset;
                var body = SourceText.Analyze(Result.Text).Body;
                renderer ??= new NativeVisualEditor();
                preview.Content = renderer.RenderSnippet(body, folder, docsRoot);
                preview.Offset = old;
                if (follow) Dispatcher.UIThread.Post(() => _followConflict(), DispatcherPriority.Background);
                follow = false;
            }
            catch (Exception ex) { preview.Content = Dialogs.Text(ex.Message, "muted"); }
            finally { busy.IsVisible = false; }
        }
        Result.TextChanged += (_, _) => Schedule(false);

        void SetVisible(bool show)
        {
            if (window != null) { window.Activate(); return; }
            if (visible && !show)
            {
                left = bottom.ColumnDefinitions[0].Width;
                right = bottom.ColumnDefinitions[2].Width;
            }
            visible = split.IsVisible = frame.IsVisible = show;
            toggle.Classes.Set("format-active", show);
            bottom.ColumnDefinitions[0].Width = show ? left : GridLength.Star;
            bottom.ColumnDefinitions[1].Width = new GridLength(show ? 6 : 0);
            bottom.ColumnDefinitions[2].Width = show ? right : new GridLength(0);
            if (!show) { preview.Content = null; renderer = null; }
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsLoaded || _conflicts.Length == 0) return;
                _sync = true;
                try { Result.ScrollToLine(Result.Document.GetLineByOffset(_regions[3][_current].Start).LineNumber); }
                finally { _sync = false; }
            }, DispatcherPriority.Background);
            Schedule(true);
        }

        void PopOut()
        {
            if (window != null) { window.Activate(); return; }
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            bool restore = visible;
            SetVisible(false);
            frame.Child = null;
            window = new Window();
            Style.Setup(window, L.T("Diff_ConflictPreview"), 920, 740);
            var host = new Border { Child = surface };
            window.Content = Style.WithBar(window, host);
            window.Closed += (_, _) =>
            {
                window = null;
                host.Child = null;
                frame.Child = surface;
                SetVisible(restore);
            };
            window.Show(owner);
            Schedule(true);
        }
        Unloaded += (_, _) =>
        {
            window?.Close();
            generation++;
            timer.Stop();
            preview.Content = null;
            renderer = null;
        };
        Loaded += (_, _) => { if (visible) Schedule(true); };
    }

    // Place actions in a separate gutter so they never cover the document or enter the saved text.
    private Control WithActions(int side)
    {
        var editor = _views[side];
        var view = editor.TextArea.TextView;
        var gutter = new Canvas { Width = 32, ClipToBounds = true };
        var panel = new DockPanel();
        DockPanel.SetDock(gutter, Dock.Left);
        panel.Children.AddRange([gutter, editor]);
        var choice = side == 0 ? Choice.Mine : side == 1 ? Choice.Server : Choice.Both;
        var label = L.T(side == 0 ? "Merge_Yours" : side == 1 ? "Merge_Incoming" : "Merge_Both");
        void Position()
        {
            if (!view.VisualLinesValid || !view.IsLoaded || view.TranslatePoint(default, gutter) is not { } origin) return;
            int visible = 0;
            for (int i = 0; i < _regions[side].Count; i++)
            {
                var line = editor.Document.GetLineByOffset(_regions[side][i].Start);
                double y = view.GetVisualTopByDocumentLine(line.LineNumber) - view.ScrollOffset.Y + origin.Y;
                if (y < -20) continue;
                if (y > gutter.Bounds.Height) break;
                if (visible == gutter.Children.Count)
                {
                    var action = new Button
                    {
                        Width = 26, Height = 20, MinHeight = 0, MinWidth = 0, Padding = default,
                        HorizontalContentAlignment = HorizontalAlignment.Center,
                        VerticalContentAlignment = VerticalAlignment.Center
                    };
                    action.Click += (_, _) =>
                    {
                        if (action.Tag is not int index) return;
                        _current = index;
                        Accept(choice);
                    };
                    gutter.Children.Add(action);
                }
                var button = (Button)gutter.Children[visible++];
                button.IsVisible = true;
                button.Tag = i;
                Avalonia.Automation.AutomationProperties.SetAutomationId(button, $"Conflict{choice}{i + 1}");
                string icon = _regions[3][i].Choice == choice ? "Check" : side == 3 ? "Plus" : "ArrowDown";
                if (button.Content is not PathIcon current || current.Tag as string != icon)
                {
                    var glyph = Ui.Render(icon, "mini");
                    glyph.Tag = icon;
                    button.Content = glyph;
                }
                var tip = L.F("Conflicts_OptionName", i + 1, label);
                ToolTip.SetTip(button, tip);
                Avalonia.Automation.AutomationProperties.SetName(button, tip);
                Canvas.SetTop(button, y);
            }
            for (int i = visible; i < gutter.Children.Count; i++) gutter.Children[i].IsVisible = false;
        }
        view.VisualLinesChanged += (_, _) => Position();
        view.ScrollOffsetChanged += (_, _) => Position();
        gutter.SizeChanged += (_, _) => Position();
        return panel;
    }

    private static Border Frame(Control child)
    {
        var box = new Border { Child = child, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5) };
        box.Bind(Border.BorderBrushProperty, box.GetResourceObservable("PanelEdge"));
        return box;
    }

    // Shared chunks already include unrelated edits from both branches. Map their line positions
    // back to the real revision so repeated paragraphs and one-sided insertions stay in context.
    private static void Align(List<Region> regions, string projection, TextDocument actual)
    {
        if (projection == actual.Text || regions.Count == 0) return;
        var model = new SideBySideDiffBuilder(new DiffPlex.Differ()).BuildDiffModel(projection, actual.Text, false);
        var source = new TextDocument(projection);
        var map = new int[source.LineCount + 2];
        int target = 1;
        for (int i = 0; i < model.OldText.Lines.Count; i++)
        {
            if (model.OldText.Lines[i].Position is int line) map[line] = target;
            if (model.NewText.Lines[i].Position.HasValue) target++;
        }
        int Translate(int offset)
        {
            if (offset >= projection.Length) return actual.TextLength;
            int line = map[source.GetLineByOffset(offset).LineNumber];
            return line < 1 || line > actual.LineCount ? actual.TextLength : actual.GetLineByNumber(line).Offset;
        }
        foreach (var region in regions)
        {
            int length = region.End - region.Start;
            region.Start = Translate(region.Start);
            region.End = Math.Min(actual.TextLength, region.Start + length);
        }
    }

    private void Track(int offset, int removed, int added)
    {
        HasEdits = true;
        if (_restoring) return;
        _wholeSide = -1;
        int end = offset + removed, delta = added - removed;
        bool assigned = false;
        for (int i = 0; i < _regions[3].Count; i++)
        {
            var r = _regions[3][i];
            if (_applying >= 0)
            {
                if (i == _applying) r.End = r.Start + added;
                else if (i > _applying) { r.Start += delta; r.End += delta; }
                continue;
            }
            if (end < r.Start || end == r.Start && removed > 0) { r.Start += delta; r.End += delta; }
            else if (offset < r.End || offset == r.Start)
            {
                // A paste spanning several conflicts belongs to the first affected region only.
                // Keep later regions disjoint so accepting one cannot erase the others.
                r.Start = assigned ? offset + added : Math.Min(r.Start, offset);
                r.End = Math.Max(offset + added, r.End + delta);
                r.Choice = null;
                r.Edited = true;
                if (!assigned) _current = i;
                assigned = true;
            }
        }
        if (_applying < 0) Refresh();
    }

    private bool _restoring;

    private async Task ConfirmFile(int side)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var title = L.T(side == 0 ? "Merge_FileMine" : "Merge_FileIncoming");
        if (await Dialogs.Confirm(owner, title, L.T("Merge_ReplaceFile"), title)) UseFile(side);
    }

    internal void UseFile(int side)
    {
        // The source regions already account for edits outside conflicts on this branch.
        HasEdits = true;
        _restoring = true;
        try
        {
            Result.Text = _views[side].Text;
            _regions[3].Clear();
            foreach (var source in _regions[side])
                _regions[3].Add(new Region(source.Start, source.End) { Choice = (Choice)side });
            _wholeSide = side;
        }
        finally { _restoring = false; }
        if (_conflicts.Length > 0) Go(_current);
        else Refresh();
    }

    internal void Accept(Choice choice)
    {
        Apply(choice);
        Refresh();
    }

    private void Apply(Choice choice)
    {
        if (_conflicts.Length == 0) return;
        var r = _regions[3][_current];
        var chunk = _conflicts[_current];
        if (choice != Choice.Custom)
        {
            var text = choice switch { Choice.Mine => chunk.Mine, Choice.Server => chunk.Server, _ => chunk.Mine + chunk.Server } ?? "";
            _applying = _current;
            try { Result.Document.Replace(r.Start, r.End - r.Start, text); }
            finally { _applying = -1; }
        }
        HasEdits = true;
        r.Choice = choice;
        r.Edited = false;
    }

    private void Refresh()
    {
        int left = _regions[3].Count(r => r.Choice == null);
        _remaining.Text = L.F("Merge_Remaining", left);
        _scope.Text = _conflicts.Length == 0 ? "" : " · " + L.F("Merge_Selected", _current + 1);
        _count.Text = _conflicts.Length == 0 ? "" : L.F("Conflicts_Counter", _current + 1, _conflicts.Length);
        for (int i = 0; i < 2; i++)
        {
            _whole[i].IsEnabled = _wholeSide != i;
            _whole[i].Classes.Set("format-active", _wholeSide == i);
        }
        _acceptEdit.IsVisible = _conflicts.Length > 0 && _regions[3][_current].Edited;
        foreach (var view in _views) view.TextArea.TextView.Redraw();
        _changed();
    }

    internal bool Shortcut(Key key)
    {
        if (_conflicts.Length == 0) return false;
        switch (key)
        {
            case Key.N: Go(_current + 1); break;
            case Key.P: Go(_current - 1); break;
            case Key.D1: case Key.NumPad1: Accept(Choice.Mine); break;
            case Key.D2: case Key.NumPad2: Accept(Choice.Server); break;
            case Key.D3: case Key.NumPad3: Accept(Choice.Both); break;
            case Key.D4: case Key.NumPad4:
                var r = _regions[3][_current];
                Result.Focus();
                Result.Select(r.Start, Result.Document.GetText(r.Start, r.End - r.Start).TrimEnd('\n').Length);
                break;
            default: return false;
        }
        return true;
    }

    private void Go(int index)
    {
        if (_conflicts.Length == 0) return;
        _leader = -1;
        _current = (index + _conflicts.Length) % _conflicts.Length;
        _sync = true;
        try
        {
            for (int i = 0; i < 4; i++)
            {
                var editor = _views[i];
                var region = _regions[i][_current];
                editor.CaretOffset = region.Start;
                if (editor.IsEffectivelyVisible) editor.ScrollToLine(editor.Document.GetLineByOffset(region.Start).LineNumber);
            }
        }
        finally { _sync = false; }
        Refresh();
        _followConflict?.Invoke();
    }

    // Use the actual scrollable extents after layout. Wrapped lines, preview blocks and
    // different pane heights mean that equal pixel offsets do not represent equal progress.
    private readonly ScrollViewer?[] _scrolls = new ScrollViewer?[5];
    private int _leader = -1;

    private void Link(ScrollViewer scroll, int side)
    {
        if (_scrolls[side] == scroll) return;
        _scrolls[side] = scroll;
        void Lead() => _leader = side;
        scroll.AddHandler(PointerWheelChangedEvent, (_, _) => Lead(), RoutingStrategies.Tunnel, true);
        scroll.AddHandler(PointerPressedEvent, (_, _) => Lead(), RoutingStrategies.Tunnel, true);
        scroll.AddHandler(KeyDownEvent, (_, _) => Lead(), RoutingStrategies.Tunnel, true);
        scroll.ScrollChanged += (_, e) =>
        {
            if (_sync || e.OffsetDelta.Y == 0 || _leader != side || !scroll.IsEffectivelyVisible) return;
            SyncScroll(side);
        };
    }

    private void SyncScroll(int side)
    {
        if (_scrolls[side] is not { } source) return;
        double height = source.Extent.Height - source.Viewport.Height;
        if (height <= 0) return;
        var progress = Math.Clamp(source.Offset.Y / height, 0, 1);
        _sync = true;
        try
        {
            for (int i = 0; i < _scrolls.Length; i++)
            {
                // Preview can follow the result even when the two source panes are independent.
                if (!_links.Preview && (side == 4 || i == 4)) continue;
                if (!_links.Editors && (side < 3 || i < 3)) continue;
                var target = _scrolls[i];
                if (target == null || target == source || !target.IsEffectivelyVisible) continue;
                double max = target.Extent.Height - target.Viewport.Height;
                if (max > 0) target.Offset = new Vector(target.Offset.X, max * progress);
            }
        }
        finally { _sync = false; }
    }

    private sealed class Highlight(MergePane pane, int side) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            if (line.Length == 0) return;
            var regions = pane._regions[side];
            for (int i = 0; i < regions.Count; i++)
            {
                var r = regions[i];
                if (r.Start > line.EndOffset) break;
                if (r.End <= line.Offset && r.Start != line.Offset) continue;
                var choice = pane._regions[3][i].Choice;
                bool selected = side == 3 || side == 0 && choice is Choice.Mine or Choice.Both
                    || side == 1 && choice is Choice.Server or Choice.Both;
                var color = choice != null ? selected ? Colors.MediumSeaGreen : Colors.Gray :
                    side == 0 ? Colors.DodgerBlue : side == 1 ? Colors.MediumPurple : Colors.Orange;
                var brush = new SolidColorBrush(color, i == pane._current ? 0.36 : 0.16);
                ChangeLinePart(line.Offset, line.EndOffset, part => part.TextRunProperties.SetBackgroundBrush(brush));
            }
        }
    }
}
