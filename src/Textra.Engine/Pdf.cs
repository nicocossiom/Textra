using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Markdig.Extensions.Alerts;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.Engine;

/// <summary>Prepared Markdown to Typst, with the document template template/manual.typ.</summary>
public sealed class Typst
{
    /// <summary>A screenshot this wide (or wider) takes the full width of the page.</summary>
    private const int ReferenceWidthPx = 1000;
    private static readonly Regex PageIdInvalid = new("[^a-z0-9]+", RegexOptions.Compiled);
    private static readonly Regex SvgWidthAttr = new(@"^<svg\b[^>]*?\bwidth=""([\d.]+)""", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly ConcurrentDictionary<string, (long WriteTicks, long Length, string Width)> WidthCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly Manual _m;
    private readonly ManualWords _w;
    private readonly StringBuilder _s = new(16384);
    private readonly HashSet<string> _labels = [];
    private readonly Dictionary<string, string> _pageIds = new(StringComparer.OrdinalIgnoreCase);
    private Page _p = null!;
    private bool _firstTitle;

    private Typst(Manual m) { _m = m; _w = ManualWords.For(m.Config.Language); }

    private string PageId(string path)
    {
        if (_pageIds.TryGetValue(path, out var id)) return id;
        return _pageIds[path] = "page-" + PageIdInvalid.Replace(path.ToLowerInvariant(), "-").Trim('-');
    }

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "").Replace("\t", "\\t") + "\"";

    private void AppendQuoted(ReadOnlySpan<char> s)
    {
        _s.Append('"');
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            switch (c)
            {
                case '\\': _s.Append(@"\\"); break;
                case '"': _s.Append(@"\"""); break;
                case '\n': _s.Append(@"\n"); break;
                case '\r': break;
                case '\t': _s.Append(@"\t"); break;
                default: _s.Append(c); break;
            }
        }
        _s.Append('"');
    }

    private static bool NeedsEscape(char c) => c is '\\' or '#' or '[' or ']' or '*' or '_' or '`' or '$' or '<' or '>' or '@' or '~' or '=' or '-' or '+' or '/' or ';';

    private static string Escape(string s)
    {
        var r = new StringBuilder(s.Length + 8);
        foreach (var c in s)
        {
            if (NeedsEscape(c)) r.Append('\\');
            r.Append(c);
        }
        return r.ToString();
    }

