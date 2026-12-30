using System.Text.RegularExpressions;

namespace Textra.Engine;

public static class Transfer
{
    private static readonly EnumerationOptions Scan = new()
    {
        RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden,
        IgnoreInaccessible = false
    };

    public static IEnumerable<string> Files(string folder) =>
        Directory.EnumerateFiles(folder, "*", Scan).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/'))
            .Where(p => p == ".gitignore" || !p.Split('/').Any(s => s.StartsWith('.')));

    public static void Install(string source, string destination, IEnumerable<string>? overwrite = null, string? projectRoot = null)
    {
        var allowed = new HashSet<string>(overwrite ?? [], StringComparer.OrdinalIgnoreCase);
        using var tx = new LocalHistory(projectRoot ?? destination).Begin();
        foreach (var path in Files(source).ToArray())
        {
            var target = Path.Combine(destination, path);
            if (File.Exists(target) && !allowed.Contains(path)) throw new IOException(target);
            tx.Capture(target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(source, path), target, allowed.Contains(path));
        }
        tx.Commit();
    }

    private static string Rewrite(string text, string from, string to, IReadOnlyDictionary<string,string> paths) =>
        Regex.Replace(text, @"(\]\()([^\s)]+)", match =>
        {
            var parts = match.Groups[2].Value.Split('#', 2);
            if (parts[0].Length == 0 || Paths.IsExternal(parts[0])) return match.Value;
            var target = Paths.Resolve(from, Uri.UnescapeDataString(parts[0]));
            if (!paths.TryGetValue(target, out var mapped))
            {
                if (!Paths.IsShared(target)) return match.Value;
                mapped = target;
            }
            return "](" + Paths.Relative(to, mapped).Replace(" ", "%20") + (parts.Length == 2 ? "#" + parts[1] : "");
        });

    public static Manual Markdown(string root, string source, string title, string language)
    {
        var project = ProjectTemplate.Create(root, title, title, language: language);
        var name = project.ManualNames().Single();
        var docs = project.Load(name).Docs;
        // Only the generated starter content in the new, empty staging project is replaced.
        Directory.Delete(docs, true);
        Directory.CreateDirectory(docs);
        var single = File.Exists(source);
        var folder = single ? Path.GetDirectoryName(source)! : source;
        var files = single ? [] : Files(folder).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var pages = single ? new[] { Path.GetFileName(source) } :
            files.Where(f => f.EndsWith(".md", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (pages.Length == 0) throw new InvalidDataException(source);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var folders = new Dictionary<string,string> { [""] = "" };
        int n = 0;
        string Prefix(string relative)
        {
            if (folders.TryGetValue(relative, out var prefix)) return prefix;
            var parent = Prefix(Paths.Folder(relative));
            var part = $"{++n:D3}-{ProjectTemplate.Folder(Path.GetFileName(relative))}/";
            var dest = parent + part;
            folders[relative] = dest;
            Text.Write(Path.Combine(docs, dest, "index.md"), "# " + Path.GetFileName(relative) + "\n");
            return dest;
        }
        Text.Write(Path.Combine(docs, "index.md"), "# " + title + "\n");
        foreach (var page in pages)
        {
            var prefix = Prefix(Paths.Folder(page));
            map[page] = prefix + (Path.GetFileName(page).Equals("index.md", StringComparison.OrdinalIgnoreCase)
                ? "index.md" : $"{++n:D3}-{ProjectTemplate.Folder(Path.GetFileNameWithoutExtension(page))}.md");
        }
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in pages)
            foreach (Match match in Regex.Matches(Text.Read(Path.Combine(folder, page)), @"\]\(([^\s)#]+)"))
                used.Add(Paths.Resolve(page, Uri.UnescapeDataString(match.Groups[1].Value)));
        if (single)
            files.AddRange(used.Where(f => !Path.IsPathRooted(f) && !f.Split('/', (char)92).Contains("..") &&
                File.Exists(Path.Combine(folder, f)) && !File.GetAttributes(Path.Combine(folder, f)).HasFlag(FileAttributes.ReparsePoint)));
        foreach (var image in files.Where(f => Manual.IsImage(f) && used.Contains(f)))
        {
            var target = "images/" + image;
            map[image] = target;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(docs, target))!);
            File.Copy(Path.Combine(folder, image), Path.Combine(docs, target));
        }
        foreach (var page in pages)
            Text.Write(Path.Combine(docs, map[page]), Rewrite(Text.Read(Path.Combine(folder, page)), page, map[page], map));
        return project.Load(name);
    }

    // Stage only dependencies referenced by the incoming manual. Existing shared files
    // can be reused when identical. A collision must never change another manual.
    public static void StageShared(Manual source, Project destination, string stage)
    {
        if (!Directory.Exists(source.Project.SharedFolder)) return;
        var (snippets, chapters) = Editing.SharedUses(source.Project);
        var needed = snippets.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var topic in source.Topics)
        {
            foreach (Match match in Regex.Matches(topic.SourceText.Body, @"--8<--\s+""([^""]+)"""))
                needed.Add(match.Groups[1].Value);
            foreach (Match match in Regex.Matches(topic.SourceText.Body, @"\]\(([^\s)#]+)"))
            {
                var path = Paths.Resolve(topic.RelativePath, Uri.UnescapeDataString(match.Groups[1].Value));
                if (Paths.IsShared(path)) needed.Add(path[Paths.SharedRoot.Length..]);
            }
        }
        foreach (var file in Files(source.Project.SharedFolder))
        {
            if (!needed.Contains(file) && !chapters.Keys.Any(c => file.StartsWith(c + "/", StringComparison.OrdinalIgnoreCase))) continue;
            var input = Path.Combine(source.Project.SharedFolder, file);
            var existing = Path.Combine(destination.SharedFolder, file);
            if (File.Exists(existing))
            {
                if (!File.ReadAllBytes(input).AsSpan().SequenceEqual(File.ReadAllBytes(existing))) throw new IOException(existing);
                continue;
            }
            var output = Path.Combine(stage, "shared", file);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.Copy(input, output);
        }
    }

    public static void StageChapter(Manual source, Manual destination, string stage)
    {
        int next = Directory.EnumerateFileSystemEntries(destination.Docs)
            .Select(f => int.TryParse(Path.GetFileName(f).Split('-')[0], out var i) ? i : 0).DefaultIfEmpty().Max() + 1;
        var slug = $"{next:D3}-{ProjectTemplate.Folder(source.Config.Document.Title)}";
        var paths = Files(source.Docs).ToDictionary(p => p, p => p.StartsWith("images/", StringComparison.OrdinalIgnoreCase)
            ? "images/" + slug + "/" + p[7..] : slug + "/" + p, StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to) in paths)
        {
            var target = Path.Combine(stage, to);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (from.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                Text.Write(target, Rewrite(Text.Read(source.FilePath(from)), from, to, paths));
            else File.Copy(source.FilePath(from), target);
        }
        if (!paths.ContainsKey("index.md")) Text.Write(Path.Combine(stage, slug, "index.md"), "# " + source.Config.Document.Title);
    }
}
