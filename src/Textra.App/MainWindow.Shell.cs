using System.Diagnostics;
using System.Globalization;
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

/// <summary>An action of the app: it appears in menus and in the command search, and has a shortcut.</summary>
public sealed record Command(string Id, string Name, string Group, string Icon, string Gesture, Func<Task> Action);

/// <summary>Window frame, appearance, panel layout and status bar.</summary>
public partial class MainWindow
{
    internal string CurrentPanel { get; private set; } = "topics";

    // ---------------------------------------------------------------- window and title bar

    private void PrepareWindow()
    {
        WindowDecorationProperties.SetElementRole(C<Border>("TitleBar"), WindowDecorationsElementRole.TitleBar);
        foreach (var n in new[] { "ProjectButton", "SearchButton", "WorkItemChip", "UpdateButton", "AccountButton" })
            WindowDecorationProperties.SetElementRole(C<Button>(n), WindowDecorationsElementRole.User);
        var min = C<Button>("MinimizeButton");
        var max = C<Button>("MaximizeButton");
        var close = C<Button>("CloseButton");
        WindowDecorationProperties.SetElementRole(min, WindowDecorationsElementRole.MinimizeButton);
        WindowDecorationProperties.SetElementRole(max, WindowDecorationsElementRole.MaximizeButton);
        WindowDecorationProperties.SetElementRole(close, WindowDecorationsElementRole.CloseButton);
        min.Click += (_, _) => WindowState = WindowState.Minimized;
        max.Click += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        close.Click += (_, _) => Close();

        void OnClick(string button, string command) => C<Button>(button).Click += async (_, _) => await Actions.Execute(command);
        OnClick("SearchButton", "search.all");
        OnClick("UpdateButton", "work.pull");
        OnClick("StatusLastChange", "topic.history");
        OnClick("WorkItemChip", "view.work");
        OnClick("StatusWorkItem", "view.work");
        OnClick("StatusProblems", "view.problems");
        OnClick("StatusMode", "edit.toggleMode");
        OnClick("StatusPosition", "edit.toggleMode");
        OnClick("ShowPreview", "view.preview");
        OnClick("ActSettings", "settings.open");
        C<Button>("StatusLanguage").Click += async (_, _) => await Try(Repository.ManualData);
        C<Button>("ProjectButton").Click += (_, _) => MenuProject();
        C<Button>("AccountButton").Click += (_, _) => Account.MenuAccount();
        C<Button>("StatusSync").Click += (_, _) => Account.MenuSync();
        C<Button>("PreviewBack").Click += async (_, _) => { if (HelpPanel.Existing is { } view) await view.Back(); };
        C<Button>("PreviewForward").Click += async (_, _) => { if (HelpPanel.Existing is { } view) await view.Forward(); };
        ToolTip.SetTip(C<Button>("PreviewBack"), L.T("Shell_Back"));
        ToolTip.SetTip(C<Button>("PreviewForward"), L.T("Shell_Forward"));

        C<ToggleButton>("ActProblems").Click += (_, _) => { TogglePanel("problems"); C<ToggleButton>("ActProblems").IsChecked = _settings.ShowProblems; };
        foreach (var (button, panel) in ProjectSidebar.Panels)
            C<ToggleButton>(button).Click += (_, _) =>
            {
                if (CurrentPanel == panel && _settings.ShowSide) TogglePanel("sidebar");
                else ShowPanel(panel);
            };
        Hints();
        Classes.Set("normal", _settings.Density == "normal");
        ApplyLayout();
        ShowPanel("topics");
        RenderMode("visual", "");
    }

