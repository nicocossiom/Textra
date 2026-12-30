using Avalonia;
using static Textra.App.PaneNavigation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Threading;

namespace Textra.App;

internal sealed partial class PaneController(MainWindow shell)
{
    private Control SidebarList() => shell.C<Control>(shell.CurrentPanel switch
    {
        "work" => "Work", "shared" => "SharedList", "review" => "ReviewList", "history" => "History",
        "images" => "Images", "search" => "SearchResults", _ => "Tree"
    });

    private void FocusDocument()
    {
        _navigation.CancelPending();
        shell.Navigation.RestoreOpenTopic();
        if (shell.TabGroups.FloatingWindow is { } window) window.Activate();
        shell.ActiveEditor.Control.Focus();
        _ = shell.Try(async () => await shell.ActiveEditor.Focus());
    }

    private readonly PaneNavigation _navigation = new();

    internal void FocusPane(string pane)
    {
        if (!shell.CurrentSettings.Vim || !shell.IsVisible) return;
        CancelPanelLeader();
        _navigation.AfterLayout(() =>
        {
            if (!shell.CurrentSettings.Vim || !shell.IsVisible) return;
            if (pane == "editor" || !(pane switch
                {
                    "sidebar" => shell.CurrentSettings.ShowSide, "preview" => shell.PreviewVisible,
                    _ => shell.CurrentSettings.ShowProblems
                }))
            {
                FocusDocument();
                return;
            }
            if (shell.TabGroups.FloatingWindow != null) shell.Activate();
            // The HTML preview owns a child HWND and can retain keyboard input
            // going there even after Avalonia reports a focused list item.
            ReturnKeyboard(shell);
            if (pane == "preview")
            {
                shell.C<RadioButton>(shell.PdfShows() ? "PdfTab" : "WebTab").Focus(NavigationMethod.Tab);
                return;
            }
            var panel = pane == "sidebar" ? SidebarList() : shell.C<Control>("Problems");
            if (panel is ListBox { Name: "Problems" } problems && ProblemList.FocusProblem(problems, 0)) return;
            var rows = PanelRows(panel);
            var target = rows.FirstOrDefault(c => c is TreeViewItem { IsSelected: true } or ListBoxItem { IsSelected: true })
                ?? rows.FirstOrDefault();
            if (target == null)
            {
                panel.Focusable = true;
                target = panel;
            }
            target.Focus(NavigationMethod.Tab);
            target.BringIntoView();
        });
    }

    // Use actual pane positions so split editors participate in directional movement.
    internal async Task MovePane(string direction, string origin)
    {
        var panes = new List<(string Name, Control View, Group? Editor)>();
        if (shell.CurrentSettings.ShowSide) panes.Add(("sidebar", shell.C<Control>("Sidebar"), null));
        foreach (var group in shell.TabGroups.Docked) panes.Add(("editor", group.Editor.Control, group));
        if (shell.CurrentSettings.ShowProblems) panes.Add(("problems", shell.C<Control>("ProblemsArea"), null));
        if (shell.PreviewVisible) panes.Add(("preview", shell.C<Control>("PreviewArea"), null));
        var target = PaneNavigation.Target(panes, shell, shell.TabGroups.Current, direction, origin);
        if (target.Editor != null) await shell.TabGroups.Activate(target.Editor);
        FocusPane(target.Name);
    }

    private string? _panelPrefix;
    private string? _prefixPane;
    private readonly DispatcherTimer _hintDelay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool _showHints;

    internal void CancelPanelLeader()
    {
        _panelPrefix = _prefixPane = null;
        _hintDelay.Stop();
        if (_showHints) HideHints();
        _showHints = false;
    }

    private void ShowPanelHints()
    {
        _hintDelay.Stop();
        if (_panelPrefix == null || _prefixPane == null || !shell.CurrentSettings.LeaderHints) return;
        _showHints = true;
        ShowHints(_prefixPane, _panelPrefix);
    }

    private bool PanelLeader(string pane, string key)
    {
        if (_prefixPane != null && _prefixPane != pane) CancelPanelLeader();
        if (_panelPrefix == null)
        {
            if (key != shell.CurrentSettings.LeaderKey) return false;
            _prefixPane = pane;
            _panelPrefix = "";
            if (shell.CurrentSettings.LeaderHints) _hintDelay.Start();
            return true;
        }
        if (key == "Backspace" && _panelPrefix.Length > 0) _panelPrefix = _panelPrefix[..^1];
        else
        {
            if (key.Length != 1) { CancelPanelLeader(); return true; }
            _panelPrefix += key;
            var (match, pending) = shell.Actions.Router.Resolve(_panelPrefix, pane, shell.CurrentPanel, shell.CurrentSettings);
            if (!pending)
            {
                CancelPanelLeader();
                if (match != null) _ = shell.Try(async () =>
                {
                    if (match.Id.StartsWith("pane.")) await MovePane(match.Id[5..], pane);
                    else
                    {
                        if (match.Id.StartsWith("topic.") && shell.C<TreeView>("Tree").SelectedItem is TopicNode row)
                            await shell.Session.OpenTopic(row.RelativePath);
                        await shell.Actions.Execute(match.Id);
                    }
                });
                return true;
            }
        }
        if (_showHints) ShowPanelHints();
        return true;
    }

