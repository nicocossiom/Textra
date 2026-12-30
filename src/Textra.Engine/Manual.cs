using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.Alerts;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.Engine;

/// <summary>A topic ready for the outputs: shared content included and blocks that are not published left out.</summary>
public sealed class Page
{
    public required Topic Topic { get; init; }
    /// <summary>Published blocks with the line of the topic body they come from (from 0).</summary>
    public List<(Block Block, int Line)> Blocks { get; } = [];
    public string RelativePath => Topic.RelativePath;

    /// <summary>The id of each heading, for links to it (<c>topic.md#id</c>).</summary>
    public Dictionary<HeadingBlock, string> HeadingIds { get; } = [];

    /// <summary>Every place of the page a link can name: headings, anchors in the text and figures.</summary>
    public HashSet<string> Anchors { get; } = new(StringComparer.Ordinal);
}

public enum Severity { Error, Warning, Information }

public sealed record Problem(Severity Severity, string Kind, string Topic, int Line, string Message, string Search = "")
{
    // Distinguish identical matches on the same line.
    public int? MatchOffset { get; init; }
}

/// <summary>
/// The kinds of <see cref="Problem"/>. The values are ids, not text. Some still have their old Spanish values because the
/// app compares them as literals; they become English once the app uses these constants.
/// </summary>
public static class ProblemKinds
{
    public const string Variable = "variable";
    public const string Condition = "condition";
    public const string Shared = "shared";
    public const string BrokenAnchor = "broken-anchor";
    public const string Internal = "internal";
    public const string Draft = "draft";
    public const string DuplicateId = "id";
    public const string BadReference = "bad-reference";
    public const string MissingImage = "missing-image";
    public const string BrokenLink = "broken-link";
    public const string Diagram = "diagram";
    public const string MissingCaption = "missing-caption";
    public const string UnusedImage = "unused-image";
    public const string Spelling = "spelling";
    public const string Emphasis = "emphasis";
    public const string FakeTitle = "fake-heading";
    public const string Numbering = "numbering";
    public const string Git = "git";
}

public sealed class Manual
{
    public static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables().UseAlertBlocks().Use<CalloutExtension>().Use<HtmlTableExtension>().UseAutoLinks().UsePreciseSourceLocation().Build();

    private static readonly Regex Command = new(@"^\d+-", RegexOptions.Compiled);
    private static readonly Regex Shared = new(@"^--8<--\s+""([^""]+)""\s*$", RegexOptions.Compiled);
    private static readonly Regex Variable = new(@"\{\{\s*([\w.-]+)\s*\}\}", RegexOptions.Compiled);
    private static readonly Regex NonAlphaNumeric = new("[^a-z0-9]+", RegexOptions.Compiled);

