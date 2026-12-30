using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Markdig.Extensions.Alerts;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.Engine;

/// <summary>Static HTML help: works opened from disk and inside WebView2.</summary>
public static class Html
{
    private static readonly ConcurrentDictionary<string, string> ResourceCache = new(StringComparer.Ordinal);
    private static readonly byte[] LogoBytes = ProjectTemplate.Binary("textra-logo.png");
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    // Track last written content hashes per preview output file to skip redundant NTFS writes.
    private const int MaxWrittenHashEntries = 2048;
    private static readonly ConcurrentDictionary<string, (ulong Hash, long WriteTicks)> WrittenPreviewFiles = new(StringComparer.OrdinalIgnoreCase);

    private static string E(string s) => WebUtility.HtmlEncode(s);

    private static ulong ContentHash(string text)
    {
        ulong hash = 14695981039346656037UL;
        for (var i = 0; i < text.Length; i++)
        {
            hash ^= text[i];
            hash *= 1099511628211UL;
        }
        return hash;
    }

    private static void WriteTextIfChanged(string path, string content, bool incremental)
    {
        if (incremental)
        {
            var hash = ContentHash(content);
            if (WrittenPreviewFiles.TryGetValue(path, out var prev)
                && prev.Hash == hash
                && File.Exists(path)
                && File.GetLastWriteTimeUtc(path).Ticks == prev.WriteTicks)
                return;
            File.WriteAllText(path, content);
            if (WrittenPreviewFiles.Count >= MaxWrittenHashEntries) WrittenPreviewFiles.Clear();
            WrittenPreviewFiles[path] = (hash, File.GetLastWriteTimeUtc(path).Ticks);
            return;
        }
        File.WriteAllText(path, content);
    }

    private static void WriteBytesIfChanged(string path, byte[] bytes, bool incremental)
    {
        if (incremental && File.Exists(path) && new FileInfo(path).Length == bytes.Length)
            return;
        File.WriteAllBytes(path, bytes);
    }

    private sealed class Paragraphs(Manual m, ManualWords w) : Markdig.Renderers.Html.ParagraphRenderer
    {
        protected override void Write(HtmlRenderer r, ParagraphBlock p)
        {
            if (!m.BlockFigure.TryGetValue(p, out var f)) { base.Write(r, p); return; }
            r.EnsureLine();
            r.Write($"<figure class=\"figure\" id=\"{f.Anchor}\"");
            r.WriteAttributes(p);
            r.Write(">");
            r.Write(Manual.ImageOnly(p)!);
            r.Write($"<figcaption><b>{w.Figure} {f.Number}:</b> {E(f.Caption)}</figcaption></figure>");
            r.WriteLine();
        }
    }

    /// <summary>Mermaid diagrams as SVG inside the page; other code blocks, as usual.</summary>
    private sealed class Diagram(Manual? m, ManualWords w) : HtmlObjectRenderer<CodeBlock>
    {
        protected override void Write(HtmlRenderer r, CodeBlock c)
        {
            if (c is not FencedCodeBlock f || !Diagrams.IsDiagram(f))
            {
                ((Markdig.Renderers.IMarkdownObjectRenderer)r.ObjectRenderers.OfType<CodeBlockRenderer>().First()).Write(r, c);
                return;
            }
            var figure = m != null && m.BlockFigure.TryGetValue(f, out var x) ? x : null;
            var (svg, error) = Diagrams.Draw(Diagrams.Code(f));
            // of the block's attributes only the preview's line matters, not the class "language-mermaid"
            var n = f.TryGetAttributes()?.Properties?.FirstOrDefault(p => p.Key == "data-line").Value;
            var line = n != null ? $" data-line=\"{n}\"" : "";
            r.EnsureLine();
            if (error != null)
            {
                r.Write($"<div class=\"diagram error\"{line}>");
                r.Write($"<p class=\"callout-title\">{w.DiagramWithErrors}</p><p>{E(error.Line > 0 ? string.Format(w.LineOf, error.Line) : "")}{E(error.Message)}</p><pre><code>{E(Diagrams.Code(f))}</code></pre></div>");
            }
            else if (figure != null)
            {
                r.Write($"<figure class=\"figure diagram\" id=\"{figure.Anchor}\"{line}>");
                r.Write(svg!).Write($"<figcaption><b>{w.Figure} {figure.Number}:</b> {E(figure.Caption)}</figcaption></figure>");
            }
            else r.Write($"<div class=\"diagram\"{line}>").Write(svg!).Write("</div>");
            r.WriteLine();
        }
    }

