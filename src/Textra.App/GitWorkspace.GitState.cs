using Avalonia.Controls;
using Avalonia.Threading;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// What the work and review panels and the status bar show of Git and GitLab, read in the background and kept: the
/// panels draw at once from it, with a loading bar while it is being read again, and never wait for a click.
/// </summary>
internal sealed partial class GitWorkspace(MainWindow shell)
{
    /// <summary>The last state read; null if not read yet or the project is not in a repository (<see cref="HasReadStatus"/>).</summary>
    internal GitSnapshot? Snapshot { get; private set; }
    internal bool HasReadStatus { get; private set; }
    private DateTime _gitReadAt;
    private Task? _gitRefresh;
    private bool _gitAgain;
    private bool _gitReading;

    /// <summary>The changed files laid out like the tree, read with the state.</summary>
    private List<Changed> _changeList = [];

    /// <summary>The open topic's versions (file and list); null until they are read.</summary>
    private (string File, List<Textra.Engine.Version> Versions)? _topicHistory;
    private Task? _historyRefresh;
    private bool _historyAgain;

    /// <summary>Open merge requests; null until read (or with no server).</summary>
    internal List<MergeRequest>? MergeRequests { get; private set; }
    /// <summary>Whether the project has a GitLab server with a token; null until known.</summary>
    internal bool? HasServer { get; private set; }
    internal string? ServerErrorMessage { get; private set; }
    private DateTime _serverReadAt;
    private Task? _serverRefresh;
    private bool _serverAgain;
    private bool _serverReading;

    private DispatcherTimer? _serverTimer;
    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _changedOnDisk;

