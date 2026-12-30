using System.Text.RegularExpressions;
using YamlDotNet.Serialization;

namespace Textra.Engine;

/// <summary>Relative paths with forward slashes, independent of the drive.</summary>
public static class Paths
{
    public static string Folder(string path) => path.LastIndexOf('/') is var i && i < 0 ? "" : path[..i];

    public static string Normalize(string path)
    {
        if (path.Length == 0) return "";
        if (!path.Contains('\\') && !path.Contains("..", StringComparison.Ordinal) && !path.Contains("//", StringComparison.Ordinal)
            && path[0] != '/' && path[^1] != '/' && !path.StartsWith("./", StringComparison.Ordinal) && !path.Contains("/.", StringComparison.Ordinal))
            return path;
        var parts = new List<string>();
        foreach (var p in path.Replace('\\', '/').Split('/'))
        {
            if (p is "" or ".") continue;
            if (p == ".." && parts.Count > 0 && parts[^1] != "..") parts.RemoveAt(parts.Count - 1);
            else parts.Add(p);
        }
        return string.Join('/', parts);
    }

    private static readonly Regex IntoDocs = new(
        @"^\.\./\.\./\.\./manuals/[^/]+/docs/",
        RegexOptions.Compiled
    );

    /// <summary>
    ///Target of a page's relative link, expressed from docs/. A link from shared/ into a manual's docs/ comes back to
    /// docs/: in each manual that includes the shared topic it goes to that manual's topic of the same path.
    ///</summary>
    public static string Resolve(string page, string target) =>
        IntoDocs.Replace( Normalize(Folder(page) + "/" + target), "");

    /// <summary>
    /// A relative link between two paths from docs/ when either goes into shared/ (starts with ../): both are taken from
    /// the project's root, <paramref name="docsFromRoot"/> being where docs/ is (manuals/&lt;manual&gt;/docs).
    /// </summary>
    public static string Relative(string fromPage, string towards, string docsFromRoot)
    {
        if (!fromPage.StartsWith("../") && !towards.StartsWith("../"))
            return Relative(fromPage, towards);
        return Relative(
            Normalize(docsFromRoot + "/" + fromPage),
            Normalize(docsFromRoot + "/" + towards)
        );
    }

    public static string Relative(string fromPage, string towards)
    {
        var fromFolder = Folder(fromPage);
        var a = fromFolder.Length == 0 ? [] : fromFolder.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var b = towards.Split('/');
        var i = 0;
        while (i < a.Length && i < b.Length - 1 && a[i] == b[i]) i++;
        var up = a.Length - i;
        if (up == 0 && i == 0) return towards;
        var sb = new System.Text.StringBuilder(up * 3 + towards.Length);
        for (var k = 0; k < up; k++) sb.Append("../");
        for (var k = i; k < b.Length; k++)
        {
            if (k > i) sb.Append('/');
            sb.Append(b[k]);
        }
        return sb.ToString();
    }

    /// <summary>
    /// What a path from docs/ that points into the project's shared/ folder starts with: topics of a shared chapter and
    /// shared images are read from there, with links that stay relative.
    /// </summary>
    public const string SharedRoot = "../../../shared/";

    /// <summary>Folder of the outputs (help) where what comes from shared/ goes.</summary>
    public const string SharedOutput = "_shared/";

    public static bool IsShared(string docsPath) =>
        docsPath.StartsWith(SharedRoot, StringComparison.Ordinal);

    /// <summary>Where a file of docs/ (or of shared/) goes in the help: the same path, or under _shared/.</summary>
    public static string Output(string docsPath) =>
        IsShared(docsPath) ? SharedOutput + docsPath[SharedRoot.Length..] : docsPath;

    private static readonly Regex SlugInvalid = new("[^a-z0-9]+", RegexOptions.Compiled);

    public static bool IsExternal(string url)
    {
        var colon = url.IndexOf(':');
        if (colon < 2) return false;
        var first = url[0];
        if (!((first >= 'a' && first <= 'z') || (first >= 'A' && first <= 'Z'))) return false;
        for (var i = 1; i < colon; i++)
        {
            var c = url[i];
            if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '+' or '.' or '-'))
                return false;
        }
        return true;
    }

    public static string Slug(string text)
    {
        var flat = new string(text.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .ToArray()).ToLowerInvariant();
        var slug = SlugInvalid.Replace(flat, "-").Trim('-');
        return slug.Length == 0 ? "topic" : slug.Length > 60 ? slug[..60].TrimEnd('-') : slug;
    }
}

