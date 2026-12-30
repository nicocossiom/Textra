using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.Engine;

/// <summary>A spell checker for one language: where the words it does not know are, and suggestions for one of them.</summary>
public interface ISpellCheck
{
    IEnumerable<(int Start, int Length)> Errors(string text);
    IReadOnlyList<string> Suggestions(string word);
}

/// <summary>
/// Spell checking of the topics. The project dictionary (dictionary.txt, one word per line) holds the project's own
/// terms that the system's spell checker does not know.
/// </summary>
public static class Spelling
{
    public const string FilePath = "dictionary.txt";

    private static readonly Regex Ignorable = new(@"\d|^\p{Lu}[\p{Lu}\d-]+$|[_/\\@.]", RegexOptions.Compiled);

    public static HashSet<string> Dictionary(Project p)
    {
        var f = Path.Combine(p.Root, FilePath);
        return File.Exists(f)
            ? File.ReadAllLines(f).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Adds the word to the project dictionary, which is kept sorted.</summary>
    public static void Add(Project p, string word) => Add(p, [word]);

    public static void Add(Project p, IEnumerable<string> newWords)
    {
        var f = Path.Combine(p.Root, FilePath);
        var words = Dictionary(p);
        if (!newWords.Aggregate(false, (added, n) => words.Add(n.Trim()) | added)) return;
        var header = L.T("Spelling_DictionaryHeader");
        File.WriteAllText(f, header + "\n" + string.Join("\n", words.Order(StringComparer.CurrentCultureIgnoreCase)) + "\n");
    }

    /// <summary>The text that is read: no code, addresses or image paths.</summary>
    private static string Readable(Inline? i) => i switch
    {
        null => "",
        LiteralInline l => l.Content.ToString(),
        CodeInline c => new string(' ', c.Content.Length),
        LineBreakInline => " ",
        HtmlEntityInline e => e.Transcoded.ToString(),
        LinkInline { IsImage: true } img => " " + string.Concat(img.Select(Readable)) + " ",
        ContainerInline c => string.Concat(c.Select(Readable)),
        _ => " ",
    };

    /// <summary>Languages the spell checker accepts in a manual: those of "languages" or, if none, the manual's.</summary>
    public static IReadOnlyList<string> Languages(Manual m) =>
        m.Config.Languages.Count > 0 ? m.Config.Languages : [m.Config.Language];

    // what is not read as text in the language: what goes in quotes (names of buttons and menus of the interface)
    // and file extensions (".txtr")
    private static readonly Regex NotChecked = new(@"«[^»]*»|""[^""]*""|“[^”]*”|(?<![\p{L}\d])\.[\p{L}\d]+", RegexOptions.Compiled);

    // tables of acronyms and definitions: the first column holds terms, nearly always in another language
    private static readonly Regex TermsHeader = new(@"^(acr[oó]nimos?|siglas?|abreviaturas?|t[eé]rminos?|definici[oó]n(es)?|acronyms?|abbreviations?|terms?|definitions?)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static bool IsTermsTable(Table t) =>
        t.FirstOrDefault() is TableRow { IsHeader: true } row && row.FirstOrDefault() is TableCell cell &&
        cell.Descendants<ParagraphBlock>().FirstOrDefault()?.Inline is { } i && TermsHeader.IsMatch(Readable(i).Trim());

    /// <summary>
    /// Words the spell checker does not know. With several languages, a word is a mistake only if all of them flag it.
    /// Code, what goes in quotes, extensions and tables of acronyms and definitions are not checked.
    /// </summary>
    public static List<Problem> Review(Manual m, IReadOnlyList<ISpellCheck> spellCheckers) =>
        Review(m, spellCheckers, null, default);

    /// <summary>One snapshot per active manual. Store source text and diagnostics, never the parsed tree or COM objects.</summary>
    public sealed class ReviewCache
    {
        private string[] _languages = [];
        private HashSet<string> _words = [];
        private string? _uiLanguage;
        private Dictionary<string, (string Body, List<Problem> Errors)> _topics = [];

        /// <summary>Serialize overlapping saves. A cancelled review never publishes a partial snapshot.</summary>
        public List<Problem> Review(Manual manual, IReadOnlyList<(string Language, ISpellCheck Checker)> available,
            CancellationToken cancellation = default)
        {
            lock (_gate)
            {
                cancellation.ThrowIfCancellationRequested();
                var languages = available.Select(item => item.Language).ToArray();
                var words = OwnWords(manual);
                var previous = _languages.SequenceEqual(languages) && _uiLanguage == L.Language && _words.SetEquals(words)
                    ? _topics : [];
                var next = new Dictionary<string, (string Body, List<Problem> Errors)>();
                var result = Spelling.Review(manual, available.Select(item => item.Checker).ToArray(), words,
                    cancellation, previous, next);
                cancellation.ThrowIfCancellationRequested();
                _topics = next;
                _words = words;
                _languages = languages;
                _uiLanguage = L.Language;
                return result;
            }
        }

        private readonly object _gate = new();
    }

    private static HashSet<string> OwnWords(Manual m)
    {
        var words = Dictionary(m.Project);
        foreach (var v in m.Config.Variables.Keys.Concat(m.Project.Config.Variables.Keys)) words.Add(v);
        return words;
    }

    private static List<Problem> Review(Manual m, IReadOnlyList<ISpellCheck> spellCheckers,
        HashSet<string>? dictionary, CancellationToken cancellation,
        Dictionary<string, (string Body, List<Problem> Errors)>? previous = null,
        Dictionary<string, (string Body, List<Problem> Errors)>? next = null)
    {
        if (spellCheckers.Count == 0) return [];
        var ownWords = dictionary ?? OwnWords(m);
        var others = spellCheckers.Skip(1).ToList();
        var known = new Dictionary<string, bool>();
        bool KnownElsewhere(string word)
        {
            if (!known.TryGetValue(word, out var yes)) known[word] = yes = others.Any(o => !o.Errors(word).Any());
            return yes;
        }
        var problems = new List<Problem>();
        foreach (var t in m.Topics)
        {
            cancellation.ThrowIfCancellationRequested();
            var body = t.SourceText.Body;
            if (previous != null && previous.TryGetValue(t.RelativePath, out var saved) && saved.Body == body)
            {
                next![t.RelativePath] = saved;
                problems.AddRange(saved.Errors);
                continue;
            }
            int startIndex = problems.Count;
            var doc = Markdown.Parse(body, Manual.Pipeline);
            var tables = doc.Descendants<Table>().Where(IsTermsTable).ToHashSet();
            foreach (var leaf in doc.Descendants<LeafBlock>())
            {
                cancellation.ThrowIfCancellationRequested();
                if (leaf is CodeBlock || leaf.Inline == null) continue;
                if (tables.Count > 0 && Ancestors(leaf).OfType<Table>().Any(tables.Contains)) continue;
                var text = NotChecked.Replace(Readable(leaf.Inline), x => new string(' ', x.Length));
                var seen = new HashSet<string>();
                foreach (var (start, length) in spellCheckers[0].Errors(text))
                {
                    var word = text.Substring(start, length);
                    if (ownWords.Contains(word) || Ignorable.IsMatch(word) || !seen.Add(word) || KnownElsewhere(word)) continue;
                    problems.Add(new(Severity.Information, ProblemKinds.Spelling, t.RelativePath, leaf.Line, L.F("Problem_NotInDictionary", word), word));
                }
            }
            if (next != null) next[t.RelativePath] = (body, problems.GetRange(startIndex, problems.Count - startIndex));
        }
        return problems;
    }

    public static List<Problem> Review(Manual m, ISpellCheck spellChecker) => Review(m, [spellChecker]);

    private static IEnumerable<Block> Ancestors(Block b)
    {
        for (var p = b.Parent; p != null; p = p.Parent) yield return p;
    }

    /// <summary>
    /// Unknown words that appear in at least <paramref name="minimum"/> paragraphs: nearly always terms of the product,
    /// good to start the project dictionary with. From most to least frequent.
    /// </summary>
    public static List<(string Word, int Times)> Repeated(IEnumerable<Problem> spelling, int minimum = 3) =>
        spelling.Where(p => p.Kind == ProblemKinds.Spelling)
            .GroupBy(p => p.Search, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Word: g.First().Search, Times: g.Count()))
            .Where(x => x.Times >= minimum)
            .OrderByDescending(x => x.Times).ThenBy(x => x.Word, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
}
