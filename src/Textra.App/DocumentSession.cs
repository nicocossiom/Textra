using System.Globalization;
using System.Text.Json;
using Avalonia;
using Textra.App.Theme;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>Active project, manual and document. Owns loading, saving and refresh ordering.</summary>
internal sealed class DocumentSession(MainWindow shell)
{
    internal Project? ActiveProject { get; private set; }
    internal Manual? ActiveManual { get; private set; }
    internal string? TopicPath { get; private set; }
    internal string SavedBody { get; private set; } = "";
    internal int CursorLine { get; set; }
    internal bool Loading { get; set; }

    internal void RestoreDocument(string? path, string body, int line) =>
        (TopicPath, SavedBody, CursorLine) = (path, body, line);

    internal void InvalidateTopic() => TopicPath = null;
    internal void UpdateSavedBody(string body) => SavedBody = body;
    internal void ReloadManual()
    {
        _refreshRevision++;
        ActiveManual = ActiveProject!.Load(ActiveManual!.Name);
    }

    // A project switch owns its nested manual load through tab restoration. Do not
    // let another load publish state while the first one is awaiting disk or editor updates.
    private readonly SemaphoreSlim _transition = new(1, 1);
    private int _topicRequest;

    private async Task Transition(Func<Task> action)
    {
        await _transition.WaitAsync();
        try { await action(); }
        finally { _transition.Release(); }
    }

    internal Task OpenProject(string root, string? manual = null, Task? editorSetup = null) =>
        Transition(() => OpenProjectCore(root, manual ?? shell.CurrentSettings.Manual, editorSetup));

    private async Task OpenProjectCore(string root, string? preferred, Task? editorSetup)
    {
        var recovery = new LocalHistory(root);
        await Flush();
        await shell.TabGroups.FlushInactive();
        var pending = await Task.Run(() =>
        {
            recovery.Prune();
            return recovery.Entries(pendingOnly: true).ToList();
        });
        foreach (var item in pending)
        {
            if (await ConfirmRestore(item)) recovery.Restore(item);
            else recovery.Dismiss(item);
        }
        // Parse the startup project while the editor starts. Do not
        // change the visible session until both operations have succeeded.
        var load = Task.Run(() =>
        {
            var project = Project.Open(root);
            var names = project.ManualNames();
            var chosen = preferred != null && names.Contains(preferred) ? preferred : names.FirstOrDefault();
            return (project, manual: chosen == null ? null : project.Load(chosen));
        });
        if (editorSetup != null) await Task.WhenAll(load, editorSetup);
        var (project, manual) = await load;
        await Flush();
        await shell.TabGroups.CloseSplit();
        _topicRequest++;
        _refreshRevision++;
        ActiveProject = project;
        ActiveManual = null;
        TopicPath = null;
        shell.Repository.ForgetGitState();
        shell.TabGroups.CloseTabs();
        shell.CurrentSettings.Project = ActiveProject.Root;
        shell.CurrentSettings.RecentItems.RemoveAll(r => r.Equals(ActiveProject.Root, StringComparison.OrdinalIgnoreCase));
        if (!Settings.IsSampleCopy(ActiveProject.Root)) shell.CurrentSettings.RecentItems.Insert(0, ActiveProject.Root);
        if (shell.CurrentSettings.RecentItems.Count > 8) shell.CurrentSettings.RecentItems.RemoveRange(8, shell.CurrentSettings.RecentItems.Count - 8);
        if (manual != null) await DisplayManual(manual);
        else _ = shell.Repository.RefreshGit();
        // another project, another server and another team (at start-up Start already does it)
        if (shell.Ready) _ = shell.Try(shell.Account.LoadAccount);
    }

    private Task<bool> ConfirmRestore(LocalHistory.Entry item) =>
        Dialogs.Confirm(shell, L.T(item.Pending ? "Recovery_Pending" : "Recovery_Title"),
            L.F("Recovery_Confirm", item.Time, string.Join("\n", item.Paths.Take(25)), item.Paths.Length), L.T("Recovery_Restore"));

    internal async Task History()
    {
        if (ActiveProject == null) return;
        await Flush();
        await shell.TabGroups.FlushInactive();
        var history = new LocalHistory(ActiveProject.Root);
        var items = await Task.Run(() => history.Entries().ToList());
        if (items.Count == 0) { await Dialogs.Warn(shell, L.T("Recovery_Title"), L.T("Recovery_Empty")); return; }
        var index = await Dialogs.Choose(shell, L.T("Recovery_Title"), L.T("Recovery_Restore"),
            items.Select(e => new Option($"{e.Time:yyyy-MM-dd HH:mm:ss.fff} · {e.Paths.Length}", e.Paths[0])).ToList());
        if (index < 0 || !await ConfirmRestore(items[index])) return;
        history.Restore(items[index]);
        await Reload();
    }

