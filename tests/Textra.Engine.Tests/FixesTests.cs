using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

public class FixesTests
{
    [Theory]
    [InlineData("**X (**a) and **X (**b)", 1, "**X (**a) and **X** (b)")]
    [InlineData("**First**\n\n**Second**", 1, "**First**\n\n### Second")]
    [InlineData("1. A\n\nText\n\n1. B\n2. C\n\nText\n\n1. D", 0, "1. A\n\nText\n\n2. B\n3. C\n\nText\n\n1. D")]
    public void Single_fix_leaves_other_occurrences_untouched(string body, int index, string expected)
    {
        var problem = Fixes.Detect("topic.md", body).ElementAt(index);
        Assert.Equal(expected, Fixes.ApplyOne(problem, body));
        Assert.NotEqual(expected, Fixes.FromText[problem.Kind].Apply(body));
        Assert.Equal("\n" + body, Fixes.ApplyOne(problem, "\n" + body));
    }

    [Fact]
    public void Closes_bold_before_the_parenthesis() =>
        Assert.Equal("Los **Armored Vehicles** (vehículos) y **normal**.", Fixes.FromText[ProblemKinds.Emphasis].Apply("Los **Armored Vehicles (**vehículos) y **normal**."));

    /// <summary>A parenthesis closed by a loose bold loses that bold.</summary>
    [Fact]
    public void Removes_the_bold_from_the_closing_parenthesis() =>
        Assert.Equal("- **Database Integrity Analyzer** ([Analizador](04-analizador.md)) revisa la base.",
            Fixes.FromText[ProblemKinds.Emphasis].Apply("- **Database Integrity Analyzer (**[Analizador](04-analizador.md)**)** revisa la base."));

    [Fact]
    public void Turns_loose_bold_into_a_subsection() =>
        Assert.Equal("Texto.\n\n### Paso previo\n\nMás **negrita** dentro.\n", Fixes.FromText[ProblemKinds.FakeTitle].Apply("Texto.\n\n**Paso previo**\n\nMás **negrita** dentro.\n"));

    [Fact]
    public void Continues_numbering_split_by_paragraphs()
    {
        var before = "# T\n\n1. a\n2. b\n\nExplicación.\n\n1. c\n2. d\n\n## Otro\n\n1. e\n";
        Assert.Equal("# T\n\n1. a\n2. b\n\nExplicación.\n\n3. c\n4. d\n\n## Otro\n\n1. e\n", Fixes.FromText[ProblemKinds.Numbering].Apply(before));
    }

    /// <summary>"1. 1. 1." shows as 1, 2, 3: continuing writes the numbers that will show.</summary>
    [Fact]
    public void Continues_a_list_with_all_items_at_1()
    {
        var before = "1. a\n2. b\n\nExplicación.\n\n1. c\n1. d\n1. e\n";
        Assert.Equal("1. a\n2. b\n\nExplicación.\n\n3. c\n4. d\n5. e\n", Fixes.FromText[ProblemKinds.Numbering].Apply(before));
    }

    /// <summary>A new list, introduced with ":" or after a bold line, is not the continuation of the previous one.</summary>
    [Theory]
    [InlineData("1. a\n2. b\n\nLos pasos son:\n\n1. c\n1. d\n")]
    [InlineData("1. a\n1. b\n\n**Relación con [otro](otro.md)**\n\nLa forma de trabajo es:\n\n1. c\n1. d\n1. e\n1. f\n")]
    [InlineData("1. a\n2. b\n\n**Otro paso**\n\n1. c\n")]
    public void Does_not_touch_a_new_list(string text)
    {
        Assert.Equal(text, Fixes.FromText[ProblemKinds.Numbering].Apply(text));
        Assert.DoesNotContain(Fixes.Detect("t", text), p => p.Kind == ProblemKinds.Numbering);
    }

    [Fact]
    public void Sets_caption_and_changes_targets()
    {
        Assert.Equal("![El pie](../images/a.png)", Fixes.SetCaption("![](../images/a.png)", "../images/a.png", "El pie"));
        Assert.Equal("[x](nuevo.md#a) [y](otro.md)", Fixes.ChangeTarget("[x](viejo.md#a) [y](otro.md)", "viejo.md", "nuevo.md"));
    }
}
