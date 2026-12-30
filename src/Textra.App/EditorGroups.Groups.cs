using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>An editor group owns a tab bar and the editor for its active topic.</summary>
internal sealed class Group
{
    internal DocumentReplica Replica { get; } = new();

    private readonly Action<EditorMessage> _receive;
    public EditorControls Controls { get; }
    internal DocumentInspector Inspector { get; }

    public Group(MainWindow shell, IEditorHost view, int id)
    {
        Editor = view;
        if (view is EditorHost editor)
        {
            editor.ReadBaseline = topic => shell.Repository.ReadGutterBase(topic);
            editor.DocsFolder = () => shell.Session.ActiveManual?.Docs;
            editor.Visual.SharedFolder = () => shell.Session.ActiveProject?.SharedFolder;
            editor.Visual.ProjectDictionary = () => shell.Session.ActiveProject is { } p
                ? Spelling.Dictionary(p) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        _receive = message => shell.Receive(this, message);
        view.Message += _receive;
        Id = id;
        Bar = new StackPanel { Orientation = Orientation.Horizontal };
        Actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 4, 0) };
        DockPanel.SetDock(Actions, Dock.Right);
        var scroll = new ScrollViewer
        {
            Content = Bar,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        var header = new DockPanel();
        header.Children.Add(Actions);
        header.Children.Add(scroll);
        Header = new Border { Child = header, Height = 32, BorderThickness = new Thickness(0, 0, 0, 1), Name = "Header" + id };
        Header.Classes.Add("zone");
        DockPanel.SetDock(Header, Dock.Top);
        Slot = new Panel();
        Slot.Bind(Panel.BackgroundProperty, Slot.GetResourceObservable("Canvas"));
        Slot.Children.Add(view.Control);
        Empty = new StackPanel
        {
            Spacing = 8, IsVisible = false, Name = "Empty" + id,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        Slot.Children.Add(Empty);
        Root = new DockPanel { Tag = this, Name = "Group" + id };
        Root.Children.Add(Header);
        Controls = new EditorControls(shell, this);
        Root.Children.Add(Controls.Root);
        Inspector = new DocumentInspector(shell, this);
        Root.Children.Add(Inspector.Root);
        Root.Children.Add(Slot);
        Avalonia.Automation.AutomationProperties.SetName(Root, L.F("Groups_GroupName", id));
    }

    internal void DetachEditor()
    {
        Editor.Message -= _receive;
        if (Editor is EditorHost editor) editor.Dispose();
        Slot.Children.Remove(Editor.Control);
    }

    public int Id { get; }
    public IEditorHost Editor { get; }
    public string? Topic;
    public string Body = "";
    public int Line;
    public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public List<string> Tabs { get; } = [];
    public string? Active;
    public string? HoverTab;
    public string Signature = "";

    public DockPanel Root { get; }
    public Border Header { get; }
    public StackPanel Bar { get; }
    public StackPanel Actions { get; }
    public Panel Slot { get; }
    /// <summary>What is shown in the editor's place when the group has no tabs.</summary>
    public StackPanel Empty { get; }
}

/// <summary>What is saved of a manual's groups: the tree, each group's tabs and the active one.</summary>
public sealed record SavedGroups(SavedPiece Tree, Dictionary<string, SavedGroup> Groups, string Active, List<SavedWindow>? Windows = null);

public sealed record SavedGroup(List<string> Tabs, string? Active, string? Inspector = null);

/// <summary>
/// Groups can be split into rows or columns. Tabs open in the active group, the last one clicked; the topic, the cursor, the
/// preview and the panels are the active group's. A group with no tabs goes away. The same topic can be open in
/// several groups: what is saved in one is loaded into the others when they are activated.
/// </summary>
internal sealed partial class EditorGroups(MainWindow shell)
{
    internal Group Current => _group;
    internal Group? FirstGroup => _group0;
    internal string? ActiveTab => _active;
    internal IEnumerable<Group> Docked => _tiling.Leaves;
    internal void StopSavingLayout() => _skipSavingGroups = true;

