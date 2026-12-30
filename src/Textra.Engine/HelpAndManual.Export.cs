using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Markdig;
using Markdig.Extensions.Alerts;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.Engine;

public static partial class HelpAndManual
{
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static readonly XNamespace XInclude = "http://www.w3.org/2001/XInclude";
    private static readonly Regex SnippetLine = new(@"^--8<--\s+""([^""]+)""\s*$", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex OurVariable = new(@"\{\{\s*([\w.-]+)\s*\}\}", RegexOptions.Compiled);

    /// <summary>The paragraph and text styles the exported topics use.</summary>
    private static readonly (string Name, string? Parent, string Css)[] Styles =
    [
        ("Normal", null, "font-family:Segoe UI; font-size:10pt; color:#000000;"),
        ("Heading1", "Normal", "font-size:17pt; font-weight:bold;"),
        ("Heading2", "Normal", "font-size:13.5pt; font-weight:bold;"),
        ("Heading3", "Normal", "font-size:11.5pt; font-weight:bold;"),
        ("Heading4", "Normal", "font-size:10.5pt; font-weight:bold;"),
        ("Image Caption", "Normal", "font-size:9pt; font-style:italic; text-align:center;"),
        ("Code Example", "Normal", "font-family:Courier New; font-size:9pt;"),
        ("Callout Title", "Normal", "font-weight:bold;"),
    ];

    /// <summary>
    /// Exports a manual as a Help &amp; Manual project (.hmxz). Its images go to an Images folder beside it, the folder of
    /// the project's search path. Conditions become builds; the topics' own conditions, their entries' builds.
    /// </summary>
    public static HelpAndManualReport Export(Manual manual, string target)
    {
        target = Path.GetFullPath(target);
        if (!target.EndsWith(".hmxz", StringComparison.OrdinalIgnoreCase)) target += ".hmxz";
        var report = new HelpAndManualReport { Output = target };
        var folder = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(folder);
        var exporter = new TopicExporter(manual, report, Path.Combine(folder, "Images"));

        var files = new Dictionary<string, XDocument>(StringComparer.Ordinal);
        var builds = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var t in manual.Topics)
        {
            var id = exporter.Id(t);
            files[$"Topics/{id}.xml"] = new XDocument(new XDeclaration("1.0", "UTF-8", null),
                new XProcessingInstruction("xml-stylesheet", "type=\"text/xsl\" href=\"../helpproject.xsl\""), exporter.Topic(t));
            var conditions = exporter.Builds(manual.TopicConditions(t));
            if (conditions.Count > 0) builds[id] = conditions;
            report.Topics++;
        }

        // the table of contents: the topics that are not hidden, in their order
        var refId = 100000000000000L;
        XElement Ref(Topic t) => new XElement("topicref",
            new XAttribute("type", "topic"),
            new XAttribute("id", (refId++).ToString(CultureInfo.InvariantCulture)),
            new XAttribute("build", builds.TryGetValue(exporter.Id(t), out var b) ? string.Join(",", b) : "ALL"),
            new XAttribute("icon", "0"),
            new XAttribute("href", exporter.Id(t)),
            new XElement("caption", new XAttribute("translate", "true"), t.Title),
            t.Children.Where(c => !c.Data.Hidden).Select(Ref));
        files["Maps/table_of_contents.xml"] = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement("map", new XAttribute(XNamespace.Xmlns + "xsi", XInclude), manual.Roots.Where(r => !r.Data.Hidden).Select(Ref)));

