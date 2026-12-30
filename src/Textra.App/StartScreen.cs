using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Textra.Engine;

namespace Textra.App;

/// <summary>The project launcher remains mounted while a picker or wizard is open.</summary>
internal sealed class StartScreen : Grid
{
    internal enum Choice { Open, New, Download, Url, Recent, Import, Guide }

    private readonly Grid _page = new() { MaxWidth = 806, Margin = new Thickness(32, 0),
        RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 10 };
    private readonly Grid _home = new() { ColumnDefinitions = new ColumnDefinitions("*,1,*"), ColumnSpacing = 23 };
    private readonly Border _container = new() { Name = "ProjectContainer", Padding = new Thickness(24, 18),
        CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1) };
    private readonly Grid _bar = new() { Height = 50, Background = Brushes.Transparent };
    private readonly DockPanel _footer = new() { Height = 46, Margin = new Thickness(16, 0) };
    private readonly Grid _panel = new() { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 16 };
    private readonly Border _sheet = new() { MaxWidth = 850, Margin = new Thickness(24, 16), Padding = new Thickness(24),
        CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), IsVisible = false };
    private readonly Button _back = new() { Name = "StartBack", Content = Ui.TextIcon("Back", L.T("Shell_Back")),
        Classes = { "tool" }, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _title = new() { FontSize = 20, FontWeight = FontWeight.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _status = Dialogs.Text("");
    private Action? _goBack;
    private Control? _progress;
    private Choice _choice;
    // Keep unfinished launcher forms in this window only. Never persist repository URLs.
    internal Dictionary<string, string[]> Drafts { get; } = new();
    internal bool Running => _progress != null;

    private void Navigate(string title, Control? content, Action? back = null)
    {
        _goBack = back;
        _back.IsVisible = back != null;
        _title.Text = title;
        _body.Content = content;
        _container.Child = content == null ? _home : _panel;
    }

    private void Home() => Navigate("", null);
    internal void Progress(string message) => _status.Text = message;
    internal void FinishPrompt() => Navigate("Textra", _progress);

    internal void Prompt(string title, Control body, Control? focus, Action back)
    {
        var step = new StackPanel { MaxWidth = 600, Spacing = 16, Margin = new Thickness(8, 12) };
        if (title == L.T("Transfer_Source") || title == L.T("StartScreen_Url"))
            step.Children.Add(Dialogs.Text(L.T(_choice == Choice.Import ? "StartScreen_ImportSteps" : "StartScreen_DownloadSteps"), "muted"));
        step.Children.Add(body);
        Navigate(title, new ScrollViewer { Content = step, HorizontalContentAlignment = HorizontalAlignment.Stretch }, back);
        Dispatcher.UIThread.Post(() => focus?.Focus(), DispatcherPriority.Loaded);
    }

    internal StartScreen(Settings settings, Func<Choice, string?, Task> run, Action close, Func<Control> appearance, Func<Task> restart)
    {
        Children.Add(new StartScreenSky { IsHitTestVisible = false });
        var frame = new DockPanel();
        Children.Add(frame);
        var bar = _bar;
        WindowDecorationProperties.SetElementRole(bar, WindowDecorationsElementRole.TitleBar);
        var dismiss = new Button
        {
            Name = "StartClose", Content = Ui.Render("Close"), CornerRadius = new CornerRadius(9),
            Width = 34, Height = 34, Margin = new Thickness(0, 6, 14, 0), Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right, HorizontalContentAlignment = HorizontalAlignment.Center
        };
        dismiss.Classes.Add("tool");
        Avalonia.Automation.AutomationProperties.SetName(dismiss, L.T("Common_Close"));
        dismiss.Click += (_, _) => close();
        var palette = new Button { Name = "StartAppearance", Content = Ui.TextIcon("Palette", L.T("Settings_Appearance")),
            Classes = { "tool" }, Height = 34, CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 56, 0) };
        void CloseAppearance()
        {
            _sheet.IsVisible = false;
            _sheet.Child = null;
            frame.IsVisible = true;
            palette.Focus();
        }
        palette.Click += (_, _) =>
        {
            var back = new Button { Name = "AppearanceBack", Content = Ui.TextIcon("Back", L.T("Shell_Back")),
                Classes = { "tool" }, HorizontalAlignment = HorizontalAlignment.Left };
            back.Click += (_, _) => CloseAppearance();
            var title = new TextBlock { Text = L.T("Settings_Appearance"), FontSize = 20, FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var header = new Grid { Children = { title, back } };
            var scroll = new ScrollViewer { Content = appearance(), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Grid.SetRow(scroll, 1);
            _sheet.Child = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 16,
                Children = { header, scroll } };
            frame.IsVisible = false;
            _sheet.IsVisible = true;
            back.Focus();
        };
        foreach (var b in new[] { dismiss, palette })
        {
            WindowDecorationProperties.SetElementRole(b, WindowDecorationsElementRole.User);
            b.Bind(Button.BackgroundProperty, b.GetResourceObservable("Panel"));
            bar.Children.Add(b);
        }
        DockPanel.SetDock(bar, Dock.Top);
        frame.Children.Add(bar);
        var languages = new MenuFlyout();
        var language = new Button { Name = "StartLanguage", Classes = { "tool" }, Flyout = languages,
            Content = Ui.TextIcon("Web", L.Language == "es" ? "Español  ▾" : "English  ▾") };
        Avalonia.Automation.AutomationProperties.SetName(language, L.T("Settings_Language"));
        var apply = Dialogs.Button(L.T("Settings_RestartNow"), async () => await restart());
        apply.IsVisible = false;
        foreach (var (id, label) in new[] { ("en", "English"), ("es", "Español") })
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) =>
            {
                L.Choose(id);
                language.Content = Ui.TextIcon("Web", label + "  ▾");
                apply.IsVisible = id != L.Language;
            };
            languages.Items.Add(item);
        }
        _footer.Children.Add(language);
        apply.HorizontalAlignment = HorizontalAlignment.Left;
        _footer.Children.Add(apply);
        DockPanel.SetDock(_footer, Dock.Bottom);
        frame.Children.Add(_footer);
        frame.Children.Add(_page);
        _sheet.Bind(Border.BackgroundProperty, _sheet.GetResourceObservable("Panel"));
        _sheet.Bind(Border.BorderBrushProperty, _sheet.GetResourceObservable("Line"));
        var header = new Grid { Background = Brushes.Transparent, Children = { _title, _back } };
        _panel.Children.Add(header);
        Grid.SetRow(_body, 1);
        _panel.Children.Add(_body);
        Children.Add(_sheet);
        _back.Click += (_, _) => _goBack?.Invoke();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_sheet.IsVisible) { e.Handled = true; CloseAppearance(); return; }
            if (_goBack == null) return;
            e.Handled = true;
            _goBack();
        };
        var page = _page;
        var mark = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        mark.Children.Add(new Image { Source = AppIcons.Dove, Width = 100, Height = 100 });
        mark.Children.Add(new Wordmark { Width = 180, Height = 56, VerticalAlignment = VerticalAlignment.Center });
        page.Children.Add(mark);
        SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Height < 635;
            mark.Height = compact ? 56 : 100;
            mark.Children[0].Width = mark.Children[0].Height = mark.Height;
        };

        var columns = _home;
        var sheet = _container;
        sheet.Child = columns;
        Grid.SetRow(sheet, 1);
        page.Children.Add(sheet);
        var divider = new Border();
        Grid.SetColumn(divider, 1);
        columns.Children.Add(divider);
        sheet.Bind(Border.BackgroundProperty, sheet.GetResourceObservable("Panel"));
        sheet.Bind(Border.BorderBrushProperty, sheet.GetResourceObservable("Line"));
        divider.Bind(Border.BackgroundProperty, divider.GetResourceObservable("Line"));
        StackPanel Section(int column, string title)
        {
            var panel = new StackPanel { Spacing = 4 };
            panel.Children.Add(new TextBlock { Text = L.T(title), FontSize = 17, FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(10, 0, 0, 10) });
            Grid.SetColumn(panel, column);
            columns.Children.Add(panel);
            return panel;
        }
        var actions = Section(0, "StartScreen_Heading");
        var history = Section(2, "StartScreen_Recent");

        async Task Choose(Choice choice, string? target = null)
        {
            if (Running) return;
            var previous = _body.Content as Control;
            var previousTitle = _title.Text ?? "";
            var back = _goBack;
            _choice = choice;
            Progress(L.T(choice switch
            {
                Choice.Import => "StartScreen_Importing",
                Choice.New => "StartScreen_Creating",
                Choice.Download or Choice.Url => "Team_Downloading",
                _ => "StartScreen_Opening"
            }));
            var progress = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 480, Spacing = 16 };
            progress.Children.Add(_status);
            progress.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4 });
            _progress = progress;
            FinishPrompt();
            try { await run(choice, target); }
            finally
            {
                _progress = null;
                progress.Children.Clear();
                Navigate(previousTitle, previous, back);
            }
        }
        void Browse(bool github)
        {
            var picker = new RepositoryPicker(github, settings, Choose);
            Navigate(github ? "GitHub" : "GitLab", picker, () => { picker.Cancel(); Home(); });
        }
        Button Row(StackPanel parent, string name, string icon, string label, Choice? choice, string? folder = null, string? hint = null)
        {
            var content = new Grid { ColumnDefinitions = new ColumnDefinitions("24,*,16"), ColumnSpacing = 12 };
            content.Children.Add(Ui.Render(icon, ""));
            var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
            if ((folder ?? hint) is { } detail)
                text.Children.Add(new TextBlock { Text = detail, FontSize = 12, Opacity = .78,
                    TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = folder == null ? TextWrapping.Wrap : TextWrapping.NoWrap });
            Grid.SetColumn(text, 1);
            content.Children.Add(text);
            var arrow = Ui.Render("Right");
            arrow.Opacity = .55;
            Grid.SetColumn(arrow, 2);
            content.Children.Add(arrow);
            var button = new Button { Name = name, Content = content, Padding = new Thickness(10, 5),
                MinHeight = 42, CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            button.Classes.Add("tool");
            Avalonia.Automation.AutomationProperties.SetName(button, label);
            if (choice is { } action)
            {
                button.Click += async (_, _) => await Choose(action, folder);
            }
            parent.Children.Add(button);
            return button;
        }
        Row(actions, "StartOpen", "Open", L.T("StartScreen_OpenFolder"), Choice.Open, hint: L.T("StartScreen_OpenHint"));
        Row(actions, "StartNew", "Plus", L.T("StartScreen_NewProject"), Choice.New, hint: L.T("StartScreen_NewHint"));
        Row(actions, "StartRepositoryUrl", "Link", L.T("StartScreen_Url"), Choice.Url, hint: L.T("StartScreen_UrlHint"));
        Row(actions, "StartImport", "FileImport", L.T("StartScreen_Import"), Choice.Import, hint: L.T("StartScreen_ImportHint"));
        Row(actions, "StartGitHub", "Github", L.T("StartScreen_GitHub"), null, hint: L.T("StartScreen_GitHubHint")).Click += (_, _) => Browse(true);
        Row(actions, "StartGitLab", "Gitlab", L.T("StartScreen_DownloadFromGitLab"), null, hint: L.T("StartScreen_GitLabHint")).Click += (_, _) => Browse(false);
        var alive = settings.RecentItems.Where(r => File.Exists(Path.Combine(r, "project.yml"))).Take(5).ToList();
        if (alive.Count == 0)
            history.Children.Add(new TextBlock { Text = L.T("StartScreen_Empty"), TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(10, 10), Opacity = .75 });
        foreach (var path in alive)
        {
            var row = Row(history, "StartRecent" + history.Children.Count, "History",
                Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), Choice.Recent, path);
            ToolTip.SetTip(row, path);
        }
        var guide = new Button { Name = "StartGuide", Content = Ui.TextIcon("Book", L.T("Studio_Guide")),
            HorizontalAlignment = HorizontalAlignment.Center };
        guide.Classes.Add("tool");
        guide.Click += async (_, _) => await Choose(Choice.Guide);
        ToolTip.SetTip(guide, L.T("Studio_GuideHint"));
        Grid.SetRow(guide, 2);
        page.Children.Add(guide);

    }
}
