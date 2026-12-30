using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Textra.App;
using Textra.App.Theme;

// Load the production XAML in memory without starting the editor, WebView2 or a desktop lifetime.
AppBuilder.Configure<StyleTestApp>().UseSkia().WithInterFont()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
var app = Application.Current!;
var tool = new Button { Classes = { "tool", "format-active" }, Content = "Bold" };
var activity = new ToggleButton { Classes = { "activity" }, IsChecked = true };
var filter = new ToggleButton { Classes = { "filter" }, IsChecked = true };
var primary = new Button { Classes = { "primary" } };
var divider = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Width = 4 };
var rowDivider = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, Height = 6 };
var secondary = new Button { Content = "Cancel" };
var root = new StackPanel { Children = { tool, activity, filter, primary, secondary, divider, rowDivider } };
var owner = new Window { Content = root, Width = 900, Height = 650 };
owner.Show();
void Check(bool ok, string description)
{
    if (!ok) throw new InvalidOperationException(description);
}
Check(Ui.PlatformGesture("Ctrl+Shift+P") == (OperatingSystem.IsMacOS() ? "Cmd+Shift+P" : "Ctrl+Shift+P"), "Command palette shortcut");
Check(Ui.PlatformGesture("Ctrl+Tab") == "Ctrl+Tab", "Keep system app switching separate");
Check(Ui.Gesture(new KeyEventArgs { Key = Key.P, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Shift }) == "Cmd+Shift+P", "Record Command shortcut");
void Pump() => Dispatcher.UIThread.RunJobs();
Pump();
if (args is ["--upstream" or "--sdk", var fixtures])
{
    UpstreamChecks.Run(Path.GetFullPath(fixtures), args[0] == "--sdk");
    owner.Close();
    return;
}
if (args.Contains("--start-screen"))
{
    var data = Directory.CreateTempSubdirectory("Textra-start-test-");
    Environment.SetEnvironmentVariable("TEXTRA_DATA", data.FullName);
    Themes.Apply(app, "dark");
    AppIcons.Apply(app, "dove");
    Check(GitWorkspace.GitHubAddress("owner/my.project") == "https://github.com/owner/my.project.git" &&
        GitWorkspace.GitHubAddress("https://github.com/owner/project.git") == "https://github.com/owner/project.git",
        "Normalize GitHub addresses");
    var settings = new Settings { GuideSeen = true };
    var testHost = $"test-{Guid.NewGuid():N}.invalid";
    var testToken = Guid.NewGuid().ToString("N");
    var testSettings = new Settings();
    try
    {
        testSettings.RememberRepositorySession(testHost, new Textra.Engine.OAuthSession(testToken, "", DateTimeOffset.MaxValue));
        Check(testSettings.GitCredential(testHost).GetAwaiter().GetResult() == testToken, "Read personal token");
        Check(!testSettings.UsesBrowserLogin(testHost), "Personal token sign-in label");
        Check(!File.ReadAllText(Path.Combine(data.FullName, "settings.json")).Contains(testToken), "No plaintext credential in preferences");
    }
    finally { testSettings.ForgetRepositorySession(testHost); }
    Check(!testSettings.HasOAuthSession(testHost), "Sign out removes personal token");
    var window = new MainWindow(settings, []);
    window.Show();
    void WaitFor(Func<bool> ready, string message)
    {
        var timeout = DateTime.UtcNow.AddSeconds(12);
        do { Pump(); Thread.Sleep(10); } while (!ready() && DateTime.UtcNow < timeout);
        Check(ready(), message);
    }
    var host = window.C<ContentControl>("StartHost");
    var workspace = window.C<Grid>("Workspace");
    WaitFor(() => host.IsVisible && window.Ready, "Start screen opens on launch");
    Check(!workspace.IsVisible, "The editor is hidden on launch");
    void ClickStart(string name) => ActionButton(name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    void Snapshot(string name)
    {
        Pump();
        if (Environment.GetEnvironmentVariable("TEXTRA_ICON_PREVIEW") is not { } folder) return;
        using var frame = window.CaptureRenderedFrame();
        frame!.Save(Path.Combine(folder, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
    ClickStart("StartAppearance");
    Snapshot("appearance");
    Check(window.OwnedWindows.Count == 0, "Appearance stays inside the start screen");
    foreach (var id in new[] { "dark", "monokai", "light" })
    {
        host.GetVisualDescendants().OfType<RadioButton>().Single(b => b.Name == "SettingTheme_" + id).IsChecked = true;
        WaitFor(() => settings.Theme == id && Settings.Read().Theme == id, "Save " + id + " from the start screen");
    }
    ClickStart("AppearanceBack");
    Button ActionButton(string name) => host.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
    void CheckBrowserSignIn(string provider, string button)
    {
        Check(!string.IsNullOrWhiteSpace(Settings.BuiltInOAuthClient(provider)), provider + " OAuth registration");
        Check(ActionButton(button).IsEffectivelyVisible && !host.GetVisualDescendants().OfType<TextBox>()
            .Any(t => t.Name == "RepositoryToken" && t.IsEffectivelyVisible), provider + " browser sign-in");
    }
    ActionButton("StartOpen").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    WaitFor(() => ActionButton("StartOpen").IsEffectivelyEnabled && window.OwnedWindows.Count == 0,
        "An empty folder selection returns to the start screen");
    foreach (var name in new[] { "StartNew", "StartImport", "StartGitHub" })
    {
        ActionButton(name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => ActionButton("StartBack").IsEffectivelyVisible, "Display " + name);
        Check(window.OwnedWindows.Count == 0, "Inline step " + name);
        if (name == "StartGitHub") CheckBrowserSignIn("github.com", "StartGitHubSignIn");
        Snapshot(name);
        if (name == "StartNew")
            host.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "PromptInput").Text = "Unfinished";
        ClickStart("StartBack");
        WaitFor(() => ActionButton(name).IsEffectivelyVisible, "Cancel " + name);
        Check(host.IsVisible && !workspace.IsVisible, "Return to start after cancel");
    }
    ClickStart("StartNew");
    WaitFor(() => host.GetVisualDescendants().OfType<TextBox>().Any(b => b.Name == "PromptInput" && b.Text == "Unfinished"), "Restore draft");
    ClickStart("StartAppearance");
    Pump();
    ClickStart("AppearanceBack");
    Pump();
    Check(host.GetVisualDescendants().OfType<TextBox>().Any(b => b.Text == "Unfinished"), "Appearance preserves active form");
    ClickStart("StartBack");
    WaitFor(() => ActionButton("StartRepositoryUrl").IsEffectivelyVisible, "Return from draft");
    ClickStart("StartRepositoryUrl");
    WaitFor(() => host.GetVisualDescendants().OfType<TextBox>().Any(b => b.Name == "PromptInput"), "Inline GitHub URL");
    host.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "PromptInput").Text = "bad address";
    ClickStart("Accept");
    WaitFor(() => host.GetVisualDescendants().OfType<SelectableTextBlock>().Any(), "Inline invalid address message");
    Check(window.OwnedWindows.Count == 0, "Invalid address stays in the launcher");
    ClickStart("StartBack");
    WaitFor(() => ActionButton("StartGitLab").IsEffectivelyVisible, "Return from invalid address");
    ClickStart("StartGitLab");
    WaitFor(() => ActionButton("StartSignIn").IsEffectivelyVisible, "GitLab sign-in");
    CheckBrowserSignIn("gitlab.com", "StartSignIn");
    Check(ActionButton("StartAppearance").IsEffectivelyVisible && ActionButton("StartClose").IsEffectivelyVisible, "Keep launcher chrome on provider screens");
    Snapshot("StartGitLab");
    var gitlab = host.GetVisualDescendants().OfType<RepositoryPicker>().Single();
    var custom = gitlab.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "CustomGitLab");
    Check(custom.IsChecked != true, "Default to GitLab.com");
    custom.IsChecked = true;
    Pump();
    Check(gitlab.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "GitLabHost").IsEffectivelyVisible, "Custom server entry");
    TextBox Field(string name) => gitlab.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == name);
    var server = Field("GitLabHost");
    var pat = Field("RepositoryToken");
    server.Text = "https://gitlab.example.org:8443";
    Pump();
    Check(pat.IsEffectivelyVisible && pat.PasswordChar != default && ActionButton("CreateRepositoryToken").IsEffectivelyVisible, "Guided personal token");
    var tokenForm = new Uri(Textra.Engine.GitLab.TokenPage("gitlab.example.org:8443", "Textra"));
    Check(tokenForm.Authority == "gitlab.example.org:8443" && tokenForm.Query.Contains("name=Textra") &&
        System.Web.HttpUtility.ParseQueryString(tokenForm.Query)["scopes"] == "api", "GitLab token form requests only api");
    Snapshot("StartGitLabToken");
    pat.Text = "test-only";
    server.Text = "https://other.example.org";
    Pump();
    Check(string.IsNullOrEmpty(pat.Text), "Clear token on host change");
    server.Text = "http://insecure.example.org";
    Pump();
    Check(!pat.IsEffectivelyVisible, "Reject insecure token destination");
    custom.IsChecked = false;
    Pump();
    CheckBrowserSignIn("gitlab.com", "StartSignIn");
    var examples = Enumerable.Range(1, 120).Select(i => new Textra.Engine.RemoteProject("Project " + i,
        $"team/repo-{i}", $"https://gitlab.com/team/repo-{i}.git", "", null));
    gitlab.DisplayProjects("gitlab.com", examples);
    Snapshot("GitLabList");
    var list = gitlab.GetVisualDescendants().OfType<ListBox>().Single();
    Check(list.ItemCount == 120 && list.Bounds.Height < window.ClientSize.Height && list.Bounds.Height > 100, "Bounded list");
    gitlab.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "ProjectFilter").Text = "repo-119";
    Pump();
    Check(list.ItemCount == 1, "Repository search");
    Check(GitWorkspace.RepositoryAddress("https://example.org/team/project.git") == "https://example.org/team/project.git" &&
        GitWorkspace.RepositoryAddress("git@example.org:team/project.git") == "git@example.org:team/project.git", "Generic clone addresses");
    using var http = new HttpClient(new RepositoryResponses());
    var github = new GitHub(http);
    var deviceShown = "";
    var login = Task.Run(() => github.SignIn("client", code => deviceShown = code, default)).GetAwaiter().GetResult();
    Check(login.Access == "fixture" && deviceShown == "ABCD-1234", "GitHub device sign-in");
    var repos = github.Repositories("fixture", default).GetAwaiter().GetResult();
    Check(repos.Single().RelativePath == "team/Sample" && repos.Single().Avatar != null, "GitHub API response");
    var lab = new Textra.Engine.GitLab("gitlab.com", "", "fixture", new RepositoryResponses())
        .MyProjects().GetAwaiter().GetResult();
    Check(lab.Single().Avatar == "https://gitlab.com/avatar.png", "GitLab project artwork");
    ClickStart("StartBack");
    Check(ActionButton("StartRepositoryUrl").IsEffectivelyVisible, "Restore recent projects");
    Snapshot("StartHome");
    ActionButton("StartGuide").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    WaitFor(() => workspace.IsVisible && !host.IsVisible, "Sample opens the editor");
    var sample = window.Session.ActiveProject!.Root;
    Check(!settings.RecentItems.Contains(sample), "The temporary sample stays out of Recents");
    var projectFolder = Path.Combine(data.FullName, "Recent project");
    Textra.Engine.ProjectTemplate.Create(projectFolder, "Recent project", "Test");
    settings.RecentItems.Add(projectFolder);
    settings.RecentItems.Add(sample); // Simulate an older profile.
    settings.Save();
    settings = Settings.Read();
    Check(settings.RecentItems.SequenceEqual([projectFolder]), "Remove only generated samples from old profiles");
    window.Close();
    WaitFor(() => !window.IsVisible, "Close the editor");
    window = new MainWindow(settings, []);
    window.Show();
    host = window.C<ContentControl>("StartHost");
    workspace = window.C<Grid>("Workspace");
    WaitFor(() => host.IsVisible && window.Ready, "Launch with recent projects");
    ActionButton("StartRecent1").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    WaitFor(() => workspace.IsVisible && window.Session.ActiveProject?.Root == projectFolder, "Open recent project");
    window.Close();
    WaitFor(() => !window.IsVisible, "Close recent project");
    window = new MainWindow(settings, [projectFolder]);
    window.Show();
    WaitFor(() => window.Ready && window.Session.ActiveProject?.Root == projectFolder, "Explicit path opens directly");
    window.Close();
    WaitFor(() => !window.IsVisible, "Close direct launch");
    owner.Close();
    Console.WriteLine("Start screen checks passed");
    return;
}
if (args.Contains("--icons"))
{
    var logo = Ui.Logo(32);
    root.Children.Add(logo);
    owner.Bind(Window.IconProperty, owner.GetResourceObservable("TextraWindowIcon"));
    (object? Logo, WindowIcon? Icon) Pick(string choice, Avalonia.Styling.ThemeVariant theme)
    {
        app.RequestedThemeVariant = theme;
        AppIcons.Apply(app, choice);
        Pump();
        Check(logo.Source != null && owner.Icon != null, "Icon resources resolve");
        return (logo.Source, owner.Icon);
    }
    var light = Avalonia.Styling.ThemeVariant.Light;
    var dark = Avalonia.Styling.ThemeVariant.Dark;
    var sky = Pick("follow", light);
    var night = Pick("follow", dark);
    var dove = Pick("dove", dark);
    Check(sky.Logo != night.Logo && sky.Icon != night.Icon && dove != sky && dove != night, "Distinct icon variants");
    Check(Pick("soft-sky", dark) == sky && Pick("soft-night", light) == night && Pick("dove", light) == dove, "Fixed icons");
    Check(Pick("unknown", dark) == night, "Unknown preferences follow the theme");
    foreach (var theme in Themes.All)
    {
        Themes.Apply(app, theme.Id);
        AppIcons.Apply(app, "soft-sky");
        var start = new Window { Width = 940, Height = 680 };
        start.Content = new StartScreen(new Settings(), (_, _) => Task.CompletedTask, start.Close, () => new Grid(), () => Task.CompletedTask);
        start.Show();
        Pump();
        Check(start.GetVisualDescendants().OfType<Image>().Any(i => i.Source == AppIcons.Dove),
            "Start screen always displays the standalone dove");
        var backdrop = start.GetVisualDescendants().OfType<StartScreenSky>().Single();
        Check(backdrop.Bounds.Size == start.ClientSize, "Sky covers the entire start screen");
        using var frame = start.CaptureRenderedFrame();
        Check(frame != null, "Render the start screen");
        if (Environment.GetEnvironmentVariable("TEXTRA_ICON_PREVIEW") is { } folder)
            frame!.Save(Path.Combine(folder, $"start-{theme.Id}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        start.Close();
    }
    owner.Close();
    Console.WriteLine("Icon checks passed");
    return;
}
if (args.Contains("--board"))
{
    BoardChecks.Run(Check, Pump, owner);
    foreach (var scene in args.Where(arg => arg.EndsWith(".excalidraw.svg")))
    {
        var importedBoard = Tessera.Exchange.DrawingExchange.ReadExcalidrawFile(File.ReadAllText(scene));
        Check(importedBoard.Cards.Count > 0, "Import an actual SVG scene");
        Console.WriteLine($"Imported {importedBoard.Cards.Count} cards from {Path.GetFileName(scene)}");
    }
    owner.Close();
    return;
}
if (args.Contains("--gutter"))
{
    Check(GitWorkspace.CommitLink("git@gitlab.example.com:docs/project.git", "abc") ==
        "https://gitlab.example.com/docs/project/-/commit/abc", "GitLab commit URL");
    Check(GitWorkspace.CommitLink("https://user:token@github.com/org/docs.git", "abc") ==
        "https://github.com/org/docs/commit/abc", "Credential-free GitHub URL");
    Check(GitWorkspace.CommitLink("C:/local/repo", "abc") == null, "Local repository has no link");
    var writing = new NativeVisualEditor();
    owner.Content = writing;
    foreach (var startingText in new[] { "Intro", "Intro\n", "Intro\n\n", "Intro  \nNext\n", "```txt\n a\n\n```\n" })
    {
        writing.Load("test.md", startingText, "file:///C:/manual/");
        Pump();
        owner.UpdateLayout();
        writing.Edit(writing.FieldSnapshot().Count - 1);
        foreach (var word in new[] { "xyz", "abc" })
        {
            owner.KeyTextInput(word);
            Pump();
            Check(writing.Markdown.EndsWith(word), "Append a paragraph");
            foreach (var letter in word) owner.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            Pump();
            Check(writing.Markdown == startingText, "Erasing a new paragraph must restore spacing: " + System.Text.Json.JsonSerializer.Serialize(writing.Markdown));
        }
    }
    writing.Load("test.md", "Intro\n\nNext\n", "file:///C:/manual/");
    Pump();
    writing.Edit(0, 5);
    owner.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
    owner.KeyTextInput("abc");
    Pump();
    Check(writing.Markdown.Contains("abc"), "Insert between paragraphs");
    for (int i = 0; i < 3; i++) owner.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
    Pump();
    Check(writing.Markdown == "Intro\n\nNext\n", "Remove inserted paragraph separator");
    writing.Load("test.md", "[Link](page.md)\n", "file:///C:/manual/");
    Pump();
    writing.Edit(0, 4);
    owner.KeyTextInput(" after");
    Pump();
    Check(writing.Markdown == "[Link](page.md) after\n", "Append outside a link: " + writing.Markdown);
    writing.Edit(0, 2);
    owner.KeyTextInput("X");
    Pump();
    Check(writing.Markdown == "[LiXnk](page.md) after\n", "Preserve edits inside a link");
    foreach (bool vim in new[] { false, true })
    foreach (var bullet in new[] { "-", "1." })
    {
        writing.Configure(new EditorOptions(new(" ", true, []), vim, false, [], 400, 16, 760, "", null));
        writing.Load("test.md", $"{bullet} First\n{bullet}\n{bullet} Last\n", "file:///C:/manual/");
        Pump();
        owner.UpdateLayout();
        Check(writing.FieldSnapshot().Count == 4, "Editable empty bullet " + bullet);
        writing.Edit(0);
        void Step(bool down)
        {
            if (vim) writing.Vim(down ? "j" : "k");
            else owner.KeyPress(down ? Key.Down : Key.Up, RawInputModifiers.None,
                down ? PhysicalKey.ArrowDown : PhysicalKey.ArrowUp, null);
            Pump();
        }
        Step(true);
        Step(true);
        Step(false);
        if (vim) writing.Vim("i");
        owner.KeyTextInput("Middle");
        Pump();
        Check(writing.Markdown == $"{bullet} First\n{bullet} Middle\n{bullet} Last\n", $"Empty bullet navigation vim={vim}: {writing.Markdown}");
        writing.Load("test.md", $"{bullet} First\n{bullet} \n{bullet} \n\nAfter\n", "file:///C:/manual/");
        Pump();
        owner.UpdateLayout();
        writing.Edit(0);
        Step(true);
        Step(true);
        if (vim) writing.Vim("i");
        owner.KeyTextInput("Third");
        Pump();
        Check(writing.Markdown == $"{bullet} First\n{bullet} \n{bullet} Third\n\nAfter\n", "Consecutive empty items: " + writing.Markdown);
    }
    writing.ReleaseDocument();
    var mixed = EditorChange.Compare("Ayuda\n\n- First\n- Next\n", "Ayuda edited\n\nAdded\n\n- Next\n");
    Check(mixed.Select(c => c.Kind).SequenceEqual(["Modified", "Added", "Deleted"]), "Adjacent edit, insertion and deletion");
    var adjacent = EditorChange.Compare("Ayuda\n\n- Item\n", "Ayuda edited\n\nNew block\n\n- Item\n");
    Check(adjacent.Count == 2 && adjacent[0].Kind == "Modified" && adjacent[1].Kind == "Added", "New paragraph following edit is green");
    Check(adjacent[1].Revert("Ayuda edited\n\nNew block\n\n- Item\n") == "Ayuda edited\n\n- Item\n", "Revert added block independently");
    const string before = "Old\n\nMiddle\n\nMissing\n\nEnd\n\nUnchanged\n";
    const string after = "New\n\nMiddle\n\nEnd\n\nUnchanged\n\nExtra\n";
    foreach (var (a,b) in new[] { (before,after), ("", "Hello"), ("x\n", ""), ("a\nb", "a\n"), ("a\r\nb", "a\r\nc"), ("a", "a\n") })
    {
        var restored = b;
        foreach (var c in EditorChange.Compare(a,b).AsEnumerable().Reverse())
            restored = restored.Remove(c.Offset, c.After.Length).Insert(c.Offset, c.Before);
        Check(restored == a, "Exact Git change offsets");
    }
    using var gitEditor = new EditorHost { ReadBaseline = _ => Task.FromResult<string?>(before) };
    owner.Content = gitEditor.Control;
    gitEditor.Start();
    gitEditor.Load(System.Text.Json.JsonSerializer.SerializeToElement(new {topic = "test.md", markdown = after, @base = "file:///C:/manual/"})).GetAwaiter().GetResult();
    void WaitForDiff()
    {
        var frame = new DispatcherFrame();
        using (DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(650)))
            Dispatcher.UIThread.PushFrame(frame);
        owner.UpdateLayout();
    }
    Button[] Markers() => owner.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("GitChange") == true).ToArray();
    void Click(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    foreach (bool source in new[] { false, true })
    {
        if (source) gitEditor.ToggleMode().GetAwaiter().GetResult();
        WaitForDiff();
        var markers = Markers();
        Check(markers.Length == 3, $"Git markers in source={source}, got {markers.Length}");
        Check(markers.All(b => ((Grid)b.Content!).Bounds.Height > 0), "Visible Git stripes");
        Click(markers.Single(b => ((List<EditorChange>)b.Tag!).Single().Kind == "Deleted"));
        Pump();
        var gitPopup = (Flyout)typeof(EditorHost).GetField("_changePopup", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(gitEditor)!;
        var panel = (StackPanel)((ScrollViewer)gitPopup.Content!).Content!;
        Check(panel.Children.OfType<Border>().Any(b => b.Child is SelectableTextBlock t && t.Text!.Contains("Missing")), "Deletion preview");
        Click(panel.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "GutterVisual"));
        Pump();
        Check(panel.Children.OfType<Border>().Any(b => b.Child is StackPanel), "Rendered preview");
        Click(panel.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "GutterSource"));
        Click(panel.Children.OfType<Button>().Single());
        Pump();
        var expected = after.Replace("End", "Missing\n\nEnd");
        if (source)
        {
            var editor = owner.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Single(e => e.IsVisible);
            Check(editor.Text == expected, "Restore deletion in source");
            editor.Undo();
            Check(editor.Text == after, "Undo in source");
            editor.Document.Insert(0, "Typed ");
            Click(panel.Children.OfType<Button>().Single());
            Check(editor.Text == "Typed " + after, "A stale revert cannot replace newly typed text");
            WaitForDiff();
            Check(Markers().SelectMany(b => (List<EditorChange>)b.Tag!).Any(c => c.After.StartsWith("Typed ")),
                "Refresh markers after typing");
        }
        else
        {
            var editor = owner.GetVisualDescendants().OfType<NativeVisualEditor>().Single();
            Check(editor.Markdown == expected, "Restore deletion in visual");
            editor.Format("undo");
            Check(editor.Markdown == after, "Undo in visual");
            WaitForDiff();
            Check(Markers().Length == 3, "Restored markers after visual undo");
        }
    }
    gitEditor.ReadBaseline = _ => Task.FromResult<string?>(null);
    gitEditor.RefreshGutter();
    Check(Markers().Length == 0, "Disable Git markers");
    owner.Close();
    Console.WriteLine("Git gutter checks passed");
    return;
}
if (args.Contains("--merge"))
{
    var mine = "Title\nLocal\nBody\nSame\nEnd\n";
    var incoming = "Title\nIncoming\nBody\nNew\nEnd\n";
    var ancestorText = "Title\nOld\nBody\nOld\nEnd\n";
    var pane = new MergePane("demo.md", [new("Title\n"), new("", "Old\n", "Local\n", "Incoming\n"),
        new("Body\n"), new("", "Old\n", "Same\n", "New\n"), new("End\n")],
        ancestorText, mine, incoming, "Local", "Incoming", () => { }) { Height = 400 };
    root.Children.Add(pane);
    Pump();
    Check(!pane.Complete && pane.Result.Text == mine, "Start with mine and require choices");
    pane.Result.Document.Insert(0, "Intro\n");
    pane.Accept(Textra.Engine.Choice.Server);
    pane.Shortcut(Avalonia.Input.Key.N);
    pane.Accept(Textra.Engine.Choice.Both);
    Pump();
    Check(pane.Complete && pane.Result.Text == "Intro\nTitle\nIncoming\nBody\nSame\nNew\nEnd\n", "Preserve unrelated edits");
    pane.Result.Document.Replace(pane.Result.Text.IndexOf("Same", StringComparison.Ordinal), 4, "Edited");
    Check(!pane.Complete, "Require confirmation of manual edits");
    pane.Accept(Textra.Engine.Choice.Custom);
    Check(pane.Complete && pane.Result.Text.Contains("Edited\nNew"), "Keep manual result");
    pane.Shortcut(Avalonia.Input.Key.P);
    pane.Accept(Textra.Engine.Choice.Mine);
    Check(pane.Result.Text == "Intro\nTitle\nLocal\nBody\nEdited\nNew\nEnd\n", "Revise an earlier decision");
    pane.Result.Document.Replace(0, pane.Result.Document.TextLength, "Manual rewrite\n");
    Check(!pane.Complete, "Multi-conflict paste requires confirmation");
    pane.Accept(Textra.Engine.Choice.Custom);
    pane.Shortcut(Avalonia.Input.Key.N);
    pane.Accept(Textra.Engine.Choice.Server);
    Check(pane.Result.Text == "Manual rewrite\nNew\n", "No overlapping replacement regions");
    pane.UseFile(1);
    Check(pane.Complete && pane.Result.Text == incoming, "Whole incoming discards unrelated edits");
    Check(!pane.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "WholeIncoming").IsEnabled, "Incoming already applied");
    pane.UseFile(0);
    Check(pane.Result.Text == mine, "Whole local restores the original file");
    pane.Accept(Textra.Engine.Choice.Server);
    Check(pane.Result.Text == mine.Replace("Same", "New"), "Conflict positions restored after replacing file");
    var context = string.Join("\n\n", Enumerable.Range(1, 100).Select(i => "Paragraph " + i)) + "\n";
    var scrolling = new MergePane("scroll.md", [new(context), new("", "A", "B", "C")],
        context + "A", context + "B", context + "C", "Mine", "Server", () => { });
    var scrollWindow = new Window { Content = scrolling, Width = 1300, Height = 750 };
    scrollWindow.Show();
    Pump();
    scrolling.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PreviewMerge")
        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    for (int i = 0; i < 10; i++) { Thread.Sleep(20); Pump(); }
    var scrolls = scrolling.GetVisualDescendants().OfType<ScrollViewer>()
        .Where(v => v.IsEffectivelyVisible && v.Extent.Height > v.Viewport.Height + 50).ToArray();
    Check(scrolls.Length == 4, "Expected four scrollable panes, found " + scrolls.Length);
    var syncEditors = scrolling.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "SyncEditors");
    var syncPreview = scrolling.PreviewOption;
    Check(syncEditors.IsChecked == true && syncPreview.IsChecked == false, "Independent preview by default");
    var rendered = scrolls.Single(v => v.Name == "MergePreviewContent");
    var editors = scrolls.Where(v => v != rendered).ToArray();
    void Wheel(ScrollViewer v)
    {
        var point = v.TranslatePoint(new Point(80, 60), scrollWindow)!.Value;
        scrollWindow.MouseWheel(point, new Vector(0, v.Offset.Y > 100 ? 1 : -1), RawInputModifiers.None);
        Pump();
    }
    double previewTop = rendered.Offset.Y;
    Wheel(editors[0]);
    Check(rendered.Offset.Y == previewTop, "Editor leaves preview alone");
    syncEditors.IsChecked = false;
    var otherTop = editors[1].Offset.Y;
    Wheel(editors[0]);
    Check(editors[1].Offset.Y == otherTop, "Independent editors");
    syncPreview.IsChecked = true;
    Wheel(rendered);
    Check(editors[1].Offset.Y == otherTop, "Preview leaves unlinked sources alone");
    syncEditors.IsChecked = true;
    foreach (var source in scrolls)
    {
        var point = source.TranslatePoint(new Point(80, 60), scrollWindow)!.Value;
        double start = source.Offset.Y;
        scrollWindow.MouseWheel(point, new Vector(0, start > 100 ? 1 : -1), RawInputModifiers.None);
        Pump();
        Check(source.Offset.Y != start, "Mouse wheel scrolls " + source.Name);
        var ratios = scrolls.Select(v => v.Offset.Y / (v.Extent.Height - v.Viewport.Height)).ToArray();
        Check(ratios.Max() - ratios.Min() < 0.005, "Linked scroll " + string.Join(", ", ratios));
    }
    scrollWindow.Close();

    var sample = new DirectoryInfo(AppContext.BaseDirectory);
    while (sample != null && !File.Exists(Path.Combine(sample.FullName, "Textra.slnx"))) sample = sample.Parent;
    var topic = Path.Combine(sample!.FullName, "tests/test-manual/manuals/guide/docs/01-introduccion/01-objeto.md");
    string rich = "# Setup\n\n![Dialog](../images/ventana.png)\n\n| Role | Access |\n| --- | --- |\n| Reader | Read only |\n";
    var media = new MergePane(topic, [new(rich)], rich, rich, rich, "Local", "Server", () => { });
    var mediaWindow = new Window { Content = media, Width = 1250, Height = 820 };
    mediaWindow.Show();
    Pump();
    media.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PreviewMerge")
        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    var mediaPreview = media.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.Name == "MergePreviewContent");
    bool LoadedImage() => mediaPreview.GetVisualDescendants().OfType<Image>().Any(i => i.Source != null && i.Bounds.Width > 0);
    var decodeTime = System.Diagnostics.Stopwatch.StartNew();
    while (!LoadedImage() && decodeTime.Elapsed < TimeSpan.FromSeconds(5)) { Thread.Sleep(20); Pump(); mediaWindow.UpdateLayout(); }
    if (!LoadedImage()) Console.WriteLine($"preview {mediaPreview.Bounds}, content {mediaPreview.Content}, images " +
        string.Join(", ", mediaPreview.GetVisualDescendants().OfType<Image>().Select(i => $"{i.Source} {i.Bounds}")) +
        string.Join(", ", mediaPreview.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)));
    Check(LoadedImage(), "Merge preview loads images relative to the topic inside docs");
    Check(mediaPreview.GetVisualDescendants().OfType<TextBox>().Any(t => t.Text == "Reader"), "Table cell in merge preview");
    mediaWindow.Close();
    Console.WriteLine("Passed full-document merge checks.");
    return;
}
if (args.Contains("--diff"))
{
    using var native = new NativeDiffView();
    var viewer = new DiffControls(native) { Height = 350 };
    root.Children.Add(viewer);
    DiffState? report = null;
    native.Message += state => report = state;
    var before = "# Heading\n\nOld **text**.\n\n" + string.Join("\n", Enumerable.Range(1, 50));
    var after = before.Replace("Old", "New") + "\n\nAdded.";
    var html = Textra.Engine.Diff.Page("Topic", before, after, ".", false, studio: true);
    var load = viewer.Display(new Comparison("topic.md", before, after, html), viewer.BeginLoading());
    while (!load.IsCompleted) { Pump(); Thread.Sleep(1); }
    load.GetAwaiter().GetResult();
    Pump();
    Check(report is { Source: false, Added: "+3", Removed: "−1" } && report.Items.Length == 6, "Native visual comparison");
    foreach (var id in new[] { "source", "whole-topic", "next", "split", "previous", "rendered", "only-changes", "split" })
    {
        native.Command(id).GetAwaiter().GetResult();
        Pump();
        Check(native.Control.GetVisualDescendants().OfType<SelectableTextBlock>().Any(), "Comparison rows " + id);
        if (id == "source") Check(report is { Source: true, Added: "+3", Removed: "−1" }, "Native line stats");
    }
    void ShowComparison(Comparison comparison)
    {
        var loading = viewer.Display(comparison, viewer.BeginLoading());
        while (!loading.IsCompleted) { Pump(); Thread.Sleep(1); }
        loading.GetAwaiter().GetResult();
        Pump();
    }
    ShowComparison(new Comparison("a.txt", "a", "b", Textra.Engine.Diff.Page("a", "a", "b", ".", false, code: true, studio: true)));
    Check(report is { Source: true, Added: "+1", Removed: "−1", Items.Length: 4 }, "Text file comparison");
    ShowComparison(new Comparison("a.md", "", "<<<<<<< HEAD\nmine\n=======\ntheirs\n>>>>>>> branch", "", true));
    Check(report is { Items.Length: 0 } && native.Control.GetVisualDescendants().OfType<SelectableTextBlock>()
        .SelectMany(t => t.Inlines!.OfType<Avalonia.Controls.Documents.Run>()).Any(run => run.Text == "theirs"), "Unresolved conflict preview");
    var working = "New\n\nKeep\n\nAnother change\n";
    var saved = "Old\n\nKeep\n\nOriginal\n";
    var dialog = new ChangesWindow("Changes", "Test", "Files",
        [new ChangedFile('M', "example.md", "Example", "Group")],
        _ => Task.FromResult((saved, working)), Environment.CurrentDirectory)
    {
        Discard = (_, snapshot, part) =>
        {
            Check(snapshot == working, "Discard snapshot");
            working = part?.Revert(working) ?? saved;
            return Task.FromResult(working != saved);
        }
    };
    dialog.Show();
    void WaitUntil(Func<bool> ready)
    {
        for (int i = 0; i < 250 && !ready(); i++) { Pump(); dialog.UpdateLayout(); Thread.Sleep(8); }
        Check(ready(), "Comparison action ready");
    }
    Button? ActionButton(string name) => dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == name);
    void ConfirmDiscard(string name)
    {
        WaitUntil(() => ActionButton(name) != null);
        ActionButton(name)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        var accept = dialog.OwnedWindows.Single().GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Accept");
        accept.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
    }
    ConfirmDiscard("DiscardDiffHunk");
    WaitUntil(() => working.StartsWith("Old"));
    Check(working.Contains("Another change"), "Visual hunk revert only affects its own paragraph");
    ConfirmDiscard("DiscardDiffFile");
    WaitUntil(() => !dialog.IsVisible);
    Check(working == saved, "Discard last file closes the window");
    Console.WriteLine("Passed native comparison checks.");
    return;
}
if (args.Contains("--source"))
{
    NativeVirtualizationChecks.RunEditorLifecycleChecks(Check, Pump);
    Console.WriteLine("Passed native source Vim, editing and editor lifecycle checks.");
    return;
}
ProblemChecks.Run(owner, Check, Pump);
RecoveryChecks.Run(Check);
NativeParityChecks.Run(Check, Pump);
NativeEditorChecks.Run(Check, Pump);
NativeVirtualizationChecks.Run(Check, Pump);
var browser = new TestDiffView();
var diff = new DiffControls(browser);
root.Children.Add(diff);
var firstRequest = diff.BeginLoading();
var page = new Comparison("topic.md", "", "text", "");
diff.Display(page, firstRequest).GetAwaiter().GetResult();
var latest = diff.BeginLoading();
diff.Display(page, latest).GetAwaiter().GetResult();
Check(browser.Request == latest, "Identify the selected comparison");
browser.Report(firstRequest);
Check(!browser.Control.IsVisible && diff.GetVisualDescendants().OfType<PathIcon>().Any(i => i.IsEffectivelyVisible),
    "Stale comparisons leave the loading indicator visible");
