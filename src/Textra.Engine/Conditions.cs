using System.Text.RegularExpressions;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.Engine;

public enum ConditionMarkerKind
{
    If,
    IfNot,
    Else,
    End,
}

/// <summary>A conditional marker: <c>&lt;!-- if: a, b --&gt;</c>, <c>&lt;!-- if not: a --&gt;</c>, <c>&lt;!-- else --&gt;</c> or <c>&lt;!-- end if --&gt;</c>.</summary>
public sealed record ConditionMarker(ConditionMarkerKind Kind, IReadOnlyList<string> Names)
{
    /// <summary>Whether the text after the marker (an if) is published in the manual.</summary>
    public bool Holds(ConditionContext context) =>
        Kind == ConditionMarkerKind.IfNot ? !context.Any(Names) : context.Any(Names);
}

/// <summary>
/// One term of a condition list: a condition's name (<c>admin</c>, true when the manual activates it) or a variable and
/// the values it may have (<c>platform = pda | web</c>, true when the manual's value is one of them).
/// </summary>
public sealed record ConditionTerm(string Name, IReadOnlyList<string> Values)
{
    public bool IsVariable => Values.Count > 0;

    public static ConditionTerm Parse(string text)
    {
        var eq = text.IndexOf('=');
        if (eq < 0)
            return new(text.Trim(), []);
        var values = text[(eq + 1)..].Split('|').Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
        return new(text[..eq].Trim(), values);
    }

    public override string ToString() => IsVariable ? $"{Name} = {string.Join(" | ", Values)}" : Name;
}

/// <summary>What a manual's conditions are checked against: the conditions it activates and its variables' values.</summary>
public sealed class ConditionContext(ISet<string> active, IReadOnlyDictionary<string, string> variables)
{
    public ISet<string> Active => active;

    public bool Holds(ConditionTerm term) =>
        term.IsVariable
            ? variables.TryGetValue(term.Name, out var v) && term.Values.Contains(v.Trim(), StringComparer.OrdinalIgnoreCase)
            : active.Contains(term.Name);

    /// <summary>Whether any of the terms (written as in a marker) holds.</summary>
    public bool Any(IEnumerable<string> terms) => terms.Any(t => Holds(ConditionTerm.Parse(t)));
}

/// <summary>
/// Conditional content. A block (or text within a paragraph) between <c>&lt;!-- if: a, b --&gt;</c> and
/// <c>&lt;!-- end if --&gt;</c> is published when any of the conditions is active in the manual; <c>if not:</c> when none
/// is; <c>&lt;!-- else --&gt;</c> starts the opposite part. A topic's header can also have <c>conditions: [a, b]</c>.
/// </summary>
public static class Conditions
{
    private static readonly Regex Marker = new(
        @"^\s*<!--\s*(?:(?<kind>if\s+not|if)\s*:\s*(?<names>[^>]*?)|(?<else>else)|(?<end>end\s*if))\s*-->\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase
    );

    private static readonly Regex AnyMarker = new(
        @"<!--\s*(?:if\s+not|if)\s*:\s*([^>]*?)\s*-->",
        RegexOptions.Compiled | RegexOptions.IgnoreCase
    );

    public const string Else = "<!-- else -->";
    public const string End = "<!-- end if -->";

    /// <summary>The marker the text is, or null.</summary>
    public static ConditionMarker? Parse(string text)
    {
        var m = Marker.Match(text);
        if (!m.Success)
            return null;
        if (m.Groups["else"].Success)
            return new(ConditionMarkerKind.Else, []);
        if (m.Groups["end"].Success)
            return new(ConditionMarkerKind.End, []);
        var kind = m.Groups["kind"].Value.Contains("not", StringComparison.OrdinalIgnoreCase)
            ? ConditionMarkerKind.IfNot
            : ConditionMarkerKind.If;
        return new(kind, Names(m.Groups["names"].Value));
    }

    public static List<string> Names(string list) =>
        list.Split(',').Select(n => n.Trim()).Where(n => n.Length > 0).ToList();

