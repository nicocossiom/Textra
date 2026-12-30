using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

/// <summary>Who last changed each line of a topic: reading git blame, and lines not committed yet.</summary>
public sealed class GitBlameTests
{
    private const string A = "1111111111111111111111111111111111111111";
    private const string Z = "0000000000000000000000000000000000000000";

    [Fact]
    public void Reads_porcelain_with_headers_only_the_first_time()
    {
        var porcelain = string.Join('\n',
            $"{A} 1 1 2", "author Ana", "author-mail <ana@example.com>", "author-time 1700000000", "author-tz +0100",
            "committer Ana", "committer-time 1700000000", "committer-tz +0100", "summary Primera versión", "filename a.md", "\t# Título",
            $"{A} 2 2", "\t",
            $"{Z} 3 3 1", "author Not Committed Yet", "author-time 1800000000", "author-tz +0000", "summary Version of a.md from a.md",
            "previous " + A + " a.md", "filename a.md", "\tNuevo.",
            $"{A} 4 4 1", "\tFin.", "");
        var b = Git.ReadBlame(porcelain);
        Assert.Equal(2, b.Commits.Count);
        Assert.Equal([0, 0, 1, 0], b.Lines);
        Assert.Equal(("Ana", "Primera versión", false), (b.Commits[0].Author, b.Commits[0].Summary, b.Commits[0].Uncommitted));
        Assert.Equal(TimeSpan.FromHours(1), b.Commits[0].Date.Offset);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), b.Commits[0].Date);
        Assert.True(b.Commits[1].Uncommitted);
    }

    [Fact]
    public void Reads_line_porcelain_and_crlf()
    {
        var group = (string line) => new[] { $"{A} {line} {line}", "author Luis", "author-time 1700000000", "author-tz -0230", "summary Cambio", "filename a.md", "\tx" };
        var b = Git.ReadBlame(string.Join("\r\n", group("1").Concat(group("2"))));
        Assert.Single(b.Commits);
        Assert.Equal([0, 0], b.Lines);
        Assert.Equal(-new TimeSpan(2, 30, 0), b.Commits[0].Date.Offset);
    }

    [Fact]
    public async Task Blames_a_topic_with_committed_changed_and_untracked_lines()
    {
        using var c = new TempCopy();
        var root = c.Root;
        await Git.Execute(root, "init", "-q", "-b", "main");
        await Git.Execute(root, "config", "user.name", "Prueba");
        await Git.Execute(root, "config", "user.email", "prueba@example.com");
        var file = Path.Combine(root, "tema.md");
        File.WriteAllText(file, "# Tema\n\nUno.\n\nDos.\n");
        await Git.Execute(root, "add", "-A");
        await Git.Execute(root, "commit", "-q", "-m", "Primera versión", "-m", "Con un párrafo de explicación.");
        var git = new Git(root);

        var b = await git.Blame(file);
        Assert.Equal(5, b.Lines.Count);
        var first = Assert.Single(b.Commits);
        Assert.Equal(("Prueba", "Primera versión"), (first.Author, first.Summary));
        Assert.Equal("Primera versión\n\nCon un párrafo de explicación.", first.Message?.Replace("\r", ""));

        File.WriteAllText(file, "# Tema\n\nUno cambiado.\n\nDos.\n");
        b = await git.Blame(file);
        Assert.True(b.Commits[b.Lines[2]].Uncommitted);
        Assert.False(b.Commits[b.Lines[4]].Uncommitted);

        var fresh = Path.Combine(root, "nuevo.md");
        File.WriteAllText(fresh, "# Nuevo\n\nTexto.\n");
        b = await git.Blame(fresh);
        Assert.Equal(3, b.Lines.Count);
        Assert.All(b.Lines, i => Assert.True(b.Commits[i].Uncommitted));
    }
}
