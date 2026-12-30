using System.Text.Json;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// Inline blame: the editor shows, faint at the end of the block with the cursor, who changed it last, when and why.
/// The app reads git blame for the open topic in the background, keeps it per file and commit checked out, and sends the
/// editor one commit per line of the body (the front matter's lines taken off).
/// </summary>
internal sealed partial class GitWorkspace
{
    private const int MaxBlameCacheEntries = 32;
    private Task? _blameRefresh;
    private bool _blameAgain;
    private readonly Dictionary<string, LinkedListNode<(string Key, JsonElement Data)>> _blameCache = [];
    private readonly LinkedList<(string Key, JsonElement Data)> _blameOrder = [];

    internal Task RefreshBlame()
    {
        if (_blameRefresh is { IsCompleted: false })
        {
            _blameAgain = true;
            return _blameRefresh;
        }
        return _blameRefresh = shell.Try(ReadBlame);
    }

    private bool TryGetCachedBlame(string key, out JsonElement data)
    {
        if (_blameCache.TryGetValue(key, out var node))
        {
            _blameOrder.Remove(node);
            _blameOrder.AddFirst(node);
            data = node.Value.Data;
            return true;
        }
        data = default;
        return false;
    }

    private void CacheBlame(string key, JsonElement data)
    {
        if (_blameCache.TryGetValue(key, out var existing))
        {
            _blameOrder.Remove(existing);
            _blameCache.Remove(key);
        }
        var node = new LinkedListNode<(string Key, JsonElement Data)>((key, data));
        _blameOrder.AddFirst(node);
        _blameCache[key] = node;
        while (_blameCache.Count > MaxBlameCacheEntries && _blameOrder.Last is { } oldest)
        {
            _blameOrder.RemoveLast();
            _blameCache.Remove(oldest.Value.Key);
        }
    }

    private async Task ReadBlame()
    {
        do
        {
            _blameAgain = false;
            if (!shell.CurrentSettings.InlineBlame || shell.Session.ActiveProject == null || shell.Session.ActiveManual == null || shell.Session.TopicPath == null || !HasReadStatus || Snapshot == null)
            {
                await shell.ActiveEditor.SetBlame(null);
                continue;
            }
            var topic = shell.Session.TopicPath;
            var file = shell.Session.FileOf(topic);
            var git = new Git(shell.Session.ActiveProject.Root);
            JsonElement? data;
            try
            {
                var info = new FileInfo(file);
                var key = $"{file}|{await git.Head()}|{info.LastWriteTimeUtc.Ticks}|{(info.Exists ? info.Length : -1)}";
                if (TryGetCachedBlame(key, out var cached))
                    data = cached;
                else
                {
                    var blame = await git.Blame(file);
                    var built = await Task.Run(() => BlameData(file, blame));
                    CacheBlame(key, built);
                    data = built;
                }
            }
            catch (Exception e) when (e is GitError or IOException or System.ComponentModel.Win32Exception)
            {
                MainWindow.Register("blame: " + e.Message);
                data = null;
            }
            if (shell.Session.TopicPath != topic) continue;
            await shell.ActiveEditor.SetBlame(data);
        }
        while (_blameAgain);
    }

    /// <summary>What the editor needs: for each line of the body the index of its commit, and the commits as shown.</summary>
    private static JsonElement BlameData(string file, Blame blame)
    {
        var source = SourceText.Analyze(Text.Read(file));
        var before = source.Header.Length == 0 ? source.Separator : $"---\n{source.Header}---\n{source.Separator}";
        var offset = before.Count(c => c == '\n');
        var body = source.Body.Split('\n');
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        return JsonSerializer.SerializeToElement(new
        {
            // a blank line between blocks says nothing about who wrote them
            lines = blame.Lines.Skip(offset).Select((c, i) => i < body.Length && string.IsNullOrWhiteSpace(body[i]) ? -1 : c).ToList(),
            commits = blame.Commits.Select(c => c.Uncommitted
                ? new { id = "", @short = "", author = "", when = "", date = "", time = 0L, summary = "", message = "", uncommitted = true }
                : new
                {
                    id = c.Id, @short = c.Id[..8], author = c.Author, when = ProjectSidebar.Ago(c.Date), date = c.Date.LocalDateTime.ToString("g", culture), time = c.Date.ToUnixTimeSeconds(),
                    summary = c.Summary, message = c.Message ?? c.Summary, uncommitted = false,
                }).ToList(),
        });
    }

    /// <summary>The editor's "Show this commit": what that commit changed, with the open topic first.</summary>
    internal async Task ShowBlameCommit(string id)
    {
        if (Git is not { } git || shell.Session.TopicPath == null) return;
        if (id.Length == 0) { await ShowUncommitted(await RelativeToRoot(shell.Session.FileOf(shell.Session.TopicPath))); return; }
        var version = await git.VersionOf(id);
        if (version == null) return;
        await ShowProjectVersion(version, await RelativeToRoot(shell.Session.FileOf(shell.Session.TopicPath)));
    }

    private async Task<string> RelativeToRoot(string file) =>
        Path.GetRelativePath(Path.GetFullPath(await Git!.Root()), Path.GetFullPath(file)).Replace('\\', '/');

    /// <summary>Turns inline blame on or off, from the editor's button, the palette or settings.</summary>
    internal async Task ToggleBlame(bool? on = null)
    {
        shell.CurrentSettings.InlineBlame = on ?? !shell.CurrentSettings.InlineBlame;
        shell.CurrentSettings.Save();
        await shell.ConfigureEditor();
        await RefreshBlame();
        shell.Report(shell.CurrentSettings.InlineBlame ? L.T("Shell_BlameOn") : L.T("Shell_BlameOff"));
    }
}
