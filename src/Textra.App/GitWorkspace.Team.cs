using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Textra.Engine;

namespace Textra.App;

/// <summary>Teamwork (Git) and the manual's details.</summary>
internal sealed partial class GitWorkspace
{
    private Git? Git => shell.Session.ActiveProject == null ? null : new Git(shell.Session.ActiveProject.Root);

    private (string Text, string Icon) _sync = ("", "NoCloud");

    /// <summary>«GitLab · user», with what is waiting to be pushed or pulled.</summary>
    internal void RenderSync()
    {
        var account = shell.Account.SignedInProfile == null ? L.T("Team_NotSignedIn") : $"GitLab · {shell.Account.SignedInProfile.User}";
        if (shell.Account.SignedInProfile != null && shell.Account.ProjectWeb == null) account = L.F("Team_AccountLocalProject", account);
        shell.C<TextBlock>("SyncText").Text = _sync.Text.Length > 0 ? $"{account} · {_sync.Text}" : account;
        shell.C<PathIcon>("SyncIcon").Data = Ui.Icon(shell.Account.SignedInProfile == null ? "NoCloud" : _sync.Icon == "Cloud" || shell.Account.ProjectWeb != null ? "Cloud" : "NoCloud");
        ToolTip.SetTip(shell.C<Button>("StatusSync"), shell.Account.ProjectWeb ?? L.T("Team_AccountAndServer"));
    }

    internal Task ShowStartScreen()
    {
        var host = shell.C<ContentControl>("StartHost");
        var workspace = shell.C<Grid>("Workspace");
        var previous = shell.Session.ActiveProject;
        void Leave()
        {
            host.IsVisible = false;
            host.Content = null;
            workspace.IsVisible = true;
            if (previous == null && shell.WindowState == WindowState.Normal)
            {
                var area = shell.Screens.ScreenFromWindow(shell)?.WorkingArea;
                if (area is { } bounds)
                {
                    shell.Width = Math.Min(1440, bounds.Width / shell.RenderScaling * .94);
                    shell.Height = Math.Min(900, bounds.Height / shell.RenderScaling * .94);
                    shell.Position = new Avalonia.PixelPoint(bounds.X + (bounds.Width - (int)(shell.Width * shell.RenderScaling)) / 2,
                        bounds.Y + (bounds.Height - (int)(shell.Height * shell.RenderScaling)) / 2);
                }
            }
        }
        async Task Run(StartScreen.Choice action, string? target)
        {
            await shell.Try(async () =>
            {
                switch (action)
                {
                    case StartScreen.Choice.Import: await shell.Tools.ImportWizard(); break;
                    case StartScreen.Choice.Guide: await shell.Tools.Sample(); break;
                    case StartScreen.Choice.Open: await OpenFolder(); break;
                    case StartScreen.Choice.New: await NewProject(); break;
                    case StartScreen.Choice.Url:
                        var input = await Dialogs.Ask(shell, L.T("StartScreen_Url"), L.T("Team_ChooseFolder"),
                            new Field(L.T("StartScreen_Address")));
                        if (input != null && input[0].Trim() is { Length: > 0 } url)
                            await DownloadManual(RepositoryAddress(url));
                        break;
                    case StartScreen.Choice.Download: await DownloadManual(target); break;
                    case StartScreen.Choice.Recent when target != null:
                        await shell.Session.OpenProject(target);
                        break;
                }
            });
            if (shell.Session.ActiveProject != previous) Leave();
        }
        workspace.IsVisible = false;
        host.Content = new StartScreen(shell.CurrentSettings, Run, previous == null ? shell.Close : Leave,
            new SettingsDialog(shell).StartAppearance, () => shell.Try(shell.Preferences.Restart));
        host.IsVisible = true;
        return Task.CompletedTask;
    }

    internal static string RepositoryAddress(string input)
    {
        var address = input.Trim().TrimEnd('/');
        if (System.Text.RegularExpressions.Regex.IsMatch(address, @"^git@[a-zA-Z0-9.-]+:[a-zA-Z0-9._/-]+$")) return address;
        if (Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme is "https" or "ssh"
            && u.Host.Length > 0 && u.AbsolutePath.Length > 1 && u.Query.Length == 0 && u.Fragment.Length == 0
            && (u.UserInfo.Length == 0 || (u.Scheme == "ssh" && !u.UserInfo.Contains(':')))) return address;
        if (!address.Contains("://") && !address.StartsWith('-')) return GitHubAddress(address);
        throw new ArgumentException(L.T("StartScreen_Address"));
    }

