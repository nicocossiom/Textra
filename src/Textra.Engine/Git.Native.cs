using LibGit2Sharp;

namespace Textra.Engine;

public sealed partial class Git
{
    // One handle per read: no shared index snapshots or native objects crossing threads.
    // Git owns operations with worktree filters, unmerged indexes or unsupported repository formats.
    private async Task<T> Read<T>(Func<Repository, T> read, Func<Task<T>> cli)
    {
        try
        {
            return await Task.Run(() =>
            {
                var location = Repository.Discover(Folder);
                if (location == null) throw new UseGit();
                using var repo = new Repository(location);
                if (repo.Info.IsBare) throw new UseGit();
                return read(repo);
            }).ConfigureAwait(false);
        }
        catch (Exception e) when (e is UseGit or LibGit2SharpException or IOException or UnauthorizedAccessException
            or DllNotFoundException or BadImageFormatException or TypeInitializationException)
        {
            return await cli().ConfigureAwait(false);
        }
    }

    private sealed class UseGit : Exception;

    private static string WorkingDirectory(Repository repo) =>
        Path.TrimEndingDirectorySeparator(repo.Info.WorkingDirectory).Replace('\\', '/');

    private string Relative(Repository repo, string path) =>
        Path.GetRelativePath(WorkingDirectory(repo), Path.GetFullPath(path, Path.GetFullPath(Folder))).Replace('\\', '/');

    private static Version Describe(Commit c) => new(c.Sha, c.Author.Name, c.Author.When, c.MessageShort);

    // Skip merges that are identical to one parent for this path. Delegate complex
    // history simplification and rename following to git log rather than guessing.
    private List<Version> Recent(Repository repo, string? file, int maximum)
    {
        var path = Relative(repo, file ?? ".");
        if (path.StartsWith("../", StringComparison.Ordinal)) throw new UseGit();
        var result = new List<Version>();
        var commit = repo.Head.Tip;
        for (int visited = 0; commit != null && result.Count < maximum; visited++)
        {
            if (visited >= 256) throw new UseGit();
            var parents = commit.Parents.ToArray();
            string? Key(Commit c) => path == "." ? c.Tree.Sha
                : c.Tree[path] is { } entry ? $"{entry.Mode}:{entry.Target.Sha}" : null;
            var key = Key(commit);
            var same = parents.FirstOrDefault(p => Key(p) == key);
            if (same != null) { commit = same; continue; }
            if (parents.Length > 1)
                throw new UseGit();
            if (key != null || parents.Length > 0) result.Add(Describe(commit));
            commit = parents.FirstOrDefault();
        }
        return result;
    }

