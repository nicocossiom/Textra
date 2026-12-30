using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Textra.Engine;
using Textra.App.Theme;

namespace Textra.App;

internal static class Style
{
    /// <summary>Title, size and look shared by the app's windows.</summary>
    public static void Setup(Window v, string title, double width, double height)
    {
        v.Bind(Window.IconProperty, v.GetResourceObservable("TextraWindowIcon"));
        v.Title = title;
        v.Width = width;
        v.Height = height;
        v.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        v.FontFamily = new FontFamily("fonts:Inter#Inter");
        v.FontSize = 13;
        v.Bind(Window.BackgroundProperty, v.GetResourceObservable("Panel"));
        v.ExtendClientAreaToDecorationsHint = true;
        v.WindowDecorations = WindowDecorations.BorderOnly;
    }

    /// <summary>The same title bar as the main window: the title on the left and the Windows 11 close button.</summary>
    public static Control WithBar(Window v, Control content)
    {
        v.ExtendClientAreaToDecorationsHint = true;
        v.WindowDecorations = WindowDecorations.BorderOnly;
        var title = new TextBlock { Text = v.Title, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0), FontWeight = FontWeight.SemiBold };
        var close = new Button { Content = new TextBlock { Text = "", Classes = { "caption" } } };
        close.Classes.AddRange(["caption", "close"]);
        close.Height = 36;
        close.Click += (_, _) => v.Close();
        Avalonia.Automation.AutomationProperties.SetName(close, L.T("Common_Close"));
        var bar = new DockPanel { Height = 36 };
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        bar.Children.Add(title);
        var background = new Border { Child = bar };
        background.Classes.Add("zone");
        background.BorderThickness = new Thickness(0, 0, 0, 1);
        WindowDecorationProperties.SetElementRole(background, WindowDecorationsElementRole.TitleBar);
        WindowDecorationProperties.SetElementRole(close, WindowDecorationsElementRole.CloseButton);
        var root = new DockPanel();
        DockPanel.SetDock(background, Dock.Top);
        root.Children.Add(background);
        root.Children.Add(content);
        return root;
    }
}

/// <summary>Pending reviews: files, comments anchored to a file and line, replies and approval.</summary>
public sealed class ReviewsWindow : Window
{
    private readonly IServer _server;
    private readonly Project _project;
    private readonly Git _git;
    private readonly ListBox _mergeRequests = new() { Name = "MergeRequestList" };
    private readonly StackPanel _detail = new() { Spacing = 10, Margin = new Thickness(16) };
    private List<MergeRequest> _list = [];

