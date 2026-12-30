using System.Text.RegularExpressions;

namespace Textra.Engine;

/// <summary>A change proposed to a file: it is shown before it is applied.</summary>
public sealed record Change(string FilePath, string Before, string After);

/// <summary>A fix that needs nothing from the user: a function over the body of a topic, and its name.</summary>
public sealed record TextFix(string NameKey, Func<string, string> Apply)
{
    /// <summary>The name of the fix in the UI language.</summary>
    public string Name => L.T(NameKey);
}

/// <summary>
/// Automatic fixes. The ones that need no data from the user are functions over the body of a topic, so that they can
/// be applied to a topic, a manual or the whole project.
/// </summary>
public static class Fixes
{
    // "**Armored Vehicles (**vehicles" -> "**Armored Vehicles** (vehicles"; if the parenthesis is closed by a loose
    // bold, "**X (**[link](…)**)**" -> "**X** ([link](…))"
    private static readonly Regex Emphasis = new(@"\*\*([^*\n]*?[^*\s(])(\s*\()\*\*(?=\S)(?:([^*\n]*?)\*\*\)\*\*)?", RegexOptions.Compiled);
    private static readonly Regex FakeTitle = new(@"(?<=\A|\n\n)\*\*([^*\n]{2,80}?)\*\*(?=\n\n|\n?\z)", RegexOptions.Compiled);
    private static readonly Regex Number = new(@"^(\d+)\.([ \t]+)", RegexOptions.Compiled);

    /// <summary>The fixes over text, by the kind of problem they fix.</summary>
    public static readonly IReadOnlyDictionary<string, TextFix> FromText =
        new Dictionary<string, TextFix>
        {
            [ProblemKinds.Emphasis] = new("Fix_CloseBold", t => Emphasis.Replace(t, CloseBold)),
            [ProblemKinds.FakeTitle] = new("Fix_MakeSubsection", t => FakeTitle.Replace(t, "### $1")),
            [ProblemKinds.Numbering] = new("Fix_ContinueNumbering", Renumber),
        };

    private static string CloseBold(Match m) =>
        $"**{m.Groups[1].Value}**{m.Groups[2].Value}" + (m.Groups[3].Success ? m.Groups[3].Value + ")" : "");

    /// <summary>A stale location must never fall back to a topic-wide fix.</summary>
    public static string ApplyOne(Problem problem, string body)
    {
        if (problem.Kind == ProblemKinds.Numbering)
            return FirstRestartedNumberingLine(body) == problem.Line ? Renumber(body, problem.Line) : body;

        if (problem.MatchOffset is not int offset || offset < 0 || offset >= body.Length) return body;
        if (problem.Kind != ProblemKinds.Emphasis && problem.Kind != ProblemKinds.FakeTitle) return body;
        var pattern = problem.Kind == ProblemKinds.Emphasis ? Emphasis : FakeTitle;
        var match = pattern.Match(body, offset);
        if (!match.Success || match.Index != offset || match.Groups[1].Value != problem.Search ||
            body.AsSpan(0, offset).Count('\n') != problem.Line) return body;
        var replacement = problem.Kind == ProblemKinds.Emphasis ? CloseBold(match) : match.Result("### $1");
        return body[..offset] + replacement + body[(offset + match.Length)..];
    }

    /// <summary>
    /// Numbered lists split by paragraphs that start again at 1: within the same section, they carry on counting. As in
    /// Markdown, only the number of the first item counts: "1. 1. 1." shows as 1, 2, 3. A list introduced by a paragraph
    /// ending in ":", or one after a bold line used as a title, is not a continuation.
    /// </summary>
    private static string Renumber(string text) => Renumber(text, null);

    private static string Renumber(string text, int? onlyList)
    {
        var lines = text.Split('\n');
        var last = 0;           // last number shown in the section
        var inList = false;
        var selectedList = false;
        var jump = 0;           // what to add to the current list
        var seen = 0;           // number shown on the current item, without the jump
        var paragraphs = 0;
        var introduces = false; // the last paragraph ends in ":"
        for (var i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            var trimmed = l.TrimEnd();
            if (l.StartsWith('#') || (trimmed.Length > 4 && trimmed.StartsWith("**") && trimmed.EndsWith("**")))
            {
                last = 0;
                inList = introduces = false;
                continue;
            }
            if (Number.Match(l) is { Success: true } m)
            {
                var n = int.Parse(m.Groups[1].Value);
                if (!inList)
                {
                    selectedList = i == onlyList;
                    jump = n == 1 && last > 0 && paragraphs <= 2 && !introduces ? last : 0;
                    seen = n;
                }
                else seen++;
                inList = true;
                paragraphs = 0;
                last = seen + jump;
                if (jump > 0 && (onlyList == null || selectedList)) lines[i] = $"{last}.{m.Groups[2].Value}{l[m.Length..]}";
            }
            else if (l.Length > 0 && !char.IsWhiteSpace(l[0]))
            {
                if (l[0] is '-' or '*' && l.Length > 1 && l[1] == ' ') continue;
                inList = false;
                paragraphs++;
                introduces = trimmed.EndsWith(':');
            }
        }
        return string.Join('\n', lines);
    }

