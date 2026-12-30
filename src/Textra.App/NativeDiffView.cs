using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;
using Textra.Engine;

namespace Textra.App;

internal sealed record DiffItem(string Id, string Label, string? Title, bool Pressed, bool Disabled);
internal sealed record DiffState(DiffItem[] Items, string Count, string? Added, string? Removed, int Request, bool Source = false, bool Split = false);
internal sealed record Comparison(string Name, string Before, string After, string Html, bool Conflict = false);

internal interface IDiffView
{
    Control Control { get; }
    event Action<DiffState>? Message;
    Task Command(string id);
    Task Display(Comparison page, int request);
}

// The engine owns the revision-aware markup. Parse it as inert data and realize only visible rows.
internal sealed class NativeDiffView : IDiffView, IDisposable
{
    private sealed record Row(bool Changed, Func<Control> Build);
    private readonly ListBox _list = new()
    {
        BorderThickness = default, Background = Brushes.Transparent,
        ItemTemplate = new FuncDataTemplate<Row>((row, _) => row?.Build())
    };
    public Control Control => _list;
    public event Action<DiffState>? Message;
    private readonly List<int> _changes = [];
    private readonly HashSet<int> _expanded = [];
    private int _fold;
    private IHtmlDocument? _doc;
    private SideBySideDiffModel? _lines;
    private int _request, _position, _added, _removed;
    private bool _source, _split, _whole, _disposed;
    private string? _conflict;
    private bool HasViews => _doc?.GetElementById("rendered-view")?.GetAttribute("data-mode") == "visual";

    public NativeDiffView()
    {
        _list.ContainerPrepared += (_, e) =>
        {
            if (e.Container is ListBoxItem item)
            {
                item.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                item.Padding = new Thickness(4, 0);
                item.MinHeight = 0;
            }
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        _list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.N || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
            _ = Command(e.KeyModifiers == KeyModifiers.Shift ? "previous" : "next");
            e.Handled = true;
        };
    }

    public async Task Display(Comparison page, int request)
    {
        _request = request;
        var (doc, lines) = await Task.Run(() =>
        {
            var parsed = new HtmlParser().ParseDocument(page.Html);
            var model = parsed.GetElementById("rendered-view") == null ? null :
                new SideBySideDiffBuilder(new DiffPlex.Differ()).BuildDiffModel(page.Before, page.After, false);
            return (parsed, model);
        });
        if (_disposed || request != _request) { doc.Dispose(); return; }
        _doc?.Dispose();
        _doc = doc;
        _lines = lines;
        _conflict = page.Conflict ? page.After : null;
        _source = !HasViews && lines != null;
        _whole = page.Before == page.After;
        _added = lines?.NewText.Lines.Count(l => l.Type is ChangeType.Inserted or ChangeType.Modified) ?? 0;
        _removed = lines?.OldText.Lines.Count(l => l.Type is ChangeType.Deleted or ChangeType.Modified) ?? 0;
        Rebuild();
    }

    public Task Command(string id)
    {
        switch (id)
        {
            case "next": case "previous":
                if (_changes.Count == 0) break;
                _position = _position < 0 ? (id == "next" ? 0 : _changes.Count - 1)
                    : (_position + (id == "next" ? 1 : -1) + _changes.Count) % _changes.Count;
                _list.SelectedIndex = _changes[_position];
                _list.ScrollIntoView(_list.SelectedIndex);
                Report();
                break;
            case "split": _split = !_split; Rebuild(); break;
            case "source": case "rendered": _source = id == "source"; Rebuild(); break;
            case "whole-topic": case "only-changes": _whole = id == "whole-topic"; Rebuild(); break;
        }
        return Task.CompletedTask;
    }

