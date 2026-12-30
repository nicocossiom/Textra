using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Textra.Engine;

/// <summary>What an import or an export did: how much it wrote and what it could not carry over.</summary>
public sealed class HelpAndManualReport
{
    /// <summary>The manual imported (its folder name) or the .hmxz exported.</summary>
    public string Output { get; set; } = "";
    public int Topics { get; set; }
    public int Images { get; set; }
    /// <summary>The conditions (Help &amp; Manual builds) the project uses.</summary>
    public List<string> Conditions { get; } = [];
    public List<string> Warnings { get; } = [];

    private readonly Dictionary<string, int> _repeats = [];

    /// <summary>A warning, once; after a few of the same kind, only counted.</summary>
    internal void Warn(string kind, string message)
    {
        var n = _repeats[kind] = _repeats.GetValueOrDefault(kind) + 1;
        if (n <= 5 && !Warnings.Contains(message)) Warnings.Add(message);
    }

    /// <summary>How many warnings of each kind were left out of <see cref="Warnings"/>.</summary>
    public IEnumerable<(string Kind, int Count)> Omitted =>
        _repeats.Where(r => r.Value > 5).Select(r => (r.Key, r.Value - 5));
}

/// <summary>
/// Help &amp; Manual projects (.hmxz, a zip, or .hmxp with its folders): an import makes a manual of them and an export
/// makes one of a manual. Both follow the format's schema (helpproject.xsd), not any project in particular: the topics
/// (Topics/*.xml), the table of contents (Maps/table_of_contents.xml), the variables, the builds (conditions) and the
/// images, found through the project's search path.
/// </summary>
public static partial class HelpAndManual
{
    /// <summary>The width of the text in pixels: an image's width in the help is given as a part of it.</summary>
    private const double TextWidth = 640;

    private sealed class Files
    {
        public required string Folder { get; init; }
        public Dictionary<string, byte[]> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);