    /// <summary>
    /// Loose Markdown rendered as in the help (callouts with their title), without the manual's numbering or links. The
    /// callout titles are in <paramref name="language"/> or, without it, in the UI language.
    /// </summary>
    public static string Fragment(string md, string? language = null, Func<string, string>? imageUrl = null)
    {
        var w = language == null ? ManualWords.Ui : ManualWords.For(language);
        var output = new StringWriter();
        var r = new HtmlRenderer(output);
        Manual.Pipeline.Setup(r);
        r.ObjectRenderers.RemoveAll(x => x is AlertBlockRenderer);
        r.ObjectRenderers.Insert(0, new Notes(w));
        r.ObjectRenderers.Insert(0, new Diagram(null, w));
        var document = Markdig.Markdown.Parse(md, Manual.Pipeline);
        if (imageUrl != null)
            foreach (var link in Manual.Links(document).Where(l => l.IsImage && l.Url != null))
                link.Url = imageUrl(link.Url!);
        r.Render(document);
        return output.ToString();
    }

    /// <summary>Links to a topic that is not published are written as their text.</summary>
    private sealed class Links(HashSet<LinkInline> plain, Manual manual, string? previewPath)
        : Markdig.Renderers.Html.Inlines.LinkInlineRenderer
    {
        private int _images;

        protected override void Write(HtmlRenderer r, LinkInline link)
        {
            if (plain.Contains(link)) { r.WriteChildren(link); return; }
            // Let Chromium defer off-screen screenshots in the live preview. Leave the first
            // image eager and preserve any explicit loading policy and the shared Markdown tree.
            if (previewPath == null || !link.IsImage || ++_images == 1 ||
                link.GetAttributes().Properties?.Any(a => a.Key == "loading") == true)
            {
                base.Write(r, link);
                return;
            }
            var attributes = link.GetAttributes();
            // Reserve the aspect ratio before the browser decides which images are near the viewport.
            var size = attributes.Properties?.Any(a => a.Key is "width" or "height") == true
                ? null : PreviewSize(manual, previewPath, link.Url);
            attributes.AddProperty("loading", "lazy");
            if (size is { } dimensions)
            {
                attributes.AddProperty("width", dimensions.Width.ToString());
                attributes.AddProperty("height", dimensions.Height.ToString());
            }
            try { base.Write(r, link); }
            finally
            {
                attributes.Properties?.RemoveAll(a => a.Key == "loading" || (size != null && a.Key is "width" or "height"));
            }
        }

        private static (int Width, int Height)? PreviewSize(Manual manual, string page, string? url)
        {
            if (string.IsNullOrEmpty(url) || Paths.IsExternal(url)) return null;
            var target = Paths.Resolve(page, Uri.UnescapeDataString(url));
            if (target.StartsWith("../", StringComparison.Ordinal) || target.Contains(':') || !Manual.IsImage(target)) return null;
            try
            {
                return HelpAndManual.ImageSize(manual.FilePath(target)) is { Width: > 0, Height: > 0 } size ? size : null;
            }
            catch (Exception e) when (e is UnauthorizedAccessException or ArgumentException or OverflowException) { return null; }
        }
    }

