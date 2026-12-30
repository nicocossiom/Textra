using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

public sealed class PerformanceOptimizationTests
{
    static string SampleProject() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "test-manual"));

    [Fact]
    public void Manual_lookup_tables_and_caches_match_loaded_topics_and_conditions()
    {
        var project = Project.Open(SampleProject());
        var manual = Manual.Load(project, "guide");

        for (int i = 0; i < manual.Topics.Count; i++)
        {
            var topic = manual.Topics[i];
            Assert.Same(topic, manual.Topic(topic.RelativePath));
            Assert.Equal(i, manual.TopicIndex(topic.RelativePath));
            var page = manual.Page(topic.RelativePath);
            Assert.NotNull(page);
            Assert.Equal(topic.Title, manual.Topics[i].Title);
        }

        Assert.Null(manual.Topic("does/not/exist.md"));
        Assert.Equal(-1, manual.TopicIndex("does/not/exist.md"));

        var cond1 = manual.KnownConditions();
        var cond2 = manual.KnownConditions();
        Assert.Equal(cond1, cond2);
    }

    [Fact]
    public void Diagrams_draw_cache_returns_consistent_svg_and_errors_for_normal_and_flat_modes()
    {
        const string source = "flowchart LR\n  A[Start] --> B[End]\n";
        var (svg1, err1) = Diagrams.Draw(source, flat: false);
        var (svg2, err2) = Diagrams.Draw(source, flat: false);
        Assert.Null(err1);
        Assert.Equal(svg1, svg2);
        Assert.Contains("<svg", svg1);

        var (flat1, ferr1) = Diagrams.Draw(source, flat: true);
        var (flat2, ferr2) = Diagrams.Draw(source, flat: true);
        Assert.Null(ferr1);
        Assert.Equal(flat1, flat2);
        Assert.Contains("<svg", flat1);

        var (bad1, berr1) = Diagrams.Draw("not-a-valid-diagram %%%", flat: false);
        var (bad2, berr2) = Diagrams.Draw("not-a-valid-diagram %%%", flat: false);
        Assert.Equal(bad1, bad2);
        Assert.Equal(berr1, berr2);
    }

    [Fact]
    public void Fixes_detect_numbering_restart_matches_expected_edge_cases()
    {
        const string restarted = """
            # Steps

            1. First step.
            2. Second step.

            A note between steps.

            1. Third step that restarted.
            """;
        var detected = Fixes.Detect("topic.md", restarted).Where(p => p.Kind == ProblemKinds.Numbering).ToList();
        Assert.Single(detected);
        Assert.Equal(7, detected[0].Line);
        Assert.True(Fixes.FromText.TryGetValue(ProblemKinds.Numbering, out var fixer));
        var fixedText = fixer!.Apply(restarted);
        Assert.DoesNotContain(Fixes.Detect("topic.md", fixedText), p => p.Kind == ProblemKinds.Numbering);

        const string newSection = """
            # Section A

            1. First.
            2. Second.

            ## Section B

            1. Fresh list under new heading.
            """;
        Assert.DoesNotContain(Fixes.Detect("topic.md", newSection), p => p.Kind == ProblemKinds.Numbering);

        const string introducedByColon = """
            1. First.
            2. Second.

            New procedure:

            1. Starts at one.
            """;
        Assert.DoesNotContain(Fixes.Detect("topic.md", introducedByColon), p => p.Kind == ProblemKinds.Numbering);
    }

    [Fact]
    public void Html_build_incremental_preview_skips_unchanged_writes_and_updates_changed_pages()
    {
        using var temp = new TempCopy();
        var projectDir = Path.Combine(temp.Root, "project");
        CopyDir(SampleProject(), projectDir);

        var project = Project.Open(projectDir);
        var manual = Manual.Load(project, "guide");
        var output = Path.Combine(temp.Root, "html-out");

        Html.Build(manual, output, preview: true);
        var topicA = manual.Topics[0];
        var topicB = manual.Topics[1];
        var htmlA = Path.Combine(output, topicA.HtmlPage);
        var htmlB = Path.Combine(output, topicB.HtmlPage);
        Assert.True(File.Exists(htmlA));
        Assert.True(File.Exists(htmlB));

        var mtimeA = File.GetLastWriteTimeUtc(htmlA);
        var mtimeB = File.GetLastWriteTimeUtc(htmlB);
        System.Threading.Thread.Sleep(25);

        // Repeat preview build with no changes: timestamps must remain untouched.
        Html.Build(manual, output, preview: true);
        Assert.Equal(mtimeA, File.GetLastWriteTimeUtc(htmlA));
        Assert.Equal(mtimeB, File.GetLastWriteTimeUtc(htmlB));

        // Edit only topicB, reload, and rebuild: htmlB must update while htmlA stays untouched.
        System.Threading.Thread.Sleep(25);
        File.AppendAllText(Path.Combine(project.ManualsFolder, manual.Name, "docs", topicB.RelativePath), "\n\nIncremental preview marker.\n");
        var reloaded = Manual.Load(project, "guide");
        Html.Build(reloaded, output, preview: true);
        Assert.Equal(mtimeA, File.GetLastWriteTimeUtc(htmlA));
        Assert.NotEqual(mtimeB, File.GetLastWriteTimeUtc(htmlB));
        Assert.Contains("Incremental preview marker.", File.ReadAllText(htmlB));
    }

    [Fact]
    public async Task Git_native_local_reads_match_git_cli_for_tags_graph_merge_base_remote_and_changes()
    {
        using var temp = new TempCopy();
        var remote = Directory.CreateDirectory(Path.Combine(temp.Root, "remote.git")).FullName;
        var local = Directory.CreateDirectory(Path.Combine(temp.Root, "local")).FullName;
        Task<string> Run(string dir, params string[] args) => Git.Execute(dir, args);

        await Run(remote, "init", "--bare", "-q", "-b", "main");
        await Run(local, "init", "-q", "-b", "main");
        await Run(local, "config", "user.name", "Tester");
        await Run(local, "config", "user.email", "tester@example.org");
        await Run(local, "remote", "add", "origin", remote);

        File.WriteAllText(Path.Combine(local, "a.md"), "# A\n\nInitial.\n");
        await Run(local, "add", ".");
        await Run(local, "commit", "-qm", "Initial commit");
        await Run(local, "push", "-qu", "origin", "main");
        await Run(local, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
        await Run(local, "tag", "-a", "m/v1.0", "-m", "Release 1.0");
        var baseCommit = await Run(local, "rev-parse", "HEAD");

        await Run(local, "checkout", "-qb", "feature/perf");
        File.WriteAllText(Path.Combine(local, "b.md"), "# B\n\nFeature.\n");
        await Run(local, "add", "b.md");
        await Run(local, "commit", "-qm", "Add B");
        var featureCommit = await Run(local, "rev-parse", "HEAD");
        await Run(local, "tag", "m/v1.1");

        File.WriteAllText(Path.Combine(local, "a.md"), "# A\n\nStaged change.\n");
        await Run(local, "add", "a.md");
        File.WriteAllText(Path.Combine(local, "untracked.md"), "# Untracked\n");

        var git = new Git(local);
        Assert.Equal(remote, await git.RemoteUrl());
        Assert.Equal("main", await git.MainBranch());
        Assert.True(await git.HasStaged());
        Assert.Equal(baseCommit, await git.MergeBase("main", "feature/perf"));

        var tags = await git.Tags();
        Assert.Contains(tags, t => t.Name == "m/v1.0");
        Assert.Contains(tags, t => t.Name == "m/v1.1");

        var graph = await git.Graph(20);
        Assert.Contains(graph, n => n.Id == featureCommit && n.Note == "Add B" && n.Parents.Contains(baseCommit));
        Assert.Contains(graph, n => n.Id == baseCommit && n.Note == "Initial commit");

        var changes = await git.ChangesBetween("m/v1.0", null);
        Assert.Contains(changes, c => c.Path == "a.md" && c.Status == 'M');
        Assert.Contains(changes, c => c.Path == "b.md" && c.Status == 'A');
        Assert.Contains(changes, c => c.Path == "untracked.md" && c.Status == 'A');
    }

    static void CopyDir(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.EnumerateDirectories(source))
            CopyDir(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }
}
