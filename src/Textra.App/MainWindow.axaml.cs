using System.Globalization;
using System.Text.Json;
using Avalonia;
using Textra.App.Theme;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

public sealed class TopicNode : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public required string RelativePath { get; init; }
    public required string Title { get; set; }
    public string? Status { get; set; }
    public bool Hidden { get; set; }

    /// <summary>Not published in the manual open: its conditions (or a parent's) are not active in it.</summary>
    public bool Excluded { get; set; }

    /// <summary>The shared chapter (shared/&lt;name&gt;/) the topic belongs to, or null.</summary>
    public string? SharedChapter { get; set; }
    /// <summary>The kind of change to the topic since the last commit (M, A or D); for a folder, that of what is inside it.</summary>
    public char? Change { get; set; }
    /// <summary>Whether the change is in some topic inside rather than in this one.</summary>
    public bool ChangeInside { get; set; }
    public bool Changed => Change != null;
    public bool IsModified => Change == 'M';
    public bool IsAdded => Change == 'A';
    public bool IsDeleted => Change == 'D';
    /// <summary>The letter on the right; a folder with changes inside gets a dot, as in VS Code.</summary>
    public string Marker => Change == null ? "" : ChangeInside ? "●" : Change.ToString()!;
    public required Geometry Icon { get; set; }
    public List<TopicNode> Children { get; } = [];
    /// <summary>Depth in the tree: one vertical guide per indent level.</summary>
    public int Level { get; init; }
    public IEnumerable<int> Guides => Enumerable.Range(0, Level);
    // a topic without children starts 16 earlier (its arrow does not reserve the whole gap): the guides shift by the same
    public Avalonia.Thickness GuidesMargin => new(-Level * Indent - FromGuide + (Children.Count == 0 ? Indent : 0), -8, 0, -8);
    /// <summary>Indent per tree level and distance from the guide to the text (the Fluent theme's).</summary>
    public const double Indent = 16, FromGuide = 18;
    public bool Approved => Status == Statuses.Approved;
    public bool InReview => Status == Statuses.Review;
    public bool WithStatus => !string.IsNullOrEmpty(Status);
    public double Opacity => Hidden || Excluded ? 0.55 : 1;
    public override string ToString() => Title;

    /// <summary>Same place in the tree: takes the other node's state and tells the view, without rebuilding the tree.</summary>
    public void Update(TopicNode from)
    {
        (Title, Status, Hidden, Excluded, SharedChapter, Change, ChangeInside, Icon) =
            (from.Title, from.Status, from.Hidden, from.Excluded, from.SharedChapter, from.Change, from.ChangeInside, from.Icon);
        PropertyChanged?.Invoke(this, new(string.Empty));
    }
    public string Detail => string.Join(" · ", new[]
    {
        Title,
        Status switch
        {
            Statuses.Draft => L.T("TopicNode_Draft"),
            Statuses.Review => L.T("TopicNode_InReview"),
            Statuses.Approved => L.T("TopicNode_Approved"),
            _ => L.T("TopicNode_NoStatus"),
        },
        Hidden ? L.T("TopicNode_Hidden") : null,
                Excluded ? L.T("TopicNode_Excluded") : null,
                SharedChapter != null ? L.F("TopicNode_SharedChapter", SharedChapter) : null,
        Change switch
        {
            null => null,
            _ when ChangeInside => L.T("TopicNode_ChangesInside"),
            'A' => L.T("TopicNode_AddedSinceCommit"),
            'D' => L.T("TopicNode_DeletedSinceCommit"),
            _ => L.T("TopicNode_ModifiedSinceCommit"),
        },
    }.Where(p => p != null));
}

