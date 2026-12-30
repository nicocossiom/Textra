namespace Textra.Engine;

/// <summary>Images for one side of a visual diff, relative to the topic's path at that revision.</summary>
public static class DiffImages
{
    private static string? Mime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif",
        ".webp" => "image/webp", ".svg" => "image/svg+xml", ".bmp" => "image/bmp",
        _ => null
    };

    public static bool IsImage(string path) => Mime(path) != null;

    private static string? Resolve(string topic, string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out _) || url.StartsWith('/')) return null;
        var path = Uri.UnescapeDataString(url.Split('?', '#')[0]).Replace('\\', '/');
        if (!IsImage(path) || path.Contains(':') || path.StartsWith('/')) return null;
        var parts = topic.Replace('\\', '/').Split('/').SkipLast(1).ToList();
        foreach (var part in path.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part != "..") parts.Add(part);
            else if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            else return null;
        }
        return string.Join('/', parts);
    }

    // Collect only references used by the renderer. Unchanged images use the new side.
    public static async Task<string> Render(Git git, string oldRevision, string oldPath, string? newRevision,
        string newPath, Func<Func<string, string>, Func<string, string>?, string> render)
    {
        var prefix = "diffimage" + Guid.NewGuid().ToString("N");
        var references = new List<(bool Old, string Path)>();
        string Collect(bool old, string url)
        {
            var path = Resolve(old ? oldPath : newPath, url);
            if (path == null) return url;
            references.Add((old, path));
            return prefix + (references.Count - 1);
        }
        var html = render(url => Collect(true, url), newRevision == null ? null : url => Collect(false, url));
        if (references.Count == 0) return html;
        string[] Paths(bool old) => references.Where(r => r.Old == old).Select(r => r.Path).Distinct().ToArray();
        var previous = git.ImageData(oldRevision, Paths(true));
        var current = newRevision == null ? Task.FromResult(new Dictionary<string, string>()) : git.ImageData(newRevision, Paths(false));
        await Task.WhenAll(previous, current);
        var before = await previous;
        var after = await current;
        return System.Text.RegularExpressions.Regex.Replace(html, prefix + "([0-9]+)", match =>
        {
            var (old, path) = references[int.Parse(match.Groups[1].Value)];
            return (old ? before : after).TryGetValue(path, out var data) ? $"data:{Mime(path)};base64,{data}" : "data:,";
        });
    }

    public static async Task<string?> FileUrl(Git git, string? revision, string path)
    {
        if (revision == null)
        {
            var full = Path.Combine(git.Folder, path);
            return File.Exists(full) ? new Uri(full).AbsoluteUri : null;
        }
        var blobs = await git.ImageData(revision, [path]);
        return blobs.TryGetValue(path, out var data) ? $"data:{Mime(path)};base64,{data}" : null;
    }
}
