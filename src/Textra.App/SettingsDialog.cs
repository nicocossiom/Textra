using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.App.Theme;
using Textra.Engine;

namespace Textra.App;

/// <summary>The settings window: appearance, editor, keyboard shortcuts and account. Changes apply at once.</summary>
internal sealed class SettingsDialog(MainWindow shell)
{
    private Window? _settingsWindow;

    internal async Task OpenSettings(string section)
    {
        if (_settingsWindow != null) return;
        var sections = new ListBox { Name = "SettingsSections", Margin = new Thickness(8, 0, 8, 8) };
        var search = new TextBox { Name = "SearchSettings", PlaceholderText = L.T("Settings_Search"), Margin = new Thickness(8, 10, 8, 6) };
        search.Classes.Add("filter");
        var content = new ContentControl();
        // words the search finds each section by
        var pages = new (string Id, string Name, string Icon, string Keys, Func<Control> Create)[]
        {
            ("account", L.T("Settings_Git"), "Gitlab", L.T("Settings_GitKeywords") + " " + L.T("Settings_ProfileKeywords"), AccountPage),
            ("appearance", L.T("Settings_Appearance"), "Palette", L.T("Settings_AppIcon") + " " + L.T("Settings_AppearanceKeywords") + " " + L.T("Settings_PreviewKeywords"), AppearancePage),
            ("editor", L.T("Settings_Editor"), "Editor", L.T("Settings_EditorKeywords"), EditorPage),
            ("shortcuts", L.T("Command_KeyboardShortcuts"), "Keyboard", L.T("Settings_ShortcutsKeywords"), ShortcutsPage),
            ("ai", L.T("Settings_Ai"), "Assistant", L.T("Settings_AiKeywords"), AiPage),
            ("updates", L.T("Settings_Updates"), "Download", L.T("Settings_UpdatesKeywords"), UpdatePage),
        };
        void Fill()
        {
            var q = CommandPaletteController.WithoutAccents(search.Text ?? "");
            var current = (sections.SelectedItem as ListBoxItem)?.Tag as string ?? section;
            sections.Items.Clear();
            foreach (var p in pages.Where(p => q.Length == 0 || CommandPaletteController.WithoutAccents(p.Name + " " + p.Keys).Contains(q)))
                sections.Items.Add(new ListBoxItem { Content = Ui.TextIcon(p.Icon, p.Name), Tag = p.Id });
            var i = sections.Items.Cast<ListBoxItem>().ToList().FindIndex(x => (string)x.Tag! == current);
            sections.SelectedIndex = sections.Items.Count == 0 ? -1 : Math.Max(0, i);
        }
        sections.SelectionChanged += (_, _) =>
        {
            if (sections.SelectedItem is ListBoxItem { Tag: string id }) content.Content = pages.First(p => p.Id == id).Create();
        };
        search.TextChanged += (_, _) => Fill();
        var left = new DockPanel { Width = 210 };
        DockPanel.SetDock(search, Dock.Top);
        left.Children.Add(search);
        left.Children.Add(sections);
        var border = new Border { Child = left, BorderThickness = new Thickness(0, 0, 1, 0) };
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("Line"));
        var root = new DockPanel();
        DockPanel.SetDock(border, Dock.Left);
        root.Children.Add(border);
        root.Children.Add(content);
        var v = Dialogs.Window(L.T("Command_Settings"), root, 860, 600);
        // Escape from section navigation always dismisses Settings, even during list type-ahead.
        sections.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            v.Close();
        }, RoutingStrategies.Tunnel);
        // Build only the requested page before showing the window. Let
        // layout and the first themed frame finish before revealing the native window.
        v.Opacity = 0;
        v.Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(
            () => v.Opacity = 1, Avalonia.Threading.DispatcherPriority.Background);
        _settingsWindow = v;
        try { Fill(); await v.ShowDialog(shell); }
        finally { _settingsWindow = null; }
        shell.CurrentSettings.Save();
        shell.Hints();
        shell.Navigation.ShowSidebarCommands(shell.CurrentPanel);
        shell.TabGroups.RenderTabs();
        await shell.ConfigureEditor();
        shell.Diagnostics.ShowProblems();
        if (shell.Session.TopicPath != null) await shell.ActiveEditor.Numbering(shell.Session.EditorData(shell.Session.TopicPath, null));
    }

    private Control AiPage()
    {
        var rows = new StackPanel { Spacing = 16 };
        foreach (var assistant in Assistant.All) rows.Children.Add(AssistantRow(assistant));

        // without the command line on the PATH the plugin's server does not start (a build, not the installed app)
        var cli = Assistant.FindProgram("textra") != null ? null : ProjectSidebar.Note(L.T("Ai_NoCommandLine"));
        if (cli != null) cli.Classes.Add("error");

        // other assistants that speak MCP: the server by hand
        var command = $"{CliProgram()} mcp --project \"{shell.Session.ActiveProject?.Root ?? L.T("Settings_McpProjectPlaceholder")}\"";
        var box = new Border
        {
            Classes = { "command" },
            Child = new SelectableTextBlock { Name = "McpCommand", Text = command, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas") },
        };
        var copyButton = new Button { Content = Ui.TextIcon("Copy", L.T("Settings_CopyCommand")) };
        copyButton.Click += async (_, _) => await shell.CopyText(command);
        var advanced = new StackPanel { Spacing = 10, Children = { Group(L.T("Settings_McpServer"), box, L.T("Settings_McpServerHelp")), copyButton } };

        var children = new List<Control> { ProjectSidebar.Note(L.T("Ai_PluginHelp")), rows };
        if (cli != null) children.Add(cli);
        children.Add(Ui.Disclosure("AiAdvanced", L.T("Settings_Advanced"), advanced));
        return Page([.. children]);
    }

    /// <summary>
    /// An assistant and the plugin in it: its state with an icon (installed, a newer version with this app, not installed,
    /// no assistant) and only the actions that fit it.
    /// </summary>
    private Control AssistantRow(Assistant assistant)
    {
        var holder = new ContentControl { Name = "Assistant_" + assistant.Id };
        void Draw(string? working = null, string? failure = null)
        {
            var program = assistant.Find();
            var has = program != null && assistant.HasPlugin();
            var installed = has ? assistant.InstalledVersion() : null;
            var shipped = Assistant.ShippedVersion();
            var outdated = installed != null && shipped != null && installed != shipped;

            // the state: an icon, what it means and, when known, the version
            var (icon, tone, text) = working != null ? ("Sync", "muted", working)
                : program == null ? ("Info", "muted", L.F("Ai_NotInstalled", assistant.Name))
                : outdated ? ("Update", "busy", L.F("Ai_PluginOutdated", installed, shipped))
                : has ? ("Check", "pass", installed != null ? L.F("Ai_PluginInstalledVersion", installed) : L.T("Ai_PluginInstalled"))
                : ("Dot", "muted", L.T("Ai_PluginMissing"));
            var stateIcon = Ui.Render(icon, "small " + tone + (working != null ? " spin" : ""));
            stateIcon.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            var stateText = new TextBlock { Name = "AssistantState_" + assistant.Id, Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            var stateRow = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6, Children = { stateIcon, stateText } };
            var chip = new Border { Child = stateRow, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Padding = new Thickness(10, 4) };
            chip.Classes.Add("chip");
            if (tone != "muted") chip.Classes.Add(tone);

            var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            Button Action(string name, string iconName, string label, Func<Task> act, string busy, bool primary = false)
            {
                var b = new Button { Name = name + "_" + assistant.Id, IsEnabled = working == null, Content = Ui.TextIcon(iconName, label) };
                if (primary) b.Classes.Add("primary");
                b.Click += async (_, _) =>
                {
                    Draw(busy);
                    try { await Task.Run(act); Draw(); }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { Draw(null, e.Message); }
                };
                return b;
            }
            if (program == null)
            {
                var get = new Button { Content = Ui.TextIcon("External", L.F("Ai_GetAssistant", assistant.Name)) };
                get.Click += (_, _) => AccountController.OpenWeb(assistant.InstallPage);
                var again = new Button { Content = Ui.TextIcon("Sync", L.T("Git_CheckAgain")) };
                again.Click += (_, _) => Draw();
                buttons.Children.Add(get);
                buttons.Children.Add(again);
            }
            else if (!has)
                buttons.Children.Add(Action("InstallPlugin", "Download", L.T("Ai_InstallPlugin"), async () =>
                {
                    await assistant.Install();
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => shell.Report(L.F("Ai_Installed", assistant.Name)));
                }, L.T("Ai_Installing"), primary: true));
            else
            {
                if (outdated)
                    buttons.Children.Add(Action("InstallPlugin", "Update", L.F("Ai_UpdateTo", shipped), assistant.Install, L.T("Ai_Installing"), primary: true));
                var remove = Action("RemovePlugin", "Delete", L.T("Ai_RemovePlugin"), assistant.Uninstall, L.T("Ai_Removing"));
                remove.Classes.Add("uninstall");
                buttons.Children.Add(remove);
            }
            var panel = new StackPanel { Spacing = 10, Children = { chip } };
            if (buttons.Children.Count > 0) panel.Children.Add(buttons);
            if (failure != null) panel.Children.Add(new SelectableTextBlock { Text = failure, TextWrapping = TextWrapping.Wrap, Classes = { "error" } });
            if (has && working == null) panel.Children.Add(ProjectSidebar.Note(L.T("Ai_RestartAssistant")));
            holder.Content = Group(assistant.Name, panel);
        }
        Draw();
        return holder;
    }

    /// <summary>
    /// How to start the command line: the one installed next to the app, the one on the PATH or, in a copy of the
    /// repository, "dotnet run" on its project.
    /// </summary>
    private static string CliProgram()
    {
        var executable = OperatingSystem.IsWindows() ? "textra.exe" : "textra";
        var beside = Path.Combine(AppContext.BaseDirectory, executable);
        if (File.Exists(beside)) return $"\"{beside}\"";
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            if (File.Exists(Path.Combine(folder.Trim(), executable))) return "textra";
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var project = Path.Combine(d.FullName, "src", "Textra.Cli", "Textra.Cli.csproj");
            if (File.Exists(project)) return $"dotnet run --project \"{project}\" --";
        }
        return "textra";
    }

    private static ScrollViewer Page(params Control[] children)
    {
        var stack = new StackPanel { Margin = new Thickness(24), Spacing = 14 };
        stack.Children.AddRange(children);
        return new ScrollViewer { Content = stack };
    }

    internal static StackPanel Group(string label, Control control, string help = "")
    {
        var g = new StackPanel { Spacing = 4 };
        g.Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.SemiBold });
        g.Children.Add(control);
        if (help.Length > 0) g.Children.Add(ProjectSidebar.Note(help));
        return g;
    }

    private static ComboBox List<T>(string name, T current, Action<T> put, params (T Value, string Text)[] options)
    {
        var c = new ComboBox { Name = name, ItemsSource = options.Select(o => o.Text).ToList(), MinWidth = 240 };
        c.SelectedIndex = Math.Max(0, Array.FindIndex(options, o => Equals(o.Value, current)));
        c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) put(options[c.SelectedIndex].Value); };
        return c;
    }

    internal static ToggleSwitch Toggle(string name, bool current, Action<bool> put)
    {
        var t = new ToggleSwitch { Name = name, IsChecked = current, OnContent = L.T("Common_Yes"), OffContent = L.T("Common_No") };
        t.IsCheckedChanged += (_, _) => put(t.IsChecked == true);
        return t;
    }

    internal Control StartAppearance()
    {
        var icons = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        foreach (var (id, name) in new[] { ("dove", "Dove"), ("soft-sky", "Soft Sky"), ("soft-night", "Soft Night"), ("follow", L.T("Settings_IconFollow")) })
        {
            var image = new Image { Width = 48, Height = 48 };
            if (id == "follow")
            {
                void Update() => image.Source = AppIcons.Preview(image.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? "soft-night" : "soft-sky");
                image.ActualThemeVariantChanged += (_, _) => Update();
                Update();
            }
            else image.Source = AppIcons.Preview(id);
            var card = new RadioButton
            {
                Name = "StartIcon_" + id, GroupName = "start-icon", IsChecked = shell.CurrentSettings.AppIcon == id,
                Content = new StackPanel { Width = 101, Spacing = 5, Children = { image,
                    new TextBlock { Text = name, TextAlignment = TextAlignment.Center, FontSize = 12, TextWrapping = TextWrapping.Wrap } } }
            };
            card.Classes.Add("swatch");
            Avalonia.Automation.AutomationProperties.SetName(card, name);
            card.IsCheckedChanged += (_, _) =>
            {
                if (card.IsChecked != true) return;
                shell.CurrentSettings.AppIcon = id;
                shell.CurrentSettings.Save();
                AppIcons.Apply(Application.Current!, id);
            };
            icons.Children.Add(card);
        }
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("516,*"), ColumnSpacing = 20, Margin = new Thickness(4) };
        body.Children.Add(ThemeGroup());
        var right = new StackPanel { Spacing = 18, Children = { Group(L.T("Settings_AppIcon"), icons), AccentGroup(startScreen: true) } };
        Grid.SetColumn(right, 1);
        body.Children.Add(right);
        return body;
    }

    private Control AppearancePage() => Page(
        LanguageGroup(),
        ThemeGroup(),
        Group(L.T("Settings_AppIcon"), List("SettingAppIcon", shell.CurrentSettings.AppIcon, value =>
        {
            shell.CurrentSettings.AppIcon = value;
            shell.CurrentSettings.Save();
            AppIcons.Apply(Application.Current!, value);
        }, ("follow", L.T("Settings_IconFollow")), ("soft-sky", "Soft Sky"), ("soft-night", "Soft Night"), ("dove", "Dove"))),
        AccentGroup(),
        // the preview's look: its theme beside the app's, and whether it is shown
        Group(L.T("Settings_DarkPreview"), List("SettingDarkPreview", shell.CurrentSettings.DarkPreview, v => { shell.CurrentSettings.DarkPreview = v; shell.CurrentSettings.Save(); shell.HelpPanel.Invalidate(); _ = shell.Try(shell.RefreshPreview); },
            ("follow", L.T("Settings_DarkPreviewFollow")), ("light", L.T("Settings_DarkPreviewLight")), ("dark", L.T("Settings_DarkPreviewDark"))), L.T("Settings_DarkPreviewHelp")),
        Group(L.T("Settings_Density"), List("SettingDensity", shell.CurrentSettings.Density, v => { shell.CurrentSettings.Density = v; shell.CurrentSettings.Save(); shell.ApplyDensity(); },
            ("compact", L.T("Settings_DensityCompact")), ("normal", L.T("Settings_DensityNormal")))),
        Group(L.T("Settings_FontSize"), List("SettingFontSize", shell.CurrentSettings.Font, v => shell.CurrentSettings.Font = v,
            (12, L.T("Settings_FontSmall")), (14, L.T("Settings_FontNormal")), (16, L.T("Settings_FontLarge")), (18, L.T("Settings_FontExtraLarge")))));

    /// <summary>The theme cards, drawn again when the accent changes (each shows it).</summary>
    private WrapPanel? _themeCards;

    private StackPanel ThemeGroup()
    {
        _themeCards = new WrapPanel { Name = "SettingTheme", ItemSpacing = 12, LineSpacing = 12 };
        DrawThemeCards();
        return Group(L.T("Settings_Theme"), _themeCards);
    }

    private void DrawThemeCards()
    {
        if (_themeCards is not { } cards) return;
        cards.Children.Clear();
        var choices = Themes.All.Select(p => (p.Id, p.Name)).Prepend((Themes.System, L.T("Settings_ThemeSystem")));
        foreach (var (id, name) in choices)
        {
            var p = Themes.Resolve(id);
            IBrush B(string colour) => SolidColorBrush.Parse(colour);
            Border Bar(string colour, double height, double width = double.NaN) => new()
            {
                Height = height, Width = width, CornerRadius = new CornerRadius(2), Background = B(colour),
                HorizontalAlignment = double.IsNaN(width) ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Left,
            };
            var side = new Border { Background = B(p.Panel), Child = new StackPanel { Spacing = 6, Margin = new Thickness(8, 10), Children = { Bar(p.Accent, 5), Bar(p.Muted, 5), Bar(p.Muted, 5) } } };
            var accent = Bar(p.Accent, 10, 34);
            accent.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
            var main = new StackPanel
            {
                Margin = new Thickness(10), Spacing = 6,
                Children =
                {
                    Bar(p.Ink, 6, 60),
                    new Border { Height = 22, CornerRadius = new CornerRadius(3), Background = B(p.Panel),
                        Child = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = B(p.Pass), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Margin = new Thickness(6, 0) } },
                    accent,
                },
            };
            Grid.SetColumn(main, 1);
            var picture = new Border
            {
                Background = B(p.Canvas), CornerRadius = new CornerRadius(5), Height = 84, ClipToBounds = true,
                Child = new Grid { ColumnDefinitions = new ColumnDefinitions("32,*"), Children = { side, main } },
            };
            var card = new RadioButton
            {
                Name = "SettingTheme_" + id, GroupName = "theme", IsChecked = (shell.CurrentSettings.Theme ?? Themes.System) == id,
                Content = new StackPanel { Spacing = 6, Width = 150, Children = { picture, new TextBlock { Text = name, Margin = new Thickness(4, 0, 0, 2) } } },
            };
            card.Classes.Add("swatch");
            Avalonia.Automation.AutomationProperties.SetName(card, name);
            card.IsCheckedChanged += (_, _) => { if (card.IsChecked == true && shell.CurrentSettings.Theme != id) _ = shell.Try(() => shell.Appearance(id)); };
            cards.Children.Add(card);
        }
    }

    /// <summary>
    /// The accent: the theme's own, or (with "use the theme's" off) one of the colours offered or one's own, chosen
    /// with a colour picker (which also takes #RRGGBB).
    /// </summary>
    private StackPanel AccentGroup(bool startScreen = false)
    {
        var fromTheme = new CheckBox { Name = "SettingAccentTheme", Content = L.T("Settings_AccentFromTheme"), IsChecked = !IsOwnAccent(shell.CurrentSettings.Accent) };
        var swatches = new WrapPanel { Name = "SettingAccentColors", ItemSpacing = 2, LineSpacing = 2 };
        var choice = new StackPanel { Spacing = 4, Children = { swatches }, IsVisible = fromTheme.IsChecked != true };
        // the last colour chosen, to go back to it when "use the theme's" is turned off again
        var last = IsOwnAccent(shell.CurrentSettings.Accent) ? shell.CurrentSettings.Accent : Themes.Accents[0].Id;
        // a colour dragged in the picker: the app takes it at once, the editors and the preview when the dragging stops
        var settle = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        settle.Tick += (_, _) => { settle.Stop(); DrawThemeCards(); _ = shell.Try(() => shell.Appearance(shell.CurrentSettings.Theme)); };
        var saved = shell.CurrentSettings.CustomAccents;
        if (Themes.IsColour(shell.CurrentSettings.Accent)) saved.TryAdd(shell.CurrentSettings.Accent, shell.CurrentSettings.Accent);
        var selection = new CheckBox { Name = "SettingAccentSelection", Content = L.T("Settings_AccentSelection"), IsChecked = shell.CurrentSettings.AccentSelection };
        selection.IsCheckedChanged += (_, _) =>
        {
            shell.CurrentSettings.AccentSelection = Themes.AccentSelection = selection.IsChecked == true;
            _ = shell.Try(() => shell.Appearance(shell.CurrentSettings.Theme));
        };

        void Put(string accent)
        {
            settle.Stop();
            shell.CurrentSettings.Accent = Themes.Accent = accent;
            if (accent != Themes.ThemeAccent) last = accent;
            _ = shell.Try(() => shell.Appearance(shell.CurrentSettings.Theme));
            Draw();
            DrawThemeCards();
        }
        Button Swatch(string name, string label, IBrush fill, bool chosen)
        {
            var swatch = new Button
            {
                Name = name, Width = 36, Height = 36, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Background = fill,
            };
            swatch.Classes.Add("accentSwatch");
            swatch.Classes.Set("chosen", chosen);
            ToolTip.SetTip(swatch, label);
            Avalonia.Automation.AutomationProperties.SetName(swatch, label);
            return swatch;
        }
        void Draw()
        {
            var dark = Themes.Resolve(shell.CurrentSettings.Theme).Dark;
            swatches.Children.Clear();
            foreach (var (id, name, _, _) in Themes.Accents)
            {
                var swatch = Swatch("SettingAccent_" + id, name, new SolidColorBrush(Color.Parse(Themes.AccentColour(id, dark)!)), shell.CurrentSettings.Accent == id);
                swatch.Click += (_, _) => Put(id);
                swatches.Children.Add(swatch);
            }
            foreach (var (color, label) in saved.Where(pair => Themes.IsColour(pair.Key)))
            {
                var swatch = Swatch("SettingAccent_" + color[1..], label, new SolidColorBrush(Color.Parse(color)), shell.CurrentSettings.Accent == color);
                swatch.Click += (_, _) => Put(color);
                void RemoveColor()
                {
                    saved.Remove(color);
                    Put(shell.CurrentSettings.Accent == color ? Themes.Accents[0].Id : shell.CurrentSettings.Accent);
                }
                swatch.ContextMenu = Ui.Menu(Ui.Entry(L.T("Common_Delete"), "Delete", RemoveColor));
                swatch.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.None) return;
                    e.Handled = true;
                    RemoveColor();
                };
                swatches.Children.Add(swatch);
            }
            var custom = Swatch("SettingAccentCustom", L.T("Settings_AccentCustom").TrimEnd(':'), StudioColorPicker.Wheel(), false);
            custom.Content = new PathIcon { Data = Ui.Icon("Plus"), Width = 12, Height = 12, Foreground = Brushes.White };
            // one's own colour: a saturation and brightness square, a hue bar and #RRGGBB, all inside the flyout
            var start = Color.Parse(Themes.Resolve(shell.CurrentSettings.Theme).Accent);
            var flyout = StudioColorPicker.Create("SettingAccent", start, (color, label) =>
            {
                saved[color] = string.IsNullOrEmpty(label) ? saved.GetValueOrDefault(color, color) : label;
                shell.CurrentSettings.Accent = color;
                Put(color);
            }, color =>
            {
                if (color == Themes.Resolve(shell.CurrentSettings.Theme).Accent) return;
                Themes.Accent = color;
                Themes.Apply(Application.Current!, shell.CurrentSettings.Theme);
                settle.Stop();
                settle.Start();
            });
            flyout.Closed += (_, _) =>
            {
                if (Themes.Accent != shell.CurrentSettings.Accent) Put(shell.CurrentSettings.Accent);
            };
            custom.Flyout = flyout;
            swatches.Children.Add(custom);
        }
        fromTheme.IsCheckedChanged += (_, _) =>
        {
            choice.IsVisible = fromTheme.IsChecked != true;
            Put(fromTheme.IsChecked == true ? Themes.ThemeAccent : last);
        };
        Draw();
        selection.IsVisible = !startScreen;
        return Group(L.T("Settings_Accent"), new StackPanel { Spacing = 8, Children = { fromTheme, choice, selection } }, startScreen ? "" : L.T("Settings_AccentHelp"));
    }



    private static bool IsOwnAccent(string accent) => Themes.AccentColour(accent, false) != null;

    /// <summary>
    /// The UI language. It is read once at start-up, so a change asks to restart; each language is named in itself.
    /// </summary>
    private StackPanel LanguageGroup()
    {
        var note = ProjectSidebar.Note(L.T("Settings_LanguageRestart"));
        var restart = new Button { Name = "RestartForLanguage", Content = Ui.TextIcon("Refresh", L.T("Settings_RestartNow")) };
        restart.Click += (_, _) => _ = shell.Try(Restart);
        note.IsVisible = restart.IsVisible = false;
        var list = List("SettingLanguage", L.Language, v =>
        {
            L.Choose(v);
            note.IsVisible = restart.IsVisible = v != L.Language;
        }, ("es", "Español"), ("en", "English"));
        var group = Group(L.T("Settings_Language"), list);
        group.Children.Add(note);
        group.Children.Add(restart);
        return group;
    }

    /// <summary>Starts the app again, with the same arguments, and closes this one (its windows save on closing).</summary>
    internal async Task Restart()
    {
        await shell.Session.Flush();
        if (Environment.ProcessPath is not { } exe) return;
        var info = new ProcessStartInfo(exe) { UseShellExecute = false };
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        // under "dotnet app.dll" the first argument is the app itself
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) args.Insert(0, Environment.GetCommandLineArgs()[0]);
        foreach (var a in args) info.ArgumentList.Add(a);
        _settingsWindow?.Close();
        var windows = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.Windows.OfType<MainWindow>().ToList()
            : [shell];
        // the new one starts once this window has closed and saved its settings
        shell.Closed += (_, _) => Process.Start(info);
        foreach (var w in windows.Where(w => w != shell)) w.Close();
        shell.Close();
    }

    private Control EditorPage() => Page(
        Group(L.T("Settings_OpenMode"), List("SettingSourceMode", shell.CurrentSettings.SourceMode, v => shell.CurrentSettings.SourceMode = v, (false, L.T("Shell_ModeVisual")), (true, "Markdown"))),
        Group(L.T("Settings_Vim"), Toggle("SettingVim", shell.CurrentSettings.Vim, v => { shell.CurrentSettings.Vim = v; _ = shell.Try(() => shell.ConfigureEditor()); }), L.T("Settings_VimHelp")),
        Group(L.T("Settings_VimCursorBlink"), Toggle("SettingVimCursorBlink", shell.CurrentSettings.VimCursorBlink, v => { shell.CurrentSettings.VimCursorBlink = v; _ = shell.Try(() => shell.ConfigureEditor()); }), L.T("Settings_VimCursorBlinkHelp")),
        Group(L.T("Gutter_Toggle"), Toggle("SettingGitGutter", shell.CurrentSettings.GitGutter, shell.Repository.SetGutter), L.T("Gutter_Help")),
        Group(L.T("Settings_InlineBlame"), Toggle("SettingInlineBlame", shell.CurrentSettings.InlineBlame, v => { shell.CurrentSettings.InlineBlame = v; _ = shell.Repository.RefreshBlame(); }), L.T("Settings_InlineBlameHelp")),
        Group(L.T("Settings_Spelling"), Toggle("SettingSpelling", shell.CurrentSettings.Spelling, v => shell.CurrentSettings.Spelling = v), L.T("Settings_SpellingHelp")),
        Group(L.T("Settings_Diagnostics"), List("SettingDiagnostics", shell.CurrentSettings.Diagnostics, v => shell.CurrentSettings.Diagnostics = v,
            (0, L.T("Settings_DiagnosticsErrors")), (1, L.T("Settings_DiagnosticsWarnings")), (2, L.T("Settings_DiagnosticsAll")))),
        Group(L.T("Settings_AutoSave"), List("SettingDelay", shell.CurrentSettings.Delay, v => shell.CurrentSettings.Delay = v,
            (200, L.T("Settings_AutoSaveImmediate")), (400, L.F("Settings_AutoSaveAfter", 0.4)), (1000, L.F("Settings_AutoSaveAfter", 1)), (3000, L.F("Settings_AutoSaveAfter", 3)))),
        Group(L.T("Settings_LineWidth"), List("SettingTextWidth", shell.CurrentSettings.Width, v => shell.CurrentSettings.Width = v,
            (640, L.T("Settings_WidthNarrow")), (760, L.T("Settings_WidthNormal")), (920, L.T("Settings_WidthWide")), (4000, L.T("Settings_WidthFull")))));

    private Control UpdatePage()
    {
        var lastCheck = new TextBlock { Name = "LastCheck" };
        void ShowLastCheck() => lastCheck.Text = shell.CurrentSettings.LastCheck is { } last ? ProjectSidebar.Ago(last) : L.T("Settings_NeverChecked");
        ShowLastCheck();
        var search = new Button { Content = Ui.TextIcon("Download", L.T("Command_CheckForUpdates")) };
        search.Click += async (_, _) =>
        {
            await shell.Try(shell.Updates.CheckForUpdates);
            ShowLastCheck();
        };

        // where they come from: the editor's project on GitLab unless changed; restoring it is one click
        var fallback = UpdateController.DefaultUpdateSource ?? "";
        var source = new TextBox { Name = "SettingUpdates", Text = shell.CurrentSettings.Updates ?? fallback };
        Avalonia.Automation.AutomationProperties.SetName(source, L.T("Settings_UpdatesSource"));
        var result = new TextBlock { Name = "UpdatesSourceCheck", TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };
        result.Classes.Add("small");
        var restore = new Button { Content = Ui.TextIcon("Restore", L.T("Settings_RestoreDefault")) };
        void Keep()
        {
            var t = source.Text?.Trim() ?? "";
            shell.CurrentSettings.Updates = t.Length == 0 || t.TrimEnd('/') == fallback ? null : t;
            shell.CurrentSettings.Save();
            restore.IsEnabled = shell.CurrentSettings.Updates != null;
        }
        Keep();
        source.LostFocus += (_, _) => Keep();
        source.TextChanged += (_, _) => result.IsVisible = false;
        restore.Click += (_, _) =>
        {
            source.Text = fallback;
            Keep();
        };
        var check = new Button { Content = Ui.TextIcon("Check", L.T("Settings_CheckSource")) };
        check.Click += async (_, _) =>
        {
            Keep();
            check.IsEnabled = false;
            result.Classes.Set("error", false);
            result.Classes.Set("muted", true);
            result.Text = L.T("Settings_CheckingSource");
            result.IsVisible = true;
            var (ok, text) = await shell.Updates.TestUpdateSource(source.Text?.Trim() is { Length: > 0 } t ? t : fallback);
            result.Classes.Set("muted", ok);
            result.Classes.Set("error", !ok);
            result.Text = text;
            check.IsEnabled = true;
        };
        var sourceButtons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        sourceButtons.Children.Add(check);
        sourceButtons.Children.Add(restore);
        var sourceBox = new StackPanel { Spacing = 4 };
        sourceBox.Children.Add(source);
        sourceBox.Children.Add(sourceButtons);
        sourceBox.Children.Add(result);

        return Page(
            Group(L.T("Settings_Version"), new TextBlock { Text = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "" }),
            Group(L.T("Settings_LastCheck"), lastCheck, L.T("Settings_UpdatesHelp")),
            search,
            // where they come from is seldom changed: it stays folded away
            Ui.Disclosure("UpdatesAdvanced", L.T("Settings_Advanced"),
                Group(L.T("Settings_UpdatesSource"), sourceBox, L.T("Settings_UpdatesSourceHelp")), shell.CurrentSettings.Updates != null));
    }

    private Control AccountPage()
    {
        var host = shell.CurrentSettings.AccountHost;
        // who is signed in, redrawn after signing in or out
        var account = new ContentControl { Name = "AccountCard" };
        void Draw() => account.Content = AccountCard(host, Draw);
        Draw();

        // how the browser sign-in is made: the app brings its own registration, so this is seldom touched
        var builtIn = Settings.BuiltInOAuthClient(host);
        var client = new TextBox
        {
            Name = "SettingOAuthClient", Text = shell.CurrentSettings.OAuthClients.GetValueOrDefault(host, ""),
            PlaceholderText = builtIn != null ? L.T("Settings_OAuthClientBuiltIn") : L.T("Settings_OAuthClientPlaceholder"),
        };
        client.LostFocus += (_, _) =>
        {
            var t = client.Text?.Trim() ?? "";
            if (t.Length == 0) shell.CurrentSettings.OAuthClients.Remove(host); else shell.CurrentSettings.OAuthClients[host] = t;
            shell.CurrentSettings.Save();
        };
        var port = new NumericUpDown { Name = "SettingOAuthPort", Value = shell.CurrentSettings.OAuthPort, Minimum = 1024, Maximum = 65535, Increment = 1, FormatString = "0", Width = 140, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        port.ValueChanged += (_, _) => { if (port.Value is { } v) { shell.CurrentSettings.OAuthPort = (int)v; shell.CurrentSettings.Save(); } };
        var advanced = new StackPanel
        {
            Spacing = 16,
            Children =
            {
                Group(L.F("Settings_OAuthApplication", host), client, L.F("Settings_OAuthApplicationHelp", GitLabOAuth.Redirect(shell.CurrentSettings.OAuthPort))),
                Group(L.T("Settings_OAuthPort"), port, L.T("Settings_OAuthPortHelp")),
                ProjectSidebar.Note(L.T("Settings_SessionNote")),
            },
        };
        return Page(
            account,
            shell.Repository.GitSetupGroup(),
            Ui.Disclosure("AccountAdvanced", L.T("Settings_Advanced"), advanced,
                shell.CurrentSettings.OAuthClients.ContainsKey(host) || builtIn == null));
    }

    /// <summary>The person signed in, with their picture, or the ways to sign in.</summary>
    private Control AccountCard(string host, Action redraw)
    {
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        if (shell.Account.SignedInProfile == null)
        {
            var enter = new Button { Name = "SignInToGitLab", Content = Ui.TextIcon("User", L.T("Shell_SignInWithGitLab")), Classes = { "primary" } };
            // the sign-in dialogs, over the settings window
            enter.Click += async (_, _) => await shell.Try(async () =>
            {
                if (await shell.Account.SignInToGitLab(TopLevel.GetTopLevel(enter) as Window)) redraw();
            });
            var token = new Button { Name = "UseToken", Content = Ui.TextIcon("Key", L.T("Settings_UseToken")) };
            token.Click += async (_, _) => await shell.Try(async () => { await shell.Account.RequestToken(); redraw(); });
            buttons.Children.Add(enter);
            buttons.Children.Add(token);
            return Group(L.T("Settings_Account"), new StackPanel
            {
                Spacing = 12,
                Children = { new TextBlock { Name = "AccountStatus", Text = L.F("Settings_NotSignedInTo", host), TextWrapping = TextWrapping.Wrap }, buttons },
            });
        }

        var p = shell.Account.SignedInProfile;
        var how = shell.CurrentSettings.UsesBrowserLogin(host) ? L.F("Settings_SignedInBrowser", host) : L.F("Settings_SignedInToken", host);
        var details = new StackPanel
        {
            Spacing = 2, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Name = "AccountName", Text = p.Name, FontSize = 16, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new TextBlock { Text = "@" + p.User, Classes = { "muted" } },
                new TextBlock { Name = "AccountStatus", Text = how, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap },
            },
        };
        var who = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 14, Children = { AccountController.PersonCircle(p, 64), details } };
        var profile = new Button { Content = Ui.TextIcon("External", L.T("Shell_ViewProfile")) };
        profile.Click += (_, _) => AccountController.OpenWeb(p.Url);
        var change = new Button { Content = Ui.TextIcon("Key", L.T("Shell_ChangeToken")) };
        change.Click += async (_, _) => await shell.Try(async () => { await shell.Account.RequestToken(); redraw(); });
        var leave = new Button { Name = "SignOutOfGitLab", Content = Ui.TextIcon("SignOut", L.T("Shell_SignOut")) };
        leave.Click += async (_, _) => await shell.Try(async () =>
        {
            shell.CurrentSettings.SignOut(await shell.Account.SessionHost());
            await shell.Account.LoadAccount();
            redraw();
        });
        buttons.Children.Add(profile);
        buttons.Children.Add(change);
        buttons.Children.Add(leave);
        return Group(L.T("Settings_Account"), new StackPanel { Spacing = 14, Children = { who, buttons, ProjectSidebar.Note(L.T("Settings_ProfileNote")) } });
    }

    private Control ShortcutsPage()
    {
        var search = new TextBox { Name = "SearchShortcuts", PlaceholderText = L.T("Settings_SearchShortcut") };
        var rows = new StackPanel { Spacing = 2 };
        var warning = new TextBlock { Name = "ShortcutWarning", TextWrapping = TextWrapping.Wrap };
        warning.Classes.AddRange(["small", "muted"]);

        void Render()
        {
            rows.Children.Clear();
            var q = CommandPaletteController.WithoutAccents(search.Text ?? "");
            foreach (var o in shell.Actions.Commands.Where(o => CommandPaletteController.WithoutAccents(o.Name + " " + o.Group + " " + shell.Actions.GestureOf(o)).Contains(q)))
            {
                var record = new Button { Content = shell.Actions.GestureOf(o).Length > 0 ? shell.Actions.GestureOf(o) : L.T("Settings_NoShortcut"), MinWidth = 150, MinHeight = 28, Margin = new Thickness(0, 0, 5, 0) };
                ToolTip.SetTip(record, L.T("Settings_RecordShortcutTip"));
                var recording = false;
                record.Click += (_, _) => { recording = true; record.Content = L.T("Settings_TypeShortcut"); };
                record.LostFocus += (_, _) => { if (recording) { recording = false; Render(); } };
                record.AddHandler(InputElement.KeyDownEvent, (_, e) =>
                {
                    if (!recording) return;
                    var g = Ui.Gesture(e);
                    e.Handled = true;
                    if (g.Length == 0) return;
                    recording = false;
                    if (g == "Delete") shell.CurrentSettings.Shortcuts[o.Id] = "";
                    else if (g != "Escape")
                    {
                        var others = shell.Actions.Commands.Where(x => x.Id != o.Id && shell.Actions.GestureOf(x) == g).ToList();
                        // a shortcut can belong to one command only: it is taken from the previous one, with a warning
                        foreach (var x in others) shell.CurrentSettings.Shortcuts[x.Id] = "";
                        shell.CurrentSettings.Shortcuts[o.Id] = g;
                        warning.Text = others.Count > 0 ? L.F("Settings_ShortcutTaken", g, others[0].Name) : "";
                    }
                    Render();
                }, RoutingStrategies.Tunnel);

                var row = new DockPanel();
                var restore = Ui.Button("Restore", L.T("Settings_RestoreShortcut"), () => { shell.CurrentSettings.Shortcuts.Remove(o.Id); Render(); });
                restore.IsEnabled = shell.CurrentSettings.Shortcuts.ContainsKey(o.Id);
                DockPanel.SetDock(restore, Dock.Right);
                DockPanel.SetDock(record, Dock.Right);
                row.Children.Add(restore);
                row.Children.Add(record);
                var name = Ui.TextIcon(o.Icon, o.Name, "small muted");
                var group = ProjectSidebar.Note(o.Group);
                group.VerticalAlignment = VerticalAlignment.Center;
                name.Children.Add(group);
                row.Children.Add(name);
                rows.Children.Add(row);
            }
        }
        search.TextChanged += (_, _) => Render();
        Render();
        var root = new DockPanel { Margin = new Thickness(16) };
        var page = new ContentControl { Content = root, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        var vim = new Button { Name = "OpenVimShortcuts", Content = Ui.TextIcon("Keyboard", L.T("Settings_Vim")), Margin = new Thickness(10, 0, 0, 0) };
        vim.Click += (_, _) => page.Content = shell.Panes.LeaderSettings(() => { page.Content = root; vim.Focus(); });
        var header = new DockPanel { Children = { vim, search } };
        DockPanel.SetDock(vim, Dock.Right);
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(warning, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(warning);
        root.Children.Add(new ScrollViewer { Content = rows, Margin = new Thickness(0, 10, 0, 6) });
        return page;
    }
}