    internal void PrepareGitState()
    {
        // what changed outside the app (another editor, a terminal, a teammate's merge) shows when coming back to it
        shell.Activated += (_, _) =>
        {
            if (shell.Session.ActiveProject == null) return;
            if (DateTime.UtcNow - _gitReadAt > TimeSpan.FromSeconds(3)) _ = RefreshGit();
            if (DateTime.UtcNow - _serverReadAt > TimeSpan.FromSeconds(60)) _ = RefreshServer();
        };
        // others' merge requests, now and then while the window is open
        _serverTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
        _serverTimer.Tick += (_, _) => { if (shell.Session.ActiveProject != null && shell.IsActive) _ = RefreshServer(); };
        _serverTimer.Start();
        // files changed on disk by something else (another editor, a terminal's git) are read again shortly after
        _changedOnDisk = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _changedOnDisk.Tick += (_, _) =>
        {
            _changedOnDisk.Stop();
            if (shell.Session.ActiveProject == null) return;
            _ = RefreshGit();
            try { shell.Session.CheckExternalChange(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { shell.Report(e.Message); }
        };
    }

    internal void Dispose()
    {
        _serverTimer?.Stop();
        _changedOnDisk?.Stop();
        _watcher?.Dispose();
        _watcher = null;
    }

    /// <summary>Watches the project's folder (and its .git) for changes made outside the app.</summary>
    private void WatchProject()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (shell.Session.ActiveProject == null || !Directory.Exists(shell.Session.ActiveProject.Root)) return;
        try
        {
            var outputPrefix = shell.Session.ActiveProject.OutputFolder.Replace('\\', '/').TrimEnd('/') + "/";
            var w = new FileSystemWatcher(shell.Session.ActiveProject.Root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
            void Changed(string path)
            {
                // Ignore git read artifacts, generated output/ previews/PDF builds and atomic temp files so background builds never trigger Git refresh loops.
                var p = path.Replace('\\', '/');
                if (p.Contains("/.git/objects/") || p.Contains("/.git/logs/")
                    || p.StartsWith(outputPrefix, StringComparison.OrdinalIgnoreCase)
                    || p.EndsWith(".lock", StringComparison.Ordinal)
                    || p.EndsWith(".tmp", StringComparison.Ordinal)) return;
                Dispatcher.UIThread.Post(() => { _changedOnDisk?.Stop(); _changedOnDisk?.Start(); });
            }
            w.Changed += (_, e) => Changed(e.FullPath);
            w.Created += (_, e) => Changed(e.FullPath);
            w.Deleted += (_, e) => Changed(e.FullPath);
            w.Renamed += (_, e) => Changed(e.FullPath);
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { MainWindow.Register("watcher: " + e.Message); }
    }

    /// <summary>Another project: what was read of the previous one no longer counts.</summary>
    internal void ForgetGitState()
    {
        Snapshot = null;
        HasReadStatus = false;
        _changeList = [];
        _topicHistory = null;
        MergeRequests = null;
        HasServer = null;
        ServerErrorMessage = null;
        _gitReadAt = _serverReadAt = default;
        _remote = null;
        WatchProject();
        RenderWork();
        shell.Navigation.RenderReview();
    }

    /// <summary>The state, reading it first if it has not been read yet.</summary>
    internal async Task<GitSnapshot?> GitState()
    {
        // a read already running will do: asking for another would read twice
        if (!HasReadStatus) await (_gitRefresh is { IsCompleted: false } running ? running : RefreshGit());
        return Snapshot;
    }

    /// <summary>
    /// Reads Git's state again and redraws what shows it. Calls while one is running wait for one more read after it,
    /// not for one each.
    /// </summary>
    internal Task RefreshGit()
    {
        if (_gitRefresh is { IsCompleted: false })
        {
            _gitAgain = true;
            return _gitRefresh;
        }
        return _gitRefresh = ReadGit();
    }

    private async Task ReadGit()
    {
        _gitReading = true;
        ShowLoading();
        try
        {
            await ReadGitRounds();
        }
        finally
        {
            _gitReading = false;
            ShowLoading();
        }
    }

    private async Task ReadGitRounds()
    {
        do
        {
            _gitAgain = false;
            var project = shell.Session.ActiveProject;
            GitSnapshot? state = null;
            List<Changed> list = [];
            try
            {
                if (project != null && await new Git(project.Root).Snapshot() is { } s)
                {
                    state = s;
                    list = await LayOutChanges(new Git(project.Root), s);
                }
            }
            catch (Exception e) when (e is GitError or System.ComponentModel.Win32Exception)
            {
                MainWindow.Register("git: " + e.Message);
                shell.Report(e.Message.Split('\n')[0]);
            }
            if (project != shell.Session.ActiveProject) continue;
            var remoteBefore = Snapshot?.RemoteUrl;
            bool baselineChanged = Snapshot?.Root != state?.Root || Snapshot?.Branch != state?.Branch ||
                Snapshot?.Recent.FirstOrDefault()?.Id != state?.Recent.FirstOrDefault()?.Id;
            Snapshot = state;
            if (shell.CurrentSettings.GitGutter && baselineChanged) RefreshGutters();
            _changeList = list;
            HasReadStatus = true;
            _gitReadAt = DateTime.UtcNow;
            RenderGitStatus();
            RenderWork();
            // the server, the first time or if the remote changed (publishing to GitLab)
            if (HasServer == null || state?.RemoteUrl != remoteBefore) _ = RefreshServer();
            _ = RefreshTopicHistory();
        }
        while (_gitAgain);
    }

    /// <summary>The open topic's versions, for the work panel.</summary>
    internal Task RefreshTopicHistory()
    {
        if (_historyRefresh is { IsCompleted: false })
        {
            _historyAgain = true;
            return _historyRefresh;
        }
        return _historyRefresh = ReadTopicHistory();
    }

    private async Task ReadTopicHistory()
    {
        do
        {
            _historyAgain = false;
            if (shell.Session.ActiveProject == null || shell.Session.ActiveManual == null || shell.Session.TopicPath == null || !HasReadStatus || Snapshot == null) { _topicHistory = null; ShowLastChange(null); _ = RefreshBlame(); continue; }
            var file = shell.Session.FileOf(shell.Session.TopicPath);
            List<Textra.Engine.Version> versions;
            try { versions = await new Git(shell.Session.ActiveProject.Root).History(file, 1); }
            catch (Exception e) when (e is GitError or System.ComponentModel.Win32Exception) { versions = []; }
            if (shell.Session.TopicPath == null || shell.Session.FileOf(shell.Session.TopicPath) != file) continue;
            _topicHistory = (file, versions);
            // the editor shows when the topic was last saved, and opens its history; the status bar, who and why
            var last = versions.FirstOrDefault();
            ShowLastChange(last);
            _ = RefreshBlame();
            await shell.ActiveEditor.SetHistory(new(versions.Count, last?.Note ?? "", last?.Author ?? "",
                last == null ? "" : ProjectSidebar.Ago(last.Date)));
        }
        while (_historyAgain);
    }

    /// <summary>Who changed the open topic last, when and with what message, in the status bar; a click opens its history.</summary>
    private void ShowLastChange(Textra.Engine.Version? last)
    {
        var button = shell.C<Button>("StatusLastChange");
        button.IsVisible = last != null;
        if (last == null) return;
        var text = L.F("Shell_LastChange", last.Author, ProjectSidebar.Ago(last.Date));
        shell.C<TextBlock>("StatusLastChangeText").Text = text;
        ToolTip.SetTip(button, L.F("Shell_LastChangeTip", last.Note, last.Author, last.Date.LocalDateTime.ToString("g", System.Globalization.CultureInfo.CurrentCulture)));
        Avalonia.Automation.AutomationProperties.SetName(button, text);
    }

    /// <summary>Open merge requests from GitLab; without <paramref name="force"/>, not if read less than 5 seconds ago.</summary>
    internal Task RefreshServer(bool force = false)
    {
        if (_serverRefresh is { IsCompleted: false })
        {
            _serverAgain |= force;
            return _serverRefresh;
        }
        if (!force && MergeRequests != null && DateTime.UtcNow - _serverReadAt < TimeSpan.FromSeconds(5)) return Task.CompletedTask;
        return _serverRefresh = ReadServer();
    }

    private async Task ReadServer()
    {
        _serverReading = true;
        ShowLoading();
        try
        {
            await ReadServerRounds();
        }
        finally
        {
            _serverReading = false;
            ShowLoading();
        }
    }

    private async Task ReadServerRounds()
    {
        do
        {
            _serverAgain = false;
            var project = shell.Session.ActiveProject;
            var state = await GitState();
            IServer? server = null;
            List<MergeRequest>? list = null;
            string? error = null;
            try
            {
                server = state?.RemoteUrl is { } url ? await shell.CurrentSettings.Server(url) : null;
                if (server != null) list = await server.Pending();
            }
            catch (Exception e) when (e is ServerError or HttpRequestException or TaskCanceledException)
            {
                MainWindow.Register("pending merge requests: " + e.Message);
                error = e.Message.Split('\n')[0];
            }
            if (project != shell.Session.ActiveProject) continue;
            HasServer = server != null;
            ServerErrorMessage = error;
            // a failure keeps what was read before: it is shown with the error
            if (list != null || server == null) MergeRequests = list ?? [];
            _serverReadAt = DateTime.UtcNow;
            shell.Navigation.Badge("ReviewBadge", MergeRequests?.Count ?? 0);
            RenderWork();
            shell.Navigation.RenderReview();
        }
        while (_serverAgain);
    }

    /// <summary>The loading bars of the panels, while something of theirs is being read.</summary>
    internal void ShowLoading()
    {
        shell.C<ProgressBar>("WorkLoading").IsVisible = _gitReading || _serverReading || shell.Account.MembersLoading;
        shell.C<ProgressBar>("ReviewLoading").IsVisible = _serverReading;
    }

    /// <summary>Branch, changes and distance to the server in the status bar, the badges, the tree and the tabs.</summary>
    private void RenderGitStatus()
    {
        var branch = "";
        var text = L.T("Team_NoVersionControl");
        var sync = "";
        var icon = "NoCloud";
        if (Snapshot is { } s)
        {
            shell.Navigation.MarkChanged(s.WithStatus());
            branch = s.OnWorkItem ? s.WorkItemName(s.Branch) : L.T("Team_MainBranch");
            text = s.Changes.Count == 0 ? branch : L.F("Team_BranchUncommitted", branch, s.Changes.Count);
            if (s.RemoteUrl != null)
            {
                icon = "Cloud";
                sync = s.Ahead + s.Behind == 0 ? "" : string.Join(" · ", new[] { s.Ahead > 0 ? L.F("Team_ToPush", s.Ahead) : "", s.Behind > 0 ? L.F("Team_ToPull", s.Behind) : "" }.Where(x => x.Length > 0));
            }
        }
        else shell.Navigation.MarkChanged([]);
        shell.C<TextBlock>("WorkItem").Text = branch.Length > 0 ? branch : L.T("Team_NoVersionControl");
        shell.C<TextBlock>("StatusBranch").Text = text;
        _sync = (sync, icon);
        shell.Navigation.Badge("WorkBadge", shell.Navigation.Changes.Count);
        RenderSync();
    }
}
