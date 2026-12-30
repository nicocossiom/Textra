using LibGit2Sharp;
using System.Diagnostics;
using System.Text;

namespace Textra.Engine;

public sealed record Version(string Id, string Author, DateTimeOffset Date, string Note);

/// <summary>A commit as blame names it; <see cref="Message"/> is the full message when it was read, else the summary.</summary>
public sealed record BlameCommit(string Id, string Author, DateTimeOffset Date, string Summary, string? Message = null)
{
    /// <summary>The changes of the working copy, which git blames on a commit of zeros.</summary>
    public bool Uncommitted => Id.All(c => c == '0');

    public static readonly BlameCommit NotCommitted = new(new string('0', 40), "", DateTimeOffset.MinValue, "");
}

/// <summary>Who last changed each line: <see cref="Lines"/>[i] is the index in <see cref="Commits"/> of line i + 1's commit.</summary>
public sealed record Blame(IReadOnlyList<BlameCommit> Commits, IReadOnlyList<int> Lines);

public sealed class GitError(string message) : Exception(message);

/// <summary>A branch to delete has commits that are in no other branch: deleting it loses them.</summary>
public sealed class GitUnmerged(string branch) : Exception(L.F("Git_BranchNotMerged", branch))
{
    public string Branch { get; } = branch;
}

/// <summary>On update, changes from the server and local ones clash in these files (paths from the repository root).</summary>
public sealed class GitConflict(List<string> files) : Exception(L.T("Git_Conflict"))
{
    public List<string> Files { get; } = files;
}

/// <summary>
/// Where a repository stands, read at once with a few git calls run side by side (<see cref="Git.Snapshot"/>): what the
/// work panel and the status bar show. Paths are from the repository root.
/// </summary>
public sealed record GitSnapshot(
    string Root, string Branch, string MainBranch, string? RemoteUrl, bool HasUpstream, int Ahead, int Behind,
    IReadOnlyList<GitChange> Changes, bool Merging, IReadOnlyList<string> Branches, IReadOnlyDictionary<string, string> Descriptions)
{
    public bool OnWorkItem => Branch != MainBranch;

    /// <summary>Every branch: the local ones (most recently committed first) and then the server's that have no local one.</summary>
    public IReadOnlyList<GitBranch> AllBranches { get; init; } = [];

    /// <summary>The last commits of the current branch that touched the project folder, the newest first.</summary>
    public IReadOnlyList<Version> Recent { get; init; } = [];

    public int Staged => Changes.Count(c => c.Staged);

    /// <summary>Readable name of a branch, as <see cref="Git.WorkItemName"/> gives it, without asking git again.</summary>
    public string WorkItemName(string branch) => Git.ReadableName(branch, Descriptions.GetValueOrDefault(branch));

    public List<(char Status, string RelativePath)> WithStatus() => Changes.Select(c => (c.Status, c.Path)).ToList();
}

/// <summary>
/// A changed file: M modified, A added (untracked too), D deleted; a rename counts as added with its new path.
/// <paramref name="Index"/> is the change staged (in the index, against HEAD) and <paramref name="WorkTree"/> the one not
/// staged (the working copy against the index), each M, A, D or a space when there is none: a file can have both.
/// </summary>
public sealed record GitChange(char Status, string Path, string? From = null, char Index = ' ', char WorkTree = ' ')
{
    public bool Staged => Index != ' ';
    public bool Unstaged => WorkTree != ' ';
}

/// <summary>
/// A branch: local, or the server's (<paramref name="Remote"/>, its name without "origin/") when there is no local one
/// with its name. <paramref name="Upstream"/> is the branch it tracks; <paramref name="Gone"/>, that it was deleted on the
/// server.
/// </summary>
public sealed record GitBranch(string Name, bool Remote, bool Current, string? Upstream, int Ahead, int Behind, bool Gone = false);

/// <summary>
/// Local reads use LibGit2Sharp. Git handles writes, network operations and porcelain-specific semantics.
/// </summary>
public sealed partial class Git(string folder)
{
    public string Folder { get; } = folder;

    /// <summary>
    /// The app's token for a server (by host), to push, fetch and pull over HTTPS without asking for a password; null
    /// leaves git to its own credential helpers.
    /// </summary>
    public static Func<string, Task<string?>>? Tokens { get; set; }

    public static Task<string> Execute(string folder, params string[] arguments) => Execute(folder, null, arguments);

    public static Task<string> Execute(string folder, IReadOnlyDictionary<string, string>? environment, params string[] arguments) => Execute(folder, environment, true, arguments);

    public static async Task<string> Execute(string folder, IReadOnlyDictionary<string, string>? environment, bool trim, params string[] arguments)
    {
        var output = Encoding.UTF8.GetString(await Run(folder, environment, null, arguments).ConfigureAwait(false));
        return trim ? output.TrimEnd() : output;
    }

