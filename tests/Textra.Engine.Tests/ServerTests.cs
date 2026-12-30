using System.Net;
using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

/// <summary>Recorded responses shaped like GitLab's API.</summary>
sealed class Recorded(Func<string, string, (HttpStatusCode, string)> respond) : HttpMessageHandler
{
    public List<(string Method, string Url, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
    {
        var body = r.Content == null ? "" : await r.Content.ReadAsStringAsync(c);
        Requests.Add((r.Method.Method, r.RequestUri!.AbsoluteUri, body));
        var (state, text) = respond(r.Method.Method, r.RequestUri.AbsoluteUri);
        return new HttpResponseMessage(state) { Content = new StringContent(text) };
    }
}

public class ServerTests
{
    private const string Diff = "@@ -1,3 +1,4 @@\n # T\n \n-viejo\n+nuevo\n+otro";

    [Theory]
    [InlineData("https://gitlab.com/grupo/manuales.git", "gitlab.com", "grupo/manuales")]
    [InlineData("git@gitlab.example.org:a/b/c.git", "gitlab.example.org", "a/b/c")]
    [InlineData("ssh://git@gitlab.com:22/u/p", "gitlab.com", "u/p")]
    public void Remotes(string url, string host, string project) => Assert.Equal((host, project), GitLab.AnalyzeRemote(url));

    [Fact]
    public void PositionInDiff()
    {
        var diff = Diff;
        Assert.Equal((true, 1), GitLab.Location(diff, 1));
        Assert.Equal((true, (int?)null), GitLab.Location(diff, 3));
        Assert.Equal((false, (int?)null), GitLab.Location(diff, 40));
    }

    [Fact]
    public async Task AnchoredComment()
    {
        var g = new Recorded((_, url) => (HttpStatusCode.OK,
            url.Contains("/diffs") ? $$"""[{"old_path":"a.md","new_path":"a.md","diff":{{System.Text.Json.JsonSerializer.Serialize(Diff)}}}]"""
            : url.EndsWith("/merge_requests/7") ? """{"diff_refs":{"base_sha":"b","start_sha":"s","head_sha":"h"}}""" : "{}"));
        var s = new GitLab("gitlab.com", "u/p", "glpat-x", g);
        await s.Comment(7, "Revisar", "a.md", 3);
        var push = g.Requests[^1];
        Assert.Equal("POST", push.Method);
        Assert.Contains("projects/u%2Fp/merge_requests/7/discussions", push.Url);
        Assert.Contains("\"new_line\":3", push.Body);
        Assert.DoesNotContain("old_line", push.Body);
        await s.Comment(7, "Lejos", "a.md", 99);
        Assert.Contains("a.md:99", g.Requests[^1].Body);
    }

    [Fact]
    public async Task ThreadsAndErrors()
    {
        var g = new Recorded((_, url) => url.Contains("discussions")
            ? (HttpStatusCode.OK, """[{"id":"d1","notes":[{"system":false,"body":"Hola","created_at":"2026-12-03T10:00:00Z","author":{"name":"Ana"},"resolved":false,"position":{"new_path":"a.md","new_line":4}}]},{"id":"d2","notes":[{"system":true,"body":"x","created_at":"2026-12-03T10:00:00Z","author":{"name":"Ana"}}]}]""")
            : (HttpStatusCode.Unauthorized, """{"message":"401"}"""));
        var s = new GitLab("gitlab.com", "u/p", "t", g);
        var thread = Assert.Single(await s.Threads(1));
        Assert.Equal(("a.md", 4, "Ana"), (thread.FilePath, thread.Line!.Value, thread.Notes[0].Author));
        var e = await Assert.ThrowsAsync<ServerError>(() => s.Pending());
        Assert.Contains("token", e.Message);
    }
}

public class GitTests
{
    [Fact]
    public void Reads_porcelain_v2_status()
    {
        var output = string.Join('\0',
            "# branch.oid 0123", "# branch.head proposal/armas", "# branch.upstream origin/proposal/armas", "# branch.ab +2 -1",
            "1 .M N... 100644 100644 100644 a1 a1 manuals/m/docs/con espacio.md",
            "1 D. N... 100644 000000 000000 b1 0000 manuals/m/docs/borrado.md",
            "2 R. N... 100644 100644 100644 c1 c1 R100 manuals/m/docs/nuevo.md", "manuals/m/docs/viejo.md",
            "u UU N... 100644 100644 100644 100644 d1 d2 d3 manuals/m/docs/choque.md",
            "? manuals/m/docs/sin versionar ñ.md", "");
        var (branch, upstream, ahead, behind, changes) = Git.ReadStatus(output);
        Assert.Equal(("proposal/armas", true, 2, 1), (branch, upstream, ahead, behind));
        Assert.Equal(
            [new('M', "manuals/m/docs/con espacio.md", null, ' ', 'M'), new('D', "manuals/m/docs/borrado.md", null, 'D', ' '),
             new('A', "manuals/m/docs/nuevo.md", "manuals/m/docs/viejo.md", 'A', ' '),
             new('M', "manuals/m/docs/choque.md", null, ' ', 'M'), new GitChange('A', "manuals/m/docs/sin versionar ñ.md", null, ' ', 'A')],
            changes);
    }