/// <summary>The main window. Each part is in its own file.</summary>
public partial class MainWindow : Window
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetCapture")] private static extern nint SetCapture(nint window);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "ReleaseCapture")] private static extern bool ReleaseCapture();

    // Synthetic drags must never take or release the desktop's Win32 mouse capture.
    internal void CaptureMouse(nint handle)
    {
        if (OperatingSystem.IsWindows() && Automation == null) SetCapture(handle);
    }

    internal void ReleaseMouse()
    {
        if (OperatingSystem.IsWindows() && Automation == null) ReleaseCapture();
    }

    internal const string Shared = TopicDocument.Shared;

    private readonly Settings _settings;
    internal Settings CurrentSettings => _settings;
    private readonly string[] _args;

    internal IEditorHost ActiveEditor { get; set; }   // the one of the active editor group
    internal readonly WebPreview HelpPanel;
    internal readonly PreviewScroll PreviewSync;
    internal IHelpBrowser HelpBrowser => HelpPanel.View;
    internal readonly PdfPreview PdfPanel;
    internal IPdfView? PdfView => PdfPanel.View;
    internal readonly TaskCompletionSource EditorReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal bool ClosingWindow { get; private set; }

    internal DocumentSession Session { get; }
    internal WindowCommands Actions { get; }
    internal AccountController Account { get; }
    internal GitWorkspace Repository { get; }
    internal EditorGroups TabGroups { get; }
    internal SettingsDialog Preferences { get; }
    internal ProjectSidebar Navigation { get; }
    internal ProblemsController Diagnostics { get; }
    internal EditorTools Tools { get; }
    internal CommandPaletteController Palette { get; }
    internal PaneController Panes { get; }
    internal UpdateController Updates { get; }

    public MainWindow() : this(new Settings(), []) { }

    public MainWindow(Settings settings, string[] args)
    {
        _settings = settings;
        _args = args;
        ActiveEditor = new EditorHost();
        Session = new(this);
        Actions = new(this);
        Account = new(this);
        Repository = new(this);
        TabGroups = new(this);
        Preferences = new(this);
        Navigation = new(this);
        Diagnostics = new(this);
        Tools = new(this);
        Palette = new(this);
        Panes = new(this);
        Updates = new(this);
        AvaloniaXamlLoader.Load(this);
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            C<Popup>("Notice").Close();
        };
        Deactivated += (_, _) => C<Popup>("Notice").Close();
        Closed += (_, _) => _noticeTimer.Stop();
        // git talks to the server with the account's token, the same one the app uses for GitLab's API
        Engine.Git.Tokens = settings.GitCredential;
        PdfPanel = new PdfPreview(GeneratePdfOnce, PreparePdf);
        Closed += (_, _) => PdfPanel.Reset();
        Tools.SetupWorkspace();
        Actions.PrepareCommands();
        HelpPanel = new WebPreview(C<Panel>("WebSlot"), ReceiveFromPreview, FollowCursor);
        PreviewSync = new PreviewScroll(_settings, () => ActiveEditor, () => HelpPanel.Existing, PdfShows,
            line => { if (Session.TopicPath != null) PdfPanel.Follow(Session.TopicPath, line ?? Session.CursorLine); });
        PrepareWindow();
        if (_args.Length == 0 || _args[0].StartsWith("--"))
        {
            C<Grid>("Workspace").IsVisible = false;
            Width = 940;
            Height = 680;
        }
        Navigation.PrepareTree();
        Navigation.PreparePanels();
        Navigation.PrepareAssistants();
        Diagnostics.PrepareProblems();

        TabGroups.PrepareGroups();
        TabGroups.PrepareDrag(this);

        if (settings.PdfPreviewSelected == true)
        {
            C<RadioButton>("PdfTab").IsChecked = true;
            ChangePreview();
        }
        C<RadioButton>("WebTab").IsCheckedChanged += (_, _) => ChangePreview();
        C<Avalonia.Controls.Primitives.ToggleButton>("SitePreview").IsCheckedChanged += (_, _) => { HelpPanel.Invalidate(); _ = Try(RefreshPreview); };
        // with a narrow preview, its header buttons show only their icon (the name stays in the tooltip)
        SizeChanged += (_, _) => AdaptWorkspace();
        C<DockPanel>("PreviewArea").SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= 460;
            C<TextBlock>("SitePreviewText").IsVisible = wide;
            C<TextBlock>("PreviewFollowText").IsVisible = wide;
        };
        C<Button>("PdfButton").Click += async (_, _) => await Try(GeneratePdf);
        var follow = C<Avalonia.Controls.Primitives.ToggleButton>("PreviewFollow");
        follow.IsChecked = _settings.PreviewFollows;
        follow.IsCheckedChanged += (_, _) =>
        {
            _settings.PreviewFollows = follow.IsChecked == true;
            _settings.Save();
            if (_settings.PreviewFollows) _ = Try(FollowCursor);
        };

        Updates.PrepareVersionNotice();
        Repository.PrepareGitWarning();
        // the sizes are saved when a splitter is released, not only on closing
        foreach (var name in new[] { "SideSplitter", "PreviewSplitter", "ProblemsSplitter" })
        {
            var d = C<GridSplitter>(name);
            // Keep a physical splitter drag active while crossing the document.
            d.DragStarted += (_, _) => { if (TryGetPlatformHandle()?.Handle is { } h) CaptureMouse(h); };
            d.DragCompleted += (_, _) => ReleaseMouse();
        }
        // the size is saved as soon as it changes (dragging a splitter), not only on closing
        var save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        save.Tick += (_, _) => { save.Stop(); SaveLayout(); };
        Closed += (_, _) =>
        {
            save.Stop();
            Navigation.Dispose();
            Repository.Dispose();
            TabGroups.Dispose();
            HelpPanel.Dispose();
            PdfPanel.Dispose();
        };
        void OnChange(AvaloniaObject o, AvaloniaProperty p) => o.PropertyChanged += (_, e) =>
        {
            if (e.Property == p && !_applyingLayout) { save.Stop(); save.Start(); }
        };
        OnChange(C<Grid>("Center").RowDefinitions[3], RowDefinition.HeightProperty);
        OnChange(C<Grid>("Body").ColumnDefinitions[1], ColumnDefinition.WidthProperty);
        OnChange(C<Grid>("Body").ColumnDefinitions[5], ColumnDefinition.WidthProperty);
        Opened += async (_, _) => { Register("window opened"); await Try(Start); _ = Updates.CheckOnLaunch(); _ = Try(Repository.CheckGit); };
        var flushingClose = false;
        Closing += async (_, e) =>
        {
            SaveLayout();
            if (ClosingWindow)
            {
                try { if (Directory.Exists(HelpPanel.PreviewSite)) Directory.Delete(HelpPanel.PreviewSite, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return;
            }
            e.Cancel = true;
            if (flushingClose) return;
            flushingClose = true;
            try
            {
                await Session.Flush(requireEditor: true);
                await TabGroups.FlushInactive();
            }
            catch (Exception error)
            {
                Register("close: " + error);
                await Dialogs.Warn(this, L.T("Recovery_SaveFailed"), error.Message);
                return;
            }
            finally { flushingClose = false; }
            ClosingWindow = true;
            // floating windows close with the main one: the groups stay saved as they were
            TabGroups.StopSavingLayout();
            Close();
        };
        ActualThemeVariantChanged += async (_, _) => await ApplyColors();
    }

    private static readonly object LogGate = new();
    private static string? _logFolderReady;

    internal static void Register(string text)
    {
        try
        {
            var folder = Settings.Folder;
            lock (LogGate)
            {
                if (_logFolderReady != folder)
                {
                    Directory.CreateDirectory(folder);
                    _logFolderReady = folder;
                }
                File.AppendAllText(Path.Combine(folder, "app.log"), $"{DateTime.Now:s} {text}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
    }

    internal T C<T>(string name) where T : Control => this.FindControl<T>(name)!;

    internal OverlaySurface? ActiveSurface { get; set; }
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    internal void Report(string text)
    {
        Tools.Log(text);
        C<TextBlock>("StatusText").Text = text;
        if (!IsVisible) return;
        if (C<ContentControl>("StartHost").Content is StartScreen start)
        {
            if (start.Running) start.Progress(text);
            return;
        }
        _noticeTimer.Stop();
        C<TextBlock>("NoticeText").Text = text;
        C<Popup>("Notice").IsOpen = !string.IsNullOrWhiteSpace(text);
        if (C<Popup>("Notice").IsOpen) _noticeTimer.Start();
    }

    internal async Task Try(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e)
        {
            Register("error: " + e);
            Report(e.Message.Split('\n')[0]);
            Automation?.ReportError(L.T("Shell_Application"), e.Message);
            await Dialogs.Warn(this, L.T("Shell_CouldNotComplete"), e.Message);
        }
    }

    // ---------------------------------------------------------------- project and manual

    private async Task Start()
    {
        ActiveEditor.Start();
        var folder = _args.Length > 0 && !_args[0].StartsWith("--") ? _args[0] : null;
        async Task ConfigureWhenReady()
        {
            if (await Task.WhenAny(EditorReady.Task, Task.Delay(TimeSpan.FromSeconds(30))) != EditorReady.Task)
                throw new InvalidOperationException(L.T("Shell_EditorDidNotStart"));
            await ConfigureEditor(initial: true);
            await ApplyColors();
        }

        if (folder != null && Project.Search(folder) is { } root)
            await Session.OpenProject(root, editorSetup: ConfigureWhenReady());
        else
        {
            await ConfigureWhenReady();
            await Repository.ShowStartScreen();
        }
        Ready = true;
        // the first time, the guide to how work is done; under automation only if asked for
        if (Session.ActiveProject != null && !_settings.GuideSeen && (Automation == null || Environment.GetEnvironmentVariable("TEXTRA_GUIDE") == "1"))
        {
            _settings.GuideSeen = true;
            _settings.Save();
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = Workflow.Display(this, firstTime: true));
        }
        _ = Account.LoadAccount();

    }

    internal async void Receive(Group leaf, EditorMessage incoming)
    {
        await Try(async () =>
        {
            var (type, r) = incoming;
            string? body = null;
            if (type == "draft")
            {
                var topic = incoming.Text("topic");
                if (Session.ActiveManual != null && topic == (leaf == TabGroups.Current ? Session.TopicPath : leaf.Topic))
                    Session.Checkpoint(topic, incoming.Text("markdown"), leaf == TabGroups.Current ? Session.SavedBody : leaf.Body);
                return;
            }
            if (type is "change" or "patch")
            {
                body = leaf.Replica.Apply(incoming);
                if (body == null) return;
                type = "change";
            }
            if (type == "ready")
            {
                leaf.Ready.TrySetResult();
                if (leaf == TabGroups.FirstGroup) EditorReady.TrySetResult();
                return;
            }
            if (type is "tools" or "toolState" or "topicInfo")
            {
                leaf.Controls.Update(type, r);
                return;
            }
            if (type == "leaderHints")
            {
                if (leaf == TabGroups.Current) Panes.EditorHints(incoming.Text("prefix"), r.GetProperty("visible").GetBoolean());
                return;
            }
            if (leaf != TabGroups.Current)
            {
                // from an inactive group only its pending save and a click, which activates it, count
                if (type == "change") { TabGroups.SaveInactive(leaf, incoming.Text("topic"), body!); return; }
                if (type is "cursor" or "mode" or "scroll") return;
                await TabGroups.Activate(leaf);
            }
            switch (type)
            {
                case "focus": Navigation.RestoreOpenTopic(); break;
                case "change":
                    Location(incoming.Number("line"));
                    await Session.Save(incoming.Text("topic"), body!, automatic: true);
                    await FollowCursor();
                    break;
                case "scroll":
                    await PreviewSync.FromEditor(r);
                    break;
                case "cursor":
                    Location(incoming.Number("line"));
                    if (r.TryGetProperty("mode", out _)) RenderMode(incoming.Text("mode"), incoming.Text("vim"));
                    await FollowCursor();
                    break;
                case "mode":
                    RenderMode(incoming.Text("mode"), incoming.Text("vim"));
                    _settings.SourceMode = incoming.Text("mode") == "source";
                    _settings.Save();
                    break;
                case "save": await Session.Flush(); break;
                case "paste": await Tools.PasteImage(Convert.FromBase64String(incoming.Text("data"))); break;
                case "open": await OpenLink(incoming.Text("target")); break;
                case "properties": if (incoming.Text("topic") == Session.TopicPath) await SaveDetails(r.GetProperty("properties")); break;
                case "shortcut":
                    if (incoming.Text("id") is "problem.next" or "problem.previous")
                    {
                        var lines = Diagnostics.Items.Where(p => p.Topic == Session.TopicPath && p.Line >= 0 &&
                            ((int)p.Severity <= _settings.Diagnostics || p.Kind == ProblemKinds.Spelling))
                            .Select(p => p.Line).Distinct().Order().ToArray();
                        if (lines.Length == 0) break;
                        var line = incoming.Text("id") == "problem.next" ? lines.FirstOrDefault(l => l > Session.CursorLine, lines[0])
                            : lines.LastOrDefault(l => l < Session.CursorLine, lines[^1]);
                        await leaf.Editor.GoToLine(line);
                    }
                    else await Actions.Execute(incoming.Text("id"));
                    break;
                case "command": await Tools.EditorCommand(incoming.Text("name"), incoming.Text("target")); break;
                case "copy": await CopyText(incoming.Text("text")); break;
                case "fix": await Diagnostics.FixFromEditor(incoming.Number("problem"), incoming.Text("fix")); break;
            }
        });
    }

    private string PreviewStyle => (_settings.DarkPreview == "follow" ? Themes.Web.PageStyle() : "") + Themes.SelectionStyle;

    private async void ReceiveFromPreview(PreviewMessage message)
    {
        await Try(async () =>
        {
            switch (message)
            {
                case HelpLink link: await OpenLink(link.Target); break;
                case HelpReady: await Panes.ConfigurePreviewKeys(HelpBrowser); await FollowCursor(); break;
                case PreviewFocus focus: Panes.PreviewFocus(focus.Escape); break;
                case HelpScroll scroll: await PreviewSync.FromPreview(scroll); break;
                case HelpLine line: await ActiveEditor.GoToLine(line.Line, true); break;
            }
        });
    }

    private async Task OpenLink(string target)
    {
        if (Session.TopicPath == null || Paths.IsExternal(target) || Session.TopicPath.StartsWith(Shared)) return;
        var parts = target.Split('#');
        var path = parts[0].Length == 0 ? Session.TopicPath : Paths.Resolve(Session.TopicPath, Uri.UnescapeDataString(parts[0]));
        if (parts.Length > 1 && Session.ActiveManual!.Figures.FirstOrDefault(f => f.Anchor == parts[1]) is { } anchor)
        {
            await Session.OpenTopic(anchor.Page);
            await ActiveEditor.GoToText(Path.GetFileName(anchor.Image));
        }
        else if (Session.ActiveManual!.Topic(path) != null) await Session.OpenTopic(path);
        else if (Session.ActiveManual.ReferencedFigure(Session.TopicPath, target) is { } f)
        {
            await Session.OpenTopic(f.Page);
            await ActiveEditor.GoToText(Path.GetFileName(f.Image));
        }
    }

    private async Task SaveDetails(JsonElement record)
    {
        if (Session.TopicPath == null || Session.TopicPath.StartsWith(Shared)) return;
        var topic = Session.TopicPath;
        var project = Session.ActiveProject;
        await Session.Flush();
        if (project == Session.ActiveProject && Session.TopicPath == topic && Session.Documents.WriteProperties(topic, record)) await Session.Refresh();
    }

    // ---------------------------------------------------------------- preview

    internal Task RefreshPreview() => RefreshPreview(atTop: false);

    internal Task RefreshPreview(bool atTop)
    {
        if (Session.ActiveManual == null || Session.TopicPath == null || !PreviewVisible || PdfShows())
        {
            HelpPanel.Invalidate();
            return Task.CompletedTask;
        }
        var shared = Session.TopicPath.StartsWith(Shared);
        var site = C<Avalonia.Controls.Primitives.ToggleButton>("SitePreview").IsChecked == true &&
            !shared && Session.ActiveManual.Page(Session.TopicPath) != null ? Session.ActiveManual.Topic(Session.TopicPath) : null;
        return HelpPanel.Render(Session.ActiveManual, Session.TopicPath, shared, site, DarkPreview, PreviewStyle, Automation, atTop);
    }

    private Task FollowCursor() => PreviewSync.Refresh();

    internal int PdfPage => PdfPanel.Page;

    private void ChangePreview()
    {
        var web = C<RadioButton>("WebTab").IsChecked == true;
        _settings.PdfPreviewSelected = !web;
        if (!web) HelpPanel.Dispose();
        if (PdfPanel.View is NativePdfView pdf) pdf.SetActive(!web && PreviewVisible);
        C<Panel>("WebSlot").IsVisible = web;
        C<Panel>("PdfSlot").IsVisible = !web;
        C<Button>("PdfButton").IsVisible = !web;
        C<Button>("PreviewBack").IsVisible = web;
        C<Button>("PreviewForward").IsVisible = web;
        C<Avalonia.Controls.Primitives.ToggleButton>("SitePreview").IsVisible = web;
        if (web) { if (HelpPanel.Page == null) _ = Try(RefreshPreview); return; }
        if (PdfPanel.Running) return;
        if (!PdfPanel.Loaded || PdfPanel.Stale) _ = Try(UpdatePdf);
        else PreviewSync.FollowPdf();
    }

    internal void PdfChanged() => PdfPanel.Changed();

    internal bool PreviewVisible => _settings.ShowPreview && (!_compact || _forcePreview);
    // WebTab raises its change event before the radio group finishes unchecking PdfTab.
    internal bool PdfShows() => PreviewVisible && C<RadioButton>("WebTab").IsChecked != true;

    private Task UpdatePdf() => PdfShows() && Session.ActiveManual != null
        ? PdfPanel.DisplayOrGenerate() : Task.CompletedTask;

    private async Task PreparePdf()
    {
        if (Session.ActiveManual == null || !IsVisible) return;
        if (PdfShows()) await Try(PdfPanel.Generate);
    }

    internal async Task GeneratePdf()
    {
        if (Session.ActiveManual == null) return;
        await Session.Flush();
        var wasVisible = PdfShows();
        C<RadioButton>("PdfTab").IsChecked = true;
        if (!PreviewVisible) TogglePanel("preview");
        if (wasVisible || !PdfPanel.Running) await PdfPanel.Generate();
    }

    private async Task GeneratePdfOnce()
    {
        var (project, name) = (Session.ActiveProject!, Session.ActiveManual!.Name);
        // the first time a turning icon where the pages go; after, the pages stay with a bar above them
        using var busy = PdfShows() ? Automation?.Busy(L.T("Preview_BusyPdf")) : null;
        var first = !PdfPanel.Loaded;
        if (first && PdfView != null) PdfView.Control.IsVisible = false;
        C<StackPanel>("NoPdf").IsVisible = first;
        C<ProgressBar>("PdfProgress").IsVisible = !first;
        C<Button>("PdfButton").IsEnabled = false;
        try
        {
            var pages = Path.Combine(project.OutputFolder, name, "pages");
            var currentManual = Session.ActiveManual;
            var (manual, positions) = await Task.Run(() =>
            {
                var snapshot = currentManual != null && currentManual.Project == project && currentManual.Name == name
                    ? currentManual
                    : project.Load(name);
                return (snapshot, Typst.Preview(snapshot, pages));
            });
            if (!IsVisible || Session.ActiveManual?.Name != name || Session.ActiveProject != project) return;
            async Task Display()
            {
                C<StackPanel>("NoPdf").IsVisible = false;
                await PdfPanel.Show(C<Panel>("PdfSlot"), pages, positions, manual.Topics, Panes.PreviewFocus, Panes.ConfigurePreviewKeys);
                PreviewSync.FollowPdf();
            }
            if (PdfShows()) await Display();
            else PdfPanel.Prepare(Display);
        }
        finally
        {
            C<ProgressBar>("PdfProgress").IsVisible = false;
            C<Button>("PdfButton").IsEnabled = true;
            if (!PdfPanel.Loaded) C<StackPanel>("NoPdf").IsVisible = false;
        }
    }
}