    public ReviewsWindow(IServer server, Project project, Git git)
    {
        (_server, _project, _git) = (server, project, git);
        Style.Setup(this, L.T("Reviews_Title"), 960, 640);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("280,*") };
        grid.Children.Add(_mergeRequests);
        var scrollable = new ScrollViewer { Content = _detail };
        Grid.SetColumn(scrollable, 1);
        grid.Children.Add(scrollable);
        Content = Style.WithBar(this, grid);
        _mergeRequests.SelectionChanged += async (_, _) => await Try(Display);
        Opened += async (_, _) => await Try(Load);
    }

    private async Task Try(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) { await Dialogs.Warn(this, L.T("Common_CouldNotComplete"), e.Message); }
    }

    private async Task Load()
    {
        _detail.Children.Clear();
        _detail.Children.Add(Dialogs.Text(L.T("Reviews_Loading"), "muted"));
        _list = await _server.Pending();
        _mergeRequests.ItemsSource = _list.Select(s => $"!{s.Number}  {s.Title}\n{s.Author}").ToList();
        _detail.Children.Clear();
        _detail.Children.Add(Dialogs.Text(L.T(_list.Count == 0 ? "Reviews_None" : "Reviews_Select"), "muted"));
    }

    private MergeRequest? Selected => _mergeRequests.SelectedIndex >= 0 && _mergeRequests.SelectedIndex < _list.Count ? _list[_mergeRequests.SelectedIndex] : null;

    private async Task Display()
    {
        if (Selected is not { } s) return;
        var threads = await _server.Threads(s.Number);
        var files = await _server.Files(s.Number);
        var approvals = await _server.Approvals(s.Number);
        if (Selected != s) return;
        _detail.Children.Clear();
        _detail.Children.Add(Dialogs.Text(s.Title, "title"));
        _detail.Children.Add(Dialogs.Text($"{s.Author} · {s.Branch}", "muted small"));
        var state = Dialogs.Text(approvals.Count == 0 ? L.T("Reviews_NotApproved") : L.F("Reviews_ApprovedBy", string.Join(", ", approvals)), approvals.Count == 0 ? "muted small" : "small");
        state.Name = "ApprovalStatus";
        _detail.Children.Add(state);

        Button Action(string text, Func<Task> action, bool primary = false)
        {
            var b = Dialogs.Button(text, primary: primary);
            b.Click += async (_, _) => await Try(action);
            return b;
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(Action(L.T("Reviews_CommentAction"), () => Comment(s, files), true));
        actions.Children.Add(Action(L.T("Reviews_Approve"), async () =>
        {
            await _server.Approve(s.Number);
            await Dialogs.Warn(this, L.T("Reviews_Approved"), L.F("Reviews_ApprovedMessage", s.Number));
            await Display();
        }));
        actions.Children.Add(Action(L.T("Reviews_Merge"), async () =>
        {
            if (!await Dialogs.Confirm(this, L.T("Reviews_Merge"), L.T("Reviews_MergeMessage"), L.T("Reviews_Merge"))) return;
            await _server.Merge(s.Number);
            await Load();
        }));
        actions.Children.Add(Action(L.T("Reviews_OpenInBrowser"), () =>
        {
            if (s.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo(s.Url) { UseShellExecute = true });
            return Task.CompletedTask;
        }));
        _detail.Children.Add(actions);

        _detail.Children.Add(Dialogs.Text(L.T("Reviews_ChangedFiles"), "heading"));
        foreach (var f in files)
        {
            var row = new DockPanel();
            if (f.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                var show = Action(L.T("Reviews_ViewChanges"), () => ShowChanges(s, f));
                show.Classes.Add("mini");
                Avalonia.Automation.AutomationProperties.SetName(show, L.F("Reviews_ViewChangesOf", Path.GetFileName(f)));
                DockPanel.SetDock(show, Dock.Right);
                row.Children.Add(show);
            }
            row.Children.Add(new TextBlock { Text = f, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            _detail.Children.Add(row);
        }

        _detail.Children.Add(Dialogs.Text(L.T("Reviews_Comments"), "heading"));
        if (threads.Count == 0) _detail.Children.Add(Dialogs.Text(L.T("Reviews_NoComments"), "muted"));
        foreach (var h in threads)
        {
            var box = new StackPanel { Spacing = 6 };
            if (h.FilePath != null) box.Children.Add(Dialogs.Text($"{h.FilePath}{(h.Line != null ? ":" + h.Line : "")}", "muted small"));
            foreach (var n in h.Notes)
            {
                box.Children.Add(Dialogs.Text($"{n.Author} · {n.Date.LocalDateTime:g}", "label"));
                box.Children.Add(Dialogs.Text(n.Text));
            }
            var respond = Action(L.T("Reviews_ReplyAction"), async () =>
            {
                var r = await Dialogs.Ask(this, L.T("Reviews_Reply"), L.T("Common_Send"), new Field(L.T("Reviews_ReplyField"), "", 4));
                if (r == null || r[0].Trim().Length == 0) return;
                await _server.Respond(s.Number, h.Id, r[0]);
                await Display();
            });
            respond.HorizontalAlignment = HorizontalAlignment.Left;
            box.Children.Add(respond);
            var border = new Border { Child = box };
            border.Classes.Add("inset");
            _detail.Children.Add(border);
        }
    }

    /// <summary>A topic's changes as they will look in the help.</summary>
    private async Task ShowChanges(MergeRequest s, string file)
    {
        var (before, after) = await _git.BranchChanges(s.Branch, s.Target, file);
        var root = await _git.Root();
        var folder = Path.GetDirectoryName(Path.Combine(root, file))!;
        var title = SourceText.Analyze(after.Length > 0 ? after : before).Body.Split('\n').FirstOrDefault(l => l.StartsWith("# "))?[2..] ?? Path.GetFileName(file);
        var dark = Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        var html = await Task.Run(() => Diff.Page(title, before, after, folder, dark, studio: true));
        await new ComparisonWindow(L.F("Reviews_ChangesTitle", title),
            new Comparison(file, before, after, html)).ShowDialog(this);
    }

    private async Task Comment(MergeRequest s, List<string> files)
    {
        var general = L.T("Reviews_GeneralComment");
        var e = await Dialogs.Ask(this, L.T("Reviews_Comment"), L.T("Common_Next"), new Field(L.T("Reviews_FileField"), general, 1, files.Prepend(general).ToList()));
        if (e == null) return;
        string? file = e[0] == general ? null : e[0];
        int? line = null;
        if (file != null && file.EndsWith(".md"))
        {
            // the lines are taken from the version under review
            var root = await _git.Root();
            await _git.Fetch(s.Branch);
            var lines = (await Git.Execute(root, "show", $"origin/{s.Branch}:{file}")).Split('\n');
            var options = lines.Select((l, i) => (Number: i + 1, Text: l.TrimEnd())).Where(l => l.Text.Length > 0).ToList();
            var i = await Dialogs.Choose(this, L.T("Reviews_ParagraphTitle"), L.T("Common_Choose"),
                options.Select(o => new Option(o.Text.Length > 90 ? o.Text[..90] + "…" : o.Text, L.F("Reviews_Line", o.Number))).ToList());
            if (i < 0) return;
            line = options[i].Number;
        }
        var t = await Dialogs.Ask(this, L.T("Reviews_Comment"), L.T("Common_Send"), new Field(L.T("Reviews_CommentField"), "", 5));
        if (t == null || t[0].Trim().Length == 0) return;
        await _server.Comment(s.Number, t[0], file, line);
        await Display();
    }
}

/// <summary>Publishing wizard: changes, version, checks and delivery.</summary>
public sealed class PublishWindow : Window
{
    public PublishWindow(Project project, string manual, IServer? server, bool prepareOnly = false)
    {
        Style.Setup(this, L.T(prepareOnly ? "Prepare_Title" : "Publish_Title"), 640, 640);
        var publishing = new Publishing(project, manual, server);
        var document = Manual.ReadConfig(project, manual).Document;
        var version = new TextBox { Text = Publishing.NextVersion(document.Version) };
        var date = new TextBox { Text = ManualWords.For(Manual.ReadConfig(project, manual).Language).FormatDate(DateTime.Today) };
        var changes = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 160 };
        var checks = new StackPanel { Spacing = 4 };
        var progress = Dialogs.Text("", "muted");
        var publish = Dialogs.Button(L.T(prepareOnly ? "Prepare_Save" : "Publish_Publish"), primary: true);
        publish.IsEnabled = false;
        Avalonia.Automation.AutomationProperties.SetName(version, L.T("Publish_NewVersion"));
        Avalonia.Automation.AutomationProperties.SetName(date, L.T("Publish_Date"));
        Avalonia.Automation.AutomationProperties.SetName(changes, L.T("Publish_Changes"));
        progress.Name = "PublishProgress";

        var content = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        content.Children.Add(Dialogs.Text(L.F("Publish_Header", document.Title, document.Subtitle, document.Version), "heading"));
        content.Children.Add(Dialogs.Text(L.T(prepareOnly ? "Prepare_Explanation" : "Publish_Explanation"), "muted small"));
        content.Children.Add(Dialogs.Text(L.T("Publish_NewVersion"), "muted small"));
        content.Children.Add(version);
        content.Children.Add(Dialogs.Text(L.T("Publish_Date"), "muted small"));
        content.Children.Add(date);
        content.Children.Add(Dialogs.Text(L.T("Publish_ChangesLabel"), "muted small"));
        content.Children.Add(changes);
        content.Children.Add(Dialogs.Text(L.T("Publish_Checks"), "heading"));
        content.Children.Add(checks);
        content.Children.Add(progress);
        if (!prepareOnly && server == null) content.Children.Add(Dialogs.Text(L.T("Publish_Offline"), "muted small"));
        var footer = Dialogs.Footer(Dialogs.Button(L.T("Common_Close"), Close), publish);
        footer.Margin = new Thickness(20, 0, 20, 16);
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = content });
        Content = Style.WithBar(this, root);

        Opened += async (_, _) =>
        {
            try
            {
                var problems = prepareOnly ? project.Load(manual).Check() : await publishing.Check();
                var errors = problems.Count(p => p.Severity == Severity.Error);
                foreach (var p in problems.Take(30))
                    checks.Children.Add(Dialogs.Text(L.F(p.Severity == Severity.Error ? "Publish_CheckError" : p.Severity == Severity.Warning ? "Publish_CheckWarning" : "Publish_CheckNote", p.Message),
                        p.Severity == Severity.Error ? "error small" : "muted small"));
                if (problems.Count == 0) checks.Children.Add(Dialogs.Text(L.T("Publish_NoProblems"), "muted"));
                publish.IsEnabled = errors == 0;
                if (!prepareOnly) changes.Text = await publishing.ProposeChanges();
            }
            catch (Exception e) { progress.Text = e.Message; }
        };
        publish.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(changes.Text)) { progress.Text = L.T("Publish_ChangesMissing"); return; }
            if (!prepareOnly && !await Dialogs.Confirm(this, L.T("Publish_Title"), L.F("Publish_Confirm", version.Text), L.T("Publish_Publish"))) return;
            publish.IsEnabled = false;
            try
            {
                var edition = new EditionData(version.Text?.Trim() ?? "", date.Text?.Trim() ?? "", changes.Text!.Replace("\r\n", "\n"));
                if (prepareOnly)
                {
                    publishing.Prepare(edition);
                    Close();
                    return;
                }
                var (files, url) = await publishing.Publish(edition, t => progress.Text = t);
                progress.Text = L.F("Publish_Done", string.Join('\n', files.Select(f => f.FilePath).Append(url).Where(l => l.Length > 0)));
            }
            catch (Exception e)
            {
                progress.Text = e.Message;
                if (!prepareOnly) publish.Content = L.T("Release_Retry");
                publish.IsEnabled = true;
            }
        };
    }
}