public static class Yaml
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder().IgnoreUnmatchedProperties().Build();
    private static readonly ISerializer Serializer = new SerializerBuilder()
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull | DefaultValuesHandling.OmitEmptyCollections)
        .WithQuotingNecessaryStrings()
        .WithIndentedSequences()
        .Build();

    public static T Read<T>(string text) where T : new() =>
        string.IsNullOrWhiteSpace(text) ? new T() : Deserializer.Deserialize<T>(text) ?? new T();

    public static string Write(object value) => Serializer.Serialize(value).Replace("\r\n", "\n");

    /// <summary>
    /// The YAML text with one top-level key replaced (or added, or removed with null); the other lines stay as written.
    /// </summary>
    public static string WithKey(string text, string key, object? value)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1] == "") lines.RemoveAt(lines.Count - 1);
        var i = lines.FindIndex(l => l.StartsWith(key + ":", StringComparison.Ordinal));
        if (i >= 0)
        {
            var end = i + 1;
            while (end < lines.Count && (lines[end].StartsWith(' ') || lines[end].StartsWith('-') || lines[end].Length == 0 && end + 1 < lines.Count && lines[end + 1].StartsWith(' '))) end++;
            lines.RemoveRange(i, end - i);
        }
        else i = lines.Count;
        if (value != null)
            lines.InsertRange(i, Write(new Dictionary<string, object> { [key] = value }).TrimEnd('\n').Split('\n'));
        return lines.Count == 0 ? "" : string.Join('\n', lines) + "\n";
    }

    /// <summary>A YAML string in double quotes.</summary>
    public static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}

public sealed class HistoryData
{
    [YamlMember(Alias = "version")] public string Version { get; set; } = "";
    [YamlMember(Alias = "date")] public string Date { get; set; } = "";
    /// <summary>A short title of the changes (the status sheet's line).</summary>
    [YamlMember(Alias = "changes")] public string Changes { get; set; } = "";
    /// <summary>What changed, in detail (optional).</summary>
    [YamlMember(Alias = "description", DefaultValuesHandling = DefaultValuesHandling.OmitDefaults)] public string Description { get; set; } = "";
}

public sealed class DocumentData
{
    [YamlMember(Alias = "project")] public string Project { get; set; } = "";
    [YamlMember(Alias = "file_number")] public string Dossier { get; set; } = "";
    [YamlMember(Alias = "classification")] public string Classification { get; set; } = "";
    [YamlMember(Alias = "prepared_by")] public string PreparedBy { get; set; } = "";
    [YamlMember(Alias = "approved_by")] public string ApprovedBy { get; set; } = "";
    [YamlMember(Alias = "authorized_by")] public string AuthorizedBy { get; set; } = "";
    [YamlMember(Alias = "title")] public string Title { get; set; } = "";
    [YamlMember(Alias = "subtitle")] public string Subtitle { get; set; } = "";
    [YamlMember(Alias = "short_name")] public string ShortName { get; set; } = "";
    [YamlMember(Alias = "code")] public string Code { get; set; } = "";
    [YamlMember(Alias = "version")] public string Version { get; set; } = "1.0";
    [YamlMember(Alias = "app_version")] public string AppVersion { get; set; } = "";
    [YamlMember(Alias = "date")] public string Date { get; set; } = "";
    [YamlMember(Alias = "internal_code")] public string InternalCode { get; set; } = "";
    [YamlMember(Alias = "history")] public List<HistoryData> History { get; set; } = [];
}

/// <summary>Contents of manual.yml.</summary>
public sealed class ManualConfig
{
    public const int CurrentFormat = 1;

