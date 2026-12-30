using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// Seeing changes: those not saved in a version yet, those of a version of the project, and the versions of one topic.
/// They open in the changes window: the files on the left, each rendered with what was added and removed marked.
/// </summary>
internal sealed partial class GitWorkspace
{
    /// <summary>The changes not saved in a version yet; <paramref name="select"/>: the file shown first.</summary>
    private async Task ShowUncommitted(string? select = null)
    {
        await shell.Session.Flush();
        var git = Git!;
        var root = Snapshot?.Root ?? await git.Root();
        await RefreshGit();
        var head = await git.Head();
        var project = shell.Session.ActiveProject;
        var files = _changeList.Select(c => new ChangedFile(c.Status, c.RelativePath, c.Title, c.Group, c.Change.From)).ToList();
        if (files.Count == 0) { shell.Report(L.T("Work_NoChanges")); return; }
        // Batch original topics for this dialog, leaving potentially large binaries on demand.
        var topics = files.Where(f => (f.Status != 'A' || f.From != null) && f.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            .Select(f => f.From ?? f.Path).Distinct().ToArray();
        var originals = new Lazy<Task<Dictionary<string, string>>>(() => git.Contents(head ?? "HEAD", topics));
        var detail = files.Count == 1 ? L.T("Work_Uncommitted_One") : L.F("Work_Uncommitted_Other", files.Count);
        await new ChangesWindow(L.T("History_UncommittedTitle"), L.T("History_Uncommitted"), detail, files, async f =>
        {
            var before = f.Status == 'A' && f.From == null ? ""
                : f.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                    ? (await originals.Value).GetValueOrDefault(f.From ?? f.Path) ?? ""
                    : (await git.Contents(head ?? "HEAD", [f.From ?? f.Path])).GetValueOrDefault(f.From ?? f.Path) ?? "";
            var full = Path.Combine(root, f.Path);
            var after = f.Status == 'D' || !File.Exists(full) ? "" : Text.Read(full);
            return (before, after);
        }, root)
        {
            Select = select,
            Discard = Snapshot?.Merging == true ? null : async (file, expected, change) =>
            {
                var full = Path.Combine(root, file.Path);
                await shell.Session.Flush();
                var current = (await git.ChangeList()).FirstOrDefault(c => c.Path == file.Path);
                if (current == null || current.Status != file.Status || current.From != file.From ||
                    await git.IsMerging() || await git.Head() != head || project != shell.Session.ActiveProject ||
                    File.Exists(full) != (file.Status != 'D') ||
                    (File.Exists(full) && (File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint) ||
                        (expected != null && Text.Read(full) != expected))))
                    throw new IOException(L.T("Git_Stale"));
                var opened = shell.Session.TopicPath;
                shell.Session.InvalidateTopic();
                try
                {
                    if (change == null) await git.Discard(file.Status, file.Path);
                    else
                    {
                        using var undo = new LocalHistory(project!.Root).Begin();
                        undo.Write(full, change.Revert(expected!));
                        undo.Commit();
                    }
                }
                finally { await shell.Session.Reload(opened); }
                return (await git.ChangeList()).Any(c => c.Path == file.Path);
            }
        }.ShowDialog(TopWindow());
    }

