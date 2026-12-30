using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Textra.Engine;

namespace Textra.App;

/// <summary>Side panels: what they share, and images (the Git panel is in GitWorkspace.GitPanel.cs).</summary>
internal sealed partial class ProjectSidebar
{
    private DispatcherTimer? _imagesFilterDelay;
    private DispatcherTimer? _imagesSizeDelay;
    private int _imagesGeneration;
    private CancellationTokenSource? _imagesCts;

    internal void PreparePanels()
    {
        _imagesFilterDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _imagesFilterDelay.Tick += (_, _) => { _imagesFilterDelay.Stop(); FillImages(); };
        shell.C<TextBox>("FilterImages").TextChanged += (_, _) =>
        {
            _imagesFilterDelay.Stop();
            _imagesFilterDelay.Start();
        };
        PrepareActivity();
        shell.Repository.PrepareGitState();
    }

    internal void ShowSidebarCommands(string panel)
    {
        var bar = shell.C<StackPanel>("SidebarCommands");
        bar.Children.Clear();
        void B(string icon, string id) => bar.Children.Add(Ui.Button(icon, shell.Actions.Help(id), () => _ = shell.Actions.Execute(id)));
        if (panel == "topics")
        {
            B("New", "topic.new");
            Button? more = null;
            more = Ui.Button("More", L.T("Panels_MoreActions"), () =>
            {
                var menu = new MenuFlyout();
                void E(string text, string icon, string id) => menu.Items.Add(Ui.Entry(text, icon, () => _ = shell.Actions.Execute(id), shell.Actions.GestureOf(id)));
                E(L.T("Tree_NewSubtopic"), "Subtopic", "topic.newSubtopic");
                E(L.T("Tree_Rename"), "Rename", "topic.rename");
                menu.Items.Add(new Separator());
                menu.Items.Add(Ui.Entry(L.T("Tree_CollapseAll"), "Collapse", () => Collapse(false)));
                menu.Items.Add(Ui.Entry(L.T("Tree_ExpandAll"), "Expand", () => Collapse(true)));
                menu.Items.Add(new Separator());
                E(L.T("Tree_EditShared"), "Shared", "topic.editShared");
                menu.ShowAt(more!);
            });
            bar.Children.Add(more);
        }
        else if (panel == "history")
        {
            B("Split", "work.compare");
            bar.Children.Add(Ui.Button("Refresh", L.T("Common_Refresh"), () => _ = shell.Try(shell.Repository.FillHistory)));
        }
        else if (panel == "review") bar.Children.Add(Ui.Button("Refresh", L.T("Common_Refresh"), () => _ = shell.Repository.RefreshServer(force: true)));
        else if (panel == "search") { }
        else if (panel == "shared") bar.Children.Add(Ui.Button("Plus", L.T("Shared_NewSnippet"), () => _ = shell.Try(NewSnippet)));
        else if (panel == "work")
        {
            B("ArrowDown", "work.pull");
            B("ArrowUp", "work.push");
            B("Branch", "work.newBranch");
        }
        else B("Figure", "insert.figure");
    }

    private void Collapse(bool open)
    {
        void Walk(ItemsControl c)
        {
            for (var i = 0; i < c.ItemCount; i++)
                if (c.ContainerFromIndex(i) is TreeViewItem item)
                {
                    item.IsExpanded = open;
                    if (open) item.UpdateLayout();
                    Walk(item);
                }
        }
        Walk(shell.C<TreeView>("Tree"));
    }

    // ---------------------------------------------------------------- work

    internal static Control PanelTitle(string text)
    {
        var t = new TextBlock { Text = text, Margin = new Thickness(0, 10, 0, 0) };
        t.Classes.Add("label");
        return t;
    }

    internal static TextBlock Note(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        t.Classes.AddRange(["muted", "small"]);
        return t;
    }