    [YamlMember(Alias = "format")] public int Format { get; set; } = CurrentFormat;
    /// <summary>Language of the manual ("es" or "en"): the words its help and PDF add (see <see cref="ManualWords"/>).</summary>
    [YamlMember(Alias = "language")] public string Language { get; set; } = "es";
    /// <summary>
    /// Languages the spell checker accepts (for example "es" and "en" in the manual of an application whose interface
    /// is in English): a word is a mistake only if none of them knows it. Empty: the manual's language.
    /// </summary>
    [YamlMember(Alias = "languages")] public List<string> Languages { get; set; } = [];
    [YamlMember(Alias = "help_title")] public string HelpTitle { get; set; } = "";
    [YamlMember(Alias = "document")] public DocumentData Document { get; set; } = new();
    [YamlMember(Alias = "variables")] public Dictionary<string, string> Variables { get; set; } = [];
    /// <summary>Active conditions: the "if" blocks that name them are included.</summary>
    [YamlMember(Alias = "conditions")] public List<string> Conditions { get; set; } = [];

    /// <summary>An alphabetical index of the topics' keywords at the end of the PDF.</summary>
    [YamlMember(Alias = "keyword_index")]
    public bool KeywordIndex { get; set; }
}

/// <summary>Contents of project.yml.</summary>
public sealed class ProjectConfig
{
    [YamlMember(Alias = "name")] public string Name { get; set; } = "";
    /// <summary>The variables the manuals share: their type and the value they have unless a manual sets its own.</summary>
    [YamlMember(Alias = "variables")] public Dictionary<string, VariableDefinition> Variables { get; set; } = [];
    [YamlMember(Alias = "conditions")] public List<string> Conditions { get; set; } = [];
}

public sealed class Project
{
    public required string Root { get; init; }
    public ProjectConfig Config { get; init; } = new();
    public string ManualsFolder => Path.Combine(Root, "manuals");
    public string SharedFolder => Path.Combine(Root, "shared");
    public string TemplateFolder => Path.Combine(Root, "template");
    public string OutputFolder => Path.Combine(Root, "output");

    public static Project Open(string root)
    {
        root = Path.GetFullPath(root);
        var file = Path.Combine(root, "project.yml");
        if (!File.Exists(file)) throw new FileNotFoundException(L.F("Project_NoProjectYml", root));
        return new Project { Root = root, Config = Yaml.Read<ProjectConfig>(File.ReadAllText(file)) };
    }

    /// <summary>The folder with project.yml: the given one or one above it.</summary>
    public static string? Search(string from)
    {
        for (var d = new DirectoryInfo(from); d != null; d = d.Parent)
        {
            if (File.Exists(Path.Combine(d.FullName, "project.yml"))) return d.FullName;
        }
        return null;
    }

    /// <summary>Writes the project's variables and conditions to project.yml; the rest of the file stays as it is.</summary>
    public void SaveVariables()
    {
        var file = Path.Combine(Root, "project.yml");
        var text = File.Exists(file) ? Text.Read(file) : "";
        text = Yaml.WithKey(text, "variables", Config.Variables.Count == 0 ? null : Config.Variables);
        text = Yaml.WithKey(text, "conditions", Config.Conditions.Count == 0 ? null : Config.Conditions);
        Text.Write(file, text);
    }

    public IReadOnlyList<string> ManualNames() => Directory.Exists(ManualsFolder)
        ? Directory.GetDirectories(ManualsFolder).Where(d => File.Exists(Path.Combine(d, "manual.yml")))
            .Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal).ToList()
        : [];

    public Manual Load(string name, IReadOnlyDictionary<string, string>? unsaved = null) => Manual.Load(this, name, unsaved);
}

/// <summary>A text file: keeps the line endings it was read with.</summary>
public static class Text
{
    public static string Read(string file)
    {
        var text = File.ReadAllText(file);
        return text.Contains('\r') ? text.Replace("\r\n", "\n") : text;
    }

    public static void Write(string file, string text)
    {
        text = text.Replace("\r\n", "\n");
        if (File.Exists(file))
        {
            var before = File.ReadAllText(file);
            if (before.Contains("\r\n")) text = text.Replace("\n", "\r\n");
            if (before == text) return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, file, overwrite: true);
    }
}

/// <summary>A topic file: YAML header (as is) and Markdown body.</summary>
public sealed record SourceText(string Header, string Separator, string Body)
{
    private static readonly Regex Format = new(@"\A---\n(.*?\n)?---\n(\n*)", RegexOptions.Singleline | RegexOptions.Compiled);
    private (string Header, TopicData Data)? _cachedData;

