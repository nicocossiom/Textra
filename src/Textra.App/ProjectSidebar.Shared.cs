using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// The Shared panel: what is written once and used in several places, in three kinds: reusable snippets (a text inserted
/// in several topics), shared chapters (a chapter that several manuals include in their contents) and shared images.
/// Each item says where it is used.
/// </summary>
internal sealed partial class ProjectSidebar
{
    internal void FillShared()
    {
        if (shell.CurrentPanel != "shared" || shell.Session.ActiveProject == null) return;
        var list = shell.C<StackPanel>("SharedList");
        list.Children.Clear();
        var (snippets, chapters) = Editing.SharedUses(shell.Session.ActiveProject);

        var intro = new Border { Child = SharedText(L.T("Shared_Intro"), "muted small"), Padding = new Thickness(10, 8) };
        intro.Classes.Add("inset");
        list.Children.Add(intro);

        // ---- snippets
        var files = shell.Tools.SharedItems();
        list.Children.Add(SharedHeader("Shared", L.T("Shared_Snippets"), files.Count, L.T("Shared_NewSnippet"), () => _ = shell.Try(NewSnippet)));
        list.Children.Add(SharedText(L.T("Shared_SnippetsHint"), "muted small"));
        if (files.Count == 0) list.Children.Add(SharedEmpty(L.T("Shared_NoSnippets")));
        foreach (var f in files)
        {
            var uses = snippets.GetValueOrDefault(f) ?? [];
            var title = SnippetTitle(f);
            var menu = new ContextMenu();
            menu.Items.Add(Ui.Entry(L.T("Common_Edit"), "Rename", () => _ = shell.Try(() => shell.Session.OpenTopic(MainWindow.Shared + f))));
            if (shell.Session.TopicPath != null && !shell.Session.TopicPath.StartsWith(MainWindow.Shared))
                menu.Items.Add(Ui.Entry(L.T("Shared_InsertHere"), "Plus", () => _ = shell.Try(() => shell.Tools.Insert($"--8<-- \"{f}\"", false))));
            AddUses(menu, uses);
            if (uses.Count == 0)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(Ui.Entry(L.T("Common_Delete"), "Delete", () => _ = shell.Try(() => DeleteSnippet(f))));
            }
            list.Children.Add(SharedRow("Shared", title, f, Uses(uses), menu, () => _ = shell.Try(() => shell.Session.OpenTopic(MainWindow.Shared + f))));
        }

        // ---- chapters
        var shared = Editing.SharedChapters(shell.Session.ActiveProject);
        list.Children.Add(SharedHeader("SharedChapter", L.T("Shared_Chapters"), shared.Count, null, null));
        list.Children.Add(SharedText(L.T("Shared_ChaptersHint"), "muted small"));
        if (shared.Count == 0) list.Children.Add(SharedEmpty(L.T("Tree_NoSharedChapters")));
        foreach (var (name, title) in shared)
        {
            var uses = chapters.GetValueOrDefault(name) ?? [];
            var here = shell.Session.ActiveManual != null ? uses.FirstOrDefault(u => u.Manual == shell.Session.ActiveManual.Name) : null;
            var menu = new ContextMenu();
            if (here != null)
                menu.Items.Add(Ui.Entry(L.T("Shared_ShowInIndex"), "Topics", () => RevealChapter(name)));
            else if (shell.Session.ActiveManual != null)
                menu.Items.Add(Ui.Entry(L.T("Shared_IncludeHere"), "Plus", () => _ = shell.Try(() => IncludeChapter(name))));
            AddUses(menu, uses);
            list.Children.Add(SharedRow("SharedChapter", title, "shared/" + name, Uses(uses), menu,
                here != null ? () => RevealChapter(name) : () => _ = shell.Try(() => IncludeChapter(name)),
                here != null ? null : L.T("Shared_NotInThisManual")));
        }