browser.Report(latest);
Pump();
var segments = diff.GetVisualDescendants().OfType<Button>().ToArray();
Check(browser.Control.IsVisible && segments.Count(b => b.IsVisible) == 7 && segments.All(b => b.Content is PathIcon)
    && !segments[0].IsEnabled && segments[2].Classes.Contains("format-active"), "Diff icon groups and state");
Check(diff.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text)
    .Take(3).SequenceEqual(["2 changes", "+3", "-1"]), "Diff summary order");
var imageRequest = diff.BeginLoading();
browser.Report(imageRequest, true);
Check(browser.Control.IsVisible && !diff.GetVisualDescendants().OfType<Button>().Any(), "Image and empty comparisons");
root.Children.Remove(diff);
var original = new PathIcon { Data = Geometry.Parse("M0,0 L10,10") };
var command = new Button { Content = original, IsEnabled = false };
Avalonia.Automation.AutomationProperties.SetName(command, "Internal note");
var entry = EditorControls.OverflowItem(command);
Check(entry.Icon is PathIcon copy && copy != original && copy.Data == original.Data &&
    !entry.IsEnabled && Equals(entry.Header, "Internal note"), "Overflow icon and command state");
Check(EditorControls.OverflowItem(new Button { Content = new TextBlock() }).Icon is TextBlock { Text: "¶" },
    "Paragraph overflow icon");