    public required Project Project { get; init; }
    public required string Name { get; init; }
    public required ManualConfig Config { get; init; }
    public List<Topic> Roots { get; } = [];
    /// <summary>Topics in reading order.</summary>
    public List<Topic> Topics { get; } = [];
    internal bool Scoped { get; private set; }
    public List<Page> Pages { get; } = [];
    public List<Figure> Figures { get; } = [];
    public Dictionary<Block, Figure> BlockFigure { get; } = [];
    /// <summary>Image (path from docs/) with the figures that show it.</summary>
    public Dictionary<string, List<Figure>> ImageFigures { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Variables { get; } = [];
    private readonly List<Problem> _loadProblems = [];
    private readonly HashSet<string> _usedShared = [];
    private readonly HashSet<string> _includedChapters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Topic> _topicsByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _topicOrder = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Page> _pagesByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Figure> _figuresByAnchor = new(StringComparer.Ordinal);
    private List<string>? _knownConditions;

    /// <summary>The conditions of each topic that includes a shared chapter: they apply to the whole chapter in this manual.</summary>
    private readonly Dictionary<string, List<string>> _includeConditions = new(
        StringComparer.OrdinalIgnoreCase
    );

    /// <summary>The conditions active in this manual (the project's and its own).</summary>
    public HashSet<string> ActiveConditions =>
        new(Project.Config.Conditions.Concat(Config.Conditions), StringComparer.OrdinalIgnoreCase);

    /// <summary>What this manual's conditions are checked against: its active conditions and its variables.</summary>
    public ConditionContext Context => new(ActiveConditions, Variables);

    /// <summary>
    /// The condition names the project knows: those active in any manual and those its topics and shared content name,
    /// for suggestions while writing.
    /// </summary>
    public List<string> KnownConditions()
    {
        if (_knownConditions != null) return [.. _knownConditions];
        var names = new HashSet<string>(
            Project.Config.Conditions,
            StringComparer.OrdinalIgnoreCase
        );
        foreach (var c in _includeConditions.Values)
            names.UnionWith(c);
        foreach (var manual in Project.ManualNames())
            try
            {
                names.UnionWith(manual.Equals(Name, StringComparison.OrdinalIgnoreCase)
                    ? Config.Conditions
                    : ReadConfig(Project, manual).Conditions);
            }
            catch (Exception e) when (e is IOException or YamlDotNet.Core.YamlException) { }
        foreach (var t in Topics)
        {
            names.UnionWith(t.Data.Conditions);
            if (t.SourceText.Body.Contains("<!--", StringComparison.Ordinal))
                names.UnionWith(Conditions.Used(t.SourceText.Body));
        }
        // terms that test a variable are not conditions
        names.RemoveWhere(n => n.Contains('=') || Project.Config.Variables.ContainsKey(n));
        if (Directory.Exists(Project.SharedFolder))
            foreach (
                var f in Directory.EnumerateFiles(
                    Project.SharedFolder,
                    "*.md",
                    SearchOption.AllDirectories
                )
            )
            {
                var content = Text.Read(f);
                if (content.Contains("<!--", StringComparison.Ordinal))
                    names.UnionWith(Conditions.Used(content).Where(n => !n.Contains('=')));
            }
        _knownConditions = names.Order(StringComparer.OrdinalIgnoreCase).ToList();
        return [.. _knownConditions];
    }

    public string Folder => Path.Combine(Project.ManualsFolder, Name);
    public string Docs => Path.Combine(Folder, "docs");

    /// <summary>
    /// The file that holds a topic's own conditions in this manual: for the first topic of a shared chapter, the topic
    /// that includes it (so they apply only here); otherwise the topic itself.
    /// </summary>
    public string ConditionsFile(Topic t) =>
        t.IncludedBy != null && t.Parent?.IncludedBy == null ? t.IncludedBy : t.RelativePath;

    /// <summary>The conditions of a topic in this manual (see <see cref="ConditionsFile"/>).</summary>
    public List<string> TopicConditions(Topic t) =>
        ConditionsFile(t) == t.RelativePath
            ? t.Data.Conditions
            : _includeConditions.GetValueOrDefault(t.IncludedBy!) ?? [];

    /// <summary>The relative link from one topic to a file, both from docs/ (also into and out of shared/).</summary>
    public string Link(string fromPage, string towards) =>
        Paths.Relative(fromPage, towards, $"manuals/{Name}/docs");
    public string FilePath(string docsPath) => Path.Combine(Docs, docsPath.Replace('/', Path.DirectorySeparatorChar));
    public Topic? Topic(string path) => _topicsByPath.Count == Topics.Count
        ? _topicsByPath.GetValueOrDefault(path)
        : Topics.FirstOrDefault(t => t.RelativePath.Equals(path, StringComparison.OrdinalIgnoreCase));
    public Page? Page(string path) => _pagesByPath.Count == Pages.Count
        ? _pagesByPath.GetValueOrDefault(path)
        : Pages.FirstOrDefault(p => p.RelativePath.Equals(path, StringComparison.OrdinalIgnoreCase));
    public int TopicIndex(string path) => _topicOrder.Count == Topics.Count && _topicOrder.TryGetValue(path, out var index)
        ? index
        : Topics.FindIndex(t => t.RelativePath.Equals(path, StringComparison.OrdinalIgnoreCase));

    public static ManualConfig ReadConfig(Project project, string name) =>
        Yaml.Read<ManualConfig>(File.ReadAllText(Path.Combine(project.ManualsFolder, name, "manual.yml")));

    public void SaveConfig() => Text.Write(Path.Combine(Folder, "manual.yml"), Yaml.Write(Config));

    /// <param name="unsaved">Bodies that replace the file's (topic path, Markdown).</param>
    public static Manual Load(Project project, string name, IReadOnlyDictionary<string, string>? unsaved = null,
        string? scope = null, bool descendants = false, IEnumerable<string>? conditions = null)
    {
        var m = new Manual { Project = project, Name = name, Config = ReadConfig(project, name) };
        if (m.Config.Format > ManualConfig.CurrentFormat)
            throw new InvalidDataException(L.F("Manual_NewerFormat", name, m.Config.Format));
        foreach (var (k, v) in project.Config.Variables) m.Variables[k] = v.Default;
        foreach (var (k, v) in m.Config.Variables) m.Variables[k] = v;
        foreach (var (k, v) in m.Config.Variables)
            if (project.Config.Variables.GetValueOrDefault(k)?.Check(v) is { } bad)
                m._loadProblems.Add(new(Severity.Error, ProblemKinds.Variable, "", 0, L.F(bad, k, v), k));

        SourceText Source(string path)
        {
            var source = SourceText.Analyze(Text.Read(m.FilePath(path)));
            return unsaved != null && unsaved.TryGetValue(path, out var body)
                ? source with { Body = body, }
                : source;
        }

        Topic Read(
            string path,
            int depth,
            Topic? parent,
            string? includedBy,
            SourceText? read = null
        )
        {
            var source = read ?? Source(path);
            var topic = new Topic { RelativePath = path, Depth = depth, SourceText = source, Parent = parent, Data = source.Data,
                IncludedBy = includedBy };
            (parent?.Children ?? m.Roots).Add(topic);
            m._topicOrder[path] = m.Topics.Count;
            m._topicsByPath.TryAdd(path, topic);
            m.Topics.Add(topic);
            return topic;
        }

        // a topic with "include: folder" is replaced by the topics of shared/folder (its index.md, if it has one, and the rest)
        void Include(
            string stub,
            SourceText source,
            string folder,
            int depth,
            Topic? parent,
            string? includedBy
        )
        {
            var name = Paths.Normalize(folder.Trim());
            var shared = Paths.SharedRoot + name;
            if (name.Length == 0 || name.StartsWith("..") || !Directory.Exists(m.FilePath(shared)))
            {
                m._loadProblems.Add(
                    new(
                        Severity.Error,
                        ProblemKinds.Shared,
                        stub,
                        0,
                        L.F("Problem_MissingSharedChapter", folder),
                        folder
                    )
                );
                Read(stub, depth, parent, includedBy, source);
                return;
            }
            if (!m._includedChapters.Add(name))
            {
                m._loadProblems.Add(
                    new(
                        Severity.Error,
                        ProblemKinds.Shared,
                        includedBy ?? stub,
                        0,
                        L.F("Problem_SharedChapterTwice", name),
                        folder
                    )
                );
                return;
            }
            var by = includedBy ?? stub;
            if (source.Data.Conditions.Count > 0)
                m._includeConditions[stub] = source.Data.Conditions;
            if (File.Exists(m.FilePath(shared + "/index.md")))
            {
                var head = Read(shared + "/index.md", depth, parent, by);
                Walk(shared, depth + 1, head, by);
            }
            else
                Walk(shared, depth, parent, by);
        }

        void Walk(string folder, int depth, Topic? parent, string? includedBy = null)
        {
            var entries = Directory.EnumerateFileSystemEntries(m.FilePath(folder))
                .Select(e => Path.GetFileName(e)!)
                .Where(n => Command.IsMatch(n))
                .OrderBy(n => int.Parse(n[..n.IndexOf('-')])).ThenBy(n => n, StringComparer.Ordinal);
            foreach (var n in entries)
            {
                var path = folder.Length == 0 ? n : $"{folder}/{n}";
                if (Directory.Exists(m.FilePath(path)))
                {
                    if (!File.Exists(m.FilePath(path + "/index.md"))) continue;
                    var topic = Read(path + "/index.md", depth, parent, includedBy);
                    Walk(path, depth + 1, topic, includedBy);
                }
                else if (n.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    var source = Source(path);
                    if (source.Data.Include is { Length: > 0 } include)
                        Include(path, source, include, depth, parent, includedBy);
                    else Read(path, depth, parent, includedBy, source);
                }
            }
        }

        if (File.Exists(m.FilePath("index.md"))) Read("index.md", 1, null, null);
        Walk("", 1, null);
        if (conditions != null) m.Config.Conditions = conditions.ToList();
        if (scope != null)
        {
            var selected = m.Topic(scope) ?? throw new InvalidDataException(scope);
            m.Scoped = true;
            m.MarkExcluded();
            var keep = new HashSet<Topic>();
            void IncludeTree(Topic topic)
            {
                keep.Add(topic);
                if (descendants) foreach (var child in topic.Children) IncludeTree(child);
            }
            IncludeTree(selected);
            if (!descendants) selected.Children.Clear();
            m.Roots.Clear();
            m.Roots.Add(selected);
            m.Topics.RemoveAll(t => !keep.Contains(t));
            m._topicsByPath.Clear();
            m._topicOrder.Clear();
            foreach (var t in m.Topics)
            {
                m._topicOrder[t.RelativePath] = m._topicOrder.Count;
                m._topicsByPath[t.RelativePath] = t;
            }
            m._loadProblems.RemoveAll(p => p.Topic != "" && m.Topic(p.Topic) == null);
        }
        m.Prepare();
        return m;
    }

    private string Substitute(string text, string topic) =>
        !text.Contains("{{", StringComparison.Ordinal) ? text : Variable.Replace(text, v =>
    {
        if (Variables.TryGetValue(v.Groups[1].Value, out var value)) return value;
        var line = text.AsSpan(0, v.Index).Count('\n');
        _loadProblems.Add(new(Severity.Error, ProblemKinds.Variable, topic, line, L.F("Problem_UndefinedVariable", v.Groups[1].Value), v.Value));
        return v.Value;
    });

    private void MarkExcluded()
    {
        var active = Context;
        foreach (var topic in Topics)
        {
            bool Out(List<string> conditions) =>
                conditions.Count > 0 && !active.Any(conditions);
            var stub =
                topic.IncludedBy != null && topic.Parent?.IncludedBy == null
                    ? _includeConditions.GetValueOrDefault(topic.IncludedBy)
                    : null;
            topic.Excluded =
                (topic.Parent?.Excluded ?? false)
                || Out(topic.Data.Conditions)
                || (stub != null && Out(stub));
        }
    }

    private void Prepare()
    {
        var active = Context;
        var anchors = new HashSet<string>();
        // topics come before their subtopics
        // terms that test variables: the variable exists and the values suit it
        foreach (var topic in Topics)
        {
            foreach (var c in topic.Data.Conditions)
                if (Conditions.Check(c, Project.Config.Variables) is { } message)
                    _loadProblems.Add(new(Severity.Error, ProblemKinds.Condition, topic.RelativePath, 0, message, c));
            if (topic.SourceText.Body.Contains("<!--", StringComparison.Ordinal))
                foreach (var (line, term) in Conditions.UsedAt(topic.SourceText.Body))
                    if (Conditions.Check(term, Project.Config.Variables) is { } message)
                        _loadProblems.Add(new(Severity.Error, ProblemKinds.Condition, topic.RelativePath, line, message, term));
        }
        MarkExcluded();
        foreach (var topic in Topics)
        {
            var page = new Page { Topic = topic };
            var stack = new ConditionStack(active);

            void Problem(int line,string key) => _loadProblems.Add(new(Severity.Error, ProblemKinds.Condition, topic.RelativePath, line, L.T(key), ""));

            // conditional parts inside a block (a list, a callout, a paragraph); false if nothing of it is left
            bool Keep(Block block, int line)
            {
                switch (block)
                {
                    case Markdig.Extensions.Tables.Table table:
                        // a cell is never removed (the columns would move): only its text
                        foreach (
                            var leaf in table
                                .Descendants<LeafBlock>()
                                .Where(ConditionStack.HasInlineMarkers)
                        )
                        foreach (var p in ConditionStack.FilterInlines(leaf.Inline!, active))
                            Problem(line, p);
                        return true;
                    case ContainerBlock c:
                        var inner = new ConditionStack(active);
                        foreach (var original in c.ToList())
                        {
                            var child = original;
                            if (child is HtmlBlock text && TextWithMarkers(text) is { } paragraph)
                            {
                                c.Insert(c.IndexOf(child), paragraph);
                                c.Remove(child);
                                child = paragraph;
                            }
                            var at = block.Line == line ? line + (child.Line - block.Line) : line;
                            if (child is HtmlBlock h && Markers(h) is { Count: > 0 } markers)
                            {
                                foreach (var marker in markers)
                                    if (inner.Apply(marker) is { } p)
                                        Problem(at, p);
                                c.Remove(child);
                            }
                            else if (!inner.Active || !Keep(child, at))
                                c.Remove(child);
                        }
                        if (inner.Count > 0)
                            Problem(line, "Problem_UnclosedIf");
                        return c is not (ListBlock or ListItemBlock or QuoteBlock) || c.Count > 0;
                    case LeafBlock leaf when ConditionStack.HasInlineMarkers(leaf):
                        foreach (var p in ConditionStack.FilterInlines(leaf.Inline!, active))
                            Problem(line, p);
                        return leaf is not ParagraphBlock
                            || !string.IsNullOrWhiteSpace(PlainText(leaf))
                            || leaf.Inline!.Any(i => i is LinkInline or HtmlInline);
                    default:
                        return true;
                            }
                        }

            void Add(string text, int? pinnedLine)
            {
                foreach (
                    var parsed in Markdown
                        .Parse(Substitute(text, topic.RelativePath), Pipeline)
                        .ToList()
                )
                {
                    var block =
                        parsed is HtmlBlock h && TextWithMarkers(h) is { } paragraph
                            ? paragraph
                            : parsed;
                    var line = pinnedLine ?? block.Line;
                    if (block is HtmlBlock html)
                    {
                        foreach (var marker in Markers(html))
                            if (stack.Apply(marker) is { } key)
                                Problem(line, key);
                        continue;
                    }
                    if (!stack.Active) continue;
                    if (block is ParagraphBlock p && p.Inline != null && Shared.Match(PlainText(p.Inline)) is { Success: true } inc)
                    {
                        var file = Path.Combine(Project.SharedFolder, inc.Groups[1].Value);
                        if (pinnedLine == null && File.Exists(file))
                        {
                            _usedShared.Add(inc.Groups[1].Value);
                            Add(SourceText.Analyze(Text.Read(file)).Body, line);
                        }
                        else _loadProblems.Add(new(Severity.Error, ProblemKinds.Shared, topic.RelativePath, line, L.F("Problem_MissingShared", inc.Groups[1].Value), inc.Groups[1].Value));
                        continue;
                    }
                    if (block is AlertBlock a && a.Kind.ToString().Equals("INTERNAL", StringComparison.OrdinalIgnoreCase))
                    {
                        _loadProblems.Add(new(Severity.Information, ProblemKinds.Internal, topic.RelativePath, line, L.F("Problem_InternalNote", Summary(a)), ""));
                        continue;
                    }
                    if (!Keep(block, line))
                        continue;
                    page.Blocks.Add((block, line));
                }
            }

            Add(topic.SourceText.Body, null);
            if (stack.Count > 0)
                Problem( 0,"Problem_UnclosedIf");
            AddAnchors(page);
            if (page.Blocks.Select(b => b.Block).OfType<HeadingBlock>().FirstOrDefault() is { } heading)
                topic.IncludedTitle = PlainText(heading).Trim();
            if (topic.Data.Hidden || topic.Excluded) continue;
            Pages.Add(page);
            _pagesByPath.TryAdd(page.RelativePath, page);

            // figures are numbered across the manual (images and diagrams with a caption), in reading order
            foreach (var (block, _) in page.Blocks)
                foreach (var b in FigureCandidates(block))
                {
                    string caption, path, name;
                    if (b is FencedCodeBlock diagram)
                    {
                        caption = Diagrams.Caption(diagram);
                        if (caption.Length == 0) continue;
                        name = "fig-" + Slug(caption);
                        path = "";
                    }
                    else if (ImageOnly((ParagraphBlock)b) is { } image)
                    {
                        caption = PlainText(image).Trim();
                        if (caption.Length == 0 || Paths.IsExternal(image.Url ?? "")) continue;
                        path = Paths.Resolve(topic.RelativePath, Uri.UnescapeDataString(image.Url ?? ""));
                        name = "fig-" + NonAlphaNumeric.Replace(Path.GetFileNameWithoutExtension(path).ToLowerInvariant(), "-").Trim('-');
                    }
                    else continue;
                    var anchor = name;
                    for (var n = 2; !anchors.Add(anchor); n++) anchor = $"{name}-{n}";
                    // a diagram has no file: it is named by its topic and its anchor
                    if (path.Length == 0) path = $"{topic.RelativePath}#{anchor}";
                    page.Anchors.Add(anchor);
                    var figure = new Figure(Figures.Count + 1, topic.RelativePath, anchor, caption, path);
                    Figures.Add(figure);
                    _figuresByAnchor.TryAdd(anchor, figure);
                    BlockFigure[b] = figure;
                    if (!ImageFigures.TryGetValue(path, out var list)) ImageFigures[path] = list = [];
                    list.Add(figure);
                }
        }
    }

    private static readonly Regex StartsWithMarker = new(
        @"^\s*<!--\s*(?:if\b|if\s+not\b|else\b|end\s*if\b)[^>]*-->\s*\S",
        RegexOptions.Compiled | RegexOptions.IgnoreCase
    );

    /// <summary>
    /// A paragraph that begins with a conditional marker ("&lt;!-- if: a --&gt;text…") is read by Markdown as HTML: it is
    /// read again as a paragraph, so that its markers are inline.
    /// </summary>
    private static ParagraphBlock? TextWithMarkers(HtmlBlock html)
    {
        var text = html.Lines.ToString();
        if (!StartsWithMarker.IsMatch(text))
            return null;
        // a zero-width space in front stops it being HTML; it is taken out again
        var doc = Markdown.Parse("\u200B" + text.TrimStart(), Pipeline);
        if (doc.Count != 1 || doc[0] is not ParagraphBlock p)
            return null;
        doc.RemoveAt(0);
        if (
            p.Inline?.FirstChild is LiteralInline first
            && first.Content.Length > 0
            && first.Content.CurrentChar == '\u200B'
        )
        {
            first.Content = new Markdig.Helpers.StringSlice(first.Content.ToString()[1..]);
            if (first.Content.Length == 0)
                first.Remove();
        }
        p.Line = html.Line;
        p.Column = html.Column;
        return p;
    }

    /// <summary>The conditional markers of an HTML block, one per line.</summary>
    private static List<ConditionMarker> Markers(HtmlBlock html) =>
        html
            .Lines.ToString()
            .Split('\n')
            .Select(Conditions.Parse)
            .OfType<ConditionMarker>()
            .ToList();

    /// <summary>Ids of the page's headings ({#id} or from the text, unique in the page) and its anchors in the text.</summary>
    private void AddAnchors(Page page)
    {
        foreach (var (block, line) in page.Blocks)
        {
            foreach (var h in Anchors.Headings(block))
            {
                var own = Anchors.TakeHeadingId(h);
                var id = own ?? Slug(PlainText(h));
                if (id.Length == 0)
                    id = "section";
                var unique = id;
                for (var n = 2; !page.Anchors.Add(unique); n++)
                    unique = $"{id}-{n}";
                if (own != null && unique != own)
                    _loadProblems.Add(
                        new(
                            Severity.Error,
                            ProblemKinds.BrokenAnchor,
                            page.RelativePath,
                            line,
                            L.F("Problem_DuplicateAnchor", own),
                            own
                        )
                    );
                page.HeadingIds[h] = unique;
            }
            foreach (var (_, id) in Anchors.InText(block))
                if (!page.Anchors.Add(id))
                    _loadProblems.Add(
                        new(
                            Severity.Error,
                            ProblemKinds.BrokenAnchor,
                            page.RelativePath,
                            line,
                            L.F("Problem_DuplicateAnchor", id),
                            id
                        )
                    );
        }
    }

    /// <summary>Lower case without accents, with hyphens: "Café settings" → "cafe-settings".</summary>
    public static string Slug(string text)
    {
        var plain = string.Concat(text.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark));
        var slug = NonAlphaNumeric.Replace(plain.ToLowerInvariant(), "-").Trim('-');
        return slug.Length > 48 ? slug[..48].TrimEnd('-') : slug;
    }