    /// <summary>A button for a command, with its name, icon and help.</summary>
    internal Button CommandButton(string icon, string id, bool primary = false, bool active = true)
    {
        var o = shell.Actions.Commands.First(x => x.Id == id);
        var b = new Button { Content = Ui.TextIcon(icon, o.Name), IsEnabled = active };
        Avalonia.Automation.AutomationProperties.SetName(b, o.Name);
        b.Classes.Add("action");
        if (primary) b.Classes.Add("primary");
        ToolTip.SetTip(b, shell.Actions.Help(id));
        b.Click += async (_, _) => await shell.Actions.Execute(id);
        return b;
    }

    internal static Control Row(string icon, string text, string detail, ContextMenu? menu = null, Action? open = null)
    {
        var texts = new StackPanel();
        texts.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis });
        if (detail.Length > 0) texts.Children.Add(Note(detail));
        var row = new DockPanel();
        var i = Ui.Render(icon, "small muted");
        i.Margin = new Thickness(0, 0, 8, 0);
        i.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(i, Dock.Left);
        row.Children.Add(i);
        row.Children.Add(texts);
        if (open != null)
        {
            var button = new Button { Content = row, ContextMenu = menu };
            button.Classes.Add("row");
            Avalonia.Automation.AutomationProperties.SetName(button, text);
            ToolTip.SetTip(button, text);
            button.Click += (_, _) => open();
            return button;
        }
        var border = new Border { Child = row, ContextMenu = menu };
        border.Classes.Add("row");
        ToolTip.SetTip(border, text);
        return border;
    }

    internal static string Ago(DateTimeOffset date)
    {
        var d = DateTimeOffset.Now - date;
        return d.TotalMinutes < 2 ? L.T("Ago_JustNow") : d.TotalHours < 1 ? L.F("Ago_Minutes", d.Minutes) : d.TotalHours < 24 ? L.F("Ago_Hours", d.Hours)
            : d.TotalDays < 2 ? L.T("Ago_Yesterday") : d.TotalDays < 30 ? L.F("Ago_Days", (int)d.TotalDays) : date.LocalDateTime.ToString("d", CultureInfo.CurrentCulture);
    }

    // ---------------------------------------------------------------- images

    internal void ClearImages()
    {
        ++_imagesGeneration;
        _imagesFilterDelay?.Stop();
        _imagesCts?.Cancel();
        _imagesCts?.Dispose();
        _imagesCts = null;
        shell.C<ListBox>("Images").Items.Clear();
    }

    internal void FillImages()
    {
        if (shell.CurrentPanel != "images") return;
        ClearImages();
        if (shell.Session.ActiveManual == null) return;
        var generation = _imagesGeneration;
        var cts = _imagesCts = new CancellationTokenSource();
        var ct = cts.Token;

        var list = shell.C<ListBox>("Images");
        var grid = InGrid;
        var side = shell.C<Slider>("ThumbnailSize").Value;
        var decodeWidth = grid ? Math.Max(64, (int)(side * 2)) : 96;
        list.ItemsPanel = grid ? new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() => new WrapPanel()) : new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() => new StackPanel());
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        shell.C<Slider>("ThumbnailSize").IsVisible = grid;
        var unusedOnly = shell.C<Avalonia.Controls.Primitives.ToggleButton>("Unused").IsChecked == true;
        var folder = Path.Combine(shell.Session.ActiveManual.Docs, "images");
        var sharedImages = Path.Combine(shell.Session.ActiveProject!.SharedFolder, "images");
        if (!Directory.Exists(folder) && !Directory.Exists(sharedImages)) return;
        var filter = shell.C<TextBox>("FilterImages").Text ?? "";
        var unused = shell.Diagnostics.Items.Where(p => p.Kind == ProblemKinds.UnusedImage).Select(p => p.Search).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pending = new List<(string File, Border Frame, TextBlock? Detail, string State)>();
        // the images, grouped by folder: first those in images/ and then each subfolder, also empty ones
        var folders = !Directory.Exists(folder)
            ? []
            : Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories)
            .Select(d => Path.GetRelativePath(folder, d).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase).Prepend("").ToList();
        foreach (var sub in folders)
        {
            list.Items.Add(FolderHeader(sub, folders, grid ? Math.Max(side, list.Bounds.Width - 24) : double.NaN));
            foreach (var f in Directory.EnumerateFiles(Path.Combine(folder, sub), "*").Order(StringComparer.OrdinalIgnoreCase))
                if (ImageRow(f, sub, folders) is { } row) list.Items.Add(row);
        }
        // the images shared by every manual of the project (shared/images/), after the manual's own
        if (Directory.Exists(sharedImages))
        {
            var header = new ListBoxItem
            {
                Content = Ui.TextIcon("SharedChapter", "shared/images", "small muted"),
                Focusable = false,
                Padding = new Thickness(6, 8, 6, 2),
            };
            header.Classes.Add("folder");
            if (grid)
                header.Width = Math.Max(side, list.Bounds.Width - 24);
            list.Items.Add(header);
            foreach (
                var f in Directory
                    .EnumerateFiles(sharedImages, "*", SearchOption.AllDirectories)
                    .Where(Manual.IsImage)
                    .Order(StringComparer.OrdinalIgnoreCase)
            )
                if (ImageRow(f, null, folders) is { } row)
                    list.Items.Add(row);
        }

        if (pending.Count > 0)
            _ = LoadImageThumbnailsAsync(pending, decodeWidth, generation, ct);

        // sub: its folder in images/; null for an image of shared/images/

        ListBoxItem? ImageRow(string f, string? sub, List<string> folders)
        {
            var shared = sub == null;
            var path = shared
                ? Paths.SharedRoot
                    + "images/"
                    + Path.GetRelativePath(sharedImages, f).Replace('\\', '/')
                : Path.GetRelativePath(shell.Session.ActiveManual.Docs, f).Replace('\\', '/');
            var name = shared
                ? path[(Paths.SharedRoot.Length + "images/".Length)..]
                : path["images/".Length..];
            var figures = shell.Session.ActiveManual.ImageFigures.GetValueOrDefault(path) ?? [];
            if (filter.Length > 0 && !path.Contains(filter, StringComparison.OrdinalIgnoreCase) && !figures.Any(x => x.Caption.Contains(filter, StringComparison.OrdinalIgnoreCase))) return null;
            if (unusedOnly && !unused.Contains(path)) return null;
            var row = new DockPanel();
            var frame = grid
                ? new Border { Width = side, Height = side * 0.7, CornerRadius = new CornerRadius(6), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 4) }
                : new Border { Width = 48, Height = 34, CornerRadius = new CornerRadius(4), ClipToBounds = true, Margin = new Thickness(0, 0, 10, 0) };
            var cached = ThumbnailCache.TryGet(f, decodeWidth, out var fileLength);
            var size = $"{fileLength / 1024} KB";
            var state = unused.Contains(path) ? L.T("Images_Unused") : figures.Count > 0 ? L.F("Images_Figure", string.Join(", ", figures.Select(x => x.Number))) : L.T("Images_NoCaption");
            TextBlock? detailText = null;
            if (cached != null)
                frame.Child = new Image { Source = cached, Stretch = Stretch.UniformToFill };
            else
                frame.Child = Ui.Render("Image", "muted");
            DockPanel.SetDock(frame, grid ? Dock.Top : Dock.Left);
            if (grid) row.Width = side;
            row.Children.Add(frame);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            if (grid)
            {
                // in the grid the caption comes first; the file name goes below
                var caption = figures.Count > 0 ? $"{state}: {figures[0].Caption}" : state;
                texts.Children.Add(new TextBlock { Text = caption, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, TextWrapping = TextWrapping.Wrap });
                var file = Note(name);
                file.TextTrimming = TextTrimming.CharacterEllipsis;
                texts.Children.Add(file);
            }
            else
            {
                texts.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
                detailText = Note(state + " · " + size);
                texts.Children.Add(detailText);
            }
            if (cached == null) pending.Add((f, frame, detailText, state));
            row.Children.Add(texts);
            var item = new ListBoxItem { Content = row, Tag = path };
            ToolTip.SetTip(item, figures.Count > 0 ? figures[0].Caption : path);
            var insertion = new Control[]
            {
                Ui.Entry(L.T("Common_Open"), "Figure", () => _ = shell.Try(() => FigureViewer.OpenFile(shell, f))),
                Ui.Entry(L.T("Images_InsertAsFigure"), "Figure", () => _ = shell.Try(() => InsertExisting(path))),
                Ui.Entry(L.T("Images_InsertReference"), "Reference", () => _ = shell.Try(() => shell.Tools.Insert($"[{shell.Tools.Words.Figure}]({shell.Session.ActiveManual!.Link(shell.Session.TopicPath!, path).Replace(" ", "%20")})", true)), active: figures.Count > 0),
                Ui.Entry(L.T("Images_ShowUsages"), "Search", () => _ = shell.Try(() => ShowUsages(path))),
                new Separator(),
            };
            item.ContextMenu = shared
                ? Ui.Menu([
                    .. insertion,
                    Ui.Entry(L.T("Images_CopyPath"), "Copy", () => _ = shell.CopyText(f)),
                ])
                : Ui.Menu([
                    .. insertion,
                    Ui.Entry(L.T("Images_Share"), "SharedChapter", () =>
                        _ = shell.Try(() => ShareImage(path))
                    ),
                Ui.Entry(L.T("Images_RenameOrMove"), "Rename", () => _ = shell.Try(() => RenameImage(path))),
                MoveTo(path, sub!, folders),
                Ui.Entry(L.T("Images_Replace"), "Refresh", () => _ = shell.Try(() => shell.Tools.ReplaceImage(path))),
                Ui.Entry(L.T("Images_CopyPath"), "Copy", () => _ = shell.CopyText(f)),
                Ui.Entry(L.T("Common_Delete"), "Delete", () => _ = shell.Try(() => shell.Diagnostics.Fix(new(Severity.Warning, ProblemKinds.UnusedImage, "", 0, "", path))), active: unused.Contains(path)),
                ]);
            item.DoubleTapped += async (_, _) => await shell.Try(() => ShowUsages(path));
            item.KeyDown += async (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter && e.KeyModifiers == Avalonia.Input.KeyModifiers.None)
                    await shell.Try(() => ShowUsages(path));
            };
            if (!shared)
            DragImage(item, path);
            return item;
        }
    }

    private async Task LoadImageThumbnailsAsync(
        List<(string File, Border Frame, TextBlock? Detail, string State)> pending,
        int decodeWidth,
        int generation,
        CancellationToken ct)
    {
        foreach (var (file, frame, detail, state) in pending)
        {
            if (ct.IsCancellationRequested || generation != _imagesGeneration) return;
            Bitmap? bitmap;
            try { bitmap = await ThumbnailCache.GetOrDecodeAsync(file, decodeWidth, ct); }
            catch (OperationCanceledException) { return; }
            if (ct.IsCancellationRequested || generation != _imagesGeneration) return;
            if (bitmap != null)
                frame.Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
            else if (detail != null)
                detail.Text = state + " · " + L.T("Images_Unreadable");
        }
    }

    internal static readonly DataFormat<string> ImageData = DataFormat.CreateStringApplicationFormat("textra-image");

    /// <summary>Row of an images/ folder: images can be dropped on it to move them there.</summary>
    private ListBoxItem FolderHeader(string sub, List<string> folders, double width)
    {
        var text = sub.Length == 0 ? "images" : "images/" + sub;
        var content = Ui.TextIcon("Section", text, "small muted");
        var item = new ListBoxItem { Content = content, Tag = "folder:" + sub, Focusable = false, Width = width, Padding = new Thickness(6, 8, 6, 2) };
        item.Classes.Add("folder");
        // a folder's row is not selected
        item.AddHandler(InputElement.PointerPressedEvent, (_, e) => { if (e.GetCurrentPoint(item).Properties.IsLeftButtonPressed) e.Handled = true; }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Avalonia.Automation.AutomationProperties.SetName(item, L.F("Images_FolderName", text.Replace("/", " › ")));
        ToolTip.SetTip(item, L.T("Images_DropHere"));
        var empty = sub.Length > 0 && !Directory.EnumerateFileSystemEntries(Path.Combine(shell.Session.ActiveManual!.Docs, "images", sub)).Any();
        item.ContextMenu = Ui.Menu(
            Ui.Entry(L.T("Images_NewFolderMenu"), "New", () => _ = shell.Try(() => NewImageFolder(sub))),
            Ui.Entry(L.T("Images_RenameFolderMenu"), "Rename", () => _ = shell.Try(() => RenameImageFolder(sub)), active: sub.Length > 0),
            Ui.Entry(L.T("Images_DeleteFolder"), "Delete", () => _ = shell.Try(async () =>
            {
                Directory.Delete(Path.Combine(shell.Session.ActiveManual!.Docs, "images", sub));
                FillImages();
                await Task.CompletedTask;
            }), active: empty));
        DragDrop.SetAllowDrop(item, true);
        void OnDragOver(object? _, DragEventArgs e)
        {
            e.DragEffects = e.DataTransfer.Contains(ImageData) ? DragDropEffects.Move : DragDropEffects.None;
            item.Classes.Set("target", e.DragEffects != DragDropEffects.None);
        }
        item.AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        item.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        item.AddHandler(DragDrop.DragLeaveEvent, (_, _) => item.Classes.Set("target", false));
        item.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            item.Classes.Set("target", false);
            if (e.DataTransfer.TryGetValue(ImageData) is { } path) await shell.Try(() => MoveImage(path, sub));
        });
        return item;
    }

    private MenuItem MoveTo(string path, string current, List<string> folders)
    {
        var move = new MenuItem { Header = L.T("Images_MoveToFolder"), Icon = Ui.Render("Section"), IsEnabled = folders.Count > 1 };
        foreach (var c in folders.Where(c => !c.Equals(current, StringComparison.OrdinalIgnoreCase)))
            move.Items.Add(Ui.Entry("images" + string.Concat(c.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(p => " › " + p)), null, () => _ = shell.Try(() => MoveImage(path, c))));
        return move;
    }

    private Avalonia.Input.PointerPressedEventArgs? _pressedImage;
    private Point _imageSource;

    private void DragImage(ListBoxItem item, string path)
    {
        item.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            _pressedImage = e.GetCurrentPoint(item).Properties.IsLeftButtonPressed ? e : null;
            _imageSource = e.GetPosition(item);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        item.AddHandler(InputElement.PointerReleasedEvent, (_, _) => _pressedImage = null, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        item.AddHandler(InputElement.PointerMovedEvent, async (_, e) =>
        {
            if (_pressedImage is not { } pressed || (e.GetPosition(item) - _imageSource) is var d && Math.Abs(d.X) + Math.Abs(d.Y) < 8) return;
            _pressedImage = null;
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(ImageData, path));
            await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Move | DragDropEffects.Copy);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>The image goes to shared/images/, where every manual of the project can use it; the links are updated.</summary>
    private async Task ShareImage(string path)
    {
        if (
            !await Dialogs.Confirm(
                shell,
                L.T("Images_ShareTitle"),
                L.F("Images_ShareConfirm", Path.GetFileName(path)),
                L.T("Images_ShareButton")
            )
        )
            return;
        await shell.Repository.ChangeFiles(() => Editing.ShareImage(shell.Session.ActiveManual!, path));
        shell.Report(L.F("Images_Shared", Path.GetFileName(path)));
    }

    /// <summary>Moves the image to another images/ folder with the same name; the links are updated.</summary>
    private async Task MoveImage(string path, string folder)
    {
        var name = Path.GetFileName(path);
        var target = folder.Length == 0 ? name : folder + "/" + name;
        if (("images/" + target).Equals(path, StringComparison.OrdinalIgnoreCase)) return;
        await shell.Repository.ChangeFiles(() => Editing.RenameImage(shell.Session.ActiveManual!, path, target));
        shell.Report(L.F("Images_Moved", name, folder));
    }

    /// <summary>Renames an images/ folder: each image moves with its links, also those in shared/.</summary>
    private async Task RenameImageFolder(string sub)
    {
        var r = await Dialogs.Ask(shell, L.T("Images_RenameFolder"), L.T("Images_RenameButton"), new Field(L.T("Images_NameInImages"), sub));
        if (r == null || r[0].Trim().Replace(Path.DirectorySeparatorChar, '/').Trim('/') is not { Length: > 0 } newName || newName == sub) return;
        if (newName.Split('/').Any(p => p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidOperationException(L.T("Images_InvalidFolderName"));
        var root = Path.Combine(shell.Session.ActiveManual!.Docs, "images");
        var source = Path.Combine(root, sub);
        if (Directory.Exists(Path.Combine(root, newName))) throw new InvalidOperationException(L.F("Images_FolderExists", newName));
        var manual = shell.Session.ActiveManual;
        await shell.Repository.ChangeFiles(() =>
        {
            foreach (var f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).ToList())
            {
                var path = Path.GetRelativePath(manual.Docs, f).Replace(Path.DirectorySeparatorChar, '/');
                Editing.RenameImage(manual, path, newName + "/" + Path.GetRelativePath(source, f).Replace(Path.DirectorySeparatorChar, '/'));
            }
            // folders left empty are removed; those empty from before are taken to the new place
            foreach (var d in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).Append(source))
                if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
            Directory.CreateDirectory(Path.Combine(root, newName));
        });
        shell.Report(L.F("Images_FolderRenamed", sub, newName));
    }

    private async Task NewImageFolder(string inside)
    {
        var r = await Dialogs.Ask(shell, L.T("Images_NewFolder"), L.T("Common_Create"), new Field(L.T("Images_FolderNameField"), ""));
        if (r == null || r[0].Trim() is not { Length: > 0 } name) return;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
            throw new InvalidOperationException(L.T("Images_InvalidFolderName"));
        Directory.CreateDirectory(Path.Combine(shell.Session.ActiveManual!.Docs, "images", inside, name));
        FillImages();
    }

    private async Task InsertExisting(string path)
    {
        if (shell.Session.TopicPath == null) return;
        var r = await Dialogs.Ask(shell, L.T("Images_InsertFigure"), L.T("Common_Insert"), new Field(L.T("Images_Caption"), shell.Session.ActiveManual!.ImageFigures.GetValueOrDefault(path)?[0].Caption ?? ""));
        if (r != null) await shell.Tools.Insert($"![{EditorTools.Escape(r[0].Trim())}]({shell.Session.ActiveManual!.Link(shell.Session.TopicPath, path).Replace(" ", "%20")})", false);
    }

    private async Task RenameImage(string path)
    {
        var r = await Dialogs.Ask(shell, L.T("Images_RenameOrMoveTitle"), L.T("Images_RenameButton"), new Field(L.T("Images_NameInImages"), path["images/".Length..]));
        if (r == null) return;
        await shell.Repository.ChangeFiles(() => Editing.RenameImage(shell.Session.ActiveManual!, path, r[0]));
        shell.Report(L.T("Images_Renamed"));
    }

    /// <summary>Topics that show or reference an image.</summary>
    internal async Task ShowUsages(string path)
    {
        if (shell.Session.ActiveManual == null) return;
        var usages = (from p in shell.Session.ActiveManual.Pages
                    from b in p.Blocks
                    from l in Manual.Links(b.Block)
                    where !Paths.IsExternal(l.Url ?? "") && Paths.Resolve(p.RelativePath, Uri.UnescapeDataString((l.Url ?? "").Split('#')[0])).Equals(path, StringComparison.OrdinalIgnoreCase)
                    select (p.Topic, b.Line, l.IsImage)).ToList();
        if (usages.Count == 0) { await Dialogs.Warn(shell, L.T("Images_Usages"), L.F("Images_NotUsed", path)); return; }
        var i = await Dialogs.Choose(shell, L.T("Images_Usages"), L.T("Common_Go"),
            usages.Select(u => new Option(u.Topic.Title, L.F(u.IsImage ? "Images_UsageFigure" : "Images_UsageReference", u.Line + 1))).ToList());
        if (i < 0) return;
        await shell.Session.OpenTopic(usages[i].Topic.RelativePath);
        await shell.ActiveEditor.GoToLine(usages[i].Line);
    }
}