    /// <summary>The opening marker for some conditions.</summary>
    public static string Open(IEnumerable<string> names, bool not = false) =>
        $"<!-- if{(not ? " not" : "")}: {string.Join(", ", names)} -->";

    /// <summary>The terms of each marker of a Markdown text, with the line (from 0) it is on.</summary>
    public static IEnumerable<(int Line, string Term)> UsedAt(string markdown) =>
        AnyMarker.Matches(markdown).SelectMany(m =>
        {
            var line = markdown.AsSpan(0, m.Index).Count('\n');
            return Names(m.Groups[1].Value).Select(n => (line, n));
        });

    /// <summary>
    /// Why a term does not suit the project's variables (a variable it does not declare, a value that is not one of its
    /// options), as a message; null if it does.
    /// </summary>
    public static string? Check(string text, IReadOnlyDictionary<string, VariableDefinition> variables)
    {
        var term = ConditionTerm.Parse(text);
        if (!term.IsVariable)
            return text.Contains('=') ? L.F("Problem_ConditionWithoutValue", term.Name) : null;
        if (!variables.TryGetValue(term.Name, out var def))
            return L.F("Problem_ConditionUnknownVariable", term.Name);
        var wrong = term.Values.FirstOrDefault(v => def.Check(v) != null);
        if (wrong == null)
            return null;
        return def.Options.Count > 0
            ? L.F("Problem_ConditionWrongValue", term.Name, wrong, string.Join(", ", def.Options))
            : L.F(def.Check(wrong)!, term.Name, wrong);
    }

    /// <summary>The terms a Markdown text uses in its markers, as written (<c>admin</c>, <c>platform = pda</c>).</summary>
    public static IEnumerable<string> Used(string markdown) =>
        AnyMarker.Matches(markdown).SelectMany(m => Names(m.Groups[1].Value));
}

/// <summary>The open conditional parts while a topic is read.</summary>
internal sealed class ConditionStack(ConditionContext active)
{
    private readonly List<(bool Holds, bool InElse)> _open = [];

    public int Count => _open.Count;
    public bool Active => _open.All(o => o.Holds != o.InElse);

    /// <summary>Applies a marker; the key of the problem's message if it is out of place.</summary>
    public string? Apply(ConditionMarker m)
    {
        switch (m.Kind)
        {
            case ConditionMarkerKind.If or ConditionMarkerKind.IfNot:
                _open.Add((m.Holds(active), false));
                return m.Names.Count == 0 ? "Problem_IfWithoutConditions" : null;
            case ConditionMarkerKind.Else:
                if (_open.Count == 0)
                    return "Problem_ElseWithoutIf";
                if (_open[^1].InElse)
                    return "Problem_SecondElse";
                _open[^1] = (_open[^1].Holds, true);
                return null;
            default:
                if (_open.Count == 0)
                    return "Problem_EndIfWithoutIf";
                _open.RemoveAt(_open.Count - 1);
                return null;
        }
    }

    /// <summary>
    /// Removes from the inlines of a block the text inside conditional parts that are not published, and the markers.
    /// The markers must close within the same block. Returns the keys of the problems found.
    /// </summary>
    public static List<string> FilterInlines(ContainerInline container, ConditionContext active)
    {
        var problems = new List<string>();
        var stack = new ConditionStack(active);
        void Walk(ContainerInline c)
        {
            for (var i = c.FirstChild; i != null; )
            {
                var next = i.NextSibling;
                if (i is HtmlInline h && Conditions.Parse(h.Tag) is { } m)
                {
                    if (stack.Apply(m) is { } p)
                        problems.Add(p);
                    i.Remove();
                }
                else if (!stack.Active)
                    i.Remove();
                else if (i is ContainerInline inner)
                    Walk(inner);
                i = next;
            }
        }
        Walk(container);
        if (stack.Count > 0)
            problems.Add("Problem_UnclosedInlineIf");
        return problems;
    }

    /// <summary>Whether a leaf block has inline markers (to avoid walking every paragraph).</summary>
    public static bool HasInlineMarkers(LeafBlock b) =>
        b.Inline != null
        && b.Inline.Descendants<HtmlInline>().Any(h => Conditions.Parse(h.Tag) != null);
}