    /// <summary>Paragraphs and diagrams that can be a figure, in order (tables have no figures).</summary>
    public static IEnumerable<Block> FigureCandidates(Block block) => block switch
    {
        ParagraphBlock p => [p],
        FencedCodeBlock f when Diagrams.IsDiagram(f) => [f],
        Markdig.Extensions.Tables.Table => [],
        ContainerBlock c => c.SelectMany(FigureCandidates),
        _ => [],
    };

    /// <summary>Mermaid diagrams of a block, container or leaf.</summary>
    public static IEnumerable<FencedCodeBlock> DiagramsOf(Block block) => FigureCandidates(block).OfType<FencedCodeBlock>();

    /// <summary>The figure an image link points to; the one on the same page is preferred.</summary>
    public Figure? ReferencedFigure(string page, string url)
    {
        if (Paths.IsExternal(url)) return null;
        var hash = url.IndexOf('#');
        // a figure (a diagram always) can also be cited by its anchor, unique in the manual: "#fig-flow" in the same topic or "other.md#fig-flow"
        if (hash >= 0 && url.AsSpan(hash + 1).StartsWith("fig-", StringComparison.Ordinal))
        {
            var anchor = url[(hash + 1)..];
            var byAnchor = _figuresByAnchor.Count == Figures.Count
                ? _figuresByAnchor.GetValueOrDefault(anchor)
                : Figures.FirstOrDefault(f => f.Anchor == anchor);
            if (byAnchor != null) return byAnchor;
        }
        var target = hash >= 0 ? url[..hash] : url;
        if (!ImageFigures.TryGetValue(Paths.Resolve(page, Uri.UnescapeDataString(target)), out var l)) return null;
        for (var i = 0; i < l.Count; i++)
            if (l[i].Page == page) return l[i];
        return l[0];
    }