    /// <summary>The buttons' help text, with their shortcut.</summary>
    internal void Hints()
    {
        void P(string control, string text)
        {
            var c = C<Control>(control);
            ToolTip.SetTip(c, text);
            Avalonia.Automation.AutomationProperties.SetName(c, text);
        }
        P("SearchButton", Actions.Help("search.all"));
        P("UpdateButton", Actions.Help("work.pull"));
        P("AccountButton", L.T("Shell_GitLabAccount"));
        P("ActTopics", Actions.Help("view.topics"));
        P("ActWork", Actions.Help("view.work"));
        P("ActImages", Actions.Help("view.images"));
        P("ActShared", Actions.Help("view.shared"));
        P("ActSearch", Actions.Help("view.search"));
        P("ActReview", Actions.Help("view.mergeRequests"));
        P("ActHistory", Actions.Help("view.history"));
        P("ActProblems", Actions.Help("view.problems"));
        P("ActSettings", Actions.Help("settings.open"));
        P("ShowPreview", Actions.Help("view.preview"));
        P("StatusProblems", Actions.Help("view.problems"));
        P("StatusMode", Actions.Help("edit.toggleMode"));
        C<TextBlock>("SearchShortcut").Text = Actions.GestureOf("search.all");
    }

    private bool Dark => Themes.Resolve(_settings.Theme).Dark;

    /// <summary>The help is delivered light; the preview follows the app unless something else is chosen.</summary>
    private bool DarkPreview => _settings.DarkPreview switch { "light" => false, "dark" => true, _ => Dark };

