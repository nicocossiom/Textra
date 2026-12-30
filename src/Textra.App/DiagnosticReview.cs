using Textra.Engine;

namespace Textra.App;

/// <summary>Recompute project-wide dependencies, reuse spelling only for unchanged topic bodies.</summary>
internal sealed class DiagnosticReview
{
    private readonly Spelling.ReviewCache _cache = new();

    public List<Problem> Review(Manual manual, bool spelling)
    {
        var problems = manual.Check();
        if (spelling) problems.AddRange(ReviewSpelling(manual));
        return problems;
    }

    public List<Problem> ReviewSpelling(Manual manual)
    {
        // Windows spelling uses thread-local COM objects. Construct and use them on the same thread.
        var available = new List<(string, ISpellCheck)>();
        foreach (var language in Spelling.Languages(manual))
        {
            string tag = Label(language);
            var checker = new WindowsSpellChecker(tag);
            if (checker.Available) available.Add((tag, checker));
        }
        return _cache.Review(manual, available);
    }

    internal static string Label(string language) => language switch
    {
        "es" => "es-ES", "en" => "en-US", "fr" => "fr-FR", "pt" => "pt-PT", "it" => "it-IT", "de" => "de-DE", _ => language,
    };

    /// <summary>The main language's spell checker, for the suggestions.</summary>
    public static WindowsSpellChecker SpellChecker(Manual m) => new(Label(Spelling.Languages(m)[0]));

}
