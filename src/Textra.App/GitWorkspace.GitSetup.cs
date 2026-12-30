using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// Git has to be installed and know who signs before work can be saved: checked at start, told in a banner and on the
/// Git and GitLab settings page, with the way to put it right.
/// </summary>
internal sealed partial class GitWorkspace
{
    private const string GitDownload = "https://git-scm.com/downloads/win";

    private GitSetup? _gitSetup;

    /// <summary>Whether the open project's server answers, and how; null without a project or a server.</summary>
    private RemoteAccess? _remote;
    private Task? _remoteCheck;
    private bool _remoteAgain;
    private bool _remoteHidden;

    internal void PrepareGitWarning()
    {
        shell.C<Button>("GitWarningLater").Click += (_, _) =>
        {
            shell.C<Border>("GitWarning").IsVisible = false;
            if (_gitSetup is { Ready: true }) _remoteHidden = true;
        };
        shell.C<Button>("GitWarningAction").Click += async (_, _) => await shell.Try(async () =>
        {
            if (_gitSetup is { Installed: false }) AccountController.OpenWeb(GitDownload);
            else if (_gitSetup is { HasIdentity: false }) { if (await EditGitIdentity(shell)) ShowGitWarning(); }
            else await FixRemote(shell);
        });
    }

    internal async Task<GitSetup> CheckGit()
    {
        _gitSetup = await Git.Setup();
        ShowGitWarning();
        return _gitSetup;
    }

    private void ShowGitWarning()
    {
        var setup = _gitSetup;
        var banner = shell.C<Border>("GitWarning");
        if (setup is { Ready: false })
        {
            banner.IsVisible = true;
            shell.C<TextBlock>("GitWarningText").Text = L.T(setup.Installed ? "Git_SetupNoIdentity" : "Git_SetupMissing");
            shell.C<Button>("GitWarningAction").Content = L.T(setup.Installed ? "Git_SetIdentity" : "Git_Install");
            return;
        }
        // git is fine: then whether the server answers
        var remote = _remote;
        banner.IsVisible = remote is { Works: false } && !_remoteHidden;
        if (remote is not { Works: false }) return;
        shell.C<TextBlock>("GitWarningText").Text = RemoteProblem(remote);
        shell.C<Button>("GitWarningAction").Content = L.T(RemoteFix(remote));
    }

    private static string RemoteProblem(RemoteAccess r) =>
        L.F(r.Ssh ? "Git_RemoteSshFails" : r.WithSession ? "Git_RemoteSessionFails" : "Git_RemoteNoSession", Host(r.Url));

    /// <summary>What puts it right: over SSH, HTTPS with the app's session; over HTTPS, signing in.</summary>
    private static string RemoteFix(RemoteAccess r) => r.Ssh ? "Git_UseHttps" : "Shell_SignInWithGitLab";

    private static string Host(string url) => GitLab.AnalyzeRemote(url)?.Host ?? url;

    private async Task FixRemote(Window owner)
    {
        if (_remote is not { } r) return;
        if (r.Ssh)
        {
            if (Git is { } git) await git.UseHttps();
            // the remote's address changed: the panels and the server read it again
            _ = RefreshGit();
            // signed in to that server already, or now
            if (await shell.CurrentSettings.Server(Git.HttpsUrl(r.Url)) == null) await shell.Account.SignInToGitLab(owner);
        }
        else await shell.Account.SignInToGitLab(owner);
        await CheckRemote();
    }

    /// <summary>Checks the open project's server again (on opening it, and after signing in or out).</summary>
    internal async Task CheckRemote()
    {
        if (_remoteCheck != null) { _remoteAgain = true; await _remoteCheck; return; }
        _remoteCheck = Round();
        try { await _remoteCheck; }
        finally { _remoteCheck = null; }

        async Task Round()
        {
            do
            {
                _remoteAgain = false;
                var root = shell.Session.ActiveProject?.Root;
                var found = root == null ? null : await new Git(root).CheckRemote();
                if (root == shell.Session.ActiveProject?.Root) _remote = found;
            } while (_remoteAgain);
            _remoteHidden = false;
            ShowGitWarning();
            RemoteChanged?.Invoke();
        }
    }

    /// <summary>The settings page, if open, redraws its server line.</summary>
    private event Action? RemoteChanged;