    /// <summary>First line where Renumber would change a restarted numbered list, or -1 without allocating copies.</summary>
    private static int FirstRestartedNumberingLine(string text)
    {
        var last = 0;
        var inList = false;
        var seen = 0;
        var paragraphs = 0;
        var introduces = false;
        var span = text.AsSpan();
        var lineIndex = 0;
        var pos = 0;
        while (pos <= span.Length)
        {
            var nl = span[pos..].IndexOf('\n');
            var line = nl < 0 ? span[pos..] : span.Slice(pos, nl);
            var trimmed = line.TrimEnd();
            if (line.Length > 0 && line[0] == '#' || (trimmed.Length > 4 && trimmed.StartsWith("**", StringComparison.Ordinal) && trimmed.EndsWith("**", StringComparison.Ordinal)))
            {
                last = 0;
                inList = introduces = false;
            }
            else if (TryParseListNumber(line, out var n))
            {
                if (!inList)
                {
                    if (n == 1 && last > 0 && paragraphs <= 2 && !introduces)
                        return lineIndex;
                    seen = n;
                }
                else seen++;
                inList = true;
                paragraphs = 0;
                last = seen;
            }
            else if (line.Length > 0 && !char.IsWhiteSpace(line[0]))
            {
                if (!((line[0] is '-' or '*') && line.Length > 1 && line[1] == ' '))
                {
                    inList = false;
                    paragraphs++;
                    introduces = trimmed.Length > 0 && trimmed[^1] == ':';
                }
            }
            if (nl < 0) break;
            pos += nl + 1;
            lineIndex++;
        }
        return -1;
    }

    private static bool TryParseListNumber(ReadOnlySpan<char> line, out int value)
    {
        value = 0;
        var digits = 0;
        while (digits < line.Length && line[digits] is >= '0' and <= '9') digits++;
        if (digits == 0 || digits + 1 >= line.Length || line[digits] != '.') return false;
        var after = line[digits + 1];
        if (after is not (' ' or '\t')) return false;
        return int.TryParse(line[..digits], out value);
    }

    /// <summary>Style problems that have an automatic fix.</summary>
    public static IEnumerable<Problem> Detect(string topic, string body)
    {
        int Line(int position) => body.AsSpan(0, position).Count('\n');
        if (body.Contains("**", StringComparison.Ordinal))
        {
            foreach (Match m in Emphasis.Matches(body))
                yield return new(Severity.Warning, ProblemKinds.Emphasis, topic, Line(m.Index), L.F("Problem_BadBold", m.Value), m.Groups[1].Value) { MatchOffset = m.Index };
            foreach (Match m in FakeTitle.Matches(body))
                yield return new(Severity.Information, ProblemKinds.FakeTitle, topic, Line(m.Index), L.F("Problem_FakeTitle", m.Groups[1].Value), m.Groups[1].Value) { MatchOffset = m.Index };
        }
        var restarted = FirstRestartedNumberingLine(body);
        if (restarted >= 0)
            yield return new(Severity.Information, ProblemKinds.Numbering, topic, restarted, L.T("Problem_NumberingRestarts"), "");
    }

    /// <summary>The changes a text fix would make to the given topic files.</summary>
    public static List<Change> Propose(string type, IEnumerable<string> files)
    {
        var fix = FromText[type].Apply;
        var changes = new List<Change>();
        foreach (var f in files)
        {
            var source = SourceText.Analyze(Text.Read(f));
            var body = fix(source.Body);
            if (body != source.Body) changes.Add(new(f, Text.Read(f), (source with { Body = body }).ToString()));
        }
        return changes;
    }

    public static void Apply(IEnumerable<Change> changes)
    {
        foreach (var c in changes) Text.Write(c.FilePath, c.After);
    }

    /// <summary>Gives a caption to the first figure without one that shows that image.</summary>
    public static string SetCaption(string body, string url, string caption) =>
        new Regex(@"!\[\s*\]\(" + Regex.Escape(url).Replace("%20", "(?:%20| )") + @"\)").Replace(body, _ => $"![{caption.Replace("[", "\\[").Replace("]", "\\]")}]({url.Replace(" ", "%20")})", 1);

    /// <summary>Changes the target of a link.</summary>
    public static string ChangeTarget(string body, string before, string after) =>
        new Regex(@"(\]\()(" + Regex.Escape(before) + "|" + Regex.Escape(before.Replace(" ", "%20")) + @")(?=[)#])").Replace(body, m => m.Groups[1].Value + after.Replace(" ", "%20"));
}