/// <summary>Product identity and version information.</summary>
public static class About
{
    public static Task Display(Window owner)
    {
        var root = new StackPanel { Margin = new Thickness(32), Spacing = 12 };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        brand.Children.Add(Ui.Logo(60));
        brand.Children.Add(new Wordmark { Width = 136, Height = 43, VerticalAlignment = VerticalAlignment.Center });
        root.Children.Add(brand);
        root.Children.Add(Dialogs.Text(L.F("About_Version", typeof(About).Assembly.GetName().Version?.ToString(3)), "muted"));
        root.Children.Add(Dialogs.Text(L.F("About_Copyright", DateTime.Today.Year), "muted small"));
        root.Children.Add(Dialogs.Text(L.F("About_Components", "Avalonia, AvaloniaEdit, AngleSharp, DiffPlex, PdfPig, Markdig, YamlDotNet, Typst, Material Design Icons"), "muted small"));
        return Dialogs.Window(L.T("About_Title"), root, 440).ShowDialog(owner);
    }
}

internal sealed class ComparisonWindow : Window
{
    public ComparisonWindow(string title, Comparison page)
    {
        Style.Setup(this, title, 900, 760);
        var view = new DiffControls();
        Content = Style.WithBar(this, view);
        Opened += async (_, _) => await view.Display(page, view.BeginLoading());
        Closed += (_, _) => view.Dispose();
    }
}
