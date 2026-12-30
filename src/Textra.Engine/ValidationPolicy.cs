namespace Textra.Engine;

public sealed class ValidationPolicy
{
    // Structural failures always remain visible, even with hand-edited rules.
    public static readonly string[] Optional = [ProblemKinds.MissingCaption, ProblemKinds.UnusedImage,
        ProblemKinds.Draft, ProblemKinds.Internal, ProblemKinds.Emphasis, ProblemKinds.FakeTitle, ProblemKinds.Numbering];

    public Dictionary<string, string> Levels { get; set; } = [];
    public Dictionary<string, string> Exceptions { get; set; } = [];
    private static string FileName(Project project) => Path.Combine(project.Root, "validation.yml");

    public static ValidationPolicy Load(Project project) => File.Exists(FileName(project))
        ? Yaml.Read<ValidationPolicy>(Text.Read(FileName(project))) : new();

    public void Save(Project project)
    {
        using var tx = new LocalHistory(project.Root).Begin();
        tx.Write(FileName(project), Yaml.Write(this));
        tx.Commit();
    }

    public static string Key(Manual m, Problem p) =>
        $"{m.Name}/{p.Topic} · {p.Kind} · {p.Line} · {p.MatchOffset} · {p.Search}";

    public IEnumerable<Problem> Apply(Manual m, IEnumerable<Problem> problems)
    {
        foreach (var p in problems)
        {
            if (!Optional.Contains(p.Kind)) { yield return p; continue; }
            var level = Levels.GetValueOrDefault(p.Kind);
            if (level == "off" || Exceptions.ContainsKey(Key(m, p))) continue;
            yield return level switch
            {
                "error" => p with { Severity = Severity.Error },
                "warning" => p with { Severity = Severity.Warning },
                "suggestion" => p with { Severity = Severity.Information },
                _ => p
            };
        }
    }
}