        // ---- images
        var images = Path.Combine(shell.Session.ActiveProject.SharedFolder, "images");
        var count = Directory.Exists(images) ? Directory.EnumerateFiles(images, "*", SearchOption.AllDirectories).Count() : 0;
        list.Children.Add(SharedHeader("Images", L.T("Shared_Images"), count, null, null));
        list.Children.Add(SharedText(L.T("Shared_ImagesHint"), "muted small"));
        var show = new Button { Content = Ui.TextIcon("Images", L.T("Shared_ShowImages"), "small"), HorizontalAlignment = HorizontalAlignment.Left };
        show.Classes.Add("ghost");
        show.Click += (_, _) => shell.ShowPanel("images");
        list.Children.Add(show);
    }

    /// <summary>The first heading of a snippet, or its file name.</summary>
    private string SnippetTitle(string file)
    {
        try
        {
            var body = SourceText.Analyze(Text.Read(Path.Combine(shell.Session.ActiveProject!.SharedFolder, file))).Body;
            var line = body.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
            line = line.TrimStart('#', ' ', '>', '!', '[').Trim();
            return line.Length > 0 ? line : Path.GetFileNameWithoutExtension(file);
        }
        catch (IOException)
        {
            return Path.GetFileNameWithoutExtension(file);
        }
    }

    private static string Uses(List<Editing.SharedUse> uses)
    {
        if (uses.Count == 0) return L.T("Shared_Unused");
        var manuals = uses.Select(u => u.Manual).Distinct().Count();
        return manuals > 1 ? L.F("Shared_UsedInManuals", uses.Count, manuals) : uses.Count == 1 ? L.T("Shared_UsedInOne") : L.F("Shared_UsedIn", uses.Count);
    }

    /// <summary>The places that use it, in a submenu: those of the manual open can be opened.</summary>
    private void AddUses(ContextMenu menu, List<Editing.SharedUse> uses)
    {
        if (uses.Count == 0) return;
        var where = new MenuItem { Header = L.T("Shared_WhereUsed"), Icon = Ui.Render("SearchFiles", "small") };
        foreach (var u in uses.OrderBy(u => u.Manual != shell.Session.ActiveManual?.Name).ThenBy(u => u.Manual).ThenBy(u => u.Title))
        {
            var mine = u.Manual == shell.Session.ActiveManual?.Name;
            var item = new MenuItem { Header = mine ? u.Title : $"{u.Manual} › {u.Title}", IsEnabled = mine };
            item.Click += (_, _) => _ = shell.Try(() => shell.Session.OpenTopic(u.Topic));
            where.Items.Add(item);
        }
        menu.Items.Add(where);
    }

    private void RevealChapter(string name)
    {
        var first = shell.Session.ActiveManual?.Topics.FirstOrDefault(t => t.IncludedBy != null && string.Equals(SharedChapterName(t), name, StringComparison.OrdinalIgnoreCase));
        shell.ShowPanel("topics");
        if (first != null) Select(first.RelativePath);
    }

    private async Task NewSnippet()
    {
        var r = await Dialogs.Ask(shell, L.T("Shared_NewSnippetTitle"), L.T("Common_Create"), new Field(L.T("Shared_SnippetTitle")));
        if (r == null || string.IsNullOrWhiteSpace(r[0])) return;
        var title = r[0].Trim();
        Directory.CreateDirectory(shell.Session.ActiveProject!.SharedFolder);
        var slug = Paths.Slug(title);
        var file = slug + ".md";
        for (var i = 2; File.Exists(Path.Combine(shell.Session.ActiveProject.SharedFolder, file)); i++) file = $"{slug}-{i}.md";
        Text.Write(Path.Combine(shell.Session.ActiveProject.SharedFolder, file), $"**{title}**\n\n");
        FillShared();
        await shell.Session.OpenTopic(MainWindow.Shared + file);
    }

    private async Task DeleteSnippet(string file)
    {
        if (!await Dialogs.Confirm(shell, L.T("Shared_DeleteTitle"), L.F("Shared_DeleteConfirm", file), L.T("Common_Delete"))) return;
        await shell.Session.Flush();
        using var undo = new LocalHistory(shell.Session.ActiveProject!.Root).Begin();
        undo.Delete(Path.Combine(shell.Session.ActiveProject.SharedFolder, file));
        undo.Commit();
        if (shell.Session.TopicPath == MainWindow.Shared + file)
        {
            shell.Session.InvalidateTopic();
            await shell.Session.Reload();
        }
        FillShared();
    }

    private static Control SharedHeader(string icon, string text, int count, string? add, Action? onAdd)
    {
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (add != null)
        {
            var b = Ui.Button("Plus", add, onAdd!, "tool icon mini");
            DockPanel.SetDock(b, Dock.Right);
            row.Children.Add(b);
        }
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(Ui.Render(icon, "small"));
        var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        t.Classes.Add("section");
        title.Children.Add(t);
        var n = new Border { Child = new TextBlock { Text = count.ToString() }, VerticalAlignment = VerticalAlignment.Center };
        n.Classes.Add("chip");
        title.Children.Add(n);
        row.Children.Add(title);
        return row;
    }

    private static TextBlock SharedText(string text, string classes)
    {
        var t = Dialogs.Text(text, classes);
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    private static Control SharedEmpty(string text)
    {
        var b = new Border { Child = SharedText(text, "muted small"), Padding = new Thickness(10, 8) };
        b.Classes.Add("inset");
        return b;
    }

    private static Control SharedRow(string icon, string text, string file, string uses, ContextMenu menu, Action open, string? note = null)
    {
        var texts = new StackPanel { Spacing = 1 };
        texts.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis });
        var detail = Dialogs.Text($"{file} · {uses}", "muted small");
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        texts.Children.Add(detail);
        if (note != null) texts.Children.Add(Dialogs.Text(note, "muted small"));
        var row = new DockPanel();
        var i = Ui.Render(icon, "small muted");
        i.Margin = new Thickness(0, 2, 8, 0);
        i.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(i, Dock.Left);
        row.Children.Add(i);
        row.Children.Add(texts);
        var button = new Button { Content = row, ContextMenu = menu };
        button.Classes.Add("row");
        Avalonia.Automation.AutomationProperties.SetName(button, text);
        ToolTip.SetTip(button, text + "\n" + uses);
        button.Click += (_, _) => open();
        return button;
    }
}
