using System.Text.Json;
using Textra.Engine;

namespace Textra.App;

/// <summary>Builds the editor snapshot and preserves YAML when writing document changes.</summary>
internal readonly struct TopicDocument(Manual manual, Project project)
{
    internal const string Shared = "shared:";
    public string FileOf(string topic) => topic.StartsWith(Shared)
        ? Path.Combine(project.SharedFolder, topic[Shared.Length..]) : manual.FilePath(topic);

    // Analyze assigns every blank line after YAML to Separator. Put back only
    // the lines that belonged to the last saved editor snapshot.
    internal static SourceText ForEditor(SourceText source, string expected)
    {
        if (source.Header.Length == 0 || !expected.StartsWith('\n')) return source;
        int count = Math.Min(source.Separator.Length, expected.Length - expected.TrimStart('\n').Length);
        return source with { Separator = source.Separator[..^count], Body = source.Separator[^count..] + source.Body };
    }

    // All calls run on the UI thread, with no awaits between reading and writing the same file.
    public string WriteBody(string topic, string markdown, string expected)
    {
        var file = FileOf(topic);
        var source = ForEditor(SourceText.Analyze(Text.Read(file)), expected);
        var history = new LocalHistory(project.Root);
        markdown = markdown.Replace("\r\n", "\n");
        if (source.Body != expected && source.Body != markdown) throw new IOException(L.T("Recovery_Changed"));
        using var undo = history.Begin();
        var serialized = (source with { Body = markdown }).ToString();
        if (source.Body != markdown) undo.Write(file, serialized);
        undo.Commit();
        history.ClearDraft(file);
        return markdown;
    }

    internal void TransferBlock(string from, string expectedFrom, string remaining, string to, string expectedTo, string inserted)
    {
        var source = FileOf(from);
        var destination = FileOf(to);
        if (Path.GetFullPath(source).Equals(Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            throw new IOException(L.T("Recovery_Changed"));
        var a = ForEditor(SourceText.Analyze(Text.Read(source)), expectedFrom);
        var b = ForEditor(SourceText.Analyze(Text.Read(destination)), expectedTo);
        if (a.Body != expectedFrom || b.Body != expectedTo) throw new IOException(L.T("Recovery_Changed"));
        var history = new LocalHistory(project.Root);
        using var transaction = history.Begin();
        transaction.Write(destination, (b with { Body = inserted }).ToString());
        transaction.Write(source, (a with { Body = remaining }).ToString());
        transaction.Commit();
        history.ClearDraft(source);
        history.ClearDraft(destination);
    }

    public bool WriteProperties(string topic, JsonElement record)
    {
        var file = FileOf(topic);
        var original = Text.Read(file);
        var source = SourceText.Analyze(original);
        var d = source.Data;
        var state = record.GetProperty("status").GetString() is { Length: > 0 } e ? e : null;
        var owner = record.GetProperty("owner").GetString() ?? "";
        var words = record.GetProperty("keywords").EnumerateArray().Select(p => p.GetString()!).ToList();
        var hidden = record.GetProperty("hidden").GetBoolean();
        if (state != d.Status) source = source.WithKey("status", state);
        if (owner != (d.Owner ?? "")) source = source.WithKey("owner", owner.Length == 0 ? null : owner);
        if (!words.SequenceEqual(d.Keywords)) source = source.WithKey("keywords", words.Count == 0 ? null : words);
        if (hidden != d.Hidden) source = source.WithKey("hidden", hidden ? true : null);
        var text = source.ToString();
        if (text == original) return false;
        using var undo = new LocalHistory(project.Root).Begin();
        undo.Write(file, text);
        undo.Commit();
        return true;
    }

    public string BaseFolder(string topic) => topic.StartsWith(Shared)
        ? Path.Combine(manual.Docs, "shared")
        : manual.FilePath(Paths.Folder(topic));

    private Dictionary<string, int> References(string topic)
    {
        var map = new Dictionary<string, int>(manual.ImageFigures.Count);
        foreach (var (image, figures) in manual.ImageFigures)
        {
            var relative = manual.Link(topic, image);
            var figure = figures[0];
            for (var i = 0; i < figures.Count; i++)
                if (figures[i].Page == topic) { figure = figures[i]; break; }
            map[relative] = figure.Number;
        }
        return map;
    }

    private int FirstFigure(string topic)
    {
        for (var i = 0; i < manual.Figures.Count; i++)
            if (manual.Figures[i].Page == topic) return manual.Figures[i].Number;
        var topicIndex = manual.TopicIndex(topic);
        if (topicIndex < 0) return 1;
        var count = 0;
        for (var i = 0; i < manual.Figures.Count; i++)
        {
            var figIndex = manual.TopicIndex(manual.Figures[i].Page);
            if (figIndex >= 0 && figIndex < topicIndex) count++;
        }
        return count + 1;
    }

    /// <param name="source">With it the topic is loaded; without it only the numbering and problems are updated.</param>
    public JsonElement EditorData(string topic, SourceText? source, object[] problems, IEnumerable<string> members)
    {
        var d = new Dictionary<string, object?>
        {
            ["firstFigure"] = FirstFigure(topic),
            ["references"] = References(topic),
            ["variables"] = manual.Variables,
            ["problems"] = problems,
        };
        if (source != null)
        {
            var data = source.Data;
            d["topic"] = topic;
            d["markdown"] = source.Body;
            d["base"] = new Uri(BaseFolder(topic) + Path.DirectorySeparatorChar).AbsoluteUri;
            d["language"] = manual.Config.Language;
            d["people"] = People(members);
            d["conditions"] = new
            {
                known = manual.KnownConditions(),
                active = manual.ActiveConditions.Order().ToList(),
                manual = manual.Name,
                values = manual.Variables,
                options = project.Config.Variables.Where(x => x.Value.Options.Count > 0).ToDictionary(x => x.Key, x => x.Value.Options),
            };
            if (!topic.StartsWith(Shared))
                d["properties"] = new { status = data.Status ?? "", owner = data.Owner ?? "", keywords = data.Keywords, hidden = data.Hidden,
                    conditions = manual.Topic(topic) is { } t
                        ? manual.TopicConditions(t)
                        : data.Conditions };
        }
        return JsonSerializer.SerializeToElement(d);
    }

    private List<string> People(IEnumerable<string> members) => manual.Topics.Select(t => t.Data.Owner).Concat(members)
        .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!).Distinct().Order().ToList();

}
