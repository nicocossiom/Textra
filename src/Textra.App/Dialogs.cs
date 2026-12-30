using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Textra.App;

/// <summary>A value a dialog asks for. With options it is a drop-down list.</summary>
public sealed record Field(string Label, string Value = "", int Lines = 1, IReadOnlyList<string>? Options = null);

public sealed record Option(string Text, string Detail = "", string? Image = null, string? Icon = null);

/// <summary>
/// Prompts open as styled modal dialogs owned by the requesting window.
/// </summary>
public static class Dialogs
{
    public static Window Window(string title, Control content, double width = 460, double? height = null)
    {
        var v = new Window
        {
            Title = title, Width = width, CanResize = height != null, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = new FontFamily("fonts:Inter#Inter"), FontSize = 13,
        };
        v.Content = Style.WithBar(v, content);
        if (height != null) v.Height = height.Value;
        else v.SizeToContent = SizeToContent.Height;
        v.Bind(TopLevel.BackgroundProperty, v.GetResourceObservable("Panel"));
        v.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) v.Close(); };
        return v;
    }

    public static Button Button(string text, Action? action = null, bool primary = false)
    {
        var b = new Button { Content = text, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (primary) b.Classes.Add("primary");
        if (action != null) b.Click += (_, _) => action();
        return b;
    }

    public static WrapPanel Footer(params Control[] buttons)
    {
        var p = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        p.Children.AddRange(buttons);
        return p;
    }

    public static TextBlock Text(string text, string className = "")
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (className.Length > 0) t.Classes.AddRange(className.Split(' '));
        return t;
    }

    public static async Task<string[]?> Ask(Window owner, string title, string accept, params Field[] fields)
    {
        var launcher = owner is MainWindow shell ? shell.C<ContentControl>("StartHost").Content as StartScreen : null;
        var keepDraft = launcher != null && (title == L.T("Team_NewProject") || title == L.T("StartScreen_Url"));
        if (keepDraft && launcher!.Drafts.TryGetValue(title, out var draft) && draft.Length == fields.Length)
            fields = fields.Select((f, index) => f with { Value = draft[index] }).ToArray();
        var list = new StackPanel { Spacing = 10 };
        var values = new List<Func<string>>();
        Control? first = null;
        foreach (var c in fields)
        {
            var group = new StackPanel { Spacing = 4 };
            group.Children.Add(Text(c.Label, "muted small"));
            Control entry;
            if (c.Options != null)
            {
                var combo = new ComboBox { ItemsSource = c.Options, SelectedItem = c.Value, HorizontalAlignment = HorizontalAlignment.Stretch };
                values.Add(() => combo.SelectedItem as string ?? "");
                entry = combo;
            }
            else
            {
                var box = new TextBox { Text = c.Value, AcceptsReturn = c.Lines > 1, TextWrapping = c.Lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap };
                if (c.Lines > 1) box.Height = 20 * c.Lines + 16;
                values.Add(() => box.Text?.Replace("\r\n", "\n") ?? "");
                entry = box;
            }
            Avalonia.Automation.AutomationProperties.SetName(entry, c.Label);
            if (first == null) entry.Name = "PromptInput";
            first ??= entry;
            group.Children.Add(entry);
            list.Children.Add(group);
        }
        OverlaySurface v = null!;
        string[]? result = null;
        var ok = Button(accept, () => { result = values.Select(f => f()).ToArray(); v.Close(); }, true);
        ok.Name = "Accept";
        ok.IsDefault = true;
        var root = new StackPanel { Margin = new Thickness(20), Spacing = 16 };
        root.Children.Add(new ScrollViewer { Content = list, MaxHeight = 560 });
        root.Children.Add(Footer(Button(L.T("Common_Cancel"), () => v.Close()), ok));
        v = new OverlaySurface(owner, title, 460);
        await v.Show(root, first, modal: true);
        if (keepDraft) launcher!.Drafts[title] = values.Select(f => f()).ToArray();
        return result;
    }

    /// <summary>Asks for confirmation; <paramref name="cancel"/> is the text of the cancel button ("Cancel" if null).</summary>
    public static async Task<bool> Confirm(Window owner, string title, string message, string accept, string? cancel = null)
    {
        var accepted = false;
        OverlaySurface v = null!;
        var root = new StackPanel { Margin = new Thickness(20), Spacing = 16 };
        root.Children.Add(new ScrollViewer { Content = Text(message), MaxHeight = 420 });
        var ok = Button(accept, () => { accepted = true; v.Close(); }, true);
        ok.Name = "Accept";
        root.Children.Add(Footer(Button(cancel ?? L.T("Common_Cancel"), () => v.Close()), ok));
        v = new OverlaySurface(owner, title, 460);
        await v.Show(root, modal: true);
        return accepted;
    }

    public static async Task Warn(Window owner, string title, string message)
    {
        OverlaySurface v = null!;
        var root = new StackPanel { Margin = new Thickness(20), Spacing = 16 };
        root.Children.Add(new ScrollViewer { Content = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, MaxHeight = 420 });
        root.Children.Add(Footer(Button(L.T("Common_Close"), () => v.Close(), true)));
        v = new OverlaySurface(owner, title, 460);
        await v.Show(root, modal: true);
    }

    /// <summary>Choose an item from a list, with its thumbnail if it has one. Returns the index or -1.</summary>
    public static async Task<int> Choose(Window owner, string title, string accept, IReadOnlyList<Option> options)
    {
        var chosen = -1;
        if (owner is MainWindow shell && shell.C<ContentControl>("StartHost").Content is StartScreen { Running: true }
            && options.Count > 0 && options.All(o => o.Icon != null))
        {
            var step = new OverlaySurface(owner, title, 460);
            var choices = new StackPanel { Spacing = 6 };
            foreach (var (option, index) in options.Select((o, i) => (o, i)))
            {
                var text = new StackPanel { Spacing = 3, Children = { Text(option.Text), Text(option.Detail, "muted small") } };
                var icon = Ui.Render(option.Icon!, "");
                icon.Margin = new Thickness(0, 0, 12, 0);
                var button = new Button
                {
                    Name = "ImportSource" + index, Classes = { "tool" }, Padding = new Thickness(10, 8),
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new DockPanel { Children = { icon, text } }
                };
                Avalonia.Automation.AutomationProperties.SetName(button, option.Text);
                button.Click += (_, _) => { chosen = index; step.Close(); };
                choices.Children.Add(button);
            }
            await step.Show(choices, choices.Children[0], modal: true);
            return chosen;
        }
        OverlaySurface v = null!;
        var list = new ListBox { Name = "PromptOptions" };
        foreach (var o in options)
        {
            var row = new DockPanel();
            if (o.Icon != null)
            {
                var icon = Ui.Render(o.Icon, "");
                icon.Margin = new Thickness(4, 0, 14, 0);
                DockPanel.SetDock(icon, Dock.Left);
                row.Children.Add(icon);
                row.Margin = new Thickness(4, 8);
            }
            if (o.Image != null && File.Exists(o.Image))
            {
                var thumbnail = new Image { Source = ThumbnailCache.GetOrDecode(o.Image, 192), Width = 96, Height = 64, Margin = new Thickness(0, 0, 12, 0) };
                DockPanel.SetDock(thumbnail, Dock.Left);
                row.Children.Add(thumbnail);
            }
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(Text(o.Text));
            if (o.Detail.Length > 0) texts.Children.Add(Text(o.Detail, "muted small"));
            row.Children.Add(texts);
            var item = new ListBoxItem { Content = row, Tag = (o.Text + " " + o.Detail).ToLowerInvariant() };
            Avalonia.Automation.AutomationProperties.SetName(item, $"{o.Text} {o.Detail}".TrimEnd());
            list.Items.Add(item);
        }
        var search = new TextBox { PlaceholderText = L.T("Common_Search") };
        Avalonia.Automation.AutomationProperties.SetName(search, L.T("Common_Search"));
        void Accept()
        {
            if (list.SelectedItem is not ListBoxItem { IsVisible: true }) return;
            chosen = list.SelectedIndex;
            v.Close();
        }
        var ok = Button(accept, Accept, true);
        ok.IsEnabled = false;
        list.SelectionChanged += (_, _) => ok.IsEnabled = list.SelectedItem is ListBoxItem { IsVisible: true };
        search.TextChanged += (_, _) =>
        {
            var query = (search.Text ?? "").ToLowerInvariant();
            foreach (var i in list.Items.Cast<ListBoxItem>()) i.IsVisible = ((string)i.Tag!).Contains(query);
            if (list.SelectedItem is ListBoxItem { IsVisible: false }) list.SelectedIndex = -1;
        };
        list.DoubleTapped += (_, _) => Accept();
        ok.Name = "Accept";
        ok.IsDefault = true;
        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(search, Dock.Top);
        var footer = Footer(Button(L.T("Common_Cancel"), () => v.Close()), ok);
        footer.Margin = new Thickness(0, 12, 0, 0);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(search);
        root.Children.Add(footer);
        list.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(list);
        v = new OverlaySurface(owner, title, 640, 560);
        await v.Show(root, search, modal: true);
        return chosen;
    }

    /// <summary>
    /// Line-by-line changes of one or more files. With an accept button it is a confirmation; without one, they are only viewed.
    /// </summary>
    public static async Task<bool> ChangesView(Window owner, string title, IReadOnlyList<(string FilePath, string Before, string After)> files, string? accept)
    {
        var list = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 12, 0) };
        foreach (var (file, before, after) in files.Take(60))
        {
            var header = Text(file, "label");
            header.Margin = new Thickness(0, 10, 0, 4);
            list.Children.Add(header);
            var lines = Diff(before, after);
            if (lines.Count == 0) list.Children.Add(Text(L.T("Dialogs_NoDifferences"), "muted small"));
            foreach (var (mark, text) in lines)
            {
                var t = new SelectableTextBlock { Text = (mark == ' ' ? "  " : mark + " ") + text, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(6, 1) };
                if (mark == ' ') t.Classes.Add("muted");
                var background = new Border { Child = t, CornerRadius = new CornerRadius(4) };
                if (mark != ' ') background.Bind(Border.BackgroundProperty, background.GetResourceObservable(mark == '+' ? "PassSoft" : "FailSoft"));
                list.Children.Add(background);
            }
        }
        var accepted = false;
        OverlaySurface v = null!;
        Control footer;
        if (accept == null)
        {
            var closeBtn = Button(L.T("Common_Close"), () => v.Close(), true);
            closeBtn.Name = "Cancel";
            footer = Footer(closeBtn);
        }
        else
        {
            var cancelBtn = Button(L.T("Common_Cancel"), () => v.Close());
            cancelBtn.Name = "Cancel";
            var acceptBtn = Button(accept, () => { accepted = true; v.Close(); }, true);
            acceptBtn.Name = "Accept";
            footer = Footer(cancelBtn, acceptBtn);
        }
        footer.Margin = new Thickness(0, 12, 0, 0);
        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = list });
        v = new OverlaySurface(owner, title, 760, 560);
        await v.Show(root, modal: true);
        return accepted;
    }

    /// <summary>Removed and added lines, with one line of context around them.</summary>
    public static List<(char Marker, string Text)> Diff(string before, string after)
    {
        var a = before.Replace("\r", "").TrimEnd('\n').Split('\n');
        var b = after.Replace("\r", "").TrimEnd('\n').Split('\n');
        var t = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                t[i, j] = a[i] == b[j] ? t[i + 1, j + 1] + 1 : Math.Max(t[i + 1, j], t[i, j + 1]);
        var all = new List<(char, string)>();
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y]) { all.Add((' ', a[x])); x++; y++; }
            else if (x < a.Length && (y >= b.Length || t[x + 1, y] >= t[x, y + 1])) all.Add(('-', a[x++]));
            else all.Add(('+', b[y++]));
        }
        return all.Where((l, i) => l.Item1 != ' ' || (l.Item2.Length > 0 && ((i > 0 && all[i - 1].Item1 != ' ') || (i + 1 < all.Count && all[i + 1].Item1 != ' ')))).ToList();
    }
}