        public static Files Open(string path)
        {
            path = Path.GetFullPath(path);
            var files = new Files { Folder = Path.GetDirectoryName(path)! };
            if (path.EndsWith(".hmxz", StringComparison.OrdinalIgnoreCase))
            {
                using var zip = ZipFile.OpenRead(path);
                foreach (var e in zip.Entries.Where(e => e.Length > 0 || e.Name.Length > 0))
                {
                    using var s = e.Open();
                    using var m = new MemoryStream();
                    s.CopyTo(m);
                    files.Entries[Paths.Normalize(e.FullName)] = m.ToArray();
                }
            }
            else
            {
                if (!File.Exists(path)) throw new FileNotFoundException(L.F("HM_NoProject", path));
                foreach (var f in Directory.EnumerateFiles(files.Folder, "*", SearchOption.AllDirectories))
                {
                    var rel = Paths.Normalize(Path.GetRelativePath(files.Folder, f));
                    if (rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".hmxp", StringComparison.OrdinalIgnoreCase)
                        || rel.StartsWith("Baggage/", StringComparison.OrdinalIgnoreCase))
                        files.Entries[rel] = File.ReadAllBytes(f);
                }
                // the project file named, not another .hmxp of the folder
                foreach (var other in files.Entries.Keys.Where(k => k.EndsWith(".hmxp", StringComparison.OrdinalIgnoreCase)
                    && !k.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)).ToList())
                    files.Entries.Remove(other);
            }
            return files;
        }

        public XDocument? Xml(string path) => Entries.TryGetValue(path, out var bytes)
            ? XDocument.Load(new MemoryStream(bytes), LoadOptions.PreserveWhitespace)
            : null;
    }

    private static string ConfigValue(XElement? group, string name) =>
        group?.Elements("config-value").FirstOrDefault(v => (string?)v.Attribute("name") == name)?.Value.Trim() ?? "";

    private static XElement? ConfigGroup(XElement? parent, string name) =>
        parent?.Elements("config-group").FirstOrDefault(g => (string?)g.Attribute("name") == name);

    /// <summary>"es", "en" from the project's language: a code ("es", "en-GB") or a Windows LCID (3082, 1033).</summary>
    private static string Language(string lcid)
    {
        if (int.TryParse(lcid, out var id)) return (id & 0x3FF) == 9 ? "en" : "es";
        return lcid.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en" : "es";
    }

    /// <summary>A topic of the table of contents (or one that is not in it).</summary>
    private sealed class Entry
    {
        public string Caption { get; init; } = "";
        public string? Href { get; init; }
        public string? Anchor { get; init; }
        public List<string> Builds { get; init; } = [];
        public List<Entry> Children { get; } = [];
        public bool Hidden { get; init; }
        /// <summary>Path from docs/.</summary>
        public string Path { get; set; } = "";
        public string Id { get; set; } = "";
    }

    private static List<string> Builds(string? build) =>
        build is null || build.Trim().Equals("ALL", StringComparison.OrdinalIgnoreCase) ? [] : Conditions.Names(build);

    /// <summary>
    /// Imports a Help &amp; Manual project into a new manual of the project at <paramref name="projectRoot"/>; the project
    /// is created if the folder has no project.yml. Images are looked for in the project's search path, under its folder
    /// and, last, under <paramref name="imageFolders"/> (for projects whose search path names folders of another computer).
    /// </summary>
    public static HelpAndManualReport Import(string source, string projectRoot, string? manualName = null,
        IEnumerable<string>? imageFolders = null)
    {
        var report = new HelpAndManualReport();
        var files = Files.Open(source);
        var projectFile = files.Entries.Keys.FirstOrDefault(k => !k.Contains('/') && k.EndsWith(".hmxp", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException(L.F("HM_NoProject", source));
        var hm = files.Xml(projectFile)!.Root!;
        var config = hm.Element("config");
        var projectGroup = ConfigGroup(config, "project");
        var title = ConfigValue(projectGroup, "title");
        // a project whose title was never set keeps the placeholder Help & Manual gives it
        if (title.Length == 0 || title.Equals("Enter the help project title here", StringComparison.OrdinalIgnoreCase))
            title = Path.GetFileNameWithoutExtension(source);
        var language = Language(ConfigValue(projectGroup, "lcid"));

        // the project and the manual's folder
        projectRoot = Path.GetFullPath(projectRoot);
        Project project;
        if (File.Exists(Path.Combine(projectRoot, "project.yml"))) project = Project.Open(projectRoot);
        else
        {
            project = ProjectTemplate.Create(projectRoot, title, title);
            // the sample manual is not wanted: only the project's files
            if (Directory.Exists(project.ManualsFolder)) Directory.Delete(project.ManualsFolder, true);
        }
        var name = ProjectTemplate.Folder(manualName is { Length: > 0 } ? manualName : title);
        var folder = Path.Combine(project.ManualsFolder, name);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException(L.F("HM_ManualExists", name));
        var docs = Path.Combine(folder, "docs");
        Directory.CreateDirectory(docs);
        report.Output = name;

        // topics by their id (the file's name)
        var topicFiles = files.Entries.Keys
            .Where(k => k.StartsWith("topics/", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .GroupBy(k => System.IO.Path.GetFileNameWithoutExtension(k), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        // builds a topic file has in the project's list of files
        var fileBuilds = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in hm.Element("project-files")?.Descendants("file-mod") ?? [])
            if ((string?)mod.Attribute("href") is { } href && Builds((string?)mod.Attribute("build")) is { Count: > 0 } b)
                fileBuilds[System.IO.Path.GetFileNameWithoutExtension(href)] = b;

        // the table of contents
        var mapFile = files.Entries.Keys.FirstOrDefault(k => k.Equals("Maps/table_of_contents.xml", StringComparison.OrdinalIgnoreCase))
            ?? files.Entries.Keys.FirstOrDefault(k => k.StartsWith("maps/", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
        var roots = new List<Entry>();
        void ReadMap(XElement parent, List<Entry> into)
        {
            foreach (var r in parent.Elements("topicref"))
            {
                var type = (string?)r.Attribute("type") ?? "topic";
                var href = (string?)r.Attribute("href");
                if (type != "topic")
                {
                    report.Warn("map-" + type, L.F("HM_UnsupportedEntry", type, r.Element("caption")?.Value.Trim() ?? href ?? ""));
                    continue;
                }
                var e = new Entry
                {
                    Caption = r.Element("caption")?.Value.Trim() ?? href ?? "",
                    Href = string.IsNullOrWhiteSpace(href) ? null : href.Trim(),
                    Anchor = (string?)r.Attribute("anchor"),
                    Builds = Builds((string?)r.Attribute("build")),
                };
                into.Add(e);
                ReadMap(r, e.Children);
            }
        }
        if (mapFile != null && files.Xml(mapFile)?.Root is { } map) ReadMap(map, roots);

        // the topics that are not in the table of contents go after it, hidden
        var inMap = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Mark(IEnumerable<Entry> es) { foreach (var e in es) { if (e.Href != null) inMap.Add(e.Href); Mark(e.Children); } }
        Mark(roots);
        foreach (var id in topicFiles.Keys.Where(k => !inMap.Contains(k)).Order(StringComparer.OrdinalIgnoreCase))
            roots.Add(new Entry { Caption = TopicTitle(files.Xml(topicFiles[id])) ?? id, Href = id, Hidden = true });

        // paths: NN-slug.md, or NN-slug/index.md for a topic with subtopics
        var pathOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Place(List<Entry> es, string at)
        {
            var width = es.Count >= 100 ? 3 : 2;
            for (var i = 0; i < es.Count; i++)
            {
                var e = es[i];
                var slug = Paths.Slug(e.Caption);
                if (slug.Length > 40) slug = slug[..40].TrimEnd('-');
                var n = (i + 1).ToString().PadLeft(width, '0') + "-" + slug;
                var here = at.Length == 0 ? n : at + "/" + n;
                e.Path = e.Children.Count > 0 ? here + "/index.md" : here + ".md";
                var id = e.Href ?? slug;
                var unique = id;
                for (var k = 2; !ids.Add(unique); k++) unique = $"{id}-{k}";
                if (e.Href != null && unique != id)
                    report.Warn("duplicate", L.F("HM_TopicTwice", id));
                e.Id = unique;
                if (e.Href != null) pathOf.TryAdd(e.Href, e.Path);
                Place(e.Children, here);
            }
        }
        Place(roots, "");

        var writer = new TopicWriter(files, config, report, pathOf, topicFiles, docs, title, [.. imageFolders ?? []]);
        void Write(Entry e, List<string> inherited)
        {
            XDocument? xml = null;
            if (e.Href != null)
            {
                if (topicFiles.TryGetValue(e.Href, out var file)) xml = files.Xml(file);
                else report.Warn("missing-topic", L.F("HM_MissingTopic", e.Href));
            }
            var topic = xml?.Root;
            var data = new Dictionary<string, object>();
            if (e.Id.Length > 0) data["id"] = e.Id;
            if (Status((string?)topic?.Attribute("status")) is { } status) data["status"] = status;
            var keywords = topic?.Element("keywords")?.Descendants("keyword")
                .Select(k => string.Concat(k.Nodes().OfType<XText>().Select(t => t.Value)).Trim())
                .Where(k => k.Length > 0).Distinct().ToList() ?? [];
            if (keywords.Count > 0) data["keywords"] = keywords;
            var builds = e.Builds.Concat(e.Href != null ? fileBuilds.GetValueOrDefault(e.Href) ?? [] : [])
                .Distinct(StringComparer.OrdinalIgnoreCase).Except(inherited, StringComparer.OrdinalIgnoreCase).ToList();
            if (builds.Count > 0) data["conditions"] = builds;
            if (e.Hidden) data["hidden"] = true;
            var body = topic != null ? writer.Topic(topic, e.Path, e.Caption) : $"# {TopicWriter.Escape(e.Caption)}\n";
            Text.Write(Path.Combine(docs, e.Path.Replace('/', Path.DirectorySeparatorChar)).Also(p => Directory.CreateDirectory(Path.GetDirectoryName(p)!)),
                $"---\n{Yaml.Write(data)}---\n\n{body}");
            report.Topics++;
            foreach (var c in e.Children) Write(c, [.. inherited, .. builds]);
        }
        foreach (var e in roots) Write(e, []);

        // the cover: the title and the chapters
        var cover = new StringBuilder($"# {TopicWriter.Escape(title)}\n\n");
        foreach (var e in roots.Where(r => !r.Hidden))
            cover.Append($"- [{TopicWriter.Escape(e.Caption)}]({e.Path})\n");
        Text.Write(Path.Combine(docs, "index.md"), $"---\nhide:\n  - toc\n---\n\n{cover}");

        // manual.yml: the language, the title and the variables
        var words = ManualWords.For(language);
        var today = words.FormatDate(DateTime.Today);
        var manual = new ManualConfig
        {
            Language = language,
            HelpTitle = title,
            Document = new DocumentData
            {
                Project = title,
                Title = title,
                ShortName = title,
                Date = today,
                History = [new HistoryData { Version = "1.0", Date = today, Changes = language == "en" ? "Imported from Help & Manual." : "Importado de Help & Manual." }],
            },
        };
        foreach (var (k, v) in writer.Variables) manual.Variables[k] = v;
        Text.Write(Path.Combine(folder, "manual.yml"), Yaml.Write(manual));

        report.Images = writer.ImagesCopied;
        var known = ConfigGroup(projectGroup, "custombuilds")?.Elements("config-value").Select(v => (string?)v.Attribute("name") ?? "")
            .Where(n => n.Length > 0) ?? [];
        report.Conditions.AddRange(known.Concat(writer.ConditionsUsed).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
        return report;
    }

    private static T Also<T>(this T value, Action<T> action) { action(value); return value; }

    private static string? TopicTitle(XDocument? topic) =>
        topic?.Root?.Element("title")?.Value.Trim() is { Length: > 0 } t ? t : null;

    /// <summary>Our status for a Help &amp; Manual one (its own names, or those of the project).</summary>
    private static string? Status(string? status)
    {
        var s = status?.Trim().ToLowerInvariant() ?? "";
        if (s.Length == 0) return null;
        if (s is "complete" or "completed" or "ok" or "approved" or "aprobado" or "terminado" or "completo") return Statuses.Approved;
        if (s.Contains("review") || s.Contains("revis")) return Statuses.Review;
        return Statuses.Draft;
    }
}