var menu = EditorControls.ToolbarMenu();
menu.Items.Add(entry);
menu.ShowAt(tool);
Pump();
Check(menu.IsOpen && menu.Target == tool && menu.Placement == PlacementMode.BottomEdgeAlignedLeft,
    "Toolbar menu opens below its button");
menu.Hide();
Pump();
var fields = new StackPanel();
var date = new DateBox("13/03/2026", "dd/MM/yyyy", "Date");
fields.Children.Add(new TextBox { Text = "Test" });
fields.Children.Add(new ComboBox { ItemsSource = new[] { "Test" }, SelectedIndex = 0 });
fields.Children.Add(new NumericUpDown { Value = 1 });
fields.Children.Add(date);
var form = new Window { Content = fields, Width = 480, Height = 750 };
form.Show();
Pump();
date.IsDropDownOpen = true;
Pump();
var datePopup = date.GetVisualDescendants().OfType<Popup>().Single();
var calendar = datePopup.Child!.GetSelfAndVisualDescendants().OfType<Calendar>().Single();
foreach (var theme in Themes.All)
{
    Themes.Apply(app, theme.Id);
    Pump();
    foreach (var field in fields.Children.Cast<Avalonia.Controls.Primitives.TemplatedControl>())
    {
        Check(field.Background == app.Resources[theme.Dark ? "Raised" : "Panel"] &&
            field.BorderBrush == app.Resources["PanelEdge"], theme.Id + " field " + field.GetType().Name);
    }
    var days = calendar.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "BackgroundLayer");
    Check(calendar.Background == app.Resources["Raised"] && days.Background == app.Resources["Panel"] &&
        calendar.FontSize == 14, theme.Id + " calendar popup");
    Check(date.Bounds.Height == fields.Children[0].Bounds.Height, theme.Id + " date field height");
    foreach (var button in new Button[] { tool, activity, filter })
    {
        var face = button.GetVisualDescendants().OfType<ContentPresenter>().First();
        Check(face.Background == app.Resources["SelectedTool"], theme.Id + " selected " + button.Classes);
        Check(face.BorderBrush == app.Resources["SelectedToolEdge"], theme.Id + " selected outline");
    }
    Check(primary.Background == app.Resources["Accent"], theme.Id + " primary accent");
    Check(primary.Background is ISolidColorBrush bg && bg.Color == (theme.Dark ? Colors.White : Colors.Black) &&
        primary.Foreground is ISolidColorBrush fg && fg.Color == (theme.Dark ? Colors.Black : Colors.White),
        theme.Id + " monochrome accent and contrasting primary label");
    Check(secondary.Background == app.Resources["ButtonBackground"] &&
        secondary.Foreground == app.Resources["ButtonForeground"], theme.Id + " neutral button");
    var row = rowDivider.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Divider");
    Check(row.Height == 1 && row.Background == app.Resources["PanelEdge"], theme.Id + " row divider");
    var line = divider.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Divider");
    Check(line.Width == 1 && line.Background == app.Resources["PanelEdge"], theme.Id + " pane divider");
    tool.Focus();
    var card = new Border { Classes = { "floating-card" }, Width = 200, Height = 100 };
    var hints = BrowserPopup.Create(owner, card);
    hints.Open();
    Pump();
    Check(hints.IsOpen && !hints.IsHitTestVisible && !hints.TakesFocusFromNativeControl && tool.IsFocused,
        theme.Id + " passive popup focus");
    Check(card.BoxShadow.Count > 0 && card.Margin.Left > 0 && card.BorderBrush == app.Resources["PopupEdge"],
        theme.Id + " popup shadow and outline");
    hints.Close();
    Check(!root.Children.OfType<Popup>().Any(), "Hint cleanup");
}
form.Close();
foreach (var icon in new[] { "FitWidth", "Topics", "Left", "Right", "Plus", "Minus" })
    Check(Ui.Icon(icon).Bounds.Width > 0, "PDF toolbar icon " + icon);
