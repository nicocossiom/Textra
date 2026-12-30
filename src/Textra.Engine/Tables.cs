using Markdig.Extensions.Tables;

namespace Textra.Engine;

/// <summary>
/// Merged cells in a pipe table: a cell with only <c>&lt;</c> joins the cell on its left, one with only <c>^</c> the
/// cell above it. The table stays a normal Markdown table (and editable as one); the outputs draw the merged cells.
/// </summary>
public static class Tables
{
    public const string MergeLeft = "<";
    public const string MergeUp = "^";

    /// <summary>A cell that is drawn: where it is and how many columns and rows it takes.</summary>
    public sealed record Span(int Row, int Column, TableCell? Cell)
    {
        public int Columns { get; set; } = 1;
        public int Rows { get; set; } = 1;
    }

    private static string Text(TableRow row, int column) =>
        column < row.Count && row[column] is TableCell c ? Manual.PlainText(c).Trim() : "";

    public static bool IsMarker(string text) => text is MergeLeft or MergeUp;

    public static bool HasMerges(Table t) =>
        t.OfType<TableRow>().Any(r => Enumerable.Range(0, r.Count).Any(c => IsMarker(Text(r, c))));

    /// <summary>
    /// The cells that are drawn, row by row; the merged ones are left out. <c>^</c> does not cross from the header into
    /// the body (it is then an empty cell).
    /// </summary>
    public static List<List<Span>> Layout(Table t)
    {
        var rows = t.OfType<TableRow>().ToList();
        var columns = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        var owner = new Span?[rows.Count, columns];
        var layout = new List<List<Span>>();
        for (var r = 0; r < rows.Count; r++)
        {
            var drawn = new List<Span>();
            for (var c = 0; c < columns; c++)
            {
                var text = Text(rows[r], c);
                var cell = c < rows[r].Count ? rows[r][c] as TableCell : null;
                if (text == MergeLeft && c > 0 && owner[r, c - 1] is { } left && left.Row == r)
                {
                    left.Columns = Math.Max(left.Columns, c - left.Column + 1);
                    owner[r, c] = left;
                    continue;
                }
                if (
                    text == MergeUp
                    && r > 0
                    && owner[r - 1, c] is { } up
                    && rows[up.Row].IsHeader == rows[r].IsHeader
                )
                {
                    up.Rows = Math.Max(up.Rows, r - up.Row + 1);
                    owner[r, c] = up;
                    continue;
                }
                // a cell under a merged block that is wider than one column: part of that block if it says so
                if (
                    text == MergeLeft
                    && c > 0
                    && owner[r, c - 1] is { } block
                    && block.Row < r
                    && block.Column + block.Columns > c
                )
                {
                    owner[r, c] = block;
                    continue;
                }
                var span = new Span(r, c, IsMarker(text) ? null : cell);
                owner[r, c] = span;
                drawn.Add(span);
            }
            layout.Add(drawn);
        }
        return layout;
    }
}
