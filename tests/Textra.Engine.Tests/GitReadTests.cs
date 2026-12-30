using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

public sealed class GitReadTests
{
    [Fact]
    public async Task Reads_match_git_for_a_nested_project_with_partial_staging_and_renames()
    {
        using var temp = new TempCopy();
        var root = Directory.CreateDirectory(Path.Combine(temp.Root, "local")).FullName;
        var project = Directory.CreateDirectory(Path.Combine(root, "docs")).FullName;
        var git = new Git(project);
        Task<string> Run(params string[] args) => Git.Execute(root, args);
        void Write(string file, string text) => File.WriteAllText(Path.Combine(root, file), text);
        await Run("init", "-q", "-b", "main");
        await Run("config", "user.name", "Author");
        await Run("config", "user.email", "author@example.org");
        Write("docs/topic.md", "one\ntwo\n");
        Write("docs/old.md", "old\n");
        Write("outside.md", "unchanged\n");
        await Run("add", ".");
        await Run("commit", "-qm", "Initial");
        var first = await Run("rev-parse", "HEAD");
        Assert.Equal(first, await git.Head());
        Assert.Equal("main", await git.Branch());
        Assert.Equal("main", Assert.Single(await git.Branches()));
        Assert.Equal(3, (await git.VersionChanges(first)).Count);
        Write("docs/topic.md", "edited\ntwo\n");
        await Run("commit", "-qam", "Edited");
        var tip = await Run("rev-parse", "HEAD");
        Assert.Equal("docs/topic.md", Assert.Single(await git.VersionChanges(tip)).Path);
        Assert.Equal("Edited", (await git.VersionOf(tip))?.Note);
        Assert.Equal((await Run("log", "--format=%H", "--", "docs")).Split('\n'),
            (await git.History(null)).Select(c => c.Id));
        Assert.Equal(tip, (await git.LastChange("topic.md"))?.Id);
        Assert.Equal(await Run("show", "HEAD^:docs/topic.md"), await git.Content("HEAD^", "topic.md"));
        var files = await git.Contents("HEAD", ["docs/topic.md", "docs/missing.md"]);
        Assert.Equal(await Git.Execute(root, null, false, "show", "HEAD:docs/topic.md"), Assert.Single(files).Value);

        await Run("mv", "docs/old.md", "docs/new name.md");
        Write("docs/topic.md", "staged\ntwo\n");
        await Run("add", "docs/topic.md");
        Write("docs/topic.md", "unstaged\ntwo\n");
        Write("docs/extra.md", "new\n");
        Write("outside.md", "ignored by scope\n");
        var porcelain = await Git.Execute(project, null, false, "status", "--porcelain=v2", "-z",
            "--untracked-files=all", "--", ".");
        var expected = Git.ReadStatus(porcelain).Changes;
        Assert.Equal(expected, await git.ChangeList());
        Assert.Equal(expected, (await git.Snapshot())!.Changes);
        await Run("checkout", "--detach", "-q");
        Assert.Equal("", await git.Branch());
        Assert.Equal("", (await git.Snapshot())!.Branch);
    }
}