    public static IEnumerable<ParagraphBlock> Paragraphs(Block block) => block switch
    {
        ParagraphBlock p => [p],
        Markdig.Extensions.Tables.Table => [],
        ContainerBlock c => c.SelectMany(Paragraphs),
        _ => [],
    };

    // Existing width-only titles remain valid. Reserve a trailing " {width=N%}"
    // for images whose Markdown title also supplies a human-readable tooltip.
    private static readonly Regex WidthInTitle = new(@"(?:^width=([0-9]{1,3})%| \{width=([0-9]{1,3})%\})\z", RegexOptions.Compiled);

    public static (string? Title, int? Width) ParseFigureTitle(string? title)
    {
        if (string.IsNullOrEmpty(title)) return (title, null);
        var match = WidthInTitle.Match(title);
        if (!match.Success) return (title, null);
        var width = int.Parse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
        if (width is < 1 or > 100) return (title, null);
        return (match.Index == 0 ? null : title[..match.Index], width);
    }

    public static int? RequestedWidth(LinkInline image) => ParseFigureTitle(image.Title).Width;

    /// <summary>The image of a paragraph that holds nothing else.</summary>
    public static LinkInline? ImageOnly(ParagraphBlock p)
    {
        LinkInline? image = null;
        foreach (var i in p.Inline ?? Enumerable.Empty<Inline>())
        {
            if (i is LinkInline { IsImage: true } l && image == null) image = l;
            else if (i is LineBreakInline || (i is LiteralInline t && string.IsNullOrWhiteSpace(t.Content.ToString()))) continue;
            else return null;
        }
        return image;
    }

