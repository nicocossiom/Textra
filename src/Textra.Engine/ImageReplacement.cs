using Markdig;

namespace Textra.Engine;

public sealed record ImageReplacement(Manual Manual, Topic Topic, int Line, int Offset, string Url)
{
    public static List<ImageReplacement> Find(Manual current, string path)
    {
        var uses = new List<ImageReplacement>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var project = current.Project;
        foreach (var name in Paths.IsShared(path) ? project.ManualNames() : [current.Name])
        {
            var manual = name == current.Name ? current : project.Load(name);
            foreach (var topic in manual.Topics)
            {
                if (!seen.Add(manual.FilePath(topic.RelativePath))) continue;
                var body = topic.SourceText.Body;
                foreach (var link in Markdown.Parse(body, Manual.Pipeline).SelectMany(Manual.Links))
                {
                    if (!link.IsImage || link.Url is not { Length: > 0 } url || Paths.IsExternal(url) ||
                        !string.Equals(Paths.Resolve(topic.RelativePath, Uri.UnescapeDataString(url)), path, StringComparison.OrdinalIgnoreCase)) continue;
                    var offset = body.LastIndexOf(url, link.Span.End, link.Span.Length, StringComparison.Ordinal);
                    uses.Add(new(manual, topic, link.Line, offset, url));
                }
            }
        }
        return uses;
    }

    public void Replace(byte[] png)
    {
        var file = Manual.FilePath(Topic.RelativePath);
        var source = SourceText.Analyze(Text.Read(file));
        if (Offset < 0 || source.ToString() != Topic.SourceText.ToString()) throw new IOException(file);
        using var tx = new LocalHistory(Manual.Project.Root).Begin();
        var replacement = Editing.SaveImage(Manual, Topic.RelativePath, png, tx);
        tx.Write(file, (source with { Body = source.Body.Remove(Offset, Url.Length).Insert(Offset, replacement) }).ToString());
        tx.Commit();
    }
}
