using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.App.Theme;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// Resolves text conflicts in a full-document editor and binary conflicts by choosing a revision.
/// </summary>
public sealed class ConflictsWindow : Window
{
    private readonly Dictionary<string, MergePane> _drafts = [];
    private readonly DockPanel _workspace = new();
    private MergePane? _pane;
    private readonly MergePane.ScrollSettings _links = new();
    private readonly StackPanel _loading = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { Ui.Render("Refresh", "spin muted"), Dialogs.Text(L.T("Diff_Loading"), "muted") }
    };
    private Task<(string Base, string Mine, string Server)>? _firstVersions;
    private Task<(bool Mine, bool Server)>? _firstSides;
    private Task<List<Chunk>>? _firstChunks;
    private bool _closed;

    private readonly Git _git;
    private readonly ListBox _files = new() { Name = "ConflictFiles" };
    private readonly StackPanel _detail = new() { Spacing = 12, Margin = new Thickness(16) };
    private readonly ScrollViewer _scroll;
    private readonly Dictionary<string, Choice> _fileChoices = [];
    private bool _busy, _allowClose, _asking;
    private readonly Button _finish;
    private readonly Border _finishFrame = new() { Background = Brushes.Transparent, CornerRadius = new CornerRadius(5) };
    private readonly TextBlock _progress = Dialogs.Text("", "muted small");
    private readonly Dictionary<string, int> _counts = [];
    private readonly Dictionary<string, TextBlock> _badges = [];
    public bool Pushed { get; private set; }
    private readonly HashSet<string> _resolved = [];
    private readonly Dictionary<string, string> _titles = [];
    private List<string> _list = [];
    private readonly List<(string Side, GitChange Change)> _moves = [];
    private string _localLabel = "", _incomingLabel = "";
    private int _selection;

    /// <summary>True if the merge was finished; false if it was cancelled or left half done.</summary>
    public bool Finished { get; private set; }

    public ConflictsWindow(Git git)
    {
        _git = git;
        Style.Setup(this, L.T("Conflicts_Title"), 1340, 880);
        _finish = Dialogs.Button(L.T("Conflicts_FinishMerge"), primary: true);
        _finish.Name = "FinishMerge";
        _finish.IsEnabled = false;
        _finish.IsHitTestVisible = false;
        _finishFrame.Child = _finish;
        _finishFrame.Bind(Border.BorderBrushProperty, _finishFrame.GetResourceObservable("PanelEdge"));
        _finishFrame.BorderThickness = new Thickness(1);
        _finishFrame.Padding = new Thickness(1);
        var cancel = Dialogs.Button(L.T("Conflicts_CancelUpdate"));
        cancel.Name = "CancelMerge";
        cancel.Classes.Add("abort-merge");
        cancel.Click += async (_, _) => await Try(async () =>
        {
            if (!await Dialogs.Confirm(this, L.T("Conflicts_CancelUpdate"), L.T("Conflicts_CancelUpdateMessage"), L.T("Merge_Abort"), L.T("Conflicts_KeepResolving"))) return;
            await _git.CancelMerge();
            _allowClose = true;
            Close();
        });
        _finish.Click += async (_, _) => await Try(async () =>
        {
            if (_busy || !await _git.IsMerging()) return;
            var push = new CheckBox { Content = L.T("Merge_Push"), Name = "PushMerge", IsChecked = false,
                IsVisible = await _git.RemoteUrl() != null };
            var dialog = new OverlaySurface(this, L.T("Merge_Confirm"), 460);
            bool confirmed = false;
            var accept = Dialogs.Button(L.T("Merge_Confirm"), () => { confirmed = true; dialog.Close(); }, true);
            accept.Name = "ConfirmMerge";
            var body = new StackPanel { Margin = new Thickness(20), Spacing = 16 };
            body.Children.AddRange([Dialogs.Text(L.T(_list.All(_resolved.Contains) ? "Conflicts_AllResolved" : "Merge_ConfirmBody")), push,
                Dialogs.Footer(Dialogs.Button(L.T("Common_Cancel"), () => dialog.Close()), accept)]);
            await dialog.Show(body, modal: true);
            if (!confirmed) return;
            _busy = true;
            _finish.IsEnabled = cancel.IsEnabled = _workspace.IsEnabled = _files.IsEnabled = false;
            _loading.IsVisible = true;
            try
            {
                // Keep completed writes on retry if staging a later file or committing fails.
                var pending = _list.Where(f => !_resolved.Contains(f)).ToList();
                var current = await _git.ConflictedFiles();
                if (!await _git.IsMerging() || !current.ToHashSet().SetEquals(pending))
                    throw new InvalidOperationException(L.T("Merge_Changed"));
                foreach (var file in pending)
                {
                    if (_drafts.TryGetValue(file, out var draft))
                    {
                        if (!draft.Complete) throw new InvalidOperationException(L.T("Merge_Changed"));
                        await _git.Resolve(file, draft.Result.Text);
                    }
                    else await _git.ResolveWithVersion(file, _fileChoices[file] == Choice.Mine);
                    _resolved.Add(file);
                }
                await _git.FinishMerge();
                Finished = true;
                if (push.IsChecked == true)
                {
                    try { await _git.Push(); Pushed = true; }
                    catch (Exception ex) { await Dialogs.Warn(this, L.T("Merge_PushFailed"), ex.Message); }
                }
            }
            finally
            {
                _loading.IsVisible = false;
                _busy = false;
                if (!Finished)
                {
                    cancel.IsEnabled = _workspace.IsEnabled = _files.IsEnabled = true;
                    RenderList();
                    if (_list.All(_resolved.Contains)) ShowStaged();
                    else _files.SelectedIndex = _list.FindIndex(f => !_resolved.Contains(f));
                }
            }
            Close();
        });

        var guide = EditorControls.Tool("MergeGuide", Ui.TextIcon("Help", L.T("Merge_Guide")),
            L.T("Merge_Guide"), () => _ = Dialogs.Warn(this, L.T("Merge_Guide"), L.T("Merge_Help")));
        guide.HorizontalAlignment = HorizontalAlignment.Left;

        var footer = new DockPanel { Margin = new Thickness(16, 10, 16, 16) };
        DockPanel.SetDock(cancel, Dock.Left);
        footer.Children.Add(cancel);
        footer.Children.Add(Dialogs.Footer(_finishFrame));

        var grid = new Grid { ColumnDefinitions = new("266,5,*"), Margin = new Thickness(8, 8, 8, 0) };
        grid.ColumnDefinitions[0].MinWidth = 188;
        grid.ColumnDefinitions[2].MinWidth = 480;
        var aside = new DockPanel();
        var intro = new StackPanel { Spacing = 5, Margin = new Thickness(12, 10, 12, 14) };
        intro.Children.AddRange([Dialogs.Text(L.T("Merge_Files"), "heading"), guide, _progress]);
        DockPanel.SetDock(intro, Dock.Top);
        aside.Children.AddRange([intro, _files]);
        var surface = new Border { Child = aside, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
        surface.Classes.Add("zone");
        var resize = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent };
        Grid.SetColumn(resize, 1);
        grid.Children.AddRange([surface, resize]);
        _scroll = new ScrollViewer { Content = _detail };
        Grid.SetColumn(_workspace, 2);
        grid.Children.Add(_workspace);
        Grid.SetColumn(_loading, 2);
        grid.Children.Add(_loading);
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(grid);
        Content = Style.WithBar(this, root);
        _files.SelectionChanged += async (_, _) =>
        {
            if (_files.SelectedIndex < 0) return;
            var request = ++_selection;
            _loading.IsVisible = !_drafts.ContainsKey(_list[_files.SelectedIndex]);
            try { await Try(Display); }
            finally { if (request == _selection) _loading.IsVisible = false; }
        };
        Closing += (_, e) =>
        {
            if (_allowClose || Finished && !_busy) return;
            if (!_busy && _fileChoices.Count == 0 && !_drafts.Values.Any(d => d.HasEdits)) return;
            e.Cancel = true;
            if (!_busy && !_asking) _ = ConfirmDiscard();
        };
        Closed += (_, _) => { _closed = true; _selection++; };
        Opened += async (_, _) =>
        {
            try { await Try(Load); }
            finally { if (_selection == 0) _loading.IsVisible = false; }
        };
        AddHandler(KeyDownEvent, OnKeys, RoutingStrategies.Tunnel);
    }

    private async Task ConfirmDiscard()
    {
        _asking = true;
        try
        {
            if (!await Dialogs.Confirm(this, L.T("Merge_Discard"), L.T("Merge_DiscardBody"),
                L.T("Merge_Discard"), L.T("Conflicts_KeepResolving"))) return;
            _allowClose = true;
            Close();
        }
        finally { _asking = false; }
    }

    private void ShowStaged()
    {
        _pane = null;
        _workspace.Children.Clear();
        var note = Dialogs.Text(L.T("Conflicts_AllResolved"));
        note.Margin = new Thickness(24);
        _workspace.Children.Add(note);
    }

    private async Task Try(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) { await Dialogs.Warn(this, L.T("Common_CouldNotComplete"), e.Message); }
    }

    private void OnKeys(object? sender, KeyEventArgs e)
    {
        if (_pane != null && !_pane.Result.IsKeyboardFocusWithin && e.KeyModifiers == KeyModifiers.None)
            e.Handled = _pane.Shortcut(e.Key);
    }

    private async Task Load()
    {
        var files = _git.ConflictedFiles();
        var branch = _git.Branch();
        var local = _git.ConflictSide("HEAD");
        var incoming = _git.ConflictSide("MERGE_HEAD");
        var moves = ReadMoves();
        _list = await files;
        if (_list.Count > 0)
        {
            var first = _list[0];
            _firstSides = _git.Sides(first);
            if (IsText(first))
            {
                _firstVersions = _git.Versions(first);
                _firstChunks = PrepareFirst();
            }
        }
        await Task.WhenAll(branch, local, incoming);
        if (_closed) return;
        _localLabel = $"{L.T("Conflicts_Mine")} · {await branch} · {await local}";
        _incomingLabel = $"{L.T("Conflicts_Server")} · {await incoming}";
        RenderList();
        if (_list.Count == 0)
        {
            ShowStaged();
            return;
        }
        _files.SelectedIndex = 0;
        // Update existing items in place. Replacing the list would discard the current selection.
        var titles = await Task.Run(() =>
        {
            var result = new Dictionary<string, (string? Title, int Count)>();
            foreach (var file in _list.Where(IsText))
            {
                try
                {
                    string? heading = null;
                    int count = 0;
                    foreach (var line in File.ReadLines(Path.Combine(_git.Folder, file)))
                    {
                        if (heading == null && line.StartsWith("# ")) heading = line[2..].Trim();
                        if (line.StartsWith("<<<<<<< ", StringComparison.Ordinal)) count++;
                    }
                    result[file] = (heading, Math.Max(count, 1));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return result;
        });
        if (_closed) return;
        for (int i = 0; i < _list.Count; i++)
        {
            var file = _list[i];
            if (!titles.TryGetValue(file, out var info)) continue;
            _counts[file] = info.Count;
            var title = info.Title ?? Path.GetFileName(file);
            _titles[file] = title;
            if (_files.Items[i] is not ListBoxItem item) continue;
            if (_files.SelectedIndex == i && _detail.Children.Count > 0 && !_resolved.Contains(file))
                _detail.Children[0] = Header(title, file, "title");
            var label = (_resolved.Contains(file) ? "✓ " : "") + title;
            item.Content = FileRow(file);
            Avalonia.Automation.AutomationProperties.SetName(item, label + " " + file);
        }
        UpdateProgress();
        await moves;
        if (!_closed && _files.SelectedIndex >= 0) ShowMoves(_list[_files.SelectedIndex]);
    }

    private async Task<List<Chunk>> PrepareFirst()
    {
        var sides = await _firstSides!;
        if (!sides.Mine || !sides.Server) return [];
        var versions = await _firstVersions!;
        return await Fusion.Chunks(versions.Base, versions.Mine, versions.Server);
    }

    private async Task ReadMoves()
    {
        if (await _git.MergeBase("HEAD", "MERGE_HEAD") is not { } common) return;
        var local = _git.ChangesBetween(common, "HEAD");
        var incoming = _git.ChangesBetween(common, "MERGE_HEAD");
        foreach (var (side, changes) in new[] { ("HEAD", local), ("MERGE_HEAD", incoming) })
            foreach (var change in await changes)
                if (change.From != null) _moves.Add((side, change));
    }

    private static StackPanel Header(string title, string path, string titleClass)
    {
        var p = new StackPanel { Spacing = 1 };
        p.Children.Add(Dialogs.Text(title, titleClass));
        var r = Dialogs.Text(path, "muted small");
        r.TextTrimming = TextTrimming.CharacterEllipsis;
        r.TextWrapping = TextWrapping.NoWrap;
        p.Children.Add(r);
        return p;
    }

    private Control FileRow(string file)
    {
        var row = new DockPanel();
        var icon = Ui.Render(_resolved.Contains(file) ? "Check" : "Diff", _resolved.Contains(file) ? "small pass" : "small");
        icon.Margin = new Thickness(0, 3, 9, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var text = Header(_titles.GetValueOrDefault(file, Path.GetFileName(file)), file, "");
        var badge = _badges[file] = Dialogs.Text("", "small");
        badge.FontWeight = FontWeight.SemiBold;
        text.Children.Add(new Border
        {
            Child = badge, HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(7, 2), Margin = new Thickness(0, 5, 0, 0), CornerRadius = new CornerRadius(8)
        });
        row.Children.Add(text);
        ToolTip.SetTip(row, file);
        return row;
    }

    private static readonly IBrush PendingBrush = new SolidColorBrush(Colors.Orange, 0.18);
    private static readonly IBrush ReadyBrush = new SolidColorBrush(Colors.DodgerBlue, 0.15);
    private static readonly IBrush SavedBrush = new SolidColorBrush(Colors.MediumSeaGreen, 0.18);

    private void UpdateProgress()
    {
        int pending = 0, files = 0;
        foreach (var file in _list)
        {
            int remaining = _resolved.Contains(file) || _fileChoices.ContainsKey(file) ? 0 : _drafts.TryGetValue(file, out var pane)
                ? pane.Remaining : _counts.GetValueOrDefault(file, 1);
            pending += remaining;
            if (remaining > 0) files++;
            if (!_badges.TryGetValue(file, out var badge)) continue;
            badge.Text = _resolved.Contains(file) ? L.T("Merge_Saved") : remaining == 0 ? L.T("Merge_Ready")
                : remaining == 1 ? L.T("Merge_One") : L.F("Merge_Remaining", remaining);
            if (badge.Parent is Border pill)
                pill.Background = _resolved.Contains(file) ? SavedBrush : remaining == 0 ? ReadyBrush : PendingBrush;
        }
        _progress.Text = _list.Count == 0 ? L.T("Merge_Saved") : L.F("Merge_FileCount", _list.Count - files, _list.Count);
        _finish.IsEnabled = !_busy && files == 0;
        _finishFrame.BorderThickness = new Thickness(_finish.IsEnabled ? 0 : 1);
        _finish.IsHitTestVisible = _finish.IsEnabled;
        ToolTip.SetTip(_finishFrame, files == 0 ? null : L.F("Merge_Pending", pending, files));
    }

    private void RenderList()
    {
        var i = _files.SelectedIndex;
        _files.ItemsSource = _list.Select(f =>
        {
            var title = (_resolved.Contains(f) ? "✓ " : "") + _titles.GetValueOrDefault(f, Path.GetFileName(f));
            var item = new ListBoxItem { Content = FileRow(f), Padding = new Thickness(10, 10), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Avalonia.Automation.AutomationProperties.SetName(item, title + " " + f);
            return item;
        }).ToList();
        _files.SelectedIndex = i;
        UpdateProgress();
    }

    private static bool IsText(string f) => Path.GetExtension(f).ToLowerInvariant() is ".md" or ".yml" or ".yaml" or ".txt" or ".typ" or ".css" or ".json";

    private readonly StackPanel _moveInfo = new();

    private void ShowMoves(string file)
    {
        _moveInfo.Children.Clear();
        foreach (var (side, change) in _moves.Where(x => x.Change.From == file || x.Change.Path == file))
            _moveInfo.Children.Add(Dialogs.Text(L.T(side == "HEAD" ? "Conflicts_Mine" : "Conflicts_Server")
                + $" · {change.From} → {change.Path}"));
        if (_moveInfo.Children.Count > 0 && !_detail.Children.Contains(_moveInfo)) _detail.Children.Add(_moveInfo);
    }

    private async Task Display()
    {
        if (_files.SelectedIndex < 0 || _files.SelectedIndex >= _list.Count) return;
        var file = _list[_files.SelectedIndex];
        _detail.Children.Clear();
        _workspace.Children.Clear();
        _pane = null;
        _scroll.MaxHeight = double.PositiveInfinity;
        _scroll.Offset = default;
        _workspace.Children.Add(_scroll);
        var heading = Header(_titles.GetValueOrDefault(file, Path.GetFileName(file)), file, "title");
        _detail.Children.Add(heading);
        UpdateProgress();
        var selection = _selection;
        if (_resolved.Contains(file)) { _detail.Children.Add(Dialogs.Text(L.T("Merge_Saved"))); return; }

        ShowMoves(file);
        if (file.StartsWith("shared/", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(_git.Folder, "project.yml")))
        {
            var project = Project.Open(_git.Folder);
            var (snippets, chapters) = await Task.Run(() => Editing.SharedUses(project));
            if (selection != _selection) return;
            var users = snippets.Concat(chapters)
                .Where(k => file.Equals("shared/" + k.Key, StringComparison.OrdinalIgnoreCase)
                    || file.StartsWith("shared/" + k.Key + "/", StringComparison.OrdinalIgnoreCase))
                .SelectMany(k => k.Value).Select(u => u.Manual).Distinct().ToList();
            _detail.Children.Add(Dialogs.Text(L.T("Studio_SharedImpact") + " " + string.Join(", ", users)));
        }
        if (_drafts.TryGetValue(file, out var draft)) { ShowDraft(draft); return; }
        bool first = file == _list[0];
        var (withMine, withServer) = await (first ? _firstSides! : _git.Sides(file));
        if (selection != _selection) return;
        if (!IsText(file) || !withMine || !withServer)
        {
            // an image or another file that is not merged piece by piece, or one that a side has deleted: one is chosen whole
            var buttons = Options(file, [L.T(withMine ? "Conflicts_KeepMine" : "Conflicts_KeepMineDeleted"),
                L.T(withServer ? "Conflicts_TakeServer" : "Conflicts_TakeServerDeleted")]);
            _detail.Children.Add(Dialogs.Text(L.T(
                !withServer ? "Conflicts_DeletedOnServer" :
                !withMine ? "Conflicts_DeletedHere" :
                "Conflicts_ChangedOnBothSides"), "muted"));
            if (IsText(file))
            {
                var versions = await (first ? _firstVersions! : _git.Versions(file));
                if (selection != _selection) return;
                _detail.Children.Add(new TextBox { IsReadOnly = true, AcceptsReturn = true, MaxHeight = 250,
                    Text = withMine ? versions.Mine : versions.Server });
            }
            if (Manual.IsImage(file))
            {
                var images = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
                foreach (var local in new[] { true, false })
                {
                    if (!(local ? withMine : withServer)) continue;
                    try
                    {
                        using var stream = new MemoryStream(await _git.ConflictImage(file, local));
                        if (selection != _selection) return;
                        var bitmap = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 360);
                        var image = new Image { Source = bitmap, MaxHeight = 220 };
                        Closed += (_, _) => bitmap.Dispose();
                        Grid.SetColumn(image, local ? 0 : 1);
                        images.Children.Add(image);
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }
                _detail.Children.Add(images);
            }
            _detail.Children.Add(buttons);
            return;
        }

        var (base_, mine, server) = await (first ? _firstVersions! : _git.Versions(file));
        if (selection != _selection) return;
        if (Path.GetExtension(file).ToLowerInvariant() is ".yml" or ".yaml")
        {
            try
            {
                var left = Yaml.Read<Dictionary<string, object>>(mine);
                var right = Yaml.Read<Dictionary<string, object>>(server);
                var fields = new StackPanel { Spacing = 6 };
                foreach (var key in left.Keys.Union(right.Keys))
                {
                    var before = Yaml.Write(left.GetValueOrDefault(key) ?? "—").Trim();
                    var after = Yaml.Write(right.GetValueOrDefault(key) ?? "—").Trim();
                    if (before == after) continue;
                    fields.Children.Add(Dialogs.Text(key, "label"));
                    fields.Children.Add(Dialogs.Text(before + "  →  " + after));
                }
                if (fields.Children.Count != 0)
                    _detail.Children.Add(new Expander { Header = L.T("Studio_Fields"), Content = fields });
            }
            catch (YamlDotNet.Core.YamlException) { /* Mixed syntax still has the text merge below. */ }
        }
        var chunks = await (first ? _firstChunks! : Fusion.Chunks(base_, mine, server));
        if (selection != _selection) return;
        if (_titles.TryGetValue(file, out var title)) _detail.Children[0] = Header(title, file, "title");
        var draftPane = new MergePane(Path.GetFullPath(Path.Combine(_git.Folder, file)), chunks, base_, mine, server, _localLabel, _incomingLabel,
            UpdateProgress, _links);
        _drafts[file] = draftPane;
        ShowDraft(draftPane);
    }

    private void ShowDraft(MergePane pane)
    {
        _pane = pane;
        _detail.Spacing = 3;
        _detail.Margin = new Thickness(12, 4);
        _scroll.MaxHeight = 110;
        DockPanel.SetDock(_scroll, Dock.Top);
        _workspace.Children.Add(pane);
        UpdateProgress();
    }

    private Control Options(string file, string[] texts)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 16, LineSpacing = 4 };
        var group = Guid.NewGuid().ToString("N");
        for (var i = 0; i < texts.Length; i++)
        {
            var value = (Choice)i;
            var r = new RadioButton { Content = texts[i], GroupName = group };
            Avalonia.Automation.AutomationProperties.SetName(r, texts[i]);
            r.IsCheckedChanged += (_, _) =>
            {
                if (r.IsChecked != true) return;
                _fileChoices[file] = value;
                UpdateProgress();
            };
            r.IsChecked = _fileChoices.TryGetValue(file, out var selected) && selected == value;
            panel.Children.Add(r);
        }
        return panel;
    }
}
