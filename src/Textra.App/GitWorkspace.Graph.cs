using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// The project's history as a commit graph (lanes with a colour per branch, merges drawn, branch and tag labels, the
/// current branch highlighted), and comparing any two points: versions, branches or editions.
/// </summary>
internal sealed partial class GitWorkspace
{
    // ---------------------------------------------------------------- the graph

    internal sealed record HistoryRow(GraphRow Row, int Lanes, bool OnCurrent, bool Head);
    private int _historyRequest;

    internal void PrepareHistory(ListBox list)
    {
        list.ContainerPrepared += (_, e) =>
        {
            if (e.Container is ListBoxItem item && list.Items[e.Index] is HistoryRow row)
                PrepareGraphItem(item, row.Row, row.Lanes, row.OnCurrent, row.Head);
        };
        list.ContainerClearing += (_, e) =>
        {
            if (e.Container is not ListBoxItem item || !item.Classes.Contains("graph")) return;
            ToolTip.SetTip(item, null);
            item.ContextMenu = null;
            item.Content = null;
        };
    }

    internal async Task FillHistory()
    {
        var list = shell.C<ListBox>("History");
        int request = ++_historyRequest;
        list.ItemsSource = new[] { new ListBoxItem { Content = Loading(L.T("Work_LoadingHistory")), IsEnabled = false } };
        var git = await GitState() is { } && Git is { } g ? g : null;
        var graph = git == null ? null : await git.Graph(150);
        if (request != _historyRequest) return;
        if (git == null || graph == null)
        {
            list.ItemsSource = new[] { new ListBoxItem { Content = ProjectSidebar.Note(L.T("Work_NotVersioned")), IsEnabled = false } };
            return;
        }
        if (graph.Count == 0)
        {
            list.ItemsSource = new[] { new ListBoxItem { Content = ProjectSidebar.Note(L.T("Work_NoCommits")), IsEnabled = false } };
            return;
        }
        var rows = GitGraph.Lay(graph);
        // the current branch: HEAD and its first parents, drawn in ink; the rest muted
        var byId = graph.ToDictionary(c => c.Id);
        var head = graph.FirstOrDefault(c => c.Refs.Any(r => r.Kind == GitRefKind.Head))?.Id ?? Snapshot?.Recent.FirstOrDefault()?.Id;
        var current = new HashSet<string>();
        for (var id = head; id != null && byId.TryGetValue(id, out var c) && current.Add(id);) id = c.Parents.FirstOrDefault();
        var lanes = Math.Min(GraphCell.MaximumLanes, rows.Max(r => r.Width));
        list.ItemsSource = rows.Select(row =>
            new HistoryRow(row, lanes, current.Contains(row.Commit.Id), row.Commit.Id == head)).ToArray();
    }