    internal void PreparePanelLeader()
    {
        _hintDelay.Tick += (_, _) => ShowPanelHints();
        shell.Deactivated += (_, _) => CancelPanelLeader();
        shell.AddHandler(InputElement.PointerPressedEvent, (_, _) => CancelPanelLeader(), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        shell.AddHandler(InputElement.GotFocusEvent, (_, _) => CancelPanelLeader(), Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    internal bool NavigateVimPanel(KeyEventArgs e)
    {
        if (!shell.CurrentSettings.Vim || e.Source is not Control source || e.Key is Key.LeftShift or Key.RightShift) return false;
        var ancestors = source.GetVisualAncestors().Prepend(source).OfType<Control>();
        var pane = ancestors.FirstOrDefault(c => c.Name is "Sidebar" or "ProblemsArea" or "PreviewArea")?.Name switch
        {
            "Sidebar" => "sidebar", "ProblemsArea" => "problems", "PreviewArea" => "preview", _ => null
        };
        if (pane == null || (e.KeyModifiers & ~KeyModifiers.Shift) != 0) { CancelPanelLeader(); return false; }
        if (ancestors.Any(c => c is TextBox or ComboBox))
        {
            if (e.Key != Key.Escape || ancestors.Any(c => c is ComboBox { IsDropDownOpen: true })) return false;
            FocusPane(pane);
            return true;
        }
        string key = e.Key switch
        {
            Key.Space => " ", Key.Back => "Backspace",
            >= Key.A and <= Key.Z => e.KeyModifiers == KeyModifiers.Shift ? e.Key.ToString() : e.Key.ToString().ToLowerInvariant(),
            _ => e.KeySymbol ?? e.Key.ToString()
        };
        if (PanelLeader(pane, key)) return true;
        if (e.KeyModifiers == KeyModifiers.Shift && e.Key is Key.J or Key.K)
        {
            var expand = e.Key == Key.J;
            switch (ancestors.FirstOrDefault(c => c is GitWorkspace.GitSection or TreeViewItem or Expander))
            {
                case GitWorkspace.GitSection section: section.SetExpanded(expand); return true;
                case TreeViewItem branch when branch.ItemCount > 0: branch.IsExpanded = expand; return true;
                case Expander expander: expander.IsExpanded = expand; return true;
            }
        }
        if (e.KeyModifiers != KeyModifiers.None) return false;
        if (e.Key == Key.Escape) { FocusDocument(); return true; }
        if (pane == "problems" && e.Key is Key.J or Key.K)
        {
            ProblemList.FocusProblem(shell.C<ListBox>("Problems"), e.Key == Key.J ? 1 : -1);
            return true;
        }
        if (pane == "preview" && e.Key is Key.J or Key.K)
        {
            IPreviewView? preview = shell.PdfShows() ? shell.PdfView : shell.HelpPanel.Existing;
            if (preview != null) _ = shell.Try(async () => await preview.Scroll(e.Key == Key.J ? 64 : -64));
            return true;
        }
        if (e.Key is not (Key.J or Key.K or Key.H or Key.L or Key.Enter)) return false;
        var panel = ancestors.FirstOrDefault(c => c.Name is "Tree" or "Problems" or "Images" or "SearchResults"
            or "History" or "Work" or "SharedList" or "ReviewList");
        if (panel == null) return false;
        if (e.Key == Key.Enter && panel is TreeView { SelectedItem: TopicNode row })
        {
            _ = shell.Try(async () =>
            {
                await shell.Session.OpenTopic(row.RelativePath);
                FocusDocument();
            });
            return true;
        }
        if (e.Key == Key.Enter && panel.Name == "SearchResults")
        {
            FocusDocument();
            return true;
        }
        if (e.Key == Key.Enter) return false;
        if (panel is StackPanel) return PaneNavigation.MoveInPanel(panel, e.Key);
        if (panel is not TreeView && e.Key is Key.H or Key.L) return false;
        var arrow = e.Key switch { Key.J => Key.Down, Key.K => Key.Up, Key.H => Key.Left, _ => Key.Right };
        shell.Navigation.MovingIndex = panel is TreeView;
        try { source.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = arrow, Source = source }); }
        finally { shell.Navigation.MovingIndex = false; }
        return true;
    }

    // A click in a WebView bypasses Avalonia's key events. Bring the leader back to the
    // preview tab so subsequent keys use exactly the same routing as its toolbar.
    internal async Task ConfigurePreviewKeys(IPreviewView? view)
    {
        if (view == null) return;
        await view.ConfigureKeys(shell.CurrentSettings.Vim ? shell.CurrentSettings.LeaderKey : null);
    }

    internal void PreviewFocus(bool escape)
    {
        if (!shell.CurrentSettings.Vim || !shell.PreviewVisible) return;
        if (escape) { FocusDocument(); return; }
        shell.C<RadioButton>(shell.PdfShows() ? "PdfTab" : "WebTab").Focus(NavigationMethod.Tab);
        PanelLeader("preview", shell.CurrentSettings.LeaderKey);
    }

    internal void SelectPreview(string tab)
    {
        shell.C<RadioButton>(tab).IsChecked = true;
        if (!shell.PreviewVisible) shell.TogglePanel("preview");
        FocusPane("preview");
    }

    private string Sequence(Command o) => CommandRouter.Sequence(o, shell.CurrentSettings);

    internal LeaderOptions LeaderConfig() => new(shell.CurrentSettings.LeaderKey, shell.CurrentSettings.LeaderHints,
        shell.Actions.Router.Bindings("editor", shell.CurrentPanel, shell.CurrentSettings)
            .Select(o => new LeaderBinding(Sequence(o), o.Id)).ToArray());

    internal Control LeaderSettings(Action goBack)
    {
        var body = new StackPanel { Spacing = 10 };
        var back = new Button
        {
            Name = "BackToShortcuts", Classes = { "tool" }, HorizontalAlignment = HorizontalAlignment.Left,
            Content = Ui.TextIcon("Back", L.T("Command_KeyboardShortcuts"))
        };
        back.Click += (_, _) => goBack();
        body.Children.Add(back);

        var enabled = SettingsDialog.Toggle("ShortcutVimEnabled", shell.CurrentSettings.Vim, value =>
        {
            shell.CurrentSettings.Vim = value;
            shell.CurrentSettings.Save();
            _ = shell.Try(() => shell.ConfigureEditor());
        });
        DockPanel.SetDock(enabled, Dock.Right);
        body.Children.Add(new DockPanel { Children =
        {
            enabled, new TextBlock { Text = L.T("Settings_Vim"), Classes = { "title" }, VerticalAlignment = VerticalAlignment.Center }
        } });
        body.Children.Add(ProjectSidebar.Note(L.T("Vim_PaneHelp")));
        var leader = new TextBox
        {
            Name = "VimLeaderKey", Width = 60, MaxLength = 1, Text = shell.CurrentSettings.LeaderKey.Replace(' ', '␣'),
            TextAlignment = Avalonia.Media.TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        var label = new TextBlock { Text = L.T("Vim_Leader"), VerticalAlignment = VerticalAlignment.Center };
        var hints = new CheckBox
        {
            Content = L.T("Vim_Hints"), IsChecked = shell.CurrentSettings.LeaderHints,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0)
        };
        var apply = new Button { Content = L.T("Vim_Apply"), Classes = { "primary" } };
        var reset = new Button { Content = L.T("Vim_Reset") };
        var warning = ProjectSidebar.Note("");
        warning.IsVisible = false;
        warning.Classes.Add("error");
        var fields = new Dictionary<Command, TextBox>();
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { label, leader, hints } });
        body.Children.Add(ProjectSidebar.Note(L.T("Vim_Help")));
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { apply, reset } });
        body.Children.Add(warning);
        var list = new StackPanel { Spacing = 4 };
        foreach (var o in shell.Actions.Commands.OrderBy(o => Sequence(o).Length == 0).ThenBy(Sequence))
        {
            var input = new TextBox { Width = 80, Text = Sequence(o).Replace(' ', '␣') };
            fields.Add(o, input);
            list.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10,
                Children = { input, new TextBlock { Text = o.Group + " · " + o.Name, VerticalAlignment = VerticalAlignment.Center } } });
        }
        var layout = new DockPanel { Margin = new Avalonia.Thickness(16) };
        DockPanel.SetDock(body, Dock.Top);
        layout.Children.Add(body);
        layout.Children.Add(new ScrollViewer { Content = list, Margin = new Thickness(0, 14, 0, 0) });
        reset.Click += (_, _) =>
        {
            leader.Text = "␣";
            hints.IsChecked = true;
            foreach (var (o, input) in fields) input.Text = CommandRouter.LeaderDefaults.GetValueOrDefault(o.Id, "").Replace(' ', '␣');
        };
        apply.Click += async (_, _) =>
        {
            var bindings = new Dictionary<string, string>();
            var used = new List<string>();
            foreach (var (o, input) in fields)
            {
                var s = (input.Text ?? "").Replace('␣', ' ');
                if (s.Length > 0)
                {
                    if (used.Any(k => k.StartsWith(s, StringComparison.Ordinal) || s.StartsWith(k, StringComparison.Ordinal)))
                    {
                        warning.IsVisible = true;
                        warning.Text = L.T("Vim_Conflict") + " " + o.Name;
                        input.Focus();
                        return;
                    }
                    used.Add(s);
                }
                if (s != CommandRouter.LeaderDefaults.GetValueOrDefault(o.Id, "")) bindings[o.Id] = s;
            }
            warning.IsVisible = false;
            shell.CurrentSettings.LeaderKey = string.IsNullOrEmpty(leader.Text) ? " " : leader.Text.Replace('␣', ' ');
            shell.CurrentSettings.LeaderHints = hints.IsChecked == true;
            shell.CurrentSettings.LeaderOverrides = bindings;
            shell.CurrentSettings.Save();
            await shell.Try(() => shell.ConfigureEditor());
        };
        return layout;
    }
}
