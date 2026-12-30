using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.Engine;

/// <summary>
/// HTML tables (<c>table</c>, <c>tr</c>, <c>th</c>, <c>td</c>, with <c>colspan</c> and <c>rowspan</c>) for what a pipe
/// table cannot hold, such as a table inside a cell. A cell holds Markdown, between blank lines:
/// <code>
/// &lt;table&gt;
/// &lt;tr&gt;
/// &lt;td&gt;
///
/// | a | b |
/// | --- | --- |
///
/// &lt;/td&gt;
/// &lt;/tr&gt;
/// &lt;/table&gt;
/// </code>
/// It is read as a table like a pipe table (merged cells as <c>&lt;</c> and <c>^</c>), so every output draws it.
/// </summary>
public static partial class HtmlTables
{
    [GeneratedRegex(@"<(/?)(table|thead|tbody|tfoot|tr|td|th)\b([^>]*)>", RegexOptions.IgnoreCase)]
    private static partial Regex Tag();

    [GeneratedRegex(@"\b(colspan|rowspan)\s*=\s*[""']?(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex SpanAttribute();

    [GeneratedRegex(@"^\s*<table\b", RegexOptions.IgnoreCase)]
    private static partial Regex Starts();

    private sealed class CellPlan
    {
        /// <summary>Blocks of the Markdown, and <see cref="TablePlan"/> for a table inside it.</summary>
        public readonly List<object> Content = [];
        public int Columns = 1;
        public int Rows = 1;
        public bool Header;
    }

    private sealed class TablePlan
    {
        public readonly List<List<CellPlan>> Rows = [];
        public CellPlan? Cell;
        public bool InHead;
    }

    /// <summary>Reads the HTML tables of the document as tables.</summary>
    public static void Gather(MarkdownDocument document) => Gather((ContainerBlock)document);

    private static void Gather(ContainerBlock container)
    {
        for (var i = 0; i < container.Count; i++)
        {
            if (container[i] is ContainerBlock inner and not Table)
            {
                Gather(inner);
                continue;
            }
            if (container[i] is not HtmlBlock html || !Starts().IsMatch(html.Lines.ToString())) continue;
            if (Read(container, i) is not var (plan, end)) continue;
            var line = html.Line;
            for (var k = end; k >= i; k--) container.RemoveAt(k);
            var table = Build(plan);
            table.Line = line;
            container.Insert(i, table);
        }
    }

    /// <summary>The table that starts at the block, and the last block it takes; null if it is not one we can read.</summary>
    private static (TablePlan, int)? Read(ContainerBlock container, int start)
    {
        var stack = new Stack<TablePlan>();
        TablePlan? root = null;
        for (var j = start; j < container.Count; j++)
        {
            var block = container[j];
            if (block is not HtmlBlock html)
            {
                if (stack.Count == 0 || stack.Peek().Cell is not { } cell) return null;
                cell.Content.Add(block);
                continue;
            }
            var text = html.Lines.ToString();
            var at = 0;
            foreach (Match m in Tag().Matches(text))
            {
                if (!Between(stack, text[at..m.Index])) return null;
                at = m.Index + m.Length;
                var close = m.Groups[1].Value == "/";
                var name = m.Groups[2].Value.ToLowerInvariant();
                if (name == "table")
                {
                    if (!close)
                    {
                        var table = new TablePlan();
                        if (stack.Count > 0)
                        {
                            if (stack.Peek().Cell is not { } outer) return null;
                            outer.Content.Add(table);
                        }
                        root ??= table;
                        stack.Push(table);
                        continue;
                    }
                    if (stack.Count == 0) return null;
                    stack.Pop();
                    if (stack.Count == 0)
                        return text[at..].Trim().Length == 0 && root!.Rows.Count > 0 ? (root, j) : null;
                    continue;
                }
                if (stack.Count == 0) return null;
                var top = stack.Peek();
                switch (name)
                {
                    case "thead":
                        top.InHead = !close;
                        top.Cell = null;
                        break;
                    case "tbody" or "tfoot":
                        top.Cell = null;
                        break;
                    case "tr":
                        top.Cell = null;
                        if (!close) top.Rows.Add([]);
                        break;
                    default: // td, th
                        if (close)
                        {
                            top.Cell = null;
                            break;
                        }
                        if (top.Rows.Count == 0) top.Rows.Add([]);
                        var cell = new CellPlan { Header = name == "th" || top.InHead };
                        foreach (Match a in SpanAttribute().Matches(m.Groups[3].Value))
                        {
                            var n = Math.Clamp(int.Parse(a.Groups[2].Value), 1, 100);
                            if (a.Groups[1].Value.Equals("colspan", StringComparison.OrdinalIgnoreCase)) cell.Columns = n;
                            else cell.Rows = n;
                        }
                        top.Rows[^1].Add(cell);
                        top.Cell = cell;
                        break;
                }
            }
            if (!Between(stack, text[at..])) return null;
        }
        return null;
    }

    /// <summary>Text between the tags: Markdown of the cell it is in; outside a cell, only spaces.</summary>
    private static bool Between(Stack<TablePlan> stack, string text)
    {
        if (text.Trim().Length == 0) return true;
        if (stack.Count == 0 || stack.Peek().Cell is not { } cell) return false;
        var document = Markdown.Parse(text.Trim(), Manual.Pipeline);
        while (document.Count > 0)
        {
            var b = document[0];
            document.RemoveAt(0);
            cell.Content.Add(b);
        }
        return true;
    }

    private static Table Build(TablePlan plan)
    {
        // where each cell goes, the places that merged cells take marked as in a pipe table
        var placed = new Dictionary<(int Row, int Column), CellPlan>();
        var marks = new Dictionary<(int Row, int Column), string>();
        for (var r = 0; r < plan.Rows.Count; r++)
        {
            var c = 0;
            foreach (var cell in plan.Rows[r])
            {
                while (placed.ContainsKey((r, c)) || marks.ContainsKey((r, c))) c++;
                placed[(r, c)] = cell;
                for (var i = 0; i < cell.Rows; i++)
                    for (var j = 0; j < cell.Columns; j++)
                        if (i > 0 || j > 0) marks[(r + i, c + j)] = i > 0 ? Tables.MergeUp : Tables.MergeLeft;
                c += cell.Columns;
            }
        }
        var columns = placed.Keys.Concat(marks.Keys).Where(k => k.Row < plan.Rows.Count).Select(k => k.Column + 1).DefaultIfEmpty(1).Max();
        var table = new Table();
        for (var c = 0; c < columns; c++) table.ColumnDefinitions.Add(new TableColumnDefinition());
        var header = true;
        for (var r = 0; r < plan.Rows.Count; r++)
        {
            header = header && plan.Rows[r].Count > 0 && plan.Rows[r].All(c => c.Header);
            var row = new TableRow { IsHeader = header };
            for (var c = 0; c < columns; c++)
            {
                var cell = new TableCell { ColumnIndex = c };
                if (placed.TryGetValue((r, c), out var plain))
                    foreach (var content in plain.Content)
                        cell.Add(content is TablePlan nested ? Build(nested) : (Block)content);
                else if (marks.TryGetValue((r, c), out var mark))
                    cell.Add(new ParagraphBlock { Inline = new ContainerInline().AppendChild(new LiteralInline(mark)) });
                row.Add(cell);
            }
            table.Add(row);
        }
        return table;
    }
}

/// <summary>Reads HTML tables as tables (<see cref="HtmlTables"/>) once a document is parsed.</summary>
public sealed class HtmlTableExtension : IMarkdownExtension
{
    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        pipeline.DocumentProcessed -= HtmlTables.Gather;
        pipeline.DocumentProcessed += HtmlTables.Gather;
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer) { }
}
