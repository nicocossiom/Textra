using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

internal sealed class RepositoryPicker : Grid
{
    private readonly CancellationTokenSource _stop = new();
    private readonly ListBox _list = new() { Name = "GitLabProjects" };
    private readonly TextBox _filter = new() { Name = "ProjectFilter", PlaceholderText = L.T("StartScreen_FilterProjects"), IsVisible = false };
    private readonly TextBlock _state = Dialogs.Text("", "muted");
    private readonly ProgressBar _loading = new() { Height = 3, IsIndeterminate = true, IsVisible = false };
    private readonly List<RemoteProject> _projects = [];
    private readonly Button _download = Dialogs.Button(L.T("StartScreen_Download"), primary: true);
    private readonly Button _login;
    private readonly StackPanel _form = new() { Spacing = 8 };
    private readonly TextBox _server = new() { Name = "GitLabHost", PlaceholderText = "https://gitlab.example.org" };
    private readonly TextBox _token = new() { Name = "RepositoryToken", PasswordChar = '•',
        RevealPassword = false, PlaceholderText = L.T("StartScreen_Token"), IsVisible = false };
    private readonly Button _createToken = Dialogs.Button(L.T("StartScreen_GetToken"));
    private readonly Button _signOut = Dialogs.Button(L.T("Shell_SignOut"));
    private string _host = "";
    private readonly bool _github;
    private readonly Settings _settings;
    private readonly CheckBox _custom = new() { Name = "CustomGitLab", Content = L.T("StartScreen_Custom") };
    private readonly StackPanel _top = new() { Spacing = 8 };
    private readonly Button _switch = Dialogs.Button(L.T("StartScreen_ChangeServer"));

    internal void Cancel() => _stop.Cancel();