        var words = ManualWords.For(manual.Config.Language);
        var project = new XElement("helpproject",
            new XAttribute(XNamespace.Xmlns + "xi", XInclude),
            new XAttribute(XNamespace.Xmlns + "xsi", Xsi),
            new XAttribute(Xsi + "noNamespaceSchemaLocation", "helpproject.xsd"),
            new XAttribute("version", "1.6"),
            new XElement("config",
                new XElement("styleclasses",
                    Styles.Select(s => new XElement("styleclass",
                        new XAttribute("name", s.Name),
                        s.Parent is { } p ? new XAttribute("parentclass", p) : null,
                        new XElement("style-set", new XAttribute("media", "screen"), new XAttribute("type", "text"), s.Css)))
                    .Concat(exporter.CalloutKinds.Select(k => new XElement("tablestyleclass", new XAttribute("name", "Callout " + k),
                        new XElement("style-set", new XAttribute("media", "screen"), "border-width:1px; border-color:#c0c0c0; border-style:solid; background-color:#f4f4f4;"))))),
                new XElement("config-group", new XAttribute("name", "project"),
                    new XElement("config-value", new XAttribute("name", "title"), new XAttribute("translate", "true"),
                        manual.Config.HelpTitle is { Length: > 0 } title ? title : manual.Config.Document.Title),
                    new XElement("config-value", new XAttribute("name", "lcid"), new XAttribute("translate", "true"), words.Language),
                    new XElement("config-value", new XAttribute("name", "searchpath"), @".\Images\"),
                    new XElement("config-group", new XAttribute("name", "custombuilds"),
                        exporter.BuildsUsed.Order(StringComparer.OrdinalIgnoreCase).Select(b =>
                            new XElement("config-value", new XAttribute("name", b), b)))),
                new XElement("variables",
                    manual.Variables.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v =>
                        new XElement("variable", new XAttribute("id", v.Key), new XAttribute("type", "text"), v.Value)))),
            new XElement(XInclude + "include", new XAttribute("parse", "xml"), new XAttribute("href", "Maps/table_of_contents.xml")),
            new XElement("project-files",
                new XElement("file", new XAttribute("href", "Topics/*.xml"), new XAttribute("build", "ALL"), new XAttribute("filetype", "topic"),
                    builds.Select(b => new XElement("file-mod", new XAttribute("href", b.Key + ".xml"), new XAttribute("build", string.Join(",", b.Value))))),
                new XElement("file", new XAttribute("href", "Baggage/*.*"), new XAttribute("build", "ALL"), new XAttribute("filetype", "baggage"))));
        files["project.hmxp"] = new XDocument(new XDeclaration("1.0", "UTF-8", null), project);