    internal static string? CommitLink(string remote, string id)
    {
        if (GitLab.AnalyzeRemote(remote) is not { } r || Uri.CheckHostName(r.Host) == UriHostNameType.Unknown) return null;
        var site = Uri.TryCreate(remote, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"
            ? new UriBuilder(u.Scheme, u.Host, u.Port).Uri.GetLeftPart(UriPartial.Authority)
            : $"https://{r.Host}";
        var path = r.Host.ToLowerInvariant() switch
        {
            "github.com" => "commit", "bitbucket.org" => "commits", _ => "-/commit"
        };
        return $"{site}/{r.Project}/{path}/{id}";
    }

    /// <summary>The window on top: a dialog open over this one, or this one.</summary>
    private Window TopWindow() => shell.OwnedWindows.LastOrDefault(w => w.IsActive) ?? shell.OwnedWindows.LastOrDefault(w => w.IsVisible) ?? shell;

    /// <summary>What a version of the project changed; <paramref name="select"/>: the file shown first.</summary>
    internal async Task ShowProjectVersion(Textra.Engine.Version v, string? select = null)
    {
        var git = Git!;
        var root = Path.GetFullPath(await git.Root());
        var changes = await git.VersionChanges(v.Id);
        var after = await git.Contents(v.Id, changes.Where(c => c.Status != 'D').Select(c => c.Path).ToList());
        var before = await git.Contents(v.Id + "^", changes.Where(c => c.Status != 'A' || c.From != null).Select(c => c.From ?? c.Path).ToList());
        var describe = Describer(root);
        var files = changes.Select(c => describe(c.Status, c.Path,
            after.GetValueOrDefault(c.Path) ?? before.GetValueOrDefault(c.From ?? c.Path) ?? "") with { From = c.From }).ToList();
        var detail = $"{v.Id} · {v.Author} · {v.Date.LocalDateTime:g} · " + (files.Count == 1 ? L.T("ChangesWindow_OneFile") : L.F("ChangesWindow_Files", files.Count));
        var actions = new List<Control>();
        if (await git.RemoteUrl() is { } remote && CommitLink(remote, v.Id) is { } url)
            actions.Add(Ui.Button("External", L.T("Git_OpenCommit"), () => AccountController.OpenWeb(url)));
        await new ChangesWindow(L.F("History_VersionTitle", v.Note), v.Note, detail, files, f =>
        {
            var c = changes.First(x => x.Path == f.Path);
            return Task.FromResult((before.GetValueOrDefault(c.From ?? c.Path) ?? "", after.GetValueOrDefault(c.Path) ?? ""));
        }, root, actions.ToArray()) { Select = select, BeforeRevision = v.Id + "^", AfterRevision = v.Id }.ShowDialog(TopWindow());
    }

    /// <summary>
    /// Describes changed files from their path in the repository: the title (a topic's heading) and the group, the
    /// manual and the folder ("Manual › Folder", the folder by its title in the manual as it is now). The manuals are
    /// read once for all the files.
    /// </summary>
    private Func<char, string, string, ChangedFile> Describer(string root)
    {
        var manuals = new Dictionary<string, Manual?>(StringComparer.OrdinalIgnoreCase);
        Manual? Load(string name)
        {
            if (manuals.TryGetValue(name, out var m)) return m;
            if (shell.Session.ActiveManual?.Name.Equals(name, StringComparison.OrdinalIgnoreCase) == true) m = shell.Session.ActiveManual;
            else
                try { m = shell.Session.ActiveProject != null && File.Exists(Path.Combine(shell.Session.ActiveProject.ManualsFolder, name, "manual.yml")) ? Manual.Load(shell.Session.ActiveProject, name) : null; }
                catch (Exception e) when (e is IOException or InvalidDataException or YamlDotNet.Core.YamlException) { m = null; }
            return manuals[name] = m;
        }
        return (status, path, text) =>
        {
            var full = Path.GetFullPath(Path.Combine(root, path));
            var title = path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && MarkdownTitle(text) is { } h ? h : Path.GetFileName(path);
            string group;
            if (shell.Session.ActiveProject == null) group = L.T("Changes_OtherFiles");
            else
            {
                var inManuals = Path.GetRelativePath(shell.Session.ActiveProject.ManualsFolder, full).Replace('\\', '/');
                var inShared = Path.GetRelativePath(shell.Session.ActiveProject.SharedFolder, full).Replace('\\', '/');
                if (!inManuals.StartsWith("..", StringComparison.Ordinal) && inManuals.Contains('/'))
                {
                    var parts = inManuals.Split('/', 2);
                    var m = Load(parts[0]);
                    group = m != null && m.Config.HelpTitle.Length > 0 ? m.Config.HelpTitle : parts[0];
                    // the folder of a topic inside docs/, by its title (a folder's index.md belongs to the one above)
                    if (parts[1].StartsWith("docs/", StringComparison.Ordinal))
                    {
                        var topic = parts[1][5..];
                        var folder = Paths.Folder(Path.GetFileName(topic).Equals("index.md", StringComparison.OrdinalIgnoreCase) ? Paths.Folder(topic) : topic);
                        if (folder.Length > 0) group += " › " + (m?.Topic(folder + "/index.md")?.Title ?? Path.GetFileName(folder));
                    }
                }
                else if (!inShared.StartsWith("..", StringComparison.Ordinal)) group = L.T("Shell_SideShared");
                else group = L.T("Changes_OtherFiles");
            }
            return new ChangedFile(status, path, title, group);
        };
    }

    /// <summary>The saved versions of a topic: what each one changed, the topic then against now, and going back to it.</summary>
    internal async Task ShowTopicHistory(string topic)
    {
        if (shell.Session.ActiveManual == null || Git is not { } git) return;
        await shell.Session.Flush();
        var file = shell.Session.FileOf(topic);
        var title = shell.Session.ActiveManual.Topic(topic)?.Title ?? Path.GetFileNameWithoutExtension(topic);
        var versions = await git.History(file, 100);
        var root = Path.GetFullPath(await git.Root());
        var relative = Path.GetRelativePath(root, Path.GetFullPath(file)).Replace('\\', '/');

        Window v = null!;
        var list = new StackPanel { Spacing = 6 };
        if (versions.Count == 0) list.Children.Add(Dialogs.Text(L.T("Work_NoTopicCommits"), "muted"));
        foreach (var version in versions)
        {
            var texts = new StackPanel { Spacing = 2 };
            texts.Children.Add(new TextBlock { Text = version.Note, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            texts.Children.Add(Dialogs.Text($"{version.Author} · {ProjectSidebar.Ago(version.Date)} · {version.Date.LocalDateTime:g}", "muted small"));
            var current = version;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            buttons.Children.Add(Ui.Button("Diff", L.T("History_WhatChanged"), () => _ = shell.Try(() => ShowProjectVersion(current, relative)), "icon"));
            buttons.Children.Add(Ui.Button("View", L.T("Work_ViewSinceCommit"), () => _ = shell.Try(() => CompareWithNow(current, file, relative, title, root)), "icon"));
            buttons.Children.Add(Ui.Button("Restore", L.T("Work_RestoreCommit"), () => _ = shell.Try(async () => { v.Close(); await Restore(current, file); }), "icon"));
            var row = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            row.Children.Add(texts);
            var card = new Border { Child = row, Padding = new Thickness(12, 8) };
            card.Classes.Add("card");
            card.DoubleTapped += (_, _) => _ = shell.Try(() => ShowProjectVersion(current, relative));
            list.Children.Add(card);
        }
        var page = new StackPanel { Spacing = 10, Margin = new Thickness(20, 14, 24, 14) };
        page.Children.Add(Dialogs.Text(L.T("History_TopicHint"), "muted small"));
        page.Children.Add(list);
        var footer = Dialogs.Footer(Dialogs.Button(L.T("Common_Close"), () => v.Close(), true));
        footer.Margin = new Thickness(20, 8, 20, 16);
        var root2 = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root2.Children.Add(footer);
        root2.Children.Add(new ScrollViewer { Content = page, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        v = Dialogs.Window(L.F("History_TopicTitle", title), root2, 620, 560);
        await v.ShowDialog(shell);
    }

    /// <summary>The topic as it was in a version, against how it is now.</summary>
    private async Task CompareWithNow(Textra.Engine.Version version, string file, string relative, string title, string root)
    {
        await shell.Session.Flush();
        var before = await Git!.Content(version.Id, file);
        var now = File.Exists(file) ? Text.Read(file) : "";
        await new ChangesWindow(L.F("History_SinceTitle", title), L.F("History_Since", version.Note),
            $"{version.Author} · {version.Date.LocalDateTime:g}", [new ChangedFile('M', relative, title, shell.Session.ActiveManual?.Config.HelpTitle ?? "")],
            _ => Task.FromResult((before, now)), root) { BeforeRevision = version.Id }.ShowDialog(TopWindow());
    }
}