    internal Task OpenManual(string name)
    {
        var root = ActiveProject?.Root;
        return Transition(() => ActiveProject?.Root == root && ActiveProject != null
            ? OpenManualCore(name) : Task.CompletedTask);
    }

    private async Task OpenManualCore(string name)
    {
        await Flush();
        await shell.TabGroups.CloseSplit();
        var project = ActiveProject!;
        var loaded = await Task.Run(() => project.Load(name));
        // Capture any edits made while the old topic was still visible.
        await Flush();
        await DisplayManual(loaded);
    }

    private async Task DisplayManual(Manual loaded)
    {
        var name = loaded.Name;
        _topicRequest++;
        _refreshRevision++;
        ActiveManual = loaded;
        TopicPath = null;
        // Git's state is read in the background while the editor loads the topic
        _ = shell.Repository.RefreshGit();
        shell.TabGroups.CloseTabs();
        shell.CurrentSettings.Manual = name;
        shell.CurrentSettings.Save();
        var title = ActiveManual.Config.HelpTitle.Length > 0 ? ActiveManual.Config.HelpTitle : name;
        shell.C<TextBlock>("ManualName").Text = title;
        shell.C<Button>("StatusLanguage").Content = ActiveManual.Config.Language.StartsWith("en") ? L.T("Shell_LanguageEnglish") : L.T("Shell_LanguageSpanish");
        shell.Title = $"{title} · Textra";
        shell.PdfPanel.Reset();
        shell.PdfChanged();
        shell.C<StackPanel>("NoPdf").IsVisible = true;
        shell.Navigation.FillTree();
        shell.Diagnostics.RefreshProblems();
        if (!await shell.TabGroups.RestoreGroups() && ActiveManual.Topics.Count > 0) await OpenTopic(ActiveManual.Topics[0].RelativePath);
        shell.Navigation.FillImages();
        shell.Repository.RenderWork();
        shell.Report(L.F("Shell_ManualSummary",
            L.F(ActiveManual.Topics.Count == 1 ? "Shell_Topics_One" : "Shell_Topics_Other", ActiveManual.Topics.Count),
            L.F(ActiveManual.Figures.Count == 1 ? "Shell_Figures_One" : "Shell_Figures_Other", ActiveManual.Figures.Count)));
    }

    /// <summary>Reads the manual from disk again (after Git, a fix or a change in the tree).</summary>
    internal Task Reload(string? topic = null)
    {
        var root = ActiveProject?.Root;
        var name = ActiveManual?.Name;
        return Transition(() => ActiveProject?.Root == root && ActiveManual?.Name == name
            ? ReloadCore(topic) : Task.CompletedTask);
    }

    private async Task ReloadCore(string? topic)
    {
        if (ActiveProject == null || ActiveManual == null) return;
        var selected = TopicPath;
        var revision = _refreshRevision;
        var root = ActiveProject.Root;
        var manualName = ActiveManual.Name;
        var (reloadedProject, reloadedManual) = await Task.Run(() =>
        {
            var p = Project.Open(root);
            return (p, p.Load(manualName));
        });
        // A save during the disk read has already started a fresher refresh.
        if (revision != _refreshRevision) return;
        var opened = selected == TopicPath ? topic ?? TopicPath ?? shell.TabGroups.ActiveTab : TopicPath;
        _topicRequest++;
        _refreshRevision++;
        ActiveProject = reloadedProject;
        ActiveManual = reloadedManual;
        TopicPath = null;
        shell.HelpPanel.Invalidate();
        shell.PdfChanged();
        shell.Navigation.FillTree();
        shell.Diagnostics.RefreshProblems();
        shell.TabGroups.PruneTabs();
        shell.Navigation.FillImages();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var target = opened != null && Exists(opened) ? opened : ActiveManual.Topics.FirstOrDefault()?.RelativePath;
        if (target != null) await OpenTopic(target);
        await shell.TabGroups.ReloadInactive();
        MainWindow.Register($"reloaded: topic opened in {clock.ElapsedMilliseconds} ms");
        await shell.Repository.RefreshGit();
    }

