using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

/// <summary>A temporary copy of the test manuals, for tests that write.</summary>
public sealed class TempCopy : IDisposable
{
    public static string Repository { get; } = FindUp(AppContext.BaseDirectory);
    public static string Content => Path.Combine(Repository, "tests", "test-manual");
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "textra-" + Guid.NewGuid().ToString("N"));
    public Project Project => Project.Open(Root);

    public TempCopy() => Copy(Content, Root);

    private static string FindUp(string d) => File.Exists(Path.Combine(d, "Textra.slnx")) ? d : FindUp(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(d))!);

    public static void Copy(string source, string target)
    {
        foreach (var f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, f);
            if (relative.StartsWith("output")) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(target, relative))!);
            File.Copy(f, Path.Combine(target, relative));
        }
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(Root, true);
    }
}

public class NumberingTests
{
    [Fact]
    public void SampleHasNumberedFigures()
    {
        var figures = Project.Open(TempCopy.Content).Load("guide").Figures;
        Assert.NotEmpty(figures);
        Assert.All(figures, f => Assert.True(f.Number > 0));
    }
}

public class ContentTests
{
    private static Manual TempManual(TempCopy c, string body)
    {
        var root = c.Root;
        var docs = Path.Combine(root, "manuals", "prueba", "docs");
        Directory.CreateDirectory(Path.Combine(docs, "images"));
        File.WriteAllText(Path.Combine(root, "manuals", "prueba", "manual.yml"), "format: 1\nvariables:\n  app: Sample Editor\nconditions:\n  - admin\n");
        File.WriteAllText(Path.Combine(docs, "index.md"), body);
        File.WriteAllBytes(Path.Combine(docs, "images", "a.png"), [1]);
        return c.Project.Load("prueba");
    }

    [Fact]
    public void VariablesConditionsAndInternalNotes()
    {
        using var c = new TempCopy();
        var m = TempManual(c, "# {{app}}\n\n<!-- if: admin -->\n\nSolo admin.\n\n<!-- end if -->\n\n<!-- if: otro -->\n\nOculto.\n\n<!-- end if -->\n\n> [!INTERNAL]\n> Secreto.\n\n> [!WARNING]\n> Cuidado.\n");
        var html = Html.Body(m, m.Pages[0]);
        Assert.Contains("Sample Editor", html);
        Assert.Contains("Solo admin.", html);
        Assert.DoesNotContain("Oculto", html);
        Assert.DoesNotContain("Secreto", html);
        Assert.Contains("Atención", html);
        Assert.Contains(m.Check(), p => p.Kind == ProblemKinds.Internal);
        Assert.DoesNotContain("Secreto", Typst.Generate(m, "/p", "/d"));
    }

    [Fact]
    public void Checks()
    {
        using var c = new TempCopy();
        var m = TempManual(c, "# T\n\n![](images/a.png)\n\nVer [x](no.md) y [Figura](images/no.png).\n\n{{nada}}\n");
        var types = m.Check().Select(p => p.Kind).ToList();
        Assert.Equal(new[] { ProblemKinds.BrokenLink, ProblemKinds.MissingCaption, ProblemKinds.BadReference, ProblemKinds.Variable }.Order(), types.Distinct().Order().ToArray());
    }

    [Fact]
    public void HeaderIsKept()
    {
        var f = SourceText.Analyze("---\nid: a\nkeywords:\n- Uno\n---\n\n# T\n");
        Assert.Equal("---\nid: a\nkeywords:\n- Uno\nstatus: draft\n---\n\n# T\n", f.WithKey("status", "draft").ToString());
        Assert.Equal("---\nid: a\n---\n\n# T\n", f.WithKey("keywords", null).ToString());
    }
}

public class EditingTests
{
    private const string M = "guide";

    private static void NoErrors(Manual m) => Assert.DoesNotContain(m.Check(), p => p.Severity == Severity.Error && p.Kind != ProblemKinds.Shared);

    [Fact]
    public void MoveRewritesLinksAndOrder()
    {
        using var c = new TempCopy();
        var m = c.Project.Load(M);
        var chapter = m.Roots.Single(t => t.RelativePath.StartsWith("03-"));
        var map = Editing.Move(m, chapter.RelativePath, null, 0);
        Assert.Equal("01-instalacion-y-desinstalacion/index.md", map[chapter.RelativePath]);
        var after = c.Project.Load(M);
        Assert.Equal(map[chapter.RelativePath], after.Roots[1].RelativePath);
        Assert.Equal(m.Topics.Count, after.Topics.Count);
        Assert.DoesNotContain(after.Check(), p => p.Kind is ProblemKinds.MissingImage or ProblemKinds.BadReference);
    }