    private void AppendEscaped(ReadOnlySpan<char> s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (NeedsEscape(c)) _s.Append('\\');
            _s.Append(c);
        }
    }

    private string RootPath(string file) => "/" + Path.GetRelativePath(_m.Project.Root, file).Replace('\\', '/');

    private static string Width(string file)
    {
        var info = new FileInfo(file);
        if (!info.Exists) return "100%";
        var ticks = info.LastWriteTimeUtc.Ticks;
        var length = info.Length;
        if (WidthCache.TryGetValue(file, out var cached) && cached.WriteTicks == ticks && cached.Length == length)
            return cached.Width;
        string width = "100%";
        Span<byte> header = stackalloc byte[24];
        using (var f = File.OpenRead(file))
        {
            if (f.ReadAtLeast(header, 24, false) >= 24 && header[1] == 'P')
            {
                var px = BinaryPrimitives.ReadInt32BigEndian(header[16..]);
                width = $"{Math.Min(100, (int)Math.Round(px * 100.0 / ReferenceWidthPx))}%";
            }
        }
        if (WidthCache.Count > 1024) WidthCache.Clear();
        WidthCache[file] = (ticks, length, width);
        return width;
    }

    private string? Image(LinkInline l)
    {
        var url = Uri.UnescapeDataString(l.Url ?? "");
        if (Paths.IsExternal(url)) return null;
        var file = _m.FilePath(Paths.Resolve(_p.RelativePath, url));
        if (!File.Exists(file)) return null;
        var width = Manual.RequestedWidth(l) is { } n ? $"{n}%" : Width(file);
        return $"image({Quote(RootPath(file))}, width: {width})";
    }

    private void InLine(ContainerInline? container)
    {
        if (container == null) return;
        foreach (var i in container) InLine(i);
    }

    private void InLine(Inline inline)
    {
        switch (inline)
        {
            case LiteralInline l:
                if (!l.Content.IsEmpty) AppendEscaped(l.Content.Text.AsSpan(l.Content.Start, l.Content.Length));
                break;
            case CodeInline c:
                _s.Append("#raw(");
                AppendQuoted(c.Content);
                _s.Append(");");
                break;
            case LineBreakInline b: _s.Append(b.IsHard ? "#linebreak();" : " "); break;
            case HtmlEntityInline h:
                if (!h.Transcoded.IsEmpty) AppendEscaped(h.Transcoded.Text.AsSpan(h.Transcoded.Start, h.Transcoded.Length));
                break;
            case HtmlInline h:
                if (h.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase)) _s.Append("#linebreak();");
                else if (Anchors.Of(h) is { } anchor)
                    _s.Append(
                        $"#metadata(none)<{Anchors.TypstLabel(PageId(_p.RelativePath), anchor)}>"
                    );
                break;
            case AutolinkInline a: _s.Append($"#link({Quote((a.IsEmail ? "mailto:" : "") + a.Url)});"); break;
            case EmphasisInline e:
                _s.Append(e.DelimiterCount >= 2 ? "#strong[" : "#emph[");
                InLine((ContainerInline)e);
                _s.Append("];");
                break;
            case LinkInline { IsImage: true } img:
                if (Image(img) is { } code) _s.Append($"#box({code});");
                else AppendEscaped(Manual.PlainText((Inline)img));
                break;
            case LinkInline l: Link(l); break;
            case ContainerInline c: InLine(c); break;
        }
    }

    private void Link(LinkInline l)
    {
        var url = l.Url ?? "";
        if (_m.ReferencedFigure(_p.RelativePath, url) is { } f)
        {
            _s.Append($"#ref(<{f.Anchor}>);");
            return;
        }
        string? target = null;
        if (Paths.IsExternal(url)) target = Quote(url);
        else
        {
            var parts = url.Split('#', 2);
            var path =
                parts[0].Length == 0
                    ? _p.RelativePath
                    : Paths.Resolve(_p.RelativePath, Uri.UnescapeDataString(parts[0]));
            var anchor =
                parts.Length > 1
                    ? Anchors.TypstLabel(PageId(path), Uri.UnescapeDataString(parts[1]))
                    : null;
            if (anchor != null && _labels.Contains(anchor))
                target = $"<{anchor}>";
            else
            if (_labels.Contains(PageId(path))) target = $"<{PageId(path)}>";
        }
        if (target != null) _s.Append($"#link({target})[");
        InLine((ContainerInline)l);
        if (target != null) _s.Append("];");
    }

    private void Children(ContainerBlock c)
    {
        foreach (var b in c) Block(b);
    }

    private void Block(Block block)
    {
        switch (block)
        {
            case HeadingBlock h:
                var level = Math.Max(1, h.Level + _p.Topic.Depth - 1);
                if (_p.HeadingIds.TryGetValue(h, out var id))
                    _s.Append(
                        $"#metadata(none)<{Anchors.TypstLabel(PageId(_p.RelativePath), id)}>\n"
                    );
                _s.Append($"#heading(level: {level})[");
                InLine(h.Inline);
                _s.Append(']');
                if (_firstTitle) { _s.Append($" <{PageId(_p.RelativePath)}>"); _firstTitle = false;
                    // the page of each keyword, for the alphabetical index
                    if (_m.Config.KeywordIndex)
                        foreach (var k in _p.Topic.Data.Keywords.Where(k => k.Trim().Length > 0))
                            _s.Append($"#metadata({Quote(k.Trim())})<manual-keyword>"); }
                _s.Append("\n\n");
                break;
            case ParagraphBlock p when _m.BlockFigure.TryGetValue(p, out var f):
                var image = Image(Manual.ImageOnly(p)!) ?? $"[{Escape(_w.ImageNotAvailable)}]";
                _s.Append($"#figure({image}, kind: image, caption: [{Escape(f.Caption)}]) <{f.Anchor}>\n\n");
                break;
            case ParagraphBlock p:
                InLine(p.Inline);
                _s.Append("\n\n");
                break;
            case AlertBlock a:
                var type = a.Kind.ToString().ToLowerInvariant();
                // a section that folds in the help is open on paper
                var title = a is Callout { Title.Length: > 0 } callout ? callout.Title : _w.Callout(type);
                _s.Append($"#alert(kind: \"{type}\", title: {Quote(title)})[\n");
                Children(a);
                _s.Append("]\n\n");
                break;
            case QuoteBlock q:
                _s.Append("#quote(block: true)[\n");
                Children(q);
                _s.Append("]\n\n");
                break;
            case ListBlock l:
                var tight = l.IsLoose ? "false" : "true";
                if (l.IsOrdered)
                    _s.Append($"#enum(tight: {tight}, start: {(int.TryParse(l.OrderedStart, out var n) ? n : 1)},\n");
                else _s.Append($"#list(tight: {tight},\n");
                foreach (var item in l.Cast<ListItemBlock>())
                {
                    _s.Append("[\n");
                    Children(item);
                    _s.Length -= _s.Length > 1 && _s[^1] == '\n' && _s[^2] == '\n' ? 1 : 0;
                    _s.Append("],\n");
                }
                _s.Append(")\n\n");
                break;
            case Table t: Table(t); break;
            case FencedCodeBlock d when Diagrams.IsDiagram(d): Diagram(d); break;
            case CodeBlock c:
                var lang = (c as FencedCodeBlock)?.Info;
                _s.Append($"#raw(block: true, {(string.IsNullOrEmpty(lang) ? "" : $"lang: {Quote(lang)}, ")}{Quote(c.Lines.ToString())})\n\n");
                break;
            case ThematicBreakBlock: _s.Append("#line(length: 100%, stroke: 0.5pt)\n\n"); break;
            case HtmlBlock or LinkReferenceDefinitionGroup: break;
            case ContainerBlock c: Children(c); break;
        }
    }

    /// <summary>A diagram this wide (in SVG px) takes the width of the text: the font ends up at about 8.5 pt.</summary>
    private const int DiagramWidthPx = 750;

    private void Diagram(FencedCodeBlock d)
    {
        var (svg, error) = Diagrams.Draw(Diagrams.Code(d), flat: true);
        if (svg == null)
        {
            // the problem is already in the list of problems; the PDF shows where
            _s.Append($"#block(stroke: 0.5pt + rgb(\"#df0024\"), inset: 8pt, width: 100%)[#strong[{Escape(_w.DiagramWithErrors)}:] {Escape(error!.Message)}]\n\n");
            return;
        }
        var px = double.TryParse(SvgWidthAttr.Match(svg).Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w) ? w : DiagramWidthPx;
        var width = $"{Math.Clamp((int)Math.Round(px * 100 / DiagramWidthPx), 10, 100)}%";
        var image = $"image(bytes({Quote(svg)}), format: \"svg\", width: {width})";
        if (_m.BlockFigure.TryGetValue(d, out var f))
            _s.Append($"#figure({image}, kind: image, caption: [{Escape(f.Caption)}]) <{f.Anchor}>\n\n");
        else _s.Append($"#align(center, {image})\n\n");
    }

    private void Table(Table t)
    {
        var rows = t.OfType<TableRow>().ToList();
        var columns = rows.Max(f => f.Count);
        if (Tables.HasMerges(t))
        {
            MergedTable(t, rows, columns);
            return;
        }
        // widths in proportion to the longest content of each column, within limits
        var weights = Enumerable.Range(0, columns)
            .Select(c => Math.Clamp(rows.Max(f => c < f.Count ? Manual.PlainText(f[c]).Length : 0), 8, 60)).ToList();
        _s.Append($"#table(columns: ({string.Join(", ", weights.Select(p => p + "fr"))},), align: left,\n");
        foreach (var row in rows)
        {
            if (row.IsHeader) _s.Append("table.header(");
            for (var c = 0; c < columns; c++)
            {
                _s.Append('[');
                if (c < row.Count && row[c] is TableCell cell)
                    foreach (var b in cell)
                        if (b is ParagraphBlock p) InLine(p.Inline);
                        else Block(b);
                _s.Append("], ");
            }
            if (row.IsHeader) _s.Append("),");
            _s.Append('\n');
        }
        _s.Append(")\n\n");
    }

    private void Cell(TableCell? cell)
    {
        if (cell == null)
            return;
        foreach (var b in cell)
            if (b is ParagraphBlock p)
                InLine(p.Inline);
            else
                Block(b);
    }

    private void MergedTable(Table t, List<TableRow> rows, int columns)
    {
        var weights = Enumerable
            .Range(0, columns)
            .Select(c =>
                Math.Clamp(
                    rows.Max(f =>
                        c < f.Count && !Tables.IsMarker(Manual.PlainText(f[c]).Trim())
                            ? Manual.PlainText(f[c]).Length
                            : 0
                    ),
                    8,
                    60
                )
            )
            .ToList();
        _s.Append(
            $"#table(columns: ({string.Join(", ", weights.Select(p => p + "fr"))},), align: left,\n"
        );
        var layout = Tables.Layout(t);
        var header = rows.TakeWhile(r => r.IsHeader).Count();
        for (var i = 0; i < rows.Count; i++)
        {
            if (i == 0 && header > 0)
                _s.Append("table.header(");
            foreach (var span in layout[i])
            {
                if (span.Columns > 1 || span.Rows > 1)
                    _s.Append($"table.cell(colspan: {span.Columns}, rowspan: {span.Rows})");
                _s.Append('[');
                Cell(span.Cell);
                _s.Append("], ");
            }
            if (header > 0 && i == header - 1)
                _s.Append("),");
            _s.Append('\n');
        }
        _s.Append(")\n\n");
    }

    /// <summary>The alphabetical index of the keywords, after the manual's text.</summary>
    private void KeywordIndex()
    {
        _s.Append(
            $$"""
            #pagebreak(weak: true)
            #heading(level: 1, numbering: none)[{{Escape(_w.KeywordIndex)}}]
            #context {
              let found = (:)
              for e in query(<manual-keyword>) {
                found.insert(e.value, found.at(e.value, default: ()) + (e.location(),))
              }
              let letter = none
              columns(2, for k in found.keys().sorted(key: k => lower(k)) {
                let first = upper(k.clusters().first())
                if first != letter {
                  letter = first
                  block(above: 1em, below: 0.4em, text(weight: "bold", first))
                }
                let seen = ()
                let pages = ()
                for l in found.at(k) {
                  let n = counter(page).at(l).first()
                  if n not in seen { seen.push(n); pages.push(link(l, str(n))) }
                }
                block(above: 0.3em, below: 0.3em, breakable: false)[#k #h(0.4em) #pages.join(", ")]
              })
            }

            """
        );
    }

    /// <summary>The whole main.typ document.</summary>
    public static string Generate(Manual m, string templatePath, string dataPath, bool withPositions = false)
    {
        var t = new Typst(m);
        var pages = m.Pages.Where(p => !p.Topic.IsStart || m.Pages.Count == 1).ToList();
        foreach (var p in pages.Where(p => p.Blocks.Any(b => b.Block is HeadingBlock))) t._labels.Add(t.PageId(p.RelativePath));
        foreach (var p in pages)
        {
            var pageId = t.PageId(p.RelativePath);
            foreach (var id in p.HeadingIds.Values)
                t._labels.Add(Anchors.TypstLabel(pageId, id));
            foreach (var (block, _) in p.Blocks)
            foreach (var (_, id) in Anchors.InText(block))
                t._labels.Add(Anchors.TypstLabel(pageId, id));
        }
        t._s.Append($"#import {Quote(templatePath)}: manual, alert\n#show: manual.with(data: json({Quote(dataPath)}))\n\n");
        foreach (var p in pages)
        {
            t._p = p;
            t._firstTitle = true;
            foreach (var (block, line) in p.Blocks)
            {
                t.Block(block);
                // invisible mark after each block: the page it ends on, so that the PDF follows the cursor
                if (withPositions) t._s.Append($"#context [#metadata((r: {Quote(p.RelativePath)}, l: {line}, p: here().page()))<position>]\n\n");
            }
        }
        if (m.Config.KeywordIndex && pages.Any(p => p.Topic.Data.Keywords.Count > 0))
            t.KeywordIndex();
        return t._s.ToString();
    }

    /// <summary>
    /// The data.json the template reads: the document data of manual.yml, the manual's language (<c>lang</c>) and the
    /// words the template adds in that language (<c>labels</c>), so that the template has no text of its own.
    /// </summary>
    public static string JsonData(DocumentData d, ManualWords w) => JsonSerializer.Serialize(new
    {
        lang = w.Language,
        labels = new
        {
            figure = w.Figure, table = w.Table, contents = w.Contents, page = w.Page, of = w.Of, code = w.Code,
            version = w.Version, app_version = w.AppVersion, date = w.Date, prepared_by = w.PreparedBy,
            approved_by = w.ApprovedBy, authorized_by = w.AuthorizedBy, status_sheet = w.StatusSheet, changes = w.Changes,
            note = w.Note,
        },
        project = d.Project, file_number = d.Dossier, classification = d.Classification, prepared_by = d.PreparedBy,
        approved_by = d.ApprovedBy, authorized_by = d.AuthorizedBy, title = d.Title, subtitle = d.Subtitle,
        short_name = d.ShortName, code = d.Code, version = d.Version, app_version = d.AppVersion,
        date = d.Date, internal_code = d.InternalCode,
        history = d.History.Select(h => new { version = h.Version, date = h.Date, changes = h.Changes }),
    }, JsonOptions);

    /// <summary>typst.exe: given by TEXTRA_TYPST, next to the app or on the PATH.</summary>
    public static string Executable()
    {
        var candidates = new[] { Environment.GetEnvironmentVariable("TEXTRA_TYPST"), Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "typst.exe" : "typst") };
        return candidates.FirstOrDefault(c => c != null && File.Exists(c)) ?? "typst";
    }

    /// <summary>Generates the PDF, for an edition or an export.</summary>
    public static string Build(Manual m, string? target = null, string templateName = "manual.typ")
    {
        var (main, root) = Prepare(m, withPositions: false, templateName);
        var pdf = target ?? Path.Combine(m.Project.OutputFolder, m.Name, $"{m.Config.Document.Code}-v{m.Config.Document.Version}.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(pdf)!);
        var temp = pdf + "." + Guid.NewGuid().ToString("N") + ".pdf";
        try
        {
            Run(["compile", "--root", root, main, temp], L.T("Pdf_CannotGenerate"));
            File.Move(temp, pdf, true);
        }
        finally { File.Delete(temp); }
        return pdf;
    }

    /// <summary>
    /// The pages for the preview's viewer, as SVG in <paramref name="pages"/> (p1.svg, p2.svg…), and the page each block
    /// falls on (topic, line from 0, page from 1). Compile the pages, position map and selectable text in parallel.
    /// </summary>
    public static List<(string RelativePath, int Line, int Page)> Preview(Manual m, string pages)
    {
        var (main, root) = Prepare(m, withPositions: true);
        Directory.CreateDirectory(pages);
        foreach (var old in Directory.GetFiles(pages, "p*.svg")) File.Delete(old);
        var svg = Task.Run(() => Run(["compile", "--root", root, "--format", "svg", main, Path.Combine(pages, "p{p}.svg")], L.T("Pdf_CannotGeneratePages")));
        var query = Task.Run(() => Run(["query", "--root", root, main, "<position>", "--field", "value"], null));
        var text = Task.Run(() => PreviewText(root, main, pages));
        svg.GetAwaiter().GetResult();
        text.GetAwaiter().GetResult();
        var positions = new List<(string RelativePath, int Line, int Page)>();
        if (query.GetAwaiter().GetResult() is { Length: > 0 } json)
            foreach (var e in JsonDocument.Parse(json).RootElement.EnumerateArray())
                positions.Add((e.GetProperty("r").GetString()!, e.GetProperty("l").GetInt32(), e.GetProperty("p").GetInt32()));
        return positions;
    }

    /// <summary>
    /// The text of the pages for the viewer, which shows the SVGs (whose text is drawn as shapes) and puts the PDF's text
    /// on top for selection. The native viewer reads the PDF directly.
    /// </summary>
    private static void PreviewText(string root, string main, string pages)
    {
        var script = Path.Combine(pages, "text.js");
        var pdf = Path.Combine(pages, $"text-{Guid.NewGuid():N}.pdf");
        try
        {
            if (File.Exists(script)) File.Delete(script);
            if (Run(["compile", "--root", root, main, pdf], null) == null || !File.Exists(pdf)) return;
            File.Move(pdf, Path.Combine(pages, "text.pdf"), true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(pdf); } catch (IOException) { }
        }
    }

    /// <summary>Writes main.typ and data.json in the manual's pdf-work folder; the main file and the root for typst.</summary>
    private static (string Main, string Root) Prepare(Manual m, bool withPositions, string templateName = "manual.typ")
    {
        if (Path.GetFileName(templateName) != templateName || !templateName.EndsWith(".typ", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(templateName);
        var template = Path.Combine(m.Project.TemplateFolder, templateName);
        if (!File.Exists(template)) throw new FileNotFoundException(L.T("Pdf_MissingTemplate"));
        var work = Path.Combine(m.Project.OutputFolder, m.Name, "pdf-work");
        Directory.CreateDirectory(work);
        var data = Path.Combine(work, "data.json");
        File.WriteAllText(data, JsonData(m.Config.Document, ManualWords.For(m.Config.Language)));
        var main = Path.Combine(work, "main.typ");
        File.WriteAllText(main, Generate(m, t(template), t(data), withPositions));
        string t(string f) => "/" + Path.GetRelativePath(m.Project.Root, f).Replace('\\', '/');
        return (main, m.Project.Root);
    }

    /// <summary>
    /// Runs typst and returns what it wrote. If it fails: with <paramref name="failure"/>, an error with that text and
    /// typst's message; without it, null.
    /// </summary>
    private static string? Run(string[] arguments, string? failure)
    {
        var info = new ProcessStartInfo(Executable())
        {
            RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode == 0) return output.Result;
        if (failure == null) return null;
        throw new InvalidOperationException(failure + "\n" + error);
    }
}