    public static string PlainText(Inline inline)
    {
        if (inline is LiteralInline lit) return lit.Content.ToString();
        if (inline is CodeInline code) return code.Content;
        var sb = new System.Text.StringBuilder();
        AppendPlainText(inline, sb);
        return sb.ToString();
    }

    internal static void AppendPlainText(Inline inline, System.Text.StringBuilder sb)
    {
        switch (inline)
        {
            case LiteralInline l:
                if (!l.Content.IsEmpty) sb.Append(l.Content.Text, l.Content.Start, l.Content.Length);
                break;
            case CodeInline c:
                sb.Append(c.Content);
                break;
            case LineBreakInline:
                sb.Append(' ');
                break;
            case HtmlEntityInline e:
                if (!e.Transcoded.IsEmpty) sb.Append(e.Transcoded.Text, e.Transcoded.Start, e.Transcoded.Length);
                break;
            case ContainerInline c:
                for (var child = c.FirstChild; child != null; child = child.NextSibling)
                    AppendPlainText(child, sb);
                break;
            case AutolinkInline a:
                sb.Append(a.Url);
                break;
        }
    }

    public static string PlainText(Block block)
    {
        if (block is LeafBlock { Inline: { } inline }) return PlainText((Inline)inline);
        if (block is LeafBlock leaf) return leaf.Lines.ToString();
        var sb = new System.Text.StringBuilder();
        AppendPlainText(block, sb);
        return sb.ToString();
    }