var file = new Button { Classes = { "row", "compact", "changeFile" } };
var actions = new StackPanel { Classes = { "change-actions" } };
root.Children.Add(new DockPanel { Classes = { "change-line" }, Children = { actions, file } });
Pump();
Check(actions.Opacity == 0 && !actions.IsHitTestVisible && file.BorderThickness == new Thickness(0), "Compact change rows");
file.Focus();
Pump();
Check(actions.Opacity == 1 && actions.IsHitTestVisible, "Keyboard access to change actions");
foreach (var stagedGroup in new[] { false, true })
{
    int discards = 0, stages = 0;
    var groupRow = GitWorkspace.ChangeGroupRow("Chapter", 7, stagedGroup, () => stages++, () => discards++);
    var groupBar = (StackPanel)groupRow.Children[0];
    var discardButton = (Button)groupBar.Children[0];
    var discardEntry = groupRow.ContextMenu!.Items.OfType<MenuItem>().Last();
    Check(groupBar.Classes.Contains("change-actions") && Equals(ToolTip.GetTip(discardButton), discardEntry.Header)
        && discardEntry.Header!.ToString()!.Contains("Chapter (7)"), "Group discard scope and count");
    discardButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    discardEntry.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
    Check(discards == 2 && stages == 0, "Group discard button and context menu");
}
var selection = new GitWorkspace.ChangeSelection<int>();
var files = Enumerable.Range(0, 5).Select(_ => new Button()).ToArray();
for (int i = 0; i < files.Length; i++) selection.Add(i, files[i]);
selection.Select(3, KeyModifiers.Control);
selection.Select(1, KeyModifiers.Shift);
Check(selection.Targets(1, files[1]).SequenceEqual([1, 2, 3]), "Reverse range selection");
selection.Select(2, KeyModifiers.Control);
Check(selection.Targets(3, files[3]).SequenceEqual([1, 3]), "Toggle a single file");
Check(selection.Targets(0, files[0]).SequenceEqual([0]), "Unselected row actions stay scoped to the file");
selection.Select(4, KeyModifiers.None);
Check(selection.Targets(4, files[4]).SequenceEqual([4]), "Plain click clears a range");
selection.Select(0, KeyModifiers.Shift);
files[2].IsVisible = false;
selection.ClearHidden();
Check(selection.Targets(0, files[0]).SequenceEqual([0, 1, 3, 4]), "Collapsed changes leave batch actions");
files[2].IsVisible = true;
Check(!files[2].Classes.Contains("picked"), "Reopening a folder does not restore hidden selections");
var branch = ProjectSidebar.Row("Branch", "develop", "", open: () => { });
var commit = ProjectSidebar.Row("History", "Update", "");
root.Children.Add(new StackPanel { Name = "Work", Children = { branch, commit } });
Pump();
Check(branch is Button { BorderThickness.Left: 0 } && commit is Border { BorderThickness.Left: 0 },
    "Flat branch and history rows");