    internal bool Exists(string topic) => topic.StartsWith(MainWindow.Shared) ? File.Exists(FileOf(topic)) : ActiveManual!.Topic(topic) != null;

    // ---------------------------------------------------------------- topic and saving

    internal TopicDocument Documents => new(ActiveManual!, ActiveProject!);
    internal string FileOf(string topic) => Documents.FileOf(topic);

    internal string LastOpenTimings { get; private set; } = "";
    internal async Task OpenTopic(string path, bool hover = false)
    {
        if (ActiveManual == null) return;
        var request = ++_topicRequest;
        var project = ActiveProject;
        if (path == TopicPath) { if (!hover) shell.TabGroups.MarkTab(path); return; }
        await Flush();
        if (request != _topicRequest || project != ActiveProject) return;
        var source = SourceText.Analyze(Text.Read(FileOf(path)));
        TopicPath = path;
        SavedBody = source.Body;
        CursorLine = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var marks = new List<string>();
        void Marker(string step) { marks.Add($"{step} {clock.ElapsedMilliseconds}"); }
        shell.PreviewSync.ResetTop();
        var previewTask = shell.RefreshPreview(atTop: true);
        _ = previewTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        await shell.ActiveEditor.Load(EditorData(path, source));
        if (request != _topicRequest) return;
        Marker("editor");
        shell.TabGroups.MarkTab(path, hover);
        shell.Navigation.Select(path);
        Marker("tree");
        shell.Tools.Inspect();
        shell.Diagnostics.ShowProblems();
        Marker("problems");
        await previewTask;
        if (request != _topicRequest) return;
        Marker("preview");
        shell.PreviewSync.FollowPdf();
        shell.Repository.RenderWork();
        _ = shell.Repository.RefreshTopicHistory();
        Marker("work");
        LastOpenTimings = string.Join(", ", marks);
        if (clock.ElapsedMilliseconds > 1000) MainWindow.Register("slow topic open: " + LastOpenTimings);
    }

    internal string BaseFolder(string topic) => Documents.BaseFolder(topic);
    internal JsonElement EditorData(string topic, SourceText? source) =>
        Documents.EditorData(topic, source, shell.Diagnostics.EditorProblems(topic), shell.Account.Members.Select(m => m.Name));

    internal Task<string?> EditorMarkdown() => shell.ActiveEditor.ReadMarkdown(TopicPath);

    /// <summary>Writes whatever is in the editor to disk.</summary>
    internal Task Flush() => Flush(false);

    internal async Task Flush(bool requireEditor)
    {
        if (TopicPath == null || ActiveManual == null) return;
        if (!shell.EditorReady.Task.IsCompletedSuccessfully)
        {
            if (requireEditor) throw new IOException(L.T("Recovery_SaveFailed"));
            return;
        }
        var (project, name, topic, editor, revision) =
            (ActiveProject, ActiveManual.Name, TopicPath, shell.ActiveEditor, _refreshRevision);
        var markdown = await editor.ReadMarkdown(topic);
        if (requireEditor && (markdown == null || project != ActiveProject || name != ActiveManual?.Name ||
            topic != TopicPath || editor != shell.ActiveEditor || (revision != _refreshRevision && markdown != SavedBody)))
            throw new IOException(L.T("Recovery_SaveFailed"));
        if (markdown != null && project == ActiveProject && name == ActiveManual?.Name &&
            editor == shell.ActiveEditor && revision == _refreshRevision)
            await Save(topic, markdown);
    }

    private bool _resolving;
    private (string File, string? Disk)? _deferredConflict;
    internal void CheckExternalChange()
    {
        if (_resolving || TopicPath is not { } topic || ActiveManual == null || Loading) return;
        var file = FileOf(topic);
        if (!File.Exists(file) || TopicDocument.ForEditor(SourceText.Analyze(Text.Read(file)), SavedBody).Body != SavedBody)
            shell.Report(L.T("Recovery_Changed"));
    }