    private Tiling<Group> _tiling = null!;
    private Group _group = null!;
    private TilingPanel _groupsPanel = null!;
    private int _nextGroup = 1;
    /// <summary>Groups in order of use, the last one first: closing one goes back to the previous one.</summary>
    private readonly List<Group> _groupUsage = [];

    private List<string> _tabs => _group.Tabs;
    private string? _active { get => _group.Active; set => _group.Active = value; }

    /// <summary>All groups: the main window's in reading order, then those in separate windows.</summary>
    internal IEnumerable<Group> Groups => _tiling.Leaves.Concat(_floating.Keys);
    private IEnumerable<Group> Inactive => Groups.Where(g => g != _group);

    internal bool Divided => _tiling.Count > 1 || _floating.Count > 0;
    internal int GroupCount => _tiling.Count + _floating.Count;
    /// <summary>Topic of the first group that is not the active one (null with a single group).</summary>
    internal string? SplitTopic => Inactive.FirstOrDefault()?.Topic;
    internal bool ActiveSideIsSecond => Divided && Groups.ToList().IndexOf(_group) > 0;
    /// <summary>The groups in reading order with their tabs: «1:a,b*|2:c*» (* marks the active tab; the active group is in brackets).</summary>
    internal string DescribeGroups() => string.Join('|', Groups.Select(g =>
        (g == _group ? "[" : "") + (_floating.ContainsKey(g) ? "~" : "") + $"{g.Id}:" + string.Join(',', g.Tabs.Select(p => p == g.Active ? p + "*" : p)) + (g == _group ? "]" : "")));
    internal string GroupLayout() => JsonSerializer.Serialize(_tiling.Save(g => g.Id.ToString()));

    internal void PrepareGroups()
    {
        var first = new Group(shell, shell.ActiveEditor, _nextGroup++);
        _group = _group0 = first;
        _tiling = new Tiling<Group>(_group);
        _groupUsage.Add(_group);
        PrepareBar(_group);
        _groupsPanel = new TilingPanel
        {
            Capture = on =>
            {
                if (!on) shell.ReleaseMouse();
                else if (shell.TryGetPlatformHandle()?.Handle is { } h) shell.CaptureMouse(h);
            },
        };
        _groupsPanel.WeightsChanged += () => SaveGroups();
        _groupsPanel.Tiling = _tiling;
        shell.C<Panel>("Editors").Children.Add(_groupsPanel);
        RenderGroups();
    }

    /// <summary>The first group: its messages arrive before the tiling exists.</summary>
    private Group? _group0;

    /// <summary>Places a group with <paramref name="place"/> and waits for its editor.</summary>
    private async Task<Group> NewGroup(Action<Group> place)
    {
        var view = new EditorHost();
        var g = new Group(shell, view, _nextGroup++);
        PrepareBar(g);
        place(g);
        _groupsPanel.Redo();
        RenderGroups();
        await Launch(g);
        return g;
    }

    private async Task Launch(Group g)
    {
        g.Editor.Start();
        if (await Task.WhenAny(g.Ready.Task, Task.Delay(TimeSpan.FromSeconds(30))) != g.Ready.Task)
        {
            Remove(g);
            throw new InvalidOperationException(L.T("Groups_EditorDidNotStart"));
        }
        await shell.ConfigureEditor(initial: true, g.Editor);
    }

    /// <summary>Opens the topic in a new group beside the given one (or the active one).</summary>
    internal async Task OpenToSide(string? path, Side side, Group? beside = null)
    {
        path ??= shell.Session.TopicPath;
        if (shell.Session.ActiveManual == null || path == null) return;
        await shell.Session.Flush();
        beside ??= _group;
        // from a separate window, the split happens in the main one
        if (!_tiling.Contains(beside)) beside = _groupUsage.FirstOrDefault(_tiling.Contains) ?? _tiling.Leaves.First();
        var g = await NewGroup(n => _tiling.Split(beside, n, side));
        shell.Activate();
        await Activate(g);
        await shell.Session.OpenTopic(path);
        SaveGroups();
    }