    public static SourceText Analyze(string text)
    {
        if (!text.StartsWith("---\n", StringComparison.Ordinal)) return new("", "", text);
        var m = Format.Match(text);
        return m.Success ? new(m.Groups[1].Value, m.Groups[2].Value, text[m.Length..]) : new("", "", text);
    }

    public override string ToString() => Header.Length == 0 ? Separator + Body : $"---\n{Header}---\n{Separator}{Body}";

    public TopicData Data
    {
        get
        {
            if (_cachedData is { } cached && ReferenceEquals(cached.Header, Header)) return cached.Data;
            TopicData data;
            try { data = Yaml.Read<TopicData>(Header); }
            catch (YamlDotNet.Core.YamlException) { data = new TopicData(); }
            _cachedData = (Header, data);
            return data;
        }
    }

    /// <summary>Changes one key of the header without touching the others; a null value removes it.</summary>
    public SourceText WithKey(string key, object? value)
    {
        var header = Yaml.WithKey(Header, key, value);
        return this with { Header = header, Separator = Header.Length == 0 && Separator.Length == 0 ? "\n" : Separator };
    }
}

public sealed class TopicData
{
    [YamlMember(Alias = "id")] public string? Id { get; set; }
    [YamlMember(Alias = "status")] public string? Status { get; set; }
    [YamlMember(Alias = "owner")] public string? Owner { get; set; }
    [YamlMember(Alias = "keywords")] public List<string> Keywords { get; set; } = [];
    [YamlMember(Alias = "hidden")] public bool Hidden { get; set; }

    /// <summary>The topic (and its subtopics) is published only if any of these conditions is active.</summary>
    [YamlMember(Alias = "conditions")]
    public List<string> Conditions { get; set; } = [];

    /// <summary>A folder of shared/ whose topics take this topic's place (a shared chapter).</summary>
    [YamlMember(Alias = "include")]
    public string? Include { get; set; }
}

public static class Statuses
{
    public const string Draft = "draft";
    public const string Review = "review";
    public const string Approved = "approved";
}

public sealed class Topic
{
    /// <summary>Path of the file relative to docs/.</summary>
    public required string RelativePath { get; init; }
    /// <summary>Level in the table of contents (1 = chapter).</summary>
    public required int Depth { get; init; }
    public required SourceText SourceText { get; init; }
    public Topic? Parent { get; init; }
    public List<Topic> Children { get; } = [];
    public TopicData Data { get; init; } = new();

    public bool IsStart => RelativePath == "index.md";
    public bool IsFolder => RelativePath.EndsWith("/index.md", StringComparison.Ordinal);
    /// <summary>For a topic of a shared chapter: the topic of the manual that includes it (its path from docs/).</summary>
    public string? IncludedBy { get; init; }

    /// <summary>Its conditions (or those of a topic above it) are not active in the manual: it is not published.</summary>
    public bool Excluded { get; set; }

    /// <summary>The file is in shared/ (a topic of a shared chapter).</summary>
    public bool IsShared => Paths.IsShared(RelativePath);

    private static readonly Regex HeadingPattern = new(@"^#{1,6}[ \t]+(.+?)[ \t]*#*$", RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex TitleMarkup = new(@"[*_`\\]", RegexOptions.Compiled);

    private string? _headingTitle;
    private bool _headingComputed;
    private string? _htmlPage;

    /// <summary>Title taken from the shared content when the topic has no heading of its own.</summary>
    public string? IncludedTitle { get; set; }
    public string Title
    {
        get
        {
            if (!_headingComputed)
            {
                _headingTitle = HeadingPattern.Match(SourceText.Body) is { Success: true } m
                    ? TitleMarkup.Replace(Anchors.WithoutId(m.Groups[1].Value), "")
                    : null;
                _headingComputed = true;
            }
            return _headingTitle ?? IncludedTitle ?? (IsStart ? L.T("Topic_Start") : Path.GetFileNameWithoutExtension(IsFolder ? Paths.Folder(RelativePath) : RelativePath));
        }
    }

    /// <summary>The topic's page in the help, from the help's folder.</summary>
    public string HtmlPage => _htmlPage ??= Paths.Output(RelativePath)[..^3] + ".html";
}

public sealed record Figure(int Number, string Page, string Anchor, string Caption, string Image);
