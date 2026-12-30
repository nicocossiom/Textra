using System.Collections;
using System.Globalization;
using System.Resources;
using System.Runtime.CompilerServices;
using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

/// <summary>
/// The tests expect the Engine's messages in Spanish, whatever the language of the machine: Spanish is set as the UI
/// culture before any test runs. A test that needs English sets it for its own thread and puts it back.
/// </summary>
static class TestCulture
{
    public static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    [ModuleInitializer]
    internal static void SetSpanish()
    {
        CultureInfo.DefaultThreadCurrentUICulture = Spanish;
        CultureInfo.DefaultThreadCurrentCulture = Spanish;
        CultureInfo.CurrentUICulture = Spanish;
        CultureInfo.CurrentCulture = Spanish;
    }

    /// <summary>Runs <paramref name="action"/> with another UI culture.</summary>
    public static void With(string culture, Action action)
    {
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try { action(); }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}

public sealed class LocalizationTests
{
    private static Dictionary<string, string> Words(string culture)
    {
        var rm = new ResourceManager("Textra.Engine.Strings.Strings", typeof(Manual).Assembly);
        var set = rm.GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false)!;
        return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    [Fact]
    public void Every_message_is_in_english_and_in_spanish_with_the_same_placeholders()
    {
        var english = Words("");
        var spanish = Words("es");
        Assert.NotEmpty(english);
        Assert.Equal(english.Keys.Order(), spanish.Keys.Order());
        static string Holes(string s) => string.Join(",", System.Text.RegularExpressions.Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).Order());
        Assert.All(english, e => Assert.Equal(Holes(e.Value), Holes(spanish[e.Key])));
    }

    [Fact]
    public void Problems_follow_the_ui_language()
    {
        using var c = new TempCopy();
        var docs = Path.Combine(c.Root, "manuals", "test", "docs");
        Directory.CreateDirectory(docs);
        File.WriteAllText(Path.Combine(c.Root, "manuals", "test", "manual.yml"), "format: 1\n");
        File.WriteAllText(Path.Combine(docs, "index.md"), "# T\n\n[x](no.md)\n");
        Assert.Contains(c.Project.Load("test").Check(), p => p.Message == "Enlace roto: no.md.");
        TestCulture.With("en", () => Assert.Contains(c.Project.Load("test").Check(), p => p.Message == "Broken link: no.md."));
    }

    [Fact]
    public void Help_and_pdf_words_follow_the_manual_language_not_the_ui()
    {
        using var c = new TempCopy();
        var docs = Path.Combine(c.Root, "manuals", "test", "docs");
        Directory.CreateDirectory(Path.Combine(docs, "images"));
        File.WriteAllText(Path.Combine(c.Root, "manuals", "test", "manual.yml"), "format: 1\nlanguage: en\n");
        File.WriteAllText(Path.Combine(docs, "01-a.md"), "# T\n\n![A window](images/a.png)\n\nSee the [figure](images/a.png).\n\n> [!WARNING]\n> Careful.\n");
        File.WriteAllBytes(Path.Combine(docs, "images", "a.png"), [1]);
        var m = c.Project.Load("test");
        var html = Html.Body(m, m.Page("01-a.md")!);
        Assert.Contains("<b>Figure 1:</b> A window", html);
        Assert.Contains(">Figure 1</a>", html);
        Assert.Contains(">Warning</p>", html);
        Assert.Contains("title: \"Warning\"", Typst.Generate(m, "/p", "/d"));
        var data = Typst.JsonData(m.Config.Document, ManualWords.For(m.Config.Language));
        Assert.Contains("\"lang\": \"en\"", data);
        Assert.Contains("\"contents\": \"Contents\"", data);
    }

    [Fact]
    public void A_new_project_is_in_the_ui_language()
    {
        var root = Path.Combine(Path.GetTempPath(), "template-" + Guid.NewGuid().ToString("N"));
        try
        {
            TestCulture.With("en", () =>
            {
                var p = ProjectTemplate.Create(root, "Sample", "User guide");
                var m = p.Load("user-guide");
                Assert.Equal("en", m.Config.Language);
                Assert.NotNull(m.Page("02-use/index.md"));
                Assert.DoesNotContain(m.Check(), x => x.Severity != Severity.Information);
            });
        }
        finally { Directory.Delete(root, true); }
    }
}