    /// <summary>Takes a group out of the tiling and of the window; the browser is destroyed with it.</summary>
    private void Remove(Group g)
    {
        if (_floating.ContainsKey(g))
        {
            RemoveFloating(g);
            return;
        }
        if (!_tiling.Remove(g)) return;
        g.DetachEditor();
        if (_group0 == g) _group0 = null;
        _groupUsage.Remove(g);
        _groupsPanel.Redo();
        RenderGroups();
    }

    /// <summary>Closes a group with all its tabs; the focus goes to the last group used.</summary>
    internal async Task CloseGroup(Group? g = null)
    {
        g ??= _group;
        if (!CanClose(g)) return;
        if (g == _group)
        {
            await shell.Session.Flush();
            var next = _groupUsage.FirstOrDefault(x => x != g && IsAlive(x)) ?? Inactive.First();
            await Activate(next);
        }
        Remove(g);
        SaveGroups();
    }

    /// <summary>Brings the tabs of every group into the active one and closes the others.</summary>
    internal async Task JoinGroups()
    {
        if (!Divided) return;
        await shell.Session.Flush();
        // everything goes to a group of the main window
        if (_floating.ContainsKey(_group)) await Activate(_groupUsage.FirstOrDefault(_tiling.Contains) ?? _tiling.Leaves.First());
        foreach (var g in Inactive.ToList())
        {
            foreach (var p in g.Tabs.Where(p => !_group.Tabs.Contains(p))) _group.Tabs.Add(p);
            Remove(g);
        }
        RenderTabs();
        SaveGroups();
    }

    /// <summary>Makes the given group the active one. If its topic has changed on disk (through another group), it is reloaded.</summary>
    internal async Task Activate(Group g)
    {
        if (g == _group) return;
        await shell.Session.Flush();
        _group.Topic = shell.Session.TopicPath;
        _group.Body = shell.Session.SavedBody;
        _group.Line = shell.Session.CursorLine;
        _group = g;
        shell.ActiveEditor = g.Editor;
        _groupUsage.Remove(g);
        _groupUsage.Insert(0, g);
        shell.Session.RestoreDocument(g.Topic, g.Body, g.Line);
        RenderGroups();
        RenderTabs();
        if (shell.Session.TopicPath == null || shell.Session.ActiveManual == null) return;
        if (!shell.Session.Exists(shell.Session.TopicPath))
        {
            shell.Session.InvalidateTopic();
            return;
        }
        var source = TopicDocument.ForEditor(SourceText.Analyze(Text.Read(shell.Session.FileOf(shell.Session.TopicPath))), g.Body);
        if (source.Body != shell.Session.SavedBody)
        {
            shell.Session.UpdateSavedBody(source.Body);
            await shell.ActiveEditor.Load(shell.Session.EditorData(shell.Session.TopicPath, source));
        }
        else await shell.ActiveEditor.Numbering(shell.Session.EditorData(shell.Session.TopicPath, null));
        shell.Location(shell.Session.CursorLine);
        MarkTab(shell.Session.TopicPath);
        shell.Navigation.Select(shell.Session.TopicPath);
        shell.AdaptWorkspace();
        shell.Tools.Inspect();
        shell.Diagnostics.ShowProblems();
        await shell.RefreshPreview();
        shell.PreviewSync.FollowPdf();
        shell.Repository.RenderWork();
        _ = shell.Repository.RefreshTopicHistory();
    }

    /// <summary>Activates the group by its number in reading order (Ctrl+1, Ctrl+2…) and gives it the focus.</summary>
    internal async Task GoToGroup(int number)
    {
        var list = Groups.ToList();
        if (number < 1 || number > list.Count) return;
        await Activate(list[number - 1]);
        if (_floating.TryGetValue(_group, out var window)) window.Activate();
        else shell.Activate();
        shell.ActiveEditor.Control.Focus();
    }

    /// <summary>Loads a topic into a group that is not the active one, without activating it.</summary>
    private async Task LoadWhenIdle(Group g, string path)
    {
        var source = SourceText.Analyze(Text.Read(shell.Session.FileOf(path)));
        g.Topic = g.Active = path;
        g.Body = source.Body;
        g.Inspector.Refresh();
        g.Line = 0;
        if (!g.Tabs.Contains(path)) g.Tabs.Add(path);
        await g.Editor.Load(shell.Session.EditorData(path, source));
        RenderTabs();
    }

