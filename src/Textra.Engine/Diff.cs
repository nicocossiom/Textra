using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;

namespace Textra.Engine;

/// <summary>
/// Changes of a topic seen as in the help: added and removed blocks marked in the margin and, in retouched paragraphs,
/// the words that change.
/// </summary>
public static class Diff
{
    public static string ChangeCount(int count) => L.F(count == 1 ? "Diff_Count_One" : "Diff_Count_Other", count);
    public static string UnchangedLines(int count) => L.F(count == 1 ? "Diff_UnchangedLines_One" : "Diff_UnchangedLines_Other", count);

    public static string Label(string key, params object?[] args) => L.F("Diff_" + key, args);

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex TextChunks = new(@"\w+|\s+|[^\w\s]", RegexOptions.Compiled);
    private static readonly Regex WordChunks = new(@"\w+|[ \t]+|\n|[^\w\s]", RegexOptions.Compiled);
    private static readonly Regex JoinMarks = new(@"</del><del>|</ins><ins>", RegexOptions.Compiled);
    private static readonly Regex EmptyMarks = new(@"<(ins|del)>(\s*)</\1>", RegexOptions.Compiled);
    private static readonly Regex JoinLineMarks = new(@"</mark>(\s+)<mark>", RegexOptions.Compiled);

    /// <summary>A block of the topic. <see cref="Kind"/> empty: not compared word by word (code, figures, HTML).</summary>
    private sealed record Piece(string SourceText, string Kind, int Line)
    {
        public string Key { get; } = Whitespace.Replace(SourceText, " ").Trim();
    }

    private static string Kind(Block b, string source) => b switch
    {
        ParagraphBlock when source.StartsWith("![") => "",
        ParagraphBlock => "p",
        HeadingBlock h => "h" + h.Level,
        ListBlock l => l.IsOrdered ? "ol" : "ul",
        QuoteBlock => "quote",
        Markdig.Extensions.Tables.Table => "table",
        _ => "",
    };

    private static List<Piece> Pieces(string body)
    {
        var doc = Markdown.Parse(body, Manual.Pipeline);
        return doc.Select(b =>
        {
            var source = body.Substring(b.Span.Start, Math.Min(b.Span.Length, body.Length - b.Span.Start));
            return new Piece(source, Kind(b, source), b.Line);
        }).ToList();
    }

    /// <summary>Alignment of two sequences by their longest common subsequence: (i, j) with -1 on the missing side.</summary>
    private static List<(int A, int B)> Align<T>(IReadOnlyList<T> a, IReadOnlyList<T> b, Func<T, T, bool> same)
    {
        int start = 0, endA = a.Count, endB = b.Count;
        while (start < endA && start < endB && same(a[start], b[start])) start++;
        while (endA > start && endB > start && same(a[endA - 1], b[endB - 1])) { endA--; endB--; }

        var r = new List<(int, int)>(Math.Max(a.Count, b.Count));
        for (var i = 0; i < start; i++) r.Add((i, i));

        int midA = endA - start, midB = endB - start;
        if (midA == 0)
        {
            for (var j = start; j < endB; j++) r.Add((-1, j));
        }
        else if (midB == 0)
        {
            for (var i = start; i < endA; i++) r.Add((i, -1));
        }
        else
        {
            var n = new int[midA + 1, midB + 1];
            for (var i = midA - 1; i >= 0; i--)
                for (var j = midB - 1; j >= 0; j--)
                    n[i, j] = same(a[start + i], b[start + j]) ? n[i + 1, j + 1] + 1 : Math.Max(n[i + 1, j], n[i, j + 1]);
            int x = 0, y = 0;
            while (x < midA || y < midB)
            {
                if (x < midA && y < midB && same(a[start + x], b[start + y])) r.Add((start + x++, start + y++));
                else if (y < midB && (x == midA || n[x, y + 1] >= n[x + 1, y])) r.Add((-1, start + y++));
                else r.Add((start + x++, -1));
            }
        }

        for (int i = endA, j = endB; i < a.Count; i++, j++) r.Add((i, j));
        return r;
    }

    private static List<string> Chunks(string s)
    {
        var matches = TextChunks.Matches(s);
        var list = new List<string>(matches.Count);
        for (var i = 0; i < matches.Count; i++) list.Add(matches[i].Value);
        return list;
    }