    internal static void AppendPlainText(Block block, System.Text.StringBuilder sb)
    {
        switch (block)
        {
            case LeafBlock { Inline: { } i }:
                AppendPlainText((Inline)i, sb);
                break;
            case LeafBlock l:
                sb.Append(l.Lines.ToString());
                break;
            case ContainerBlock c:
                var first = true;
                foreach (var child in c)
                {
                    if (!first) sb.Append(' ');
                    first = false;
                    AppendPlainText(child, sb);
                }
                break;
        }
    }

    private static string Summary(Block b)
    {
        var t = PlainText(b).Trim();
        return t.Length > 90 ? t[..90] + "…" : t;
    }

    /// <summary>Links and images of a block, container or leaf.</summary>
    public static IEnumerable<LinkInline> Links(Block block) => block switch
    {
        ContainerBlock c => c.SelectMany(Links),
        LeafBlock { Inline: { } i } => i.Descendants<LinkInline>(),
        _ => [],
    };

    /// <summary>Topics with links to the given paths (to warn before deleting).</summary>
    public List<(Topic Source, string Target)> IncomingLinks(IEnumerable<Topic> targets)
    {
        var paths = targets.Select(t => t.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var images = targets.SelectMany(t => Figures.Where(f => f.Page == t.RelativePath)).Select(f => f.Image).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (from p in Pages
                where !paths.Contains(p.RelativePath)
                from b in p.Blocks
                from l in Links(b.Block)
                where !l.IsImage && !Paths.IsExternal(l.Url ?? "")
                let d = Paths.Resolve(p.RelativePath, Uri.UnescapeDataString((l.Url ?? "").Split('#')[0]))
                where paths.Contains(d) || images.Contains(d)
                select (p.Topic, d)).Distinct().ToList();
    }

    public static bool IsImage(string path) =>
        path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase);

