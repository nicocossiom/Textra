using System.Text.RegularExpressions;

namespace Textra.Engine;

/// <summary>
/// Changes to the topic tree. The order is in the names of folders and files (NN-slug), so moving a topic renames files
/// and rewrites the relative links it affects.
/// </summary>
public static class Editing
{
    private sealed class Node
    {
        public string? Old;
        public string Slug = "";
        public bool Folder;
        public string? New; // contents of a new topic
        public Node? Parent;
        public List<Node> Children = [];
        public string RelativePath = "";
    }

    private static readonly Regex Link = new(@"(\]\()([^)\s]+)", RegexOptions.Compiled);

    private static string SlugOf(Topic t) => Regex.Replace(
        Path.GetFileNameWithoutExtension(t.IsFolder ? Paths.Folder(t.RelativePath) : t.RelativePath), @"^\d+-", "");

    private static (Node Root, Dictionary<string, Node> ByPath) Tree(Manual m)
    {
        var root = new Node { Folder = true };
        var map = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        void Add(Topic t, Node parent)
        {
            // a shared chapter is, in the manual, the one file that includes it: its topics all stand for that file
            if (t.IncludedBy is { } stub)
            {
                if (!map.TryGetValue(stub, out var file))
                {
                    file = new Node
                    {
                        Old = stub,
                        Slug = Regex.Replace(Path.GetFileNameWithoutExtension(stub), @"^\d+-", ""),
                        Parent = parent,
                    };
                    parent.Children.Add(file);
                    map[stub] = file;
                }
                foreach (var x in t.Children.Prepend(t).SelectMany(Branch))
                    map[x.RelativePath] = file;
                return;
            }
            var n = new Node { Old = t.RelativePath, Slug = SlugOf(t), Folder = t.IsFolder, Parent = parent };
            parent.Children.Add(n);
            map[t.RelativePath] = n;
            foreach (var h in t.Children) Add(h, n);
        }
        static IEnumerable<Topic> Branch(Topic t) => t.Children.SelectMany(Branch).Prepend(t);
        foreach (var t in m.Roots.Where(t => !t.IsStart)) Add(t, root);
        return (root, map);
    }

    /// <summary>Writes the tree and returns the map from old paths to new ones.</summary>
    private static Dictionary<string, string> Apply(Manual m, Node root)
    {
        using var undo = new LocalHistory(m.Project.Root).Begin();
        var result = Apply(m, root, undo);
        undo.Commit();
        return result;
    }

    private static Dictionary<string, string> Apply(Manual m, Node root, LocalHistory.Transaction undo)
    {
        var nodes = new List<Node>();
        void AssignNames(Node parent, string folder)
        {
            var digits = Math.Max(2, parent.Children.Count.ToString().Length);
            for (var i = 0; i < parent.Children.Count; i++)
            {
                var n = parent.Children[i];
                var name = (i + 1).ToString().PadLeft(digits, '0') + "-" + n.Slug;
                var isFolder = n.Folder || n.Children.Count > 0;
                n.RelativePath = folder + name + (isFolder ? "/index.md" : ".md");
                nodes.Add(n);
                AssignNames(n, folder + name + "/");
            }
        }
        AssignNames(root, "");

        var map = nodes.Where(n => n.Old != null).ToDictionary(n => n.Old!, n => n.RelativePath, StringComparer.OrdinalIgnoreCase);
        var changes = map.Where(p => p.Key != p.Value).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);

        var contents = nodes.ToDictionary(n => n, n => n.New ?? File.ReadAllText(m.FilePath(n.Old!)));
        var kept = new HashSet<string>(nodes.Where(n => n.Old != null).Select(n => n.Old!), StringComparer.OrdinalIgnoreCase);
        // the files of a shared chapter are never deleted from a manual: only the file that includes it
        var deleted = m.Topics.Where(t => !t.IsStart && !t.IsShared && !kept.Contains(t.RelativePath)).Select(t => t.RelativePath)
            .Concat(
                m.Topics.Select(t => t.IncludedBy)
                    .OfType<string>()
                    .Distinct()
                    .Where(s => !kept.Contains(s))).ToList();

