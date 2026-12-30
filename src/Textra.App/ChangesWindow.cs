using System.Text.RegularExpressions;
using Avalonia;
using Textra.App.Theme;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>A changed file as the changes window lists it.</summary>
/// <param name="Status">A new, D deleted, M modified.</param>
/// <param name="Path">From the repository root.</param>
/// <param name="Title">The topic's title, or the file's name.</param>
/// <param name="Group">The manual (its title), or "other files".</param>
public sealed record ChangedFile(char Status, string Path, string Title, string Group, string? From = null);

/// <summary>
/// The changes of a version (or those not saved in one yet): the files on the left, grouped by manual; the selected one on
/// the right, rendered as it will look in the help with what was added and removed marked.
/// </summary>
public sealed class ChangesWindow : Window
{
    private readonly ListBox _list = new() { Padding = new Thickness(4) };
    private readonly NativeDiffView _native = new();
    private readonly DiffControls _view;
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(6) };
    internal Func<ChangedFile, string?, EditorChange?, Task<bool>>? Discard { get; init; }
    private Action<ChangedFile> _removeFile;
    private readonly Func<ChangedFile, Task<(string Before, string After)>> _read;
    private readonly string _root;
    private readonly TextBlock _fileTitle = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _filePath = new() { TextTrimming = TextTrimming.CharacterEllipsis };

    /// <summary>The file shown first (its path); otherwise the first of the list.</summary>
    public string? Select { get; init; }
    public string BeforeRevision { get; init; } = "HEAD";
    public string? AfterRevision { get; init; }

    /// <param name="heading">What these changes are (the version's note, or "Changes not saved").</param>
    /// <param name="detail">Who and when, or how many.</param>
    /// <param name="read">The text of a file before and after the changes.</param>
    /// <param name="root">The repository's folder (images of the topics are found from there).</param>
    /// <param name="actions">Buttons for the header (for example, open in GitLab).</param>
    public ChangesWindow(string title, string heading, string detail, IReadOnlyList<ChangedFile> files,
        Func<ChangedFile, Task<(string Before, string After)>> read, string root, params Control[] actions)
    {
        _view = new DiffControls(_native);
        _read = read;
        _root = root;

        Style.Setup(this, title, 1180, 800);
        MinWidth = 720;
        MinHeight = 420;

        // header: what, who and when, and the buttons
        var head = new StackPanel { Spacing = 2 };
        head.Children.Add(new TextBlock { Text = heading, FontSize = 16, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        head.Children.Add(Dialogs.Text(detail, "muted small"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.AddRange(actions);
        var header = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        header.Children.Add(head);

        // the files, by manual
        var items = new List<ListBoxItem>();
        foreach (var g in files.GroupBy(f => f.Group))
        {
            var groupTitle = new TextBlock { Text = g.Key, Margin = new Thickness(4, items.Count == 0 ? 2 : 10, 4, 2), TextTrimming = TextTrimming.CharacterEllipsis };
            groupTitle.Classes.Add("label");
            items.Add(new ListBoxItem { Content = groupTitle, IsEnabled = false, Focusable = false });
            foreach (var f in g.OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase))
                items.Add(FileItem(f));
        }
        _list.ItemsSource = items;
        _list.SelectionChanged += (_, _) => _ = ShowSelection();
        var count = Dialogs.Text(files.Count == 1 ? L.T("ChangesWindow_OneFile") : L.F("ChangesWindow_Files", files.Count), "muted small");
        count.Margin = new Thickness(12, 8, 12, 4);
        var left = new DockPanel();
        DockPanel.SetDock(count, Dock.Top);
        left.Children.Add(count);
        left.Children.Add(_list);
        var leftBorder = new Border { Child = left, BorderThickness = new Thickness(0, 0, 1, 0) };
        leftBorder.Classes.Add("zone");

        // the file shown
        _filePath.Classes.AddRange(["muted", "small"]);
        var fileHead = new StackPanel { Spacing = 1, Margin = new Thickness(16, 8, 16, 8) };
        fileHead.Children.Add(_fileTitle);
        fileHead.Children.Add(_filePath);
        var right = new DockPanel();
        var fileBar = new DockPanel();
        DockPanel.SetDock(_actions, Dock.Right);
        fileBar.Children.Add(_actions);
        fileBar.Children.Add(fileHead);
        DockPanel.SetDock(fileBar, Dock.Top);
        right.Children.Add(fileBar);
        _removeFile = file =>
        {
            var index = _list.SelectedIndex;
            items.RemoveAll(i => i.Tag is ChangedFile c && c.Path == file.Path);
            for (int i = items.Count - 1; i >= 0; i--)
                if (!items[i].IsEnabled && (i + 1 == items.Count || !items[i + 1].IsEnabled)) items.RemoveAt(i);
            var remaining = items.Count(i => i.IsEnabled);
            if (remaining == 0) { Close(); return; }
            count.Text = remaining == 1 ? L.T("ChangesWindow_OneFile") : L.F("ChangesWindow_Files", remaining);
            ((TextBlock)head.Children[1]).Text = remaining == 1 ? L.T("Work_Uncommitted_One") : L.F("Work_Uncommitted_Other", remaining);
            _list.ItemsSource = items.ToArray();
            _list.SelectedIndex = index < items.Count && items[index].IsEnabled ? index : items.FindLastIndex(i => i.IsEnabled);
        };
        right.Children.Add(_view);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("300,4,*") };
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(right, 2);
        body.Children.Add(leftBorder);
        body.Children.Add(splitter);
        body.Children.Add(right);

        var line = new Border();
        line.Classes.Add("divider");
        var page = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(line, Dock.Top);
        page.Children.Add(header);
        page.Children.Add(line);
        page.Children.Add(body);
        Content = Style.WithBar(this, page);
        Opened += (_, _) =>
        {
            var first = items.FindIndex(i => i.Tag is ChangedFile c && c.Path == Select);
            _list.SelectedIndex = first >= 0 ? first : items.FindIndex(i => i.IsEnabled);
        };
        Closed += (_, _) => { _view.BeginLoading(); _view.Dispose(); };
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) Close(); };
    }

    private static ListBoxItem FileItem(ChangedFile f)
    {
        var row = new DockPanel();
        var icon = Ui.Render(f.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? "Topic"
            : Regex.IsMatch(f.Path, @"\.(png|jpe?g|gif|svg|webp)$", RegexOptions.IgnoreCase) ? "Image" : "Data", "small muted");
        icon.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var letter = new TextBlock { Text = f.Status.ToString(), Margin = new Thickness(8, 0, 2, 0) };
        letter.Classes.AddRange(["change-letter", "change-" + f.Status]);
        DockPanel.SetDock(letter, Dock.Right);
        row.Children.Add(letter);
        var texts = new StackPanel();
        var title = new TextBlock { Text = f.Title, TextTrimming = TextTrimming.CharacterEllipsis };
        title.Classes.Add("change-" + f.Status);
        if (f.Status == 'D') title.TextDecorations = TextDecorations.Strikethrough;
        texts.Children.Add(title);
        var file = Dialogs.Text(Path.GetFileName(f.Path), "muted small");
        file.TextTrimming = TextTrimming.CharacterEllipsis;
        texts.Children.Add(file);
        row.Children.Add(texts);
        var item = new ListBoxItem { Content = row, Tag = f, Padding = new Thickness(8, 4) };
        ToolTip.SetTip(item, f.Path);
        Avalonia.Automation.AutomationProperties.SetName(item, $"{f.Status} {f.Title}");
        return item;
    }

    private async Task ShowSelection()
    {
        if (_list.SelectedItem is not ListBoxItem { Tag: ChangedFile f }) return;
        _actions.Children.Clear();
        _native.RevertLine = null;
        var request = _view.BeginLoading();
        _fileTitle.Text = f.Title;
        _filePath.Text = $"{Kind(f.Status)} · {f.Path}";
        Comparison page;
        try
        {
            var (before, after) = DiffImages.IsImage(f.Path) ? ("", "") : await _read(f);
            if (!_view.IsCurrent(request)) return;
            var dark = Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
            var html = await Task.Run(() => Page(f, before, after, dark));
            if (!_view.IsCurrent(request)) return;
            page = new Comparison(f.Path, before, after, html);
            if (Discard != null && f.From == null && f.Status is 'A' or 'D' or 'M')
                PrepareDiscard(f, page, request);
        }
        catch (Exception e) when (e is GitError or IOException)
        {
            page = new Comparison(f.Path, "", "", $"<p>{System.Net.WebUtility.HtmlEncode(e.Message)}</p>");
        }
        await _view.Display(page, request);
    }

    /// <summary>A topic rendered with its changes marked; another text file as code; images from the corresponding revisions.</summary>
    private async Task<string> Page(ChangedFile f, string before, string after, bool dark)
    {
        var full = Path.GetFullPath(Path.Combine(_root, f.Path));
        var folder = Path.GetDirectoryName(full)!;
        var git = new Git(_root);
        var previous = f.From ?? f.Path;
        if (f.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            return await DiffImages.Render(git, BeforeRevision, previous, AfterRevision, f.Path,
                (oldImage, newImage) => Diff.Page(f.Title, before, after, folder, dark,
                    oldImage: oldImage, newImage: newImage, studio: true));
        }
        if (DiffImages.IsImage(f.Path))
        {
            var oldUrl = f.Status == 'A' && f.From == null ? null : await DiffImages.FileUrl(git, BeforeRevision, previous);
            var newUrl = f.Status == 'D' ? null : await DiffImages.FileUrl(git, AfterRevision, f.Path);
            string Picture(string? url, string label, string color) => url == null ? "" :
                $"<figure style='border-left:4px solid {color};padding:12px;margin:12px'><figcaption>{System.Net.WebUtility.HtmlEncode(label)}</figcaption><img style='max-width:100%' src='{System.Net.WebUtility.HtmlEncode(url)}'></figure>";
            var images = Picture(oldUrl, "− " + previous, "#e65a55") + Picture(newUrl, "+ " + f.Path, "#39a873");
            if (images.Length == 0) images = System.Net.WebUtility.HtmlEncode(Kind(f.Status));
            return $"<!doctype html><html style='color-scheme:{(dark ? "dark" : "light")}'><body style='font-family:Segoe UI,sans-serif'>{images}</body></html>";
        }
        return Diff.Page(f.Title, before, after, folder, dark, code: true, studio: true);
    }

    private void PrepareDiscard(ChangedFile file, Comparison page, int request)
    {
        var image = DiffImages.IsImage(file.Path);
        var path = Path.Combine(_root, file.Path);
        var stamp = File.GetLastWriteTimeUtc(path);
        async Task Apply(EditorChange? part)
        {
            if (!_view.IsCurrent(request)) return;
            var prompt = part == null ? L.F("Git_ConfirmFile", file.Path) :
                L.T("Git_ConfirmPart") + "\n\n" + Describe(part);
            if (!await Dialogs.Confirm(this, L.T("Changes_Discard"), prompt, L.T("Changes_DiscardButton")) ||
                !_view.IsCurrent(request)) return;
            try
            {
                _list.IsEnabled = _actions.IsEnabled = _view.IsEnabled = false;
                if (stamp != File.GetLastWriteTimeUtc(path)) throw new IOException(L.T("Git_Stale"));
                if (await Discard!(file, image ? null : page.After, part)) await ShowSelection();
                else _removeFile(file);
            }
            catch (Exception e) when (e is IOException or GitError or UnauthorizedAccessException)
            {
                await Dialogs.Warn(this, L.T("Changes_Discard"), e.Message);
            }
            finally { _list.IsEnabled = _actions.IsEnabled = _view.IsEnabled = true; }
        }
        static string Describe(EditorChange c)
        {
            var text = c.Preview(c.After.Length == 0 ? c.Before : c.After).ReplaceLineEndings(" ");
            return $"{c.Line + 1} · {L.T("Gutter_" + c.Kind)} · " + (text.Length > 60 ? text[..60] + "…" : text);
        }
        if (!image && file.Status != 'D' && !page.After.Contains('\0') && !page.After.Contains('\uFFFD'))
        {
            var changes = EditorChange.Compare(page.Before.ReplaceLineEndings("\n"), page.After);
            if (changes.Count > 0)
            {
                var menu = new MenuFlyout();
                foreach (var c in changes)
                    menu.Items.Add(Ui.Entry(Describe(c), "Restore", () => _ = Apply(c)));
                var parts = Ui.Button("Restore", L.T("Git_DiscardPart"), () => { });
                parts.Flyout = menu;
                _actions.Children.Add(parts);
                _native.RevertLine = (first, last, old) =>
                {
                    // A rendered table or list can contain several unrelated hunks. Use the menu in that case.
                    var matches = changes.Where(c => old
                        ? c.OldCount > 0 && c.OldLine <= last && c.OldLine + c.OldCount > first
                        : c.Count > 0 && c.Line <= last && c.Line + c.Count > first).Take(2).ToArray();
                    return matches.Length == 1 ? () => _ = Apply(matches[0]) : null;
                };
            }
        }
        var discardFile = Dialogs.Button(L.T("Git_DiscardFile"), () => _ = Apply(null));
        discardFile.Name = "DiscardDiffFile";
        _actions.Children.Add(discardFile);
    }

    private static string Kind(char status) => status switch
    {
        'A' => L.T("Changes_New"), 'D' => L.T("Changes_Deleted"), _ => L.T("Changes_Modified"),
    };
}