    /// <summary>
    /// <paramref name="towards"/> in pieces (words, spaces, punctuation), with those not in <paramref name="from"/> marked
    /// as changed.
    /// </summary>
    public static List<(string Text, bool Changed)> Marks(string from, string towards)
    {
        var (a, b) = (Chunks(from), Chunks(towards));
        var common = new HashSet<int>(Align(a, b, (x, y) => x == y).Where(p => p.A >= 0 && p.B >= 0).Select(p => p.B));
        return b.Select((t, j) => (t, !common.Contains(j) && t.Trim().Length > 0)).ToList();
    }

    // pieces that can be wrapped in <ins> or <del> without breaking the block's syntax
    private static readonly Regex Markable = new(@"^[\w .,;:¿?¡!«»""'%]+$", RegexOptions.Compiled);

    /// <summary>
    /// Source of the new block with the added words in &lt;ins&gt; and the removed ones in &lt;del&gt;; the syntax
    /// (asterisks, table bars, line breaks) is taken unmarked from the new block.
    /// </summary>
    private static string Words(string before, string after)
    {
        static List<string> SplitWords(string s)
        {
            var matches = WordChunks.Matches(s.TrimEnd());
            var list = new List<string>(matches.Count);
            for (var i = 0; i < matches.Count; i++) list.Add(matches[i].Value);
            return list;
        }
        var (a, b) = (SplitWords(before), SplitWords(after));
        var s = new StringBuilder();
        // in each changed stretch, what was removed reads first and then what was added
        var (removed, added) = (new StringBuilder(), new StringBuilder());
        void Flush() { s.Append(removed).Append(added); removed.Clear(); added.Clear(); }
        foreach (var (i, j) in Align(a, b, (x, y) => x == y))
        {
            if (i >= 0 && j >= 0) { Flush(); s.Append(b[j]); }
            else if (i >= 0) { if (Markable.IsMatch(a[i])) removed.Append("<del>").Append(a[i]).Append("</del>"); }
            else added.Append(Markable.IsMatch(b[j]) ? "<ins>" + b[j] + "</ins>" : b[j]);
        }
        Flush();
        // consecutive marks are joined; those that only wrap spaces are dropped
        var r = JoinMarks.Replace(s.ToString(), "");
        return EmptyMarks.Replace(r, "$2");
    }