    internal void Checkpoint(string topic, string markdown, string saved)
    {
        var file = FileOf(topic);
        var history = new LocalHistory(ActiveProject!.Root);
        if (markdown == saved) { history.ClearDraft(file); return; }
        SourceText original;
        try { original = SourceText.Analyze(Text.Read(file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Keep the text recoverable even if the working file is locked, deleted or offline.
            original = ActiveManual?.Topic(topic)?.SourceText ?? SourceText.Analyze("");
        }
        history.Draft(file, (original with { Body = markdown }).ToString());
    }

    internal async Task Save(string topic, string markdown, bool automatic = false)
    {
        if (topic != TopicPath) return;
        markdown = markdown.Replace("\r\n", "\n");
        if (markdown == SavedBody)
        {
            new LocalHistory(ActiveProject!.Root).ClearDraft(FileOf(topic));
            return;
        }
        if (_resolving)
        {
            if (!automatic) throw new IOException(L.T("Recovery_Changed"));
            Checkpoint(topic, markdown, SavedBody);
            return;
        }
        shell.TabGroups.PromoteHover(topic);
        Checkpoint(topic, markdown, SavedBody);
        var file = FileOf(topic);
        var disk = File.Exists(file) ? TopicDocument.ForEditor(SourceText.Analyze(Text.Read(file)), SavedBody).Body : null;
        // A cancelled review keeps the draft. Retry on explicit save or navigation,
        // or if the external content changes again, never on every keystroke.
        if (automatic && _deferredConflict == (file, disk) && disk != SavedBody && disk != markdown) return;
        _deferredConflict = null;
        if (disk != SavedBody && disk != markdown)
        {
            bool reloaded = false;
            _resolving = true;
            try
            {
                var keep = await Dialogs.ChangesView(shell, L.T("Recovery_Changed"),
                    [(topic, disk ?? "", markdown)], L.T("Recovery_Keep"));
                if (topic != TopicPath || file != FileOf(topic) ||
                    (await EditorMarkdown())?.Replace("\r\n", "\n") != markdown) throw new IOException(L.T("Recovery_Changed"));
                if (!keep)
                {
                    if (!await Dialogs.Confirm(shell, L.T("Recovery_Changed"), L.T("Recovery_Discard"), L.T("Recovery_Reload")))
                    {
                        _deferredConflict = (file, disk);
                        if (automatic) { shell.Report(L.T("Recovery_Changed")); return; }
                        throw new IOException(L.T("Recovery_SaveFailed"));
                    }
                    var history = new LocalHistory(ActiveProject!.Root);
                    history.ArchiveDraft(file);
                    if (!File.Exists(file))
                    {
                        InvalidateTopic();
                        if (topic != "index.md" && File.Exists(FileOf("index.md"))) await OpenTopic("index.md");
                        return;
                    }
                    var current = SourceText.Analyze(Text.Read(file));
                    await shell.ActiveEditor.Load(EditorData(topic, current));
                    SavedBody = current.Body;
                    reloaded = true;
                }
            }
            finally { _resolving = false; }
            if (reloaded)
            {
                await Refresh();
                return;
            }
        }
        if (disk == null)
        {
            if (File.Exists(file)) throw new IOException(L.T("Recovery_Changed"));
            var history = new LocalHistory(ActiveProject!.Root);
            history.Restore(history.CurrentDraft(file));
            SavedBody = SourceText.Analyze(Text.Read(file)).Body;
        }
        else SavedBody = Documents.WriteBody(topic, markdown, disk);
        shell.Report(L.F("Shell_SavedAt", DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture)));
        _ = shell.Repository.RefreshBlame();
        await Refresh();
    }

    /// <summary>After saving: numbering, preview, tree and problems.</summary>
    private int _refreshRevision;
    internal async Task Refresh()
    {
        var revision = ++_refreshRevision;
        var (project, name, topic) = (ActiveProject!, ActiveManual!.Name, TopicPath!);
        var before = ActiveManual.Topics.Select(t => (t.RelativePath, t.Title, t.Data.Status, t.Data.Hidden, t.Excluded)).ToList();
        var (manual, problems) = await Task.Run(() =>
        {
            var m = project.Load(name);
            return (m, shell.Diagnostics.Review(m));
        });
        if (revision != _refreshRevision || ActiveProject != project || ActiveManual?.Name != name || TopicPath != topic) return;
        ActiveManual = manual;
        if (!before.SequenceEqual(manual.Topics.Select(t => (t.RelativePath, t.Title, t.Data.Status, t.Data.Hidden, t.Excluded))))
        {
            shell.Navigation.FillTree();
            shell.TabGroups.RenderTabs();
        }
        shell.Tools.Inspect();
        shell.Diagnostics.Replace(problems);
        await shell.ActiveEditor.Numbering(EditorData(topic, null));
        await shell.TabGroups.NumberInactive();
        await shell.RefreshPreview();
        shell.PdfChanged();
        _ = shell.Repository.RefreshGit();
    }
}
