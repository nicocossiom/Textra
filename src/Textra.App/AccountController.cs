using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Textra.App.Theme;
using Textra.Engine;

namespace Textra.App;

internal sealed class AccountController(MainWindow shell)
{
    internal bool MembersLoading { get; private set; }
    internal Profile? SignedInProfile { get; private set; }
    internal List<Profile> Members { get; private set; } = [];
    internal string? ProjectWeb { get; private set; }

    internal async Task LoadAccount()
    {
        MembersLoading = true;
        shell.Repository.ShowLoading();
        shell.Repository.RenderWork();
        Profile? profile = null;
        List<Profile> members = [];
        string? web = null;
        try
        {
            var state = await shell.Repository.GitState();
            if (state?.RemoteUrl is { } url && await shell.CurrentSettings.Server(url) is { } server)
            {
                // the profile and the team at once: two requests that do not depend on each other
                var p = server.Profile();
                var m = server.Members();
                await Task.WhenAll(p, m);
                (profile, members) = (await p, await m);
                if (GitLab.AnalyzeRemote(url) is { } r) web = $"https://{r.Host}/{r.Project}";
            }
            else if (await shell.CurrentSettings.Account() is { } account) profile = await account.Profile();
        }
        catch (Exception e) when (e is ServerError or HttpRequestException or TaskCanceledException or GitError)
        {
            MainWindow.Register("account: " + e.Message);
        }
        (SignedInProfile, Members, ProjectWeb) = (profile, members, web);
        MembersLoading = false;
        shell.Repository.ShowLoading();
        shell.C<PathIcon>("AvatarEmpty").IsVisible = SignedInProfile == null;
        shell.C<TextBlock>("AvatarInitials").Text = SignedInProfile == null ? "" : string.Concat(SignedInProfile.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));
        shell.C<Image>("AvatarImage").Source = null;
        ToolTip.SetTip(shell.C<Button>("AccountButton"), SignedInProfile == null ? L.T("Shell_NotSignedIn") : $"{SignedInProfile.Name} (@{SignedInProfile.User})");
        shell.Repository.RenderSync();
        if (SignedInProfile != null && await DownloadAvatar(SignedInProfile.Avatar, 48) is { } image)
        {
            shell.C<Image>("AvatarImage").Source = image;
            shell.C<TextBlock>("AvatarInitials").Text = "";
        }
        shell.Repository.RenderWork();
        shell.Navigation.RenderReview();
        // another account sees other merge requests (or none, signed out)
        if (shell.Session.ActiveProject != null) _ = shell.Repository.RefreshServer();
        // and the server may now let git in, or no longer
        _ = shell.Try(shell.Repository.CheckRemote);
    }

    private const int MaxAvatars = 128;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Bitmap?> Avatars = new(StringComparer.Ordinal);
    private static readonly HttpClient AvatarHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>A person's picture on GitLab, downloaded once per session.</summary>
    internal static async Task<Bitmap?> DownloadAvatar(string url, int width)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal)) return null;
        if (Avatars.TryGetValue(url, out var done)) return done;
        Bitmap? image = null;
        try
        {
            using var data = new MemoryStream(await AvatarHttp.GetByteArrayAsync(url).ConfigureAwait(false));
            image = Bitmap.DecodeToWidth(data, width);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or ArgumentException or InvalidOperationException) { }
        if (Avatars.Count >= MaxAvatars) Avatars.Clear();
        return Avatars[url] = image;
    }

    /// <summary>A circle with the person's picture, or their initials.</summary>
    internal static Border PersonCircle(Profile p, double side)
    {
        var initials = new TextBlock
        {
            Text = string.Concat(p.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(x => char.ToUpperInvariant(x[0]))),
            FontSize = side * 0.42, FontWeight = Avalonia.Media.FontWeight.Bold, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var image = new Image { Stretch = Avalonia.Media.Stretch.UniformToFill };
        var circle = new Border { Width = side, Height = side, CornerRadius = new CornerRadius(side / 2), ClipToBounds = true, Child = new Panel { Children = { initials, image } } };
        circle.Bind(Border.BackgroundProperty, circle.GetResourceObservable("Raised"));
        ToolTip.SetTip(circle, $"{p.Name} (@{p.User})");
        _ = Task.Run(async () =>
        {
            if (await DownloadAvatar(p.Avatar, 64) is { } b) await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { image.Source = b; initials.Text = ""; });
        });
        return circle;
    }

    internal void MenuSync()
    {
        var menu = new MenuFlyout();
        if (SignedInProfile != null) menu.Items.Add(new MenuItem { Header = $"{SignedInProfile.Name}  @{SignedInProfile.User}", IsEnabled = false, Icon = Ui.Render("User") });
        menu.Items.Add(Ui.Entry(L.T("Command_Pull"), "Sync", () => _ = shell.Actions.Execute("work.pull"), shell.Actions.GestureOf("work.pull"), ProjectWeb != null));
        if (ProjectWeb != null) menu.Items.Add(Ui.Entry(L.T("Shell_OpenProjectInGitLab"), "External", () => OpenWeb(ProjectWeb)));
        else menu.Items.Add(new MenuItem { Header = L.T("Shell_ProjectNotInGitLab"), IsEnabled = false, Icon = Ui.Render("NoCloud") });
        menu.Items.Add(new Separator());
        if (SignedInProfile == null) menu.Items.Add(Ui.Entry(L.T("Shell_SignInWithGitLabMenu"), "User", () => _ = shell.Try(() => SignInToGitLab())));
        menu.Items.Add(Ui.Entry(L.T(SignedInProfile == null ? "Shell_SignInWithToken" : "Shell_SwitchAccount"), "Key", () => _ = shell.Try(RequestToken)));
        menu.ShowAt(shell.C<Button>("StatusSync"));
    }

    internal void MenuAccount()
    {
        var menu = new MenuFlyout();
        if (SignedInProfile != null)
        {
            menu.Items.Add(new MenuItem { Header = $"{SignedInProfile.Name}  @{SignedInProfile.User}", IsEnabled = false, Icon = Ui.Render("User") });
            menu.Items.Add(Ui.Entry(L.T("Shell_ViewProfile"), "External", () => OpenWeb(SignedInProfile.Url)));
        }
        else
        {
            menu.Items.Add(new MenuItem { Header = L.T("Shell_NotSignedIn"), IsEnabled = false, Icon = Ui.Render("NoCloud") });
            menu.Items.Add(Ui.Entry(L.T("Shell_SignInWithGitLabMenu"), "User", () => _ = shell.Try(() => SignInToGitLab())));
        }
        menu.Items.Add(Ui.Entry(L.T(SignedInProfile == null ? "Shell_SignInWithToken" : "Shell_ChangeToken"), "Key", () => _ = shell.Try(RequestToken)));
        menu.Items.Add(Ui.Entry(L.T("Command_Settings"), "Settings", () => _ = shell.Actions.Execute("settings.open"), shell.Actions.GestureOf("settings.open")));
        menu.Items.Add(Ui.Entry(L.T("Command_HowItWorks"), "Help", () => _ = shell.Actions.Execute("help.workflow")));
        menu.Items.Add(Ui.Entry(L.T("Command_About"), "Help", () => _ = shell.Actions.Execute("help.about")));
        if (SignedInProfile != null)
            menu.Items.Add(Ui.Entry(L.T("Shell_SignOut"), "SignOut", () => _ = shell.Try(async () =>
            {
                shell.CurrentSettings.SignOut(await SessionHost());
                await LoadAccount();
            })));
        menu.ShowAt(shell.C<Button>("AccountButton"));
    }

    internal static void OpenWeb(string url)
    {
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    /// <summary>The server to sign in to: the open project's or, without one, the account's.</summary>
    internal async Task<string> SessionHost() =>
        await shell.Repository.GitState() is { RemoteUrl: { } url } && GitLab.AnalyzeRemote(url) is { } r ? r.Host : shell.CurrentSettings.AccountHost;

    /// <summary>
    /// Sign-in with OAuth: asks for the registered application's id if it is missing, opens GitLab in the browser and
    /// waits for the redirect back. Returns whether the session was started.
    /// </summary>
    internal async Task<bool> SignInToGitLab(Window? owner = null)
    {
        owner ??= shell;
        var host = await SessionHost();
        if (shell.CurrentSettings.OAuthClient(host) == null)
        {
            var r = await Dialogs.Ask(owner, L.T("Shell_SignInWithGitLab"), L.T("Common_Continue"),
                new Field(L.F("Shell_OAuthApplicationId", host)));
            if (r == null || r[0].Trim().Length == 0) return false;
            shell.CurrentSettings.OAuthClients[host] = r[0].Trim();
            shell.CurrentSettings.Save();
        }
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var root = new StackPanel { Margin = new Thickness(24, 20), Spacing = 16 };
        root.Children.Add(Dialogs.Text(L.F("Shell_OAuthWaiting", host)));
        var cancelButton = Dialogs.Button(L.T("Common_Cancel"), () => cancel.Cancel());
        cancelButton.Name = "CancelSignIn";
        root.Children.Add(Dialogs.Footer(cancelButton));
        var wait = Dialogs.Window(L.T("Shell_SignInWithGitLab"), root, 440);
        wait.Name = "SignInWait";
        var finished = false;
        wait.Closed += (_, _) => { if (!finished) cancel.Cancel(); };
        _ = wait.ShowDialog(owner);
        try
        {
            await shell.CurrentSettings.SignInWithOAuth(host, OpenAuthorization, cancel.Token);
        }
        catch (OperationCanceledException) { return false; }
        finally
        {
            finished = true;
            wait.Close();
        }
        shell.CurrentSettings.Token = null;
        shell.CurrentSettings.Save();
        await LoadAccount();
        return true;
    }

    /// <summary>Opens the authorization page in the browser. In the tests, with a fake server, it requests it without a browser.</summary>
    internal static void OpenAuthorization(string url)
    {
        if (Settings.TestOAuthServer != null)
        {
            _ = Task.Run(async () =>
            {
                using var http = new HttpClient();
                try { await http.GetAsync(url); } catch (HttpRequestException) { }
            });
            return;
        }
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    /// <summary>
    /// Sign-in with a personal access token: opens GitLab's page to create one (name and "api" scope filled in), and
    /// checks it with GitLab before keeping it.
    /// </summary>
    internal async Task RequestToken()
    {
        var host = await SessionHost();
        var root = new StackPanel { Margin = new Thickness(20), Spacing = 14 };
        root.Children.Add(Dialogs.Text(L.T("Shell_TokenHelp")));
        var create = new Button { Name = "CreateToken", Content = Ui.TextIcon("External", L.T("Shell_CreateToken")) };
        create.Classes.Add("action");
        create.Click += (_, _) => OpenWeb(GitLab.TokenPage(host, "Textra"));
        root.Children.Add(create);
        var field = new StackPanel { Spacing = 4 };
        field.Children.Add(Dialogs.Text(L.T("Shell_TokenField"), "muted small"));
        var box = new TextBox { Name = "Token", PasswordChar = '•', RevealPassword = false };
        Avalonia.Automation.AutomationProperties.SetName(box, L.T("Shell_TokenField"));
        field.Children.Add(box);
        root.Children.Add(field);
        var state = Dialogs.Text("", "small");
        state.IsVisible = false;
        root.Children.Add(state);
        Window v = null!;
        Profile? signedIn = null;
        string? token = null;
        var save = Dialogs.Button(L.T("Common_Save"), primary: true);
        save.IsDefault = true;
        save.IsEnabled = false;
        box.TextChanged += (_, _) => { save.IsEnabled = (box.Text ?? "").Trim().Length > 0; state.IsVisible = false; };
        save.Click += async (_, _) =>
        {
            var t = (box.Text ?? "").Trim();
            save.IsEnabled = false;
            state.Classes.Set("error", false);
            state.Classes.Set("muted", true);
            state.Text = L.T("Shell_CheckingToken");
            state.IsVisible = true;
            try
            {
                signedIn = await new GitLab(host, "", t).Profile();
                token = t;
                v.Close();
            }
            catch (Exception e) when (e is ServerError or HttpRequestException or TaskCanceledException)
            {
                state.Classes.Set("muted", false);
                state.Classes.Set("error", true);
                state.Text = L.F("Shell_TokenRejected", e.Message.Split('\n')[0]);
                save.IsEnabled = true;
            }
        };
        root.Children.Add(Dialogs.Footer(Dialogs.Button(L.T("Common_Cancel"), () => v.Close()), save));
        v = Dialogs.Window(L.T("Shell_GitLabSession"), root, 480);
        v.Opened += (_, _) => box.Focus();
        await v.ShowDialog(shell);
        if (token == null || signedIn == null) return;
        shell.CurrentSettings.RememberRepositorySession(host, new OAuthSession(token, "", DateTimeOffset.MaxValue));
        shell.Report(L.F("Shell_SignedInAs", signedIn.Name, signedIn.User));
        await LoadAccount();
    }
}