    [Fact]
    public async Task Diff_uses_the_images_from_each_revision_after_a_move()
    {
        using var c = new TempCopy();
        var git = new Git(c.Root);
        await Git.Execute(c.Root, "init", "-q", "-b", "main");
        await Git.Execute(c.Root, "config", "user.name", "Test");
        await Git.Execute(c.Root, "config", "user.email", "test@example.com");
        Directory.CreateDirectory(Path.Combine(c.Root, "older"));
        var image = Path.Combine(c.Root, "older", "my image.png");
        await File.WriteAllBytesAsync(image, [0, 255, 128], TestContext.Current.CancellationToken);
        await Git.Execute(c.Root, "add", "older");
        await Git.Execute(c.Root, "commit", "-qm", "Old");
        await Git.Execute(c.Root, "mv", "older", "newer");
        var moved = Path.Combine(c.Root, "newer", "my image.png");
        await File.WriteAllBytesAsync(moved, [1, 2, 3], TestContext.Current.CancellationToken);
        await Git.Execute(c.Root, "commit", "-qam", "New");
        File.Delete(moved);
        const string before = "![Old](../my%20image.png)";
        const string after = "![New](../my%20image.png)";
        var body = await DiffImages.Render(git, "HEAD^", "older/docs/a.md", "HEAD", "newer/docs/a.md",
            (oldImage, newImage) => Textra.Engine.Diff.Body(before, after, oldImage, newImage).Html);
        Assert.Contains("data:image/png;base64,AP+A", Uri.UnescapeDataString(WebUtility.HtmlDecode(body)));
        Assert.Contains("data:image/png;base64,AQID", body);
        Assert.Contains("../my%20image.png", Textra.Engine.Diff.Source(before, after).Html);
    }