    internal static string GitHubAddress(string input)
    {
        var match = System.Text.RegularExpressions.Regex.Match(input.Trim(),
            @"^(?:https://github[.]com/)?([a-zA-Z0-9-]+)/([a-zA-Z0-9_.-]+)/?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var name = match.Groups[2].Value;
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (!match.Success || name.Trim('.').Length == 0) throw new ArgumentException(L.T("StartScreen_GitHubAddress"));
        return $"https://github.com/{match.Groups[1].Value}/{name}.git";
    }

    /// <summary>Downloads a manuals repository; without an address, asks for it.</summary>
    internal async Task DownloadManual(string? address = null)
    {
        var url = address != null ? [address] : await Dialogs.Ask(shell, L.T("Team_DownloadManual"), L.T("Team_ChooseFolder"), new Field(L.T("Team_RepositoryAddress")));
        if (url == null || url[0].Trim().Length == 0) return;
        var folders = await shell.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Team_FolderForManuals") });
        if (folders.Count == 0) return;
        var leaf = url[0].Trim().TrimEnd('/').Split('/', ':')[^1];
        if (leaf.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) leaf = leaf[..^4];
        if (leaf.Trim('.', ' ').Length == 0 || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException(L.T("StartScreen_Address"));
        var target = Path.Combine(folders[0].Path.LocalPath, leaf);
        shell.Report(L.T("Team_Downloading"));
        var repoAddress = url[0].Trim();
        var token = Uri.TryCreate(repoAddress, UriKind.Absolute, out var u) && u.Scheme == "https"
            ? await shell.CurrentSettings.GitCredential(u.Authority) : null;
        await Engine.Git.Clone(repoAddress, target, token);
        shell.Report(L.T("StartScreen_Opening"));
        var root = Project.Search(target) ?? throw new InvalidOperationException(L.T("Team_DownloadedRepoHasNoProject"));
        await shell.Session.Flush();
        await shell.Session.OpenProject(root);
    }

    internal async Task NewProject()
    {
        var generic = L.T("Team_GenericTemplate");
        var templates = new List<string> { generic };
        if (shell.Session.ActiveProject != null && File.Exists(Path.Combine(shell.Session.ActiveProject.TemplateFolder, "manual.typ"))) templates.Add(L.T("Team_OpenProjectTemplate"));
        var d = await Dialogs.Ask(shell, L.T("Team_NewProject"), L.T("Team_ChooseFolder"),
            new Field(L.T("Team_ProjectName")), new Field(L.T("Team_FirstManualTitle"), L.T("Team_DefaultManualTitle")),
            new Field(L.T("Team_PdfTemplate"), templates[^1], Options: templates),
            new Field(L.T("Studio_Language"), L.Language == "es" ? "Español" : "English", Options: ["Español", "English"]),
            new Field(L.T("Team_Code")));
        if (d == null || d[0].Trim().Length == 0 || d[1].Trim().Length == 0) return;
        var folders = await shell.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Team_FolderForProject") });
        if (folders.Count == 0) return;
        var target = Path.Combine(folders[0].Path.LocalPath, ProjectTemplate.Folder(d[0]));
        var templateFrom = d[2] == generic ? null : shell.Session.ActiveProject?.TemplateFolder;
        ProjectTemplate.Create(target, d[0].Trim(), d[1].Trim(), templateFrom, d[3] == "English" ? "en" : "es", d[4]);
        try { await Engine.Git.Start(target, L.T("Team_FirstCommitMessage")); }
        catch (Exception e) when (e is GitError or System.ComponentModel.Win32Exception) { MainWindow.Register("git init: " + e.Message); }
        await shell.Session.Flush();
        await shell.Session.OpenProject(target);
        shell.Report(L.F("Team_ProjectCreatedIn", target));
    }

    /// <summary>Creates the project in GitLab, always private, and pushes the main branch to it.</summary>
    internal async Task PublishToGitLab()
    {
        if (shell.Session.ActiveProject == null) return;
        await shell.Session.Flush();
        var git = Git!;
        if (!await git.IsRepository()) await Engine.Git.Start(shell.Session.ActiveProject.Root, L.T("Team_FirstCommitMessage"));
        else if (await git.RemoteUrl() is { } url) throw new InvalidOperationException(L.F("Team_AlreadyOnServer", url));
        if (await shell.CurrentSettings.Account() is not GitLab account)
            throw new InvalidOperationException(L.T("Team_NotSignedInSignIn"));
        var name = shell.Session.ActiveProject.Config.Name.Length > 0 ? shell.Session.ActiveProject.Config.Name : Path.GetFileName(shell.Session.ActiveProject.Root);
        var d = await Dialogs.Ask(shell, L.T("Team_MoveToGitLab"), L.T("Team_CreatePrivateProject"),
            new Field(L.T("Team_NameInGitLab"), L.F("Team_DefaultGitLabName", name)), new Field(L.T("Team_ProjectPath"), "manuales-" + ProjectTemplate.Folder(name)));
        if (d == null || d[0].Trim().Length == 0 || d[1].Trim().Length == 0) return;
        if ((await git.Changes()).Count > 0) await git.SaveLocal(L.T("Team_ChangesBeforeGitLabMessage"));
        shell.Report(L.T("Team_CreatingInGitLab"));
        var (path, repository, web) = await account.CreateProject(d[0].Trim(), ProjectTemplate.Folder(d[1]));
        shell.Report(L.T("Team_PushingMain"));
        try
        {
            var token = await shell.CurrentSettings.ReadToken(new Uri(repository).Host) ?? throw new InvalidOperationException(L.T("Team_NotSignedInShort"));
            await git.Publish(repository, token);
        }
        catch
        {
            // the newly created project is still empty: it is deleted so it can be tried again with the same address
            try { await account.DeleteProject(path); } catch (Exception) { }
            throw;
        }
        await RefreshGit();
        await shell.Account.LoadAccount();
        shell.Report(L.F("Team_PrivateProjectCreated", path));
        await Dialogs.Warn(shell, L.T("Team_ProjectInGitLab"), L.F("Team_PrivateProjectNote", web));
    }

    internal async Task OpenFolder()
    {
        var folders = await shell.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Team_FolderWithProject") });
        if (folders.Count == 0) return;
        var root = Project.Search(folders[0].Path.LocalPath) ?? throw new InvalidOperationException(L.T("Team_FolderHasNoProject"));
        await shell.Session.Flush();
        await shell.Session.OpenProject(root);
    }

    internal async Task Update()
    {
        await shell.Session.Flush();
        var git = Git!;
        if (await git.IsMerging()) { await ResolveConflicts(); return; }
        if ((await git.Changes()).Count > 0)
        {
            var action = await Dialogs.Choose(shell, L.T("Studio_DirtyPull"), L.T("Work_Pull"),
                [new Option(L.T("Studio_Review")), new Option(L.T("Studio_CommitPull")), new Option(L.T("Studio_StashPull"))]);
            if (action < 0) return;
            if (action == 0) { shell.ShowPanel("work"); return; }
            if (action == 1 && !await CommitChanges(all: true)) return;
            if (action == 2)
            {
                await git.StashChanges();
                await shell.Session.Reload();
                shell.Tools.Log(L.T("Studio_Restore"), 4);
            }
            if ((await git.Changes()).Count > 0) return;
        }
        shell.Report(L.T("Team_Updating"));
        string r;
        try { r = await git.Update(allowAutoCommit: false); }
        catch (GitConflict c)
        {
            shell.Report(c.Files.Count == 1 ? L.T("Team_Conflicts_One") : L.F("Team_Conflicts_Other", c.Files.Count));
            await ResolveConflicts();
            return;
        }
        await shell.Session.Reload();
        shell.Tools.Log(r, 4);
        shell.Report(r);
    }

    /// <summary>Window for the conflicts of an unfinished update; on closing it, whatever is left is reloaded.</summary>
    internal async Task ResolveConflicts()
    {
        if (!await Git!.IsMerging()) { shell.Report(L.T("Merge_None")); return; }
        var window = new ConflictsWindow(Git!);
        await window.ShowDialog(shell);
        await shell.Session.Reload();
        shell.Report(window.Finished ? L.T(window.Pushed ? "Team_ConflictsResolved" : "Merge_Local")
            : await Git!.IsMerging() ? L.T("Team_UpdateUnfinished") : L.T("Team_UpdateCanceled"));
    }

    /// <summary>
    /// A new branch: a branch name ("fix/typo") is used as it is, words become proposal/… with the words as its
    /// description. It starts from main (updated from the server) or from the current commit.
    /// </summary>
    internal async Task NewWorkItem()
    {
        var state = await GitState();
        var fromMain = L.F("Team_FromMain", state?.MainBranch ?? "main");
        var fields = new List<Field> { new(L.T("Team_BranchName")) };
        if (state is { OnWorkItem: true, Branch.Length: > 0 })
            fields.Add(new(L.T("Team_BranchFrom"), fromMain, Options: [fromMain, L.F("Team_FromCurrent", state.Branch)]));
        var d = await Dialogs.Ask(shell, L.T("Team_NewBranch"), L.T("Common_Create"), [.. fields]);
        if (d == null || d[0].Trim().Length == 0) return;
        await shell.Session.Flush();
        var branch = await Git!.NewWorkItem(d[0], fromCurrent: d.Length > 1 && d[1] != fromMain);
        await shell.Session.Reload();
        shell.Report(L.F("Team_BranchCreated", branch));
    }

    /// <summary>
    /// With changes on the main branch: creates a branch with them and commits the first version there, which is what
    /// is then sent for review.
    /// </summary>
    /// <param name="note">What changed; null: it is asked for.</param>
    /// <returns>Whether the changes were saved.</returns>
    internal async Task<bool> SaveInNewWorkItem(string? note = null)
    {
        var git = Git!;
        await shell.Session.Flush();
        if (await git.IsMerging()) { await ResolveConflicts(); return false; }
        if ((await git.Changes()).Count == 0) { await NewWorkItem(); return false; }
        var fields = note == null
            ? new[] { new Field(L.T("Team_BranchName")), new Field(L.T("Team_CommitMessageField")) }
            : [new Field(L.T("Team_BranchName"), note)];
        var d = await Dialogs.Ask(shell, L.T("Team_CommitToNewBranch"), L.T("Team_Commit"), fields);
        if (d == null || d[0].Trim().Length == 0) return false;
        note ??= d[1].Trim();
        if (note.Length == 0) return false;
        var branch = await git.NewWorkItem(d[0]);
        shell.Report(L.T("Team_Committing"));
        shell.Report(await git.SaveVersion(note));
        await shell.Session.Reload();
        shell.Report(L.F("Team_CommittedOnBranch", branch));
        return true;
    }

    /// <summary>
    /// Commits what is staged; with nothing staged, offers to commit every change (<paramref name="all"/> does it without
    /// asking). <paramref name="push"/> pushes afterwards.
    /// </summary>
    /// <param name="note">The commit message; null: it is asked for.</param>
    /// <returns>Whether the commit was made.</returns>
    internal async Task<bool> CommitChanges(string? note = null, bool all = false, bool push = false)
    {
        await shell.Session.Flush();
        var git = Git!;
        if (await git.IsMerging()) { await ResolveConflicts(); return false; }
        var changes = await git.ChangeList();
        var staged = await git.HasStaged();
        if (changes.Count == 0 && !staged)
        {
            shell.Report(L.T("Work_NoChanges"));
            if (push) await PushBranch();
            return false;
        }
        if (!all && !staged)
        {
            if (!await Dialogs.Confirm(shell, L.T("Work_NothingStagedTitle"), L.F("Work_NothingStagedConfirm", changes.Count), L.T("Work_CommitAll"))) return false;
            all = true;
        }
        if (note == null)
        {
            var d = await Dialogs.Ask(shell, L.T("Team_Commit"), L.T("Team_Commit"), new Field(L.T("Team_CommitMessageField")));
            if (d == null || d[0].Trim().Length == 0) return false;
            note = d[0].Trim();
        }
        shell.Report(L.T("Team_Committing"));
        await git.Commit(note, all);
        _commitDraft = "";
        shell.Report(L.T("Work_Committed"));
        if (push) await PushBranch();
        else await RefreshGit();
        return true;
    }

    /// <summary>git push of the current branch (with -u, so that a new branch gets its upstream).</summary>
    internal async Task BrowseBranches()
    {
        if (await Git!.Snapshot() is not { } state) return;
        var branches = state.AllBranches;
        var options = new List<Option> { new(L.T("Command_NewBranch")), new(L.T("Studio_CreateFrom")) };
        var list = branches.Select(b => new Option((b.Remote ? "origin/" : b.Current ? "✓ " : "") + b.Name,
            b.Remote ? "" : $"↑ {b.Ahead}   ↓ {b.Behind}")).ToList();
        options.AddRange(list);
        var index = await Dialogs.Choose(shell, L.T("Studio_Branches"), L.T("Work_SwitchBranch"), options);
        if (index == 0) await NewWorkItem();
        else if (index == 1)
        {
            var from = await Dialogs.Choose(shell, L.T("Studio_CreateFrom"), L.T("Common_Create"), list);
            if (from >= 0) await NameBranch(branches[from], false);
        }
        else if (index >= 2 && !branches[index - 2].Current) await SwitchBranch(branches[index - 2]);
    }

    private async Task NameBranch(GitBranch b, bool rename)
    {
        var title = L.T(rename ? "Studio_Rename" : "Studio_CreateFrom") + " · " + b.Name;
        var fields = await Dialogs.Ask(shell, title, title, new Field(L.T("Team_BranchName"), rename ? b.Name : ""));
        if (fields == null || string.IsNullOrWhiteSpace(fields[0])) return;
        if (rename) await Git!.RenameBranch(b.Name, fields[0].Trim());
        else await Git!.CreateFrom(b, fields[0].Trim());
        await RefreshGit();
        shell.Tools.Log(title + " → " + fields[0], 4);
    }

    private async Task RemoteBranch(string name, bool delete)
    {
        var git = Git!;
        var tip = await git.RemoteTip(name);
        var title = L.T(delete ? "Studio_DeleteRemote" : "Studio_PublishBranch");
        if (delete && tip == null) throw new InvalidOperationException(L.T("Studio_FetchFirst"));
        if (!await Dialogs.Confirm(shell, title, $"origin/{name} · {tip}\n" + L.T(delete ? "Studio_RemoteWarning" : "Studio_PublishBranch"), title)) return;
        if (delete) await git.DeleteRemote(name, tip!);
        else await git.PublishBranch(name);
        await RefreshGit();
        shell.Tools.Log(title + " · " + name, 4);
    }

    internal async Task RestoreStash()
    {
        await shell.Session.Flush();
        if ((await Git!.Changes()).Count > 0) throw new InvalidOperationException(L.T("Work_SwitchNeedsCommit"));
        if (!await Dialogs.Confirm(shell, L.T("Studio_Restore"), L.T("Studio_KeepStash"), L.T("Studio_Restore"))) return;
        try { await Git.RestoreStash(); }
        finally { await shell.Session.Reload(); }
    }

    internal async Task SyncPreview()
    {
        var git = Git!;
        await FetchBranches();
        var branch = await git.Branch();
        var (ahead, behind) = await git.Distance();
        var current = (await git.Snapshot())?.AllBranches.FirstOrDefault(b => b.Current);
        if (current?.Upstream != "origin/" + branch || current.Gone) throw new InvalidOperationException(L.T("Studio_FetchFirst"));
        if ((await git.Changes()).Count > 0) { await Update(); return; }
        if (!await Dialogs.Confirm(shell, L.T("Studio_Sync"), L.F("Studio_Counts", branch + " ↔ " + current.Upstream, behind, ahead), L.T("Studio_Sync"))) return;
        if (behind > 0) await Update();
        if (ahead > 0 && branch == await git.Branch() && !await git.IsMerging() && (await git.Distance()).Back == 0)
            await PushBranch();
    }

    internal async Task PushBranch()
    {
        await shell.Session.Flush();
        shell.Report(L.T("Team_Pushing"));
        await Git!.Push();
        await RefreshGit();
        _ = RefreshServer(force: true);
        shell.Tools.Log(L.T("Work_Pushed"), 4);
        shell.Report(L.T("Work_Pushed"));
    }

    /// <summary>git fetch: what the server has, without touching the working copy.</summary>
    internal async Task FetchBranches()
    {
        shell.Report(L.T("Work_Fetching"));
        await Git!.FetchAll();
        await RefreshGit();
        shell.Tools.Log(L.T("Work_Fetched"), 4);
        shell.Report(L.T("Work_Fetched"));
    }

    private async Task SwitchBranch(GitBranch b)
    {
        await shell.Session.Flush();
        var git = Git!;
        if ((await git.Changes()).Count > 0) throw new InvalidOperationException(L.T("Work_SwitchNeedsCommit"));
        if (b.Remote) await git.SwitchToRemote(b.Name);
        else await git.Switch(b.Name);
        await shell.Session.Reload();
        shell.Report(L.F("Work_CurrentBranchIs", b.Name));
    }

    /// <summary>git merge of a branch into the current one; clashes open the conflicts window.</summary>
    private async Task MergeBranch(string branch, string into)
    {
        if (!await Dialogs.Confirm(shell, L.T("Work_MergeTitle"), L.F("Work_MergeConfirm", branch, into), L.T("Work_MergeButton"))) return;
        await shell.Session.Flush();
        string r;
        try { r = await Git!.Merge(branch); }
        catch (GitConflict c)
        {
            shell.Report(c.Files.Count == 1 ? L.T("Team_Conflicts_One") : L.F("Team_Conflicts_Other", c.Files.Count));
            await ResolveConflicts();
            return;
        }
        await shell.Session.Reload();
        shell.Tools.Log(r, 4);
        shell.Report(r);
    }

    /// <summary>Deletes a local branch after asking; one with commits in no other branch asks a second time.</summary>
    private async Task DeleteBranch(string branch)
    {
        var main = await Git!.MainBranch();
        var message = L.F("Work_DeleteBranchConfirm", branch);
        if (!await Git.IsMergedInto(branch, main)) message += "\n" + L.F("Studio_Unmerged", main);
        if (!await Dialogs.Confirm(shell, L.T("Work_DeleteBranch"), message, L.T("Common_Delete"))) return;
        var git = Git!;
        try { await git.DeleteBranch(branch); }
        catch (GitUnmerged)
        {
            if (!await Dialogs.Confirm(shell, L.T("Work_DeleteBranch"), L.F("Work_DeleteUnmergedConfirm", branch), L.T("Work_DeleteAnyway"))) return;
            await git.DeleteBranch(branch, force: true);
        }
        await RefreshGit();
        shell.Report(L.F("Work_BranchDeleted", branch));
    }

    private async Task<IServer> RequiredServer() => await shell.CurrentSettings.Server((await GitState())?.RemoteUrl)
        ?? throw new InvalidOperationException(L.T("Team_NoGitLabConnection"));

    internal async Task SendForReview()
    {
        await shell.Session.Flush();
        var git = Git!;
        var branch = await git.Branch();
        var mainBranch = await git.MainBranch();
        if (branch == mainBranch) throw new InvalidOperationException(L.T("Team_MergeRequestNeedsBranch"));
        if ((await git.Changes()).Count > 0) throw new InvalidOperationException(L.T("Team_UncommittedChanges"));
        var server = await RequiredServer();
        var d = await Dialogs.Ask(shell, L.T("Team_CreateMergeRequest"), L.T("Common_Create"),
            new Field(L.T("Common_Title"), await git.WorkItemName(branch)), new Field(L.T("Common_Description"), "", 5));
        if (d == null) return;
        shell.Report(L.T("Team_Pushing"));
        await git.Push();
        var s = await server.CreateMergeRequest(branch, mainBranch, d[0], d[1]);
        shell.Report(L.F("Team_MergeRequestCreatedNumber", s.Number));
        _ = RefreshGit();
        _ = RefreshServer(force: true);
        await Dialogs.Warn(shell, L.T("Team_MergeRequestCreated"), $"{s.Title}\n{s.Url}");
    }

    internal async Task Reviews()
    {
        await shell.Session.Flush();
        var server = await RequiredServer();
        await new ReviewsWindow(server, shell.Session.ActiveProject!, Git!).ShowDialog(shell);
        await shell.Session.Reload();
        // what was approved or merged in the window changes the list and the badge of the review panel
        _ = RefreshServer(force: true);
    }

    internal async Task PrepareEdition()
    {
        if (shell.Session.ActiveManual == null) return;
        await shell.Session.Flush();
        await new PublishWindow(shell.Session.ActiveProject!, shell.Session.ActiveManual.Name, null, prepareOnly: true).ShowDialog(shell);
        await shell.Session.Reload();
    }

    internal async Task ReleaseCurrent()
    {
        if (shell.Session.ActiveManual == null || Git is not { } git) return;
        await shell.Session.Flush();
        var project = shell.Session.ActiveProject!;
        var manual = shell.Session.ActiveManual.Name;
        var head = await git.Head() ?? throw new InvalidOperationException(L.T("Release_NoCommit"));
        var remote = await git.RemoteUrl();
        var server = await shell.CurrentSettings.Server(remote);
        var publishing = new Publishing(project, manual, server);
        var errors = (await publishing.Check(requireMain: false)).Where(p => p.Severity == Severity.Error).ToList();
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors.Select(p => p.Message)));
        var tag = $"{manual}/v{Manual.ReadConfig(project, manual).Document.Version}";
        var delivery = L.T(remote == null ? "Release_Local" : server == null ? "Release_Push" : "Release_GitLab");
        var title = L.T("Release_Current");
        if (!await Dialogs.Confirm(shell, title, L.F("Release_Confirm", tag, head[..10], delivery), L.T("Publish_Publish"))) return;
        List<Attachment> files;
        string url;
        while (true)
        {
            try
            {
                (files, url) = await publishing.Publish(null, t => shell.Report(t), head);
                break;
            }
            catch (Exception ex) when (ex is ServerError or System.Net.Http.HttpRequestException or TaskCanceledException or GitError)
            {
                if (!await Dialogs.Confirm(shell, title, ex.Message, L.T("Release_Retry"))) return;
            }
        }
        await shell.Session.Reload();
        await Dialogs.Warn(shell, title, L.F("Publish_Done", string.Join('\n', files.Select(f => f.FilePath).Append(url))));
    }