    /// <summary>A change that comes from an inactive group (its deferred save) is written to its topic without switching groups.</summary>
    internal async Task FlushInactive()
    {
        foreach (var group in Inactive.ToList())
        {
            if (group.Topic is not { } topic || !group.Ready.Task.IsCompletedSuccessfully) continue;
            var body = await group.Editor.ReadMarkdown(topic) ?? throw new IOException(L.T("Recovery_SaveFailed"));
            SaveInactive(group, topic, body);
        }
    }

    internal void SaveInactive(Group g, string topic, string markdown)
    {
        if (g.Topic != topic || markdown == g.Body || shell.Session.ActiveManual == null) return;
        shell.Session.Checkpoint(topic, markdown, g.Body);
        g.Body = shell.Session.Documents.WriteBody(topic, markdown, g.Body);
        g.Inspector.Refresh();
    }

    /// <summary>After reading the manual again: each inactive group reloads its topic; topics that no longer exist are closed.</summary>
    internal async Task ReloadInactive()
    {
        foreach (var g in Inactive.ToList())
        {
            g.Tabs.RemoveAll(p => !shell.Session.Exists(p));
            if (g.Tabs.Count == 0)
            {
                Remove(g);
                continue;
            }
            var path = g.Topic != null && g.Tabs.Contains(g.Topic) ? g.Topic : g.Tabs[0];
            await LoadWhenIdle(g, path);
        }
    }

    /// <summary>While a manual's groups are being taken down or rebuilt they are not saved: what was saved would be lost.</summary>
    private bool _skipSavingGroups;

    /// <summary>Opening another manual or project leaves a single, empty group. What was saved for the previous manual does not change.</summary>
    internal async Task CloseSplit()
    {
        _skipSavingGroups = true;
        try
        {
            if (Divided)
            {
                var first = _group0 != null && _tiling.Contains(_group0) ? _group0 : _tiling.Leaves.First();
                if (_group != first) await Activate(first);
                foreach (var g in Inactive.ToList()) Remove(g);
            }
            foreach (var g in Groups) { g.Tabs.Clear(); g.Active = null; g.Inspector.Set(null, save: false); }
        }
        finally { _skipSavingGroups = false; }
    }

    /// <summary>Sends the numbering and the problems to the editors of the inactive groups.</summary>
    internal async Task NumberInactive()
    {
        foreach (var g in Inactive)
            if (g.Topic is { } other && shell.Session.Exists(other))
                await g.Editor.Numbering(shell.Session.EditorData(other, null));
    }

    /// <summary>
    /// The active group has the accent on its active tab; the others, dimmed. The preview button goes in the bar of the
    /// top right group, like the editor actions in VS Code.
    /// </summary>
    internal void RenderGroups()
    {
        shell.AdaptWorkspace();
        var showPreview = shell.C<Button>("ShowPreview");
        var topRight = _tiling.Leaves.OrderBy(g => _groupsPanel.AreaOf(g).Y).ThenByDescending(g => _groupsPanel.AreaOf(g).Right).FirstOrDefault() ?? _group;
        if (showPreview.Parent is Panel before && before != topRight.Actions) before.Children.Remove(showPreview);
        if (showPreview.Parent == null) topRight.Actions.Children.Add(showPreview);
        foreach (var g in Groups)
        {
            g.Header.Classes.Set("group-active", g == _group && Divided);
            g.Header.Classes.Set("group-dimmed", g != _group);
            FloatingTitle(g);
        }
    }

    // ---------------------------------------------------------------- saving and restoring

    private Avalonia.Threading.DispatcherTimer? _saveGroupsTimer;