// Typst uses a reflected baseline matrix and shared symbol outlines for text.
using (var glyphPage = TypstPage.Read("""
    <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 100 120">
      <g transform="matrix(1 0 0 -1 10 60)"><use xlink:href="#letter" x="5" y="0" fill="#ff0000"/></g>
      <defs><symbol id="letter" overflow="visible"><path d="M0 0h10v20h-10Z"/></symbol></defs>
    </svg>
    """u8.ToArray()))
using (var surface = new SkiaSharp.SKBitmap(100,120))
using (var canvas = new SkiaSharp.SKCanvas(surface))
{
    canvas.Clear(SkiaSharp.SKColors.White);
    canvas.DrawPicture(glyphPage);
    Check(surface.GetPixel(20,50) == SkiaSharp.SKColors.Red && surface.GetPixel(20,70) == SkiaSharp.SKColors.White,
        "Native preview renders translated and reflected Typst glyphs");
    using var complex = TypstPage.Read("""<svg xmlns="http://www.w3.org/2000/svg" width="100" height="120" viewBox="0 0 100 120"><circle cx="50" cy="50" r="20" fill="#0000ff"/></svg>"""u8.ToArray());
    canvas.DrawPicture(complex);
    Check(surface.GetPixel(50,50) == SkiaSharp.SKColors.Blue, "Other SVG primitives render through Svg.Skia");
}
int builds = 0, displays = 0;
PdfPreview preview = null!;
preview = new PdfPreview(() =>
{
    builds++;
    preview.Prepare(() => { displays++; return Task.CompletedTask; });
    return Task.CompletedTask;
}, () => Task.CompletedTask);
preview.Generate().GetAwaiter().GetResult();
Check(builds == 1 && displays == 0 && preview.View == null, "Preparing pages keeps WebView2 lazy");
preview.DisplayOrGenerate().GetAwaiter().GetResult();
Check(builds == 1 && displays == 1, "Reuse prepared pages");
preview.Generate().GetAwaiter().GetResult();
preview.Changed();
preview.DisplayOrGenerate().GetAwaiter().GetResult();
Check(builds == 3 && displays == 1, "Edits invalidate prepared pages");
preview.Reset();
preview.Dispose();
var webPreview = new WebPreview(new Grid(), _ => { }, () => Task.CompletedTask);
webPreview.Invalidate();
webPreview.Dispose();
var accentMatch = CommandPaletteController.Match("Configuración de Archivos", "config arc");
Check(accentMatch != null && accentMatch.Value.Points > 0 && accentMatch.Value.Letters.Count == 9,
    "Command palette accent-insensitive fuzzy match");
