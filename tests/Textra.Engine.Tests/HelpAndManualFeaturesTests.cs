using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

/// <summary>What the manuals migrated from Help &amp; Manual need: conditions, shared chapters, anchors, merged cells, keyword index.</summary>
public sealed class HelpAndManualFeaturesTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "hm-" + Guid.NewGuid().ToString("N")
    );
    private readonly Project _project;

    public HelpAndManualFeaturesTests()
    {
        _project = ProjectTemplate.Create(_root, "Prueba", "Guía");
        TestCulture.SetSpanish();
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    private string Docs => Path.Combine(_root, "manuals", "guia", "docs");

    private void Write(string path, string text)
    {
        var f = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, text);
    }

    private void Topic(string path, string text) => Write("manuals/guia/docs/" + path, text);

    private Manual Load(params string[] conditions)
    {
        var yml = Path.Combine(_root, "manuals", "guia", "manual.yml");
        var config = Manual.ReadConfig(_project, "guia");
        config.Conditions = [.. conditions];
        File.WriteAllText(yml, Yaml.Write(config));
        return Project.Open(_root).Load("guia");
    }

    private static string Html(Manual m, string path) =>
        Engine.Html.Body(m, m.Page(path)!, site: true);

    [Fact]
    public void Else_not_inline_and_nested_conditions()
    {
        Topic(
            "03-condiciones.md",
            """
            # Condiciones

            <!-- if: pda -->

            Solo PDA.

            <!-- else -->

            Sin PDA.

            <!-- end if -->

            <!-- if not: pda, movil -->

            Ni PDA ni móvil.

            <!-- end if -->

            Pulse <!-- if: pda -->el botón táctil<!-- else -->el botón Aceptar<!-- end if --> para seguir.

            - Primero
            - <!-- if: pda -->Paso de PDA<!-- end if -->
            - Último
              <!-- if: pda -->

              Detalle de PDA.

              <!-- end if -->
            """
        );
        var with = Load("pda");
        var html = Html(with, "03-condiciones.md");
        Assert.Contains("Solo PDA.", html);
        Assert.DoesNotContain("Sin PDA.", html);
        Assert.DoesNotContain("Ni PDA ni móvil.", html);
        Assert.Contains("Pulse el botón táctil para seguir.", html);
        Assert.Contains("Paso de PDA", html);
        Assert.Contains("Detalle de PDA.", html);
        Assert.DoesNotContain(with.Check(), p => p.Kind == ProblemKinds.Condition);

        var without = Load();
        html = Html(without, "03-condiciones.md");
        Assert.DoesNotContain("Solo PDA.", html);
        Assert.Contains("Sin PDA.", html);
        Assert.Contains("Ni PDA ni móvil.", html);
        Assert.Contains("Pulse el botón Aceptar para seguir.", html);
        Assert.DoesNotContain("Paso de PDA", html);
        Assert.DoesNotContain("Detalle de PDA.", html);
        // the item left empty is not published
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(html, "<li>").Count);
        var typst = Typst.Generate(without, "/t", "/d");
        Assert.Contains("el botón Aceptar", typst);
        Assert.DoesNotContain("táctil", typst);
    }

    [Fact]
    public void Typed_variables_and_conditions_on_their_values()
    {
        Write(
            "project.yml",
            """
            name: Prueba
            variables:
              producto: SAMPLE
              plataforma:
                type: choice
                options: [pda, web, escritorio]
                default: web
                description: Dónde se ejecuta la aplicación
              revision:
                type: version
                default: "2.1"
            """
        );
        var project = Project.Open(_root);
        Assert.Equal(VariableType.Text, project.Config.Variables["producto"].Type);
        Assert.Equal("SAMPLE", project.Config.Variables["producto"].Default);
        Assert.Equal(["pda", "web", "escritorio"], project.Config.Variables["plataforma"].Options);
        // written back the same way: a plain text stays a plain value
        var yaml = Yaml.Write(project.Config);
        Assert.Contains("producto: SAMPLE", yaml);
        Assert.Contains("type: choice", yaml);
        Assert.Equal(["pda", "web", "escritorio"], Yaml.Read<ProjectConfig>(yaml).Variables["plataforma"].Options);

        Topic(
            "03-plataforma.md",
            "# Plataforma\n\n<!-- if: plataforma = pda | escritorio -->\n\nCon teclado.\n\n<!-- else -->\n\nEn el navegador.\n\n<!-- end if -->\n\n<!-- if: plataforma = movil -->x<!-- end if -->\n\n<!-- if: color = azul -->y<!-- end if -->\n"
        );
        var web = Load();
        Assert.Equal("web", web.Variables["plataforma"]);
        var html = Html(web, "03-plataforma.md");
        Assert.Contains("En el navegador.", html);
        Assert.DoesNotContain("Con teclado.", html);
        var problems = web.Check().Where(p => p.Kind == ProblemKinds.Condition).Select(p => p.Message).ToList();
        Assert.Contains(problems, p => p.Contains("movil") && p.Contains("pda, web, escritorio"));
        Assert.Contains(problems, p => p.Contains("color"));
        // the manual's value wins over the project's, and a value that does not suit the type is a problem
        var yml = Path.Combine(_root, "manuals", "guia", "manual.yml");
        var config = Manual.ReadConfig(_project, "guia");
        config.Variables = new() { ["plataforma"] = "PDA", ["revision"] = "dos" };
        File.WriteAllText(yml, Yaml.Write(config));
        var pda = Project.Open(_root).Load("guia");
        Assert.Contains("Con teclado.", Html(pda, "03-plataforma.md"));
        Assert.Contains(pda.Check(), p => p.Kind == ProblemKinds.Variable && p.Message.Contains("revision"));
        Assert.DoesNotContain("plataforma", pda.KnownConditions());
    }

    [Fact]
    public void Misplaced_markers_are_problems()
    {
        Topic(
            "03-mal.md",
            "# Mal\n\n<!-- else -->\n\nTexto <!-- if: a -->sin cerrar.\n\n<!-- if: b -->\n\nUno\n\n<!-- else -->\n\nDos\n\n<!-- else -->\n\nTres\n\n<!-- end if -->\n"
        );
        var problems = Load()
            .Check()
            .Where(p => p.Kind == ProblemKinds.Condition)
            .Select(p => p.Message)
            .ToList();
        Assert.Contains("«else» sin bloque condicional.", problems);
        Assert.Contains("Texto condicional sin cerrar en el mismo párrafo.", problems);
        Assert.Contains("El bloque condicional ya tiene un «else».", problems);
    }

    [Fact]
    public void A_topic_with_conditions_and_its_subtopics_are_only_in_that_manual()
    {
        Topic("03-pda/index.md", "---\nconditions: [pda]\n---\n\n# PDA\n");
        Topic("03-pda/01-detalle.md", "# Detalle\n");
        Topic("04-otro.md", "# Otro\n\nVer [PDA](03-pda/index.md).\n");
        var without = Load();
        Assert.True(without.Topic("03-pda/01-detalle.md")!.Excluded);
        Assert.Null(without.Page("03-pda/index.md"));
        Assert.Null(without.Page("03-pda/01-detalle.md"));
        // the link is published as text, with a warning
        Assert.Contains("Ver PDA.", Html(without, "04-otro.md"));
        Assert.Contains(without.Check(), p =>
            p.Kind == ProblemKinds.BrokenLink && p.Severity == Severity.Warning
        );
        Assert.DoesNotContain(without.Check(), p => p.Severity == Severity.Error);
        Assert.DoesNotContain(
            "PDA",
            Engine.Html.Build(without) is var index ? File.ReadAllText(index) : ""
        );

        var with = Load("pda");
        Assert.NotNull(with.Page("03-pda/01-detalle.md"));
        Assert.Contains("href=\"03-pda/index.html\"", Html(with, "04-otro.md"));
        Assert.Contains("pda", with.KnownConditions());
    }

    [Fact]
    public void A_shared_chapter_with_shared_images()
    {
        Write(
            "shared/acciones/index.md",
            "# Acciones de edición\n\nVer el [detalle](01-detalle.md#pasos).\n"
        );
        Write(
            "shared/acciones/01-detalle.md",
            "# Detalle\n\n## Pasos {#pasos}\n\n![Ventana de tiro](../images/tiro.png)\n"
        );
        File.Copy(
            Path.Combine(Docs, "images", "ventana.png"),
            Path.Combine(_root, "shared", "images", "tiro.png")
                .Also(f => Directory.CreateDirectory(Path.GetDirectoryName(f)!))
        );
        Topic("03-acciones.md", "---\ninclude: acciones\n---\n");
        Topic(
            "04-despues.md",
            "# Después\n\nComo en la [figura](../../../shared/images/tiro.png) de [acciones](../../../shared/acciones/index.md).\n"
        );

        var m = Load();
        var head = m.Topics.Single(t => t.Title == "Acciones de edición");
        Assert.Equal("../../../shared/acciones/index.md", head.RelativePath);
        Assert.Equal("03-acciones.md", head.IncludedBy);
        Assert.Equal(1, head.Depth);
        Assert.Equal(
            "_shared/acciones/01-detalle.html",
            m.Topic("../../../shared/acciones/01-detalle.md")!.HtmlPage
        );
        Assert.DoesNotContain(m.Check(), p => p.Severity != Severity.Information);
        Assert.Contains(m.Figures, f => f.Image == "../../../shared/images/tiro.png");

        var index = Engine.Html.Build(m);
        var site = Path.GetDirectoryName(index)!;
        Assert.True(File.Exists(Path.Combine(site, "_shared", "images", "tiro.png")));
        var chapter = File.ReadAllText(Path.Combine(site, "_shared", "acciones", "index.html"));
        Assert.Contains("href=\"01-detalle.html#pasos\"", chapter);
        Assert.Contains("href=\"../../resources/help.css\"", chapter);
        var detail = File.ReadAllText(Path.Combine(site, "_shared", "acciones", "01-detalle.html"));
        Assert.Contains("id=\"pasos\"", detail);
        Assert.Contains("src=\"../images/tiro.png\"", detail);
        var after = File.ReadAllText(Path.Combine(site, "04-despues.html"));
        Assert.Contains("href=\"_shared/acciones/index.html\"", after);
        Assert.Contains("href=\"_shared/acciones/01-detalle.html#fig-tiro\"", after);
        Assert.True(File.Exists(Typst.Build(m)));
    }

    [Fact]
    public void A_missing_shared_chapter_is_an_error()
    {
        Topic("03-acciones.md", "---\ninclude: no-existe\n---\n");
        Assert.Contains(Load().Check(), p =>
            p.Kind == ProblemKinds.Shared && p.Topic == "03-acciones.md"
        );
    }

    [Fact]
    public void Links_to_headings_and_anchors()
    {
        Topic(
            "03-referencias.md",
            "# Documentos de referencia\n\n## Normas {#normas}\n\n| Id | Documento |\n| --- | --- |\n| <a id=\"DR.3\"></a>DR.3 | Markdown |\n\n## Otra sección\n"
        );
        Topic(
            "04-uso.md",
            "# Uso\n\nSegún [DR.3](03-referencias.md#DR.3), las [normas](03-referencias.md#normas) y [otra](03-referencias.md#otra-seccion). Mal: [x](03-referencias.md#no) y [y](#nada).\n"
        );
        var m = Load();
        var broken = m.Check()
            .Where(p => p.Kind == ProblemKinds.BrokenAnchor)
            .Select(p => p.Search)
            .ToList();
        Assert.Equal(["03-referencias.md#no", "#nada"], broken);
        var html = Html(m, "03-referencias.md");
        Assert.Contains("<h2 id=\"normas\">Normas</h2>", html);
        Assert.Contains("<h2 id=\"otra-seccion\">", html);
        Assert.Equal("Documentos de referencia", m.Topic("03-referencias.md")!.Title);
        Assert.Contains("href=\"03-referencias.html#DR.3\"", Html(m, "04-uso.md"));
        var typst = Typst.Generate(m, "/t", "/d");
        Assert.Contains("#metadata(none)<page-03-referencias-md--DR.3>", typst);
        Assert.Contains("#link(<page-03-referencias-md--normas>)", typst);
        Assert.Contains("#link(<page-03-referencias-md--DR.3>)", typst);
        Assert.True(File.Exists(Typst.Build(m)));
    }

    [Fact]
    public void Merged_cells()
    {
        Topic(
            "03-tabla.md",
            "# Tabla\n\n| Grupo | Campo | Uso |\n| --- | --- | --- |\n| Fecha | Tipo | Elige |\n| ^ | Hora | Fija |\n| Nota común | < | < |\n"
        );
        var m = Load();
        var html = Html(m, "03-tabla.md");
        Assert.Contains("<td rowspan=\"2\">Fecha</td>", html);
        Assert.Contains("<td colspan=\"3\">Nota común</td>", html);
        Assert.DoesNotContain(">^<", html);
        var typst = Typst.Generate(m, "/t", "/d");
        Assert.Contains("table.cell(colspan: 1, rowspan: 2)[Fecha]", typst);
        Assert.Contains("table.cell(colspan: 3, rowspan: 1)[Nota común]", typst);
        Assert.True(File.Exists(Typst.Build(m)));
    }

    [Fact]
    public void A_chapter_becomes_shared_and_moves_as_one_topic()
    {
        Topic(
            "02-uso/01-detalle.md",
            "# Detalle\n\nVolver al [uso](index.md) o a la [introducción](../01-introduccion/index.md).\n"
        );
        var m = Load();
        var map = Editing.ShareChapter(m, "02-uso/index.md");
        Assert.Equal("../../../shared/uso/index.md", map["02-uso/index.md"]);
        Assert.True(File.Exists(Path.Combine(_root, "shared", "images", "ventana.png")));
        Assert.True(File.Exists(Path.Combine(Docs, "02-uso.md")));
        Assert.False(Directory.Exists(Path.Combine(Docs, "02-uso")));

        m = Load();
        Assert.Equal(
            [
                "01-introduccion/index.md",
                "01-introduccion/01-objeto.md",
                "../../../shared/uso/index.md",
                "../../../shared/uso/01-detalle.md",
            ],
            m.Topics.Where(t => !t.IsStart).Select(t => t.RelativePath)
        );
        Assert.DoesNotContain(m.Check(), p => p.Severity != Severity.Information);
        // a link from the shared chapter into the manual goes, in each manual that includes it, to its topic of that path
        Assert.Contains(
            "](../../manuals/guia/docs/01-introduccion/index.md)",
            File.ReadAllText(Path.Combine(_root, "shared", "uso", "01-detalle.md"))
        );

        // in the manual, only the chapter as a whole moves; its topics change in shared/
        Assert.Throws<InvalidOperationException>(() =>
            Editing.Rename(m, "../../../shared/uso/01-detalle.md", "Otro")
        );
        Assert.Throws<InvalidOperationException>(() =>
            Editing.NewTopic(m, "../../../shared/uso/index.md", "Nuevo")
        );
        var moved = Editing.Move(m, "../../../shared/uso/index.md", null, 0);
        Assert.Equal("01-uso.md", moved["02-uso.md"]);
        m = Load();
        Assert.Equal("../../../shared/uso/index.md", m.Roots.First(t => !t.IsStart).RelativePath);
        Assert.True(File.Exists(Path.Combine(_root, "shared", "uso", "01-detalle.md")));
        Editing.Delete(m, "../../../shared/uso/index.md");
        Assert.True(File.Exists(Path.Combine(_root, "shared", "uso", "01-detalle.md")));
        Assert.DoesNotContain(Load().Topics, t => t.IsShared);
    }

    [Fact]
    public void A_shared_chapter_is_included_with_conditions_of_this_manual()
    {
        Write("shared/avisos/index.md", "# Avisos\n\nTexto.\n");
        Write("shared/avisos/01-pda.md", "# En la PDA\n");
        var m = Load();
        Assert.Equal([("avisos", "Avisos")], Editing.SharedChapters(m.Project));
        var stub = Editing.IncludeChapter(m, null, "avisos");
        Assert.Contains("include: avisos", File.ReadAllText(m.FilePath(stub)));
        m = Load();
        var chapter = m.Topic("../../../shared/avisos/index.md")!;
        Assert.Equal(stub, m.ConditionsFile(chapter));
        Assert.NotNull(m.Page(chapter.RelativePath));

        // the conditions of the topic that includes it apply to the whole chapter, only in this manual
        File.WriteAllText(m.FilePath(stub), "---\ninclude: avisos\nconditions: [pda]\n---\n");
        m = Load();
        Assert.True(m.Topic("../../../shared/avisos/01-pda.md")!.Excluded);
        Assert.Null(m.Page("../../../shared/avisos/01-pda.md"));
        Assert.Equal(["pda"], m.TopicConditions(m.Topic("../../../shared/avisos/index.md")!));
        Assert.Contains("pda", m.KnownConditions());
        m = Load("pda");
        Assert.False(m.Topic("../../../shared/avisos/01-pda.md")!.Excluded);
        Assert.NotNull(m.Page("../../../shared/avisos/01-pda.md"));
    }

    [Fact]
    public void Chm_project()
    {
        Topic("03-claves.md", "---\nkeywords: [Planes de edición]\n---\n\n# Claves de acción\n");
        var m = Load();
        var project = Chm.Prepare(m, Path.Combine(_root, "out.chm"));
        var work = Path.GetDirectoryName(project)!;
        var hhp = File.ReadAllText(project, System.Text.Encoding.Latin1);
        Assert.Contains("Contents file=toc.hhc", hhp);
        Assert.Contains("03-claves.html", hhp);
        Assert.Contains("images\\ventana.png", hhp);
        var toc = File.ReadAllText(Path.Combine(work, "toc.hhc"), System.Text.Encoding.Latin1);
        Assert.Contains("value=\"Claves de acción\"", toc);
        Assert.Contains(
            "Planes de edición",
            File.ReadAllText(Path.Combine(work, "index.hhk"), System.Text.Encoding.Latin1)
        );
        Assert.Contains("IE=edge", File.ReadAllText(Path.Combine(work, "03-claves.html")));
        if (Chm.Compiler() != null)
            Assert.True(File.Exists(Chm.Build(m)));
    }

    [Fact]
    public void Callouts_that_fold_and_with_their_own_title()
    {
        Topic(
            "03-plegables.md",
            "# Plegables\n\n> [!DETAILS]- Pasos avanzados\n> Primer paso **oculto**.\n>\n> Segundo párrafo.\n\n"
                + "> [!TIP]+ Atajo\n> Pulse F5.\n\n> [!WARNING] Cuidado con la red\n> Sin cable no hay datos.\n\n"
                + "> [!NOTE]\n> Nota normal.\n\n> [!NOTE]x no es un aviso\n"
        );
        var m = Load();
        var html = Html(m, "03-plegables.md");
        Assert.Contains("<details class=\"callout details\"", html);
        Assert.Contains("<summary class=\"callout-title\">Pasos avanzados</summary>", html);
        Assert.Contains("<strong>oculto</strong>", html);
        Assert.Contains("<details class=\"callout tip\" open", html);
        Assert.Contains("<p class=\"callout-title\">Cuidado con la red</p>", html);
        Assert.Contains("<p class=\"callout-title\">Nota</p>", html);
        Assert.DoesNotContain("<p></p>", html);
        Assert.DoesNotContain("[!DETAILS]", html);
        Assert.Contains("[!NOTE]x", html);
        // on paper the sections that fold are open, with their title
        var typst = Typst.Generate(m, "/t", "/d");
        Assert.Contains("#alert(kind: \"details\", title: \"Pasos avanzados\")", typst);
        Assert.Contains("#alert(kind: \"tip\", title: \"Atajo\")", typst);
        Assert.True(File.Exists(Typst.Build(m)));
        // the CHM viewer (Internet Explorer) has no <details>: a script of the page opens and closes them
        var work = Path.GetDirectoryName(Chm.Prepare(m, Path.Combine(_root, "out.chm")))!;
        var page = File.ReadAllText(Path.Combine(work, "03-plegables.html"));
        Assert.Contains("<details class=\"callout details\"", page);
        Assert.Contains("resources/chm.js", page);
        Assert.Contains("getElementsByTagName(\"summary\")", File.ReadAllText(Path.Combine(work, "resources", "chm.js")));
        Assert.Contains("textra-logo.png", page);
    }

    [Fact]
    public void Keyword_index_at_the_end_of_the_pdf()
    {
        Topic("03-claves.md", "---\nkeywords: [Planes de edición, Acciones]\n---\n\n# Claves\n");
        var yml = Path.Combine(_root, "manuals", "guia", "manual.yml");
        File.AppendAllText(yml, "keyword_index: true\n");
        var m = Project.Open(_root).Load("guia");
        var typst = Typst.Generate(m, "/t", "/d");
        Assert.Contains("#metadata(\"Planes de edición\")<manual-keyword>", typst);
        Assert.Contains("Índice alfabético", typst);
        Assert.True(File.Exists(Typst.Build(m)));
    }
}

internal static class TestExtensions
{
    public static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
