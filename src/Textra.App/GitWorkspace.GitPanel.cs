using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// The Git panel ("work"), in folding sections whose state is remembered: the current branch and its sync with the
/// server (pull, push, fetch), the changes (staged and not, as a list or a tree by folder, with the commit box), the
/// branches, the last commits, the team and GitLab releases.
/// </summary>
internal sealed partial class GitWorkspace
{
    private string? _workDrawn;
    private readonly HashSet<(string? Root, bool Staged, string Group, string? Folder)> _foldedChanges = [];

    /// <summary>Everything the work panel shows, as text: equal means there is nothing to draw again.</summary>
    private string WorkSignature()
    {
        var t = new System.Text.StringBuilder();
        void A(object? o) => t.Append(o).Append('\u001f');
        A(shell.Session.ActiveProject?.Root); A(HasReadStatus); A(shell.Session.TopicPath); A(HasServer); A(ServerErrorMessage); A(shell.Account.MembersLoading); A(shell.Account.ProjectWeb); A(shell.Account.SignedInProfile?.User);
        A(shell.CurrentSettings.ChangesAsTree);
        if (Snapshot is { } g)
        {
            A(g.Branch); A(g.MainBranch); A(g.RemoteUrl); A(g.HasUpstream); A(g.Ahead); A(g.Merging);
            foreach (var b in g.AllBranches) { A(b); A(g.Descriptions.GetValueOrDefault(b.Name)); }
            foreach (var v in g.Recent) A(v.Id);
        }
        foreach (var c in _changeList) { A(c.Change); A(c.Title); A(c.Folder); A(c.Group); }
        A(shell.Diagnostics.Items.Count(p => p.Severity == Severity.Error)); A(Snapshot?.Behind);
        A(MergeRequests == null);
        foreach (var m in MergeRequests ?? []) { A(m.Number); A(m.Title); A(m.Branch); A(m.Author); }
        foreach (var m in shell.Account.Members) { A(m.User); A(m.Role); }
        return t.ToString();
    }

    /// <summary>A section still being read: a line that says so, in place of what it will show.</summary>
    internal static Control Loading(string text)
    {
        var t = ProjectSidebar.Note(text);
        t.Name = "Loading";
        Avalonia.Automation.AutomationProperties.SetName(t, text);
        return t;
    }

    /// <summary>
    /// Keyboard folding is available from the header and its descendants.
    /// </summary>
    internal sealed class GitSection(Action<bool> setExpanded) : StackPanel
    {
        public void SetExpanded(bool expanded) => setExpanded(expanded);
    }

    /// <summary>
    /// A folding section of the panel: a header with a chevron, its title and its buttons on the right, and the content
    /// below. Whether it is folded is kept in the settings, by <paramref name="id"/> (also the header's name).
    /// </summary>
    private Control Section(string id, string title, IEnumerable<Control> content, params Control[] actions)
    {
        var open = !shell.CurrentSettings.FoldedGitSections.Contains(id);
        var chevron = Ui.Render("Right", "mini");
        chevron.RenderTransformOrigin = RelativePoint.Center;
        chevron.Margin = new Thickness(0, 0, 4, 0);
        var label = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        label.Classes.Add("label");
        var toggle = new Button
        {
            Name = id, Padding = new Thickness(2, 2, 6, 2), MinHeight = 26,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new DockPanel { Children = { chevron, label } },
        };
        toggle.Classes.Add("tool");
        Avalonia.Automation.AutomationProperties.SetName(toggle, title);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        bar.Children.AddRange(actions);
        var head = new DockPanel();
        DockPanel.SetDock(bar, Dock.Right);
        head.Children.Add(bar);
        head.Children.Add(toggle);
        var body = new StackPanel { Spacing = 6, Margin = new Thickness(0, 2, 0, 4) };
        body.Children.AddRange(content);
        void Show()
        {
            body.IsVisible = open;
            chevron.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse(open ? "rotate(90deg)" : "rotate(0deg)");
            Avalonia.Automation.AutomationProperties.SetHelpText(toggle, open ? "expanded" : "collapsed");
        }
        Show();
        void SetExpanded(bool expanded)
        {
            if (open == expanded) return;
            if (!expanded && body.IsKeyboardFocusWithin)
            {
                toggle.Focus(NavigationMethod.Tab);
                toggle.BringIntoView();
            }
            open = expanded;
            Show();
            shell.CurrentSettings.FoldedGitSections.Remove(id);
            if (!open) shell.CurrentSettings.FoldedGitSections.Add(id);
            shell.CurrentSettings.Save();
        }
        toggle.Click += (_, _) => SetExpanded(!open);
        return new GitSection(SetExpanded) { Margin = new Thickness(-4, 4, 0, 0), Children = { head, body } };
    }