    private void PrepareGraphItem(ListBoxItem item, GraphRow row, int lanes, bool onCurrent, bool isHead)
    {
        var c = row.Commit;
        var v = c.Version;
        var cell = new GraphCell(row, isHead) { Width = lanes * GraphCell.LaneWidth + 6, VerticalAlignment = VerticalAlignment.Stretch };
        var first = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var r in c.Refs.OrderBy(r => r.Kind)) first.Children.Add(RefChip(r));
        var note = new TextBlock { Text = c.Note, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (isHead) note.FontWeight = FontWeight.SemiBold;
        if (!onCurrent) note.Classes.Add("muted");
        var texts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        if (first.Children.Count > 0) texts.Children.Add(first);
        texts.Children.Add(note);
        texts.Children.Add(ProjectSidebar.Note($"{c.Author} · {ProjectSidebar.Ago(c.Date)}{(c.IsMerge ? " · " + L.T("History_Merge") : "")}"));
        var open = new Button { Content = texts, Background = Brushes.Transparent, Padding = new Thickness(4, 5, 6, 5), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        open.Classes.Add("row");
        Avalonia.Automation.AutomationProperties.SetName(open, c.Note);
        open.Click += (_, _) => _ = shell.Try(() => ShowProjectVersion(v));
        var line = new DockPanel();
        DockPanel.SetDock(cell, Dock.Left);
        line.Children.Add(cell);
        line.Children.Add(open);
        item.Content = line;
        item.Classes.Add("graph");
        ToolTip.SetTip(item, $"{c.Note}\n{c.Author}, {c.Date.LocalDateTime:g}\n{c.Id[..Math.Min(10, c.Id.Length)]}"
            + (c.Refs.Count > 0 ? "\n" + string.Join(", ", c.Refs.Select(r => r.Name)) : ""));
        item.ContextMenu = Ui.Menu(
            Ui.Entry(L.T("Work_ViewChanges"), "Diff", () => _ = shell.Try(() => ShowProjectVersion(v))),
            Ui.Entry(L.T("Compare_WithNow"), "View", () => _ = shell.Try(() => Compare(c.Id, null, null, L.F("Compare_CommitWithNow", c.Note)))),
            Ui.Entry(L.T("Compare_With"), "Split", () => _ = shell.Try(() => CompareVersions(c.Id))),
            new Separator(),
            Ui.Entry(L.T("Work_CopyCommitId"), "Copy", () => _ = shell.CopyText(c.Id)));
    }

    /// <summary>A label on a commit: the current branch filled with the accent, other branches outlined, tags with their icon.</summary>
    private static Control RefChip(GitRef r)
    {
        var text = new TextBlock { Text = r.Name, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 160 };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        if (r.Kind == GitRefKind.Tag) content.Children.Add(Ui.Render("Publish", "mini"));
        else if (r.Kind == GitRefKind.Remote) content.Children.Add(Ui.Render("Cloud", "mini"));
        content.Children.Add(text);
        var chip = new Border { Child = content, Margin = new Thickness(0, 0, 4, 1) };
        chip.Classes.Add("ref");
        if (r.Kind == GitRefKind.Head)
        {
            chip.Bind(Border.BackgroundProperty, chip.GetResourceObservable("Accent"));
            chip.Bind(Border.BorderBrushProperty, chip.GetResourceObservable("Accent"));
            text.Bind(TextBlock.ForegroundProperty, chip.GetResourceObservable("OnAccent"));
            text.FontWeight = FontWeight.SemiBold;
            foreach (var icon in content.Children.OfType<PathIcon>()) icon.Bind(PathIcon.ForegroundProperty, chip.GetResourceObservable("OnAccent"));
        }
        else chip.Bind(Border.BorderBrushProperty, chip.GetResourceObservable(r.Kind == GitRefKind.Tag ? "Muted" : "Line"));
        Avalonia.Automation.AutomationProperties.SetName(chip, r.Name);
        return chip;
    }

    /// <summary>The lanes of a graph row: the lines that cross it, in their branch's colour, and the commit's dot.</summary>
    private sealed class GraphCell(GraphRow row, bool head) : Control
    {
        public const int LaneWidth = 14;
        public const int MaximumLanes = 8;

        /// <summary>Colours that read on light and dark backgrounds; the first is red.</summary>
        private static readonly IBrush[] Colors = [.. new[] { "#df0024", "#2f81f7", "#1a9f47", "#c98a00", "#8250df", "#0598bc", "#e16f24", "#bf3989" }
            .Select(c => (IBrush)new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(c)))];

        private static double X(int lane) => Math.Min(lane, MaximumLanes - 1) * LaneWidth + LaneWidth / 2.0 + 3;

        public override void Render(DrawingContext context)
        {
            var h = Bounds.Height;
            var mid = h / 2;
            foreach (var l in row.Lines)
            {
                var pen = new Pen(Colors[l.Color % Colors.Length], 2);
                var (y0, y1) = l.Top ? (0.0, mid) : (mid, h);
                var (x0, x1) = (X(l.From), X(l.To));
                if (x0 == x1) context.DrawLine(pen, new Point(x0, y0), new Point(x1, y1));
                else
                {
                    // a curve from one lane to the other, as in GitLens
                    var g = new StreamGeometry();
                    using (var s = g.Open())
                    {
                        s.BeginFigure(new Point(x0, y0), false);
                        s.CubicBezierTo(new Point(x0, (y0 + y1) / 2), new Point(x1, (y0 + y1) / 2), new Point(x1, y1));
                        s.EndFigure(false);
                    }
                    context.DrawGeometry(null, pen, g);
                }
            }
            var color = Colors[row.Color % Colors.Length];
            var center = new Point(X(row.Lane), mid);
            var background = this.TryFindResource("Panel", ActualThemeVariant, out var b) && b is IBrush brush ? brush : Brushes.White;
            if (head)
            {
                context.DrawEllipse(background, new Pen(color, 2.5), center, 6, 6);
                context.DrawEllipse(color, null, center, 3, 3);
            }
            // a merge is a hollow dot, a commit a filled one
            else if (row.Commit.IsMerge) context.DrawEllipse(background, new Pen(color, 2), center, 4, 4);
            else context.DrawEllipse(color, new Pen(background, 1.5), center, 4.5, 4.5);
        }
    }