    internal void SaveGroups(bool immediate = false)
    {
        if (shell.Session.ActiveManual == null || _tiling == null || _skipSavingGroups) return;
        var key = $"{shell.Session.ActiveProject?.Root}|{shell.Session.ActiveManual.Name}";
        _group.Topic = shell.Session.TopicPath;
        shell.CurrentSettings.Groups[key] = new SavedGroups(
            _tiling.Save(g => g.Id.ToString()),
            Groups.ToDictionary(g => g.Id.ToString(), g => new SavedGroup([.. g.Tabs.Where(p => p != g.HoverTab)], g.Active == g.HoverTab ? g.Tabs.LastOrDefault(p => p != g.HoverTab) : g.Active, g.Inspector.Mode)),
            _group.Id.ToString(),
            WindowsToSave());
        if (immediate)
        {
            _saveGroupsTimer?.Stop();
            shell.CurrentSettings.Save();
            return;
        }
        if (_saveGroupsTimer == null)
        {
            _saveGroupsTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _saveGroupsTimer.Tick += (_, _) =>
            {
                _saveGroupsTimer.Stop();
                shell.CurrentSettings.Save();
            };
        }
        _saveGroupsTimer.Stop();
        _saveGroupsTimer.Start();
    }

    internal void FlushGroupSave()
    {
        if (_saveGroupsTimer?.IsEnabled == true)
        {
            _saveGroupsTimer.Stop();
            shell.CurrentSettings.Save();
        }
    }

    /// <summary>
    /// Puts back the groups and tabs the manual had. What no longer exists is skipped; a broken save leaves a single
    /// group and never keeps the manual from opening.
    /// </summary>
    internal async Task<bool> RestoreGroups()
    {
        if (shell.Session.ActiveManual == null || !shell.CurrentSettings.Groups.TryGetValue($"{shell.Session.ActiveProject?.Root}|{shell.Session.ActiveManual.Name}", out var saved)) return false;
        _skipSavingGroups = true;
        try
        {
            var data = saved.Groups.ToDictionary(k => k.Key, k => k.Value with { Tabs = k.Value.Tabs.Where(shell.Session.Exists).ToList() });
            var keys = data.Where(d => d.Value.Tabs.Count > 0).Select(d => d.Key).ToList();
            if (keys.Count == 0) return false;
            // the first group that turns up reuses the editor that is already open
            var created = new Dictionary<string, Group>();
            var first = true;
            var tiling = Tiling<Group>.Load(saved.Tree, k =>
            {
                if (!keys.Contains(k)) return null;
                if (created.TryGetValue(k, out var done)) return done;
                Group g;
                if (first) { g = _group; first = false; }
                else
                {
                    var view = new EditorHost();
                    g = new Group(shell, view, _nextGroup++);
                    PrepareBar(g);
                }
                return created[k] = g;
            });
            // no tabs in the main window but some separate windows: the main one keeps its empty group
            if (tiling == null && (saved.Windows ?? []).Any(w => keys.Contains(w.Group))) tiling = _tiling;
            if (tiling == null || !tiling.Contains(_group)) return false;
            _tiling = tiling;
            _groupsPanel.Tiling = tiling;
            _groupUsage.Clear();
            _groupUsage.AddRange(tiling.Leaves);
            RenderGroups();
            foreach (var g in tiling.Leaves.Where(g => g != _group)) await Launch(g);
            // the separate windows, where they were
            foreach (var w in saved.Windows ?? [])
                if (keys.Contains(w.Group) && !created.ContainsKey(w.Group))
                    created[w.Group] = await NewFloating(VisiblePosition(w), new Size(w.Width, w.Height));
            foreach (var (k, g) in created)
            {
                g.Tabs.Clear();
                g.Tabs.AddRange(data[k].Tabs);
                g.Inspector.Set(data[k].Inspector, save: false);
                var activeTab = data[k].Active is { } a && g.Tabs.Contains(a) ? a : g.Tabs[0];
                if (g == _group) { _group.Active = activeTab; continue; }
                await LoadWhenIdle(g, activeTab);
            }
            var activeGroup = created.GetValueOrDefault(saved.Active) ?? _group;
            if (_group.Active is { } firstTab) await shell.Session.OpenTopic(firstTab);
            else Clear(_group);
            if (activeGroup != _group) await Activate(activeGroup);
            _skipSavingGroups = false;
            SaveGroups();
            return true;
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidOperationException or KeyNotFoundException)
        {
            MainWindow.Register("saved groups discarded: " + e.Message);
            foreach (var g in Inactive.ToList()) Remove(g);
            return false;
        }
        finally { _skipSavingGroups = false; }
    }
}