    /// <summary>
    /// Draws the work panel from what was last read (<see cref="RefreshGit"/>, <see cref="RefreshServer"/>), without
    /// waiting for git or GitLab: what is not read yet says it is loading.
    /// </summary>
    internal void RenderWork()
    {
        if (shell.CurrentPanel != "work") return;
        // most reads find nothing new: drawing again would only close a menu the user has open on a row
        var signature = WorkSignature();
        if (signature == _workDrawn) return;
        _workDrawn = signature;
        var children = new List<Control>();
        var panel = shell.C<StackPanel>("Work");
        if (shell.Session.ActiveProject == null) { }
        else if (!HasReadStatus)
        {
            children.Add(ProjectSidebar.PanelTitle(L.T("Work_CurrentBranch")));
            children.Add(Loading(L.T("Work_LoadingRepository")));
        }
        else if (Snapshot is not { } git)
        {
            children.Add(ProjectSidebar.Note(L.T("Work_NotVersioned")));
            children.Add(shell.Navigation.CommandButton("Gitlab", "project.publishToGitLab", primary: true));
            children.Add(shell.Navigation.CommandButton("Download", "project.download"));
        }
        else
        {
            var remote = git.RemoteUrl != null;
            // the merge requests are known once GitLab answered; without a server there are none
            var serverPending = remote && HasServer != false && MergeRequests == null;
            var mergeRequests = MergeRequests ?? [];
            var mine = mergeRequests.FirstOrDefault(x => x.Branch == git.Branch);
            var inReview = mergeRequests.Where(x => x.Branch != git.Branch).ToList();
            if (git.Merging)
            {
                children.Add(ProjectSidebar.PanelTitle(L.T("Work_MergeInProgress")));
                children.Add(ProjectSidebar.Note(L.T("Work_MergeInProgressNote")));
                children.Add(shell.Navigation.CommandButton("Diff", "work.resolveConflicts", primary: true));
            }
            if (!remote)
            {
                children.Add(ProjectSidebar.PanelTitle(L.T("Work_Server")));
                children.Add(ProjectSidebar.Note(L.T("Work_LocalOnly")));
                children.Add(shell.Navigation.CommandButton("Gitlab", "project.publishToGitLab", primary: true));
            }
            var help = Ui.Button("Help", L.T("Work_HowItWorks"), () => _ = shell.Actions.Execute("help.workflow"));
            children.Add(Section("GitBranchSection", L.T("Work_CurrentBranch"), BranchSection(git, remote, serverPending, mine, inReview), help));

            var changes = _changeList.Count;
            var view = Ui.Button(shell.CurrentSettings.ChangesAsTree ? "List" : "Topics", L.T(shell.CurrentSettings.ChangesAsTree ? "Work_ViewAsList" : "Work_ViewAsTree"), () =>
            {
                shell.CurrentSettings.ChangesAsTree = !shell.CurrentSettings.ChangesAsTree;
                shell.CurrentSettings.Save();
                RenderWork();
            });
            view.Name = "ChangesView";
            var all = Ui.Button("Diff", L.T("Work_SeeAllChanges"), () => _ = shell.Try(() => ShowUncommitted()));
            all.Name = "SeeAllChanges";
            all.IsEnabled = changes > 0;
            children.Add(Section("GitChangesSection", changes == 0 ? L.T("Work_ChangesTitle") : L.F("Work_UncommittedTitle", changes), ChangesSection(git, remote), view, all));

            var branches = Ui.Button("Plus", shell.Actions.Help("work.newBranch"), () => _ = shell.Actions.Execute("work.newBranch"));
            branches.Name = "NewBranch";
            var actions = new List<Control> { branches };
            if (remote)
            {
                var fetch = Ui.Button("Refresh", shell.Actions.Help("work.fetch"), () => _ = shell.Actions.Execute("work.fetch"));
                fetch.Name = "FetchBranches";
                actions.Add(fetch);
                actions.Add(Ui.Button("Sync", shell.Actions.Help("work.sync"), () => _ = shell.Actions.Execute("work.sync")));
            }
            children.Add(Section("GitBranchesSection", L.T("Work_Branches"), BranchesSection(git, mergeRequests, inReview, serverPending), [.. actions]));

            var history = Ui.Button("History", L.T("Work_ProjectHistory"), () => shell.ShowPanel("history"));
            var compare = Ui.Button("Split", shell.Actions.Help("work.compare"), () => _ = shell.Actions.Execute("work.compare"));
            compare.Name = "CompareVersions";
            children.Add(Section("GitHistorySection", L.T("Work_HistoryTitle"), HistorySection(git), compare, history));
            children.Add(Section("GitTeamSection", L.T("Work_Team"), TeamSection(remote)));
            children.Add(Section("GitReleaseSection", L.T("Work_ReleaseTitle"), ReleaseSection()));
        }
        var restoreFocus = panel.IsKeyboardFocusWithin;
        panel.Children.Clear();
        panel.Children.AddRange(children);
        if (restoreFocus) shell.Panes.FocusPane("sidebar");
    }

    // ---------------------------------------------------------------- the current branch and the server