    /// <summary>Tables with merged cells (<c>&lt;</c> and <c>^</c>); the others, as usual.</summary>
    private sealed class MergedTables : HtmlObjectRenderer<Markdig.Extensions.Tables.Table>
    {
        protected override void Write(HtmlRenderer r, Markdig.Extensions.Tables.Table t)
        {
            if (!Tables.HasMerges(t))
            {
                (
                    (Markdig.Renderers.IMarkdownObjectRenderer)
                        r
                            .ObjectRenderers.OfType<Markdig.Extensions.Tables.HtmlTableRenderer>()
                            .First()
                ).Write(r, t);
                return;
            }
            var rows = t.OfType<Markdig.Extensions.Tables.TableRow>().ToList();
            var layout = Tables.Layout(t);
            r.EnsureLine();
            r.Write("<table class=\"merged\"").WriteAttributes(t).WriteLine(">");
            var inHeader = false;
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].IsHeader != inHeader || i == 0)
                {
                    if (i > 0)
                        r.WriteLine(inHeader ? "</thead>" : "</tbody>");
                    inHeader = rows[i].IsHeader;
                    r.WriteLine(inHeader ? "<thead>" : "<tbody>");
                }
                r.Write("<tr>");
                foreach (var span in layout[i])
                {
                    var tag = inHeader ? "th" : "td";
                    var align =
                        span.Column < t.ColumnDefinitions.Count
                            ? t.ColumnDefinitions[span.Column].Alignment
                            : null;
                    r.Write($"<{tag}");
                    if (span.Columns > 1)
                        r.Write($" colspan=\"{span.Columns}\"");
                    if (span.Rows > 1)
                        r.Write($" rowspan=\"{span.Rows}\"");
                    if (align != null)
                        r.Write($" style=\"text-align: {align.ToString()!.ToLowerInvariant()}\"");
                    r.Write(">");
                    if (span.Cell != null)
                    {
                        var implicitParagraph = r.ImplicitParagraph;
                        r.ImplicitParagraph = true;
                        r.Write(span.Cell);
                        r.ImplicitParagraph = implicitParagraph;
                    }
                    r.Write($"</{tag}>");
                }
                r.WriteLine("</tr>");
            }
            if (rows.Count > 0)
                r.WriteLine(inHeader ? "</thead>" : "</tbody>");
            r.WriteLine("</table>");
        }
    }

    private sealed class Notes(ManualWords w) : HtmlObjectRenderer<AlertBlock>
    {
        protected override void Write(HtmlRenderer r, AlertBlock a)
        {
            var type = a.Kind.ToString();
            var c = a as Callout;
            var title = c is { Title.Length: > 0 } ? System.Net.WebUtility.HtmlEncode(c.Title) : w.Callout(type);
            // a callout that folds is a <details>: closed or open when the page opens
            var folds = c?.Fold != null;
            r.EnsureLine();
            r.Write($"<{(folds ? "details" : "div")} class=\"callout {type.ToLowerInvariant()}\"");
            if (c?.Fold == '+') r.Write(" open");
            var line = a.TryGetAttributes()?.Properties?.FirstOrDefault(x => x.Key == "data-line").Value;
            if (line != null) r.Write($" data-line=\"{line}\"");
            r.WriteLine(folds ? $"><summary class=\"callout-title\">{title}</summary>" : $"><p class=\"callout-title\">{title}</p>");
            // the marker's line read alone leaves an empty paragraph
            foreach (var child in a)
                if (child is not ParagraphBlock { Inline.FirstChild: null }) r.Write(child);
            r.WriteLine(folds ? "</details>" : "</div>");
        }
    }

    /// <summary>
    /// HTML body of a page: numbered figures, resolved references and links to .html. The page's tree is changed while
    /// rendering and left as it was: two renderings at once cannot share it.
    /// </summary>
    /// <param name="site">
    /// For the help's pages: links and images go to where they are in the help (what comes from shared/ is under
    /// _shared/). Without it (a topic's preview) they keep their paths on disk.
    /// </param>
    public static string Body(Manual m, Page p, bool withLines = false, bool site = false)
    {
        var sb = new StringBuilder();
        var plain = new HashSet<LinkInline>();
        var renderer = CreateBodyRenderer(m, ManualWords.For(m.Config.Language), plain, new StringWriter(sb), previewPath: withLines && !site ? p.RelativePath : null);
        lock (p) return RenderBody(m, p, withLines, site, renderer, sb, plain);
    }

    private static HtmlRenderer CreateBodyRenderer(Manual m, ManualWords w, HashSet<LinkInline> plain, TextWriter output, string? previewPath = null)
    {
        var r = new HtmlRenderer(output);
        Manual.Pipeline.Setup(r);
        r.ObjectRenderers.RemoveAll(x => x is Markdig.Renderers.Html.ParagraphRenderer or AlertBlockRenderer);
        r.ObjectRenderers.Insert(0, new Notes(w));
        r.ObjectRenderers.Insert(0, new Diagram(m, w));
        r.ObjectRenderers.Insert(0, new MergedTables());
        r.ObjectRenderers.Insert(0, new Links(plain, m, previewPath));
        r.ObjectRenderers.Add(new Paragraphs(m, w));
        return r;
    }

    private static string RenderBody(Manual m, Page p, bool withLines, bool site, HtmlRenderer r, StringBuilder sb, HashSet<LinkInline> plain)
    {
        sb.Clear();
        plain.Clear();
        var w = ManualWords.For(m.Config.Language);
        var from = site ? p.Topic.HtmlPage : p.RelativePath;
        var headingUndos = new List<(HeadingBlock Heading, string? Id)>();
        var urlUndos = new List<(LinkInline Link, string? Url)>();
        var widthUndos = new List<(LinkInline Link, string? Title)>();
        var childrenUndos = new List<(LinkInline Link, List<Inline> Children)>();

        foreach (var (block, line) in p.Blocks)
        {
            // links are changed only while writing: the manual is also used for the PDF
            foreach (var h in Anchors.Headings(block))
                if (p.HeadingIds.TryGetValue(h, out var id))
                {
                    var attrs = h.GetAttributes();
                    headingUndos.Add((h, attrs.Id));
                    attrs.Id = id;
                }
            foreach (var l in Manual.Links(block))
            {
                if (l.IsImage)
                {
                    if (site && !Paths.IsExternal(l.Url ?? ""))
                    {
                        var original = l.Url;
                        var target = Paths.Resolve(p.RelativePath, Uri.UnescapeDataString(original ?? ""));
                        l.Url = Paths.Relative(from, Paths.Output(target)).Replace(" ", "%20");
                        urlUndos.Add((l, original));
                    }
                    var (tooltip, requestedWidth) = Manual.ParseFigureTitle(l.Title);
                    if (requestedWidth is { } widthPct)
                    {
                        widthUndos.Add((l, l.Title));
                        l.GetAttributes().AddProperty("style", $"width:{widthPct}%");
                        l.Title = tooltip;
                    }
                }
                else
                {
                    var url = l.Url ?? "";
                    var original = l.Url;
                    if (m.ReferencedFigure(p.RelativePath, url) is { } f)
                    {
                        urlUndos.Add((l, original));
                        var page = f.Page == p.RelativePath ? "" : site
                            ? Paths.Relative(
                                from,
                                m.Page(f.Page)?.Topic.HtmlPage
                                    ?? Paths.Output(f.Page)[..^3] + ".html"
                            )
                            : Paths.Relative(p.RelativePath, f.Page[..^3] + ".html");
                        l.Url = $"{page}#{f.Anchor}";
                        var children = l.ToList();
                        foreach (var h in children) h.Remove();
                        l.AppendChild(new LiteralInline($"{w.Figure} {f.Number}"));
                        childrenUndos.Add((l, children));
                    }
                    else if (!Paths.IsExternal(url))
                    {
                        var hash = url.IndexOf('#');
                        var pathPart = hash >= 0 ? url[..hash] : url;
                        var fragment = hash >= 0 ? url[hash..] : "";
                        if (pathPart.Length == 0)
                            continue;
                        var target = Paths.Resolve(p.RelativePath, Uri.UnescapeDataString(pathPart));
                        if (pathPart.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                        {
                            if (m.Page(target) is not { } linked)
                                plain.Add(l);
                            else
                            {
                                urlUndos.Add((l, original));
                                l.Url = site
                                    ? Paths.Relative(from, linked.Topic.HtmlPage).Replace(" ", "%20") + fragment
                                    : pathPart[..^3] + ".html" + fragment;
                            }
                        }
                        else if (site)
                        {
                            urlUndos.Add((l, original));
                            l.Url = Paths.Relative(from, Paths.Output(target)).Replace(" ", "%20") + fragment;
                        }
                    }
                }
            }
            if (withLines) block.GetAttributes().AddProperty("data-line", line.ToString());
            r.Render(block);
            if (withLines) block.GetAttributes().Properties?.RemoveAll(x => x.Key == "data-line");

            for (var i = childrenUndos.Count - 1; i >= 0; i--)
            {
                var (link, children) = childrenUndos[i];
                for (var child = link.FirstChild; child != null;)
                {
                    var next = child.NextSibling;
                    child.Remove();
                    child = next;
                }
                for (var k = 0; k < children.Count; k++) link.AppendChild(children[k]);
            }
            for (var i = widthUndos.Count - 1; i >= 0; i--)
            {
                var (img, title) = widthUndos[i];
                img.Title = title;
                img.GetAttributes().Properties?.RemoveAll(x => x.Key == "style");
            }
            for (var i = urlUndos.Count - 1; i >= 0; i--)
                urlUndos[i].Link.Url = urlUndos[i].Url;
            for (var i = headingUndos.Count - 1; i >= 0; i--)
                headingUndos[i].Heading.GetAttributes().Id = headingUndos[i].Id;
            plain.Clear();
            childrenUndos.Clear();
            widthUndos.Clear();
            urlUndos.Clear();
            headingUndos.Clear();
        }
        return sb.ToString();
    }

    /// <summary>
    /// Before the help is drawn: the theme the reader chose or, until they choose, the one Windows uses.
    /// </summary>
    /// <summary>The arrows of the previous and next buttons (Material Design Icons).</summary>
    internal const string ArrowLeft = "<svg viewBox=\"0 0 24 24\" aria-hidden=\"true\"><path d=\"M20,11V13H8L13.5,18.5L12.08,19.92L4.16,12L12.08,4.08L13.5,5.5L8,11H20Z\"/></svg>";
    internal const string ArrowRight = "<svg viewBox=\"0 0 24 24\" aria-hidden=\"true\"><path d=\"M4,11V13H16L10.5,18.5L11.92,19.92L19.84,12L11.92,4.08L10.5,5.5L16,11H4Z\"/></svg>";

    private static readonly string ThemeAtStart = Resource("help-theme.js");

    public static string Resource(string name) => ResourceCache.GetOrAdd(name, static n =>
    {
        using var s = typeof(Html).Assembly.GetManifestResourceStream("Textra.Engine.Resources." + n)
            ?? throw new InvalidOperationException("Missing resource " + n);
        using var reader = new StreamReader(s);
        return reader.ReadToEnd();
    });

    /// <summary>Base href and rendered inner body for a single-topic preview.</summary>
    public static (string BaseHref, string Body) PreviewBody(Manual m, string path)
    {
        var page = m.Page(path);
        var folder = new Uri(m.FilePath(Paths.Folder(path)) + Path.DirectorySeparatorChar).AbsoluteUri;
        var body = page != null ? Body(m, page, withLines: true) : $"<p class=\"empty\">{E(L.T("Html_HiddenTopic"))}</p>";
        return (folder, body);
    }

    /// <summary>Preview of a single topic; relative paths start from the topic's folder.</summary>
    public static string Preview(Manual m, string path, bool dark)
    {
        var (folder, body) = PreviewBody(m, path);
        return PreviewDocument(m, folder, body, dark);
    }

    /// <summary>Wraps a rendered topic preview body in a standalone preview document.</summary>
    public static string PreviewDocument(Manual m, string baseHref, string body, bool dark) => $"""
        <!doctype html><html lang="{ManualWords.For(m.Config.Language).Language}" class="preview{(dark ? " dark" : "")}"><head><meta charset="utf-8"><base href="{baseHref}">
        <style>{Resource("help.css")}{PreviewImageStyle}</style></head><body><main>{body}</main>
        <script>{PreviewScript}</script></body></html>
        """;

    /// <summary>In the preview: go to a line of the topic, and tell the app about clicks on links and blocks.</summary>
    private static readonly string PreviewScript = Resource("preview.js");
    private const string PreviewImageStyle = "img[loading=lazy][width][height]{height:auto}";

    /// <summary>Images of shared/ that the pages show (paths from docs/).</summary>
    internal static HashSet<string> SharedImages(Manual m, bool shared = true)
    {
        var images = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in m.Pages)
        foreach (var (block, _) in p.Blocks)
        foreach (var l in Manual.Links(block).Where(l => !Paths.IsExternal(l.Url ?? "")))
        {
            var target = Paths.Resolve(
                p.RelativePath,
                Uri.UnescapeDataString((l.Url ?? "").Split('#')[0])
            );
            if (Paths.IsShared(target) == shared && Manual.IsImage(target) && File.Exists(m.FilePath(target)))
                images.Add(target);
        }
        return images;
    }

    public static Dictionary<string, string> HelpIds(Manual m) => m.Pages
        .Where(p => p.Topic.Data.Id is { Length: > 0 })
        .GroupBy(p => p.Topic.Data.Id!)
        .OrderBy(g => g.Key, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.First().Topic.HtmlPage);

    /// <summary>Where the page is: the start page and the topics above it, with links, then its own title.</summary>
    internal static string Crumbs(Manual m, Page p)
    {
        var chain = new List<Topic>();
        for (var t = p.Topic.Parent; t != null; t = t.Parent) chain.Add(t);
        if (m.Topics.FirstOrDefault(t => t.IsStart) is { } start && start != p.Topic) chain.Add(start);
        if (chain.Count == 0) return "";
        chain.Reverse();
        var s = new StringBuilder("<div class=\"crumbs\">");
        foreach (var t in chain)
        {
            s.Append(m.Page(t.RelativePath) != null
                ? $"<a href=\"{E(Paths.Relative(p.Topic.HtmlPage, t.HtmlPage))}\">{E(t.Title)}</a>"
                : $"<span>{E(t.Title)}</span>");
            s.Append("<span class=\"sep\">›</span>");
        }
        return s.Append($"<span class=\"here\">{E(p.Topic.Title)}</span></div>").ToString();
    }

    internal static void Index(StringBuilder s, Manual m, IEnumerable<Topic> topics, Page current)
    {
        s.Append("<ul>");
        foreach (var t in topics)
        {
            if (t.Data.Hidden || t.Excluded) continue;
            var className = t.RelativePath == current.RelativePath ? " class=\"current\"" : "";
            s.Append($"<li><a{className} href=\"{E(Paths.Relative(current.Topic.HtmlPage, t.HtmlPage))}\">{E(t.Title)}</a>");
            if (t.Children.Count > 0) Index(s, m, t.Children, current);
            s.Append("</li>");
        }
        s.Append("</ul>");
    }

    /// <summary>
    /// Builds the navigation tree once per output folder (every page in the same folder has identical relative links),
    /// recording the insert offset for <c> class="current"</c> per topic so each page renders in O(1) tree walks.
    /// </summary>
    private static (string Html, Dictionary<string, int> CurrentOffsets) BuildFolderNav(
        IEnumerable<Topic> roots,
        string sampleHtmlPage,
        Dictionary<Topic, string> encodedTitles)
    {
        var sb = new StringBuilder(1024);
        var offsets = new Dictionary<string, int>(StringComparer.Ordinal);
        void Walk(IEnumerable<Topic> topics)
        {
            sb.Append("<ul>");
            foreach (var t in topics)
            {
                if (t.Data.Hidden || t.Excluded) continue;
                sb.Append("<li><a");
                offsets[t.RelativePath] = sb.Length;
                sb.Append(" href=\"").Append(E(Paths.Relative(sampleHtmlPage, t.HtmlPage))).Append("\">").Append(encodedTitles[t]).Append("</a>");
                if (t.Children.Count > 0) Walk(t.Children);
                sb.Append("</li>");
            }
            sb.Append("</ul>");
        }
        Walk(roots);
        return (sb.ToString(), offsets);
    }

    /// <summary>
    /// The whole help. As a preview (<paramref name="preview"/>) it keeps the folder, copies only the changed images,
    /// marks the line of each block and tells the app about clicks.
    /// </summary>
    public static string Build(Manual m, string? target = null, bool preview = false, bool dark = false, bool interactiveDiagrams = false)
    {
        var site = target ?? Path.Combine(m.Project.OutputFolder, m.Name, "html");
        if (Directory.Exists(site) && !preview) Directory.Delete(site, true);
        var resources = Path.Combine(site, "resources");
        Directory.CreateDirectory(resources);

        var images = Path.Combine(m.Docs, "images");
        var diagrams = new Dictionary<string,object>();
        var selectedImages = m.Scoped ? SharedImages(m, shared: false) : null;
        if (Directory.Exists(images))
            foreach (var f in Directory.EnumerateFiles(images, "*", SearchOption.AllDirectories))
            {
                if (f.EndsWith(".canvas", StringComparison.OrdinalIgnoreCase)) continue;
                if (selectedImages != null && !selectedImages.Contains(Path.GetRelativePath(m.Docs, f).Replace('\\', '/'))) continue;
                if (interactiveDiagrams && f.EndsWith(".canvas.svg", StringComparison.OrdinalIgnoreCase) && BoardViewer.Read(f, m) is { } diagram)
                    diagrams[Path.GetRelativePath(m.Docs,f).Replace('\\','/')]=diagram;
                var d = Path.Combine(site, Path.GetRelativePath(m.Docs, f));
                if (preview && File.Exists(d) && File.GetLastWriteTimeUtc(d) >= File.GetLastWriteTimeUtc(f)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(d)!);
                File.Copy(f, d, true);
            }
        // images of shared/ that the pages show, under _shared/
        foreach (var image in SharedImages(m))
        {
            var d = Path.Combine(site, Paths.Output(image));
            var f = m.FilePath(image);
            if (
                preview
                && File.Exists(d)
                && File.GetLastWriteTimeUtc(d) >= File.GetLastWriteTimeUtc(f)
            )
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(d)!);
            File.Copy(f, d, true);
        }
        WriteTextIfChanged(Path.Combine(resources, "help.css"), Resource("help.css"), preview);
        WriteTextIfChanged(Path.Combine(resources, "help.js"), Resource("help.js"), preview);
        if(diagrams.Count>0)
            WriteTextIfChanged(Path.Combine(resources,"boards.js"),"const studioBoards="+JsonSerializer.Serialize(diagrams)+";\n"+Resource("boards.js"),preview);
        WriteBytesIfChanged(Path.Combine(resources, "textra-logo.png"), LogoBytes, preview);

        var w = ManualWords.For(m.Config.Language);
        var encodedTitles = new Dictionary<Topic, string>(m.Topics.Count);
        foreach (var t in m.Topics) encodedTitles[t] = E(t.Title);
        var encodedHelpTitle = E(m.Config.HelpTitle);
        var encodedClassification = E(m.Config.Document.Classification);
        var navByFolder = new Dictionary<string, (string Html, Dictionary<string, int> CurrentOffsets)>(StringComparer.Ordinal);
        var createdDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var bodySb = new StringBuilder(4096);
        var plain = new HashSet<LinkInline>();
        var renderer = CreateBodyRenderer(m, w, plain, new StringWriter(bodySb));
        var searchSb = new StringBuilder(512);
        var index = new List<object>(m.Pages.Count);
        var rootCache = new Dictionary<int, string>();
        string RootPrefix(int depth)
        {
            if (rootCache.TryGetValue(depth, out var cached)) return cached;
            return rootCache[depth] = depth == 0 ? "" : string.Concat(Enumerable.Repeat("../", depth));
        }

        for (var i = 0; i < m.Pages.Count; i++)
        {
            var p = m.Pages[i];
            var htmlPage = p.Topic.HtmlPage;
            var slashCount = htmlPage.AsSpan().Count('/');
            var root = RootPrefix(slashCount);
            var folder = Paths.Folder(htmlPage);
            if (!navByFolder.TryGetValue(folder, out var folderNav))
                navByFolder[folder] = folderNav = BuildFolderNav(m.Roots, htmlPage, encodedTitles);
            var nav = folderNav.CurrentOffsets.TryGetValue(p.RelativePath, out var currentPos)
                ? folderNav.Html.Insert(currentPos, " class=\"current\"")
                : folderNav.Html;
            string Step(int j, string text, bool next) => j >= 0 && j < m.Pages.Count
                ? $"<a class=\"{(next ? "next" : "previous")}\" href=\"{E(Paths.Relative(htmlPage, m.Pages[j].Topic.HtmlPage))}\">"
                    + (next ? "" : ArrowLeft) + $"<span><small>{text}</small>{encodedTitles[m.Pages[j].Topic]}</span>" + (next ? ArrowRight : "") + "</a>"
                : "";
            string body;
            lock (p) body = RenderBody(m, p, preview, site: true, renderer, bodySb, plain);
            var html = $"""
                <!doctype html>
                <html lang="{w.Language}"{(dark ? " class=\"dark\"" : "")}>
                <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>{encodedTitles[p.Topic]} · {encodedHelpTitle}</title>
                <link rel="stylesheet" href="{root}resources/help.css">{(preview ? "" : "<script>" + ThemeAtStart + "</script>")}
                </head>
                <body data-root="{root}">
                <header>
                <button id="open-contents" type="button" aria-label="{w.Contents}" title="{w.Contents}" aria-expanded="false" aria-controls="contents"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M3,6H21V8H3V6M3,11H21V13H3V11M3,16H21V18H3V16Z"/></svg></button>
                <img class="mark" src="{root}resources/textra-logo.png" alt="Textra">
                <span class="title">{encodedHelpTitle}</span>
                <span class="classification">{encodedClassification}</span>
                <input id="search" type="search" placeholder="{w.Search}" aria-label="{w.Search}" autocomplete="off">
                <ol id="results" data-no-results="{w.NoResults}" hidden></ol>{(preview ? "" : $"<button id=\"theme\" type=\"button\" title=\"{w.Theme}\" aria-label=\"{w.Theme}\">{Chm.ThemeIcons}</button>")}
                </header>
                <nav id="contents">{nav}</nav>
                <main>
                {Crumbs(m, p)}
                {body}
                <footer>{Step(i - 1, w.Previous, false)}{Step(i + 1, w.Next, true)}</footer>
                </main>
                <script src="{root}resources/search-index.js"></script>
                <script src="{root}resources/help.js"></script>{(preview ? "<script>" + PreviewScript + "</script>" : "")}
                {(diagrams.Count>0 && body.Contains(".canvas.svg",StringComparison.OrdinalIgnoreCase) ? $"<script src=\"{root}resources/boards.js\"></script>" : "")}
                </body>
                </html>

                """;
            var file = Path.Combine(site, htmlPage);
            var dir = Path.GetDirectoryName(file)!;
            if (createdDirs.Add(dir)) Directory.CreateDirectory(dir);
            WriteTextIfChanged(file, html, preview);

            searchSb.Clear();
            foreach (var (block, _) in p.Blocks)
            {
                if (searchSb.Length > 0) searchSb.Append(' ');
                Manual.AppendPlainText(block, searchSb);
            }
            foreach (var kw in p.Topic.Data.Keywords)
            {
                if (searchSb.Length > 0) searchSb.Append(' ');
                searchSb.Append(kw);
            }
            index.Add(new
            {
                u = htmlPage,
                t = p.Topic.Title,
                c = searchSb.ToString(),
            });
        }
        WriteTextIfChanged(Path.Combine(resources, "search-index.js"), "window.SEARCH_INDEX = " + JsonSerializer.Serialize(index) + ";\n", preview);
        WriteTextIfChanged(Path.Combine(site, "help-ids.json"), JsonSerializer.Serialize(HelpIds(m), IndentedJson), preview);
        var entry = Path.Combine(site, "index.html");
        if (!File.Exists(entry) && m.Pages.FirstOrDefault() is { } first)
            File.WriteAllText(entry, $"<!doctype html><meta charset=utf-8><meta http-equiv=refresh content=\"0;url={E(first.Topic.HtmlPage)}\">");
        return entry;
    }
}