    internal RepositoryPicker(bool github, Settings settings, Func<StartScreen.Choice, string, Task> choose)
    {
        _github = github;
        _settings = settings;
        RowDefinitions = new RowDefinitions("Auto,*,Auto");
        RowSpacing = 10;
        SetRow(_top, 1);
        _top.VerticalAlignment = VerticalAlignment.Center;
        _top.MaxWidth = 420;
        Children.Add(_top);
        _top.Children.Add(_form);
        var symbol = Ui.Render(github ? "Github" : "Gitlab", "");
        symbol.Width = symbol.Height = 44;
        symbol.HorizontalAlignment = HorizontalAlignment.Center;
        _form.Children.Add(symbol);
        var intro = new TextBlock { Text = L.T(github ? "StartScreen_GitHubIntro" : "StartScreen_GitLabIntro"),
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(6) };
        _form.Children.Add(intro);
        _state.TextWrapping = TextWrapping.Wrap;
        _login = Dialogs.Button(L.T(github ? "StartScreen_GitHubLogin" : "StartScreen_SignIn"), primary: true);
        _login.HorizontalAlignment = HorizontalAlignment.Stretch;
        _login.Name = github ? "StartGitHubSignIn" : "StartSignIn";
        _login.Click += async (_, _) => await Load(true);

        if (!github)
        {
            if (settings.AccountHost != "gitlab.com") _server.Text = settings.AccountHost;
            _form.Children.Add(_custom);
            _form.Children.Add(_server);

            _server.IsVisible = false;
            _custom.IsCheckedChanged += (_, _) =>
            {
                _server.IsVisible = _custom.IsChecked == true;
                symbol.IsVisible = intro.IsVisible = !_server.IsVisible;
                UpdateServer();
            };
            _server.TextChanged += (_, _) => UpdateServer();
        }
        void UpdateServer()
        {
            ResetToken();
            _state.Text = _server.IsVisible ? L.T("StartScreen_HostHint") : "";
            if (!_server.IsVisible || CustomHost() is not { } host) return;
            _state.Text = host;
            if (settings.OAuthClient(host) == null && !settings.HasOAuthSession(host)) OfferToken(host);
        }
        void ResetToken()
        {
            _token.Text = "";
            _token.IsVisible = _createToken.IsVisible = false;
            if (!_github) _login.Content = L.T("StartScreen_SignIn");
        }
        _createToken.Name = "CreateRepositoryToken";
        _createToken.HorizontalAlignment = HorizontalAlignment.Center;
        _createToken.Classes.Add("tool");
        _createToken.IsVisible = false;
        _createToken.Click += (_, _) => AccountController.OpenWeb(_github
            ? "https://github.com/settings/personal-access-tokens/new"
            : GitLab.TokenPage(_host, "Textra"));
        _form.Children.Add(_createToken);
        _form.Children.Add(_token);
        _form.Children.Add(_login);
        _signOut.IsVisible = _switch.IsVisible = false;
        void Reset()
        {
            ResetToken();
            _projects.Clear();
            _filter.Text = "";
            _list.ItemsSource = null;
            _list.IsVisible = _download.IsVisible = _switch.IsVisible = _signOut.IsVisible = _filter.IsVisible = false;
            _form.IsVisible = true;
            SetRow(_top, 1);
            _top.MaxWidth = 420;
            _state.TextAlignment = TextAlignment.Center;
            _state.Text = "";
        }
        _switch.Click += (_, _) => { Reset(); _custom.IsChecked = !_custom.IsChecked; };
        _signOut.Click += (_, _) =>
        {
            _settings.ForgetRepositorySession(_host);
            Reset();
            if (!_github) UpdateServer();
        };
        var status = new DockPanel();
        DockPanel.SetDock(_signOut, Dock.Right);
        status.Children.Add(_signOut);
        DockPanel.SetDock(_switch, Dock.Right);
        status.Children.Add(_switch);
        status.Children.Add(_state);
        _top.Children.Add(status);
        _top.Children.Add(_loading);
        _top.Children.Add(_filter);
        _filter.TextChanged += (_, _) => RenderList();
        _list.IsVisible = false;
        if (github) _list.Name = "GitHubProjects";
        SetRow(_list, 1);
        Children.Add(_list);
        _download.Name = "DownloadProject";
        _download.IsVisible = _download.IsEnabled = false;
        _download.HorizontalAlignment = HorizontalAlignment.Right;
        SetRow(_download, 2);
        Children.Add(_download);
        _list.SelectionChanged += (_, _) => _download.IsEnabled = _list.SelectedItem != null;
        async Task Download()
        {
            if (_list.SelectedItem is ListBoxItem { Tag: RemoteProject project })
                await choose(StartScreen.Choice.Download, project.Repository);
        }
        _download.Click += async (_, _) => await Download();
        _list.DoubleTapped += async (_, _) => await Download();
        _state.Text = "";
        _state.TextAlignment = TextAlignment.Center;
        var host = github ? "github.com" : "gitlab.com";
        if (settings.HasOAuthSession(host)) _ = Load(false);
        else if (settings.OAuthClient(host) == null) OfferToken(host);
    }

    private string? CustomHost()
    {
        var value = _server.Text?.Trim() ?? "";
        return Uri.TryCreate(value.Contains("://") ? value : "https://" + value, UriKind.Absolute, out var uri)
            && uri.Scheme == "https" && uri.UserInfo.Length == 0 && uri.PathAndQuery == "/" && uri.Fragment.Length == 0
            && !uri.Host.TrimEnd('.').Equals("github.com", StringComparison.OrdinalIgnoreCase) ? uri.Authority : null;
    }

    private void OfferToken(string host)
    {
        _host = host;
        _token.IsVisible = _createToken.IsVisible = true;
        if (!_github) _login.Content = L.T("StartScreen_Connect");
        _state.Text = L.T(_github ? "StartScreen_GitHubToken" : "StartScreen_GitLabToken");
    }