    private List<Control> BranchSection(GitSnapshot git, bool remote, bool serverPending, MergeRequest? mine, List<MergeRequest> inReview)
    {
        var children = new List<Control>();
        var branch = git.Branch;
        var changes = git.Changes.Count;
        var onWorkItem = git.OnWorkItem;
        var toPush = remote ? git.Ahead : 0;

        // the branch: its name, where it stands, and the next step
        var card = new StackPanel { Spacing = 6 };
        var header = new DockPanel();
        if (onWorkItem && !serverPending)
        {
            var state = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            state.Classes.Add("chip");
            if (mine != null) state.Classes.Add("accent");
            state.Child = new TextBlock { Text = mine != null ? L.F("Work_MergeRequestChip", mine.Number) : L.T("Work_OpenChip"), FontSize = 11 };
            DockPanel.SetDock(state, Dock.Right);
            header.Children.Add(state);
        }
        var where = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        where.Children.Add(Ui.Render(onWorkItem ? "Branch" : "Work", "small"));
        where.Children.Add(new TextBlock { Text = branch.Length == 0 ? L.T("Work_Detached") : branch, FontWeight = FontWeight.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(where);
        card.Children.Add(header);
        // the name written when the branch was created, if it says more than the branch's
        if (git.Descriptions.GetValueOrDefault(branch) is { Length: > 0 } description) card.Children.Add(ProjectSidebar.Note(description));
        card.Children.Add(ProjectSidebar.Note(string.Join(" · ", new[]
        {
            changes == 0 ? L.T("Work_NoChanges") : changes == 1 ? L.T("Work_Uncommitted_One") : L.F("Work_Uncommitted_Other", changes),
            git.Staged > 0 ? L.F("Work_StagedCount", git.Staged) : "",
            toPush > 0 ? (toPush == 1 ? L.T("Work_Unpushed_One") : L.F("Work_Unpushed_Other", toPush)) : "",
            remote && git.Behind > 0 ? (git.Behind == 1 ? L.T("Work_Behind_One") : L.F("Work_Behind_Other", git.Behind)) : "",
            remote && !git.HasUpstream && branch.Length > 0 ? L.T("Work_NoUpstream") : "",
        }.Where(x => x.Length > 0))));
        // the next step, when it is not committing the changes (the box of the changes does that)
        if (changes > 0) { }
        else if (!onWorkItem) card.Children.Add(shell.Navigation.CommandButton("Branch", "work.newBranch", primary: remote));
        else if (serverPending) card.Children.Add(Loading(L.T("Work_LoadingServer")));
        else if (remote && mine == null) card.Children.Add(shell.Navigation.CommandButton("Review", "work.createMergeRequest", primary: true));
        else if (mine != null)
        {
            var open = new Button { Content = Ui.TextIcon("External", L.T("Work_OpenInGitLab")) };
            open.Classes.Add("action");
            open.Click += (_, _) => AccountController.OpenWeb(mine.Url);
            card.Children.Add(open);
        }
        var border = new Border { Child = card };
        border.Classes.Add("row");
        children.Add(border);

        // pull, push and fetch, with what each would bring or send
        if (remote)
        {
            var sync = new Grid { ColumnDefinitions = new("*,4,*,4,*") };
            Button Sync(string name, string icon, string text, string id, int column)
            {
                var b = new Button { Name = name, Content = Ui.TextIcon(icon, text), Padding = new Thickness(6, 3), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
                Avalonia.Automation.AutomationProperties.SetName(b, text);
                ToolTip.SetTip(b, shell.Actions.Help(id));
                b.Click += (_, _) => _ = shell.Actions.Execute(id);
                Grid.SetColumn(b, column);
                sync.Children.Add(b);
                return b;
            }
            var pull = Sync("PullButton", "ArrowDown", git.Behind > 0 ? $"{L.T("Work_Pull")} {git.Behind}" : L.T("Work_Pull"), "work.pull", 0);
            var push = Sync("PushButton", "ArrowUp", git.Ahead > 0 ? $"{L.T("Work_Push")} {git.Ahead}" : L.T("Work_Push"), "work.push", 2);
            Sync("FetchButton", "Refresh", L.T("Work_Fetch"), "work.fetch", 4);
            if (git.Behind > 0) pull.Classes.Add("primary");
            else if (git.Ahead > 0 || (!git.HasUpstream && branch.Length > 0)) push.Classes.Add("primary");
            children.Add(sync);
        }
        if (ServerErrorMessage != null && remote)
        {
            var error = ProjectSidebar.Note(L.F("Work_ServerError", ServerErrorMessage));
            error.Classes.Add("error");
            children.Add(error);
        }
        children.AddRange(Suggestions(git, remote, onWorkItem, changes, toPush, mine, inReview));
        return children;
    }

    /// <summary>
    /// What would be good to do now, each with the button that does it: pull what others pushed, push what is committed
    /// here, fix the manual's errors, finish the drafts, review the merge requests of others.
    /// </summary>
    private List<Control> Suggestions(GitSnapshot git, bool remote, bool onWorkItem, int changes, int toPush, MergeRequest? mine, List<MergeRequest> inReview)
    {
        var tips = new List<Control>();
        void Tip(string icon, string text, string button, Action act, string name)
        {
            var row = new DockPanel();
            var i = Ui.Render(icon, "small");
            i.Margin = new Thickness(0, 2, 8, 0);
            i.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(i, Dock.Left);
            row.Children.Add(i);
            var go = new Button { Content = button, Padding = new Thickness(8, 2), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Name = name };
            go.Classes.Add("chipbutton");
            go.Click += (_, _) => act();
            DockPanel.SetDock(go, Dock.Right);
            row.Children.Add(go);
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(t);
            var card = new Border { Child = row, Padding = new Thickness(10, 8) };
            card.Classes.Add("inset");
            tips.Add(card);
        }
        if (remote && git.Behind > 0)
            Tip("Update", git.Behind == 1 ? L.T("Work_TipBehind_One") : L.F("Work_TipBehind_Other", git.Behind), L.T("Work_Pull"), () => _ = shell.Actions.Execute("work.pull"), "TipUpdate");
        if (remote && onWorkItem && mine != null && toPush > 0)
            Tip("Publish", toPush == 1 ? L.T("Work_TipPush_One") : L.F("Work_TipPush_Other", toPush), L.T("Work_Push"), () => _ = shell.Actions.Execute("work.push"), "TipPush");
        var errors = shell.Diagnostics.Items.Count(p => p.Severity == Severity.Error);
        if (errors > 0 && (changes > 0 || onWorkItem))
            Tip("Error", errors == 1 ? L.T("Work_TipErrors_One") : L.F("Work_TipErrors_Other", errors), L.T("Work_TipSee"), () =>
            {
                if (!shell.CurrentSettings.ShowProblems) shell.TogglePanel("problems");
            }, "TipErrors");
        var drafts = shell.Session.ActiveManual == null ? [] : _changeList
            .Where(c => c.Status != 'D' && c.TopicPath != null && string.Equals(c.Manual, shell.Session.ActiveManual.Name, StringComparison.OrdinalIgnoreCase)
                && shell.Session.ActiveManual.Topic(c.TopicPath)?.Data.Status == Statuses.Draft).ToList();
        if (drafts.Count > 0 && onWorkItem)
            Tip("Review", drafts.Count == 1 ? L.F("Work_TipDraft_One", drafts[0].Title) : L.F("Work_TipDrafts_Other", drafts.Count), L.T("Work_TipOpen"),
                () => _ = shell.Try(() => shell.Session.OpenTopic(drafts[0].TopicPath!)), "TipDrafts");
        if (inReview.Count > 0)
            Tip("Pending", inReview.Count == 1 ? L.T("Work_TipReviews_One") : L.F("Work_TipReviews_Other", inReview.Count), L.T("Review_Review"),
                () => _ = shell.Actions.Execute("work.mergeRequests"), "TipReviews");
        if (onWorkItem && mine != null && changes == 0 && toPush == 0)
            Tip("Review", L.F("Work_TipInReview", mine.Number), L.T("Work_TipOpen"), () => AccountController.OpenWeb(mine.Url), "TipInReview");
        return tips;
    }

    // ---------------------------------------------------------------- the changes

    private string _commitDraft = "";

    private List<Control> ChangesSection(GitSnapshot git, bool remote)
    {
        if (_changeList.Count == 0) return [ProjectSidebar.Note(L.T("Work_NoChanges"))];
        var children = new List<Control> { CommitBox(git, remote) };
        // a file staged and changed again shows in both groups, each with its own mark
        var staged = _changeList.Where(c => c.Change.Staged).Select(c => c with { Status = c.Change.Index }).ToList();
        var unstaged = _changeList.Where(c => c.Change.Unstaged).Select(c => c with { Status = c.Change.WorkTree }).ToList();
        var folds = new List<Action<bool>>();
        Control[] Actions(Button stage)
        {
            if (!shell.CurrentSettings.ChangesAsTree || children.Count > 1) return [stage];
            return [
                Named(Ui.Button("Expand", L.T("Tree_ExpandAll"), () => folds.ForEach(show => show(true))), "ExpandChanges"),
                Named(Ui.Button("Collapse", L.T("Tree_CollapseAll"), () => folds.ForEach(show => show(false))), "CollapseChanges"),
                stage
            ];
        }
        if (staged.Count > 0)
        {
            children.Add(GroupHeader(L.F("Work_StagedTitle", staged.Count),
                Actions(Named(Ui.Button("Minus", L.T("Work_UnstageAll"), () => _ = shell.Try(() => StageFiles(staged, false))), "UnstageAll"))));
            children.AddRange(ChangeRows(staged, true, folds));
        }
        if (unstaged.Count > 0)
        {
            children.Add(GroupHeader(L.F("Work_UnstagedTitle", unstaged.Count),
                Actions(Named(Ui.Button("Plus", L.T("Work_StageAll"), () => _ = shell.Try(() => StageFiles(unstaged, true))), "StageAll"))));
            children.AddRange(ChangeRows(unstaged, false, folds));
        }
        return children;
    }

    private static Button Named(Button b, string name)
    {
        b.Name = name;
        return b;
    }

    private static Control GroupHeader(string text, params Control[] actions)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        bar.Children.AddRange(actions);
        DockPanel.SetDock(bar, Dock.Right);
        row.Children.Add(bar);
        var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        row.Children.Add(t);
        return row;
    }

    /// <summary>
    /// The box to commit: the message and the button, which commits what is staged (with nothing staged, it offers to
    /// commit everything). Ctrl+Enter commits. The menu beside it commits everything, or everything on a new branch.
    /// </summary>
    private Control CommitBox(GitSnapshot git, bool remote)
    {
        var box = new TextBox
        {
            Text = _commitDraft, PlaceholderText = L.T("Work_CommitPlaceholder"), Name = "CommitMessage", AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MinHeight = 56, MaxHeight = 140,
        };
        Avalonia.Automation.AutomationProperties.SetName(box, L.T("Team_CommitMessageField"));
        box.TextChanged += (_, _) => _commitDraft = box.Text ?? "";
        var staged = git.Staged;
        var text = staged > 0 ? L.F("Work_CommitStaged", staged) : L.T("Work_Commit");
        var commit = new Button
        {
            Content = Ui.TextIcon("Check", text), Name = "CommitButton",
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        Avalonia.Automation.AutomationProperties.SetName(commit, text);
        commit.Classes.Add("primary");
        ToolTip.SetTip(commit, shell.Actions.Help("work.commit"));
        string? Message()
        {
            var note = (box.Text ?? "").Trim();
            if (note.Length > 0) return note;
            box.Focus();
            return null;
        }
        async Task Commit(bool all, bool push)
        {
            if (Message() is { } note) await CommitChanges(note, all, push);
        }
        commit.Click += (_, _) => _ = shell.Try(() => Commit(false, false));
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { e.Handled = true; _ = shell.Try(() => Commit(false, false)); }
        };
        Button? more = null;
        more = Ui.Button("More", L.T("Work_MoreCommit"), () =>
        {
            var menu = new MenuFlyout();
            menu.Items.Add(Ui.Entry(L.T("Work_CommitAll"), "Check", () => _ = shell.Try(() => Commit(true, false))));
            if (remote) menu.Items.Add(Ui.Entry(L.T("Work_CommitAndPush"), "ArrowUp", () => _ = shell.Try(() => Commit(staged == 0, true))));
            menu.Items.Add(Ui.Entry(L.T("Command_CommitToNewBranch"), "Branch", () => _ = shell.Try(async () =>
            {
                if (await SaveInNewWorkItem(Message())) _commitDraft = "";
            })));
            menu.ShowAt(more!);
        }, "tool icon");
        more.Name = "CommitMore";
        more.Margin = new Thickness(4, 0, 0, 0);
        var buttons = new DockPanel();
        DockPanel.SetDock(more, Dock.Right);
        buttons.Children.Add(more);
        buttons.Children.Add(commit);
        var p = new StackPanel { Spacing = 6, Margin = new Thickness(0, 2, 0, 4) };
        p.Children.Add(box);
        p.Children.Add(buttons);
        return p;
    }

    /// <summary>A file changed since the last commit, with what it takes to show it as in the tree.</summary>
    private sealed record Changed(char Status, string RelativePath, string Group, int GroupOrder, string Folder, string Title, string? Manual, string? TopicPath, int Order, GitChange Change, string? FolderPath = null);

    /// <summary>
    /// The changes laid out like the tree: by manual and folder, with each topic's title (from any manual of the project),
    /// its M, A or D mark and the path only in the tooltip. What is not a topic goes with its file name. The titles of
    /// deleted topics come from the last version, all of them with a single git.
    /// </summary>
    private async Task<List<Changed>> LayOutChanges(Git git, GitSnapshot state)
    {
        var root = Path.GetFullPath(state.Root);
        var project = shell.Session.ActiveProject;
        var manuals = new Dictionary<string, Manual?>(StringComparer.OrdinalIgnoreCase);
        Manual? ManualNamed(string name)
        {
            if (manuals.TryGetValue(name, out var m)) return m;
            if (shell.Session.ActiveManual?.Name.Equals(name, StringComparison.OrdinalIgnoreCase) == true) m = shell.Session.ActiveManual;
            else
                try { m = File.Exists(Path.Combine(project!.ManualsFolder, name, "manual.yml")) ? Manual.Load(project, name) : null; }
                catch (Exception e) when (e is IOException or InvalidDataException or YamlDotNet.Core.YamlException) { m = null; }
            return manuals[name] = m;
        }
        var list = new List<Changed>();
        var deleted = new List<(int Index, string Path, string TopicPath)>();
        foreach (var change in state.Changes)
        {
            var status = change.Status;
            var path = change.Path.Trim('"');
            var full = Path.GetFullPath(Path.Combine(root, path));
            var rel = project == null ? ".." : Path.GetRelativePath(project.ManualsFolder, full).Replace('\\', '/');
            if (rel.StartsWith("..", StringComparison.Ordinal) || !rel.Contains('/'))
            {
                var folderOf = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
                list.Add(new(status, path, L.T("Changes_OtherFiles"), 2, folderOf, Path.GetFileName(path), null, null, 0, change));
                continue;
            }
            var parts = rel.Split('/', 2);
            var m = ManualNamed(parts[0]);
            var group = m == null ? parts[0] : m.Config.HelpTitle.Length > 0 ? m.Config.HelpTitle : parts[0];
            var groupOrder = parts[0].Equals(shell.Session.ActiveManual?.Name, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
            if (parts[1].StartsWith("docs/", StringComparison.Ordinal) && parts[1].EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                var topicPath = parts[1][5..];
                var topic = m?.Topic(topicPath);
                // a topic's folder is its parent; a folder's (its index.md) is the one above
                var indexFolder = Path.GetDirectoryName(topic?.IsFolder == true ? Paths.Folder(topicPath) : topicPath)?.Replace('\\', '/');
                var folder = topic?.Parent?.Title ?? (indexFolder is { Length: > 0 } c ? m?.Topic(c + "/index.md")?.Title ?? Path.GetFileName(c) : "");
                // a deleted topic is no longer in the manual: its title comes from the last version, read below
                if (topic == null) deleted.Add((list.Count, path, topicPath));
                list.Add(new(status, path, group, groupOrder, folder, topic?.Title ?? Path.GetFileNameWithoutExtension(topicPath), parts[0], topic != null || status != 'D' ? topicPath : null, topic == null ? int.MaxValue : m!.Topics.IndexOf(topic), change, "docs/" + indexFolder));
            }
            else list.Add(new(status, path, group, groupOrder, L.T("Changes_OtherManualFiles"), Path.GetFileName(path), parts[0], null, int.MaxValue, change));
        }
        if (deleted.Count > 0)
        {
            var before = await git.Contents("HEAD", deleted.Select(d => d.Path).ToList());
            foreach (var (i, path, _) in deleted)
                if (before.TryGetValue(path, out var text) && MarkdownTitle(text) is { } title) list[i] = list[i] with { Title = title };
        }
        return list;
    }

    /// <summary>The paths to stage or unstage for some changes: a rename takes its old path too.</summary>
    private static List<string> PathsOf(IEnumerable<Changed> changes) =>
        changes.SelectMany(c => c.Change.From is { } from ? new[] { c.RelativePath, from } : [c.RelativePath]).Distinct().ToList();

    internal static DockPanel ChangeGroupRow(string text, int count, bool staged, Action toggleStage, Action discard)
    {
        var stageIcon = staged ? "Minus" : "Plus";
        var label = L.F("Changes_DiscardGroup", text, count);
        var row = new DockPanel { Background = Brushes.Transparent };
        row.Classes.Add("change-line");
        var bar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        bar.Classes.Add("change-actions");
        bar.Children.Add(Ui.Button("Restore", label, discard));
        bar.Children.Add(Ui.Button(stageIcon, L.F(staged ? "Work_UnstageItem" : "Work_StageItem", text), toggleStage));
        DockPanel.SetDock(bar, Dock.Right);
        row.Children.Add(bar);
        row.ContextMenu = Ui.Menu(
            Ui.Entry(L.T(staged ? "Work_Unstage" : "Work_Stage"), stageIcon, toggleStage),
            new Separator(), Ui.Entry(label, "Restore", discard));
        return row;
    }

    /// <summary>The rows of a group of changes: a tree by manual and folder, or a flat list with where each one is.</summary>
    private List<Control> ChangeRows(List<Changed> list, bool staged, List<Action<bool>> folds)
    {
        var selection = new ChangeSelection<Changed>();
        Control FileRow(Changed c, double indent, string? location) => ChangeRow(c, indent, staged, location, selection);
        var rows = new List<Control>();
        if (!shell.CurrentSettings.ChangesAsTree)
        {
            foreach (var c in list.OrderBy(c => c.GroupOrder).ThenBy(c => c.Group).ThenBy(c => c.Order).ThenBy(c => c.Title))
                rows.Add(FileRow(c, 0, c.Folder.Length > 0 ? $"{c.Group} › {c.Folder}" : c.Group));
            return rows;
        }
        StackPanel Folder(IList<Control> target, string group, string? folder, string icon, string text, List<Changed> files)
        {
            var row = ChangeGroupRow(text, files.Count, staged,
                () => _ = shell.Try(() => StageFiles(files, !staged)),
                () => _ = shell.Try(() => DiscardChanges(files, staged, text)));
            var key = (shell.Session.ActiveProject?.Root, staged, group, folder);
            var contents = new StackPanel();
            var guide = new Border { Child = contents, Margin = new Thickness(10, 0, 0, 0),
                BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(5, 0, 0, 0) };
            guide.Bind(Border.BorderBrushProperty, guide.GetResourceObservable("Line"));
            var arrow = Ui.Render("Right", "mini");
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = folder == null ? FontWeight.SemiBold : FontWeight.Normal };
            var title = new DockPanel { Children = { arrow, Ui.Render(icon, "small muted"), label } };
            arrow.Margin = new Thickness(0, 0, 4, 0);
            title.Children[1].Margin = new Thickness(0, 0, 6, 0);
            var toggle = new Button { Content = title, Classes = { "tool" }, Padding = new Thickness(3, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Avalonia.Automation.AutomationProperties.SetName(toggle, text);
            ToolTip.SetTip(toggle, text);
            void Show(bool expanded)
            {
                if (expanded) _foldedChanges.Remove(key);
                else _foldedChanges.Add(key);
                guide.IsVisible = expanded;
                arrow.Data = Ui.Icon(expanded ? "Down" : "Right");
                if (!expanded) selection.ClearHidden();
            }
            toggle.Click += (_, _) => Show(!guide.IsVisible);
            folds.Add(Show);
            row.Children.Add(toggle);
            target.Add(row);
            target.Add(guide);
            Show(!_foldedChanges.Contains(key));
            return contents;
        }
        foreach (var g in list.GroupBy(c => (c.GroupOrder, c.Group, c.Manual)).OrderBy(g => g.Key.GroupOrder).ThenBy(g => g.Key.Group))
        {
            var id = g.Key.Manual ?? g.Key.Group;
            var manual = Folder(rows, id, null, g.Key.GroupOrder == 2 ? "Data" : "Manual", g.Key.Group, g.ToList());
            foreach (var folder in g.GroupBy(c => (c.Folder, c.FolderPath)).OrderBy(c => c.Min(x => x.Order)).ThenBy(c => c.Key.Folder))
            {
                var files = folder.Key.Folder.Length == 0 ? manual : Folder(manual.Children, id, folder.Key.FolderPath ?? folder.Key.Folder, "Section", folder.Key.Folder, folder.ToList());
                foreach (var c in folder.OrderBy(x => x.Order).ThenBy(x => x.Title))
                    files.Children.Add(FileRow(c, 0, null));
            }
        }
        return rows;
    }

    private static string? MarkdownTitle(string text) =>
        System.Text.RegularExpressions.Regex.Match(text, @"^#{1,6}[ \t]+(.+?)[ \t]*#*$", System.Text.RegularExpressions.RegexOptions.Multiline) is { Success: true } m
            ? System.Text.RegularExpressions.Regex.Replace(m.Groups[1].Value, @"[*_`\\]", "") : null;

    /// <summary>The name of a change's mark (A new, D deleted, M modified).</summary>
    private static string ChangeKind(char status) => status switch
    {
        'A' => L.T("Changes_New"), 'D' => L.T("Changes_Deleted"), _ => L.T("Changes_Modified"),
    };

    // Keep a range anchor in display order, independently for staged and unstaged files.
    internal sealed class ChangeSelection<T>
    {
        private readonly List<(T File, Button Button)> _rows = [];
        private int _anchor = -1;

        public void ClearHidden()
        {
            foreach (var (_, button) in _rows)
                if (!button.IsEffectivelyVisible) button.Classes.Remove("picked");
            if (_anchor >= 0 && !_rows[_anchor].Button.IsEffectivelyVisible) _anchor = -1;
        }

        internal void Select(int index, KeyModifiers modifiers)
        {
            bool control = modifiers.HasFlag(KeyModifiers.Control);
            bool range = modifiers.HasFlag(KeyModifiers.Shift) && _anchor >= 0;
            for (int i = 0; i < _rows.Count; i++)
            {
                var classes = _rows[i].Button.Classes;
                bool selected = classes.Contains("picked");
                bool inside = range && _rows[i].Button.IsEffectivelyVisible && i >= Math.Min(index, _anchor) && i <= Math.Max(index, _anchor);
                classes.Set("picked", inside || (i == index ? !control || !selected : control && selected));
            }
            if (!range) _anchor = index;
        }

        public void Add(T file, Button button)
        {
            int index = _rows.Count;
            _rows.Add((file, button));
            button.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                var point = e.GetCurrentPoint(button).Properties;
                if (point.IsRightButtonPressed && button.Classes.Contains("picked")) return;
                if (!point.IsLeftButtonPressed && !point.IsRightButtonPressed) return;
                Select(index, e.KeyModifiers);
                if (point.IsLeftButtonPressed && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0)
                {
                    button.Focus();
                    e.Handled = true;
                }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            button.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Space || e.KeyModifiers == KeyModifiers.None) return;
                Select(index, e.KeyModifiers);
                e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }

        public List<T> Targets(T file, Button button) => button.Classes.Contains("picked")
            ? _rows.Where(r => r.Button.IsEffectivelyVisible && r.Button.Classes.Contains("picked")).Select(r => r.File).ToList()
            : [file];
    }

    private Control ChangeRow(Changed c, double indent, bool staged, string? location, ChangeSelection<Changed> selection)
    {
        var row = new DockPanel();
        var icon = Ui.Render(c.TopicPath != null || c.RelativePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? "Topic" : c.RelativePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "Image" : "Data", "small muted");
        icon.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var letter = new TextBlock { Text = c.Status.ToString() };
        letter.Classes.AddRange(["change-letter", "change-" + c.Status]);
        letter.Width = 18;
        letter.Margin = new Thickness(4, 0, 3, 0);
        letter.TextAlignment = TextAlignment.Center;
        letter.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(letter, Dock.Right);
        var texts = new StackPanel();
        var title = new TextBlock { Text = c.Title, TextTrimming = TextTrimming.CharacterEllipsis };
        if (c.Status == 'D') title.TextDecorations = TextDecorations.Strikethrough;
        texts.Children.Add(title);
        if (location != null)
        {
            var where = ProjectSidebar.Note(location);
            where.TextWrapping = TextWrapping.NoWrap;
            where.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(where);
        }
        row.Children.Add(texts);
        var button = new Button { Content = row };
        button.Classes.AddRange(["row", "compact", "changeFile"]);
        Avalonia.Automation.AutomationProperties.SetName(button, L.F(staged ? "Changes_StagedRowName" : "Changes_RowName", c.Status, c.Title));
        ToolTip.SetTip(button, $"{ChangeKind(c.Status)}: {c.RelativePath}");
        button.Click += (_, _) => _ = shell.Try(() => ShowUncommitted(c.RelativePath));

        selection.Add(c, button);
        void Discard() => _ = shell.Try(() => DiscardChanges(selection.Targets(c, button), staged));
        void Toggle() => _ = shell.Try(() => StageFiles(selection.Targets(c, button), !staged));
        var menu = Ui.Menu(Ui.Entry(L.T("Work_ViewChanges"), "Diff", () => _ = shell.Try(() => ShowUncommitted(c.RelativePath))));
        if (c.TopicPath != null && c.Status != 'D' && c.Manual != null)
            menu.Items.Insert(0, Ui.Entry(L.T("Common_Open"), "Topic", () => _ = shell.Try(async () =>
            {
                if (shell.Session.ActiveManual?.Name.Equals(c.Manual, StringComparison.OrdinalIgnoreCase) != true) await shell.Session.OpenManual(c.Manual);
                await shell.Session.OpenTopic(c.TopicPath);
            })));
        var stageAction = Ui.Entry(L.T(staged ? "Work_Unstage" : "Work_Stage"), staged ? "Minus" : "Plus", Toggle);
        menu.Items.Add(stageAction);
        menu.Items.Add(new Separator());
        var discardAction = Ui.Entry(L.T("Changes_Discard"), "Restore", Discard);
        menu.Items.Add(discardAction);
        menu.Opening += (_, _) =>
        {
            int count = selection.Targets(c, button).Count;
            string suffix = count > 1 ? $" ({count})" : "";
            stageAction.Header = L.T(staged ? "Work_Unstage" : "Work_Stage") + suffix;
            discardAction.Header = L.T("Changes_Discard") + suffix;
        };
        button.ContextMenu = menu;

        var line = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(indent, 0, 0, 0) };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        line.Children.Add(letter);
        line.Classes.Add("change-line");
        bar.Classes.Add("change-actions");
        if (!staged) bar.Children.Add(Ui.Button("Restore", L.F("Changes_DiscardItem", c.Title), Discard));
        bar.Children.Add(staged ? Ui.Button("Minus", L.F("Work_UnstageItem", c.Title), Toggle) : Ui.Button("Plus", L.F("Work_StageItem", c.Title), Toggle));
        DockPanel.SetDock(bar, Dock.Right);
        line.Children.Add(bar);
        line.Children.Add(button);
        return line;
    }

    /// <summary>Stages (git add) or unstages (git restore --staged) changes, and reads the state again.</summary>
    private async Task StageFiles(IEnumerable<Changed> changes, bool stage)
    {
        await shell.Session.Flush();
        var git = Git!;
        var paths = PathsOf(changes);
        if (stage) await git.Stage(paths);
        else await git.Unstage(paths);
        await RefreshGit();
    }

    /// <summary>
    /// Discards a change after asking: in the changes not staged, what is not staged (git restore); in the staged ones,
    /// everything since the last commit.
    /// </summary>
    private async Task DiscardChanges(List<Changed> files, bool staged, string? group = null)
    {
        string Describe(Changed c) => !staged && c.Change.Staged ? L.F("Changes_DiscardUnstaged", c.Title) : c.Status switch
        {
            'A' => L.F("Changes_DiscardNew", c.Title),
            'D' => L.F("Changes_DiscardDeleted", c.Title),
            _ => L.F("Changes_DiscardModified", c.Title),
        };
        var what = group == null && files.Count == 1 ? Describe(files[0]) :
            string.Join("\n", files.Select(c => Describe(c) + " (" + c.RelativePath + ")"));
        if (group != null && staged) what = L.T("Changes_DiscardStagedWarning") + "\n\n" + what;
        if (group != null) what = L.F("Changes_DiscardGroup", group, files.Count) + "\n\n" + what;
        var project = shell.Session.ActiveProject;
        if (!await Dialogs.Confirm(shell, L.T("Changes_Discard"), L.F("Changes_DiscardConfirm", what), L.T("Changes_DiscardButton"))) return;
        if (project != shell.Session.ActiveProject) return;
        var git = Git!;
        await shell.Session.Flush();
        if (project != shell.Session.ActiveProject) return;
        var opened = shell.Session.TopicPath;
        shell.Session.InvalidateTopic();
        try
        {
            foreach (var c in files)
            {
                if (staged) await git.Discard(c.Change.Status, c.RelativePath);
                else await git.DiscardUnstaged(c.Change);
            }
        }
        finally { await shell.Session.Reload(opened); }
    }

    private async Task Restore(Textra.Engine.Version v, string file)
    {
        await shell.Session.Flush();
        var before = await Git!.Content(v.Id, file);
        if (!await Dialogs.ChangesView(shell, L.F("Work_RestoreCommitTitle", v.Note),
            [(Path.GetFileName(file), Text.Read(file), before.Replace("\r\n", "\n") + "\n")], L.T("Common_Restore"))) return;
        await ChangeFiles(() => Text.Write(file, before.Replace("\r\n", "\n") + "\n"));
    }

    /// <summary>
    /// Changes files of the manual with the open topic let go, so that the editor does not save it over them again, and
    /// always reloads, also if the operation fails: without the reload, what is written afterwards would not be saved.
    /// </summary>
    internal async Task ChangeFiles(Action change)
    {
        await shell.Session.Flush();
        var opened = shell.Session.TopicPath;
        shell.Session.InvalidateTopic();
        try { change(); }
        finally { await shell.Session.Reload(opened); }
    }

    // ---------------------------------------------------------------- branches

    private List<Control> BranchesSection(GitSnapshot git, List<MergeRequest> mergeRequests, List<MergeRequest> inReview, bool serverPending)
    {
        var rows = new List<Control>();
        rows.Add(ProjectSidebar.Row("Branch", L.T("Studio_Branches"), "", Ui.Menu(), () => _ = shell.Try(BrowseBranches)));
        if (git.AllBranches.Count == 0) rows.Add(ProjectSidebar.Note(L.T("Work_NoBranches")));
        foreach (var b in git.AllBranches.Where(b => !b.Remote).Take(30)) rows.Add(BranchRow(git, b, mergeRequests));
        var remotes = git.AllBranches.Where(b => b.Remote).Take(30).ToList();
        if (remotes.Count > 0)
        {
            var title = ProjectSidebar.Note(L.T("Work_RemoteBranches"));
            title.Margin = new Thickness(0, 4, 0, 0);
            rows.Add(title);
            foreach (var b in remotes) rows.Add(BranchRow(git, b, mergeRequests));
        }
        // the merge requests of others whose branch is not here
        foreach (var mr in inReview.Where(x => !git.AllBranches.Any(b => b.Name == x.Branch)))
        {
            var person = shell.Account.Members.FirstOrDefault(m => m.User == mr.Author || m.Name == mr.Author);
            rows.Add(ProjectSidebar.Row("Review", mr.Title, L.F("Work_MergeRequestBy", person?.Name ?? mr.Author, mr.Number),
                Ui.Menu(Ui.Entry(L.T("Review_Review"), "Review", () => _ = shell.Actions.Execute("work.mergeRequests")), Ui.Entry(L.T("Work_OpenInGitLab"), "External", () => AccountController.OpenWeb(mr.Url))),
                () => _ = shell.Actions.Execute("work.mergeRequests")));
        }
        if (serverPending) rows.Add(Loading(L.T("Work_LoadingMergeRequests")));
        return rows;
    }

    /// <summary>A branch: a click switches to it; its menu merges it into the current one, opens its merge request or deletes it.</summary>
    private Control BranchRow(GitSnapshot git, GitBranch b, List<MergeRequest> mergeRequests)
    {
        var mr = mergeRequests.FirstOrDefault(x => x.Branch == b.Name);
        var detail = new List<string>();
        if (git.Descriptions.GetValueOrDefault(b.Name) is { Length: > 0 } description) detail.Add(description);
        if (b.Current) detail.Add(L.T("Work_CurrentBranchMark"));
        if (b.Remote) detail.Add("origin/" + b.Name);
        if (b.Ahead > 0 || b.Behind > 0) detail.Add(L.F("Work_AheadBehind", b.Ahead, b.Behind));
        if (b.Gone) detail.Add(L.T("Work_BranchGone"));
        if (mr != null) detail.Add(L.F("Work_MergeRequest", mr.Number));
        void Switch() => _ = shell.Try(() => SwitchBranch(b));
        var menu = Ui.Menu();
        if (!b.Current)
        {
            menu.Items.Add(Ui.Entry(L.T("Work_SwitchBranch"), "Branch", Switch));
            if (git.Branch.Length > 0)
                menu.Items.Add(Ui.Entry(L.F("Work_MergeInto", git.Branch), "Merge", () => _ = shell.Try(() => MergeBranch(b.Remote ? "origin/" + b.Name : b.Name, git.Branch))));
        }
        else if (b.Name != git.MainBranch && git.RemoteUrl != null && mr == null)
            menu.Items.Add(Ui.Entry(L.T("Command_CreateMergeRequest"), "Review", () => _ = shell.Actions.Execute("work.createMergeRequest")));
        if (mr != null) menu.Items.Add(Ui.Entry(L.T("Work_OpenInGitLab"), "External", () => AccountController.OpenWeb(mr.Url)));
        var name = b.Remote ? "origin/" + b.Name : b.Name;
        menu.Items.Add(Ui.Entry(L.T("Compare_With"), "Split", () => _ = shell.Try(() => CompareVersions(b.Current ? git.MainBranch : git.Branch, name))));
        menu.Items.Add(Ui.Entry(L.T("Studio_CreateFrom"), "Branch", () => _ = shell.Try(() => NameBranch(b, false))));
        if (git.RemoteUrl != null && b.Name != git.MainBranch && (b.Remote || b.Upstream == "origin/" + b.Name))
            menu.Items.Add(Ui.Entry(L.T("Studio_DeleteRemote"), "Delete", () => _ = shell.Try(() => RemoteBranch(b.Name, true))));
        if (!b.Remote)
        {
            menu.Items.Add(Ui.Entry(L.T("Studio_Rename"), "Branch", () => _ = shell.Try(() => NameBranch(b, true))));
            if (git.RemoteUrl != null && (b.Upstream == null || b.Gone))
                menu.Items.Add(Ui.Entry(L.T("Studio_PublishBranch"), "Cloud", () => _ = shell.Try(() => RemoteBranch(b.Name, false))));
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(Ui.Entry(L.T("Work_DeleteBranch"), "Delete", () => _ = shell.Try(() => DeleteBranch(b.Name)), active: !b.Current));
        }
        var icon = b.Current ? "Check" : b.Remote ? "Cloud" : mr != null ? "Review" : "Branch";
        return ProjectSidebar.Row(icon, b.Name, string.Join(" · ", detail), menu, b.Current ? null : Switch);
    }

    // ---------------------------------------------------------------- history, team and releases

    private List<Control> HistorySection(GitSnapshot git)
    {
        if (git.Recent.Count == 0) return [ProjectSidebar.Note(L.T("Work_NoCommits"))];
        var rows = new List<Control>();
        foreach (var v in git.Recent)
        {
            void Show() => _ = shell.Try(() => ShowProjectVersion(v));
            rows.Add(ProjectSidebar.Row("History", v.Note, $"{v.Author} · {ProjectSidebar.Ago(v.Date)} · {v.Id[..Math.Min(8, v.Id.Length)]}",
                Ui.Menu(Ui.Entry(L.T("Work_ViewCommit"), "Diff", Show),
                    Ui.Entry(L.T("Compare_WithNow"), "View", () => _ = shell.Try(() => Compare(v.Id, null, null, L.F("Compare_CommitWithNow", v.Note)))),
                    Ui.Entry(L.T("Compare_With"), "Split", () => _ = shell.Try(() => CompareVersions(v.Id))),
                    Ui.Entry(L.T("Work_CopyCommitId"), "Copy", () => _ = shell.CopyText(v.Id))), Show));
        }
        return rows;
    }

    private List<Control> TeamSection(bool remote)
    {
        var children = new List<Control>();
        if (shell.Account.Members.Count == 0 && (shell.Account.MembersLoading || (remote && HasServer == null))) children.Add(Loading(L.T("Work_LoadingTeam")));
        else if (shell.Account.Members.Count == 0) children.Add(ProjectSidebar.Note(HasServer != true ? L.T("Work_TeamNeedsGitLab") : L.T("Work_NoMembers")));
        else
        {
            // each person with their name and role in the project; beyond 24 they stay on GitLab's website
            foreach (var m in shell.Account.Members.Take(24))
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
                var c = AccountController.PersonCircle(m, 26);
                c.Margin = new Thickness(0, 0, 8, 0);
                c.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(c);
                if (m.Role.Length > 0)
                {
                    var role = Dialogs.Text(m.Role, "muted small");
                    role.TextWrapping = TextWrapping.NoWrap;
                    role.VerticalAlignment = VerticalAlignment.Center;
                    role.Margin = new Thickness(8, 0, 0, 0);
                    DockPanel.SetDock(role, Dock.Right);
                    row.Children.Add(role);
                }
                var name = new TextBlock { Text = m.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(name);
                ToolTip.SetTip(row, $"{m.Name} (@{m.User})");
                Avalonia.Automation.AutomationProperties.SetName(row, $"{m.Name}, {(m.Role.Length > 0 ? m.Role : L.T("Work_Member"))}");
                children.Add(row);
            }
        }
        if (shell.Account.ProjectWeb != null)
        {
            var web = new Button { Content = Ui.TextIcon("Gitlab", L.T("Work_OpenProjectInGitLab")) };
            web.Classes.Add("action");
            web.Click += (_, _) => AccountController.OpenWeb(shell.Account.ProjectWeb);
            children.Add(web);
        }
        return children;
    }

    /// <summary>What a release is, and the button that publishes one.</summary>
    private List<Control> ReleaseSection() =>
        [ProjectSidebar.Note(L.T("Work_ReleaseNote")), shell.Navigation.CommandButton("Publish", "work.releaseCurrent"), shell.Navigation.CommandButton("Publish", "work.publish"), shell.Navigation.CommandButton("Split", "work.changesSinceEdition", active: shell.Session.ActiveManual != null)];
}
