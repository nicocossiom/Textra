using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Markdig;
using Markdig.Extensions.CustomContainers;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.App;

/// <summary>
/// A small page from the topic's Markdown: headings, paragraphs, lists, tables and the real figures. It is drawn
/// at page size and scaled down, so it looks like what the editor shows. Only what fits on the first screen.
/// </summary>
internal static class Thumbnail
{
    public const double PageWidth = 640;
    public const double PageHeight = 820;
    private const int MaxBlocks = 24;

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    /// <summary>The page scaled down to the given width.</summary>
    public static Control Page(string markdown, Func<string, Bitmap?> image, double width)
    {
        var stack = new StackPanel { Spacing = 12 };
        var count = 0;
        foreach (var block in Markdown.Parse(markdown, Pipeline))
        {
            if (Block(block, image) is { } c) stack.Children.Add(c);
            if (++count >= MaxBlocks) break;
        }
        var page = new Border
        {
            Width = PageWidth, Height = PageHeight, Padding = new Thickness(52, 44), ClipToBounds = true, Child = stack,
        };
        page.Bind(Border.BackgroundProperty, page.GetResourceObservable("Canvas"));
        return new Viewbox { Width = width, Height = width * PageHeight / PageWidth, Stretch = Stretch.Uniform, Child = page };
    }

    private static Control? Block(Block b, Func<string, Bitmap?> image) => b switch
    {
        HeadingBlock h => Text(h.Inline, h.Level switch { 1 => 34, 2 => 26, 3 => 21, _ => 18 }, FontWeight.Bold, new Thickness(0, h.Level == 1 ? 0 : 8, 0, 0)),
        ParagraphBlock p when ImageOnly(p) is { } url => Figure(image(url)),
        ParagraphBlock p => Text(p.Inline, 16, FontWeight.Normal, default),
        ListBlock l => List(l, image),
        Table t => Table(t),
        QuoteBlock q => Box(q, image, "Accent", left: true),
        CustomContainer c => Box(c, image, "Line", left: false),
        FencedCodeBlock or CodeBlock => Code((LeafBlock)b),
        ThematicBreakBlock => Rule(),
        _ => null,
    };

    private static string? ImageOnly(ParagraphBlock p)
    {
        var links = p.Inline?.Where(i => i is not LineBreakInline && !(i is LiteralInline l && l.Content.IsEmptyOrWhitespace())).ToList();
        return links is [LinkInline { IsImage: true } img] ? img.Url : null;
    }

    private static Control? Figure(Bitmap? map) => map == null ? null : new Image
    {
        Source = map, Stretch = Stretch.Uniform, MaxHeight = 300, HorizontalAlignment = HorizontalAlignment.Left,
    };

