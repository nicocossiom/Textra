using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

public sealed class DiagramsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "diagrams-" + Guid.NewGuid().ToString("N"));
    private readonly Project _p;

    private const string Topic = """
        # Uso de la aplicación

        El alta sigue la [figura](#fig-flujo-de-alta).

        ![Ventana principal de la aplicación.](../images/ventana.png)

        ```mermaid Flujo de alta
        flowchart LR
          A[Inicio de sesión] --> B{¿Usuario válido?}
          B -->|Sí| C[Pantalla principal]
          B -->|No| D[Mensaje de error]
        ```

        ```mermaid
        sequenceDiagram
          Usuario->>Editor: Guardar
        ```

        ```mermaid
        flowchart LR
          A --> B
          B -->>
        ```

        """;

    public DiagramsTests()
    {
        _p = ProjectTemplate.Create(_root, "Prueba", "Guía");
        File.WriteAllText(_p.Load("guia").FilePath("02-uso/index.md"), Topic);
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void A_diagram_with_a_caption_is_a_numbered_figure_after_the_image()
    {
        var m = _p.Load("guia");
        Assert.Equal(2, m.Figures.Count);
        var f = m.Figures[1];
        Assert.Equal((2, "fig-flujo-de-alta", "Flujo de alta"), (f.Number, f.Anchor, f.Caption));
        Assert.Same(f, m.ReferencedFigure("02-uso/index.md", "#fig-flujo-de-alta"));
        Assert.Same(f, m.ReferencedFigure("01-introduccion/index.md", "../02-uso/index.md#fig-flujo-de-alta"));
    }

    [Fact]
    public void Help_has_the_svg_the_caption_and_the_numbered_reference()
    {
        var m = _p.Load("guia");
        var html = Html.Body(m, m.Page("02-uso/index.md")!);
        Assert.Contains("<figure class=\"figure diagram\" id=\"fig-flujo-de-alta\">", html);
        Assert.Contains("<b>Figura 2:</b> Flujo de alta</figcaption>", html);
        Assert.Contains(">Figura 2</a>", html);
        // the diagram without a caption has no number; the wrong one shows its message
        Assert.Equal(2, html.Split("<svg").Length - 1);
        Assert.Contains("Diagrama con errores", html);
        Assert.DoesNotContain("```", html);
    }

    [Fact]
    public void A_badly_written_diagram_is_a_problem_on_its_line()
    {
        var problem = Assert.Single(_p.Load("guia").Check(), x => x.Kind == ProblemKinds.Diagram);
        Assert.Equal(Severity.Error, problem.Severity);
        // "B -->>" is line 21 of the topic (from 0)
        Assert.Equal(21, problem.Line);
        Assert.Equal("B -->>", problem.Search);
    }

    [Fact]
    public void A_reference_to_a_missing_diagram_is_a_problem()
    {
        File.AppendAllText(_p.Load("guia").FilePath("02-uso/index.md"), "Véase la [figura](#fig-no-existe).\n");
        Assert.Contains(_p.Load("guia").Check(), x => x.Kind == ProblemKinds.BadReference && x.Search == "#fig-no-existe");
    }

    [Fact]
    public void The_pdf_svg_has_no_variables_or_blends()
    {
        var (svg, error) = Diagrams.Draw("flowchart LR\n  A[Uno] --> B[Dos]\n  subgraph G\n    B\n  end", flat: true);
        Assert.Null(error);
        Assert.DoesNotContain("var(", svg);
        Assert.DoesNotContain("color-mix(", svg);
        Assert.DoesNotContain("filter", svg);
        Assert.Contains("font-size=\"14px\"", svg);
    }

    [Fact]
    public void The_pdf_is_generated_with_the_diagrams()
    {
        var m = _p.Load("guia");
        var typ = Typst.Generate(m, "/template/manual.typ", "/data.json");
        Assert.Contains("format: \"svg\"", typ);
        Assert.Contains("<fig-flujo-de-alta>", typ);
        Assert.Contains("#ref(<fig-flujo-de-alta>)", typ);
        Assert.DoesNotContain("var(--", typ);
        var pdf = Typst.Build(m);
        Assert.True(new FileInfo(pdf).Length > 1000);
    }
}
