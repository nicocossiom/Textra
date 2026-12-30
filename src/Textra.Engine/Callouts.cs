using Markdig;
using Markdig.Extensions.Alerts;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Renderers;
using Markdig.Syntax;

namespace Textra.Engine;

/// <summary>
/// A callout with its own title or that folds, as Obsidian writes them: <c>&gt; [!NOTE] Title</c>,
/// <c>&gt; [!TIP]- Title</c> (folded in the help) or <c>&gt; [!DETAILS]+ Title</c> (open). The help shows a foldable
/// one as a section that opens and closes; the PDF and the CHM always show it open.
/// </summary>
public sealed class Callout(StringSlice kind) : AlertBlock(kind)
{
    /// <summary>'-' folded when the page opens, '+' open, null: does not fold.</summary>
    public char? Fold { get; init; }

    /// <summary>The title written after the marker; empty: the callout's usual title.</summary>
    public string Title { get; init; } = "";

    /// <summary>A section that folds, with no color of its own.</summary>
    public const string Details = "DETAILS";
}

/// <summary>
/// Reads <c>[!KIND]</c> followed by '+' or '-' and a title at the start of a quote, before Markdig's alert parser, which
/// only takes the marker alone on its line.
/// </summary>
public sealed class CalloutParser : InlineParser
{
    public CalloutParser() => OpeningCharacters = ['['];

    public override bool Match(InlineProcessor processor, ref StringSlice slice)
    {
        if (slice.PeekChar() != '!') return false;
        if (processor.Block is not ParagraphBlock p || p.Parent is not QuoteBlock quote || quote is AlertBlock
            || p.Inline?.FirstChild != null || quote.Count == 0 || quote[0] != p || quote.Parent is not MarkdownDocument)
            return false;
        var text = slice.Text;
        var j = slice.Start + 2;
        var kindStart = j;
        while (j <= slice.End && char.IsAsciiLetter(text[j])) j++;
        if (j == kindStart || j > slice.End || text[j] != ']') return false;
        var kind = new StringSlice(text, kindStart, j - 1);
        j++;
        char? fold = j <= slice.End && text[j] is '+' or '-' ? text[j++] : null;
        // a title needs a space after the marker: "[!NOTE]x" is text
        if (fold == null && j <= slice.End && text[j] is not (' ' or '\t' or '\r' or '\n')) return false;
        var lineEnd = j;
        while (lineEnd <= slice.End && text[lineEnd] is not ('\n' or '\r')) lineEnd++;
        var title = text[j..lineEnd].Trim();
        // the marker alone is Markdig's
        if (fold == null && title.Length == 0) return false;
        var next = lineEnd;
        if (next <= slice.End && text[next] == '\r') next++;
        if (next <= slice.End && text[next] == '\n') next++;

        var callout = new Callout(kind) { Fold = fold, Title = title, Span = quote.Span, Line = quote.Line, Column = quote.Column };
        var parent = quote.Parent!;
        parent[parent.IndexOf(quote)] = callout;
        while (quote.Count > 0)
        {
            var block = quote[0];
            quote.RemoveAt(0);
            callout.Add(block);
        }
        processor.ReplaceParentContainer(quote, callout);
        slice.Start = next;
        return true;
    }
}

/// <summary>Adds <see cref="CalloutParser"/> before the alerts' parser.</summary>
public sealed class CalloutExtension : IMarkdownExtension
{
    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        if (!pipeline.InlineParsers.Contains<CalloutParser>())
            pipeline.InlineParsers.InsertBefore<AlertInlineParser>(new CalloutParser());
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer) { }
}