    private async Task Load(bool interactive)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var cancel = timeout.Token;
        _form.IsEnabled = false;
        _loading.IsVisible = true;
        try
        {
            var host = _github ? "github.com" : "gitlab.com";
            if (_custom.IsChecked == true)
            {
                host = CustomHost() ?? throw new ArgumentException(L.T("StartScreen_HostHint"));
            }
            cancel.ThrowIfCancellationRequested();
            if (host != _host) _token.Text = "";
            _host = host;
            var token = _token.IsVisible && _host == host ? _token.Text?.Trim() : null;
            OAuthSession? pending = null;
            if (!string.IsNullOrEmpty(token))
                pending = new OAuthSession(token, "", DateTimeOffset.MaxValue);
            else
                token = await _settings.GitCredential(host);
            if (string.IsNullOrEmpty(token))
            {
                if (!interactive || _settings.OAuthClient(host) is not { } client)
                {
                    if (_settings.OAuthClient(host) == null) OfferToken(host);
                    else _state.Text = L.T("StartScreen_Timeout");
                    return;
                }
                if (_github)
                {
                    pending = await GitHub.Instance.SignIn(client, code =>
                    {
                        _state.Text = L.F("StartScreen_Device", code);
                        AccountController.OpenWeb("https://github.com/login/device");
                    }, cancel);
                    token = pending.Access;
                }
                else
                {
                    _state.Text = L.F("Shell_OAuthWaiting", host);
                    await _settings.SignInWithOAuth(host, AccountController.OpenAuthorization, cancel);
                    token = await _settings.GitCredential(host);
                }
            }
            if (string.IsNullOrEmpty(token)) throw new ServerError(L.F("StartScreen_ConnectionFailed", host));
            _state.Text = L.T("StartScreen_LoadingProjects");
            var result = _github ? await GitHub.Instance.Repositories(token, cancel)
                : await new GitLab(host, "", token).MyProjects().WaitAsync(cancel);
            cancel.ThrowIfCancellationRequested();
            if (pending != null) _settings.RememberRepositorySession(host, pending);
            _token.Text = "";
            DisplayProjects(host, result);
        }
        catch (OperationCanceledException) { _state.Text = L.T("StartScreen_Timeout"); }
        catch (Exception e)
        {
            _state.Text = e.Message.Split('\n')[0];
            _signOut.IsVisible = _host.Length > 0 && _settings.HasOAuthSession(_host);
        }
        finally { _form.IsEnabled = true; _loading.IsVisible = false; }
    }

    internal void DisplayProjects(string host, IEnumerable<RemoteProject> result)
    {
        _host = host;
        _signOut.IsVisible = _settings.HasOAuthSession(host);
        _projects.Clear();
        _projects.AddRange(result.Where(p => Uri.TryCreate(p.Repository, UriKind.Absolute, out var u)
            && u.Scheme == "https" && u.Authority.Equals(host, StringComparison.OrdinalIgnoreCase) && u.UserInfo.Length == 0));
        _state.Text = host + "  ·  " + L.T(_projects.Count == 0 ? "StartScreen_EmptyRemote" : "StartScreen_ChooseProject");
        _form.IsVisible = _projects.Count == 0;
        _filter.IsVisible = _list.IsVisible = _download.IsVisible = _projects.Count > 0;
        if (_projects.Count > 0)
        {
            _state.TextAlignment = TextAlignment.Left;
            SetRow(_top, 0);
            _top.MaxWidth = double.PositiveInfinity;
            _switch.IsVisible = !_github;
        }
        RenderList();
    }

    private void RenderList()
    {
        var query = _filter.Text?.Trim() ?? "";
        _list.ItemsSource = _projects.Where(p => p.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).Select(p =>
        {
            var row = new DockPanel();
            var icon = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(8), ClipToBounds = true,
                Margin = new Thickness(0, 0, 12, 0), Child = Ui.Render("Open") };
            icon.Bind(Border.BackgroundProperty, icon.GetResourceObservable("Raised"));
            icon.AttachedToVisualTree += async (_, _) =>
            {
                if (p.Avatar is { Length: > 0 } url && await AccountController.DownloadAvatar(url, 72) is { } bitmap)
                    icon.Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
            };
            row.Children.Add(icon);
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(Dialogs.Text(p.RelativePath, "muted small"));
            row.Children.Add(text);
            var item = new ListBoxItem { Content = row, Tag = p, Padding = new Thickness(10, 6) };
            Avalonia.Automation.AutomationProperties.SetName(item, p.RelativePath);
            return item;
        }).ToList();
    }
}