    [Fact]
    public void NewRenameAndDelete()
    {
        using var c = new TempCopy();
        var m = c.Project.Load(M);
        var initialCount = m.Topics.Count;
        var leaf = m.Topics.First(t => !t.IsFolder && t.Parent != null);
        var created = Editing.NewTopic(m, leaf.RelativePath, "Subtema nuevo");
        m = c.Project.Load(M);
        var parent = m.Topic(created)!.Parent!;
        Assert.True(parent.IsFolder);
        Assert.Equal(leaf.Title, parent.Title);
        NoErrors(m);

        var map = Editing.Rename(m, created, "Otro título");
        m = c.Project.Load(M);
        Assert.Equal("Otro título", m.Topic(map[created])!.Title);

        Editing.Delete(m, map[created]);
        Assert.Equal(initialCount, c.Project.Load(M).Topics.Count);
    }
}

public sealed class TemplateTests
{
    [Fact]
    public void Creates_a_project_that_publishes_without_problems()
    {
        var root = Path.Combine(Path.GetTempPath(), "template-" + Guid.NewGuid().ToString("N"));
        try
        {
            var p = ProjectTemplate.Create(root, "Ejemplo \"Uno\"", "Guía de uso");
            Assert.Equal("Ejemplo \"Uno\"", p.Config.Name);
            Assert.Equal(["guia-de-uso"], p.ManualNames());
            var m = p.Load("guia-de-uso");
            Assert.Equal(4, m.Topics.Count);
            Assert.Single(m.Figures);
            Assert.DoesNotContain(m.Check(), x => x.Severity != Severity.Information);
            Assert.True(File.Exists(Html.Build(m)));
            Assert.True(File.Exists(Typst.Build(m)));
            var pages = Path.Combine(root, "output", "pages");
            var positions = Typst.Preview(m, pages);
            Assert.NotEmpty(Directory.GetFiles(pages, "p*.svg"));
            Assert.Contains(positions, x => x.RelativePath == "02-uso/index.md" && x.Page > positions.First(y => y.RelativePath == "01-introduccion/index.md").Page);
            Assert.Throws<IOException>(() => ProjectTemplate.Create(root, "Otro", "Otro"));
        }
        finally { Directory.Delete(root, true); }
    }
}

public sealed class SpellingTests
{
    /// <summary>A test spell checker: it does not know the words of the list.</summary>
    private sealed class Fake(params string[] unknown) : ISpellCheck
    {
        public int Calls { get; private set; }

        public IEnumerable<(int Start, int Length)> Errors(string text)
        {
            Calls++;
            return System.Text.RegularExpressions.Regex.Matches(text, @"\p{L}+").Where(m => unknown.Contains(m.Value)).Select(m => (m.Index, m.Length));
        }
        public IReadOnlyList<string> Suggestions(string word) => [];
    }