    private static TextBlock Text(ContainerInline? inlines, double size, FontWeight weight, Thickness margin)
    {
        var t = new TextBlock { FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap, Margin = margin, LineHeight = size * 1.45 };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("Ink"));
        if (inlines != null) Chunks(inlines, t.Inlines!, t, false, false);
        return t;
    }

    private static void Chunks(ContainerInline parent, InlineCollection output, TextBlock t, bool bold, bool italic)
    {
        foreach (var i in parent)
        {
            switch (i)
            {
                case LiteralInline l:
                    output.Add(TextRun(l.Content.ToString(), bold, italic));
                    break;
                case CodeInline c:
                    var code = TextRun(c.Content, bold, italic);
                    code.FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");
                    output.Add(code);
                    break;
                case EmphasisInline e:
                    Chunks(e, output, t, bold || e.DelimiterCount >= 2, italic || e.DelimiterCount == 1);
                    break;
                case LinkInline { IsImage: true }:
                    break;
                case LinkInline link:
                    var before = output.Count;
                    Chunks(link, output, t, bold, italic);
                    foreach (var r in output.Skip(before).OfType<Run>())
                    {
                        r.TextDecorations = TextDecorations.Underline;
                        r.Bind(TextElement.ForegroundProperty, t.GetResourceObservable("Accent"));
                    }
                    break;
                case LineBreakInline:
                    output.Add(new Run(" "));
                    break;
                case ContainerInline other:
                    Chunks(other, output, t, bold, italic);
                    break;
            }
        }
    }

    /// <summary>A run of text; without bold or italic it inherits the block's (headings are already bold).</summary>
    private static Run TextRun(string text, bool bold, bool italic)
    {
        var r = new Run(text);
        if (bold) r.FontWeight = FontWeight.Bold;
        if (italic) r.FontStyle = FontStyle.Italic;
        return r;
    }

    private static Control List(ListBlock l, Func<string, Bitmap?> image)
    {
        var stack = new StackPanel { Spacing = 6, Margin = new Thickness(8, 0, 0, 0) };
        var n = int.TryParse(l.OrderedStart, out var start) ? start : 1;
        foreach (var element in l.OfType<ListItemBlock>().Take(8))
        {
            var row = new DockPanel();
            var mark = new TextBlock { Text = l.IsOrdered ? $"{n++}." : "•", FontSize = 16, Width = 26, LineHeight = 23 };
            mark.Bind(TextBlock.ForegroundProperty, mark.GetResourceObservable("Ink"));
            DockPanel.SetDock(mark, Dock.Left);
            row.Children.Add(mark);
            var inside = new StackPanel { Spacing = 6 };
            foreach (var child in element.Take(3))
                if (Block(child, image) is { } c) inside.Children.Add(c);
            row.Children.Add(inside);
            stack.Children.Add(row);
        }
        return stack;
    }

    private static Control Table(Table t)
    {
        var rows = t.OfType<TableRow>().Take(8).ToList();
        var columns = Math.Max(1, rows.Max(f => f.Count));
        var grid = new Grid();
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(c == 0 && columns > 1 ? GridLength.Auto : GridLength.Star));
        for (var f = 0; f < rows.Count; f++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < rows[f].Count && c < columns; c++)
            {
                var cell = (TableCell)rows[f][c];
                var text = Text((cell.FirstOrDefault() as ParagraphBlock)?.Inline, 14, rows[f].IsHeader ? FontWeight.Bold : FontWeight.Normal, default);
                text.LineHeight = 20;
                text.MaxHeight = 60;
                var border = new Border { Child = text, Padding = new Thickness(10, 7), BorderThickness = new Thickness(0, 0, 0, 1) };
                border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("Line"));
                if (rows[f].IsHeader) border.Bind(Border.BackgroundProperty, border.GetResourceObservable("Raised"));
                Grid.SetRow(border, f);
                Grid.SetColumn(border, c);
                grid.Children.Add(border);
            }
        }
        var frame = new Border { Child = grid, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), ClipToBounds = true };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("Line"));
        return frame;
    }

    private static Control Box(ContainerBlock c, Func<string, Bitmap?> image, string color, bool left)
    {
        var stack = new StackPanel { Spacing = 8 };
        foreach (var child in c.Take(4))
            if (Block(child, image) is { } h) stack.Children.Add(h);
        var box = new Border
        {
            Child = stack, Padding = new Thickness(14, 10),
            BorderThickness = left ? new Thickness(3, 0, 0, 0) : new Thickness(1),
            CornerRadius = left ? default : new CornerRadius(6),
        };
        box.Bind(Border.BorderBrushProperty, box.GetResourceObservable(color));
        box.Bind(Border.BackgroundProperty, box.GetResourceObservable("Raised"));
        return box;
    }

    private static Control Code(LeafBlock b)
    {
        var lines = b.Lines.Lines?.Take(Math.Min(b.Lines.Count, 8)).Select(l => l.Slice.ToString()) ?? [];
        var t = new TextBlock { Text = string.Join('\n', lines), FontSize = 13, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace") };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("Ink"));
        var box = new Border { Child = t, Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(4) };
        box.Bind(Border.BackgroundProperty, box.GetResourceObservable("Raised"));
        return box;
    }

    private static Control Rule()
    {
        var r = new Border { Height = 1, Margin = new Thickness(0, 6) };
        r.Bind(Border.BackgroundProperty, r.GetResourceObservable("Line"));
        return r;
    }
}
