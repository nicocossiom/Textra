using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Textra.Engine;

public static partial class HelpAndManual
{
    /// <summary>How text looks: what of it Markdown can say.</summary>
    private readonly record struct Look(bool Bold, bool Italic, bool Code);

    /// <summary>A piece of a paragraph: text to escape, or Markdown already written (a link, an image, a marker).</summary>
    private readonly record struct Run(string Text, Look Look, bool Markdown);

    /// <summary>A list item, or with Block a conditional marker that stands between the list's items.</summary>
    private sealed record Item(int Level, bool Ordered, int Start, string Text, bool Block = false);

    /// <summary>Writes the Markdown of Help &amp; Manual topics (their XML) for the import.</summary>
    private sealed partial class TopicWriter
    {
        private const char Break = '\u2028';
        private static readonly Regex Monospace = new("courier|consolas|mono|lucida console", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex HeadingClass = new(@"^heading\s*(\d)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex VariableUse = new(@"<%([A-Za-z0-9_]+)%>", RegexOptions.Compiled);
        private static readonly Regex FigureCounter = new(@"^\s*[^<]*<%HMFIGURECOUNTER%>\s*[:.\-–—]?\s*", RegexOptions.Compiled);

        private readonly Files _files;
        private readonly HelpAndManualReport _report;
        private readonly Dictionary<string, string> _pathOf;
        private readonly Dictionary<string, string> _topicFiles;
        private readonly string _docs;
        private readonly string _title;
        private readonly Dictionary<string, (string? Parent, Dictionary<string, string> Css)> _classes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _defined = new(StringComparer.Ordinal);
        private readonly List<string> _searchPath = [];
        private Dictionary<string, Func<byte[]>>? _imageFiles;
        private readonly List<string> _extraImages;
        private readonly Dictionary<string, string> _copied = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _imageNames = new(StringComparer.OrdinalIgnoreCase);
        private readonly Stack<string> _snippets = new();
        private string _path = "";
        private string _topic = "";

        /// <summary>The variables the manual gets: those of the project and the built-in ones its topics use.</summary>
        public Dictionary<string, string> Variables { get; } = new(StringComparer.Ordinal);
        public HashSet<string> ConditionsUsed { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ImagesCopied { get; private set; }

        public TopicWriter(Files files, XElement? config, HelpAndManualReport report, Dictionary<string, string> pathOf,
            Dictionary<string, string> topicFiles, string docs, string title, List<string> imageFolders)
        {
            _extraImages = imageFolders;
            _files = files;
            _report = report;
            _pathOf = pathOf;
            _topicFiles = topicFiles;
            _docs = docs;
            _title = title;
            foreach (var c in config?.Element("styleclasses")?.Elements("styleclass") ?? [])
                if ((string?)c.Attribute("name") is { Length: > 0 } name)
                    _classes[name] = ((string?)c.Attribute("parentclass"),
                        Css(string.Join(";", c.Elements("style-set").Select(s => s.Value))));
            foreach (var v in config?.Element("variables")?.Elements("variable") ?? [])
                if ((string?)v.Attribute("id") is { Length: > 0 } id)
                {
                    var value = v.Value.Trim();
                    if ((string?)v.Attribute("type") == "html") value = System.Net.WebUtility.HtmlDecode(Regex.Replace(value, "<[^>]+>", ""));
                    _defined[id] = value;
                    Variables[id] = value;
                }
            var search = config?.Descendants("config-value").FirstOrDefault(v => (string?)v.Attribute("name") == "searchpath")?.Value ?? "";
            _searchPath.AddRange(search.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        private static Dictionary<string, string> Css(string? css)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in (css ?? "").Split(';'))
                if (part.IndexOf(':') is var i and > 0)
                    d[part[..i].Trim()] = part[(i + 1)..].Trim();
            return d;
        }

        private IEnumerable<string> ClassChain(string? name)
        {
            for (var depth = 0; name is { Length: > 0 } && depth < 20; depth++)
            {
                yield return name;
                name = _classes.TryGetValue(name, out var c) ? c.Parent : null;
            }
        }

        private static Look Apply(Look look, Dictionary<string, string> css)
        {
            if (css.TryGetValue("font-weight", out var w))
                look = look with { Bold = w is "bold" or "bolder" || int.TryParse(w, out var n) && n >= 600 };
            if (css.TryGetValue("font-style", out var s))
                look = look with { Italic = s is "italic" or "oblique" };
            if (css.TryGetValue("font-family", out var f))
                look = look with { Code = Monospace.IsMatch(f) };
            return look;
        }

        /// <summary>How the text of an element looks: its style class (and those it comes from) and its own style.</summary>
        private Look LookOf(XElement e, Look look)
        {
            foreach (var c in ClassChain((string?)e.Attribute("styleclass")).Reverse())
                if (_classes.TryGetValue(c, out var cls)) look = Apply(look, cls.Css);
            return Apply(look, Css((string?)e.Attribute("style")));
        }

        private int? HeadingLevel(XElement para) =>
            ClassChain((string?)para.Attribute("styleclass")).Select(c => HeadingClass.Match(c)).FirstOrDefault(m => m.Success) is { } m
                ? int.Parse(m.Groups[1].Value)
                : null;

        private bool IsCode(XElement para) =>
            ClassChain((string?)para.Attribute("styleclass")).Any(c =>
                c.Contains("code", StringComparison.OrdinalIgnoreCase)
                || _classes.TryGetValue(c, out var cls) && cls.Css.TryGetValue("font-family", out var f) && Monospace.IsMatch(f));

        private void Unsupported(XElement e) =>
            _report.Warn("element-" + e.Name.LocalName, L.F("HM_Unsupported", e.Name.LocalName, _topic));

        /// <summary>The Markdown of a topic: its title (the header's heading, else the given one) and its body.</summary>
        public string Topic(XElement topic, string path, string caption)
        {
            _path = path;
            _topic = Path.GetFileNameWithoutExtension(path);
            var body = topic.Element("body");
            string? heading = null;
            foreach (var para in body?.Element("header")?.Elements("para") ?? [])
            {
                var text = Heading(para, null);
                if (text.Length > 0) { heading = text; break; }
            }
            heading ??= topic.Element("title")?.Value.Trim() is { Length: > 0 } t ? Escape(t) : Escape(caption);
            var blocks = new List<string> { "# " + heading };
            if (body != null) Blocks(body.Elements().Where(e => e.Name.LocalName != "header"), blocks);
            return string.Join("\n\n", blocks) + "\n";
        }

        /// <summary>A heading's text, with the id of an anchor in it (or the one given) written as its own (<c>{#id}</c>).</summary>
        private string Heading(XElement para, string? id)
        {
            var copy = new XElement(para);
            foreach (var a in copy.Descendants("anchor").ToList())
            {
                id ??= (string?)a.Attribute("id");
                a.Remove();
            }
            var text = Plain(Render(Runs(copy, default), false));
            return text.Length > 0 && id is { Length: > 0 } ? $"{text} {{#{id}}}" : text;
        }

        /// <summary>A heading's text: on one line, without emphasis.</summary>
        private static string Plain(string markdown) =>
            Regex.Replace(markdown.Replace("\\\n", " ").Replace("**", ""), @"\s+", " ").Trim();

        /// <summary>Whether each conditional text of the paragraph starts and ends in it.</summary>
        private static bool Balanced(XElement para)
        {
            var depth = 0;
            foreach (var c in para.Descendants("conditional-text"))
            {
                var type = ((string?)c.Attribute("type") ?? "").ToUpperInvariant();
                if (type is "IF" or "IFNOT") depth++;
                else if (type == "ELSE" && depth == 0) return false;
                else if (type == "END" && --depth < 0) return false;
            }
            return depth == 0;
        }

        private static bool IsEmpty(XElement para) =>
            string.IsNullOrWhiteSpace(para.Value)
            && !para.Descendants().Any(d => d.Name.LocalName is "image" or "anchor" or "conditional-text" or "var" or "table"
                or "snippet" or "toggle" or "embedded-image" or "video");

        /// <summary>Converts block elements (paragraphs, lists, tables) into Markdown blocks.</summary>
        private void Blocks(IEnumerable<XElement> elements, List<string> output)
        {
            var items = new List<Item>();
            var code = new List<string>();
            string? anchor = null;
            void FlushList() { if (items.Count > 0) output.Add(List(items)); items.Clear(); }
            void FlushCode()
            {
                if (code.Count == 0) return;
                var fence = code.Any(l => l.Contains("```")) ? "~~~" : "```";
                output.Add(fence + "\n" + string.Join("\n", code) + "\n" + fence);
                code.Clear();
            }
            void Flush() { FlushList(); FlushCode(); }
            void Add(string block)
            {
                if (anchor != null) { block = $"<a id=\"{anchor}\"></a>" + block; anchor = null; }
                output.Add(block);
            }

            foreach (var e in elements)
            {
                switch (e.Name.LocalName)
                {
                    case "list" or "ol" or "ul":
                        FlushCode();
                        Items(e, items, 0);
                        break;
                    case "table":
                        Flush();
                        Table(e, output);
                        break;
                    case "para":
                        if (IsEmpty(e)) break;
                        var nodes = e.Nodes().Where(n => n is not XText t || !string.IsNullOrWhiteSpace(t.Value)).ToList();
                        if (nodes.All(n => n is XElement { Name.LocalName: "conditional-text" }))
                        {
                            Flush();
                            foreach (var m in nodes.Cast<XElement>()) output.Add(Marker(m));
                            break;
                        }
                        if (nodes.All(n => n is XElement { Name.LocalName: "anchor" }))
                        {
                            Flush();
                            anchor = (string?)((XElement)nodes[0]).Attribute("id");
                            break;
                        }
                        if (!Balanced(e) && nodes.Any(n => n is XElement { Name.LocalName: "conditional-text" }))
                        {
                            // conditional text that goes on past the paragraph: its markers stand between the paragraph's parts
                            Flush();
                            var parts = new List<XElement>();
                            var part = new XElement(e.Name, e.Attributes());
                            foreach (var n in e.Nodes())
                            {
                                if (n is XElement { Name.LocalName: "conditional-text" } c)
                                {
                                    if (part.Nodes().Any()) parts.Add(part);
                                    parts.Add(new XElement(e.Name, e.Attributes(), new XElement(c)));
                                    part = new XElement(e.Name, e.Attributes());
                                }
                                else part.Add(n is XElement x ? new XElement(x) : n is XText t ? new XText(t) : null);
                            }
                            if (part.Nodes().Any()) parts.Add(part);
                            Blocks(parts, output);
                            break;
                        }
                        if (nodes.Count == 1 && nodes[0] is XElement { Name.LocalName: "snippet" } snippet)
                        {
                            Flush();
                            Snippet(snippet, output);
                            break;
                        }
                        if (IsCode(e) && !e.Descendants("table").Any())
                        {
                            FlushList();
                            code.Add(string.Concat(e.DescendantNodes().OfType<XText>().Select(t => t.Value))
                                .Replace("\u00A0", " ").TrimEnd());
                            break;
                        }
                        Flush();
                        // a paragraph can hold tables between its text
                        var runs = new List<XNode>();
                        void Text()
                        {
                            if (runs.Count == 0) return;
                            var holder = new XElement(e.Name, e.Attributes(), runs);
                            runs.Clear();
                            var md = Render(Runs(holder, LookOf(e, default)), false);
                            if (md.Length == 0) return;
                            if (HeadingLevel(e) is { } level)
                            {
                                var text = Heading(holder, anchor);
                                anchor = null;
                                Add(new string('#', Math.Clamp(level, 2, 6)) + " " + text);
                            }
                            else Add(LineStarts(md));
                        }
                        foreach (var n in e.Nodes())
                        {
                            if (n is XElement { Name.LocalName: "table" } t) { Text(); Table(t, output); }
                            else runs.Add(n);
                        }
                        Text();
                        break;
                    default:
                        Flush();
                        Unsupported(e);
                        if (e.Elements("para").Any() || e.Elements("list").Any()) Blocks(e.Elements(), output);
                        break;
                }
            }
            Flush();
            if (anchor != null) output.Add($"<a id=\"{anchor}\"></a>");
        }

        /// <summary>A snippet: the body of the topic it names, in its place.</summary>
        private void Snippet(XElement snippet, List<string> output)
        {
            var src = Path.GetFileNameWithoutExtension((string?)snippet.Attribute("src") ?? "");
            if (!_topicFiles.TryGetValue(src, out var file) || _snippets.Contains(src, StringComparer.OrdinalIgnoreCase)
                || _files.Xml(file)?.Root?.Element("body") is not { } body)
            {
                _report.Warn("snippet", L.F("HM_MissingTopic", src));
                return;
            }
            _snippets.Push(src);
            Blocks(body.Elements().Where(e => e.Name.LocalName != "header"), output);
            _snippets.Pop();
        }

        private void Items(XElement list, List<Item> items, int parentLevel)
        {
            var level = (int?)list.Attribute("level") ?? parentLevel;
            var listType = ((string?)list.Attribute("listtype") ?? "").ToLowerInvariant();
            var ordered = list.Name.LocalName == "ol" || (string?)list.Attribute("type") == "ol"
                || listType is not ("" or "bullet" or "none");
            var start = (int?)list.Attribute("startfrom") ?? 1;
            foreach (var child in list.Elements())
            {
                if (child.Name.LocalName == "li")
                {
                    void Add(XElement li)
                    {
                        var text = LineStarts(Render(Runs(li, LookOf(child, default)), false));
                        if (text.Length > 0) items.Add(new Item(level, ordered, start, text));
                    }
                    if (Balanced(child) || !child.Elements("conditional-text").Any()) { Add(child); continue; }
                    // conditional text that goes on past the item: its markers stand between the items
                    var part = new XElement(child.Name, child.Attributes());
                    foreach (var n in child.Nodes())
                    {
                        if (n is XElement { Name.LocalName: "conditional-text" } c)
                        {
                            Add(part);
                            items.Add(new Item(level, ordered, start, Marker(c), true));
                            part = new XElement(child.Name, child.Attributes());
                        }
                        else part.Add(n is XElement x ? new XElement(x) : n is XText t ? new XText(t) : null);
                    }
                    Add(part);
                }
                else if (child.Name.LocalName is "list" or "ol" or "ul") Items(child, items, level + 1);
            }
        }

        private sealed class Level
        {
            public int Depth;
            public bool Ordered;
            public int Number;
            public string Indent = "";
            public string Content = "";
        }

        /// <summary>A list: the items nest by their level; a list after an empty paragraph goes on the same list.</summary>
        private static string List(List<Item> items)
        {
            var sb = new StringBuilder();
            var stack = new List<Level>();
            foreach (var item in items)
            {
                if (item.Block)
                {
                    // a block of its own ends the list; an ordered list after it goes on with its numbers
                    sb.Append('\n').Append(item.Text).Append("\n\n");
                    continue;
                }
                while (stack.Count > 0 && stack[^1].Depth > item.Level) stack.RemoveAt(stack.Count - 1);
                if (stack.Count > 0 && stack[^1].Depth == item.Level && stack[^1].Ordered != item.Ordered)
                {
                    var same = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    stack.Add(new Level { Depth = item.Level, Ordered = item.Ordered, Number = item.Start, Indent = same.Indent });
                }
                if (stack.Count == 0 || stack[^1].Depth < item.Level)
                    stack.Add(new Level { Depth = item.Level, Ordered = item.Ordered, Number = item.Start,
                        Indent = stack.Count == 0 ? "" : stack[^1].Content });
                var top = stack[^1];
                var marker = top.Ordered ? $"{top.Number++}." : "-";
                top.Content = top.Indent + new string(' ', marker.Length + 1);
                var lines = item.Text.Split('\n');
                sb.Append(top.Indent).Append(marker).Append(' ').Append(lines[0]).Append('\n');
                foreach (var l in lines.Skip(1)) sb.Append(top.Content).Append(l).Append('\n');
            }
            return sb.ToString().Trim('\n');
        }

        private string Marker(XElement e)
        {
            var names = Conditions.Names((string?)e.Attribute("value") ?? "");
            ConditionsUsed.UnionWith(names);
            return ((string?)e.Attribute("type") ?? "").ToUpperInvariant() switch
            {
                "IF" => Conditions.Open(names),
                "IFNOT" => Conditions.Open(names, not: true),
                "ELSE" => Conditions.Else,
                _ => Conditions.End,
            };
        }

        /// <summary>The pieces of a paragraph, a list item or a link.</summary>
        private List<Run> Runs(XElement container, Look look)
        {
            var runs = new List<Run>();
            foreach (var node in container.Nodes())
            {
                if (node is XText t)
                {
                    if (t.Value.Contains('\n') && string.IsNullOrWhiteSpace(t.Value)) continue;
                    Text(runs, t.Value, look);
                    continue;
                }
                if (node is not XElement e) continue;
                switch (e.Name.LocalName)
                {
                    case "text":
                        runs.AddRange(Runs(e, LookOf(e, look)));
                        break;
                    case "link":
                        var inner = Render(Runs(e, LookOf(e, look) with { Bold = look.Bold, Italic = look.Italic }), false);
                        var url = Link(e);
                        runs.Add(new Run(url == null || inner.Length == 0 ? inner : $"[{inner}]({url})", look, true));
                        break;
                    case "image":
                        runs.Add(new Run(Image(e), default, true));
                        break;
                    case "embedded-image":
                        if (EmbeddedImage(e) is { } embedded) runs.Add(new Run(embedded, default, true));
                        break;
                    case "anchor":
                        runs.Add(new Run($"<a id=\"{(string?)e.Attribute("id")}\"></a>", look, true));
                        break;
                    case "br":
                        runs.Add(new Run(Break.ToString(), look, true));
                        break;
                    case "tab":
                        runs.Add(new Run(" ", look, false));
                        break;
                    case "var":
                        Text(runs, $"<%{e.Value.Trim()}%>", look);
                        break;
                    case "conditional-text":
                        runs.Add(new Run(Marker(e), default, true));
                        break;
                    case "draft-comment":
                        break;
                    default:
                        Unsupported(e);
                        Text(runs, e.Value, look);
                        break;
                }
            }
            return runs;
        }

        /// <summary>Text, with the variables it names (<c>&lt;%NAME%&gt;</c>) as ours (<c>{{NAME}}</c>).</summary>
        private void Text(List<Run> runs, string text, Look look)
        {
            text = text.Replace('\r', ' ').Replace('\n', ' ');
            var at = 0;
            foreach (Match m in VariableUse.Matches(text))
            {
                if (m.Index > at) runs.Add(new Run(text[at..m.Index], look, false));
                at = m.Index + m.Length;
                if (Variable(m.Groups[1].Value) is { } md) runs.Add(new Run(md, look, true));
                else runs.Add(new Run(m.Value, look, false));
            }
            if (at < text.Length) runs.Add(new Run(text[at..], look, false));
        }

        /// <summary>Ours for a variable of the project or a built-in one we know; null to leave the text as it is.</summary>
        private string? Variable(string name)
        {
            if (_defined.ContainsKey(name)) return "{{" + name + "}}";
            switch (name.ToUpperInvariant())
            {
                case "TITLE":
                    Variables["TITLE"] = _title;
                    return "{{TITLE}}";
                case "HMFIGURECOUNTER":
                    return "";
                default:
                    _report.Warn("variable-" + name, L.F("HM_UnknownVariable", name, _topic));
                    return null;
            }
        }

        private string? Link(XElement e)
        {
            var type = ((string?)e.Attribute("type") ?? "").ToLowerInvariant();
            var href = ((string?)e.Attribute("href") ?? "").Trim();
            var anchor = (string?)e.Attribute("anchor");
            switch (type)
            {
                case "topiclink":
                    if (href.Length == 0) return anchor is { Length: > 0 } ? "#" + anchor : null;
                    if (_pathOf.TryGetValue(Path.GetFileNameWithoutExtension(href), out var target))
                        return Url(Paths.Relative(_path, target) + (anchor is { Length: > 0 } ? "#" + anchor : ""));
                    _report.Warn("link-topic", L.F("HM_MissingLinkTopic", href, _topic));
                    return null;
                case "weblink":
                    // <%LINK_CAPTION%> in the address: the address is the link's own text (a web address, an email)
                    href = Regex.Replace(href, "<%LINK_CAPTION%>", _ => e.Value.Trim(), RegexOptions.IgnoreCase);
                    return href.Length == 0 ? null : Url(href);
                default:
                    _report.Warn("link-" + type, L.F("HM_UnsupportedLink", type, href, _topic));
                    return null;
            }
        }

        private static string Url(string url) =>
            url.IndexOfAny([' ', '(', ')', '<', '>']) >= 0 ? "<" + url.Replace("<", "%3C").Replace(">", "%3E") + ">" : url;

        /// <summary>An image, copied to docs/images/: its caption is its text (a figure), its scale its width.</summary>
        private string Image(XElement e)
        {
            var src = ((string?)e.Attribute("src") ?? "").Trim();
            var caption = e.Element("caption")?.Value ?? "";
            caption = FigureCounter.Replace(caption, "");
            var alt = new List<Run>();
            Text(alt, caption.Trim(), default);
            var altText = Render(alt, false).Replace(Break.ToString(), " ");
            var path = ImageFile(src);
            var title = "";
            if (double.TryParse(((string?)e.Attribute("width") ?? "").TrimEnd('p', 'x'), NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && w > 0)
            {
                var scale = double.TryParse(((string?)e.Attribute("scale") ?? "").TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 100;
                var percent = (int)Math.Round(w * scale / 100 / TextWidth * 100);
                if (percent < 100) title = $" \"width={Math.Max(5, percent)}%\"";
            }
            return $"![{altText}]({Url(Paths.Relative(_path, path))}{title})";
        }

        /// <summary>A picture kept inside the topic (a bitmap, base64): written to docs/images/ as a PNG.</summary>
        private string? EmbeddedImage(XElement e)
        {
            byte[]? png = null;
            try { png = Impict.ToPng(Convert.FromBase64String(Regex.Replace(e.Value, @"\s", "")), out _); }
            catch (FormatException) { }
            if (png == null)
            {
                _report.Warn("image-embedded", L.F("HM_UnreadableImpict", _topic));
                return null;
            }
            var stem = Paths.Slug(Path.GetFileNameWithoutExtension(_path)) is { Length: > 0 } slug ? slug : "image";
            var file = stem + ".png";
            for (var k = 2; !_imageNames.Add(file); k++) file = $"{stem}-{k}.png";
            var target = Path.Combine(_docs, "images", file);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, png);
            ImagesCopied++;
            return $"![]({Url(Paths.Relative(_path, "images/" + file))})";
        }

        /// <summary>The image's path from docs/; it is copied there from the search path, the project's folder or its baggage.</summary>
        private string ImageFile(string src)
        {
            var name = Path.GetFileName(src.Replace('\\', '/'));
            if (_copied.TryGetValue(name, out var done)) return done;
            var ext = Path.GetExtension(name).ToLowerInvariant();
            // an Impict screenshot (.ipp) becomes a PNG
            var impict = ext == ".ipp";
            if (impict) ext = ".png";
            var stem = Paths.Slug(Path.GetFileNameWithoutExtension(name));
            var file = stem + ext;
            for (var k = 2; !_imageNames.Add(file); k++) file = $"{stem}-{k}{ext}";
            var path = "images/" + file;
            _copied[name] = path;
            if (ImageFiles().TryGetValue(name, out var read))
            {
                var bytes = read();
                if (impict)
                {
                    if (Impict.ToPng(bytes, out var partial) is not { } png)
                    {
                        _report.Warn("image-ipp", L.F("HM_UnreadableImpict", name));
                        return path;
                    }
                    if (partial) _report.Warn("image-ipp-callouts", L.F("HM_ImpictWithoutCallouts", name));
                    bytes = png;
                }
                var target = Path.Combine(_docs, "images", file);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, bytes);
                ImagesCopied++;
            }
            else _report.Warn("image", L.F("HM_MissingImage", name));
            return path;
        }

        private Dictionary<string, Func<byte[]>> ImageFiles()
        {
            if (_imageFiles != null) return _imageFiles;
            _imageFiles = new(StringComparer.OrdinalIgnoreCase);
            // each folder of the search path from the project's folder; for a project moved down from where it was made,
            // from the folders above it
            var bases = new List<string> { _files.Folder };
            for (var up = Directory.GetParent(_files.Folder); up != null && bases.Count < 5; up = up.Parent) bases.Add(up.FullName);
            var folders = _searchPath
                .Select(p => bases.Select(b => Path.GetFullPath(Path.Combine(b, p.Replace('\\', Path.DirectorySeparatorChar)))).FirstOrDefault(Directory.Exists))
                .OfType<string>()
                .Append(_files.Folder);
            foreach (var folder in folders.Where(Directory.Exists))
                foreach (var f in Directory.EnumerateFiles(folder))
                    _imageFiles.TryAdd(Path.GetFileName(f), () => File.ReadAllBytes(f));
            foreach (var (k, bytes) in _files.Entries)
                _imageFiles.TryAdd(Path.GetFileName(k), () => bytes);
            // then anywhere under the project's folder: projects often keep images in folders their search path misses
            var images = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".svg", ".webp", ".tif", ".tiff", ".ico", ".ipp" };
            foreach (var root in _extraImages.Prepend(_files.Folder).Where(Directory.Exists))
                try
                {
                    foreach (var f in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                        if (images.Contains(Path.GetExtension(f)))
                            _imageFiles.TryAdd(Path.GetFileName(f), () => File.ReadAllBytes(f));
                }
                catch (IOException) { }
            return _imageFiles;
        }

        /// <summary>A table: a pipe table with its merged cells (<c>&lt;</c>, <c>^</c>); one of a single cell is a callout.</summary>
        private void Table(XElement table, List<string> output)
        {
            var rows = table.Elements().Where(r => r.Name.LocalName is "thead" or "tr").Select(r => r.Elements("td").ToList()).ToList();
            if (rows.Count == 0) return;
            if (rows.Count == 1 && rows[0].Count == 1)
            {
                // a cell that only frames a table: the table
                if (!((string?)table.Attribute("styleclass") ?? "").StartsWith("Callout", StringComparison.OrdinalIgnoreCase)
                    && Framed(rows[0][0]) is { } inner)
                {
                    Table(inner, output);
                    return;
                }
                Callout(table, rows[0][0], output);
                return;
            }
            if (rows.Any(r => r.Any(td => td.Descendants("table").Any())))
            {
                // a pipe table cannot hold a table in a cell: an HTML table, whose cells hold Markdown
                HtmlTable(rows, output);
                return;
            }
            var cells = new Dictionary<(int Row, int Column), string>();
            for (var r = 0; r < rows.Count; r++)
            {
                var c = 0;
                foreach (var td in rows[r])
                {
                    while (cells.ContainsKey((r, c))) c++;
                    var columns = Math.Max(1, (int?)td.Attribute("colspan") ?? 1);
                    var spanRows = Math.Max(1, (int?)td.Attribute("rowspan") ?? 1);
                    cells[(r, c)] = Cell(td);
                    for (var i = 0; i < spanRows; i++)
                        for (var j = 0; j < columns; j++)
                            if (i > 0 || j > 0) cells[(r + i, c + j)] = i > 0 ? Tables.MergeUp : Tables.MergeLeft;
                    c += columns;
                }
            }
            var rowCount = cells.Keys.Max(k => k.Row) + 1;
            var columnCount = cells.Keys.Max(k => k.Column) + 1;
            var sb = new StringBuilder();
            for (var r = 0; r < rowCount; r++)
            {
                sb.Append('|');
                for (var c = 0; c < columnCount; c++) sb.Append(' ').Append(cells.GetValueOrDefault((r, c), "")).Append(" |");
                sb.Append('\n');
                if (r == 0) sb.Append('|').Append(string.Concat(Enumerable.Repeat(" --- |", columnCount))).Append('\n');
            }
            output.Add(sb.ToString().TrimEnd('\n'));
        }

        /// <summary>The only table in the cell when the cell holds nothing else (no text, no other table).</summary>
        private static XElement? Framed(XElement td)
        {
            var tables = td.Descendants("table").ToList();
            if (tables.Count == 0 || tables.Any(t => t != tables[0] && !t.Ancestors("table").Contains(tables[0]))) return null;
            var outside = td.DescendantNodes().Where(n => !n.Ancestors("table").Contains(tables[0]) && n != tables[0]);
            return outside.All(n => n is XElement { Name.LocalName: "para" or "br" } || n is XText t && string.IsNullOrWhiteSpace(t.Value))
                ? tables[0]
                : null;
        }

        /// <summary>A table as HTML (see <see cref="HtmlTables"/>): each cell holds its blocks as Markdown.</summary>
        private void HtmlTable(List<List<XElement>> rows, List<string> output)
        {
            var sb = new StringBuilder("<table>");
            foreach (var row in rows)
            {
                sb.Append("\n<tr>");
                foreach (var td in row)
                {
                    var tag = td.Parent?.Name.LocalName == "thead" ? "th" : "td";
                    sb.Append('\n').Append('<').Append(tag);
                    if ((int?)td.Attribute("colspan") is > 1 and var columns) sb.Append($" colspan=\"{columns}\"");
                    if ((int?)td.Attribute("rowspan") is > 1 and var spanRows) sb.Append($" rowspan=\"{spanRows}\"");
                    sb.Append('>');
                    var blocks = new List<string>();
                    Blocks(td.Elements(), blocks);
                    if (blocks.Count > 0) sb.Append("\n\n").Append(string.Join("\n\n", blocks)).Append("\n\n");
                    sb.Append("</").Append(tag).Append('>');
                }
                sb.Append("\n</tr>");
            }
            output.Add(sb.Append("\n</table>").ToString());
        }

        /// <summary>A cell's text on one line: its paragraphs and items joined with &lt;br&gt;.</summary>
        private string Cell(XElement td)
        {
            var parts = new List<string>();
            void Add(XElement e)
            {
                switch (e.Name.LocalName)
                {
                    case "para":
                        if (e.Element("table") != null) _report.Warn("nested-table", L.F("HM_NestedTable", _topic));
                        var md = Render(Runs(e, LookOf(e, default)), true);
                        if (md.Length > 0) parts.Add(md);
                        break;
                    case "list" or "ol" or "ul":
                        var items = new List<Item>();
                        Items(e, items, 0);
                        parts.AddRange(items.Select(i => (i.Ordered ? "" : "• ") + i.Text.Replace("\\\n", "<br>")));
                        break;
                    default:
                        Unsupported(e);
                        break;
                }
            }
            foreach (var e in td.Elements()) Add(e);
            var text = string.Join("<br>", parts).Replace("\n", " ").Replace("|", "\\|");
            return text == Tables.MergeUp ? "\\^" : text;
        }

        private void Callout(XElement table, XElement td, List<string> output)
        {
            var kind = (string?)table.Attribute("styleclass") is { } cls && cls.StartsWith("Callout ", StringComparison.OrdinalIgnoreCase)
                ? cls["Callout ".Length..].Trim().ToUpperInvariant()
                : "NOTE";
            var content = td.Elements().ToList();
            var title = "";
            if (content.FirstOrDefault() is { Name.LocalName: "para" } first
                && string.Equals((string?)first.Attribute("styleclass"), "Callout Title", StringComparison.OrdinalIgnoreCase))
            {
                title = " " + Plain(Render(Runs(first, default), false));
                content.RemoveAt(0);
            }
            var inner = new List<string>();
            Blocks(content, inner);
            var sb = new StringBuilder($"> [!{kind}]{title}");
            foreach (var block in inner)
            {
                sb.Append("\n>");
                foreach (var line in block.Split('\n')) sb.Append("\n> ").Append(line);
            }
            output.Add(sb.ToString());
        }

        /// <summary>
        /// The Markdown of the pieces: bold and italic as <c>**</c> and <c>*</c> around the longest stretches that have them
        /// (the spaces at their ends left outside), monospaced text as code.
        /// </summary>
        private static string Render(List<Run> runs, bool cell)
        {
            var md = Emphasis(runs, 0);
            md = md.Trim();
            return md.Replace(Break.ToString(), cell ? "<br>" : "\\\n");
        }

        private static bool Has(Run r, int level) => level switch
        {
            0 => r.Look.Bold,
            1 => r.Look.Italic,
            _ => r.Look.Code && !r.Markdown,
        };

        private static string Emphasis(List<Run> runs, int level)
        {
            if (level == 3) return string.Concat(runs.Select(r => r.Markdown ? r.Text : Escape(r.Text)));
            var sb = new StringBuilder();
            for (var i = 0; i < runs.Count;)
            {
                bool Starts(Run r) => Has(r, level) && !string.IsNullOrWhiteSpace(r.Text);
                var has = Starts(runs[i]);
                var j = i + 1;
                // a stretch: the runs that have it, and the spaces between them; or the runs up to the next stretch
                if (has)
                {
                    while (j < runs.Count && (Has(runs[j], level) || string.IsNullOrWhiteSpace(runs[j].Text) && !runs[j].Markdown)) j++;
                    while (j > i + 1 && !Has(runs[j - 1], level)) j--;
                }
                else while (j < runs.Count && !Starts(runs[j])) j++;
                var group = runs.GetRange(i, j - i);
                if (!has) sb.Append(Emphasis(group, level + 1));
                else if (level == 2) sb.Append(Code(string.Concat(group.Select(r => r.Text))));
                else sb.Append(Wrap(Emphasis(group, level + 1), level == 0 ? "**" : "*"));
                i = j;
            }
            return sb.ToString();
        }

        private static string Wrap(string inner, string mark)
        {
            var core = inner.Trim();
            if (core.Length == 0) return inner;
            var lead = inner[..(inner.Length - inner.TrimStart().Length)];
            var trail = inner[inner.TrimEnd().Length..];
            return lead + mark + core + mark + trail;
        }

        private static string Code(string text)
        {
            text = text.Replace('\u00A0', ' ');
            var core = text.Trim();
            if (core.Length == 0) return text;
            var lead = text[..(text.Length - text.TrimStart().Length)];
            var trail = text[text.TrimEnd().Length..];
            var fence = "`";
            while (core.Contains(fence)) fence += "`";
            var pad = core.StartsWith('`') || core.EndsWith('`') ? " " : "";
            return lead + fence + pad + core + pad + fence + trail;
        }

        /// <summary>Text with what Markdown would read as marks escaped.</summary>
        public static string Escape(string text)
        {
            var sb = new StringBuilder(text.Length + 8);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>'
                    || c == '&' && Entity().IsMatch(text.AsSpan(i)))
                    sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }

        [GeneratedRegex(@"^&(#\d+|#x[0-9a-f]+|[a-z][a-z0-9]*);", RegexOptions.IgnoreCase)]
        private static partial Regex Entity();

        /// <summary>Escapes what a line would start a block with (a heading, a list, a quote).</summary>
        private static string LineStarts(string md) =>
            string.Join('\n', md.Split('\n').Select(line =>
            {
                var l = line.TrimStart(' ', '\t');
                if (l.Length == 0) return l;
                if (l[0] is '#' or '+' or '-' or '=' or '|') return "\\" + l;
                var m = Regex.Match(l, @"^(\d{1,9})([.)])(\s|$)");
                return m.Success ? m.Groups[1].Value + "\\" + l[m.Groups[1].Length..] : l;
            }));
    }
}