        if (File.Exists(target)) File.Delete(target);
        using (var zip = ZipFile.Open(target, ZipArchiveMode.Create))
            foreach (var (path, doc) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                using var s = zip.CreateEntry(path).Open();
                using var w = XmlWriter.Create(s, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true });
                doc.Save(w);
            }
        report.Images = exporter.ImagesCopied;
        report.Conditions.AddRange(exporter.BuildsUsed.Order(StringComparer.OrdinalIgnoreCase));
        return report;
    }

    /// <summary>Writes Help &amp; Manual topics (their XML) from the topics' Markdown.</summary>
    private sealed class TopicExporter(Manual manual, HelpAndManualReport report, string imagesFolder)
    {
        private readonly Dictionary<string, string> _ids = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _images = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _imageNames = new(StringComparer.OrdinalIgnoreCase);
        private readonly ManualWords _words = ManualWords.For(manual.Config.Language);
        private Topic _topic = null!;
        private int _lists;

        public HashSet<string> BuildsUsed { get; } = new(StringComparer.OrdinalIgnoreCase);
        public SortedSet<string> CalloutKinds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ImagesCopied { get; private set; }

        /// <summary>The topic's id in Help &amp; Manual (its file's name): its own id, or one from its path.</summary>
        public string Id(Topic t)
        {
            if (_ids.TryGetValue(t.RelativePath, out var id)) return id;
            var from = t.Data.Id is { Length: > 0 } own ? own : Path.GetFileNameWithoutExtension(t.IsFolder ? Paths.Folder(t.RelativePath) : t.RelativePath);
            var clean = Regex.Replace(Regex.Replace(from, @"^\d+-", ""), "[^A-Za-z0-9_]+", "_").Trim('_');
            if (clean.Length == 0) clean = "topic";
            id = clean;
            for (var k = 2; !_taken.Add(id); k++) id = $"{clean}_{k}";
            return _ids[t.RelativePath] = id;
        }

        /// <summary>Builds from conditions; those that test a variable cannot be one.</summary>
        public List<string> Builds(IEnumerable<string> conditions)
        {
            var list = new List<string>();
            foreach (var c in conditions)
            {
                if (c.Contains('='))
                {
                    report.Warn("variable-condition", L.F("HM_VariableCondition", c, _topic?.RelativePath ?? ""));
                    continue;
                }
                var b = Regex.Replace(c, "[^A-Za-z0-9_]+", "_");
                BuildsUsed.Add(b);
                list.Add(b);
            }
            return list;
        }

        /// <summary>The topic's Markdown, with the shared snippets it takes in their place.</summary>
        private string Markdown(Topic t)
        {
            var depth = 0;
            string Expand(string body) => SnippetLine.Replace(body, m =>
            {
                var file = Path.Combine(manual.Project.SharedFolder, m.Groups[1].Value);
                if (!File.Exists(file) || depth > 10) return m.Value;
                depth++;
                var text = Expand(SourceText.Analyze(Text.Read(file)).Body);
                depth--;
                return text;
            });
            return Expand(t.SourceText.Body);
        }

        public XElement Topic(Topic t)
        {
            _topic = t;
            var doc = Markdig.Markdown.Parse(Markdown(t), Manual.Pipeline);
            var body = new XElement("body");
            var blocks = doc.ToList();
            var title = t.Title;
            if (blocks.FirstOrDefault() is HeadingBlock { Level: 1 } h)
            {
                var id = Anchors.TakeHeadingId(h);
                title = Manual.PlainText(h).Trim();
                var para = new XElement("para", new XAttribute("styleclass", "Heading1"));
                if (id != null) para.Add(Anchor(id));
                Inlines(h.Inline, para, default);
                body.Add(new XElement("header", para));
                blocks.RemoveAt(0);
            }
            else body.Add(new XElement("header", new XElement("para", new XAttribute("styleclass", "Heading1"), TextOf(title, default))));
            Blocks(blocks, body);
            return new XElement("topic",
                new XAttribute("template", "Default"),
                t.Data.Status is { Length: > 0 } s ? new XAttribute("status", s switch
                {
                    Statuses.Approved => "Complete",
                    Statuses.Review => "Needs Review",
                    _ => "In Progress",
                }) : null,
                new XAttribute(XNamespace.Xmlns + "xsi", Xsi),
                new XAttribute(Xsi + "noNamespaceSchemaLocation", "../helpproject.xsd"),
                new XElement("title", new XAttribute("translate", "true"), title),
                t.Data.Keywords.Count > 0
                    ? new XElement("keywords", t.Data.Keywords.Select(k => new XElement("keyword", new XAttribute("translate", "true"), k)))
                    : null,
                body);
        }

        private void Blocks(IEnumerable<Block> blocks, XElement into)
        {
            foreach (var b in blocks)
            {
                switch (b)
                {
                    case HeadingBlock h:
                        var para = new XElement("para", new XAttribute("styleclass", "Heading" + Math.Min(4, h.Level)));
                        if (Anchors.TakeHeadingId(h) is { } id) para.Add(Anchor(id));
                        Inlines(h.Inline, para, default);
                        into.Add(para);
                        break;
                    case ParagraphBlock p when Manual.ImageOnly(p) is { } image:
                        var figure = new XElement("para", new XAttribute("styleclass", "Image Caption"), new XAttribute("style", "text-align:center;"));
                        foreach (var i in p.Inline!.OfType<HtmlInline>()) if (Engine.Anchors.Of(i) is { } a) figure.Add(Anchor(a));
                        figure.Add(Image(image, caption: true));
                        into.Add(figure);
                        break;
                    case ParagraphBlock p:
                        var normal = new XElement("para", new XAttribute("styleclass", "Normal"));
                        Inlines(p.Inline, normal, default);
                        into.Add(normal);
                        break;
                    case HtmlBlock html:
                        Html(html, into);
                        break;
                    case ListBlock list:
                        Items(list, into, 0);
                        break;
                    case FencedCodeBlock or CodeBlock:
                        var code = (LeafBlock)b;
                        if (Diagrams.IsDiagram(b)) report.Warn("diagram", L.F("HM_Diagram", _topic.RelativePath));
                        foreach (var line in code.Lines.ToString().Replace("\r", "").TrimEnd('\n').Split('\n'))
                        {
                            var spaces = line.Length - line.TrimStart(' ').Length;
                            into.Add(new XElement("para", new XAttribute("styleclass", "Code Example"),
                                new XElement("text", new XAttribute("styleclass", "Code Example"), new XAttribute("translate", "false"),
                                    new string('\u00A0', spaces) + line.TrimStart(' '))));
                        }
                        break;
                    case Table table:
                        into.Add(new XElement("para", new XAttribute("styleclass", "Normal"), Table(table)));
                        break;
                    case QuoteBlock quote:
                        into.Add(new XElement("para", new XAttribute("styleclass", "Normal"), Callout(quote)));
                        break;
                    case ContainerBlock c:
                        Blocks(c, into);
                        break;
                }
            }
        }

        private void Html(HtmlBlock html, XElement into)
        {
            var text = html.Lines.ToString();
            var para = new XElement("para", new XAttribute("styleclass", "Normal"));
            foreach (var line in text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
            {
                if (Conditions.Parse(line) is { } marker) para.Add(Marker(marker));
                else if (Regex.Match(line, @"^<a\s+(?:id|name)\s*=\s*""([^""]+)""\s*>\s*</a>$") is { Success: true } a) para.Add(Anchor(a.Groups[1].Value));
                else if (!line.StartsWith("<!--")) report.Warn("html", L.F("HM_Html", _topic.RelativePath));
            }
            if (para.HasElements) into.Add(para);
        }

        private XElement? Marker(ConditionMarker marker)
        {
            switch (marker.Kind)
            {
                case ConditionMarkerKind.Else:
                    return new XElement("conditional-text", new XAttribute("type", "ELSE"));
                case ConditionMarkerKind.End:
                    return new XElement("conditional-text", new XAttribute("type", "END"));
                default:
                    var builds = Builds(marker.Names);
                    return new XElement("conditional-text",
                        new XAttribute("type", marker.Kind == ConditionMarkerKind.IfNot ? "IFNOT" : "IF"),
                        new XAttribute("value", string.Join(",", builds)));
            }
        }

        private static XElement Anchor(string id) => new("anchor", new XAttribute("id", id));

        private void Items(ListBlock list, XElement into, int level)
        {
            var id = (++_lists).ToString(CultureInfo.InvariantCulture);
            XElement? current = null;
            var number = int.TryParse(list.OrderedStart, out var start) ? start : 1;
            XElement NewList() => new("list",
                new XAttribute("id", id),
                new XAttribute("level", level),
                new XAttribute("type", list.IsOrdered ? "ol" : "ul"),
                new XAttribute("listtype", list.IsOrdered ? "decimal" : "bullet"),
                new XAttribute("startfrom", number),
                new XAttribute("styleclass", "Normal"));
            foreach (var item in list.OfType<ListItemBlock>())
            {
                var first = true;
                foreach (var child in item)
                {
                    if (child is ParagraphBlock p)
                    {
                        if (current == null) into.Add(current = NewList());
                        var li = new XElement("li", new XAttribute("styleclass", "Normal"));
                        if (!first) li.Add(new XAttribute("style", "list-style-type:none;"));
                        Inlines(p.Inline, li, default);
                        current.Add(li);
                        if (first) number++;
                        first = false;
                    }
                    else if (child is ListBlock nested)
                    {
                        current = null;
                        Items(nested, into, level + 1);
                    }
                    else
                    {
                        current = null;
                        Blocks([child], into);
                    }
                }
            }
        }

        private XElement Table(Table table)
        {
            var rows = table.OfType<TableRow>().ToList();
            var layout = Tables.Layout(table);
            var x = new XElement("table",
                new XAttribute("rowcount", rows.Count),
                new XAttribute("colcount", layout.Count == 0 ? 0 : layout.Max(r => r.Sum(s => s.Columns))),
                new XAttribute("style", "width:100%; cell-padding:5px; border-width:1px; border-spacing:0px; cell-border-width:1px; border-color:#c0c0c0; border-style:solid;"));
            for (var r = 0; r < rows.Count; r++)
            {
                var row = new XElement(rows[r].IsHeader ? "thead" : "tr");
                foreach (var span in layout[r])
                {
                    var td = new XElement("td");
                    if (span.Columns > 1) td.Add(new XAttribute("colspan", span.Columns));
                    if (span.Rows > 1) td.Add(new XAttribute("rowspan", span.Rows));
                    if (span.Cell is { Count: > 1 } || span.Cell?.FirstOrDefault() is { } and not ParagraphBlock)
                        // a cell of an HTML table: its blocks (paragraphs, lists, a table) as in a topic
                        Blocks(span.Cell, td);
                    else
                    {
                        var cell = new XElement("para", new XAttribute("styleclass", "Normal"));
                        if (span.Cell?.FirstOrDefault() is ParagraphBlock p)
                            Inlines(p.Inline, cell, rows[r].IsHeader ? new Look(true, false, false) : default);
                        td.Add(cell);
                    }
                    if (!td.HasElements) td.Add(new XElement("para", new XAttribute("styleclass", "Normal")));
                    row.Add(td);
                }
                x.Add(row);
            }
            return x;
        }

        private XElement Callout(QuoteBlock quote)
        {
            var kind = quote is AlertBlock alert ? alert.Kind.ToString().ToUpperInvariant() : "QUOTE";
            var label = kind[..1] + kind[1..].ToLowerInvariant();
            CalloutKinds.Add(label);
            var title = quote is Engine.Callout { Title: { Length: > 0 } own } ? own : quote is AlertBlock ? _words.Callout(kind) : null;
            var td = new XElement("td");
            if (title != null)
                td.Add(new XElement("para", new XAttribute("styleclass", "Callout Title"), TextOf(title, new Look(true, false, false))));
            Blocks(quote, td);
            return new XElement("table", new XAttribute("rowcount", 1), new XAttribute("colcount", 1),
                new XAttribute("styleclass", "Callout " + label),
                new XAttribute("style", "width:100%; cell-padding:8px; border-width:1px; border-color:#c0c0c0; border-style:solid; background-color:#f4f4f4;"),
                new XElement("tr", td));
        }

        private static XElement TextOf(string text, Look look)
        {
            var css = (look.Bold ? "font-weight:bold; " : "") + (look.Italic ? "font-style:italic; " : "")
                + (look.Code ? "font-family:'Courier New'; " : "");
            return new XElement("text", new XAttribute("styleclass", "Normal"),
                css.Length > 0 ? new XAttribute("style", css.TrimEnd()) : null,
                new XAttribute("translate", "true"),
                OurVariable.Replace(text, m => $"<%{m.Groups[1].Value}%>"));
        }

        private void Inlines(ContainerInline? container, XElement into, Look look)
        {
            if (container == null) return;
            foreach (var inline in container)
            {
                switch (inline)
                {
                    case LiteralInline l:
                        into.Add(TextOf(l.Content.ToString(), look));
                        break;
                    case HtmlEntityInline e:
                        into.Add(TextOf(e.Transcoded.ToString(), look));
                        break;
                    case EmphasisInline e:
                        Inlines(e, into, e.DelimiterCount >= 2 ? look with { Bold = true } : look with { Italic = true });
                        break;
                    case CodeInline c:
                        into.Add(TextOf(c.Content, look with { Code = true }));
                        break;
                    case LineBreakInline br:
                        into.Add(br.IsHard ? new XElement("br") : TextOf(" ", look));
                        break;
                    case LinkInline { IsImage: true } image:
                        into.Add(Image(image, caption: false));
                        break;
                    case LinkInline link:
                        into.Add(Link(link.Url ?? "", Manual.PlainText(link), look));
                        break;
                    case AutolinkInline auto:
                        into.Add(Link(auto.IsEmail ? "mailto:" + auto.Url : auto.Url, auto.Url, look));
                        break;
                    case HtmlInline html:
                        if (Conditions.Parse(html.Tag) is { } marker) into.Add(Marker(marker));
                        else if (Engine.Anchors.Of(html) is { } a) into.Add(Anchor(a));
                        else if (Regex.IsMatch(html.Tag, @"^<br\s*/?>$", RegexOptions.IgnoreCase)) into.Add(new XElement("br"));
                        break;
                    case ContainerInline c:
                        Inlines(c, into, look);
                        break;
                }
            }
        }

        private XElement Link(string url, string text, Look look)
        {
            XElement Make(string type, string href, string? anchor = null) => new("link",
                new XAttribute("displaytype", "text"),
                new XAttribute("defaultstyle", "true"),
                new XAttribute("type", type),
                new XAttribute("href", href),
                anchor is { Length: > 0 } ? new XAttribute("anchor", anchor) : null,
                new XAttribute("translate", "true"),
                OurVariable.Replace(text, m => $"<%{m.Groups[1].Value}%>"));
            if (Paths.IsExternal(url)) return Make("weblink", url);
            var hash = url.IndexOf('#');
            var path = hash >= 0 ? url[..hash] : url;
            var anchor = hash >= 0 ? url[(hash + 1)..] : null;
            if (path.Length == 0) return Make("topiclink", "", anchor);
            var resolved = Paths.Resolve(_topic.RelativePath, Uri.UnescapeDataString(path));
            if (manual.Topic(resolved) is { } target) return Make("topiclink", Id(target), anchor);
            report.Warn("link", L.F("HM_ExportLink", url, _topic.RelativePath));
            return TextOf(text, look);
        }

        private XElement Image(LinkInline image, bool caption)
        {
            var url = Uri.UnescapeDataString(image.Url ?? "");
            var docsPath = Paths.Resolve(_topic.RelativePath, url);
            var file = manual.FilePath(docsPath);
            var name = ImageName(docsPath, file);
            var x = new XElement("image", new XAttribute("src", name));
            var size = File.Exists(file) ? ImageSize(file) : null;
            if (size is { } s)
            {
                // the width it has in our help (a part of the text's, or its own up to the text's) as a scale of its own
                var shown = Manual.RequestedWidth(image) is { } percent ? TextWidth * percent / 100 : Math.Min(s.Width, TextWidth);
                var scale = Math.Round(shown / s.Width * 100, 2);
                if (Math.Abs(scale - 100) > 0.01) x.Add(new XAttribute("scale", scale.ToString("0.00", CultureInfo.InvariantCulture) + "%"));
                x.Add(new XAttribute("width", s.Width), new XAttribute("height", s.Height));
            }
            x.Add(new XAttribute("styleclass", "Image Caption"));
            var alt = Manual.PlainText(image).Trim();
            if (caption && alt.Length > 0)
                x.Add(new XElement("caption", new XAttribute("translate", "true"),
                    new XCData($"{_words.Figure} <%HMFIGURECOUNTER%>: " + OurVariable.Replace(alt, m => $"<%{m.Groups[1].Value}%>"))));
            return x;
        }

        /// <summary>The image's name in the Images folder, where it is copied once.</summary>
        private string ImageName(string docsPath, string file)
        {
            if (_images.TryGetValue(docsPath, out var done)) return done;
            var original = Path.GetFileName(docsPath);
            var stem = Path.GetFileNameWithoutExtension(original);
            var ext = Path.GetExtension(original);
            var name = original;
            for (var k = 2; !_imageNames.Add(name); k++) name = $"{stem}_{k}{ext}";
            _images[docsPath] = name;
            if (File.Exists(file))
            {
                Directory.CreateDirectory(imagesFolder);
                File.Copy(file, Path.Combine(imagesFolder, name), true);
                ImagesCopied++;
            }
            else report.Warn("image", L.F("HM_MissingImage", docsPath));
            return name;
        }
    }

    /// <summary>An image's size in pixels from its header (PNG, GIF, BMP, JPEG); null for other files.</summary>
    public static (int Width, int Height)? ImageSize(string file)
    {
        try
        {
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var head = new byte[26];
            var n = s.Read(head, 0, head.Length);
            if (n >= 24 && head[0] == 0x89 && head[1] == 'P' && head[2] == 'N' && head[3] == 'G')
                return (head[16] << 24 | head[17] << 16 | head[18] << 8 | head[19], head[20] << 24 | head[21] << 16 | head[22] << 8 | head[23]);
            if (n >= 10 && head[0] == 'G' && head[1] == 'I' && head[2] == 'F')
                return (head[6] | head[7] << 8, head[8] | head[9] << 8);
            if (n >= 26 && head[0] == 'B' && head[1] == 'M')
                return (BitConverter.ToInt32(head, 18), Math.Abs(BitConverter.ToInt32(head, 22)));
            if (n >= 4 && head[0] == 0xFF && head[1] == 0xD8)
            {
                s.Position = 2;
                var b = new byte[9];
                while (s.Read(b, 0, 4) == 4 && b[0] == 0xFF)
                {
                    var marker = b[1];
                    var length = b[2] << 8 | b[3];
                    if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                    {
                        if (s.Read(b, 0, 5) != 5) return null;
                        return (b[3] << 8 | b[4], b[1] << 8 | b[2]);
                    }
                    s.Position += length - 2;
                }
            }
        }
        catch (IOException) { }
        return null;
    }
}
