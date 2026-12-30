using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.Engine;
using Markdig;
using Markdig.Syntax;
using System.Text.RegularExpressions;

namespace Textra.App;

/// <summary>Native navigation for the document displayed by one editor group.</summary>
internal sealed class DocumentInspector
{
    private readonly MainWindow shell;
    private readonly Group group;
    private readonly ToggleButton outline, references;
    private readonly TextBlock title = new() { Classes = { "label" }, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel items = new() { Margin = new Thickness(4) };
    private readonly ScrollViewer scroll;
    private readonly Border pane;
    private string? lastPath;

    internal DockPanel Root { get; } = new() { IsVisible = false };
    internal string? Mode { get; private set; }

    internal DocumentInspector(MainWindow owner, Group editor)
    {
        shell = owner;
        group = editor;
        string Id(string name) => group.Id == 1 ? name : name + group.Id;
        ToggleButton Toggle(string name, string icon, string label, bool links)
        {
            var button = new ToggleButton
            {
                Name = Id(name), Content = Ui.Render(icon), Classes = { "filter" },
                Width = 28, Height = 28, Padding = new Thickness(4),
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            ToolTip.SetTip(button, label);
            Avalonia.Automation.AutomationProperties.SetName(button, label);
            button.Click += (_, _) => Set(button.IsChecked == true ? links ? "references" : "outline" : null);
            return button;
        }
        outline = Toggle("OutlineToggle", "List", L.T("Studio_Outline"), false);
        references = Toggle("ReferencesToggle", "Link", L.T("Studio_References"), true);
        var strip = new Border
        {
            Classes = { "zone" }, BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new StackPanel { Margin = new Thickness(2, 4), Spacing = 3, Children = { outline, references } }
        };
        var close = Ui.Button("Close", L.T("Common_Close"), () => Set(null));
        close.Name = Id("CloseInspector");
        DockPanel.SetDock(close, Dock.Right);
        title.VerticalAlignment = VerticalAlignment.Center;
        var header = new DockPanel { Margin = new Thickness(10, 4, 4, 2), Children = { close, title } };
        DockPanel.SetDock(header, Dock.Top);
        items.Name = Id("InspectorItems");
        scroll = new ScrollViewer { Content = items, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        pane = new Border
        {
            Name = Id("TopicInspector"), Classes = { "zone" }, IsVisible = false,
            BorderThickness = new Thickness(0, 0, 1, 0), Width = 212,
            Child = new DockPanel { Children = { header, scroll } }
        };
        DockPanel.SetDock(strip, Dock.Left);
        Root.Children.Add(strip);
        Root.Children.Add(pane);
        DockPanel.SetDock(Root, Dock.Left);
        group.Root.SizeChanged += (_, e) => pane.Width = Math.Clamp((e.NewSize.Width - 33) * .30, 124, 228);
    }

    internal void Show(bool links) => Set(links ? "references" : "outline");

    internal void Set(string? mode, bool save = true)
    {
        Mode = mode is "references" or "outline" ? mode : null;
        outline.IsChecked = Mode == "outline";
        references.IsChecked = Mode == "references";
        title.Text = L.T(Mode == "outline" ? "Studio_Outline" : "Studio_References");
        pane.IsVisible = Mode != null;
        lastPath = null;
        Refresh();
        if (save)
        {
            shell.AdaptWorkspace();
            shell.TabGroups.SaveGroups();
        }
    }

    internal void Refresh()
    {
        if (Mode == null) return;
        var rows = items.Children;
        rows.Clear();
        var active = shell.TabGroups.Current == group;
        var path = active ? shell.Session.TopicPath : group.Topic;
        if (shell.Session.ActiveManual is not { } m || path == null) return;
        if (lastPath != path) scroll.Offset = default;
        lastPath = path;
        var body = active ? shell.Session.SavedBody : group.Body;
        void Row(string title, string target, int line, int depth = 0)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis },
                Classes = { "tool" }, Padding = new(6 + depth * 10, 4, 4, 4), MinHeight = 26,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            ToolTip.SetTip(button, title);
            Avalonia.Automation.AutomationProperties.SetName(button, title);
            button.Click += (_, _) => _ = shell.Try(async () =>
            {
                if (!shell.TabGroups.Groups.Contains(group)) return;
                await shell.TabGroups.Activate(group);
                if (shell.TabGroups.Current != group || shell.Session.TopicPath != path) return;
                await shell.Session.OpenTopic(target);
                if (shell.TabGroups.Current != group || shell.Session.TopicPath != target) return;
                await group.Editor.GoToLine(line);
                group.Editor.Control.Focus();
            });
            rows.Add(button);
        }
        if (Mode == "outline")
        {
            foreach (var h in Markdown.Parse(body).Descendants<HeadingBlock>())
                Row(Manual.PlainText(h), path, h.Line, h.Level - 1);
        }
        else if (m.Topic(path) is { } topic)
        {
            void Section(string key)
            {
                var icon = Ui.Render(key switch
                {
                    "Studio_Back" => "Back", "Tools_Images" => "Images", "Studio_Data" => "Data", _ => "Link"
                });
                icon.Margin = new Thickness(0, 0, 5, 0);
                DockPanel.SetDock(icon, Dock.Left);
                rows.Add(new DockPanel
                {
                    Margin = new Thickness(6, 10, 4, 3),
                    Children = { icon, new TextBlock { Text = L.T(key), Classes = { "small", "muted" }, TextWrapping = TextWrapping.Wrap } }
                });
            }
            var incoming = m.IncomingLinks([topic]);
            if (incoming.Count > 0) Section("Studio_Back");
            foreach (var (source, _) in incoming.DistinctBy(x => x.Source))
                Row(source.Title, source.RelativePath, 0);
            var urls = Markdown.Parse(body).SelectMany(Manual.Links).Where(l => !string.IsNullOrEmpty(l.Url)).ToList();
            foreach (var group in urls.GroupBy(l => l.IsImage))
            {
                Section(group.Key ? "Tools_Images" : "Studio_Links");
                foreach (var link in group)
                {
                    var url = link.Url!;
                    var target = Paths.IsExternal(url) ? null : m.Topic(Paths.Resolve(path, Uri.UnescapeDataString(url.Split('#')[0])));
                    Row(target?.Title ?? url, target?.RelativePath ?? path, target == null ? link.Line : 0);
                }
            }
            var tokens = Regex.Matches(body, @"\{\{([^}]+)\}\}|--8<--\s*""([^""]+)""");
            if (tokens.Count > 0) Section("Studio_Data");
            foreach (Match token in tokens)
            {
                var key = token.Groups[1].Value;
                var text = key.Length == 0 ? token.Groups[2].Value : $"{key} · {m.Variables.GetValueOrDefault(key)}";
                Row(text, path, body.AsSpan(0, token.Index).Count('\n'));
            }
        }
        if (rows.Count == 0) rows.Add(Dialogs.Text(L.T("Studio_Empty"), "muted small"));
    }

}
