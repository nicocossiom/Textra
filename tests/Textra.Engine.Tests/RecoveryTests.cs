using System.Net;
using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

public class RecoveryTests
{
    [Fact]
    public void RollbackAndUndoRestoreTheWholeOperation()
    {
        using var c = new TempCopy();
        var history = new LocalHistory(c.Root, Path.Combine(c.Root, "local"));
        var a = Path.Combine(c.Root, "a");
        var b = Path.Combine(c.Root, "b");
        File.WriteAllText(a, "old");
        using (var tx = history.Begin())
        {
            tx.Move(a, b);
            tx.Write(b, "modified");
            Assert.True(Assert.Single(history.Entries()).Pending);
        }
        Assert.Equal("old", File.ReadAllText(a));
        Assert.False(File.Exists(b));
        using (var tx = history.Begin())
        {
            tx.Delete(a);
            tx.Write(b, "new");
            tx.Commit();
        }
        history.Restore(history.Entries().First());
        Assert.Equal("old", File.ReadAllText(a));
        Assert.False(File.Exists(b));
        history.Restore(history.Entries().First());
        Assert.False(File.Exists(a));
        Assert.Equal("new", File.ReadAllText(b));
    }

    [Fact]
    public void RecoverDraftAndRestoreDisplacedDiskCopy()
    {
        using var c = new TempCopy();
        var file = Path.Combine(c.Root, "test.md");
        var folder = Path.Combine(c.Root, "local");
        var history = new LocalHistory(c.Root, folder);
        File.WriteAllText(file, "disk");
        history.Draft(file, "new");
        history.Draft(file, "latest");
        var reopened = new LocalHistory(c.Root, folder);
        var draft = Assert.Single(reopened.Entries());
        Assert.True(draft.Pending && draft.Draft);
        reopened.Restore(draft);
        Assert.Equal("latest", File.ReadAllText(file));
        reopened.Restore(reopened.Entries().Single(e => !Path.GetFileName(e.Folder).StartsWith("saved-")));
        Assert.Equal("disk", File.ReadAllText(file));
        using var tx = history.Begin();
        Assert.Throws<IOException>(() => tx.Capture(Path.Combine(c.Root, "..", "outside")));
    }

    [Fact]
    public async Task ResumeAfterSecondUploadFails()
    {
        using var c = new TempCopy();
        var first = Path.Combine(c.Root, "first.pdf");
        var second = Path.Combine(c.Root, "second.zip");
        File.WriteAllText(first, "pdf");
        File.WriteAllText(second, "zip");
        var uploaded = false;
        var fail = true;
        var handler = new Recorded((method, url) =>
        {
            if (method == "GET") return uploaded && url.EndsWith(".pdf")
                ? (HttpStatusCode.OK, "pdf") : (HttpStatusCode.NotFound, "");
            if (method == "PUT" && url.EndsWith(".pdf")) uploaded = true;
            if (method == "PUT" && url.EndsWith(".zip") && fail) return (HttpStatusCode.ServiceUnavailable, "");
            return (HttpStatusCode.Created, "{}");
        });
        var server = new GitLab("host", "group/project", "test", handler);
        Task<string> Publish() => server.PublishEdition("docs/v1", "test", "changes", "docs", "1",
            [new("first.pdf", first), new("second.zip", second)]);
        await Assert.ThrowsAsync<ServerError>(Publish);
        fail = false;
        await Publish();
        Assert.Single(handler.Requests, r => r.Method == "PUT" && r.Url.EndsWith(".pdf"));
        Assert.Single(handler.Requests, r => r.Method == "POST");
        File.WriteAllText(first, "different");
        await Assert.ThrowsAsync<ServerError>(Publish);
    }
}