    private void Report()
    {
        var count = _changes.Count;
        var items = new List<DiffItem>();
        void Add(string id, string label, bool active = false, bool disabled = false) =>
            items.Add(new(id, Diff.Label(label), null, active, disabled));
        if (_lines != null)
        {
            Add("previous", "PreviousTip", disabled: count == 0);
            Add("next", "NextTip", disabled: count == 0);
            if (HasViews) { Add("rendered", "RenderedTip", !_source); Add("source", "SourceTip", _source); }
            Add("only-changes", "OnlyChanges", !_whole);
            Add("whole-topic", "WholeTopic", _whole);
        }
        var summary = _position < 0 ? Diff.ChangeCount(count)
            : Diff.Label("Position", _position + 1, count);
        Message?.Invoke(new(items.ToArray(), summary, _lines != null ? "+" + _added : null,
            _lines != null ? "−" + _removed : null, _request, _source, _split));
    }

    private void Rebuild(bool reset = true)
    {
        if (reset) _expanded.Clear();
        _fold = 0;
        _changes.Clear();
        _position = -1;
        var rows = new List<Row>();
        if (_split && _lines != null)
            rows.Add(new(false, () => Pair(Text(Diff.Label("Before")), Text(Diff.Label("After")))));
        if (_conflict != null)
        {
            var side = 0;
            foreach (var line in _conflict.Split('\n'))
            {
                if (line.StartsWith("<<<<<<<")) side = -1;
                if (line.StartsWith("=======")) side = 1;
                var color = side;
                rows.Add(new(false, () => Tint(Text(line, true), color)));
                if (line.StartsWith(">>>>>>>")) side = 0;
            }
        }
        else if (_source && _lines != null) Source(rows, _lines);
        else if (_doc?.Body is { } body)
        {
            var root = _doc.GetElementById("rendered-view") ?? body;
            foreach (var element in root.Children)
            {
                if (element is IHtmlTemplateElement) continue;
                if (element.ClassList.Contains("unchanged-run"))
                {
                    if (Fold(rows, element.QuerySelector(".folded")?.TextContent ?? "…")) continue;
                    foreach (var block in element.Children.Where(c => c.ClassList.Contains("unchanged")))
                        rows.Add(new(false, () => Visual(block)));
                }
                else
                {
                    bool changed = element.ClassName is "added" or "removed" or "changed";
                    var revert = changed && int.TryParse(element.GetAttribute("data-first"), out int first) &&
                        int.TryParse(element.GetAttribute("data-last"), out int last)
                        ? RevertLine?.Invoke(first, last, element.ClassName == "removed") : null;
                    rows.Add(new(changed, () => WithRevert(Visual(element), revert)));
                }
            }
            if (rows.Count == 0) rows.Add(new(false, () => Text(root.TextContent)));
        }
        for (int i = 0; i < rows.Count; i++)
            if (rows[i].Changed && (!_source || i == 0 || !rows[i-1].Changed)) _changes.Add(i);
        _list.SelectedIndex = -1;
        _list.ItemsSource = rows;
        if (reset && rows.Count > 0) _list.ScrollIntoView(0);
        Report();
    }

    private bool Fold(List<Row> rows, string label)
    {
        int index = _fold++;
        if (_whole || _expanded.Contains(index)) return false;
        rows.Add(new(false, () =>
        {
            var button = new Button { Content = label };
            button.Click += (_, _) => { _expanded.Add(index); Rebuild(false); };
            return button;
        }));
        return true;
    }

    internal Func<int, int, bool, Action?>? RevertLine { get; set; }

    private static Control WithRevert(Control content, Action? revert)
    {
        if (revert == null) return content;
        var panel = new DockPanel();
        var button = Ui.Button("Restore", L.T("Git_DiscardPart"), revert);
        button.Name = "DiscardDiffHunk";
        button.Opacity = 0;
        panel.PointerEntered += (_, _) => button.Opacity = 1;
        panel.PointerExited += (_, _) => button.Opacity = button.IsFocused ? 1 : 0;
        button.GotFocus += (_, _) => button.Opacity = 1;
        button.LostFocus += (_, _) => button.Opacity = panel.IsPointerOver ? 1 : 0;
        DockPanel.SetDock(button, Dock.Right);
        panel.Children.Add(button);
        panel.Children.Add(content);
        return panel;
    }