var directMatch = CommandPaletteController.Match("Main window", "window");
var fuzzyMatch = CommandPaletteController.Match("Main window", "mnwin");
Check(directMatch != null && fuzzyMatch != null && directMatch.Value.Points > fuzzyMatch.Value.Points,
    "Command palette direct match outranks fuzzy match");
Check(CommandPaletteController.Match("Main window", "zzz") == null,
    "Command palette rejects missing subsequence");
var thumbFile = Path.Combine(Path.GetTempPath(), $"ms-thumb-test-{Guid.NewGuid():N}.png");
try
{
    // Minimal valid 1x1 PNG
    File.WriteAllBytes(thumbFile, Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
    var bmp1 = ThumbnailCache.GetOrDecode(thumbFile, 64);
    var bmp2 = ThumbnailCache.GetOrDecode(thumbFile, 64);
    Check(bmp1 != null && ReferenceEquals(bmp1, bmp2), "ThumbnailCache reuses cached bitmap");
    File.SetLastWriteTimeUtc(thumbFile, DateTime.UtcNow.AddSeconds(5));
    var bmp3 = ThumbnailCache.GetOrDecode(thumbFile, 64);
    Check(bmp3 != null && !ReferenceEquals(bmp1, bmp3), "ThumbnailCache invalidates on file mtime change");
    ThumbnailCache.Clear();
}
finally
{
    if (File.Exists(thumbFile)) File.Delete(thumbFile);
}
Console.WriteLine("Change row focus and PDF cache checks passed.");
var input = new TextBox();
var popup = BrowserPopup.Create(owner, input, interactive: true);
popup.Open();
Pump();
Check(popup.IsLightDismissEnabled && popup.TakesFocusFromNativeControl && input.Focus(), "Interactive popup focus");
owner.Close();
Pump();
Check(!popup.IsOpen && !root.Children.OfType<Popup>().Any(), "Owner cleanup");
Console.WriteLine($"Passed popup and button checks across {Themes.All.Count} themes.");

sealed class StyleTestApp : App
{
    public override void OnFrameworkInitializationCompleted() { }
}

sealed class TestDiffView : IDiffView
{
    public Control Control { get; } = new Border();
    public int Request;
    public event Action<DiffState>? Message;
    public Task Display(Comparison page, int request) { Request = request; return Task.CompletedTask; }
    public Task Command(string id) => Task.CompletedTask;
    public void Report(int request, bool empty = false)
    {
        string[] ids = ["previous", "next", "rendered", "source", "only-changes", "whole-topic"];
        Message?.Invoke(new DiffState(empty ? [] : ids.Select(id =>
            new DiffItem(id, id, null, id == "rendered", id == "previous")).ToArray(), "2 changes", "+3", "-1", request));
    }
}

sealed class RepositoryResponses : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri!.Host == "github.com")
        {
            var response = request.RequestUri.AbsolutePath switch
            {
                "/login/device/code" => """{"device_code":"test","user_code":"ABCD-1234","interval":1,"expires_in":30}""",
                "/login/oauth/access_token" => """{"access_token":"fixture"}""",
                _ => throw new InvalidOperationException("Unexpected device flow endpoint")
            };
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(response) });
        }
        if (request.Headers.Authorization?.Parameter != "fixture") throw new InvalidOperationException("Missing API authorization");
        var json = request.RequestUri!.Host switch
        {
            "api.github.com" => """[{"name":"Sample","full_name":"team/Sample","clone_url":"https://github.com/team/Sample.git","owner":{"avatar_url":"https://avatars.githubusercontent.com/u/123"}}]""",
            "gitlab.com" => """[{"name":"Sample","path_with_namespace":"team/Sample","http_url_to_repo":"https://gitlab.com/team/Sample.git","avatar_url":"https://gitlab.com/avatar.png"}]""",
            _ => throw new InvalidOperationException("Unexpected API host")
        };
        return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
    }
}
