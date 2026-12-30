using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

public class StudioGuideTests
{
    [Theory]
    [InlineData("es")]
    [InlineData("en")]
    public void GuideRendersAndSupportsScopes(string language)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var p = StudioGuide.Create(temp.FullName, language);
            var m = p.Load(p.ManualNames().Single());
            Assert.Equal(4, m.Topics.Count);
            Assert.Equal(language, m.Config.Language);
            Assert.DoesNotContain(m.Check(), x => x.Severity == Severity.Error);
            Assert.True(File.Exists(Html.Build(m)));
            Assert.True(File.Exists(Typst.Build(m)));
            var chapter = Manual.Load(p, m.Name, scope: "01-write/index.md", descendants: true);
            Assert.Equal(2, chapter.Pages.Count);
            Assert.True(File.Exists(Html.Build(chapter)));
            var topic = Manual.Load(p, m.Name, scope: "01-write/01-reuse.md");
            Assert.Single(topic.Pages);
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(Html.Build(Manual.Load(p, m.Name, scope: "02-deliver.md")))!,
                "images", "workspace.svg")));
            Assert.True(File.Exists(Html.Build(topic)));
            Assert.True(File.Exists(Typst.Build(topic)));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void MarkdownFolderKeepsLinksAndOriginalFiles()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var folder = temp.CreateSubdirectory("source").FullName;
            Text.Write(Path.Combine(folder, "index.md"), "# Start\n\n[Topic](part/task.md)");
            Text.Write(Path.Combine(folder, "part", "task.md"), "# Task\n\n[Back](../index.md)");
            var m = Transfer.Markdown(Path.Combine(temp.FullName, "stage"), folder, "Guide", "en");
            Assert.DoesNotContain(m.Check(), x => x.Severity == Severity.Error);
            Assert.Contains("part/task.md", Text.Read(Path.Combine(folder, "index.md")));
            var chapter = Path.Combine(temp.FullName, "chapter");
            Transfer.StageChapter(m, m, chapter);
            Assert.NotEmpty(Transfer.Files(chapter));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void StagingSharedContentRejectsDifferentFilesWithTheSameName()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var a = StudioGuide.Create(Path.Combine(temp.FullName, "a"), "en");
            var b = StudioGuide.Create(Path.Combine(temp.FullName, "b"), "es");
            var stage = Path.Combine(temp.FullName, "stage");
            var manual = a.Load(a.ManualNames().Single());
            var file = Path.Combine(b.SharedFolder, "practice.md");
            var before = Text.Read(file);
            Assert.Throws<IOException>(() => Transfer.StageShared(manual, b, stage));
            Assert.Equal(before, Text.Read(file));
            File.Delete(file);
            Transfer.StageShared(manual, b, stage);
            Assert.True(File.Exists(Path.Combine(stage, "shared", "practice.md")));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void ValidationSettingsProtectStructuralErrorsAndLimitExceptions()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var p = StudioGuide.Create(temp.FullName, "en");
            var m = p.Load(p.ManualNames().Single());
            var rules = new ValidationPolicy();
            rules.Levels[ProblemKinds.MissingCaption] = "error";
            rules.Levels[ProblemKinds.BrokenLink] = "off";
            var caption = new Problem(Severity.Warning, ProblemKinds.MissingCaption, "index.md", 3, "Caption", "a.png");
            var broken = new Problem(Severity.Error, ProblemKinds.BrokenLink, "index.md", 5, "Link");
            rules.Exceptions[ValidationPolicy.Key(m, caption)] = "Decorative";
            rules.Save(p);
            var saved = ValidationPolicy.Load(p);
            var result = saved.Apply(m, [caption, caption with { Line = 4 }, broken]).ToList();
            Assert.Equal(2, result.Count);
            Assert.All(result, problem => Assert.Equal(Severity.Error, problem.Severity));
            Assert.Contains(broken, result);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void ReplacingOneOccurrenceKeepsTheOtherAndBothCaptions()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var p = StudioGuide.Create(temp.FullName, "en");
            var name = p.ManualNames().Single();
            var file = p.Load(name).FilePath("index.md");
            Text.Write(file, "# Guide\n\n![First](images/a.png) ![Next](images/a.png)\n");
            var uses = ImageReplacement.Find(p.Load(name), "images/a.png");
            Assert.Equal(2, uses.Count);
            uses[1].Replace([1, 2]);
            Assert.Contains("![First](images/a.png) ![Next](images/index-1.png)", Text.Read(file));
            Assert.Throws<IOException>(() => uses[0].Replace([3]));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task RemoteDeletionRequiresTheReviewedCommitAndKeepsLocalBranch()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var server = Path.Combine(temp.FullName, "server");
            var root = Path.Combine(temp.FullName, "copy");
            await Git.Execute(temp.FullName, "init", "--bare", "-b", "main", server);
            await Git.Execute(temp.FullName, "clone", server, root);
            await Git.Execute(root, "-c", "user.name=Test", "-c", "user.email=t@example.invalid", "commit", "--allow-empty", "-m", "test");
            var git = new Git(root);
            await git.PublishBranch("main");
            await git.CreateFrom(new("main", false, true, null, 0, 0), "draft");
            await git.RenameBranch("draft", "review");
            await git.PublishBranch("review");
            var tip = await git.RemoteTip("review");
            Assert.NotNull(tip);
            await Assert.ThrowsAsync<GitError>(() => git.DeleteRemote("main", tip));
            await Assert.ThrowsAsync<GitError>(() => git.DeleteRemote("review", "stale"));
            await git.DeleteRemote("review", tip);
            Assert.Null(await git.RemoteTip("review"));
            Assert.Contains("review", await git.Branches());
        }
        finally
        {
            foreach (var file in temp.EnumerateFiles("*", SearchOption.AllDirectories)) file.IsReadOnly = false;
            temp.Delete(true);
        }
    }
}