    /// <summary>HTML body with the changes and the number of blocks added, removed and retouched.</summary>
    public static (string Html, int Added, int Removed, int Changed) Body(string before, string after,
        Func<string, string>? oldImage = null, Func<string, string>? newImage = null, bool includeSides = false)
    {
        string Html(string md, bool old = false) => Engine.Html.Fragment(md, imageUrl: old ? oldImage : newImage);
        var oldHeader = SourceText.Analyze(before.Replace("\r\n", "\n"));
        var newHeader = SourceText.Analyze(after.Replace("\r\n", "\n"));
        var (a, b) = (Pieces(oldHeader.Body), Pieces(newHeader.Body));
        // Preserve the source range for native per-change actions, including deleted blocks.
        int HeaderLines(string text, SourceText source) => text.AsSpan(0, text.Length - source.Body.Length).Count('\n');
        int oldStart = HeaderLines(before.Replace("\r\n", "\n"), oldHeader);
        int newStart = HeaderLines(after.Replace("\r\n", "\n"), newHeader);
        string Open(string kind, Piece piece, bool old)
        {
            if (!includeSides) return $"<div class=\"{kind}\">";
            int line = (old ? oldStart : newStart) + piece.Line;
            int last = line + piece.SourceText.AsSpan().TrimEnd('\n').Count('\n');
            return $"<div class=\"{kind}\" data-first=\"{line}\" data-last=\"{last}\">";
        }
        var steps = Align(a, b, (x, y) => x.Key == y.Key);
        var s = new StringBuilder();
        int added = 0, removedCount = 0, changed = 0;
        // Markdown parsing omits the topic properties. Compare the values separately.
        if (oldHeader.Header != newHeader.Header)
        {
            var oldData = oldHeader.Data;
            var newData = newHeader.Data;
            void Property(string label, string? from, string? to)
            {
                if (from == to) return;
                var kind = from == null ? "added" : to == null ? "removed" : "changed";
                if (from == null) added++;
                else if (to == null) removedCount++;
                else changed++;
                s.Append($"<div class=\"{kind}\"><strong>{E(label)}</strong> ");
                if (from != null) s.Append($"<del>{E(from)}</del>");
                if (to != null) s.Append($"<ins>{E(to)}</ins>");
                s.Append("</div>");
            }
            static string? Values(List<string>? items) => items is { Count: > 0 } ? string.Join(", ", items) : null;
            Property(L.T("Diff_Keywords"), Values(oldData.Keywords), Values(newData.Keywords));
            Property("id", oldData.Id, newData.Id);
            Property("status", oldData.Status, newData.Status);
            Property("owner", oldData.Owner, newData.Owner);
            Property("hidden", oldData.Hidden.ToString(), newData.Hidden.ToString());
            Property("conditions", Values(oldData.Conditions), Values(newData.Conditions));
            Property("include", oldData.Include, newData.Include);
        }
        for (var k = 0; k < steps.Count;)
        {
            if (steps[k].A >= 0 && steps[k].B >= 0)
            {
                // consecutive unchanged blocks go together, so that they can be folded
                var equal = 0;
                s.Append("<section class=\"unchanged-run\">");
                for (; k < steps.Count && steps[k].A >= 0 && steps[k].B >= 0; k++, equal++)
                    s.Append("<div class=\"unchanged\">").Append(Html(b[steps[k].B].SourceText)).Append("</div>");
                s.Append($"<p class=\"folded\">{L.F(equal == 1 ? "Diff_UnchangedBlocks_One" : "Diff_UnchangedBlocks_Other", equal)}</p></section>");
                continue;
            }
            // a stretch of changes: removed and added paragraphs are paired in order as retouched paragraphs
            var removed = new List<Piece>();
            var addedPieces = new List<Piece>();
            for (; k < steps.Count && (steps[k].A < 0 || steps[k].B < 0); k++)
            {
                if (steps[k].A >= 0) removed.Add(a[steps[k].A]);
                else addedPieces.Add(b[steps[k].B]);
            }
            for (var n = 0; n < Math.Max(removed.Count, addedPieces.Count); n++)
            {
                var q = n < removed.Count ? removed[n] : null;
                var p = n < addedPieces.Count ? addedPieces[n] : null;
                // two blocks of the same kind at the same position: the same block retouched
                if (q != null && p != null && q.Kind != "" && q.Kind == p.Kind)
                {
                    s.Append(Open("changed", p, false)).Append(Html(Words(q.SourceText, p.SourceText))).Append("</div>");
                    if (includeSides)
                    {
                        s.Append("<template class=\"sides\"><div>").Append(Html(q.SourceText, old: true))
                            .Append("</div><div>").Append(Html(p.SourceText)).Append("</div></template>");
                    }
                    changed++;
                    continue;
                }
                if (q != null) { s.Append(Open("removed", q, true)).Append(Html(q.SourceText, old: true)).Append("</div>"); removedCount++; }
                if (p != null) { s.Append(Open("added", p, false)).Append(Html(p.SourceText)).Append("</div>"); added++; }
            }
        }
        return (s.ToString(), added, removedCount, changed);
    }

    private static string E(string s) => WebUtility.HtmlEncode(s);

    private static List<string> Lines(string text)
    {
        var t = text.Replace("\r\n", "\n").TrimEnd('\n');
        return t.Length == 0 ? [] : t.Split('\n').ToList();
    }

    /// <summary>A line with the words not in <paramref name="other"/> marked; the whole line plain when nearly all of it changes.</summary>
    private static string MarkLine(string line, string? other)
    {
        if (other == null) return E(line);
        var marks = Marks(other, line);
        var changed = marks.Where(m => m.Changed).Sum(m => m.Text.Length);
        if (changed > line.Trim().Length * 0.6) return E(line);
        // the spaces between two changed words belong to the same mark
        var html = string.Concat(marks.Select(m => m.Changed ? $"<mark>{E(m.Text)}</mark>" : E(m.Text)));
        return JoinLineMarks.Replace(html, "$1");
    }