    // ---------------------------------------------------------------- comparing two points

    /// <summary>
    /// Asks for two points to compare (a version, a branch, an edition or the working copy) and shows what changed. By
    /// default this branch against main, or the last edition against now. <paramref name="from"/> and
    /// <paramref name="to"/> preselect them (null <paramref name="to"/>: now).
    /// </summary>
    internal async Task CompareVersions(string? from = null, string? to = null)
    {
        await shell.Session.Flush();
        var git = Git!;
        var state = await GitState() ?? throw new InvalidOperationException(L.T("Work_NotVersioned"));
        var now = L.T("Compare_Now");
        var options = new List<(string Label, string? Ref)> { (now, null) };
        foreach (var b in state.AllBranches)
            options.Add(b.Remote ? (L.F("Compare_RemoteBranch", "origin/" + b.Name), "origin/" + b.Name) : (L.F("Compare_Branch", b.Name), b.Name));
        var tags = await git.Tags();
        foreach (var (tag, date) in tags.Take(40)) options.Add((L.F("Compare_Tag", tag, date.LocalDateTime.ToString("d", System.Globalization.CultureInfo.CurrentCulture)), tag));
        foreach (var v in (await git.History(null, 40)))
            options.Add((L.F("Compare_Commit", v.Id[..8], v.Note), v.Id));
        string Label(string? r)
        {
            if (r == null) return now;
            var found = options.FirstOrDefault(o => o.Ref == r || o.Ref != null && r.Length >= 7 && o.Ref.StartsWith(r, StringComparison.Ordinal));
            if (found.Label != null) return found.Label;
            options.Add((r, r));
            return r;
        }
        if (from == null)
        {
            if (state.OnWorkItem && state.Branch.Length > 0) (from, to) = (state.MainBranch, state.Branch);
            else if (tags.Count > 0) (from, to) = (tags[0].Name, null);
            else (from, to) = (state.Recent.ElementAtOrDefault(1)?.Id ?? state.Recent.FirstOrDefault()?.Id ?? "HEAD", null);
        }
        var fromLabel = Label(from);
        var toLabel = Label(to);
        var labels = options.Select(o => o.Label).ToList();
        var d = await Dialogs.Ask(shell, L.T("Compare_Title"), L.T("Compare_Button"),
            new Field(L.T("Compare_From"), fromLabel, Options: labels), new Field(L.T("Compare_To"), toLabel, Options: labels));
        if (d == null) return;
        var a = options.First(o => o.Label == d[0]).Ref;
        var b2 = options.First(o => o.Label == d[1]).Ref;
        if (a == null && b2 == null) return;
        // now is always the newer side
        if (a == null) (a, b2) = (b2, null);
        await Compare(a!, b2, null, L.F("Compare_Heading", d[0], d[1]));
    }