    private static bool Mentions(string text, string name, string escapedName) =>
        text.Contains(name, StringComparison.OrdinalIgnoreCase)
        || (!ReferenceEquals(name, escapedName) && text.Contains(escapedName, StringComparison.OrdinalIgnoreCase));

    public List<Problem> Check()
    {
        var problems = new List<Problem>(_loadProblems);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var existsCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool Exists(string target)
        {
            if (existsCache.TryGetValue(target, out var ok)) return ok;
            return existsCache[target] = _topicsByPath.ContainsKey(target) || File.Exists(FilePath(target));
        }
        foreach (var t in Topics)
        {
            problems.AddRange(Fixes.Detect(t.RelativePath, t.SourceText.Body));
            if (t.Data.Status == Statuses.Draft) problems.Add(new(Severity.Information, ProblemKinds.Draft, t.RelativePath, 0, L.F("Problem_Draft", t.Title)));
            if (t.Data.Id is { Length: > 0 } id && !ids.TryAdd(id, t.RelativePath))
                problems.Add(new(Severity.Error, ProblemKinds.DuplicateId, t.RelativePath, 0, L.F("Problem_DuplicateId", id, ids[id])));
        }
        foreach (var p in Pages)
            foreach (var (block, line) in p.Blocks)
            {
                foreach (var l in Links(block))
                {
                    var url = Uri.UnescapeDataString(l.Url ?? "");
                    if (!l.IsImage && url.Contains("#fig-", StringComparison.Ordinal) && ReferencedFigure(p.RelativePath, url) == null)
                    {
                        problems.Add(new(Severity.Error, ProblemKinds.BadReference, p.RelativePath, line, L.F("Problem_BadReference", url), url));
                        continue;
                    }
                    if (Paths.IsExternal(url))
                        continue;
                    var hash = url.IndexOf('#');
                    var pathPart = hash >= 0 ? url[..hash] : url;
                    var anchorPart = hash >= 0 ? url[(hash + 1)..] : null;
                    if (pathPart.Length == 0)
                    {
                        if (anchorPart != null && !p.Anchors.Contains(anchorPart))
                            problems.Add(
                                new(
                                    Severity.Error,
                                    ProblemKinds.BrokenAnchor,
                                    p.RelativePath,
                                    line,
                                    L.F("Problem_BrokenAnchor", anchorPart, url),
                                    url
                                )
                            );
                        continue;
                    }
                    var target = Paths.Resolve(p.RelativePath, pathPart);
                    var exists = Exists(target);
                    var isImage = IsImage(target);
                    if (isImage) used.Add(target);
                    if (l.IsImage)
                    {
                        if (!exists) problems.Add(new(Severity.Error, ProblemKinds.MissingImage, p.RelativePath, line, L.F("Problem_MissingImage", url), url));
                    }
                    else if (isImage && !ImageFigures.ContainsKey(target))
                        problems.Add(new(Severity.Error, ProblemKinds.BadReference, p.RelativePath, line, L.F("Problem_BadReference", url), url));
                    else if (!exists)
                        problems.Add(new(Severity.Error, ProblemKinds.BrokenLink, p.RelativePath, line, L.F("Problem_BrokenLink", url), url));
                    else if (target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && Page(target) is not { } targetPage)
                    {
                        // a topic of another edition (its conditions are not active) is published as plain text
                        if (Topic(target) is { Excluded: true, Data.Hidden: false })
                            problems.Add(
                                new(
                                    Severity.Warning,
                                    ProblemKinds.BrokenLink,
                                    p.RelativePath,
                                    line,
                                    L.F("Problem_LinkToExcludedTopic", url),
                                    url
                                )
                            );
                        else
                            problems.Add(new(Severity.Error, ProblemKinds.BrokenLink, p.RelativePath, line, L.F("Problem_LinkToHiddenTopic", url),
                                    url
                                )
                            );
                    }
                    else if (
                        anchorPart != null
                        && Page(target) is { } linked
                        && !linked.Anchors.Contains(anchorPart)
                    )
                        problems.Add(
                            new(
                                Severity.Error,
                                ProblemKinds.BrokenAnchor,
                                p.RelativePath,
                                line,
                                L.F("Problem_BrokenAnchor", anchorPart, url), url));
                }
                foreach (var diagram in DiagramsOf(block))
                    if (Diagrams.Draw(Diagrams.Code(diagram)).Error is { } error)
                    {
                        // the line of the error within the topic, if the block is the topic's own (not shared content)
                        var location = block.Line == line && error.Line > 0 ? line + (diagram.Line - block.Line) + error.Line : line;
                        problems.Add(new(Severity.Error, ProblemKinds.Diagram, p.RelativePath, location, L.F("Problem_Diagram", error.Message), error.Text));
                    }
                foreach (var paragraph in Paragraphs(block))
                    if (ImageOnly(paragraph) is { } img && PlainText((Inline)img).Trim().Length == 0)
                        problems.Add(new(Severity.Warning, ProblemKinds.MissingCaption, p.RelativePath, line, L.F("Problem_MissingCaption", img.Url), img.Url ?? ""));
            }

        var imagesFolder = Path.Combine(Docs, "images");
        if (Directory.Exists(imagesFolder))
        {
            // images of hidden topics or unpublished blocks also count as used; check lazily only for unreferenced files
            foreach (var f in Directory.EnumerateFiles(imagesFolder, "*", SearchOption.AllDirectories))
            {
                var path = Path.GetRelativePath(Docs, f).Replace('\\', '/');
                if (used.Contains(path)) continue;
                var name = Path.GetFileName(f);
                var escaped = Uri.EscapeDataString(name);
                if (escaped == name) escaped = name;
                var found = false;
                for (var i = 0; i < Topics.Count; i++)
                    if (Mentions(Topics[i].SourceText.Body, name, escaped)) { found = true; break; }
                if (!found)
                    problems.Add(
                        new(
                            Severity.Warning,
                            ProblemKinds.UnusedImage,
                            "",
                            0,
                            L.F("Problem_UnusedImage", path),
                            path));
            }
        }
        // the shared images can be used by any manual of the project
        var sharedImages = Path.Combine(Project.SharedFolder, "images");
        if (Directory.Exists(sharedImages))
        {
            var candidates = new List<(string Path, string Name, string Escaped)>();
            foreach (var f in Directory.EnumerateFiles(sharedImages, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(Project.SharedFolder, f).Replace('\\', '/');
                if (used.Contains(Paths.SharedRoot + rel)) continue;
                var name = Path.GetFileName(f);
                var escaped = Uri.EscapeDataString(name);
                if (escaped == name) escaped = name;
                var found = false;
                for (var i = 0; i < Topics.Count; i++)
                    if (Mentions(Topics[i].SourceText.Body, name, escaped)) { found = true; break; }
                if (!found) candidates.Add(("shared/" + rel, name, escaped));
            }
            if (candidates.Count > 0)
            {
                // Scan other manuals and shared markdown files once, eliminating matched candidates early.
                var ownDocs = Path.GetFullPath(Docs);
                var files = Directory.EnumerateFiles(Project.ManualsFolder, "*.md", SearchOption.AllDirectories)
                    .Where(f => !Path.GetFullPath(f).StartsWith(ownDocs + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    .Concat(Directory.EnumerateFiles(Project.SharedFolder, "*.md", SearchOption.AllDirectories));
                foreach (var mdFile in files)
                {
                    if (candidates.Count == 0) break;
                    var text = Text.Read(mdFile);
                    for (var i = candidates.Count - 1; i >= 0; i--)
                        if (Mentions(text, candidates[i].Name, candidates[i].Escaped))
                            candidates.RemoveAt(i);
                }
                foreach (var c in candidates)
                    problems.Add(new(Severity.Warning, ProblemKinds.UnusedImage, "", 0, L.F("Problem_UnusedImage", c.Path), c.Path));
            }
        }
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < Topics.Count; i++) order.TryAdd(Topics[i].RelativePath, i);
        return ValidationPolicy.Load(Project).Apply(this, problems.Distinct()).OrderBy(x => x.Severity).ThenBy(x => order.GetValueOrDefault(x.Topic, -1)).ThenBy(x => x.Line).ToList();
    }
}