    private List<GitChange> Status(Repository repo)
    {
        var directory = Relative(repo, ".");
        var status = repo.RetrieveStatus(new StatusOptions
        {
            IncludeUntracked = true, RecurseUntrackedDirs = true, IncludeIgnored = false,
            DetectRenamesInIndex = true, DetectRenamesInWorkDir = false,
            PathSpec = directory == "." ? null : new[] { directory }, DisablePathSpecMatch = true
        });
        var changes = new List<GitChange>();
        foreach (var item in status)
        {
            var flags = item.State;
            bool Has(FileStatus bits) => (flags & bits) != 0;
            if (Has(FileStatus.Conflicted | FileStatus.Unreadable) ||
                (Has(FileStatus.DeletedFromIndex) && Has(FileStatus.NewInWorkdir))) throw new UseGit();
            // The index contains an LFS pointer while the working file can be a hydrated image.
            // Only git status can apply the configured clean filter to that file.
            if (Has(FileStatus.ModifiedInWorkdir) && repo.Index[item.FilePath] is { } entry &&
                repo.Lookup<Blob>(entry.Id) is { Size: <= 1024 } blob &&
                blob.GetContentText().StartsWith("version https://git-lfs.github.com/spec/v1", StringComparison.Ordinal))
                throw new UseGit();
            var index = Has(FileStatus.DeletedFromIndex) ? 'D'
                : Has(FileStatus.NewInIndex | FileStatus.RenamedInIndex) ? 'A'
                : Has(FileStatus.ModifiedInIndex | FileStatus.TypeChangeInIndex) ? 'M' : ' ';
            var work = Has(FileStatus.DeletedFromWorkdir) ? 'D' : Has(FileStatus.NewInWorkdir) ? 'A'
                : Has(FileStatus.ModifiedInWorkdir | FileStatus.TypeChangeInWorkdir) ? 'M' : ' ';
            if (index == ' ' && work == ' ') continue;
            var kind = index == 'D' || work == 'D' ? 'D' : index == 'A' || work == 'A' ? 'A' : 'M';
            changes.Add(new(kind, item.FilePath, item.HeadToIndexRenameDetails?.OldFilePath, index, work));
        }
        return changes.OrderBy(c => c.Index == ' ' && c.WorkTree == 'A').ThenBy(c => c.Path, StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<Branch> OrderedBranches(Repository repo) =>
        repo.Branches.OrderByDescending(b => b.Tip?.Committer.When).ThenBy(b => b.CanonicalName, StringComparer.Ordinal);

    private (GitSnapshot?, bool) NativeSnapshot(Repository repo)
    {
        var current = repo.Info.IsHeadDetached ? "" : repo.Head.FriendlyName;
        var locals = new List<GitBranch>();
        var remotes = new List<string>();
        var descriptions = new Dictionary<string, string>();
        foreach (var b in OrderedBranches(repo))
        {
            var name = b.FriendlyName;
            if (b.IsRemote)
            {
                if (name.StartsWith("origin/", StringComparison.Ordinal) && name != "origin/HEAD") remotes.Add(name[7..]);
                continue;
            }
            var upstream = b.TrackedBranch;
            if (upstream == null && repo.Config.Get<string>($"branch.{name}.merge") != null) throw new UseGit();
            var tracking = upstream == null ? null : b.TrackingDetails;
            locals.Add(new(name, false, name == current, upstream?.FriendlyName, tracking?.AheadBy ?? 0, tracking?.BehindBy ?? 0));
            if (repo.Config.Get<string>($"branch.{name}.description") is { } desc) descriptions[name] = desc.Value.Trim();
        }
        var names = locals.Select(b => b.Name).ToList();
        var active = locals.FirstOrDefault(b => b.Current);
        var target = repo.Refs["refs/remotes/origin/HEAD"]?.TargetIdentifier;
        var main = target?.StartsWith("refs/remotes/origin/", StringComparison.Ordinal) == true ? target["refs/remotes/origin/".Length..]
            : names.Contains("main") || !names.Contains("master") ? "main" : "master";
        var remote = repo.Config.Get<string>("remote.origin.url")?.Value.Trim();
        List<Version>? recent;
        try { recent = Recent(repo, null, 8); }
        catch (UseGit) { recent = null; }
        return (new GitSnapshot(WorkingDirectory(repo), current, main, remote, active?.Upstream != null,
            active?.Ahead ?? 0, active?.Behind ?? 0, Status(repo), File.Exists(Path.Combine(repo.Info.Path, "MERGE_HEAD")), names, descriptions)
        {
            AllBranches = [.. locals, .. remotes.Where(r => !names.Contains(r) && !locals.Any(l => l.Upstream == "origin/" + r))
                .Select(r => new GitBranch(r, true, false, null, 0, 0))],
            Recent = recent ?? []
        }, recent == null);
    }

    private static List<GitChange> ChangedPaths(Repository repo, string revision)
    {
        var commit = repo.Lookup<Commit>(revision) ?? throw new UseGit();
        var parents = commit.Parents.ToArray();
        if (parents.Length > 1) return []; // diff-tree without -m skips merge commits.
        using var diff = repo.Diff.Compare<TreeChanges>(parents.FirstOrDefault()?.Tree, commit.Tree,
            new CompareOptions { Similarity = SimilarityOptions.None });
        // Use the same rename classification as Git when there are candidates to pair.
        if (diff.Added.Any() && diff.Deleted.Any()) throw new UseGit();
        return diff.Select(d => new GitChange(d.Status switch
        {
            ChangeKind.Added => 'A', ChangeKind.Deleted => 'D', _ => 'M'
        }, d.Path)).ToList();
    }

    private static string? NativeRemoteUrl(Repository repo)
    {
        var remote = repo.Config.Get<string>("remote.origin.url")?.Value.Trim();
        return string.IsNullOrEmpty(remote) ? null : remote;
    }

    private static string NativeMainBranch(Repository repo)
    {
        var target = repo.Refs["refs/remotes/origin/HEAD"]?.TargetIdentifier;
        if (target?.StartsWith("refs/remotes/origin/", StringComparison.Ordinal) == true)
            return target["refs/remotes/origin/".Length..];
        if (repo.Refs["refs/heads/main"] != null) return "main";
        if (repo.Refs["refs/heads/master"] != null) return "master";
        return "main";
    }

    private static (int Forward, int Back) NativeDistance(Repository repo)
    {
        if (repo.Info.IsHeadDetached || repo.Head.TrackedBranch == null) return (0, 0);
        var tracking = repo.Head.TrackingDetails;
        return (tracking.AheadBy ?? 0, tracking.BehindBy ?? 0);
    }

    private static bool NativeHasStaged(Repository repo)
    {
        if (repo.Head.Tip == null) return repo.Index.Count > 0;
        using var diff = repo.Diff.Compare<TreeChanges>(repo.Head.Tip.Tree, DiffTargets.Index);
        return diff.Count > 0;
    }

    private static string? NativeMergeBase(Repository repo, string a, string b)
    {
        var ca = repo.Lookup<Commit>(a) ?? repo.Tags[a]?.PeeledTarget as Commit ?? throw new UseGit();
        var cb = repo.Lookup<Commit>(b) ?? repo.Tags[b]?.PeeledTarget as Commit ?? throw new UseGit();
        return repo.ObjectDatabase.FindMergeBase(ca, cb)?.Sha;
    }

    private static List<(string Name, DateTimeOffset Date)> NativeTags(Repository repo, string pattern)
    {
        string? prefix = null;
        if (pattern == "refs/tags") prefix = "refs/tags/";
        else if (pattern.EndsWith('*') && pattern.IndexOfAny(['*', '?', '[']) == pattern.Length - 1)
            prefix = pattern[..^1];
        else if (pattern.IndexOfAny(['*', '?', '[']) < 0)
            prefix = pattern;
        else
            throw new UseGit();

        var results = new List<(string Name, DateTimeOffset Date)>();
        foreach (var tag in repo.Tags)
        {
            if (prefix != null && !tag.CanonicalName.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            DateTimeOffset date;
            if (tag.IsAnnotated && tag.Annotation != null)
                date = tag.Annotation.Tagger.When;
            else if (tag.PeeledTarget is Commit c)
                date = c.Committer.When;
            else
                throw new UseGit();
            results.Add((tag.FriendlyName, date));
        }
        return results.OrderByDescending(t => t.Date).ThenBy(t => t.Name, StringComparer.Ordinal).ToList();
    }

    private static List<GraphCommit> NativeGraph(Repository repo, int maximum)
    {
        var tips = new List<Commit>();
        var refsBySha = new Dictionary<string, List<GitRef>>(StringComparer.Ordinal);
        void AddRef(string sha, GitRef r)
        {
            if (!refsBySha.TryGetValue(sha, out var list)) refsBySha[sha] = list = [];
            list.Add(r);
        }
        var headBranch = repo.Info.IsHeadDetached ? null : repo.Head.FriendlyName;
        if (repo.Head.Tip is { } headTip)
        {
            tips.Add(headTip);
            if (headBranch != null) AddRef(headTip.Sha, new(headBranch, GitRefKind.Head));
        }
        foreach (var branch in repo.Branches)
        {
            if (branch.Tip is not { } tip) continue;
            tips.Add(tip);
            var name = branch.FriendlyName;
            if (branch.IsRemote)
            {
                if (name == "HEAD" || name.EndsWith("/HEAD", StringComparison.Ordinal)) continue;
                AddRef(tip.Sha, new(name, name.StartsWith("origin/", StringComparison.Ordinal) ? GitRefKind.Remote : GitRefKind.Local));
            }
            else if (name != headBranch)
                AddRef(tip.Sha, new(name, GitRefKind.Local));
        }
        foreach (var tag in repo.Tags)
        {
            if (tag.PeeledTarget is not Commit commit) continue;
            tips.Add(commit);
            AddRef(commit.Sha, new(tag.FriendlyName, GitRefKind.Tag));
        }
        if (tips.Count == 0) return [];
        var filter = new CommitFilter
        {
            SortBy = CommitSortStrategies.Topological,
            IncludeReachableFrom = tips.DistinctBy(c => c.Sha).ToList(),
        };
        var list = new List<GraphCommit>();
        foreach (var c in repo.Commits.QueryBy(filter))
        {
            if (list.Count >= maximum) break;
            list.Add(new(
                c.Sha,
                c.Parents.Select(p => p.Sha).ToList(),
                c.Author.Name,
                c.Author.When,
                c.MessageShort,
                refsBySha.TryGetValue(c.Sha, out var refs) ? refs : []));
        }
        var known = list.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        return list.Select(c => c.Parents.All(known.Contains) ? c : c with { Parents = c.Parents.Where(known.Contains).ToList() }).ToList();
    }

    private static Dictionary<string, string> Blobs(Repository repo, string revision, IReadOnlyCollection<string> paths,
        Func<byte[], int, int, string> decode)
    {
        var result = new Dictionary<string, string>();
        var tree = repo.Lookup<Commit>(revision)?.Tree ?? throw new UseGit();
        foreach (var path in paths.Distinct())
        {
            if (string.IsNullOrEmpty(path) || path.Contains('\n') || path.Contains('\r')) continue;
            if (tree[path] is not { } entry || entry.TargetType != TreeEntryTargetType.Blob) continue;
            var blob = (Blob)entry.Target;
            using var stream = blob.GetContentStream();
            var data = new byte[checked((int)blob.Size)];
            stream.ReadExactly(data);
            result[path] = decode(data, 0, data.Length);
        }
        return result;
    }
}