    /// <summary>What the settings page shows about git, redrawn when it changes.</summary>
    internal Control GitSetupGroup()
    {
        var holder = new ContentControl { Name = "GitSetup" };
        void Draw()
        {
            var setup = _gitSetup;
            var panel = new StackPanel { Spacing = 10 };
            var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            var again = new Button { Content = Ui.TextIcon("Sync", L.T("Git_CheckAgain")) };
            again.Click += async (_, _) => await shell.Try(async () => { await CheckGit(); Draw(); });
            if (setup == null)
                panel.Children.Add(ProjectSidebar.Note(L.T("Work_LoadingRepository")));
            else if (!setup.Installed)
            {
                panel.Children.Add(new TextBlock { Name = "GitSetupState", Text = L.T("Git_SetupMissing"), TextWrapping = TextWrapping.Wrap, Classes = { "error" } });
                var install = new Button { Content = Ui.TextIcon("External", L.T("Git_Install")), Classes = { "primary" } };
                install.Click += (_, _) => AccountController.OpenWeb(GitDownload);
                buttons.Children.Add(install);
                buttons.Children.Add(again);
                panel.Children.Add(buttons);
                panel.Children.Add(ProjectSidebar.Note(L.T("Git_InstallHelp")));
            }
            else
            {
                var ready = setup.HasIdentity;
                var state = new TextBlock
                {
                    Name = "GitSetupState", TextWrapping = TextWrapping.Wrap,
                    Text = ready ? L.F("Git_SetupReady", setup.Version!, setup.Name, setup.Email) : L.T("Git_SetupNoIdentity"),
                };
                if (!ready) state.Classes.Add("error");
                panel.Children.Add(state);
                var identity = new Button { Name = "GitIdentity", Content = Ui.TextIcon("User", L.T(ready ? "Git_ChangeIdentity" : "Git_SetIdentity")) };
                if (!ready) identity.Classes.Add("primary");
                identity.Click += async (_, _) => await shell.Try(async () =>
                {
                    if (await EditGitIdentity(TopLevel.GetTopLevel(identity) as Window)) Draw();
                });
                buttons.Children.Add(identity);
                if (!ready) buttons.Children.Add(again);
                panel.Children.Add(buttons);
            }
            if (setup is { Ready: true } && shell.Session.ActiveProject != null) panel.Children.Add(RemoteLine());
            holder.Content = SettingsDialog.Group(L.T("Git_SetupTitle"), panel);
        }
        Draw();
        if (_gitSetup == null) _ = shell.Try(async () => { await CheckGit(); Draw(); });
        RemoteChanged += Draw;
        holder.DetachedFromVisualTree += (_, _) => RemoteChanged -= Draw;
        return holder;

        // the open project's server: how it is reached, and whether it answers
        Control RemoteLine()
        {
            var line = new StackPanel { Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
            var r = _remote;
            var text = new TextBlock { Name = "RemoteState", TextWrapping = TextWrapping.Wrap };
            var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            var again = new Button { Content = Ui.TextIcon("Sync", L.T("Git_CheckAgain")) };
            again.Click += async (_, _) => { again.IsEnabled = false; text.Text = L.T("Git_RemoteChecking"); await shell.Try(CheckRemote); };
            if (r == null) text.Text = _remoteCheck != null ? L.T("Git_RemoteChecking") : L.T("Git_RemoteNone");
            else if (r.Works)
                text.Text = L.F(r.Ssh ? "Git_RemoteSshWorks" : r.WithSession ? "Git_RemoteSessionWorks" : "Git_RemoteCredentialsWork", Host(r.Url));
            else
            {
                text.Text = RemoteProblem(r);
                text.Classes.Add("error");
                var fix = new Button { Name = "FixRemote", Content = Ui.TextIcon(r.Ssh ? "Gitlab" : "User", L.T(RemoteFix(r))), Classes = { "primary" } };
                fix.Click += async (_, _) => await shell.Try(() => FixRemote(TopLevel.GetTopLevel(fix) as Window ?? shell));
                buttons.Children.Add(fix);
            }
            line.Children.Add(text);
            if (r is { Works: false }) line.Children.Add(new SelectableTextBlock { Text = r.Error, TextWrapping = TextWrapping.Wrap, Classes = { "muted", "small" } });
            if (r is { Works: true, Ssh: true }) line.Children.Add(ProjectSidebar.Note(L.T("Git_RemoteSshNote")));
            buttons.Children.Add(again);
            if (r != null) line.Children.Add(buttons);
            return line;
        }
    }

    /// <summary>Asks for the name and email git signs with, filled in from GitLab when nothing is set.</summary>
    private async Task<bool> EditGitIdentity(Window? owner)
    {
        var setup = _gitSetup ?? await CheckGit();
        var root = new StackPanel { Margin = new Thickness(20), Spacing = 14 };
        root.Children.Add(Dialogs.Text(L.T("Git_IdentityHelp")));
        TextBox Field(string label, string name, string value)
        {
            var field = new StackPanel { Spacing = 4 };
            field.Children.Add(Dialogs.Text(L.T(label), "muted small"));
            var box = new TextBox { Name = name, Text = value };
            Avalonia.Automation.AutomationProperties.SetName(box, L.T(label));
            field.Children.Add(box);
            root.Children.Add(field);
            return box;
        }
        var name = Field("Git_IdentityName", "GitName", setup.Name.Length > 0 ? setup.Name : shell.Account.SignedInProfile?.Name ?? "");
        var email = Field("Git_IdentityEmail", "GitEmail", setup.Email.Length > 0 ? setup.Email : shell.Account.SignedInProfile?.Email ?? "");
        Window v = null!;
        var saved = false;
        var save = Dialogs.Button(L.T("Common_Save"), primary: true);
        save.IsDefault = true;
        void Enable() => save.IsEnabled = (name.Text ?? "").Trim().Length > 0 && (email.Text ?? "").Trim().Contains('@');
        name.TextChanged += (_, _) => Enable();
        email.TextChanged += (_, _) => Enable();
        Enable();
        save.Click += async (_, _) => await shell.Try(async () =>
        {
            await Git.SetIdentity(name.Text!.Trim(), email.Text!.Trim());
            saved = true;
            v.Close();
        });
        root.Children.Add(Dialogs.Footer(Dialogs.Button(L.T("Common_Cancel"), () => v.Close()), save));
        v = Dialogs.Window(L.T("Git_IdentityTitle"), root, 460);
        v.Opened += (_, _) => (name.Text?.Length > 0 ? email : name).Focus();
        await v.ShowDialog(owner ?? shell);
        if (saved) await CheckGit();
        return saved;
    }
}