    /// <summary>
    /// The source compared line by line, as GitHub and GitLab show it: line numbers of both versions, removed lines in red
    /// and added ones in green with the changed words highlighted, and unchanged stretches folded around the changes.
    /// </summary>
    public static (string Html, int Added, int Removed) Source(string before, string after)
    {
        const int context = 3;
        var (a, b) = (Lines(before), Lines(after));
        var steps = Align(a, b, (x, y) => x == y);
        var s = new StringBuilder("<table class=\"source\"><colgroup><col class=\"n\"><col class=\"n\"><col class=\"sign\"><col></colgroup>");
        int added = 0, removedCount = 0, group = 0;
        for (var k = 0; k < steps.Count;)
        {
            if (steps[k].A >= 0 && steps[k].B >= 0)
            {
                var start = k;
                while (k < steps.Count && steps[k].A >= 0 && steps[k].B >= 0) k++;
                // the lines away from any change fold, the nearest ones stay as context
                var (first, last) = (start == 0 ? start : start + context, k == steps.Count ? k : k - context);
                for (var n = start; n < k; n++)
                {
                    if (n == first && last - first > 3)
                    {
                        group++;
                        var hidden = last - first;
                        s.Append($"<tr class=\"fold\" data-group=\"{group}\"><td colspan=\"4\"><button>{E(UnchangedLines(hidden))}</button></td></tr>");
                    }
                    var far = n >= first && n < last && last - first > 3;
                    s.Append(far ? $"<tr class=\"far\" data-group=\"{group}\">" : "<tr>")
                        .Append($"<td class=\"n\">{steps[n].A + 1}</td><td class=\"n\">{steps[n].B + 1}</td><td class=\"sign\"></td><td class=\"code\">{E(b[steps[n].B])}</td></tr>");
                }
                continue;
            }
            var removed = new List<int>();
            var addedLines = new List<int>();
            for (; k < steps.Count && (steps[k].A < 0 || steps[k].B < 0); k++)
                if (steps[k].A >= 0) removed.Add(steps[k].A); else addedLines.Add(steps[k].B);
            // the n-th removed line and the n-th added one are taken as the same line edited, for the word marks
            var mark = " change";
            for (var n = 0; n < removed.Count; n++, mark = "")
                s.Append($"<tr class=\"del{mark}\"><td class=\"n\">{removed[n] + 1}</td><td class=\"n\"></td><td class=\"sign\">−</td><td class=\"code\">{MarkLine(a[removed[n]], n < addedLines.Count ? b[addedLines[n]] : null)}</td></tr>");
            for (var n = 0; n < addedLines.Count; n++, mark = "")
                s.Append($"<tr class=\"add{mark}\"><td class=\"n\"></td><td class=\"n\">{addedLines[n] + 1}</td><td class=\"sign\">+</td><td class=\"code\">{MarkLine(b[addedLines[n]], n < removed.Count ? a[removed[n]] : null)}</td></tr>");
            added += addedLines.Count;
            removedCount += removed.Count;
        }
        return (s.Append("</table>").ToString(), added, removedCount);
    }

    /// <summary>The bar to go from change to change, to choose how the topic is seen and whether all of it shows.</summary>
    private static string Controls(bool views, int linesAdded, int linesRemoved) => $"""
        <div id="diff-bar" role="toolbar"><button id="previous" title="{E(L.T("Diff_PreviousTip"))}">{E(L.T("Diff_Previous"))}</button><button id="next" title="{E(L.T("Diff_NextTip"))}">{E(L.T("Diff_Next"))}</button><span class="count" id="count"></span><span class="stat"><span class="plus">+{linesAdded}</span> <span class="minus">−{linesRemoved}</span></span><span class="spacer"></span>{(views ? $"""<span class="segmented"><button id="rendered" aria-pressed="true" title="{E(L.T("Diff_RenderedTip"))}">{E(L.T("Diff_Rendered"))}</button><button id="source" aria-pressed="false" title="{E(L.T("Diff_SourceTip"))}">{E(L.T("Diff_Source"))}</button></span>""" : "")}<span class="segmented"><button id="only-changes" aria-pressed="true">{E(L.T("Diff_OnlyChanges"))}</button><button id="whole-topic" aria-pressed="false">{E(L.T("Diff_WholeTopic"))}</button></span></div>
        """;

    /// <summary>The script of the bar; its words come in as JSON.</summary>
    private static string Words() =>
        "<script type=\"application/json\" id=\"diff-words\">" + System.Text.Json.JsonSerializer.Serialize(new { before = L.T("Diff_Before"), after = L.T("Diff_After"), one = L.T("Diff_Count_One"), other = L.T("Diff_Count_Other"), position = L.T("Diff_Position") }) +
        "</script>";

