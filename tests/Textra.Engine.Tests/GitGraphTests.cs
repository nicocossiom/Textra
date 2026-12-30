using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

/// <summary>The commit graph and its lanes, labels, comparing two versions and the last change of a file.</summary>
public sealed class GitGraphTests
{
    private static GraphCommit C(string id, params string[] parents) => new(id, parents, "a", DateTimeOffset.UnixEpoch, id, []);

    [Fact]
    public void A_merge_takes_a_lane_of_its_own_until_it_joins()
    {
        // m merges b into main; b and c both come from a
        var rows = GitGraph.Lay([C("m", "c", "b"), C("c", "a"), C("b", "a"), C("a")]);
        Assert.Equal([0, 0, 1, 0], rows.Select(r => r.Lane));
        Assert.NotEqual(rows[0].Color, rows[2].Color);
        Assert.Equal(rows[0].Color, rows[1].Color);
        // the merge opens two lines; b's goes back to main's lane on its way to a
        Assert.Contains(rows[0].Lines, l => !l.Top && l.From == 0 && l.To == 1);
        Assert.Contains(rows[1].Lines, l => l is { Top: false, From: 1, To: 1 });
        Assert.Contains(rows[2].Lines, l => l is { Top: false, From: 1, To: 0 });
        Assert.Contains(rows[2].Lines, l => l is { Top: true, From: 0, To: 0 });
        Assert.Equal(2, rows.Max(r => r.Width));
        Assert.Equal(1, rows[3].Width);
    }

    [Fact]
    public void Main_keeps_its_lane_and_colour_when_the_branch_comes_first()
    {
        var rows = GitGraph.Lay([C("m", "c", "b"), C("b", "a"), C("c", "a"), C("a")]);
        Assert.Equal([0, 1, 0, 0], rows.Select(r => r.Lane));
        Assert.Equal(rows[0].Color, rows[3].Color);
        Assert.Contains(rows[2].Lines, l => l is { Top: false, From: 1, To: 0 });
    }

    [Fact]
    public void Two_tips_side_by_side()
    {
        var rows = GitGraph.Lay([C("x", "a"), C("y", "a"), C("a")]);
        Assert.Equal([0, 1, 0], rows.Select(r => r.Lane));
        Assert.Contains(rows[1].Lines, l => l is { Top: true, From: 0, To: 0 });
        Assert.Contains(rows[1].Lines, l => l is { Top: false, From: 1, To: 0 });
        Assert.Single(rows[2].Lines);
    }

    [Fact]
    public void Reads_the_labels_of_a_commit()
    {
        Assert.Equal(
            [new("main", GitRefKind.Head), new("origin/main", GitRefKind.Remote), new("feature/x", GitRefKind.Local), new("manual/v1.2", GitRefKind.Tag)],
            GitGraph.ReadRefs("HEAD -> main, origin/main, origin/HEAD, feature/x, tag: manual/v1.2"));
    }

    private static async Task G(string folder, params string[] a) => await Git.Execute(folder, ["-c", "user.name=Prueba", "-c", "user.email=prueba@example.invalid", .. a]);

    [Fact]
    public async Task Graph_comparing_and_the_last_change_on_a_repository()
    {
        var root = Path.Combine(Path.GetTempPath(), "graph-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await Git.Execute(root, "init", "-q", "-b", "main");
            void W(string file, string text) => File.WriteAllText(Path.Combine(root, file), text);
            W("uno.md", "# Uno\n");
            W("dos.md", "# Dos\n");
            await G(root, "add", "-A");
            await G(root, "commit", "-qm", "Inicio");
            await G(root, "tag", "-a", "manual/v1.0", "-m", "Edición 1.0");
            await G(root, "switch", "-qc", "feature/b");
            W("dos.md", "# Dos\n\nCambio en la rama.\n");
            await G(root, "commit", "-qam", "En la rama");
            await G(root, "switch", "-q", "main");
            W("tres.md", "# Tres\n");
            await G(root, "add", "-A");
            await G(root, "commit", "-qm", "En main");
            await G(root, "merge", "-q", "--no-ff", "--no-edit", "feature/b");

            var git = new Git(root);
            var graph = await git.Graph();
            Assert.Equal(4, graph.Count);
            Assert.True(graph[0].IsMerge);
            Assert.Contains(new GitRef("main", GitRefKind.Head), graph[0].Refs);
            Assert.Contains(graph, c => c.Note == "En la rama" && c.Refs.Contains(new GitRef("feature/b", GitRefKind.Local)));
            Assert.Contains(new GitRef("manual/v1.0", GitRefKind.Tag), graph[^1].Refs);
            var rows = GitGraph.Lay(graph);
            Assert.Equal(2, rows.Max(r => r.Width));

            Assert.Equal("manual/v1.0", Assert.Single(await git.Tags("refs/tags/manual/v*")).Name);

            // since the edition: what the branch and main brought
            var since = await git.ChangesBetween("manual/v1.0", "main");
            Assert.Equal([('M', "dos.md"), ('A', "tres.md")], since.Select(c => (c.Status, c.Path)).OrderBy(x => x.Path));
            // and against the working copy, with a file not tracked yet
            W("uno.md", "# Uno cambiado\n");
            W("cuatro.md", "# Cuatro\n");
            var now = await git.ChangesBetween("manual/v1.0", null);
            Assert.Equal(["cuatro.md", "dos.md", "tres.md", "uno.md"], now.Select(c => c.Path).Order(StringComparer.Ordinal));
            Assert.Equal([('M', "uno.md")], (await git.ChangesBetween("HEAD", null, "uno.md")).Select(c => (c.Status, c.Path)));

            // a branch against main from where they parted
            await G(root, "switch", "-qc", "feature/c");
            await G(root, "add", "-A");
            await G(root, "commit", "-qm", "En otra rama");
            var fork = await git.MergeBase("main", "feature/c");
            Assert.Equal(await Git.Execute(root, "rev-parse", "main"), fork);
            Assert.Equal(["cuatro.md", "uno.md"], (await git.ChangesBetween(fork!, "feature/c")).Select(c => c.Path).Order(StringComparer.Ordinal));

            var last = await git.LastChange(Path.Combine(root, "dos.md"));
            Assert.Equal(("En la rama", "Prueba"), (last!.Note, last.Author));
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }
}
