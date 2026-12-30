using System.Text.RegularExpressions;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.Engine;

/// <summary>
/// Places a link can go to within a topic (<c>topic.md#id</c>): each heading (by its own id, <c># Title {#id}</c>, or
/// one made from its text) and the anchors written in the text as <c>&lt;a id="id"&gt;&lt;/a&gt;</c>.
/// </summary>
public static class Anchors
{
    private static readonly Regex HeadingId = new(@"\s*\{#([^\s{}]+)\}\s*$", RegexOptions.Compiled);
    private static readonly Regex InlineAnchor = new(
        @"^<a\s+(?:id|name)\s*=\s*""([^""]+)""\s*/?>$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase
    );

    /// <summary>A heading's text without its <c>{#id}</c>.</summary>
    public static string WithoutId(string headingText) => HeadingId.Replace(headingText, "");

    /// <summary>The id written at the end of a heading, removed from its text; null if it has none.</summary>
    internal static string? TakeHeadingId(HeadingBlock h)
    {
        if (h.Inline?.LastChild is not LiteralInline last)
            return null;
        var text = last.Content.ToString();
        var m = HeadingId.Match(text);
        if (!m.Success)
            return null;
        var rest = text[..m.Index];
        if (rest.Length == 0)
            last.Remove();
        else
            last.Content = new Markdig.Helpers.StringSlice(rest);
        return m.Groups[1].Value;
    }

    /// <summary>The id of an anchor written as HTML (<c>&lt;a id="x"&gt;</c>), or null.</summary>
    public static string? Of(HtmlInline h) =>
        InlineAnchor.Match(h.Tag) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>The anchors written in a block's text.</summary>
    internal static IEnumerable<(HtmlInline Inline, string Id)> InText(Block b) =>
        b switch
        {
            ContainerBlock c => c.SelectMany(InText),
            LeafBlock { Inline: { } i } => i.Descendants<HtmlInline>()
                .Select(h => (h, Of(h)!))
                .Where(x => x.Item2 != null),
            _ => [],
        };

    /// <summary>The headings of a block, in order.</summary>
    internal static IEnumerable<HeadingBlock> Headings(Block b) =>
        b switch
        {
            HeadingBlock h => [h],
            ContainerBlock c => c.SelectMany(Headings),
            _ => [],
        };

    private static readonly Regex InvalidTypstLabel = new(@"[^\p{L}\p{N}_\-.:]", RegexOptions.Compiled);

    /// <summary>A Typst label for an anchor of a page (letters, digits and <c>_ - . :</c>).</summary>
    internal static string TypstLabel(string pageId, string anchor) =>
        pageId + "--" + InvalidTypstLabel.Replace(anchor, "-");
}