    internal void ApplyDensity()
    {
        Classes.Set("normal", _settings.Density == "normal");
        _ = Try(() => ConfigureEditor());
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && this.FindControl<TextBlock>("MaximizeGlyph") is { } glyph)
            glyph.Text = WindowState == WindowState.Maximized ? "" : "";
    }

    internal async Task Appearance(string id)
    {
        _settings.Theme = id;
        _settings.Save();
        Themes.Apply(Application.Current!, id);
        await ApplyColors();
    }

    private async Task ApplyColors()
    {
        if (!EditorReady.Task.IsCompleted) return;
        TabGroups.RenderGroups();
        HelpPanel.Invalidate();
        await RefreshPreview();
    }

    private IEnumerable<IEditorHost> EditorViews() => TabGroups.Groups.Select(g => g.Editor);

    internal async Task ConfigureEditor(bool initial = false, IEditorHost? only = null)
    {
        var shortcuts = Actions.Commands.Where(o => Actions.GestureOf(o).Length > 0 && o.Id != "edit.toggleMode")
            .GroupBy(Actions.GestureOf).ToDictionary(g => g.Key, g => g.First().Id);
        var c = new EditorOptions(Panes.LeaderConfig(), _settings.Vim, _settings.InlineBlame, shortcuts,
            _settings.Delay, _settings.Font, _settings.Width, _settings.Density, initial && _settings.SourceMode ? "source" : null,
            FullWidth: _settings.FullWidth, VimCursorBlink: _settings.VimCursorBlink);
        if (only == null && !initial)
        {
            Panes.CancelPanelLeader();
            if (HelpPanel.Page != null) await Panes.ConfigurePreviewKeys(HelpBrowser);
            if (PdfPanel.Loaded) await Panes.ConfigurePreviewKeys(PdfView);
        }
        foreach (var v in only != null ? [only] : EditorViews())
            await v.Configure(c);
    }

    private void RenderMode(string mode, string vim)
    {
        C<Button>("StatusMode").Content = mode == "source" ? "Markdown" : L.T("Shell_ModeVisual");
        // Vim's mode (as the editors report it) as a coloured pill, with Vim's own names
        var badge = C<Border>("StatusVim");
        badge.IsVisible = vim.Length > 0;
        badge.Classes.Set("insert", vim is "insert" or "replace");
        badge.Classes.Set("visual", vim.StartsWith("visual", StringComparison.Ordinal));
        C<TextBlock>("StatusVimText").Text = vim switch
        {
            "visual line" => "V-LINE",
            "visual block" => "V-BLOCK",
            _ => vim.ToUpperInvariant(),
        };
    }

    internal void Location(int line)
    {
        Session.CursorLine = line;
        C<Button>("StatusPosition").Content = L.F("Shell_Line", line + 1);
    }

    internal async Task CopyText(string text)
    {
        if (Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
        Report(L.T("Shell_Copied"));
    }

    // ---------------------------------------------------------------- panels

    internal void ShowPanel(string panel)
    {
        if (CurrentPanel == "images" && panel != "images") Navigation.ClearImages();
        CurrentPanel = panel;
        if (!_settings.ShowSide) TogglePanel("sidebar");
        foreach (var (button, name) in ProjectSidebar.Panels)
        {
            C<Control>(PanelControl(name)).IsVisible = panel == name;
            C<ToggleButton>(button).IsChecked = panel == name;
        }
        C<TextBlock>("SideTitle").Text = panel switch
        {
            "work" => L.T("Shell_SideWork"), "images" => L.T("Shell_SideImages"), "search" => L.T("Shell_SideSearch"),
            "review" => L.T("Shell_SideMergeRequests"), "history" => L.T("Shell_SideCommits"), "shared" => L.T("Shell_SideShared"), _ => L.T("Shell_SideIndex"),
        };
        Navigation.ShowSidebarCommands(panel);
        // the panels draw at once from what was read in the background; if it is old, it is read again behind them
        if (panel == "work")
        {
            Repository.RenderWork();
            if (Session.ActiveProject != null) _ = Repository.RefreshGit();
        }
        if (panel == "images") Navigation.FillImages();
        if (panel == "shared") Navigation.FillShared();
        if (panel == "review")
        {
            Navigation.RenderReview();
            if (Session.ActiveProject != null) _ = Repository.RefreshServer();
        }
        if (panel == "history") _ = Try(Repository.FillHistory);
        if (panel != "search") Panes.FocusPane("sidebar");
        if (panel == "search") Avalonia.Threading.Dispatcher.UIThread.Post(() => C<TextBox>("SearchText").Focus());
    }

    /// <summary>The side bar's control for a panel id.</summary>
    private static string PanelControl(string panel) => panel switch
    {
        "topics" => "TopicsPanel", "search" => "SearchPanel", "work" => "WorkPanel", "review" => "ReviewPanel", "history" => "HistoryPanel", "shared" => "SharedPanel",
        _ => "ImagesPanel",
    };

    internal void TogglePanel(string panel)
    {
        SaveLayout();
        if (panel == "sidebar") _settings.ShowSide = !_settings.ShowSide;
        else if (panel == "preview")
        {
            _settings.ShowPreview = !C<DockPanel>("PreviewArea").IsVisible;
            _forcePreview = _settings.ShowPreview;
            _settings.PdfPreviewSelected = C<RadioButton>("PdfTab").IsChecked == true;
        }
        else _settings.ShowProblems = !_settings.ShowProblems;
        ApplyLayout();
        _settings.Save();
        Panes.FocusPane(panel);
        if (panel == "preview" && _settings.ShowPreview)
        {
            HelpPanel.Invalidate();
            _ = Try(RefreshPreview);
            if ((!PdfPanel.Loaded || PdfPanel.Stale) && !PdfPanel.Running) _ = Try(UpdatePdf);
        }
    }

    private bool _applyingLayout;
    private bool _compact;
    private bool _forcePreview;

    internal void AdaptWorkspace()
    {
        if (_applyingLayout || Bounds.Width <= 0) return;
        var narrow = Bounds.Width < 790 + (_settings.ShowSide ? Math.Clamp(_settings.SideWidth, 180, 600) : 0)
            + 420 * Math.Max(0, TabGroups.Docked.Count() - 1)
            + 165 * TabGroups.Docked.Count(g => g.Inspector.Mode != null);
        if (_compact == narrow) return;
        _compact = narrow;
        _forcePreview = false;
        ApplyLayout();
        if (PreviewVisible) ChangePreview();
    }

    private void ApplyLayout()
    {
        _applyingLayout = true;
        try { ApplyLayoutNow(); }
        finally { _applyingLayout = false; }
    }

    private void ApplyLayoutNow()
    {
        var columns = C<Grid>("Body").ColumnDefinitions;
        var rows = C<Grid>("Center").RowDefinitions;
        var (sidebar, preview, problems) = (_settings.ShowSide, _settings.ShowPreview, _settings.ShowProblems);
        preview &= !_compact || _forcePreview;
        columns[1].Width = new GridLength(sidebar ? Math.Clamp(_settings.SideWidth, 180, 600) : 0);
        columns[1].MinWidth = sidebar ? 180 : 0;
        columns[3].Width = new GridLength(1, GridUnitType.Star);
        columns[3].MinWidth = 320;
        columns[5].Width = preview ? new GridLength(Math.Clamp(_settings.PreviewRatio, 0.2, 3), GridUnitType.Star) : new GridLength(0);
        columns[5].MinWidth = preview ? 240 : 0;
        // folded, the panel leaves only its header
        rows[3].Height = problems ? new GridLength(Math.Clamp(_settings.ProblemsHeight, 80, 500)) : GridLength.Auto;
        rows[3].MinHeight = problems ? Math.Max(80, C<DockPanel>("ProblemsToolbar").Bounds.Height + 36) : 0;
        C<Border>("Sidebar").IsVisible = sidebar;
        C<GridSplitter>("SideSplitter").IsVisible = sidebar;
        C<DockPanel>("PreviewArea").IsVisible = preview;
        if (!preview) HelpPanel.Dispose();
        if (PdfPanel.View is NativePdfView pdf) pdf.SetActive(PdfShows());
        C<GridSplitter>("PreviewSplitter").IsVisible = preview;
        C<ListBox>("Problems").IsVisible = problems;
        if (!problems) C<DockPanel>("OutputPanel").IsVisible = false;
        C<Border>("ProblemsGrip").IsVisible = problems;
        C<GridSplitter>("ProblemsSplitter").IsVisible = problems;
        foreach (var icon in new[] { "ProblemsChevron", "ProblemsArrow" })
            C<PathIcon>(icon).Data = Ui.Icon(problems ? "Down" : "Up");
        var collapse = L.T(problems ? "Shell_CollapsePanel" : "Shell_ExpandPanel");
        ToolTip.SetTip(C<Button>("CloseProblems"), collapse);
        Avalonia.Automation.AutomationProperties.SetName(C<Button>("CloseProblems"), collapse);
        ToolTip.SetTip(C<Button>("ProblemsHeader"), L.T(problems ? "Shell_CollapsePanel" : "Shell_ExpandPanel"));
        C<ToggleButton>("ActProblems").IsChecked = problems;
    }

    internal string ProblemsHeight => FormattableString.Invariant($"{Math.Round(C<Grid>("Center").RowDefinitions[3].ActualHeight)}|{Math.Round(_settings.ProblemsHeight)}");

    /// <summary>Remembers the sizes of the visible panels.</summary>
    internal void SaveLayout()
    {
        var body = C<Grid>("Body");
        var columns = body.ColumnDefinitions;
        if (_settings.ShowSide && columns[1].ActualWidth > 0) _settings.SideWidth = columns[1].ActualWidth;
        if (_settings.ShowPreview && columns[3].ActualWidth > 0 && columns[5].ActualWidth > 0) _settings.PreviewRatio = columns[5].ActualWidth / columns[3].ActualWidth;
        var rows = C<Grid>("Center").RowDefinitions;
        if (_settings.ShowProblems && rows[3].ActualHeight > 0) _settings.ProblemsHeight = rows[3].ActualHeight;
        TabGroups.FlushGroupSave();
        _settings.Save();
    }

    // ---------------------------------------------------------------- project, windows and account

    private void MenuProject()
    {
        var menu = new MenuFlyout();
        foreach (var name in Session.ActiveProject?.ManualNames() ?? [])
        {
            var title = Manual.ReadConfig(Session.ActiveProject!, name).HelpTitle;
            menu.Items.Add(Ui.Entry(title.Length > 0 ? title : name, name == Session.ActiveManual?.Name ? "Check" : "Manual", () => _ = Try(() => Session.OpenManual(name))));
        }
        menu.Items.Add(Ui.Entry(L.T("Shell_ManualDataMenu"), "Data", () => _ = Actions.Execute("manual.data"), active: Session.ActiveManual != null));
        menu.Items.Add(Ui.Entry(L.T("Studio_Import"), "Download", () => _ = Actions.Execute("project.import")));
        menu.Items.Add(Ui.Entry(L.T("Studio_Export"), "Publish", () => _ = Actions.Execute("manual.export"), active: Session.ActiveManual != null));
        menu.Items.Add(Ui.Entry(L.T("Studio_Again"), "Publish", () => _ = Actions.Execute("manual.again"), active: Session.ActiveManual != null));
        menu.Items.Add(Ui.Entry(L.T("Rules_Title"), "Fix", () => _ = Actions.Execute("project.validation"), active: Session.ActiveManual != null));
        menu.Items.Add(Ui.Entry(L.T("Recovery_Title"), "History", () => _ = Actions.Execute("project.history"), active: Session.ActiveProject != null));
        menu.Items.Add(Ui.Entry(L.T("Prepare_Title"), "Data", () => _ = Actions.Execute("manual.prepare"), active: Session.ActiveManual != null));
        menu.Items.Add(Ui.Entry(L.T("Export_Help"), "Publish", () => _ = Actions.Execute("manual.exportHelp"), active: Session.ActiveManual != null));
        menu.Items.Add(Ui.Entry(L.T("Export_Pdf"), "Publish", () => _ = Actions.Execute("manual.exportPdf"), active: Session.ActiveManual != null));
        menu.Items.Add(new Separator());
        foreach (var root in _settings.RecentItems.Where(r => r != Session.ActiveProject?.Root && File.Exists(Path.Combine(r, "project.yml"))).Take(5))
        {
            var recent = new MenuItem { Header = root, Icon = Ui.Render("Section") };
            recent.Items.Add(Ui.Entry(L.T("Shell_OpenHere"), "Open", () => _ = Try(async () => { await Session.Flush(); await Session.OpenProject(root); })));
            recent.Items.Add(Ui.Entry(L.T("Shell_OpenInNewWindow"), "Window", () => NewWindow(root)));
            menu.Items.Add(recent);
        }
        menu.Items.Add(Ui.Entry(L.T("Studio_Guide"), "Book", () => _ = Actions.Execute("project.guide")));
        menu.Items.Add(Ui.Entry(L.T("Shell_NewProjectMenu"), "New", () => _ = Actions.Execute("project.new")));
        menu.Items.Add(Ui.Entry(L.T("Shell_OpenProjectFolderMenu"), "Open", () => _ = Actions.Execute("project.open"), Actions.GestureOf("project.open")));
        menu.Items.Add(Ui.Entry(L.T("Shell_DownloadManualMenu"), "Download", () => _ = Actions.Execute("project.download")));
        if (Session.ActiveProject != null && Account.ProjectWeb == null)
            menu.Items.Add(Ui.Entry(L.T("Shell_PublishToGitLabMenu"), "Gitlab", () => _ = Actions.Execute("project.publishToGitLab")));
        menu.Items.Add(Ui.Entry(L.T("Command_NewWindow"), "Window", () => _ = Actions.Execute("project.newWindow"), Actions.GestureOf("project.newWindow")));
        menu.ShowAt(C<Button>("ProjectButton"));
    }

    internal void NewWindow(string? root)
    {
        var folder = root ?? Session.ActiveProject?.Root;
        var window = new MainWindow(_settings, folder == null ? [] : [folder]);
        window.Show();
    }
}