    private static bool IsBranch(GitSnapshot state, string r) =>
        state.AllBranches.Any(b => (b.Remote ? "origin/" + b.Name : b.Name) == r) || r.StartsWith("origin/", StringComparison.Ordinal);

    /// <summary>
    /// What changed between two points, in the changes window: the topics by manual and folder with their titles, each
    /// rendered with its changes. Two branches are compared from where they parted, as a merge request does.
    /// <paramref name="path"/> (from the repository root) limits it to a folder, such as a manual's.
    /// </summary>
    private async Task Compare(string from, string? to, string? path, string heading)
    {
        await shell.Session.Flush();
        var git = Git!;
        var state = await GitState();
        var root = Path.GetFullPath(await git.Root());
        var start = from;
        var detail = new List<string>();
        if (to != null && state != null && IsBranch(state, from) && IsBranch(state, to) && await git.MergeBase(from, to) is { } fork && fork.Length > 0)
        {
            start = fork;
            detail.Add(L.T("Compare_SinceFork"));
        }
        var changes = await git.ChangesBetween(start, to, path);
        var after = to == null ? [] : await git.Contents(to, changes.Where(c => c.Status != 'D').Select(c => c.Path).ToList());
        var before = await git.Contents(start, changes.Where(c => c.Status != 'A' || c.From != null).Select(c => c.From ?? c.Path).ToList());
        string After(GitChange c)
        {
            if (c.Status == 'D') return "";
            if (to != null) return after.GetValueOrDefault(c.Path) ?? "";
            var full = Path.Combine(root, c.Path);
            return File.Exists(full) ? Text.Read(full) : "";
        }
        var describe = Describer(root);
        var files = changes.Select(c => describe(c.Status, c.Path, c.Status == 'D' ? before.GetValueOrDefault(c.Path) ?? "" : After(c)) with { From = c.From }).ToList();
        detail.Insert(0, files.Count == 0 ? L.T("Compare_NoChanges") : files.Count == 1 ? L.T("ChangesWindow_OneFile") : L.F("ChangesWindow_Files", files.Count));
        await new ChangesWindow(L.T("Compare_WindowTitle"), heading, string.Join(" · ", detail), files, f =>
        {
            var c = changes.First(x => x.Path == f.Path);
            return Task.FromResult((before.GetValueOrDefault(c.From ?? c.Path) ?? "", After(c)));
        }, root) { BeforeRevision = start, AfterRevision = to }.ShowDialog(TopWindow());
    }

    /// <summary>What changed in the open manual since one of its editions (by default the last one) until now.</summary>
    internal async Task ChangesSinceEdition()
    {
        if (shell.Session.ActiveManual == null || Git is not { } git) return;
        await shell.Session.Flush();
        var editions = await git.Tags($"refs/tags/{shell.Session.ActiveManual.Name}/v*");
        if (editions.Count == 0) throw new InvalidOperationException(L.F("Compare_NoEditions", shell.Session.ActiveManual.Config.HelpTitle));
        var labels = editions.Select(e => L.F("Compare_Edition", e.Name, e.Date.LocalDateTime.ToString("d", System.Globalization.CultureInfo.CurrentCulture))).ToList();
        var d = await Dialogs.Ask(shell, L.T("Compare_SinceEditionTitle"), L.T("Compare_Button"), new Field(L.T("Compare_EditionField"), labels[0], Options: labels));
        if (d == null) return;
        var tag = editions[labels.IndexOf(d[0])].Name;
        var root = Path.GetFullPath(await git.Root());
        var folder = Path.GetRelativePath(root, Path.GetFullPath(shell.Session.ActiveManual.Folder)).Replace('\\', '/');
        await Compare(tag, null, folder, L.F("Compare_SinceEdition", shell.Session.ActiveManual.Config.HelpTitle, tag));
    }
}
