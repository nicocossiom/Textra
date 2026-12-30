using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Textra.Engine;

namespace Textra.App;

/// <summary>Activity bar: search in the topics, review, history and badges.</summary>
internal sealed partial class ProjectSidebar
{
    internal static readonly (string Button, string Panel)[] Panels =
    [
        ("ActTopics", "topics"),
        ("ActSearch", "search"),
        ("ActWork", "work"),
        ("ActReview", "review"),
        ("ActHistory", "history"),
        ("ActImages", "images"),
        ("ActShared", "shared"),
    ];

    /// <summary>Topics changed since the last version and their kind: M modified, A new, D deleted.</summary>
    internal IReadOnlyDictionary<string, char> Changes => _changed;
    private Dictionary<string, char> _changed = [];
    private DispatcherTimer? _searchDelay;

    private void PrepareActivity()
    {
        shell.C<TextBox>("FilterTopics").TextChanged += (_, _) =>
        {
            if (shell.Session.ActiveManual != null)
                FillTree();
        };
        _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchDelay.Tick += (_, _) =>
        {
            _searchDelay.Stop();
            FillSearch();
        };
        shell.C<TextBox>("SearchText").TextChanged += (_, _) =>
        {
            _searchDelay.Stop();
            _searchDelay.Start();
        };
        var results = shell.C<ListBox>("SearchResults");
        results.SelectionChanged += async (_, _) =>
        {
            if (results.SelectedItem is ListBoxItem { Tag: (string path, int line) })
                await shell.Try(() => GoTo(path, line));
        };
        var history = shell.C<ListBox>("History");
        shell.Repository.PrepareHistory(history);
        history.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && e.KeyModifiers == Avalonia.Input.KeyModifiers.None &&
                history.SelectedItem is GitWorkspace.HistoryRow { Row.Commit.Version: var version })
                await shell.Try(() => shell.Repository.ShowProjectVersion(version));
        };
        history.DoubleTapped += async (_, _) =>
        {
            if (history.SelectedItem is GitWorkspace.HistoryRow { Row.Commit.Version: var v })
                await shell.Try(() => shell.Repository.ShowProjectVersion(v));
        };
        var list = shell.C<Avalonia.Controls.Primitives.ToggleButton>("ListView");
        var grid = shell.C<Avalonia.Controls.Primitives.ToggleButton>("GridView");
        list.IsCheckedChanged += (_, _) => grid.IsChecked = list.IsChecked != true;
        grid.IsCheckedChanged += (_, _) =>
        {
            list.IsChecked = grid.IsChecked != true;
            FillImages();
        };
        shell.C<Avalonia.Controls.Primitives.ToggleButton>("Unused").IsCheckedChanged += (_, _) =>
            FillImages();
        _imagesSizeDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _imagesSizeDelay.Tick += (_, _) =>
        {
            _imagesSizeDelay.Stop();
            if (InGrid) FillImages();
        };
        shell.C<Slider>("ThumbnailSize").ValueChanged += (_, _) =>
        {
            if (!InGrid) return;
            _imagesSizeDelay.Stop();
            _imagesSizeDelay.Start();
        };
    }

    internal void Dispose()
    {
        _searchDelay?.Stop();
        _imagesFilterDelay?.Stop();
        _imagesSizeDelay?.Stop();
        _assistantsTimer?.Stop();
        _imagesCts?.Cancel();
        _imagesCts?.Dispose();
        _imagesCts = null;
    }

    private bool InGrid =>
        shell.C<Avalonia.Controls.Primitives.ToggleButton>("GridView").IsChecked == true;

    private async Task GoTo(string path, int line)
    {
        await shell.Session.OpenTopic(path);
        await shell.ActiveEditor.GoToLine(line);
    }

    /// <summary>Number over an activity bar icon; hidden when it is zero.</summary>
    /// <param name="error">In red: only when there are errors.</param>
    internal void Badge(string name, int n, bool error = false)
    {
        shell.C<Border>(name).IsVisible = n > 0;
        shell.C<Border>(name).Classes.Set("error", error);
        shell.C<TextBlock>(name + "Text").Text = n > 99 ? "99+" : n.ToString();
    }

    /// <summary>The topics changed since the last version, to mark them in the tree and in the tabs.</summary>
    internal void MarkChanged(List<(char Status, string RelativePath)> changes)
    {
        if (shell.Session.ActiveManual == null)
            return;
        var prefix = Path.GetRelativePath(shell.Session.ActiveProject!.Root, shell.Session.ActiveManual.Docs).Replace('\\', '/') + "/";
        var changed = new Dictionary<string, char>();
        foreach (var (status, r) in changes)
        {
            var path = r.Trim('"').Replace('\\', '/');
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                changed[path[prefix.Length..]] = status;
        }
        if (
            changed.Count == _changed.Count
            && changed.All(n => _changed.TryGetValue(n.Key, out var e) && e == n.Value)
        )
            return;
        _changed = changed;
        FillTree();
        shell.TabGroups.RenderTabs();
    }

    // ---------------------------------------------------------------- search

    private void FillSearch()
    {
        var list = shell.C<ListBox>("SearchResults");
        list.Items.Clear();
        var text = shell.C<TextBox>("SearchText").Text?.Trim() ?? "";
        var summary = shell.C<TextBlock>("SearchSummary");
        if (shell.Session.ActiveManual == null || text.Length < 2)
        {
            summary.Text = "";
            return;
        }
        int total = 0,
            topics = 0;
        var accentSoft = (IBrush?)Application.Current!.FindResource("AccentSoft");
        foreach (var t in shell.Session.ActiveManual.Topics)
        {
            if (total >= 500) break;
            // Fast in-memory check over the loaded SourceText avoids reading every topic file from disk.
            if (!t.SourceText.Body.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                && !t.SourceText.Header.Contains(text, StringComparison.CurrentCultureIgnoreCase))
                continue;
            var fullText = t.SourceText.ToString();
            var first = true;
            var lineNumber = 0;
            var pos = 0;
            while (pos <= fullText.Length && total < 500)
            {
                var nl = fullText.IndexOf('\n', pos);
                var lineEnd = nl < 0 ? fullText.Length : nl;
                var lineLen = lineEnd - pos;
                var matchPos = lineLen > 0
                    ? fullText.AsSpan(pos, lineLen).IndexOf(text.AsSpan(), StringComparison.CurrentCultureIgnoreCase)
                    : -1;
                if (matchPos >= 0)
                {
                    if (first)
                    {
                        topics++;
                        first = false;
                        var header = new ListBoxItem
                        {
                            Content = Ui.TextIcon("Topic", t.Title, "small"),
                            IsEnabled = false,
                        };
                        header.Classes.Add("search-header");
                        list.Items.Add(header);
                    }
                    total++;
                    var line = fullText.Substring(pos, lineLen);
                    var from = Math.Max(0, matchPos - 30);
                    var chunk = new TextBlock
                    {
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(22, 0, 0, 0),
                    };
                    chunk.Inlines!.Add(new Run((from > 0 ? "…" : "") + line[from..matchPos].TrimStart()));
                    chunk.Inlines.Add(
                        new Run(line.Substring(matchPos, text.Length))
                        {
                            FontWeight = FontWeight.SemiBold,
                            Background = accentSoft,
                        }
                    );
                    chunk.Inlines.Add(new Run(line[(matchPos + text.Length)..]));
                    var item = new ListBoxItem { Content = chunk, Tag = (t.RelativePath, lineNumber) };
                    ToolTip.SetTip(item, L.F("Common_AtLine", t.Title, lineNumber + 1));
                    list.Items.Add(item);
                }
                if (nl < 0) break;
                pos = nl + 1;
                lineNumber++;
            }
        }
        if (total == 0)
        {
            summary.Text = L.T("Search_NoResults");
            return;
        }
        var found =
            total == 1 ? L.T("Search_Results_One")
            : topics == 1 ? L.F("Search_Results_OneTopic", total)
            : L.F("Search_Results_Other", total, topics);
        summary.Text = total >= 500 ? L.F("Search_Truncated", found) : found;
    }

    // ---------------------------------------------------------------- review

    /// <summary>Draws the review panel from the merge requests last read (<see cref="RefreshServer"/>).</summary>
    private string? _reviewDrawn;

    internal void RenderReview()
    {
        if (shell.CurrentPanel != "review") return;
        var signature = string.Join('\u001f', new object?[] { shell.Session.ActiveProject?.Root, shell.Repository.HasReadStatus, shell.Repository.Snapshot?.RemoteUrl, shell.Repository.HasServer, shell.Repository.ServerErrorMessage, shell.Account.SignedInProfile?.User, shell.Repository.MergeRequests == null }
            .Concat((shell.Repository.MergeRequests ?? []).Select(m => (object?)$"{m.Number}|{m.Title}|{m.Branch}|{m.Author}"))
            .Concat(shell.Account.Members.Select(m => (object?)m.User)));
        if (signature == _reviewDrawn) return;
        _reviewDrawn = signature;
        var children = new List<Control>();
        if (shell.Session.ActiveProject == null || (shell.Repository.HasReadStatus && shell.Repository.Snapshot?.RemoteUrl == null) || shell.Repository.HasServer == false)
            children.Add(Note(shell.Account.SignedInProfile == null ? L.T("Review_NoSession") : L.T("Review_NoServer")));
        else
        {
            var pending = shell.Repository.MergeRequests;
            if (shell.Repository.ServerErrorMessage != null)
            {
                var error = Note(L.F("Work_ServerError", shell.Repository.ServerErrorMessage));
                error.Classes.Add("error");
                children.Add(error);
            }
            if (pending == null)
            {
                children.Add(PanelTitle(L.T("Review_Title")));
                if (shell.Repository.ServerErrorMessage == null) children.Add(GitWorkspace.Loading(L.T("Work_LoadingMergeRequests")));
            }
            else
            {
                children.Add(PanelTitle(pending.Count == 0 ? L.T("Review_NoPending") : L.F("Review_Pending", pending.Count)));
                foreach (var mr in pending)
                {
                    var person = shell.Account.Members.FirstOrDefault(m => m.User == mr.Author || m.Name == mr.Author);
                    var row = new DockPanel();
                    var circle = AccountController.PersonCircle(person ?? new Profile(mr.Author, mr.Author, "", ""), 22);
                    circle.Margin = new Thickness(0, 0, 8, 0);
                    circle.VerticalAlignment = VerticalAlignment.Top;
                    DockPanel.SetDock(circle, Dock.Left);
                    row.Children.Add(circle);
                    var texts = new StackPanel();
                    texts.Children.Add(new TextBlock { Text = mr.Title, TextTrimming = TextTrimming.CharacterEllipsis });
                    texts.Children.Add(Note($"!{mr.Number} · {person?.Name ?? mr.Author} · {mr.Branch.Replace("proposal/", "")}"));
                    row.Children.Add(texts);
                    var border = new Border { Child = row, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
                    border.Classes.Add("row");
                    ToolTip.SetTip(border, mr.Title);
                    border.ContextMenu = Ui.Menu(
                        Ui.Entry(L.T("Review_Review"), "Review", () => _ = shell.Actions.Execute("work.mergeRequests")),
                        Ui.Entry(L.T("Work_OpenInGitLab"), "External", () => AccountController.OpenWeb(mr.Url)));
                    border.PointerReleased += (_, e) =>
                    {
                        if (e.InitialPressMouseButton == Avalonia.Input.MouseButton.Left) _ = shell.Actions.Execute("work.mergeRequests");
                    };
                    children.Add(border);
                }
                children.Add(CommandButton("Pending", "work.mergeRequests", primary: pending.Count > 0));
            }
        }
        var panel = shell.C<StackPanel>("ReviewList");
        panel.Children.Clear();
        panel.Children.AddRange(children);
    }
}
