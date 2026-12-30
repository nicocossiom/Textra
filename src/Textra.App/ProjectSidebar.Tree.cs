using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Textra.Engine;

namespace Textra.App;

/// <summary>Topic tree: selection, adding, deleting, renaming and reordering by dragging.</summary>
internal sealed partial class ProjectSidebar(MainWindow shell)
{
    internal static readonly DataFormat<string> TopicFormat = DataFormat.CreateStringApplicationFormat("textra-topic");
    private readonly Dictionary<string, bool> _collapsed = [];
    private PointerPressedEventArgs? _pressed;
    private Point _source;

    // Keyboard browsing highlights an index row without replacing the open document.
    internal bool MovingIndex { get; set; }

    internal void RestoreOpenTopic()
    {
        if (shell.CurrentSettings.Vim && shell.Session.TopicPath != null && shell.C<TreeView>("Tree").SelectedItem is TopicNode row && row.RelativePath != shell.Session.TopicPath)
            Select(shell.Session.TopicPath);
    }

    internal void PrepareTree()
    {
        var tree = shell.C<TreeView>("Tree");
        tree.SelectionChanged += async (_, _) =>
        {
            if (!shell.Session.Loading && !MovingIndex && tree.SelectedItem is TopicNode n) await shell.Try(() => shell.Session.OpenTopic(n.RelativePath));
        };
        // a right click selects the topic; the menu is filled for the selected topic when it opens (also from the keyboard)
        var menu = new ContextMenu();
        tree.ContextMenu = menu;
        tree.ContextRequested += (_, e) => { if (NodeAt(e.Source) is { } n) Select(n.RelativePath); };
        FillTreeMenu(menu, null);
        tree.SelectionChanged += (_, _) => FillTreeMenu(menu, tree.SelectedItem as TopicNode);

        tree.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            // A click on a keyboard-highlighted row must still open it.
            if (e.GetCurrentPoint(tree).Properties.IsLeftButtonPressed) RestoreOpenTopic();
            _pressed = e.GetCurrentPoint(tree).Properties.IsLeftButtonPressed ? e : null;
            _source = e.GetPosition(tree);
        }, RoutingStrategies.Tunnel);
        tree.AddHandler(InputElement.PointerReleasedEvent, (_, _) => _pressed = null, RoutingStrategies.Tunnel);
        tree.AddHandler(InputElement.PointerMovedEvent, async (_, e) =>
        {
            if (_pressed is not { } pressed || (e.GetPosition(tree) - _source) is var d && Math.Abs(d.X) + Math.Abs(d.Y) < 8) return;
            _pressed = null;
            if (NodeAt(pressed.Source) is not { } n || n.RelativePath == "index.md") return;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(TopicFormat, n.RelativePath));
            await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Move | DragDropEffects.Copy);
        }, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(tree, true);
        tree.AddHandler(DragDrop.DragOverEvent, (_, e) =>
            e.DragEffects = e.DataTransfer.Contains(TopicFormat) && NodeAt(e.Source) != null ? DragDropEffects.Move : DragDropEffects.None);
        tree.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            var source = e.DataTransfer.TryGetValue(TopicFormat);
            if (source == null || e.Source is not Visual v || v.FindAncestorOfType<TreeViewItem>(true) is not { DataContext: TopicNode target } item) return;
            // top part: before; bottom: after; middle: as a subtopic
            var header = (Visual?)v.FindAncestorOfType<StackPanel>(true) ?? item;
            var height = Math.Max(1, header.Bounds.Height);
            var y = e.GetPosition(header).Y / height;
            await shell.Try(() => Drop(source, target.RelativePath, y < 0.3 ? -1 : y > 0.7 ? 1 : 0));
        });
    }

    private static TopicNode? NodeAt(object? source) =>
        (source as Visual)?.FindAncestorOfType<TreeViewItem>(true)?.DataContext as TopicNode;

    private async Task Drop(string source, string target, int location)
    {
        if (shell.Session.ActiveManual == null || source == target) return;
        var topic = shell.Session.ActiveManual.Topic(target)!;
        if (topic.IsStart) location = 1;
        await shell.Session.Flush();
        string? parent;
        int position;
        if (location == 0)
        {
            parent = target;
            position = topic.Children.Count;
        }
        else
        {
            parent = topic.Parent?.RelativePath;
            var siblings = (topic.Parent?.Children ?? shell.Session.ActiveManual.Roots).Where(t => !t.IsStart).ToList();
            position = topic.IsStart ? 0 : siblings.IndexOf(topic) + (location > 0 ? 1 : 0);
        }
        var map = Editing.Move(shell.Session.ActiveManual, source, parent, position);
        await AfterReorganizing(map.GetValueOrDefault(source));
    }

    internal async Task AfterReorganizing(string? open)
    {
        shell.Session.InvalidateTopic(); // the open file may have been renamed
        await shell.Session.Reload(open);
    }

    internal void FillTree()
    {
        var tree = shell.C<TreeView>("Tree");
        var filter = shell.C<TextBox>("FilterTopics").Text?.Trim() ?? "";
        TopicNode? Node(Topic t) => NodeAtLevel(t, 0);
        TopicNode? NodeAtLevel(Topic t, int level)
        {
            var chapterRoot = t.IncludedBy != null && t.Parent?.IncludedBy == null;
            var icon = t.Data.Hidden ? "Hidden" : t.IsStart ? "Manual"
                : chapterRoot ? "SharedChapter" : t.Children.Count > 0 ? "Section" : "Topic";
            var children = t.Children.Select(h => NodeAtLevel(h, level + 1)).OfType<TopicNode>().ToList();
            // its own change wins; otherwise the most important one inside (modified, new, deleted)
            char? own = _changed.TryGetValue(t.RelativePath, out var c) ? c : null;
            var inside = children.Where(h => h.Change != null).Select(h => h.Change!.Value).ToList();
            char? fromInside = inside.Contains('M') ? 'M' : inside.Contains('A') ? 'A' : inside.Contains('D') ? 'D' : null;
            var n = new TopicNode
            {
                RelativePath = t.RelativePath, Title = t.IsStart ? L.T("Tree_Home") : t.Title, Status = t.Data.Status, Hidden = t.Data.Hidden, Icon = Ui.Icon(icon),
                Excluded = t.Excluded,
                SharedChapter = t.IncludedBy == null ? null : SharedChapterName(t),
                Change = own ?? fromInside, ChangeInside = own == null && fromInside != null, Level = level,
            };
            n.Children.AddRange(children);
            // with a filter, the matching topics and those that contain them remain
            return filter.Length == 0 || n.Children.Count > 0 || t.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ? n : null;
        }
        var nodes = shell.Session.ActiveManual!.Roots.Select(Node).OfType<TopicNode>().ToList();
        // the same topics in the same places: only their state changes, with no flicker and no lost scroll or expansion
        static IEnumerable<(string, int)> Shape(IEnumerable<TopicNode> list) =>
            list.SelectMany(n => Shape(n.Children).Prepend((n.RelativePath, n.Level)));
        static IEnumerable<TopicNode> All(IEnumerable<TopicNode> list) => list.SelectMany(n => All(n.Children).Prepend(n));
        if (tree.ItemsSource is List<TopicNode> old && Shape(old).SequenceEqual(Shape(nodes)))
        {
            foreach (var (a, b) in All(old).Zip(All(nodes))) a.Update(b);
            return;
        }
        shell.Session.Loading = true;
        tree.ItemsSource = nodes;
        shell.Session.Loading = false;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Expand(tree);
            if (shell.Session.TopicPath != null) Select(shell.Session.TopicPath);
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private static void Expand(ItemsControl control)
    {
        for (var i = 0; i < control.ItemCount; i++)
            if (control.ContainerFromIndex(i) is TreeViewItem item)
            {
                item.IsExpanded = true;
                item.UpdateLayout();
                Expand(item);
            }
    }

    internal void Select(string path)
    {
        var tree = shell.C<TreeView>("Tree");
        TopicNode? Search(IEnumerable<TopicNode> nodes)
        {
            foreach (var n in nodes)
                if (n.RelativePath == path) return n;
                else if (Search(n.Children) is { } h) return h;
            return null;
        }
        var node = Search(tree.ItemsSource as IEnumerable<TopicNode> ?? []);
        var before = shell.Session.Loading;
        shell.Session.Loading = true;
        tree.SelectedItem = node;
        shell.Session.Loading = before;
    }

    internal string? SelectedTopic => shell.Session.TopicPath != null && !shell.Session.TopicPath.StartsWith(MainWindow.Shared) ? shell.Session.TopicPath : null;

    private void FillTreeMenu(ContextMenu menu, TopicNode? n)
    {
        menu.Items.Clear();
        void E(string text, string icon, string id) =>
            menu.Items.Add(Ui.Entry(text, icon, () => _ = shell.Actions.Execute(id), shell.Actions.GestureOf(id)));
        if (n != null)
        {
            menu.Items.Add(Ui.Entry(L.T("Common_Open"), "Editor", () => _ = shell.Try(() => shell.Session.OpenTopic(n.RelativePath))));
            menu.Items.Add(new Separator());
        }
        var topic = n == null ? null : shell.Session.ActiveManual?.Topic(n.RelativePath);
        // inside a shared chapter the topics are those of shared/: the chapter moves or goes away as a whole
        var inChapter = topic?.IncludedBy != null;
        var chapterRoot = inChapter && topic!.Parent?.IncludedBy == null;
        void A(string text, string icon, string id, bool active) =>
            menu.Items.Add(Ui.Entry(text, icon, () => _ = shell.Actions.Execute(id), shell.Actions.GestureOf(id), active));
        E(L.T("Tree_NewTopic"), "New", "topic.new");
        menu.Items.Add(
            Ui.Entry(
                L.T("Tree_IncludeChapter"),
                "SharedChapter",
                () => _ = shell.Try(() => IncludeChapter()),
                active: !inChapter || chapterRoot
            )
        );
        if (n != null)
        {
            A(L.T("Tree_NewSubtopic"), "Subtopic", "topic.newSubtopic", !inChapter);
            A(L.T("Tree_Rename"), "Rename", "topic.rename", !inChapter);
            menu.Items.Add(Ui.Entry(L.T("Tree_MoveUp"), "Up", () => _ = shell.Try(() => MoveBy(n.RelativePath, -1)), active: n.RelativePath != "index.md"));
            menu.Items.Add(Ui.Entry(L.T("Tree_MoveDown"), "Down", () => _ = shell.Try(() => MoveBy(n.RelativePath, 1)), active: n.RelativePath != "index.md"));
            var status = new MenuItem { Header = L.T("Tree_Status"), Icon = Ui.Render("Check") };
            foreach (var (value, name) in new[] { ((string?)null, L.T("Tree_NoStatus")), (Statuses.Draft, L.T("Tree_StatusDraft")), (Statuses.Review, L.T("Tree_StatusReview")), (Statuses.Approved, L.T("Tree_StatusApproved")) })
                status.Items.Add(Ui.Entry(name, n.Status == value ? "Check" : null, () => _ = shell.Try(() => SetStatus(n.RelativePath, value))));
            menu.Items.Add(status);
            menu.Items.Add(
                Ui.Entry(
                    L.T("Tree_Conditions"),
                    "Condition",
                    () => _ = shell.Try(() => shell.Tools.EditTopicConditions(n.RelativePath)),
                    active: !inChapter || chapterRoot
                )
            );
            menu.Items.Add(
                Ui.Entry(
                    L.T("Tree_ShareChapter"),
                    "SharedChapter",
                    () => _ = shell.Try(() => ShareChapter(n.RelativePath)),
                    active: !inChapter && topic is { IsStart: false }
                )
            );
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.Entry(L.T("Tree_CopyLink"), "Copy", () => _ = shell.CopyText($"[{n.Title}]({shell.Session.ActiveManual!.Link(shell.Session.TopicPath ?? "index.md", n.RelativePath)})")));
            menu.Items.Add(Ui.Entry(L.T("Tree_ShowHistory"), "History", () => _ = shell.Try(() => shell.Repository.ShowTopicHistory(n.RelativePath))));
            E(L.T("Tree_Delete"), "Delete", "topic.delete");
        }
        menu.Items.Add(new Separator());
        E(L.T("Tree_EditShared"), "Shared", "topic.editShared");
    }

    /// <summary>The name in shared/ of the chapter a topic belongs to.</summary>
    private static string SharedChapterName(Topic t) =>
        t.RelativePath[Paths.SharedRoot.Length..].Split('/')[0];

    internal async Task ShareChapter(string path)
    {
        var t = shell.Session.ActiveManual!.Topic(path)!;
        var count = 0;
        void Count(Topic x)
        {
            count++;
            x.Children.ForEach(Count);
        }
        Count(t);
        if (
            !await Dialogs.Confirm(
                shell,
                L.T("Tree_ShareChapterTitle"),
                L.F("Tree_ShareChapterConfirm", t.Title, count),
                L.T("Tree_ShareChapterButton")
            )
        )
            return;
        await shell.Session.Flush();
        var opened = shell.Session.TopicPath;
        shell.Session.InvalidateTopic();
        var map = Editing.ShareChapter(shell.Session.ActiveProject!.Load(shell.Session.ActiveManual.Name), path);
        await AfterReorganizing(opened == null ? null : map.GetValueOrDefault(opened, opened));
    }

    /// <summary>Includes a chapter of shared/ after the selected topic (at its level).</summary>
    /// <param name="name">The chapter (shared/name); null: it is chosen from the project's.</param>
    internal async Task IncludeChapter(string? name = null)
    {
        if (shell.Session.ActiveManual == null)
            return;
        var chapters = Editing.SharedChapters(shell.Session.ActiveProject!);
        var used = shell.Session.ActiveManual
            .Topics.Where(t => t.IncludedBy != null)
            .Select(SharedChapterName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (chapters.Count == 0)
        {
            await Dialogs.Warn(shell, L.T("Tree_IncludeChapterTitle"), L.T("Tree_NoSharedChapters"));
            return;
        }
        var i = name != null
            ? chapters.FindIndex(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
            : await Dialogs.Choose(
            shell,
            L.T("Tree_IncludeChapterTitle"),
            L.T("Tree_IncludeButton"),
            chapters
                .Select(c => new Option(
                    c.Title,
                    "shared/"
                        + c.Name
                        + (used.Contains(c.Name) ? " · " + L.T("Tree_AlreadyIncluded") : "")
                ))
                .ToList()
        );
        if (i < 0)
            return;
        await shell.Session.Flush();
        var current = SelectedTopic is { } r ? shell.Session.ActiveManual.Topic(r) : null;
        var created = Editing.IncludeChapter(
            shell.Session.ActiveManual,
            current?.Parent?.RelativePath,
            chapters[i].Name
        );
        await AfterReorganizing(created);
    }

    private async Task MoveBy(string path, int step)
    {
        var t = shell.Session.ActiveManual!.Topic(path)!;
        var siblings = (t.Parent?.Children ?? shell.Session.ActiveManual.Roots).Where(x => !x.IsStart).ToList();
        var i = siblings.IndexOf(t) + step;
        if (i >= 0 && i < siblings.Count) await Drop(path, siblings[i].RelativePath, step);
    }

    private async Task SetStatus(string path, string? status)
    {
        await shell.Session.Flush();
        var file = shell.Session.ActiveManual!.FilePath(path);
        Text.Write(file, SourceText.Analyze(Text.Read(file)).WithKey("status", status).ToString());
        // the open topic keeps its place in the editor (and its undo); only the status changes
        if (path == shell.Session.TopicPath) await shell.ActiveEditor.SetProperties(new(Status: status ?? ""));
        if (shell.Session.TopicPath != null) await shell.Session.Refresh();
        else
        {
            shell.Session.ReloadManual();
            FillTree();
        }
    }

    internal async Task NewTopic(bool subtopic)
    {
        if (shell.Session.ActiveManual == null) return;
        var current = SelectedTopic is { } r ? shell.Session.ActiveManual.Topic(r) : null;
        var parent = subtopic ? current is { IsStart: false } ? current.RelativePath : null : current?.Parent?.RelativePath;
        var d = await Dialogs.Ask(shell, subtopic && parent != null ? L.F("Tree_SubtopicOf", current!.Title) : L.T("Tree_NewTopic"), L.T("Common_Create"), new Field(L.T("Tree_TitleField")));
        if (d == null || d[0].Trim().Length == 0) return;
        await shell.Session.Flush();
        var created = Editing.NewTopic(shell.Session.ActiveManual, parent, d[0]);
        await AfterReorganizing(created);
    }

    internal async Task RenameTopic()
    {
        if (shell.Session.ActiveManual == null || SelectedTopic is not { } path) return;
        var d = await Dialogs.Ask(shell, L.T("Tree_RenameTitle"), L.T("Tree_RenameButton"), new Field(L.T("Tree_TitleField"), shell.Session.ActiveManual.Topic(path)!.Title));
        if (d == null || d[0].Trim().Length == 0) return;
        await shell.Session.Flush();
        var map = Editing.Rename(shell.Session.ActiveManual, path, d[0]);
        await AfterReorganizing(map.GetValueOrDefault(path, path));
    }

    internal async Task DeleteTopic()
    {
        if (shell.Session.ActiveManual == null || SelectedTopic is not { } path || path == "index.md") return;
        await shell.Session.Flush();
        shell.Session.ReloadManual();
        var topic = shell.Session.ActiveManual.Topic(path)!;
        IEnumerable<Topic> Branch(Topic t) => t.Children.SelectMany(Branch).Prepend(t);
        var branch = Branch(topic).ToList();
        var message = branch.Count switch
        {
            1 => L.F("Tree_DeleteConfirm", topic.Title),
            2 => L.F("Tree_DeleteConfirmBranch_One", topic.Title),
            _ => L.F("Tree_DeleteConfirmBranch_Other", topic.Title, branch.Count - 1),
        };
        var incoming = shell.Session.ActiveManual.IncomingLinks(branch);
        if (incoming.Count > 0)
            message = L.F("Tree_DeleteBrokenLinks", message, string.Join('\n', incoming.Select(e => "• " + e.Source.Title).Distinct()));
        if (!await Dialogs.Confirm(shell, L.T("Tree_DeleteTitle"), message, L.T("Common_Delete"))) return;
        var opened = shell.Session.TopicPath;
        shell.Session.InvalidateTopic();
        try { Editing.Delete(shell.Session.ActiveManual, path); }
        catch
        {
            await shell.Session.Reload(opened);
            throw;
        }
        await AfterReorganizing(null);
    }
}