    private void Source(List<Row> rows, SideBySideDiffModel model)
    {
        var old = model.OldText.Lines;
        var current = model.NewText.Lines;
        for (int i = 0; i < old.Count; i++)
        {
            var a = old[i];
            var b = current[i];
            bool changed = a.Type != ChangeType.Unchanged;
            if (!_whole && !changed)
            {
                int end = i;
                while (end < old.Count && old[end].Type == ChangeType.Unchanged) end++;
                int start = i == 0 ? i : i + 3;
                int stop = end == old.Count ? end : end - 3;
                int hidden = stop - start;
                for (; i < end; i++)
                {
                    if (i == start && hidden > 0 && Fold(rows, Diff.UnchangedLines(hidden)))
                    { i = stop - 1; continue; }
                    var left = old[i];
                    var right = current[i];
                    rows.Add(new(false, () => _split ? Pair(Line(left, 0), Line(right, 0)) : Line(right, 0)));
                }
                i--;
                continue;
            }
            int line = (b.Position ?? a.Position ?? 0) - 1;
            var revert = changed ? RevertLine?.Invoke(line, line, b.Position == null) : null;
            if (_split) rows.Add(new(changed, () => WithRevert(Pair(Line(a, changed ? -1 : 0), Line(b, changed ? 1 : 0)), revert)));
            else
            {
                if (changed && a.Position != null) rows.Add(new(true, () => WithRevert(Line(a, -1), revert)));
                if (b.Position != null) rows.Add(new(changed, () => WithRevert(Line(b, changed ? 1 : 0), revert)));
            }
        }
    }

    private static Control Line(DiffPiece line, int side)
    {
        if (line.Position == null) return new Border();
        var gutter = Text($"{line.Position,4} {(side < 0 ? "−" : side > 0 ? "+" : " ")}  ", true);
        gutter.Opacity = 0.65;
        gutter.TextWrapping = TextWrapping.NoWrap;
        var text = Text("", true);
        if (line.SubPieces.Count == 0) text.Inlines!.Add(new Run(line.Text));
        else foreach (var piece in line.SubPieces)
            text.Inlines!.Add(new Run(piece.Text) { Background = piece.Type == ChangeType.Unchanged ? null : Shade(side, 85) });
        var row = new DockPanel();
        DockPanel.SetDock(gutter, Dock.Left);
        row.Children.AddRange([gutter, text]);
        return Tint(row, side);
    }
    private static SelectableTextBlock Text(string value, bool code = false)
    {
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        if (code) text.FontFamily = new FontFamily("Consolas");
        text.Inlines!.Add(new Run(value));
        return text;
    }

    private static IBrush Shade(int side, byte alpha) => new SolidColorBrush(side < 0
        ? Color.FromArgb(alpha, 230, 75, 75) : Color.FromArgb(alpha, 40, 175, 100));

    private static Control Tint(Control content, int side) => new Border
    {
        Child = content, Background = side == 0 ? null : Shade(side, 32),
        BorderBrush = side == 0 ? null : Shade(side, 220), BorderThickness = new Thickness(3, 0, 0, 0),
        Padding = new Thickness(8, 2)
    };