        string Rewrite(string text, string before, string after) => Link.Replace(text, e =>
        {
            var url = e.Groups[2].Value;
            if (Paths.IsExternal(url) || url.StartsWith('#')) return e.Value;
            var parts = url.Split('#', 2);
            var target = Paths.Resolve(before, Uri.UnescapeDataString(parts[0]));
            var newTarget = changes.GetValueOrDefault(target, target);
            if (newTarget == target && before == after) return e.Value;
            var relative = m.Link(after, newTarget).Replace(" ", "%20");
            return e.Groups[1].Value + relative + (parts.Length > 1 ? "#" + parts[1] : "");
        });

        var moved = nodes.Where(n => n.Old != n.RelativePath).ToList();
        var start = m.FilePath("index.md");
        var newTexts = nodes.ToDictionary(n => n, n => n.Old == null ? contents[n] : Rewrite(contents[n], n.Old, n.RelativePath));

        foreach (var path in moved.Where(n => n.Old != null).Select(n => n.Old!).Concat(deleted))
            undo.Delete(m.FilePath(path));
        foreach (var n in nodes)
        {
            var file = m.FilePath(n.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (n.Old != n.RelativePath || newTexts[n] != contents[n]) undo.Write(file, newTexts[n]);
        }
        if (File.Exists(start))
        {
            var text = File.ReadAllText(start);
            var rewritten = Rewrite(text, "index.md", "index.md");
            if (rewritten != text) undo.Write(start, rewritten);
        }
        foreach (var folder in Directory.GetDirectories(m.Docs, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            if (Regex.IsMatch(Path.GetFileName(folder), @"^\d+-") && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder);
        if (Directory.Exists(m.Project.SharedFolder))
            foreach (var f in Directory.EnumerateFiles(m.Project.SharedFolder, "*.md"))
            {
                var text = File.ReadAllText(f);
                var rewritten = Link.Replace(text, e =>
                {
                    var parts = e.Groups[2].Value.Split('#', 2);
                    var flat = Uri.UnescapeDataString(parts[0]);
                    foreach (var (before, after) in changes)
                    {
                        if (!flat.EndsWith(before, StringComparison.OrdinalIgnoreCase)) continue;
                        var i = flat.Length - before.Length;
                        if (i > 0 && flat[i - 1] != '/') continue;
                        return e.Groups[1].Value + (flat[..i] + after).Replace(" ", "%20") + (parts.Length > 1 ? "#" + parts[1] : "");
                    }
                    return e.Value;
                });
                if (rewritten != text) undo.Write(f, rewritten);
            }
        map["index.md"] = "index.md";
        return map;
    }

    private static string FreeId(Manual m, string title)
    {
        var ids = m.Topics.Select(t => t.Data.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var base_ = Paths.Slug(title);
        var id = base_;
        for (var n = 2; ids.Contains(id); n++) id = $"{base_}-{n}";
        return id;
    }

    /// <summary>
    /// A topic of a shared chapter is changed in shared/, not in the manual; in the manual only the chapter as a whole
    /// (its first level) moves or goes.
    /// </summary>
    private static void NotInsideSharedChapter(Manual m, string? path, bool wholeChapter = false)
    {
        if (path == null || m.Topic(path) is not { IncludedBy: not null } t)
            return;
        if (wholeChapter && t.Parent?.IncludedBy == null)
            return;
        throw new InvalidOperationException(L.T("Editing_InsideSharedChapter"));
    }

    /// <summary>Creates a topic at the end of the given parent (or as a chapter) and returns its path.</summary>
    public static string NewTopic(Manual m, string? parent, string title)
    {
        NotInsideSharedChapter(m, parent);
        var (root, map) = Tree(m);
        var target = parent != null && map.TryGetValue(parent, out var p) ? p : root;
        var text = new SourceText("", "\n", $"# {title.Trim()}\n").WithKey("id", FreeId(m, title)).WithKey("status", Statuses.Draft).ToString();
        var node = new Node { Slug = Paths.Slug(title), New = text, Parent = target };
        target.Children.Add(node);
        Apply(m, root);
        return node.RelativePath;
    }

    /// <summary>A place that uses something shared: a manual and its topic.</summary>
    public sealed record SharedUse(string Manual, string Topic, string Title);

    /// <summary>
    /// Where the shared content of the project is used: each snippet of shared/ (by file name) with the topics that insert
    /// it (<c>--8<-- "file"</c>), and each shared chapter with the topics that include it (<c>include: name</c>).
    /// </summary>
    public static (Dictionary<string, List<SharedUse>> Snippets, Dictionary<string, List<SharedUse>> Chapters) SharedUses(Project p)
    {
        var snippets = new Dictionary<string, List<SharedUse>>(StringComparer.OrdinalIgnoreCase);
        var chapters = new Dictionary<string, List<SharedUse>>(StringComparer.OrdinalIgnoreCase);
        var insert = new Regex(@"^--8<--\s+""([^""]+)""\s*$", RegexOptions.Multiline);
        var heading = new Regex(@"^#{1,6}[ \t]+(.+?)[ \t]*#*$", RegexOptions.Multiline);
        foreach (var manual in p.ManualNames())
        {
            var docs = Path.Combine(p.ManualsFolder, manual, "docs");
            if (!Directory.Exists(docs)) continue;
            foreach (var f in Directory.EnumerateFiles(docs, "*.md", SearchOption.AllDirectories))
            {
                SourceText source;
                try { source = SourceText.Analyze(Text.Read(f)); }
                catch (IOException) { continue; }
                var path = Path.GetRelativePath(docs, f).Replace('\\', '/');
                var title = heading.Match(source.Body) is { Success: true } h ? h.Groups[1].Value : Path.GetFileNameWithoutExtension(f);
                foreach (Match m in insert.Matches(source.Body))
                    Add(snippets, m.Groups[1].Value.Trim(), new(manual, path, title));
                if (source.Data.Include is { Length: > 0 } include)
                    Add(chapters, Paths.Normalize(include.Trim()), new(manual, path, title));
            }
        }
        return (snippets, chapters);

        static void Add(Dictionary<string, List<SharedUse>> d, string key, SharedUse use)
        {
            if (!d.TryGetValue(key, out var list)) d[key] = list = [];
            list.Add(use);
        }
    }

    /// <summary>The shared chapters of the project: the folders of shared/ with an index.md, with their title.</summary>
    public static List<(string Name, string Title)> SharedChapters(Project p) =>
        !Directory.Exists(p.SharedFolder)
            ? []
            : Directory
                .EnumerateDirectories(p.SharedFolder)
                .Where(d => File.Exists(Path.Combine(d, "index.md")))
                .Select(d =>
                    (
                        Path.GetFileName(d),
                        Regex.Match(
                            SourceText.Analyze(Text.Read(Path.Combine(d, "index.md"))).Body,
                            @"^#{1,6}[ \t]+(.+?)[ \t]*#*$",
                            RegexOptions.Multiline
                        )
                            is { Success: true } h
                            ? h.Groups[1].Value
                            : Path.GetFileName(d)
                    )
                )
                .OrderBy(c => c.Item2, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

    /// <summary>A topic that includes the shared chapter shared/&lt;name&gt;/ at this place of the manual.</summary>
    public static string IncludeChapter(Manual m, string? parent, string name)
    {
        NotInsideSharedChapter(m, parent);
        var (root, map) = Tree(m);
        var target = parent != null && map.TryGetValue(parent, out var p) ? p : root;
        var node = new Node
        {
            Slug = Paths.Slug(name),
            New = $"---\ninclude: {name}\n---\n",
            Parent = target,
        };
        target.Children.Add(node);
        Apply(m, root);
        return node.RelativePath;
    }

    /// <summary>Changes the title (first heading) and the name of the file.</summary>
    public static Dictionary<string, string> Rename(Manual m, string path, string title)
    {
        NotInsideSharedChapter(m, path);
        title = title.Trim();
        var file = m.FilePath(path);
        var text = Text.Read(file);
        var heading = new Regex(@"^(#{1,6}[ \t]+).+$", RegexOptions.Multiline);
        var source = SourceText.Analyze(text);
        var body = heading.IsMatch(source.Body)
            ? heading.Replace(source.Body, e => e.Groups[1].Value + title, 1)
            : $"# {title}\n\n{source.Body}";
        using var undo = new LocalHistory(m.Project.Root).Begin();
        undo.Write(file, (source with { Body = body }).ToString());
        if (path == "index.md") { undo.Commit(); return new() { [path] = path }; }
        var (root, map) = Tree(m);
        map[path].Slug = Paths.Slug(title);
        var result = Apply(m, root, undo);
        undo.Commit();
        return result;
    }

    /// <summary>Moves a topic under another parent (null: chapter), at the given position among its siblings.</summary>
    public static Dictionary<string, string> Move(Manual m, string path, string? newParent, int position)
    {
        NotInsideSharedChapter(m, path, wholeChapter: true);
        NotInsideSharedChapter(m, newParent);
        var (root, map) = Tree(m);
        var node = map[path];
        var target = newParent != null ? map[newParent] : root;
        for (var d = target; d != null; d = d.Parent)
            if (d == node) throw new InvalidOperationException(L.T("Editing_MoveIntoItself"));
        var previous = node.Parent!.Children.IndexOf(node);
        if (node.Parent == target && previous < position) position--;
        node.Parent.Children.Remove(node);
        target.Children.Insert(Math.Clamp(position, 0, target.Children.Count), node);
        node.Parent = target;
        return Apply(m, root);
    }

    /// <summary>Deletes a topic and its subtopics.</summary>
    public static Dictionary<string, string> Delete(Manual m, string path)
    {
        NotInsideSharedChapter(m, path, wholeChapter: true);
        var (root, map) = Tree(m);
        map[path].Parent!.Children.Remove(map[path]);
        return Apply(m, root);
    }

    /// <summary>
    /// Changes the name (or the subfolder, within images/) of an image and updates every link of the manual and of the
    /// shared content. Returns the new path from docs/.
    /// </summary>
    public static string RenameImage(Manual m, string path, string newName)
    {
        newName = newName.Trim().Replace(Path.DirectorySeparatorChar, '/').TrimStart('/');
        if (newName.Length == 0 || newName.Split('/').Any(p => p is ".." or "" || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidOperationException(L.T("Editing_BadImageName"));
        if (!Path.HasExtension(newName)) newName += Path.GetExtension(path);
        var target = "images/" + newName;
        if (target == path) return path;
        if (File.Exists(m.FilePath(target))) throw new InvalidOperationException(L.F("Editing_AlreadyExists", target));
        Directory.CreateDirectory(Path.GetDirectoryName(m.FilePath(target))!);
        using var undo = new LocalHistory(m.Project.Root).Begin();
        undo.Move(m.FilePath(path), m.FilePath(target));

        var shared = Directory.Exists(m.Project.SharedFolder)
            ? Directory.EnumerateFiles(m.Project.SharedFolder, "*.md") : [];
        foreach (var f in Directory.EnumerateFiles(m.Docs, "*.md", SearchOption.AllDirectories).Concat(shared))
        {
            var text = File.ReadAllText(f);
            var rewritten = Link.Replace(text, e =>
            {
                var url = e.Groups[2].Value;
                var flat = Uri.UnescapeDataString(url);
                var i = flat.LastIndexOf(path, StringComparison.OrdinalIgnoreCase);
                // only the link that ends exactly in the image's path (with ../ in front)
                if (i < 0 || i + path.Length != flat.Length || !(i == 0 || flat[i - 1] == '/')) return e.Value;
                return e.Groups[1].Value + (flat[..i] + target).Replace(" ", "%20");
            });
            if (rewritten != text) undo.Write(f, rewritten);
        }
        undo.Commit();
        return target;
    }

    public static bool IsDrawing(string path) => path.EndsWith(".excalidraw.svg", StringComparison.OrdinalIgnoreCase);

    /// <summary>Saves a pasted image as images/&lt;topic&gt;-N.png and returns the relative link from the topic.</summary>
    public static string SaveImage(Manual m, string topic, byte[] png, LocalHistory.Transaction? tx = null)
    {
        var topicName = Regex.Replace(Path.GetFileNameWithoutExtension(topic.EndsWith("/index.md") ? Paths.Folder(topic) : topic), @"^\d+-", "");
        var ( folder, images) = ImagesFor(m, topic);
        Directory.CreateDirectory(folder);
        var n = 1;
        while (File.Exists(Path.Combine(folder, $"{topicName}-{n}.png"))) n++;
        tx?.Capture(Path.Combine(folder, $"{topicName}-{n}.png"));
        File.WriteAllBytes(Path.Combine(folder, $"{topicName}-{n}.png"), png);
        return m.Link(topic, $"{images}/{topicName}-{n}.png");
    }

    private static string RewriteLinks(
        Manual m,
        string text,
        string before,
        string after,
        IReadOnlyDictionary<string, string> changes
    ) => Link.Replace(text, e =>
        {
            var url = e.Groups[2].Value;
            if (Paths.IsExternal(url) || url.StartsWith('#'))
                return e.Value;
            var parts = url.Split('#', 2);
            var target = Paths.Resolve(before, Uri.UnescapeDataString(parts[0]));
            var newTarget = changes.GetValueOrDefault(target, target);
            if (newTarget == target && before == after)
                return e.Value;
            return e.Groups[1].Value
                + m.Link(after, newTarget).Replace(" ", "%20")
                + (parts.Length > 1 ? "#" + parts[1] : "");
});

    /// <summary>
    /// Turns a chapter of the manual (a topic and its subtopics) into a shared chapter: its files go to shared/&lt;name&gt;/,
    /// its images to shared/images/, and in their place stays a topic that includes it. Other manuals can then include it
    /// too. Returns the map from old paths to new ones.
    /// </summary>
    public static Dictionary<string, string> ShareChapter(Manual m, string path)
    {
        var topic = m.Topic(path)
            ?? throw new InvalidOperationException(L.F("Editing_AlreadyExists", path));
        if (topic.IsStart || topic.IncludedBy != null)
            throw new InvalidOperationException(L.T("Editing_InsideSharedChapter"));
        var name = SlugOf(topic);
        var folder = Path.Combine(m.Project.SharedFolder, name);
        if (Directory.Exists(folder))
            throw new InvalidOperationException(L.F("Editing_AlreadyExists", "shared/" + name));
        var branch = new List<Topic>();
        void Collect(Topic t)
        {
            branch.Add(t);
            t.Children.ForEach(Collect);
        }
        Collect(topic);

        // the images of the chapter's topics first, while the files are where they were
        var images = branch
            .SelectMany(t =>
                Regex
                    .Matches(t.SourceText.Body, @"\]\(([^)\s]+)")
                    .Select(x => x.Groups[1].Value)
                    .Where(u => !Paths.IsExternal(u))
                    .Select(u =>
                        Paths.Resolve(t.RelativePath, Uri.UnescapeDataString(u.Split('#')[0]))
                    )
            )
            .Where(i => !Paths.IsShared(i) && Manual.IsImage(i) && File.Exists(m.FilePath(i)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        using var undo = new LocalHistory(m.Project.Root).Begin();
        foreach (var image in images)
            ShareImage(m, image, undo);
        m = m.Project.Load(m.Name);
        branch = [];
        Collect(m.Topic(path)!);

        var prefix = topic.IsFolder ? Paths.Folder(path) + "/" : null;
        var changes = branch.ToDictionary(
            t => t.RelativePath,
            t =>
                Paths.SharedRoot
                + name
                + "/"
                + (prefix == null ? "index.md" : t.RelativePath[prefix.Length..]),
            StringComparer.OrdinalIgnoreCase
        );
        foreach (var t in branch)
        {
            var text = RewriteLinks(
                m,
                File.ReadAllText(m.FilePath(t.RelativePath)),
                t.RelativePath,
                changes[t.RelativePath],
                changes
            );
            undo.Write(m.FilePath(changes[t.RelativePath]), text);
        }
        foreach (var t in m.Topics.Where(t => !changes.ContainsKey(t.RelativePath) && !t.IsShared))
        {
            var file = m.FilePath(t.RelativePath);
            var text = File.ReadAllText(file);
            var rewritten = RewriteLinks(m, text, t.RelativePath, t.RelativePath, changes);
            if (rewritten != text)
                undo.Write(file, rewritten);
        }
        foreach (var t in branch)
            undo.Delete(m.FilePath(t.RelativePath));
        if (
            prefix != null
            && Directory.Exists(m.FilePath(prefix))
            && !Directory.EnumerateFiles(m.FilePath(prefix), "*", SearchOption.AllDirectories).Any()
        )
            Directory.Delete(m.FilePath(prefix), true);
        var stub = (prefix != null ? prefix.TrimEnd('/') : path[..^3]) + ".md";
        undo.Write(m.FilePath(stub), $"---\ninclude: {name}\n---\n");
        undo.Commit();
        return changes;
    }

    /// <summary>Where a topic's new images go: the manual's images/, or shared/images/ for a topic of a shared chapter.</summary>
    private static (string Folder, string FromDocs) ImagesFor(Manual m, string topic) =>
        Paths.IsShared(topic)
            ? (Path.Combine(m.Project.SharedFolder, "images"), Paths.SharedRoot + "images")
            : (Path.Combine(m.Docs, "images"), "images");

    /// <summary>
    /// Moves an image of the manual to shared/images/ (so that other manuals can use it) and updates the links of the
    /// manual. Returns its new path from docs/.
    /// </summary>
    public static string ShareImage(Manual m, string path)
    {
        using var undo = new LocalHistory(m.Project.Root).Begin();
        var target = ShareImage(m, path, undo);
        undo.Commit();
        return target;
    }

    private static string ShareImage(Manual m, string path, LocalHistory.Transaction undo)
    {
        if (Paths.IsShared(path))
            return path;
        var name = Path.GetFileName(path);
        var target = Paths.SharedRoot + "images/" + name;
        if (File.Exists(m.FilePath(target)))
            throw new InvalidOperationException(
                L.F("Editing_AlreadyExists", "shared/images/" + name)
            );
        Directory.CreateDirectory(Path.GetDirectoryName(m.FilePath(target))!);
        undo.Move(m.FilePath(path), m.FilePath(target));
        foreach (var t in m.Topics.Where(t => !t.IsShared))
        {
            var file = m.FilePath(t.RelativePath);
            var text = File.ReadAllText(file);
            var rewritten = Link.Replace(text, e =>
            {
                var url = e.Groups[2].Value;
                if (Paths.IsExternal(url))
                    return e.Value;
                var parts = url.Split('#', 2);
                if (
                    !Paths
                        .Resolve(t.RelativePath, Uri.UnescapeDataString(parts[0]))
                        .Equals(path, StringComparison.OrdinalIgnoreCase)
                )
                    return e.Value;
                return e.Groups[1].Value
                    + m.Link(t.RelativePath, target).Replace(" ", "%20")
                    + (parts.Length > 1 ? "#" + parts[1] : "");
            });
            if (rewritten != text)
                undo.Write(file, rewritten);
        }
        return target;
    }
}