    /// <summary>Runs git and returns what it wrote, as bytes; <paramref name="input"/> goes to its standard input.</summary>
    private static async Task<byte[]> Run(string folder, IReadOnlyDictionary<string, string>? environment, byte[]? input, string[] arguments)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input != null,
            StandardErrorEncoding = Encoding.UTF8,
        };
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        // git asks for no lock to refresh the index while only reading: it does not get in the way of another git
        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        foreach (var (k, v) in environment ?? new Dictionary<string, string>()) info.Environment[k] = v;
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("core.quotepath=false");
        foreach (var a in arguments) info.ArgumentList.Add(a);
        // starting a process takes long enough to be felt if it is done on the UI thread
        Process? started;
        try { started = await Task.Run(() => Process.Start(info)).ConfigureAwait(false); }
        catch (System.ComponentModel.Win32Exception) { throw new GitError(L.T("Git_NotInstalled")); }
        using var p = started ?? throw new GitError(L.T("Git_CannotRun"));
        using var output = new MemoryStream();
        var reading = p.StandardOutput.BaseStream.CopyToAsync(output);
        var error = p.StandardError.ReadToEndAsync();
        if (input != null)
        {
            await p.StandardInput.BaseStream.WriteAsync(input).ConfigureAwait(false);
            p.StandardInput.Close();
        }
        await Task.WhenAll(reading, error, p.WaitForExitAsync()).ConfigureAwait(false);
        if (p.ExitCode != 0) throw new GitError($"git {Verb(arguments)}: {((await error) + Encoding.UTF8.GetString(output.ToArray())).Trim()}");
        return output.ToArray();
    }

    /// <summary>Whether git is installed, and the name and address it signs commits with.</summary>
    public static async Task<GitSetup> Setup()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string version;
        try { version = (await Execute(home, "--version").ConfigureAwait(false)).Replace("git version ", ""); }
        catch (GitError) { return new(null, "", ""); }
        async Task<string> Get(string key)
        {
            try { return await Execute(home, "config", "--get", key).ConfigureAwait(false); }
            catch (GitError) { return ""; }
        }
        var name = Get("user.name");
        var email = Get("user.email");
        return new(version, await name, await email);
    }

    /// <summary>The name and address git signs commits with, for every repository of this person.</summary>
    public static async Task SetIdentity(string name, string email)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        await Execute(home, "config", "--global", "user.name", name).ConfigureAwait(false);
        await Execute(home, "config", "--global", "user.email", email).ConfigureAwait(false);
    }

    /// <summary>The command among the arguments, after the -c options.</summary>
    private static string Verb(string[] arguments)
    {
        for (var i = 0; i < arguments.Length; i++)
            if (arguments[i] == "-c") i++;
            else return arguments[i];
        return "";
    }

    private Task<string> E(params string[] a) => Execute(Folder, a);

    private async Task<string?> Test(params string[] a)
    {
        try { return await E(a); }
        catch (GitError) { return null; }
    }

    // ---------------------------------------------------------------- what the panels show, at once

    /// <summary>
    /// Local panel state, or null outside a working tree. Complex history is read separately.
    /// </summary>
    public async Task<GitSnapshot?> Snapshot()
    {
        var (state, needsLog) = await Read<(GitSnapshot?, bool)>(NativeSnapshot, async () => (await SnapshotCli(), false));
        if (state == null || !needsLog) return state;
        return state with { Recent = await HistoryCli(null, 8) };
    }

    private async Task<GitSnapshot?> SnapshotCli()
    {
        var where = Test("rev-parse", "--show-toplevel", "--absolute-git-dir");
        var status = TestRaw("status", "--porcelain=v2", "-z", "--branch", "--untracked-files=all", "--", ".");
        var refs = Test("for-each-ref", "--sort=-committerdate", "--format=%(refname)%00%(symref)%00%(upstream:short)%00%(upstream:track,nobracket)", "refs/heads", "refs/remotes/origin");
        var config = TestRaw("config", "-z", "--get-regexp", @"^(remote\.origin\.url|branch\..*\.description)$");
        var log = Test("log", "--max-count=8", "--format=%H%x09%an%x09%aI%x09%s", "--", ".");
        await Task.WhenAll(where, status, refs, config, log);
        if (await where is not { } w || await status is not { } s) return null;
        var lines = w.Split('\n', StringSplitOptions.TrimEntries);
        var (branch, upstream, ahead, behind, changes) = ReadStatus(s);

        var branches = new List<string>();
        var all = new List<GitBranch>();
        var remotes = new List<string>();
        string? originHead = null;
        foreach (var line in (await refs ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = line.Split('\0');
            if (p[0] == "refs/remotes/origin/HEAD") originHead = p.ElementAtOrDefault(1);
            else if (p[0].StartsWith("refs/heads/", StringComparison.Ordinal))
            {
                var name = p[0]["refs/heads/".Length..];
                branches.Add(name);
                var (a, b, gone) = ReadTrack(p.ElementAtOrDefault(3) ?? "");
                all.Add(new(name, false, name == branch, p.ElementAtOrDefault(2) is { Length: > 0 } u ? u : null, a, b, gone));
            }
            else if (p[0].StartsWith("refs/remotes/origin/", StringComparison.Ordinal)) remotes.Add(p[0]["refs/remotes/origin/".Length..]);
        }
        // the server's branches that are not tracked by a local one (nor have its name)
        var tracked = all.Select(x => x.Upstream).Where(u => u != null).ToHashSet();
        all.AddRange(remotes.Where(r => !branches.Contains(r) && !tracked.Contains("origin/" + r)).Select(r => new GitBranch(r, true, false, null, 0, 0)));
        var main = originHead is { } h && h.StartsWith("refs/remotes/origin/", StringComparison.Ordinal) ? h["refs/remotes/origin/".Length..]
            : branches.Contains("main") ? "main" : branches.Contains("master") ? "master" : "main";

        string? remote = null;
        var descriptions = new Dictionary<string, string>();
        foreach (var entry in (await config ?? "").Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var cut = entry.IndexOf('\n');
            var (key, value) = cut < 0 ? (entry, "") : (entry[..cut], entry[(cut + 1)..]);
            if (key.Equals("remote.origin.url", StringComparison.OrdinalIgnoreCase)) remote = value.Trim();
            else if (key.StartsWith("branch.", StringComparison.OrdinalIgnoreCase) && key.EndsWith(".description", StringComparison.OrdinalIgnoreCase))
                descriptions[key["branch.".Length..^".description".Length]] = value.Trim();
        }
        var merging = lines.Length > 1 && File.Exists(Path.Combine(lines[1], "MERGE_HEAD"));
        return new(lines[0], branch, main, remote is { Length: > 0 } ? remote : null, upstream, ahead, behind, changes, merging, branches, descriptions)
        {
            AllBranches = all, Recent = ReadLog(await log ?? ""),
        };
    }

    /// <summary>What %(upstream:track,nobracket) wrote: "ahead 2, behind 1", "gone" or nothing.</summary>
    public static (int Ahead, int Behind, bool Gone) ReadTrack(string track)
    {
        if (track.Trim() == "gone") return (0, 0, true);
        int ahead = 0, behind = 0;
        foreach (var part in track.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var w = part.Split(' ');
            if (w.Length == 2 && int.TryParse(w[1], out var n))
                if (w[0] == "ahead") ahead = n;
                else if (w[0] == "behind") behind = n;
        }
        return (ahead, behind, false);
    }

    private static List<Version> ReadLog(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t', 4)).Where(p => p.Length == 4)
            .Select(p => new Version(p[0], p[1], DateTimeOffset.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture), p[3])).ToList();

    private async Task<string?> TestRaw(params string[] a)
    {
        try { return await Execute(Folder, null, false, a); }
        catch (GitError) { return null; }
    }

    /// <summary>What <c>git status --porcelain=v2 -z --branch</c> wrote: the branch and its upstream, and the changes.</summary>
    public static (string Branch, bool Upstream, int Ahead, int Behind, List<GitChange> Changes) ReadStatus(string output)
    {
        string branch = "";
        bool upstream = false;
        int ahead = 0, behind = 0;
        var changes = new List<GitChange>();
        var entries = output.Split('\0');
        for (var i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            if (e.Length < 2) continue;
            if (e.StartsWith("# branch.head ", StringComparison.Ordinal)) branch = e["# branch.head ".Length..] is var b && b == "(detached)" ? "" : b;
            else if (e.StartsWith("# branch.upstream ", StringComparison.Ordinal)) upstream = true;
            else if (e.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                var p = e["# branch.ab ".Length..].Split(' ');
                ahead = int.Parse(p[0].TrimStart('+'), System.Globalization.CultureInfo.InvariantCulture);
                behind = int.Parse(p[1].TrimStart('-'), System.Globalization.CultureInfo.InvariantCulture);
            }
            else if (e[0] == '?' && e[1] == ' ') changes.Add(new('A', e[2..], null, ' ', 'A'));
            else if (e[0] is '1' or '2' or 'u' && e[1] == ' ')
            {
                // ordinary (8 fields before the path), renamed or copied (9, and the old path in the next entry) and
                // unmerged (10)
                var fields = e[0] switch { '1' => 8, '2' => 9, _ => 10 };
                var p = e.Split(' ', fields + 1);
                if (p.Length <= fields) continue;
                var xy = p[1];
                var path = p[fields];
                string? from = e[0] == '2' && i + 1 < entries.Length ? entries[++i] : null;
                var state = xy.Contains('D') ? 'D' : xy.Contains('A') || xy.Contains('R') || xy.Contains('C') ? 'A' : 'M';
                // in conflict, nothing counts as staged until it is resolved
                var (index, work) = e[0] == 'u' ? (' ', 'M') : (Kind(xy[0]), Kind(xy[1]));
                changes.Add(new(state, path, from, index, work));
            }
        }
        return (branch, upstream, ahead, behind, changes);
    }

    /// <summary>One side of porcelain's XY as M, A or D, or a space when that side did not change.</summary>
    private static char Kind(char x) => x switch { '.' => ' ', 'A' or 'R' or 'C' => 'A', 'D' => 'D', _ => 'M' };

    /// <summary>
    /// Contents of files in a version (paths from the repository root). Missing files are left
    /// out of the result.
    /// </summary>
    public async Task<Dictionary<string, string>> Contents(string version, IReadOnlyCollection<string> paths)
    {
        return await ReadBlobs(version, paths, Encoding.UTF8.GetString);
    }

    internal async Task<Dictionary<string, string>> ImageData(string version, IReadOnlyCollection<string> paths)
    {
        // Git stores LFS pointers as text. Resolve them from the local cache without a checkout or network request.
        var pointers = new Dictionary<string, string>();
        var images = await ReadBlobs(version, paths, (bytes, offset, length) =>
        {
            if (length <= 1024 && bytes.AsSpan(offset, length).StartsWith("version https://git-lfs.github.com/spec/v1"u8))
            {
                var pointer = Encoding.ASCII.GetString(bytes, offset, length);
                var match = System.Text.RegularExpressions.Regex.Match(pointer, @"(?m)^oid sha256:([a-f0-9]{64})\r?$");
                if (match.Success) return "lfs:" + match.Groups[1].Value;
            }
            return Convert.ToBase64String(bytes, offset, length);
        });
        foreach (var (path, data) in images)
            if (data.StartsWith("lfs:", StringComparison.Ordinal)) pointers[path] = data[4..];
        if (pointers.Count == 0) return images;
        const string prefix = "LocalMediaDir=";
        var media = (await Test("lfs", "env"))?.Split('\n')
            .FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..].TrimEnd('\r');
        foreach (var (path, id) in pointers)
        {
            images.Remove(path);
            if (string.IsNullOrEmpty(media)) continue;
            var file = Path.Combine(media, id[..2], id[2..4], id);
            if (File.Exists(file)) images[path] = Convert.ToBase64String(await File.ReadAllBytesAsync(file));
        }
        return images;
    }

    private Task<Dictionary<string, string>> ReadBlobs(string version, IReadOnlyCollection<string> paths,
        Func<byte[], int, int, string> decode) => paths.Count == 0 ? Task.FromResult(new Dictionary<string, string>())
            : Read(repo => Blobs(repo, version, paths, decode), () => ReadBlobsCli(version, paths, decode));

    private async Task<Dictionary<string, string>> ReadBlobsCli(string version, IReadOnlyCollection<string> paths,
        Func<byte[], int, int, string> decode)
    {
        var found = new Dictionary<string, string>();
        if (paths.Count == 0) return found;
        var asked = paths.Where(p => !p.Contains('\n') && !p.Contains('\r')).Distinct().ToList();
        byte[] output;
        try { output = await Run(Folder, null, Encoding.UTF8.GetBytes(string.Concat(asked.Select(p => $"{version}:{p}\n"))), ["cat-file", "--batch"]); }
        catch (GitError) { return found; }
        var at = 0;
        foreach (var path in asked)
        {
            var end = Array.IndexOf(output, (byte)'\n', at);
            if (end < 0) break;
            var header = Encoding.UTF8.GetString(output, at, end - at);
            at = end + 1;
            // "<object> blob <size>" then the contents and a line break; or "<what was asked> missing"
            var p = header.Split(' ');
            if (p.Length != 3 || !int.TryParse(p[2], out var size)) continue;
            if (p[1] == "blob") found[path] = decode(output, at, Math.Min(size, output.Length - at));
            at += size + 1;
        }
        return found;
    }

    // ---------------------------------------------------------------- the server

    /// <summary>
    /// A git that talks to the server (fetch, pull, push): over HTTPS, with the app's token if it has one for the remote's
    /// server, which goes in the environment of that call only and is never written down.
    /// </summary>
    private async Task<string> Network(params string[] a)
    {
        if (Tokens != null && await RemoteUrl() is { } url && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
            && await Tokens(u.Authority) is { Length: > 0 } token)
            return await Execute(Folder, WithToken(token), [.. TokenHelper, .. a]);
        return await E(a);
    }

    private static Dictionary<string, string> WithToken(string token) => new() { ["TEXTRA_TOKEN"] = token, ["GCM_INTERACTIVE"] = "never" };

    /// <summary>The credential helpers configured are left aside and the token goes as GitLab takes it (user oauth2).</summary>
    private static readonly string[] TokenHelper =
        ["-c", "credential.helper=", "-c", "credential.helper=!f() { echo username=oauth2; echo \"password=$TEXTRA_TOKEN\"; }; f"];

    /// <summary>
    /// Whether the server answers, the way pushes and pulls will reach it: over HTTPS with the app's session for that
    /// server if it has one, else with git's own credentials or SSH key. Never asks anything: what would need a
    /// password or a passphrase fails, and the error says so.
    /// </summary>
    public async Task<RemoteAccess?> CheckRemote()
    {
        if (await RemoteUrl() is not { } url) return null;
        var ssh = IsSsh(url);
        string? token = null;
        if (!ssh && Tokens != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)
            token = await Tokens(u.Authority) is { Length: > 0 } t ? t : null;
        var environment = token != null ? WithToken(token) : new Dictionary<string, string> { ["GCM_INTERACTIVE"] = "never" };
        // ssh with no terminal: no question about the passphrase or the host key, and not waiting long for the server
        if (ssh && Environment.GetEnvironmentVariable("GIT_SSH_COMMAND") is null && await Test("config", "core.sshCommand") is null)
            environment["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes -o ConnectTimeout=15";
        var listing = Execute(Folder, environment, [.. token != null ? TokenHelper : [], "ls-remote", "--heads", "origin"]);
        try
        {
            if (await Task.WhenAny(listing, Task.Delay(TimeSpan.FromSeconds(40))) != listing) return new(url, ssh, token != null, L.T("Git_RemoteTimeout"));
            await listing;
            return new(url, ssh, token != null, null);
        }
        catch (GitError e) { return new(url, ssh, token != null, e.Message); }
    }

    /// <summary>The remote over HTTPS, where the app's GitLab session works: git@host:group/project.git becomes https://host/group/project.git.</summary>
    public async Task UseHttps()
    {
        if (await RemoteUrl() is { } url && HttpsUrl(url) is { } https && https != url) await E("remote", "set-url", "origin", https);
    }

    public static bool IsSsh(string url) => url.StartsWith("git@", StringComparison.Ordinal) || url.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase);

    public static string? HttpsUrl(string url) =>
        GitLab.AnalyzeRemote(url) is var (host, project) ? $"https://{host}/{project}.git" : null;

    /// <summary>Brings a branch (or several) from the server, without touching the working copy.</summary>
    public Task Fetch(params string[] branches) => Network(["fetch", "origin", .. branches]);

    public Task<bool> IsRepository() => Read(_ => true, async () => await Test("rev-parse", "--is-inside-work-tree") == "true");
    public Task<string> Root() => Read(WorkingDirectory, () => E("rev-parse", "--show-toplevel"));

    /// <summary>The commit checked out, or null in a repository with no commits yet.</summary>
    public Task<string?> Head() => Read(r => r.Head.Tip?.Sha, () => Test("rev-parse", "--verify", "--quiet", "HEAD"));
    public Task<string> Branch() => Read(r => r.Info.IsHeadDetached ? "" : r.Head.FriendlyName, () => E("branch", "--show-current"));
    public Task<string?> RemoteUrl() => Read(NativeRemoteUrl, () => Test("remote", "get-url", "origin"));

    public Task<string> MainBranch() => Read(NativeMainBranch, MainBranchCli);

    private async Task<string> MainBranchCli()
    {
        if (await Test("symbolic-ref", "--short", "refs/remotes/origin/HEAD") is { } head) return head[(head.IndexOf('/') + 1)..];
        return await Test("rev-parse", "--verify", "--quiet", "refs/heads/main") != null ? "main"
            : await Test("rev-parse", "--verify", "--quiet", "refs/heads/master") != null ? "master" : "main";
    }

    /// <summary>Versions to push and to pull with respect to the known copy of the server.</summary>
    public Task<(int Forward, int Back)> Distance() => Read(NativeDistance, DistanceCli);

    private async Task<(int Forward, int Back)> DistanceCli()
    {
        var r = await Test("rev-list", "--left-right", "--count", "HEAD...@{upstream}");
        var p = r?.Split('\t', ' ');
        return p is { Length: >= 2 } ? (int.Parse(p[0]), int.Parse(p[^1])) : (0, 0);
    }

    /// <summary>Versions that touched a file (or the project), from the newest to the oldest.</summary>
    public Task<List<Version>> History(string? file, int maximum = 30) =>
        file != null && maximum > 1 ? HistoryCli(file, maximum)
            : Read(repo => Recent(repo, file, maximum), () => HistoryCli(file, maximum));

    private async Task<List<Version>> HistoryCli(string? file, int maximum)
    {
        var a = new List<string> { "log", $"--max-count={maximum}", "--format=%H%x09%an%x09%aI%x09%s" };
        if (file != null) a.Add("--follow");
        a.Add("--");
        a.Add(file ?? ".");
        return ReadLog(await Test([.. a]) ?? "");
    }

    /// <summary>One commit, by its id, or null if there is no such commit.</summary>
    public Task<Version?> VersionOf(string id) => Read<Version?>(
        repo => repo.Lookup<LibGit2Sharp.Commit>(id) is { } c ? Describe(c) : null, async () =>
        ReadLog(await Test("log", "--no-walk", "--format=%H%x09%an%x09%aI%x09%s", id, "--") ?? "").FirstOrDefault());

    /// <summary>The files a version changed, against the one before it (paths from the repository root).</summary>
    public Task<List<GitChange>> VersionChanges(string version) =>
        Read(repo => ChangedPaths(repo, version), () => VersionChangesCli(version));

    private async Task<List<GitChange>> VersionChangesCli(string version)
    {
        var r = await Test("diff-tree", "--no-commit-id", "--name-status", "-r", "--root", "-M", version) ?? "";
        var list = new List<GitChange>();
        foreach (var line in r.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = line.Split('\t');
            if (p.Length < 2 || p[0].Length == 0) continue;
            list.Add(p[0][0] switch
            {
                'R' or 'C' when p.Length >= 3 => new GitChange('A', p[2], p[1]),
                'A' => new GitChange('A', p[1]),
                'D' => new GitChange('D', p[1]),
                _ => new GitChange('M', p[1]),
            });
        }
        return list;
    }

    /// <summary>
    /// The commits of every branch (local and the server's) and tag, and HEAD, newest first and each after its children,
    /// with their parents and labels: what <see cref="GitGraph.Lay"/> draws.
    /// </summary>
    public Task<List<GraphCommit>> Graph(int maximum = 150) =>
        Read(repo => NativeGraph(repo, maximum), () => GraphCli(maximum));

    private async Task<List<GraphCommit>> GraphCli(int maximum)
    {
        var r = await Test("log", "HEAD", "--branches", "--remotes", "--tags", "--topo-order", $"--max-count={maximum}",
            "--format=%H%x1f%P%x1f%an%x1f%aI%x1f%D%x1f%s") ?? "";
        var list = new List<GraphCommit>();
        foreach (var line in r.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = line.Split('\x1f', 6);
            if (p.Length < 6) continue;
            list.Add(new(p[0], p[1].Split(' ', StringSplitOptions.RemoveEmptyEntries), p[2],
                DateTimeOffset.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture), p[5], GitGraph.ReadRefs(p[4])));
        }
        // a parent beyond the maximum is not drawn: its line would go down for ever
        var known = list.Select(c => c.Id).ToHashSet();
        return list.Select(c => c.Parents.All(known.Contains) ? c : c with { Parents = c.Parents.Where(known.Contains).ToList() }).ToList();
    }

    /// <summary>Tags, the newest first, with their date: an edition is &lt;manual&gt;/v&lt;version&gt;.</summary>
    public Task<List<(string Name, DateTimeOffset Date)>> Tags(string pattern = "refs/tags") =>
        Read(repo => NativeTags(repo, pattern), () => TagsCli(pattern));

    private async Task<List<(string Name, DateTimeOffset Date)>> TagsCli(string pattern)
    {
        var r = await Test("for-each-ref", "--sort=-creatordate", "--format=%(refname:short)%00%(creatordate:iso-strict)", pattern) ?? "";
        return r.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\0')).Where(p => p.Length == 2)
            .Select(p => (p[0], DateTimeOffset.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture))).ToList();
    }

    /// <summary>The commit where two branches (or versions) parted, or null if they share none.</summary>
    public Task<string?> MergeBase(string a, string b) =>
        Read(repo => NativeMergeBase(repo, a, b), () => Test("merge-base", a, b));

    /// <summary>
    /// The files that differ between two versions (a commit, a branch or a tag); <paramref name="to"/> null is the
    /// working copy. Only inside <paramref name="path"/> (from the repository root) if given, else the project folder.
    /// </summary>
    public async Task<List<GitChange>> ChangesBetween(string from, string? to, string? path = null)
    {
        var spec = path == null ? "." : FromRoot(path);
        var a = new List<string> { "diff", "--name-status", "-z", "-M", from };
        if (to != null) a.Add(to);
        a.Add("--");
        a.Add(spec);
        var diffTask = Execute(Folder, null, false, [.. a]);
        var untrackedTask = to == null
            ? Execute(Folder, null, false, "ls-files", "-z", "--others", "--exclude-standard", "--full-name", "--", spec)
            : null;
        if (untrackedTask != null) await Task.WhenAll(diffTask, untrackedTask);
        var parts = (await diffTask).Split('\0');
        var list = new List<GitChange>();
        for (var i = 0; i + 1 < parts.Length; i++)
        {
            var status = parts[i];
            if (status.Length == 0) continue;
            if (status[0] is 'R' or 'C' && i + 2 < parts.Length)
            {
                list.Add(new('A', parts[i + 2], parts[i + 1]));
                i += 2;
                continue;
            }
            list.Add(new(status[0] switch { 'A' => 'A', 'D' => 'D', _ => 'M' }, parts[++i]));
        }
        // with the working copy, the new files git does not track yet count too
        if (untrackedTask != null)
        {
            var untracked = await untrackedTask;
            list.AddRange(untracked.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(f => new GitChange('A', f)));
        }
        return list;
    }

    /// <summary>The last commit that touched a file, or null.</summary>
    public async Task<Version?> LastChange(string file) => (await History(file, 1)).FirstOrDefault();

    /// <summary>
    /// Who last changed each line of a file, from <c>git blame --porcelain</c>: lines changed in the working copy, and every
    /// line of a file git does not track yet, come from a commit that is <see cref="BlameCommit.Uncommitted"/>. The full
    /// message of each commit is read as well, for the card that shows it.
    /// </summary>
    public async Task<Blame> Blame(string file)
    {
        var path = Path.GetFullPath(file, Folder);
        var porcelain = await Test("blame", "--porcelain", "--", path);
        if (porcelain == null)
        {
            // not in any commit yet (new file, or a repository with no commits): all of it is uncommitted
            var count = File.Exists(path) ? CountLines(await File.ReadAllTextAsync(path)) : 0;
            return new([BlameCommit.NotCommitted], [.. Enumerable.Repeat(0, count)]);
        }
        var blame = ReadBlame(porcelain);
        var ids = blame.Commits.Where(c => !c.Uncommitted).Select(c => c.Id).ToList();
        if (ids.Count == 0) return blame;
        return await Read(repo => blame with
        {
            Commits = [.. blame.Commits.Select(c => c.Uncommitted ? c
                : c with { Message = repo.Lookup<LibGit2Sharp.Commit>(c.Id)?.Message.Trim() ?? c.Message })]
        }, () => BlameMessagesCli(blame, ids));
    }

    private async Task<Blame> BlameMessagesCli(Blame blame, List<string> ids)
    {
        var log = await Test(["log", "--no-walk=unsorted", "--format=%H%x1f%B%x1e", .. ids]) ?? "";
        var messages = new Dictionary<string, string>();
        foreach (var entry in log.Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = entry.TrimStart('\n').Split('\x1f', 2);
            if (p.Length == 2) messages[p[0]] = p[1].Trim();
        }
        return blame with { Commits = [.. blame.Commits.Select(c => messages.TryGetValue(c.Id, out var m) ? c with { Message = m } : c)] };
    }

    private static int CountLines(string text) => text.Length == 0 ? 0 : text.Split('\n').Length - (text.EndsWith('\n') ? 1 : 0);

    /// <summary>
    /// Reads the output of <c>git blame --porcelain</c> or <c>--line-porcelain</c>: each group starts with
    /// "&lt;commit&gt; &lt;original line&gt; &lt;final line&gt; [lines]", the commit's headers follow the first time it shows
    /// (always, with --line-porcelain), and a line that starts with a tab carries the text.
    /// </summary>
    public static Blame ReadBlame(string porcelain)
    {
        var commits = new List<BlameCommit>();
        var index = new Dictionary<string, int>();
        var lines = new List<int>();
        string? id = null;
        var final = 0;
        string author = "", summary = "", zone = "+0000";
        long time = 0;
        foreach (var raw in porcelain.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith('\t'))
            {
                if (id == null) continue;
                if (!index.TryGetValue(id, out var k))
                {
                    k = commits.Count;
                    index[id] = k;
                    commits.Add(new(id, author, Date(time, zone), summary));
                }
                while (lines.Count < final) lines.Add(k);
                lines[final - 1] = k;
                id = null;
                continue;
            }
            var space = line.IndexOf(' ');
            var head = space < 0 ? line : line[..space];
            var rest = space < 0 ? "" : line[(space + 1)..];
            if (head.Length == 40 && head.All(Uri.IsHexDigit))
            {
                id = head;
                var numbers = rest.Split(' ');
                final = numbers.Length > 1 && int.TryParse(numbers[1], out var f) ? f : lines.Count + 1;
                (author, summary, time, zone) = ("", "", 0, "+0000");
                continue;
            }
            switch (head)
            {
                case "author": author = rest; break;
                case "author-time": long.TryParse(rest, out time); break;
                case "author-tz": zone = rest; break;
                case "summary": summary = rest; break;
            }
        }
        return new(commits, lines);
    }

    private static DateTimeOffset Date(long seconds, string zone)
    {
        var offset = TimeSpan.Zero;
        if (zone.Length == 5 && int.TryParse(zone[1..3], out var h) && int.TryParse(zone[3..], out var m))
            offset = new TimeSpan(h, m, 0) * (zone[0] == '-' ? -1 : 1);
        return DateTimeOffset.FromUnixTimeSeconds(seconds).ToOffset(offset);
    }

    /// <summary>Which files a version changed, and how much.</summary>
    public Task<string> Summary(string version) => E("show", "--no-color", "--stat=80", "--format=%s%n", version);

    /// <summary>Differences of a file between a version and the working copy.</summary>
    public Task<string> Diff(string version, string file) => E("diff", "--no-color", "--unified=2", version, "--", file);

    /// <summary>Text of a file in a version.</summary>
    public async Task<string> Content(string version, string file)
    {
        var root = Path.GetFullPath(await Root());
        var relative = Path.GetRelativePath(root, Path.GetFullPath(file, Folder)).Replace(Path.DirectorySeparatorChar, '/');
        var files = await Contents(version, [relative]);
        return files.TryGetValue(relative, out var text) ? text.TrimEnd() : await E("show", $"{version}:{relative}");
    }

    /// <summary>Local branches, the most recently committed first.</summary>
    public Task<List<string>> Branches() => Read(
        repo => OrderedBranches(repo).Where(b => !b.IsRemote).Select(b => b.FriendlyName).ToList(), async () =>
        (await E("for-each-ref", "--sort=-committerdate", "--format=%(refname:short)", "refs/heads")).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList());

    /// <summary>Changed files inside the project folder (paths from the repository root), with their kind of change.</summary>
    public Task<List<GitChange>> ChangeList() => Read(Status, async () =>
        ReadStatus(await Execute(Folder, null, false, "status", "--porcelain=v2", "-z", "--untracked-files=all", "--", ".")).Changes);

    /// <summary>Files with uncommitted changes inside the project folder.</summary>
    public async Task<List<string>> Changes() => (await ChangeList()).Select(c => c.Path).ToList();

    /// <summary>
    /// The same, with their kind of change as VS Code marks it: M modified, A added (untracked too), D deleted; a rename
    /// counts as added with its new path.
    /// </summary>
    public async Task<List<(char Status, string RelativePath)>> ChangesWithStatus() =>
        (await ChangeList()).Select(c => (c.Status, c.Path)).ToList();

    /// <summary>
    /// Puts a file back as in the last version: what was modified or deleted goes back to it and what is new is deleted.
    /// <paramref name="path"/> is relative to the repository root, as <see cref="ChangesWithStatus"/> gives it.
    /// </summary>
    public async Task Discard(char state, string path)
    {
        var root = await Root();
        path = path.Trim('"');
        if (state == 'A')
        {
            await Test("rm", "--cached", "--quiet", "--", path);
            var file = Path.Combine(root, path);
            if (File.Exists(file)) File.Delete(file);
            return;
        }
        await Execute(root, "checkout", "HEAD", "--", path);
    }

    /// <summary>
    /// Discards what is not staged of a file, as <c>git restore</c> does: it goes back to what is staged (or to the last
    /// commit if nothing is), and an untracked file is deleted. What is staged stays.
    /// </summary>
    public async Task DiscardUnstaged(GitChange change)
    {
        if (change.WorkTree == 'A' && !change.Staged)
        {
            var file = Path.Combine(await Root(), change.Path);
            if (File.Exists(file)) File.Delete(file);
            return;
        }
        await E("restore", "--worktree", "--", FromRoot(change.Path));
    }

    /// <summary>Stages files or folders (git add, deletions too); paths from the repository root.</summary>
    public async Task Stage(IEnumerable<string> paths)
    {
        var specs = paths.Select(p => FromRoot(p.Trim('"'))).Distinct().ToList();
        if (specs.Count > 0) await E(["add", "-A", "--", .. specs]);
    }

    /// <summary>Takes files or folders out of the index, keeping their changes in the working copy (git restore --staged).</summary>
    public async Task Unstage(IEnumerable<string> paths)
    {
        var specs = paths.Select(p => FromRoot(p.Trim('"'))).Distinct().ToList();
        if (specs.Count == 0) return;
        // before the first commit there is no HEAD to go back to: the files simply leave the index
        if (await Test("rev-parse", "--verify", "--quiet", "HEAD") == null) await E(["rm", "--cached", "-r", "-q", "--", .. specs]);
        else await E(["restore", "--staged", "--", .. specs]);
    }

    /// <summary>Whether something is staged.</summary>
    public Task<bool> HasStaged() => Read(NativeHasStaged, async () => await Test("diff", "--cached", "--quiet") == null);

    /// <summary>
    /// A commit of what is staged, or with <paramref name="all"/> of every change in the project folder; it does not push.
    /// </summary>
    public async Task Commit(string message, bool all = false)
    {
        await EnsureNotMerging();
        if (all) await E("add", "-A", "--", ".");
        if (!await HasStaged()) throw new GitError(L.T("Git_NothingStaged"));
        await E("commit", "-q", "-m", message);
    }

    /// <summary>Brings every branch and tag from the server and forgets those deleted there; nothing local changes.</summary>
    public async Task FetchAll()
    {
        if (await RemoteUrl() == null) throw new GitError(L.T("Git_NoServer"));
        await Network("fetch", "--prune", "--tags", "origin");
    }

    /// <summary>
    /// Deletes a local branch. One with commits in no other branch (neither in the current one nor in its upstream) is
    /// refused with <see cref="GitUnmerged"/>, unless <paramref name="force"/>.
    /// </summary>
    public async Task DeleteBranch(string branch, bool force = false)
    {
        if (await Branch() == branch) throw new GitError(L.T("Git_CannotDeleteCurrent"));
        if (!force)
        {
            var upstream = await Test("rev-parse", "--abbrev-ref", branch + "@{upstream}");
            var merged = await Test("merge-base", "--is-ancestor", "refs/heads/" + branch, "HEAD") != null
                || (upstream != null && await Test("merge-base", "--is-ancestor", "refs/heads/" + branch, upstream) != null);
            if (!merged) throw new GitUnmerged(branch);
        }
        await E("branch", "-D", branch);
    }

    /// <summary>Merges a branch into the current one; clashes leave the merge half done, as <see cref="Update"/> does.</summary>
    public async Task<string> Merge(string branch)
    {
        await EnsureNotMerging();
        var before = await Test("rev-parse", "HEAD");
        try { await E("merge", "--no-edit", branch); }
        catch (GitError)
        {
            var files = await ConflictedFiles();
            if (files.Count == 0) throw;
            throw new GitConflict(files);
        }
        return await Test("rev-parse", "HEAD") == before ? L.T("Git_AlreadyMerged") : L.F("Git_Merged", branch, await Branch());
    }

    /// <summary>Switches to a branch of the server, creating the local one that tracks it.</summary>
    public async Task SwitchToRemote(string branch)
    {
        if (await Test("rev-parse", "--verify", "--quiet", "refs/heads/" + branch) != null) await E("switch", branch);
        else await E("switch", "--track", "origin/" + branch);
    }

    /// <summary>A new branch from the current commit, switched to; changes not committed go with it.</summary>
    public Task NewBranch(string name) => E("switch", "-c", name);

    /// <summary>Contents of a file in the last version (path from the repository root), or empty if it was not there.</summary>
    public async Task<string> OnLatestVersion(string path)
    {
        path = path.Trim('"');
        return (await Contents("HEAD", [path])).GetValueOrDefault(path)?.TrimEnd() ?? "";
    }

    /// <summary>A new repository on the main branch with everything in the folder as its first version.</summary>
    public static async Task<Git> Start(string folder, string note)
    {
        await Execute(folder, "init", "-b", "main");
        var git = new Git(folder);
        await git.E("add", "-A");
        await git.E("commit", "-q", "-m", note);
        return git;
    }

    /// <summary>A local version of everything changed, without pushing it.</summary>
    public async Task SaveLocal(string note)
    {
        await EnsureNotMerging();
        await E("add", "-A");
        await E("commit", "-q", "-m", note);
    }

    /// <summary>
    /// Links the repository to an empty server and pushes the current branch to it as the main one. The token is only used
    /// for this push, without keeping it: afterwards <see cref="Tokens"/> gives it to each call to the server.
    /// </summary>
    public async Task Publish(string url, string token)
    {
        if (await RemoteUrl() != null) throw new GitError(L.T("Git_AlreadyHasServer"));
        await E("remote", "add", "origin", url);
        try
        {
            var branch = await Branch();
            await Execute(Folder, WithToken(token), [.. TokenHelper, "push", "-u", "origin", branch]);
            await E("remote", "set-head", "origin", branch);
        }
        catch
        {
            await Test("remote", "remove", "origin");
            throw;
        }
    }

    /// <summary>Clones a repository; a token is used only for this clone (as in <see cref="Publish"/>).</summary>
    public static async Task Clone(string url, string target, string? token = null)
    {
        if (token == null || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            await Execute(Path.GetTempPath(), "clone", url, target);
        else
            await Execute(Path.GetTempPath(), WithToken(token), [.. TokenHelper, "clone", url, target]);
    }

    public Task<string> Update() => Update(true);

    public async Task<string> Update(bool allowAutoCommit)
    {
        if (await RemoteUrl() == null) throw new GitError(L.T("Git_NoServer"));
        await Network("fetch", "--prune", "--tags", "origin");
        if (await Test("rev-parse", "--abbrev-ref", "@{upstream}") == null) return L.T("Git_BranchNotOnServer");
        await EnsureNotMerging();
        // if what changed here and what comes in touch the same files, --autostash would leave the clashes in the stash
        // and look successful; in that case go straight to the merge with the three versions
        var local = (await ChangeList()).SelectMany(c => c.From == null ? [c.Path] : new[] { c.Path, c.From }).ToHashSet();
        var incoming = (await E("diff", "--name-only", "HEAD...@{upstream}")).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        try
        {
            if (incoming.Any(local.Contains)) throw new GitError(L.T("Git_LocalChangesClash"));
            // what the fetch brought, without asking the server again: a pull would fetch a second time
            await E("rebase", "--autostash");
        }
        catch (GitError)
        {
            await Test("rebase", "--abort");
            // the changes clash: merge, to resolve each clash with the three versions in view
            if ((await Changes()).Count > 0)
            {
                if (!allowAutoCommit) throw new GitError(L.T("Git_LocalChangesClash"));
                await SaveLocal(L.T("Git_LocalChangesBeforeUpdate"));
            }
            try { await E("merge", "--no-ff", "--no-edit", "@{upstream}"); }
            catch (GitError)
            {
                var files = await ConflictedFiles();
                if (files.Count == 0) { await Test("merge", "--abort"); throw; }
                throw new GitConflict(files);
            }
        }
        return L.T("Git_Updated");
    }

    /// <summary>Whether a merge is half done, with clashes to resolve or not finished.</summary>
    public async Task<bool> IsMerging() => await Test("rev-parse", "-q", "--verify", "MERGE_HEAD") != null;

    /// <summary>
    /// With a merge half done, nothing is committed or updated: "add -A" would close the merge with the conflict
    /// markers inside the files.
    /// </summary>
    private async Task EnsureNotMerging()
    {
        if (await IsMerging()) throw new GitConflict(await ConflictedFiles());
    }

    /// <summary>A path from the repository root as a Git pathspec, even if the project is in a subfolder.</summary>
    private static string FromRoot(string file) => ":(top)" + file;

    /// <summary>Which sides keep a file in conflict; the missing one deleted it.</summary>
    public async Task<(bool Mine, bool Server)> Sides(string file)
    {
        // each line: "mode object stage\tpath"
        var stages = (await E("ls-files", "-u", "--", FromRoot(file))).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('\t')[0].Split(' ')[^1]).ToHashSet();
        return (stages.Contains("2"), stages.Contains("3"));
    }

    public async Task<List<string>> ConflictedFiles() =>
        (await E("diff", "--name-only", "--diff-filter=U")).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>The three versions of a file in conflict: the common one, the local one and the server's.</summary>
    public async Task<(string Base, string Mine, string Server)> Versions(string file)
    {
        var stages = await ReadBlobsCli("", [$"1:{file}", $"2:{file}", $"3:{file}"], Encoding.UTF8.GetString);
        string V(int n) => stages.GetValueOrDefault($"{n}:{file}", "").Replace("\r\n", "\n");
        if (stages.Count == 0) throw new GitError($"Cannot read merge stages for {file}");
        return (V(1), V(2), V(3));
    }

    /// <summary>Saves the result for a file and marks it resolved.</summary>
    public async Task Resolve(string file, string content)
    {
        await File.WriteAllTextAsync(Path.Combine(await Root(), file), content);
        await E("add", "--", FromRoot(file));
    }

    /// <summary>Commits the merge locally. Publishing is a separate user choice.</summary>
    public async Task FinishMerge()
    {
        if ((await ConflictedFiles()).Count > 0) throw new GitError(L.T("Git_FilesToResolve"));
        if (await IsMerging()) await E("commit", "--no-edit");
    }

    /// <summary>A file before and after the changes of a branch (from where it left the target branch).</summary>
    public async Task<(string Before, string After)> BranchChanges(string branch, string target, string file)
    {
        try { await Fetch(branch, target); }
        catch (GitError) { }
        var base_ = await Test("merge-base", $"origin/{target}", $"origin/{branch}") ?? $"origin/{target}";
        async Task<string> V(string version)
        {
            try { return await Execute(Folder, null, false, "show", $"{version}:{file}"); }
            catch (GitError) { return ""; }
        }
        return (await V(base_), await V($"origin/{branch}"));
    }

    public async Task CancelMerge()
    {
        if (await IsMerging()) await E("merge", "--abort");
    }

    /// <summary>Resolves a file by keeping, whole, the own version or the server's.</summary>
    public async Task ResolveWithVersion(string file, bool mine)
    {
        var (withMine, withServer) = await Sides(file);
        if (mine ? !withMine : !withServer)
        {
            // that side deleted it: keeping its version means deleting it
            await E("rm", "-q", "--", FromRoot(file));
            return;
        }
        await E("checkout", mine ? "--ours" : "--theirs", "--", FromRoot(file));
        await E("add", "--", FromRoot(file));
    }

    /// <summary>
    /// A new branch, from the main one (updated if there is a server) or, with <paramref name="fromCurrent"/>, from the
    /// current commit. Uncommitted changes move to it. A name that is already a branch name ("fix/typo") is used as it is;
    /// one written in words ("Review changes") becomes proposal/review-changes and keeps the words as its
    /// description.
    /// </summary>
    public async Task<string> NewWorkItem(string name, bool fromCurrent = false)
    {
        name = name.Trim();
        var plain = System.Text.RegularExpressions.Regex.IsMatch(name, @"^(?!-)(?!.*(\.\.|//|@\{|\.lock$|/$|\.$))[A-Za-z0-9._/-]+$");
        var branch = plain ? name : "proposal/" + Paths.Slug(name);
        if (fromCurrent)
        {
            await NewBranch(branch);
            if (!plain) await E("config", $"branch.{branch}.description", name);
            return branch;
        }
        var main = await MainBranch();
        var source = main;
        if (await RemoteUrl() != null)
        {
            try { await Fetch(main); }
            catch (GitError) { }
            if (await Test("rev-parse", "--verify", "--quiet", "origin/" + main) != null) source = "origin/" + main;
        }
        await E("switch", "--no-track", "-c", branch, source);
        // the name as it was written, with accents and capitals, in the standard description of the branch
        if (!plain) await E("config", $"branch.{branch}.description", name);
        return branch;
    }

    /// <summary>Readable name of a branch: the one written when it was created or, failing that, the branch's.</summary>
    public async Task<string> WorkItemName(string branch) =>
        ReadableName(branch, await Test("config", "--get", $"branch.{branch}.description"));

    /// <summary>The name written when the branch was created or, failing that, the branch's.</summary>
    public static string ReadableName(string branch, string? description)
    {
        if (description?.Trim() is { Length: > 0 } written) return written;
        var name = (branch.StartsWith("proposal/") ? branch["proposal/".Length..] : branch).Replace('-', ' ');
        return name.Length > 0 ? char.ToUpperInvariant(name[0]) + name[1..] : name;
    }

    public Task Switch(string branch) => E("switch", branch);

    /// <summary>Commits the project's changes with a note and pushes them if there is a server.</summary>
    public async Task<string> SaveVersion(string note)
    {
        await EnsureNotMerging();
        var any = (await Changes()).Count > 0;
        if (any)
        {
            await E("add", "-A", "--", ".");
            await E("commit", "-m", note);
        }
        if (await RemoteUrl() == null) return any ? L.T("Git_VersionSaved") : L.T("Git_NoChanges");
        await Push();
        return any ? L.T("Git_VersionSavedAndPushed") : L.T("Git_NoNewChanges");
    }

    public async Task CommitEdition(string file, string note)
    {
        await EnsureNotMerging();
        var relative = Path.GetRelativePath(Folder, file).Replace('\\', '/');
        var changes = await Changes();
        if (changes.Any(path => path != relative))
            throw new InvalidOperationException(L.T("Publishing_RevisionChanged"));
        if (changes.Count != 0)
            await E("commit", "--only", "-m", note, "--", relative);
        if (await RemoteUrl() != null) await Push();
    }

    public Task<string?> TagCommit(string label) => Test("rev-parse", "--verify", "--quiet", $"refs/tags/{label}^{{commit}}");

    public async Task Push()
    {
        if (await RemoteUrl() == null) throw new GitError(L.T("Git_NoServer"));
        await Network("push", "-u", "origin", await Branch());
    }
    public async Task Tag(string label, string message, string revision = "HEAD") => await E("tag", "-a", label, "-m", message, revision);
    public async Task<bool> IsMergedInto(string branch, string target) =>
        await Test("merge-base", "--is-ancestor", "refs/heads/" + branch, "refs/heads/" + target) != null;

    public async Task RenameBranch(string branch, string name)
    {
        await EnsureNotMerging();
        await E("check-ref-format", "--branch", name);
        await E("branch", "-m", "--", branch, name);
    }

    public async Task CreateFrom(GitBranch branch, string name)
    {
        await EnsureNotMerging();
        await E("check-ref-format", "--branch", name);
        await E("branch", "--no-track", "--", name, (branch.Remote ? "refs/remotes/origin/" : "refs/heads/") + branch.Name);
    }

    public Task PublishBranch(string name) =>
        Network("push", "-u", "origin", $"refs/heads/{name}:refs/heads/{name}");

    public async Task<string?> RemoteTip(string name) =>
        await Test("rev-parse", "--verify", "refs/remotes/origin/" + name);

    public async Task DeleteRemote(string name, string expected)
    {
        await E("check-ref-format", "--branch", name);
        if (name is "master" or "main" or "HEAD" || name == await MainBranch() ||
            string.IsNullOrEmpty(expected) || expected != await RemoteTip(name))
            throw new GitError(L.T("Git_ProtectedTip"));
        await Network("push", $"--force-with-lease=refs/heads/{name}:{expected}", "origin", ":refs/heads/" + name);
    }

    public Task StashChanges() => E("stash", "push", "--include-untracked", "-m", "Textra", "--", ".");
    public Task RestoreStash() => E("stash", "apply", "--index", "stash@{0}");
    public Task<string> ConflictSide(string revision) => E("log", "-1", "--format=%h · %an · %s", revision);
    public Task<byte[]> ConflictImage(string file, bool mine) =>
        Run(Folder, null, null, ["show", $":{(mine ? 2 : 3)}:{file}"]);

    public Task PushTag(string label) => Network("push", "origin", label);

    /// <summary>Date of a manual's last tag, or null if it was never published.</summary>
    public async Task<(string Label, DateTimeOffset Date)?> LastEdition(string manual)
    {
        var line = await Test("for-each-ref", "--sort=-creatordate", "--count=1", "--format=%(refname:short)|%(creatordate:iso-strict)", $"refs/tags/{manual}/v*");
        if (string.IsNullOrEmpty(line)) return null;
        var p = line.Split('|');
        return (p[0], DateTimeOffset.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture));
    }

    public async Task<List<string>> Notes(string? from) =>
        (await E("log", "--no-merges", "--format=%s", from == null ? "HEAD" : $"{from}..HEAD", "--", "."))
        .Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
}

/// <summary>What git needs before the app can save work: to be installed, and to know who signs.</summary>
public sealed record GitSetup(string? Version, string Name, string Email)
{
    public bool Installed => Version != null;
    public bool HasIdentity => Name.Length > 0 && Email.Length > 0;
    public bool Ready => Installed && HasIdentity;
}

/// <summary>How the server is reached, and the error if it does not answer.</summary>
public sealed record RemoteAccess(string Url, bool Ssh, bool WithSession, string? Error)
{
    public bool Works => Error == null;
}