    private static Grid Pair(Control left, Control right)
    {
        var grid = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 10 };
        Grid.SetColumn(right, 1);
        grid.Children.AddRange([left, right]);
        return grid;
    }

    private Control Visual(IElement block)
    {
        var side = block.ClassName switch { "removed" => -1, "added" => 1, _ => 0 };
        if (!_split || _lines == null) return Tint(Content(block), side);
        if (block.NextElementSibling is IHtmlTemplateElement template && template.Content.Children.Length == 2)
            return Pair(Tint(Content(template.Content.Children[0]), -1), Tint(Content(template.Content.Children[1]), 1));
        return Pair(side > 0 ? new Border() : Tint(Content(block, -1), side),
                    side < 0 ? new Border() : Tint(Content(block, 1), side));
    }

    internal static Control RenderFragment(string markdown, string? folder)
    {
        var baseTag = Uri.TryCreate(folder, UriKind.Absolute, out var uri) && uri.IsFile && !uri.IsUnc
            ? $"<base href=\"{System.Net.WebUtility.HtmlEncode(uri.AbsoluteUri)}\">" : "";
        using var doc = new HtmlParser().ParseDocument(baseTag + Textra.Engine.Html.Fragment(markdown));
        var preview = Content(doc.Body!);
        return preview is StackPanel { Children.Count: 0 } ? Text(markdown, true) : preview;
    }

    private static Control Content(IElement block, int side = 0)
    {
        var panel = new StackPanel { Spacing = 4 };
        var text = Text("");
        void Flush()
        {
            if (text.Inlines!.Count > 1) panel.Children.Add(text);
            text = Text("");
        }
        void Visit(INode node, int mark = 0, bool bold = false, bool italic = false, bool code = false, int depth = 0, bool link = false)
        {
            if (depth > 64) return;
            if (node is IText data)
            {
                if (!code && text.Inlines!.Count == 1 && string.IsNullOrWhiteSpace(data.Data)) return;
                var run = new Run(data.Data) { FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
                    FontStyle = italic ? FontStyle.Italic : FontStyle.Normal };
                if (code) run.FontFamily = new FontFamily("Consolas");
                if (mark != 0) run.Background = Shade(mark, 80);
                if (link) run.TextDecorations = TextDecorations.Underline;
                if (mark < 0) run.TextDecorations = TextDecorations.Strikethrough;
                text.Inlines!.Add(run);
                return;
            }
            if (node is not IElement el) return;
            var tag = el.LocalName;
            if (tag is "script" or "style" or "template" || tag == "ins" && side < 0 || tag == "del" && side > 0) return;
            if (tag == "img") { Flush(); panel.Children.Add(Picture(el)); return; }
            if (tag == "br") { text.Inlines!.Add(new LineBreak()); return; }
            bool section = tag is "p" or "li" or "tr" or "pre" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
            if (section) Flush();
            if (tag == "li") text.Inlines!.Add(new Run("•  "));
            if (tag is "td" or "th" && el.PreviousElementSibling != null) text.Inlines!.Add(new Run("   │   "));
            if (tag is "h1" or "h2" or "h3") { text.FontSize = tag == "h1" ? 24 : 19; bold = true; }
            foreach (var child in el.ChildNodes)
                Visit(child, tag == "ins" ? 1 : tag == "del" ? -1 : mark, bold || tag is "strong" or "b" or "th",
                    italic || tag is "em" or "i", code || tag is "pre" or "code", depth + 1, link || tag == "a");
            if (section) Flush();
        }
        Visit(block);
        Flush();
        return panel;
    }

    private static Control Picture(IElement el)
    {
        var src = el.GetAttribute("src") ?? "";
        var alt = el.GetAttribute("alt") ?? "…";
        try
        {
            byte[] data;
            bool svg;
            var comma = src.IndexOf(',');
            if (src.StartsWith("data:image/") && comma > 0 && src[..comma].EndsWith(";base64"))
            {
                svg = src.StartsWith("data:image/svg");
                data = Convert.FromBase64String(src[(comma + 1)..]);
            }
            else
            {
                var basePath = el.Owner?.QuerySelector("base")?.GetAttribute("href");
                if (!Uri.TryCreate(basePath, UriKind.Absolute, out var folder) || !folder.IsFile ||
                    !Uri.TryCreate(folder, src, out var url) || !url.IsFile || url.IsUnc ||
                    !DiffImages.IsImage(url.LocalPath) || !File.Exists(url.LocalPath)) return Text(alt);
                data = File.ReadAllBytes(url.LocalPath);
                svg = url.LocalPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
            }
            using var stream = new MemoryStream(data);
            var bitmap = svg ? VectorImages.RasterizeToBitmap(System.Text.Encoding.UTF8.GetString(data), 1).Bitmap
                : Bitmap.DecodeToWidth(stream, 960);
            var image = new Image { Source = bitmap, MaxHeight = 420, Stretch = Stretch.Uniform };
            image.DetachedFromVisualTree += (_, _) => bitmap.Dispose();
            return image;
        }
        catch (Exception) { return Text(alt); }
    }

    public void Dispose()
    {
        _disposed = true;
        _list.ItemsSource = null;
        _doc?.Dispose();
        _lines = null;
    }
}