    [Fact]
    public void Spelling_reuses_unchanged_topics_and_invalidates_dictionary_language_and_cancelled_reviews()
    {
        var root = Path.Combine(Path.GetTempPath(), "spelling-" + Guid.NewGuid().ToString("N"));
        try
        {
            var project = ProjectTemplate.Create(root, "Prueba", "Guía");
            var file = project.Load("guia").FilePath("01-introduccion/01-objeto.md");
            File.AppendAllText(file, "\nAministración.\n");
            var fake = new Fake("Aministración");
            var cache = new Spelling.ReviewCache();
            List<Problem> Review(string language = "es") => cache.Review(project.Load("guia"), [(language, fake)]);
            var first = Review();
            var initial = fake.Calls;
            Assert.Single(first);
            Assert.Equal(first, Review());
            Assert.Equal(initial, fake.Calls);
            File.AppendAllText(file, "\nAministración.\n");
            var changed = Review();
            Assert.Equal(2, changed.Count);
            Assert.InRange(fake.Calls - initial, 1, initial - 1);
            Assert.Equal(Spelling.Review(project.Load("guia"), new Fake("Aministración")), changed);
            var english = new Fake();
            Assert.Empty(cache.Review(project.Load("guia"), [("en", english)], TestContext.Current.CancellationToken));
            Assert.Equal(changed, Review());
            Spelling.Add(project, "Aministración");
            Assert.Empty(Review());
            Assert.Throws<OperationCanceledException>(() => cache.Review(project.Load("guia"), [("en", english)], new CancellationToken(true)));
            var calls = fake.Calls;
            Assert.Empty(Review());
            Assert.Equal(calls, fake.Calls);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Editing_one_of_many_topics_only_rescans_that_topic()
    {
        var root = Path.Combine(Path.GetTempPath(), "spelling-" + Guid.NewGuid().ToString("N"));
        try
        {
            var project = ProjectTemplate.Create(root, "Prueba", "Guía");
            var docs = project.Load("guia").Docs;
            for (int i = 0; i < 100; i++)
                File.WriteAllText(Path.Combine(docs, $"{i+100}-sample.md"), $"# Sample {i}\n\nAministración.\n");
            var fake = new Fake("Aministración");
            var cache = new Spelling.ReviewCache();
            List<Problem> Review(Manual m) => cache.Review(m, [("es", fake)], TestContext.Current.CancellationToken);
            var first = project.Load("guia");
            Assert.Equal(100, Review(first).Count);
            var initial = fake.Calls;
            Assert.True(initial >= 100);
            File.WriteAllText(Path.Combine(docs, "107-sample.md"), "# Sample 7\n\nCorrected.\n");
            var updated = project.Load("guia");
            var result = Review(updated);
            Assert.Equal(99, result.Count);
            Assert.Equal(2, fake.Calls - initial);
            Assert.Equal(Spelling.Review(updated, new Fake("Aministración")), result);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Flags_unknown_words_except_the_project_dictionary_and_code()
    {
        var root = Path.Combine(Path.GetTempPath(), "spelling-" + Guid.NewGuid().ToString("N"));
        try
        {
            var p = ProjectTemplate.Create(root, "Prueba", "Guía");
            File.AppendAllText(p.Load("guia").FilePath("01-introduccion/01-objeto.md"), "\nLa Aministración usa `Aministración` y EXAMPLE.\n");
            var fake = new Fake("Aministración", "EXAMPLE", "documento");
            var before = Spelling.Review(p.Load("guia"), fake);
            Assert.Contains(before, x => x.Search == "Aministración" && x.Topic == "01-introduccion/01-objeto.md");
            Assert.Single(before, x => x.Search == "Aministración");
            Assert.DoesNotContain(before, x => x.Search == "EXAMPLE");
            Spelling.Add(p, "documento");
            Spelling.Add(p, "documento");
            var after = Spelling.Review(p.Load("guia"), fake);
            Assert.DoesNotContain(after, x => x.Search == "documento");
            Assert.Contains(after, x => x.Search == "Aministración");
            Assert.Single(File.ReadAllLines(Path.Combine(root, Spelling.FilePath)), l => l == "documento");
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Other_language_quotes_extensions_and_acronym_tables_are_not_errors()
    {
        var root = Path.Combine(Path.GetTempPath(), "spelling-" + Guid.NewGuid().ToString("N"));
        try
        {
            var p = ProjectTemplate.Create(root, "Prueba", "Guía");
            File.AppendAllText(p.Load("guia").FilePath("01-introduccion/01-objeto.md"),
                "\nPulsar «Export Report» para guardar el fichero .txtr con la Aministración y el Database.\n\n" +
                "| Acrónimo | Definición |\n| --- | --- |\n| CPU | Central Processing Unit |\n\n" +
                "| Campo | Uso |\n| --- | --- |\n| Processing | Aministración |\n");
            var spanish = new Fake("Export", "Report", "txtr", "Aministración", "Database", "Central", "Processing", "Unit");
            var english = new Fake("Aministración", "txtr", "guardar", "fichero");
            var m = p.Load("guia");
            var oneLanguage = Spelling.Review(m, spanish).Select(x => x.Search).ToList();
            Assert.DoesNotContain("Export", oneLanguage);
            Assert.DoesNotContain("txtr", oneLanguage);
            Assert.DoesNotContain("Central", oneLanguage);
            Assert.Contains("Database", oneLanguage);
            Assert.Contains("Processing", oneLanguage);
            var twoLanguages = Spelling.Review(m, [spanish, english]).Select(x => x.Search).ToList();
            Assert.DoesNotContain("Database", twoLanguages);
            Assert.DoesNotContain("Processing", twoLanguages);
            Assert.Equal(2, twoLanguages.Count(x => x == "Aministración"));
            Assert.Equal([("Aministración", 2)], Spelling.Repeated(Spelling.Review(m, [spanish, english]), 2));
            Assert.Empty(Spelling.Repeated(Spelling.Review(m, [spanish, english])));
        }
        finally { Directory.Delete(root, true); }
    }
}

public sealed class FusionTests
{
    private static async Task G(string folder, params string[] a) => await Git.Execute(folder, ["-c", "user.name=Prueba", "-c", "user.email=prueba@example.invalid", .. a]);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Conflicts_are_resolved_with_the_three_versions(bool savedLocally)
    {
        var root = Path.Combine(Path.GetTempPath(), "merge-" + Guid.NewGuid().ToString("N"));
        var (server, a, b) = (Path.Combine(root, "servidor.git"), Path.Combine(root, "a"), Path.Combine(root, "b"));
        try
        {
            Directory.CreateDirectory(root);
            await Git.Execute(root, "init", "-q", "--bare", "-b", "main", server);
            await Git.Execute(root, "clone", "-q", server, a);
            await Git.Execute(a, "config", "user.name", "Prueba");
            await Git.Execute(a, "config", "user.email", "prueba@example.invalid");
            File.WriteAllText(Path.Combine(a, "tema.md"), "# Tema\n\nPrimer párrafo.\n\nSegundo párrafo.\n\nTercero.\n");
            await G(a, "add", "-A");
            await G(a, "commit", "-qm", "base");
            await G(a, "push", "-q", "-u", "origin", "main");
            await Git.Execute(root, "clone", "-q", server, b);
            File.WriteAllText(Path.Combine(b, "tema.md"), "# Tema\n\nPrimer párrafo del servidor.\n\nSegundo párrafo.\n\nTercero cambiado.\n");
            await G(b, "commit", "-qam", "servidor");
            await G(b, "push", "-q");
            File.WriteAllText(Path.Combine(a, "tema.md"), "# Tema\n\nPrimer párrafo local.\n\nSegundo párrafo.\n\nTercero.\n");
            if (savedLocally) await G(a, "commit", "-qam", "local");

            var git = new Git(a);
            var conflict = await Assert.ThrowsAsync<GitConflict>(git.Update);
            Assert.Equal(["tema.md"], conflict.Files);
            Assert.True(await git.IsMerging());
            // with the merge half done nothing is committed or updated: it would close the merge with the markers inside
            await Assert.ThrowsAsync<GitConflict>(() => git.SaveVersion("no"));
            await Assert.ThrowsAsync<GitConflict>(git.Update);
            Assert.True(await git.IsMerging());
            var (bas, mine, del) = await git.Versions("tema.md");
            var chunks = await Fusion.Chunks(bas, mine, del);
            var conflicts = chunks.Where(t => t.IsConflict).ToList();
            Assert.Single(conflicts);
            Assert.Equal("Primer párrafo local.\n", conflicts[0].Mine);
            Assert.Equal("Primer párrafo del servidor.\n", conflicts[0].Server);
            Assert.Equal("Primer párrafo.\n", conflicts[0].Base);
            // what does not clash merges by itself
            Assert.Equal("# Tema\n\nPrimer párrafo del servidor.\n\nSegundo párrafo.\n\nTercero cambiado.\n", Fusion.Join(chunks, [Choice.Server]));
            // by hand: the written text takes the place of the clash, with its line break
            Assert.Equal("# Tema\n\nPrimer párrafo unido.\n\nSegundo párrafo.\n\nTercero cambiado.\n", Fusion.Join(chunks, [Choice.Custom], ["Primer párrafo unido."]));
            Assert.Equal(("# Tema", "Segundo párrafo."), Fusion.Context(chunks, 0));
            var final = Fusion.Join(chunks, [Choice.Mine]);
            await git.Resolve("tema.md", final);
            var remoteBefore = await Git.Execute(server, "rev-parse", "main");
            await git.FinishMerge();
            Assert.Equal(remoteBefore, await Git.Execute(server, "rev-parse", "main"));
            Assert.NotEqual(remoteBefore, await Git.Execute(a, "rev-parse", "HEAD"));
            Assert.False(await git.IsMerging());
            await git.CancelMerge();
            Assert.Equal("# Tema\n\nPrimer párrafo local.\n\nSegundo párrafo.\n\nTercero cambiado.\n", File.ReadAllText(Path.Combine(a, "tema.md")));
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task A_file_deleted_on_the_server_can_be_deleted_when_resolving()
    {
        var root = Path.Combine(Path.GetTempPath(), "merge-" + Guid.NewGuid().ToString("N"));
        var (server, a, b) = (Path.Combine(root, "servidor.git"), Path.Combine(root, "a"), Path.Combine(root, "b"));
        try
        {
            Directory.CreateDirectory(root);
            await Git.Execute(root, "init", "-q", "--bare", "-b", "main", server);
            await Git.Execute(root, "clone", "-q", server, a);
            await Git.Execute(a, "config", "user.name", "Prueba");
            await Git.Execute(a, "config", "user.email", "prueba@example.invalid");
            File.WriteAllText(Path.Combine(a, "tema.md"), "# Tema\n\nTexto.\n");
            await G(a, "add", "-A");
            await G(a, "commit", "-qm", "base");
            await G(a, "push", "-q", "-u", "origin", "main");
            await Git.Execute(root, "clone", "-q", server, b);
            await G(b, "rm", "-q", "tema.md");
            await G(b, "commit", "-qm", "borrado en el servidor");
            await G(b, "push", "-q");
            File.WriteAllText(Path.Combine(a, "tema.md"), "# Tema\n\nTexto cambiado.\n");
            await G(a, "commit", "-qam", "local");

            var git = new Git(a);
            var conflict = await Assert.ThrowsAsync<GitConflict>(git.Update);
            Assert.Equal(["tema.md"], conflict.Files);
            Assert.Equal((true, false), await git.Sides("tema.md"));
            await git.ResolveWithVersion("tema.md", mine: false);
            Assert.Empty(await git.ConflictedFiles());
            Assert.False(File.Exists(Path.Combine(a, "tema.md")));
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Parses_diff3_markers() =>
        Assert.Equal(
            [new Chunk("a\n"), new Chunk("", "b\n", "b1\n", "b2\n"), new Chunk("c")],
            Fusion.Analyze("a\n<<<<<<< mia\nb1\n||||||| base\nb\n=======\nb2\n>>>>>>> servidor\nc"));
}

public sealed class DiffTests
{
    [Fact]
    public void Studio_keeps_the_original_formatting_on_each_side()
    {
        var page = Diff.Page("Topic", "Use **one**.", "Use *two*.", ".", false, studio: true);
        Assert.DoesNotContain("<script", page);
        Assert.DoesNotContain("<style", page);
        Assert.Contains("<template class=\"sides\"><div><p>Use <strong>one</strong>.", page);
        Assert.Contains("<div><p>Use <em>two</em>.", page);
    }

    [Fact]
    public void Marks_blocks_and_words()
    {
        var before = "# Tema\n\nUn párrafo que se queda.\n\nOtro que se retoca un poco.\n\n- lista quitada\n";
        var after = "# Tema\n\nUn párrafo que se queda.\n\nOtro que se retoca bastante.\n\n| A | B |\n|---|---|\n| 1 | 2 |\n";
        var (html, added, removedItems, changedOnes) = Diff.Body(before, after);
        Assert.Equal((1, 1, 1), (added, removedItems, changedOnes));
        Assert.Contains("<del>un poco</del>", html);
        Assert.Contains("<ins>bastante</ins>", html);
        Assert.Contains("<div class=\"removed\"><ul>", html);
        Assert.Contains("<div class=\"added\"><table>", html);
        Assert.Contains("<div class=\"unchanged\"><p>Un párrafo que se queda.</p>", html);
    }

    [Fact]
    public void Retouched_titles_lists_and_tables_are_marked_by_words()
    {
        var before = "# Tema\n\n## Datos de partida\n\n- Primer **paso** corto\n- Segundo paso\n\n| Campo | Valor |\n|---|---|\n| Peso | 10 |\n";
        var after = "# Tema\n\n## Datos de entrada\n\n- Primer **paso** largo\n- Segundo paso\n\n| Campo | Valor |\n|---|---|\n| Peso | 12 |\n";
        var (html, added, removedItems, changedOnes) = Diff.Body(before, after);
        Assert.Equal((0, 0, 3), (added, removedItems, changedOnes));
        Assert.Contains("<h2", html);
        Assert.Contains("<del>partida</del>", html);
        Assert.Contains("<ins>entrada</ins>", html);
        Assert.Contains("<strong>paso</strong> <del>corto</del><ins>largo</ins>", html);
        Assert.Contains("<td><del>10</del><ins>12</ins></td>", html);
        Assert.Contains("<section class=\"unchanged-run\">", html);
    }

    [Fact]
    public void Visual_diff_shows_removed_keywords_even_when_body_only_changes_indentation()
    {
        var before = "---\nid: funciones\nkeywords:\n- A & B\n---\n\n# Funcionalidades\n\nTexto.";
        var after = "---\nid: funciones\n---\n\n# Funcionalidades\n\n Texto.";
        var page = Diff.Page("T", before, after, ".", true);
        Assert.Contains("<body class=\"only-changes\">", page);
        Assert.Contains("<strong>Palabras clave</strong> <del>A &amp; B</del>", page);
        Assert.Contains("id=\"source-view\"", page);
    }

    [Fact]
    public void Source_only_changes_explain_why_the_rendered_content_is_unchanged()
    {
        var page = Diff.Page("T", "Texto.", " Texto.", ".", false);
        Assert.Contains("El contenido se ve igual", page);
        Assert.Contains("<body class=\"only-changes\">", page);
    }

    [Fact]
    public void Changes_page_has_the_control_only_if_there_are_changes()
    {
        Assert.Contains("Siguiente cambio", Diff.Page("T", "# T\n\nA.\n", "# T\n\nB.\n", ".", false));
        Assert.DoesNotContain("Siguiente cambio", Diff.Page("T", "# T\n\nA.\n", "# T\n\nA.\n", ".", false));
    }

    [Fact]
    public void Callouts_render_as_in_the_help()
    {
        var (html, _, _, _) = Diff.Body("# Tema\n", "# Tema\n\n> [!NOTE]\n> Texto del aviso.\n");
        Assert.Contains("<div class=\"callout note\"><p class=\"callout-title\">Nota</p>", html);
    }
}

public sealed class ImageWidthTests
{
    [Fact]
    public void Preview_defers_later_images_without_changing_exported_html()
    {
        var root = Path.Combine(Path.GetTempPath(), "preview-images-" + Guid.NewGuid().ToString("N"));
        try
        {
            var project = ProjectTemplate.Create(root, "Prueba", "Guía");
            const string topic = "02-uso/index.md";
            File.WriteAllText(project.Load("guia").FilePath(topic),
                "# Images\n\n![First](../images/ventana.png)\n\n![Second](../images/ventana.png)\n");
            var manual = project.Load("guia");
            var page = manual.Page(topic)!;
            var original = Html.Body(manual, page);
            var preview = Html.PreviewBody(manual, topic).Body;
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(preview, "loading=\"lazy\""));
            Assert.Contains("width=\"", preview);
            Assert.Contains("height=\"", preview);
            Assert.Equal(original, Html.Body(manual, page));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("width=60%", null)]
    [InlineData("Main window {width=60%}", "Main window")]
    public void The_wide_title_sets_the_width_in_the_help_and_in_the_pdf(string title, string? tooltip)
    {
        var root = Path.Combine(Path.GetTempPath(), "width-" + Guid.NewGuid().ToString("N"));
        try
        {
            var p = ProjectTemplate.Create(root, "Prueba", "Guía");
            var f = p.Load("guia").FilePath("02-uso/index.md");
            File.WriteAllText(f, File.ReadAllText(f).Replace("(../images/ventana.png)\n", $"(../images/ventana.png \"{title}\")\n"));
            var m = p.Load("guia");
            var html = Html.Body(m, m.Page("02-uso/index.md")!);
            Assert.Contains("style=\"width:60%\"", html);
            if (tooltip == null) Assert.DoesNotContain("title=", html);
            else Assert.Contains($"title=\"{tooltip}\"", html);
            Assert.DoesNotContain("{width=", html);
            Assert.Contains("width: 60%", Typst.Generate(m, "/template/manual.typ", "/data.json"));
            // the tree is left as it was: a second pass gives the same
            Assert.Equal(html, Html.Body(m, m.Page("02-uso/index.md")!));
        }
        finally { Directory.Delete(root, true); }
    }
}