    /// <summary>
    /// A whole page, with the help's styles; images are looked up in <paramref name="folder"/>. A topic is seen as in the
    /// help or as its Markdown; with <paramref name="code"/>, the text is only compared line by line.
    /// </summary>
    public static string Page(string title, string before, string after, string folder, bool dark, bool code = false,
        Func<string, string>? oldImage = null, Func<string, string>? newImage = null, bool studio = false)
    {
        var (body, added, removed, changed) = code ? ("", 0, 0, 0) : Body(before, after, oldImage, newImage, includeSides: studio);
        var (source, linesAdded, linesRemoved) = studio ? ("", 0, 0) : Source(before, after);
        var any = studio ? before != after : code ? linesAdded + linesRemoved > 0 : added + removed + changed > 0 || linesAdded + linesRemoved > 0;
        var summary = studio && any && added + removed + changed == 0 ? "" : !any ? L.T("Diff_NoChanges")
            : code || added + removed + changed == 0 ? L.F("Diff_Lines", linesAdded, linesRemoved)
            : string.Join(" · ", new[] { (added, "Diff_Added"), (removed, "Diff_Removed"), (changed, "Diff_Retouched") }
                .Where(x => x.Item1 > 0).Select(x => L.F(x.Item2 + (x.Item1 == 1 ? "_One" : "_Other"), x.Item1)));
        var base_ = new Uri(Path.GetFullPath(folder) + Path.DirectorySeparatorChar).AbsoluteUri;
        if (!code && any && added + removed + changed == 0)
            body = $"<p>{E(L.T("Diff_SourceOnly"))}</p>" + body;
        // Desktop controls consume revision markup only. Keep the stylesheet and scripts in standalone reports.
        if (studio)
            return $"""<base href="{E(base_)}"><body><div id="rendered-view" data-mode="{(code ? "source" : "visual")}">{body}</div></body>""";
        var classes = string.Join(" ", new[] { any ? "only-changes" : "", code ? "source" : "", code ? "code" : "" }.Where(c => c != ""));
        return $$"""
            <!doctype html><html lang="{{L.Language}}" class="preview{{(dark ? " dark" : "")}}"><head><meta charset="utf-8"><base href="{{base_}}">
            <style>{{Engine.Html.Resource("help.css")}}
            :root { --add-bg: #e6ffec; --add-mark: #abf2bc; --add-line: #1a7f37; --del-bg: #ffebe9; --del-mark: #ffc1bc; --del-line: #cf222e; --edit-line: #bf8700; --gutter: #f6f8fa; }
            .dark { --add-bg: rgba(46,160,67,.15); --add-mark: rgba(46,160,67,.4); --add-line: #3fb950; --del-bg: rgba(248,81,73,.13); --del-mark: rgba(248,81,73,.4); --del-line: #f85149; --edit-line: #d29922; --gutter: rgba(255,255,255,.03); }
            .summary { color: var(--muted); font-size: 13px; margin-bottom: 18px; }
            .added, .removed, .changed { position: relative; border-left: 3px solid; padding: 2px 12px 2px 26px; margin-left: -29px; border-radius: 0 6px 6px 0; scroll-margin-top: 64px; }
            .added::before, .removed::before { position: absolute; left: 8px; top: 50%; transform: translateY(-50%); font: 600 14px/1.6 ui-monospace, Consolas, monospace; }
            .added { border-color: var(--add-line); background: var(--add-bg); }
            .added::before { content: "+"; color: var(--add-line); }
            .removed { border-color: var(--del-line); background: var(--del-bg); }
            .removed::before { content: "−"; color: var(--del-line); }
            .removed > * { text-decoration: line-through; text-decoration-color: var(--del-line); opacity: .8; }
            .changed { border-color: var(--edit-line); }
            .current { outline: 2px solid var(--accent, #df0024); outline-offset: 3px; }
            ins { background: var(--add-mark); text-decoration: none; border-radius: 3px; padding: 0 1px; }
            del + ins { margin-left: 3px; }
            del { background: var(--del-mark); text-decoration: line-through; text-decoration-color: var(--del-line); border-radius: 3px; padding: 0 1px; }
            #diff-bar { position: sticky; top: 0; z-index: 5; display: flex; gap: var(--control-gap, 6px); align-items: center; padding: 8px 0; margin-bottom: 12px; background: var(--background, #fff); border-bottom: 1px solid var(--line, #ddd); font-size: 13px; }
            #diff-bar button { font: inherit; padding: 4px 10px; border: 1px solid var(--line, #ccc); border-radius: var(--radius, 8px); background: transparent; color: inherit; cursor: pointer; }
            #diff-bar button:disabled { opacity: .45; cursor: default; }
            #diff-bar .segmented { display: inline-flex; }
            #diff-bar .segmented button { border-radius: 0; margin-left: -1px; }
            #diff-bar .segmented button:first-child { border-radius: 8px 0 0 8px; margin-left: 0; }
            #diff-bar .segmented button:last-child { border-radius: 0 8px 8px 0; }
            #diff-bar button[aria-pressed="true"] { background: var(--raised, rgba(0,0,0,.08)); font-weight: 600; }
            #diff-bar .spacer { flex: 1; }
            #diff-bar .count { color: var(--muted); min-width: 60px; }
            #diff-bar .stat { font: 600 12px ui-monospace, Consolas, monospace; display: none; }
            body.source #diff-bar .stat { display: inline; }
            .plus { color: var(--add-line); } .minus { color: var(--del-line); }
            .folded { display: none; color: var(--muted); font-size: 12px; text-align: center; border-top: 1px dashed var(--line, #ccc); border-bottom: 1px dashed var(--line, #ccc); padding: 4px; margin: 10px 0; }
            body.only-changes .unchanged-run > .unchanged { display: none; }
            body.only-changes .unchanged-run > .folded { display: block; }
            #source-view { display: none; }
            body.source #source-view { display: block; }
            body.source #rendered-view { display: none; }
            table.source { width: 100%; border-collapse: collapse; table-layout: fixed; font: 12.5px/1.55 ui-monospace, "Cascadia Mono", Consolas, monospace; border: 1px solid var(--line, #d0d7de); border-radius: 6px; margin: 0; }
            table.source col.n { width: 46px; } table.source col.sign { width: 18px; }
            table.source td { border: 0; padding: 0 6px; vertical-align: top; background: none; }
            table.source td.n { color: var(--muted); text-align: right; user-select: none; background: var(--gutter); font-size: 11.5px; }
            table.source td.sign { user-select: none; padding: 0 2px; text-align: center; }
            table.source td.code { white-space: pre-wrap; overflow-wrap: anywhere; }
            table.source tr.add td { background: var(--add-bg); } table.source tr.add td.n { background: var(--add-mark); }
            table.source tr.del td { background: var(--del-bg); } table.source tr.del td.n { background: var(--del-mark); }
            table.source tr.add td.sign { color: var(--add-line); } table.source tr.del td.sign { color: var(--del-line); }
            table.source tr.add mark { background: var(--add-mark); color: inherit; border-radius: 2px; }
            table.source tr.del mark { background: var(--del-mark); color: inherit; border-radius: 2px; }
            table.source tr.current td { box-shadow: inset 0 2px 0 var(--accent, #df0024); }
            table.source tr.fold { display: none; }
            body.only-changes table.source tr.far { display: none; }
            body.only-changes table.source tr.fold { display: table-row; }
            table.source tr.fold td { padding: 0; background: var(--gutter); border-top: 1px solid var(--line, #d0d7de); border-bottom: 1px solid var(--line, #d0d7de); }
            table.source tr.fold button { width: 100%; padding: 3px 0; border: 0; background: none; color: var(--accent, #0969da); font: 12px system-ui, "Segoe UI", sans-serif; cursor: pointer; }
            table.source tr.fold button:hover { text-decoration: underline; }
            </style></head><body class="{{classes}}"><main>
            <h1>{{E(title)}}</h1><p class="summary">{{E(summary)}}</p>
            {{(any ? Controls(!code, linesAdded, linesRemoved) : "")}}
            <div id="rendered-view">{{body}}</div>
            <div id="source-view">{{source}}</div>
            </main>{{Words()}}{{(!any ? "" : "<script>" + Engine.Html.Resource("diff.js") + "</script>")}}</body></html>
            """;
    }
}
