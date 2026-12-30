using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Textra.Engine;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    internal Func<string?>? SharedFolder { get; set; }
    private readonly bool _preview;
    private bool _showSnippets;
    private readonly Dictionary<(string Path, int Start), bool> _snippetOverrides = [];

    private void RefreshAllSnippets()
    {
        foreach (var slot in _realized)
            if (slot.Snippets != null)
                foreach (var update in slot.Snippets) update();
    }

    private Control Snippet(string path, int start)
    {
        var key = (path, start);
        var hostSlot = _realizingSlot;
        var content = new Border
        {
            Name = "SnippetPreview" + start, IsVisible = false, IsHitTestVisible = false,
            BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(14, 12)
        };
        content.Bind(Border.BorderBrushProperty, content.GetResourceObservable("Line"));
        var open = EditorControls.Tool("Shared" + start, Ui.TextIcon("External", path),
            L.Native("slash.shared.label"), () => Command?.Invoke("editShared", path));
        open.HorizontalAlignment = HorizontalAlignment.Left;
        var toggle = EditorControls.Tool("ToggleSnippet" + start, Ui.Render("Right"),
            Label("Toggle snippet preview", "Alternar vista del fragmento"), () =>
            {
                _snippetOverrides[key] = !content.IsVisible;
                RefreshAllSnippets();
            });
        var all = EditorControls.Tool("ToggleSnippets" + start, "", Label("Toggle all snippets in this editor",
            "Mostrar u ocultar todos los fragmentos en este editor"), () =>
        {
            _showSnippets = !_showSnippets;
            _snippetOverrides.Clear();
            RefreshAllSnippets();
        });
        foreach (var button in new[] { open, toggle, all })
            button.Bind(ForegroundProperty, button.GetResourceObservable(button == open ? "Ink" : "Muted"));
        var header = new DockPanel { Margin = new Thickness(4, 2) };
        DockPanel.SetDock(all, Dock.Right);
        header.Children.Add(all);
        header.Children.Add(toggle);
        header.Children.Add(open);
        var frame = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new(6),
            Child = new StackPanel { Children = { header, content } }
        };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("Line"));
        frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("Panel"));
        int revision = 0;
        async void Update()
        {
            bool show = _snippetOverrides.GetValueOrDefault(key, _showSnippets);
            all.Content = _showSnippets ? Label("Hide all", "Ocultar todos") : Label("Show all", "Mostrar todos");
            if (show == content.IsVisible) return;
            int request = ++revision;
            toggle.Content = Ui.Render(show ? "Down" : "Right");
            content.IsVisible = show;
            content.Child = null;
            if (!show) return;
            var folder = SharedFolder?.Invoke();
            if (folder != null && path == Path.GetFileName(path) && path.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var file = Path.Combine(folder, path);
                    var body = await Task.Run(() => SourceText.Analyze(Text.Read(file)).Body);
                    if (revision != request || (hostSlot != null && hostSlot.Snippets?.Contains(Update) != true)) return;
                    content.Child = RenderSnippet(body, folder);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // The shared file may have moved or been deleted since the topic was written.
                }
            }
            if (request == revision) content.Child = Badge(Label("Snippet unavailable", "Fragmento no disponible"));
        }
        if (hostSlot != null) (hostSlot.Snippets ??= []).Add(Update);
        Update();
        return frame;
    }

    internal Control RenderSnippet(string body, string folder, Uri? docsRoot = null)
    {
        // Keep source offsets, caret navigation, edits and history isolated from the host document.
        var source = new Uri(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar);
        var renderer = new NativeVisualEditor(true)
        {
            _size = _size, _context = _context, _variables = _variables, _references = _references,
            _language = _language, _folder = source, _root = docsRoot ?? source,
            InkBrush = InkBrush, MutedBrush = MutedBrush, LineBrush = LineBrush,
            RaisedBrush = RaisedBrush, PanelBrush = PanelBrush, AccentBrush = AccentBrush
        };
        renderer.Markdown = body;
        var doc = Markdig.Markdown.Parse(body, Pipeline);
        renderer.ReadMarkers(doc);
        var page = renderer.RenderAllToStackPanel(doc);
        var note = new TextBlock { Text = Label("Read-only preview", "Vista de solo lectura"), FontSize = 12 };
        note.Bind(TextBlock.ForegroundProperty, note.GetResourceObservable("Muted"));
        page.Children.Insert(0, note);
        page.Margin = default;
        foreach (var control in page.GetVisualDescendants().OfType<Control>())
        {
            control.Focusable = false;
            if (control is TextBox input) input.IsReadOnly = true;
        }
        return page;
    }
}