    internal async Task Publish()
    {
        if (shell.Session.ActiveManual == null) return;
        await shell.Session.Flush();
        var git = Git!;
        // editions come from the main branch: from a branch with no pending changes, switching to it is offered
        var mainBranch = await git.MainBranch();
        if (await git.Branch() != mainBranch && (await git.Changes()).Count == 0 && !await git.IsMerging())
        {
            if (!await Dialogs.Confirm(shell, L.T("Team_PublishEdition"), L.T("Team_PublishFromMain"), L.T("Team_SwitchToMain")))
                return;
            await git.Switch(mainBranch);
            if (await git.RemoteUrl() != null) await Update();
            else await shell.Session.Reload();
            if (await git.Branch() != mainBranch || await git.IsMerging()) return;
        }
        var server = await shell.CurrentSettings.Server(git);
        await new PublishWindow(shell.Session.ActiveProject!, shell.Session.ActiveManual.Name, server).ShowDialog(shell);
        await shell.Session.Reload();
    }

    internal async Task ManualData()
    {
        if (shell.Session.ActiveManual == null) return;
        await shell.Session.Flush();
        var cfg = Manual.ReadConfig(shell.Session.ActiveProject!, shell.Session.ActiveManual.Name);
        var projectFile = Path.Combine(shell.Session.ActiveProject!.Root, "project.yml");
        var projectBefore = File.GetLastWriteTimeUtc(projectFile);
        if (!await ManualDetails.Show(shell, cfg, shell.Session.ActiveProject, shell.Session.ActiveManual.KnownConditions()))
        {
            // the project's variables may have changed even if the manual's details were not saved
            if (File.GetLastWriteTimeUtc(projectFile) != projectBefore) await shell.Session.Reload();
            return;
        }
        Text.Write(Path.Combine(shell.Session.ActiveManual.Folder, "manual.yml"), Yaml.Write(cfg));
        await shell.Session.Reload();
        shell.C<TextBlock>("ManualName").Text = cfg.HelpTitle;
    }
}