    [Fact]
    public async Task Snapshot_and_contents_in_few_calls()
    {
        using var c = new TempCopy();
        Assert.Null(await new Git(c.Root).Snapshot());
        await Git.Execute(c.Root, "init", "-q", "-b", "main");
        await Git.Execute(c.Root, "config", "user.name", "Prueba");
        await Git.Execute(c.Root, "config", "user.email", "prueba@example.com");
        await Git.Execute(c.Root, "add", "-A");
        await Git.Execute(c.Root, "commit", "-q", "-m", "Inicio");
        var git = new Git(c.Root);
        await git.NewWorkItem("Revisión de armas");
        var index = Path.Combine(c.Root, "manuals", "guide", "docs", "index.md");
        var before = File.ReadAllText(index).Replace("\r\n", "\n");
        File.Delete(index);
        File.WriteAllText(Path.Combine(c.Root, "nuevo con espacio.md"), "# Nuevo\n");

        var s = (await git.Snapshot())!;
        Assert.Equal(("proposal/revision-de-armas", "main", null, false, false), (s.Branch, s.MainBranch, s.RemoteUrl, s.HasUpstream, s.Merging));
        Assert.True(s.OnWorkItem);
        Assert.Equal("Revisión de armas", s.WorkItemName(s.Branch));
        Assert.Equal(["main", "proposal/revision-de-armas"], s.Branches.Order());
        Assert.Equal([('A', "nuevo con espacio.md"), ('D', "manuals/guide/docs/index.md")], s.WithStatus().OrderBy(x => x.RelativePath.Length));
        Assert.Equal(Path.GetFullPath(c.Root), Path.GetFullPath(s.Root));

        var contents = await git.Contents("HEAD", ["manuals/guide/docs/index.md", "no-existe.md"]);
        Assert.Equal(before, Assert.Single(contents).Value.Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task Pushes_with_the_apps_token_and_not_the_configured_helper()
    {
        using var c = new TempCopy();
        await Git.Execute(c.Root, "init", "-q", "-b", "main");
        await Git.Execute(c.Root, "remote", "add", "origin", "https://127.0.0.1:1/u/p.git");
        var asked = new List<string>();
        Git.Tokens = host => { asked.Add(host); return Task.FromResult<string?>("glpat-x"); };
        try
        {
            // nothing listens there: the push fails, but only after asking the app for the token of the remote's server
            await Assert.ThrowsAsync<GitError>(() => new Git(c.Root).Fetch("main"));
            Assert.Equal(["127.0.0.1:1"], asked);
        }
        finally { Git.Tokens = null; }
    }

    [Theory]
    [InlineData("git@git.example.org:team/varios/manuales.git", true, "https://git.example.org/team/varios/manuales.git")]
    [InlineData("ssh://git@git.example.org:2222/team/manuales.git", true, "https://git.example.org/team/manuales.git")]
    [InlineData("https://git.example.org/team/manuales.git", false, "https://git.example.org/team/manuales.git")]
    public void Remote_over_ssh_and_its_https_address(string url, bool ssh, string https)
    {
        Assert.Equal(ssh, Git.IsSsh(url));
        Assert.Equal(https, Git.HttpsUrl(url));
    }

    [Fact]
    public async Task Checks_the_server_and_switches_ssh_to_https()
    {
        using var c = new TempCopy();
        using var server = new TempCopy();
        await Git.Execute(server.Root, "init", "-q", "--bare", "-b", "main");
        await Git.Execute(c.Root, "init", "-q", "-b", "main");
        var git = new Git(c.Root);
        Assert.Null(await git.CheckRemote());

        // a server that answers (a folder) and one that does not
        await Git.Execute(c.Root, "remote", "add", "origin", server.Root);
        Assert.True((await git.CheckRemote())!.Works);
        await Git.Execute(c.Root, "remote", "set-url", "origin", "git@127.0.0.1:u/p.git");
        var ssh = (await git.CheckRemote())!;
        Assert.True(ssh.Ssh);
        Assert.False(ssh.Works);

        await git.UseHttps();
        Assert.Equal("https://127.0.0.1/u/p.git", await git.RemoteUrl());
    }

    [Fact]
    public void ExportAndPrepareWithoutGit()
    {
        using var c = new TempCopy();
        const string name = "guide";
        var file = Path.Combine(c.Project.Load(name).Folder, "manual.yml");
        var before = File.ReadAllBytes(file);
        var publishing = new Publishing(c.Project, name, null);
        Assert.True(File.Exists(publishing.ExportPdf()));
        Assert.True(File.Exists(publishing.ExportHelp()));
        Assert.Equal(before, File.ReadAllBytes(file));
        publishing.Prepare(new("1.2", "04/12/2026", "Changes"));
        var document = Manual.ReadConfig(c.Project, name).Document;
        Assert.Equal("1.2", document.Version);
        Assert.Equal("Changes", document.History.Last().Changes);
        Assert.False(Directory.Exists(Path.Combine(c.Root, ".git")));
    }

    [Fact]
    public async Task ReleaseCheckedOutCommitWithoutChangingBranch()
    {
        using var c = new TempCopy();
        await Git.Execute(c.Root, "init", "-q", "-b", "main");
        await Git.Execute(c.Root, "config", "user.name", "Test");
        await Git.Execute(c.Root, "config", "user.email", "test@example.com");
        await Git.Execute(c.Root, "add", "-A");
        await Git.Execute(c.Root, "commit", "-q", "-m", "Initial");
        var git = new Git(c.Root);
        var branch = await git.NewWorkItem("Maintenance");
        var previous = await git.Head();
        var publishing = new Publishing(c.Project, "guide", null);
        publishing.Prepare(new("1.2", "04/12/2026", "Changes"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => publishing.Publish(null, expectedHead: previous));
        await git.SaveVersion("Prepare");
        await Assert.ThrowsAsync<InvalidOperationException>(() => publishing.Publish(null, expectedHead: previous));
        var head = await git.Head();
        await publishing.Publish(null, expectedHead: head);
        Assert.Equal(head, await git.Head());
        Assert.Equal(branch, await git.Branch());
        Assert.Empty(await git.Changes());
        await publishing.Publish(null, expectedHead: head);
        Assert.Equal(head, await git.TagCommit("guide/v1.2"));
        File.AppendAllText(Path.Combine(c.Root, "manuals", "guide", "docs", "index.md"), "\nMore text.\n");
        await git.SaveVersion("Another revision");
        var next = await git.Head();
        await Assert.ThrowsAsync<InvalidOperationException>(() => publishing.Publish(null, expectedHead: next));
        Assert.Equal("guide/v1.2", (await git.LastEdition("guide"))!.Value.Label);
    }

    [Fact]
    public async Task WorkItemVersionAndLocalPublishing()
    {
        using var c = new TempCopy();
        await Git.Execute(c.Root, "init", "-q", "-b", "main");
        await Git.Execute(c.Root, "config", "user.name", "Prueba");
        await Git.Execute(c.Root, "config", "user.email", "prueba@example.com");
        await Git.Execute(c.Root, "add", "-A");
        await Git.Execute(c.Root, "commit", "-q", "-m", "Inicio");
        var git = new Git(c.Root);
        Assert.Equal("proposal/revision-de-armas", await git.NewWorkItem("Revisión de armas"));
        File.AppendAllText(Path.Combine(c.Root, "manuals", "guide", "docs", "index.md"), "\nMás texto.\n");
        Assert.Single(await git.Changes());
        Assert.Equal("Versión guardada.", await git.SaveVersion("Texto nuevo"));
        Assert.Empty(await git.Changes());

        var publishing = new Publishing(c.Project, "guide", null);
        Assert.Contains(await publishing.Check(), p => p.Kind == ProblemKinds.Git);
        await git.Switch("main");
        var (files, _) = await publishing.Publish(new("1.2", "04/12/2026", "Cambios de prueba."));
        Assert.All(files, a => Assert.True(File.Exists(a.FilePath)));
        Assert.Equal("guide/v1.2", (await git.LastEdition("guide"))!.Value.Label);
        Assert.Equal("1.2", Manual.ReadConfig(c.Project, "guide").Document.Version);
    }
}

/// <summary>Staging, commits of what is staged, branches, merges and the distance to the server, on temporary repositories.</summary>
public sealed class GitBranchesTests
{
    private static async Task<Git> Repository(string root)
    {
        await Git.Execute(root, "init", "-q", "-b", "main");
        await Git.Execute(root, "config", "user.name", "Prueba");
        await Git.Execute(root, "config", "user.email", "prueba@example.com");
        await Git.Execute(root, "add", "-A");
        await Git.Execute(root, "commit", "-q", "-m", "Inicio");
        return new Git(root);
    }

    private static string Docs(TempCopy c) => Path.Combine(c.Root, "manuals", "guide", "docs");

    private static string Relative(TempCopy c, string file) => Path.GetRelativePath(c.Root, file).Replace('\\', '/');

    [Fact]
    public async Task Stages_unstages_and_commits_only_what_is_staged()
    {
        using var c = new TempCopy();
        var git = await Repository(c.Root);
        var files = Directory.GetFiles(Docs(c), "*.md", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        var (one, two) = (files[0], files[1]);
        File.AppendAllText(one, "\nUno.\n");
        File.AppendAllText(two, "\nDos.\n");
        var folder = Path.Combine(Docs(c), "carpeta-nueva");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.md"), "# A\n");
        File.WriteAllText(Path.Combine(folder, "b.md"), "# B\n");

        await git.Stage([Relative(c, one)]);
        var s = (await git.Snapshot())!;
        Assert.Equal(1, s.Staged);
        var first = s.Changes.Single(x => x.Path == Relative(c, one));
        Assert.Equal(('M', ' '), (first.Index, first.WorkTree));
        Assert.All(s.Changes.Where(x => x != first), x => Assert.False(x.Staged));

        // a folder at once, and out again
        await git.Stage([Relative(c, folder)]);
        Assert.Equal(3, (await git.ChangeList()).Count(x => x.Staged));
        await git.Unstage([Relative(c, folder)]);
        Assert.Equal(1, (await git.ChangeList()).Count(x => x.Staged));

        await git.Commit("Solo el primero");
        Assert.Equal(Relative(c, one), await Git.Execute(c.Root, "log", "-1", "--format=", "--name-only"));
        Assert.Equal(3, (await git.ChangeList()).Count);
        await Assert.ThrowsAsync<GitError>(() => git.Commit("Nada"));

        // staged and then changed again: discarding what is not staged keeps what is
        await git.Stage([Relative(c, two)]);
        File.AppendAllText(two, "\nTres.\n");
        var both = (await git.ChangeList()).Single(x => x.Path == Relative(c, two));
        Assert.True(both.Staged && both.Unstaged);
        await git.DiscardUnstaged(both);
        Assert.EndsWith("Dos.\n", File.ReadAllText(two).Replace("\r\n", "\n"));
        Assert.False((await git.ChangeList()).Single(x => x.Path == Relative(c, two)).Unstaged);
        // an untracked file is deleted
        await git.DiscardUnstaged((await git.ChangeList()).Single(x => x.Path.EndsWith("b.md")));
        Assert.False(File.Exists(Path.Combine(folder, "b.md")));

        await git.Commit("Todo", all: true);
        Assert.Empty(await git.ChangeList());
    }

    [Fact]
    public async Task Unstages_before_the_first_commit()
    {
        using var c = new TempCopy();
        await Git.Execute(c.Root, "init", "-q", "-b", "main");
        var git = new Git(c.Root);
        await git.Stage(["project.yml"]);
        Assert.True(await git.HasStaged());
        await git.Unstage(["project.yml"]);
        Assert.False(await git.HasStaged());
    }

    [Fact]
    public async Task Deletes_branches_and_refuses_unmerged_ones_unless_forced()
    {
        using var c = new TempCopy();
        var git = await Repository(c.Root);
        await git.NewWorkItem("fix/vacia");
        Assert.Equal("fix/vacia", await git.Branch());
        await Assert.ThrowsAsync<GitError>(() => git.DeleteBranch("fix/vacia"));
        await git.Switch("main");
        await git.DeleteBranch("fix/vacia");
        Assert.Equal(["main"], await git.Branches());

        await git.NewWorkItem("Con trabajo");
        File.AppendAllText(Path.Combine(Docs(c), "index.md"), "\nTrabajo.\n");
        await git.Commit("Trabajo", all: true);
        await git.Switch("main");
        var refused = await Assert.ThrowsAsync<GitUnmerged>(() => git.DeleteBranch("proposal/con-trabajo"));
        Assert.Equal("proposal/con-trabajo", refused.Branch);
        Assert.Contains("proposal/con-trabajo", await git.Branches());
        await git.DeleteBranch("proposal/con-trabajo", force: true);
        Assert.Equal(["main"], await git.Branches());
    }

    [Fact]
    public async Task Merges_a_branch_into_the_current_one()
    {
        using var c = new TempCopy();
        var git = await Repository(c.Root);
        var index = Path.Combine(Docs(c), "index.md");
        await git.NewWorkItem("feature/texto");
        File.AppendAllText(index, "\nDe la rama.\n");
        await git.Commit("En la rama", all: true);
        await git.Switch("main");
        Assert.DoesNotContain("De la rama.", File.ReadAllText(index));
        Assert.Equal("feature/texto fusionada en main.", await git.Merge("feature/texto"));
        Assert.Contains("De la rama.", File.ReadAllText(index));
        Assert.Equal("Ya está al día: no hay nada que fusionar.", await git.Merge("feature/texto"));
        // now it is merged, so it goes without forcing
        await git.DeleteBranch("feature/texto");

        // the same line changed on both sides
        await git.NewWorkItem("feature/choque");
        File.WriteAllText(index, "# Rama\n");
        await git.Commit("Rama", all: true);
        await git.Switch("main");
        File.WriteAllText(index, "# Main\n");
        await git.Commit("Main", all: true);
        var conflict = await Assert.ThrowsAsync<GitConflict>(() => git.Merge("feature/choque"));
        Assert.Equal(Relative(c, index), Assert.Single(conflict.Files));
        Assert.True(await git.IsMerging());
        await git.CancelMerge();
    }

    [Fact]
    public async Task Ahead_behind_fetch_and_the_servers_branches()
    {
        var root = Path.Combine(Path.GetTempPath(), "branches-" + Guid.NewGuid().ToString("N"));
        var (server, a, b) = (Path.Combine(root, "servidor.git"), Path.Combine(root, "a"), Path.Combine(root, "b"));
        async Task G(string folder, params string[] args) => await Git.Execute(folder, ["-c", "user.name=Prueba", "-c", "user.email=prueba@example.invalid", .. args]);
        try
        {
            Directory.CreateDirectory(root);
            await Git.Execute(root, "init", "-q", "--bare", "-b", "main", server);
            await Git.Execute(root, "clone", "-q", server, a);
            File.WriteAllText(Path.Combine(a, "tema.md"), "# Tema\n");
            await G(a, "add", "-A");
            await G(a, "commit", "-qm", "base");
            await G(a, "push", "-q", "-u", "origin", "main");
            await Git.Execute(root, "clone", "-q", server, b);

            // one commit here not pushed, one there pushed
            File.WriteAllText(Path.Combine(a, "local.md"), "# Local\n");
            await G(a, "add", "-A");
            await G(a, "commit", "-qm", "local");
            File.WriteAllText(Path.Combine(b, "remoto.md"), "# Remoto\n");
            await G(b, "add", "-A");
            await G(b, "commit", "-qm", "remoto");
            await G(b, "push", "-q");
            await G(b, "switch", "-q", "-c", "feature/otra");
            await G(b, "push", "-q", "-u", "origin", "feature/otra");

            var git = new Git(a);
            var s = (await git.Snapshot())!;
            Assert.Equal((1, 0), (s.Ahead, s.Behind));
            Assert.DoesNotContain(s.AllBranches, x => x.Remote);
            await git.FetchAll();
            s = (await git.Snapshot())!;
            Assert.Equal((1, 1), (s.Ahead, s.Behind));
            Assert.Equal((1, 1), await git.Distance());
            var main = s.AllBranches.Single(x => x.Name == "main");
            Assert.Equal((true, "origin/main", 1, 1), (main.Current, main.Upstream, main.Ahead, main.Behind));
            var other = Assert.Single(s.AllBranches, x => x.Remote);
            Assert.Equal("feature/otra", other.Name);

            await git.SwitchToRemote("feature/otra");
            Assert.Equal("feature/otra", await git.Branch());
            Assert.True(File.Exists(Path.Combine(a, "remoto.md")));
            s = (await git.Snapshot())!;
            Assert.DoesNotContain(s.AllBranches, x => x.Remote);
            Assert.Equal("origin/feature/otra", s.AllBranches.Single(x => x.Current).Upstream);
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }
}
