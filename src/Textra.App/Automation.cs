using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace Textra.App;

/// <summary>Exposes editor and preview state to desktop automation.</summary>
public interface IEditorService
{
    Task<string> TopicAsync();
    Task OpenTopicAsync(string path);
    Task<string> MarkdownAsync();
    Task InsertTextAsync(string text);
    Task GoToLineAsync(int line);
    Task SelectTextAsync(string text);
    Task InsertBlockAsync(string text);
    Task NewBoardAsync();
    Task<string> DragFigureAsync(bool cancel, bool copy = false);
    Task<string> ExecutePreviewAsync(string script);
    Task<bool> ReadyAsync();
    Task<string> CommandAsync(string id);
    /// <summary>Captures the active window as it looks, embedded browser included.</summary>
    Task CaptureAsync(string file);
    /// <summary>The PDF page the preview jumped to for the cursor position.</summary>
    Task<int> PdfPageAsync();
    /// <summary>The topic on the inactive side of the split editor ("" when not split) and whether the active side is the second.</summary>
    Task<string> DivisionAsync();
    /// <summary>The window's size in logical pixels; 0 maximizes it again.</summary>
    Task SizeAsync(int width, int height);
    /// <summary>The height of the problems panel on screen and the one saved in the settings.</summary>
    Task<string> ProblemsHeightAsync();
    /// <summary>Where a server's OAuth session is kept: "credentials", "encrypted" or empty. Never the token.</summary>
    Task<string> GitLabSessionAsync(string host);
    Task SignOutGitLabAsync(string host);
    /// <summary>The open palette: "opacity|background"; empty if it is closed.</summary>
    Task<string> PaletteAsync();
    Task<string> ToolbarAsync();
    Task<string> NativeHintsAsync(bool labels);
    /// <summary>Activates the main window, like a click outside the palette.</summary>
    Task ActivateAsync();
    /// <summary>The editor's groups and their tabs ("1:a,b*|[2:c*]", the active one in brackets) and their tree in JSON, separated by "#".</summary>
    Task<string> GroupsAsync();
    Task<string> FocusedPaneAsync();
    Task<int> ProblemIndexAsync();
    Task<string> PerformanceAsync();
    Task<string> CollectClosedEditorsAsync();
    Task FocusedKeyAsync(string key);
    Task<string> FocusedNameAsync();
    /// <summary>Opens one of the project's manuals again, as when choosing it in the menu.</summary>
    Task OpenManualAsync(string name);
    /// <summary>With true, the Ctrl+Tab switcher does not close when it sees Ctrl released (the tests' keyboard is not the physical one).</summary>
    Task KeepTabSwitcherAsync(bool keep);
    /// <summary>The topics of the open switcher ("a|b*|c", * marking the chosen one); empty if it is closed.</summary>
    Task<string> TabSwitcherAsync();
    /// <summary>Drops the separate window holding that group as after dragging it by its title, with the cursor at that point of the editing area (fractions).</summary>
    Task<bool> DropWindowAsync(int group, double x, double y);
    /// <summary>Where the drop target's shadow was last shown ("x,y,width,height" in screen pixels).</summary>
    Task<string> ShadowAsync();
    Task<string> NativeAccessibilityAsync();
    Task<bool> HoverNativeTextAsync(string text);
    Task<bool> FocusNativeFieldAsync(int index);
    Task<bool> SimulateNativeDeadKeyAsync(int fieldIndex, string committed);
    Task<bool> SimulateNativeCompositionAsync(string preedit, string commit);
}

public sealed class EditorService(MainWindow window) : IEditorService
{
    private static Task<T> OnUi<T>(Func<Task<T>> action) => Dispatcher.UIThread.InvokeAsync(action);
    public Task<string> DivisionAsync() => OnUi(() => Task.FromResult(window.TabGroups.Divided ? $"{window.TabGroups.SplitTopic}|{(window.TabGroups.ActiveSideIsSecond ? 2 : 1)}" : ""));
    public Task SizeAsync(int width, int height) => OnUi(() =>
    {
        if (width <= 0) window.WindowState = WindowState.Maximized;
        else
        {
            window.WindowState = WindowState.Normal;
            window.Width = width;
            window.Height = height;
            window.Position = new Avalonia.PixelPoint(0, 0);
        }
        return Task.FromResult(true);
    });
    public Task<string> ProblemsHeightAsync() => OnUi(() => Task.FromResult(window.ProblemsHeight));
    public Task<string> GitLabSessionAsync(string host) => OnUi(() => Task.FromResult(window.CurrentSettings.SessionLocation(host)));
    public Task SignOutGitLabAsync(string host) => OnUi(() => { window.CurrentSettings.SignOut(host); return Task.FromResult(true); });
    public Task<string> NativeHintsAsync(bool labels) => OnUi<string>(() =>
    {
        var rows = window.Panes.HintRows;
        if (rows == null || TopLevel.GetTopLevel(rows) == null) return Task.FromResult<string>("");
        var values = rows.GetVisualDescendants().OfType<TextBlock>()
            .Where(item => item.Name == (labels ? "HintLabel" : "HintKey")).Select(item => item.Text);
        return Task.FromResult<string>(string.Join(labels ? " " : "", values));
    });
    public Task<string> ToolbarAsync() => OnUi(() => Task.FromResult(window.TabGroups.Current.Controls.ToolbarState));
    public Task<string> PaletteAsync() => OnUi(() => Task.FromResult(window.Palette.PaletteState));
    public Task<string> FocusedNameAsync() => OnUi(() => Task.FromResult(
        window.FocusManager?.GetFocusedElement() is Control c ? c.Name ?? Avalonia.Automation.AutomationProperties.GetName(c) ?? "" : ""));
    public Task FocusedKeyAsync(string key) => OnUi(() =>
    {
        if (window.FocusManager?.GetFocusedElement() is not InputElement target)
            throw new InvalidOperationException("No keyboard focus");
        if (window.BrowserHasKeyboardFocus)
            throw new InvalidOperationException("The embedded browser still owns keyboard input.");
        var modifiers = KeyModifiers.None;
        var rest = key;
        while (true)
        {
            if (rest.StartsWith("Cmd+", StringComparison.Ordinal)) { modifiers |= KeyModifiers.Meta; rest = rest[4..]; }
            else if (rest.StartsWith("Ctrl+", StringComparison.Ordinal)) { modifiers |= KeyModifiers.Control; rest = rest[5..]; }
            else if (rest.StartsWith("Alt+", StringComparison.Ordinal)) { modifiers |= KeyModifiers.Alt; rest = rest[4..]; }
            else if (rest.StartsWith("Shift+", StringComparison.Ordinal)) { modifiers |= KeyModifiers.Shift; rest = rest[6..]; }
            else break;
        }
        target.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            KeyModifiers = modifiers,
            Key = Enum.Parse<Key>(rest),
            Source = target
        });
        return Task.FromResult(true);
    });

    public Task<string> NativeAccessibilityAsync() => OnUi(() =>
    {
        var editor = (window.ActiveEditor as EditorHost)?.Visual;
        var hwnd = window.TryGetPlatformHandle()?.Handle.ToInt64() ?? 0;
        if (editor == null)
            return Task.FromResult(System.Text.Json.JsonSerializer.Serialize(new { hwnd, native = false }));
        var editorPeer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(editor);
        var focusedControl = window.FocusManager?.GetFocusedElement() as Control;
        var focusedPeer = focusedControl == null ? null : Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(focusedControl);
        var fields = editor.GetVisualDescendants().OfType<VisualField>().Select(f =>
        {
            var peer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(f);
            return new
            {
                name = f.Name ?? "",
                uiaName = peer.GetName() ?? "",
                helpText = peer.GetHelpText() ?? "",
                controlType = peer.GetAutomationControlType().ToString(),
                text = f.Text ?? "",
                underlines = f.Underlines.Count,
                misspellings = f.Misspellings.Length,
                caret = f.CaretIndex,
                focused = f.IsFocused
            };
        }).ToArray();
        var fixes = editor.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Name?.StartsWith("DiagnosticFix", StringComparison.Ordinal) == true)
            .Select(b => new { name = b.Name ?? "", text = Avalonia.Automation.AutomationProperties.GetName(b) ?? b.Content?.ToString() ?? "", focused = b.IsFocused })
            .ToArray();
        var severities = editor.GetVisualDescendants().OfType<PathIcon>()
            .Where(i => i.Name == "DiagnosticSeverityIcon")
            .Select(i => i.Tag?.ToString() ?? "")
            .ToArray();
        return Task.FromResult(System.Text.Json.JsonSerializer.Serialize(new
        {
            hwnd,
            native = true,
            editorName = editorPeer.GetName() ?? "",
            diagnosticOpen = editor.IsDiagnosticOpen,
            diagnosticSeverities = severities,
            diagnosticFixes = fixes,
            focused = focusedControl == null ? null : new
            {
                name = focusedControl.Name ?? "",
                uiaName = focusedPeer?.GetName() ?? "",
                helpText = focusedPeer?.GetHelpText() ?? "",
                controlType = focusedPeer?.GetAutomationControlType().ToString() ?? ""
            },
            realizedFields = fields
        }));
    });

    public Task<bool> HoverNativeTextAsync(string text) => OnUi(() =>
    {
        if (window.ActiveEditor is not EditorHost { Visual: var editor })
            return Task.FromResult(false);
        var box = editor.GetVisualDescendants().OfType<VisualField>()
            .FirstOrDefault(f => f.Text?.Contains(text, StringComparison.Ordinal) == true);
        if (box?.LayoutForNavigation is not { } layout) return Task.FromResult(false);
        int idx = box.Text!.IndexOf(text, StringComparison.Ordinal);
        var rect = layout.HitTestTextPosition(idx + Math.Min(2, Math.Max(0, text.Length - 1)));
        var local = new Avalonia.Point(rect.Left + Math.Max(1, rect.Width / 2), rect.Top + Math.Max(1, rect.Height / 2));
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var props = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other);
        box.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, box, pointer, window,
            box.TranslatePoint(local, window) ?? default, (ulong)Environment.TickCount64, props, KeyModifiers.None));
        return Task.FromResult(true);
    });

    public Task<bool> FocusNativeFieldAsync(int index) => OnUi(() =>
    {
        if (window.ActiveEditor is not EditorHost { Visual: var editor })
            return Task.FromResult(false);
        window.Activate();
        editor.Edit(index, int.MaxValue);
        return Task.FromResult(window.FocusManager?.GetFocusedElement() is VisualField);
    });

    public Task<bool> SimulateNativeDeadKeyAsync(int fieldIndex, string committed) => OnUi(() =>
    {
        if (window.ActiveEditor is not EditorHost { Visual: var editor })
            return Task.FromResult(false);
        editor.Edit(fieldIndex, int.MaxValue);
        var box = editor.GetVisualDescendants().OfType<VisualField>().FirstOrDefault(f => f.Name == "VisualField" + fieldIndex)
            ?? editor.GetVisualDescendants().OfType<VisualField>().FirstOrDefault(f => f.IsFocused);
        if (box == null) return Task.FromResult(false);
        var before = editor.Markdown;
        box.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.DeadCharProcessed,
            KeyModifiers = KeyModifiers.None,
            Source = box
        });
        bool deadIgnored = editor.Markdown == before;
        box.RaiseEvent(new TextInputEventArgs
        {
            RoutedEvent = InputElement.TextInputEvent,
            Text = committed,
            Source = box
        });
        return Task.FromResult(deadIgnored && editor.Markdown.Contains(committed, StringComparison.Ordinal));
    });

    public Task<bool> SimulateNativeCompositionAsync(string preedit, string commit) => OnUi(() =>
    {
        if (window.ActiveEditor is not EditorHost { Visual: var editor })
            return Task.FromResult(false);
        var box = editor.GetVisualDescendants().OfType<VisualField>().FirstOrDefault(f => f.IsFocused)
            ?? editor.GetVisualDescendants().OfType<VisualField>().FirstOrDefault();
        var presenter = box?.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().FirstOrDefault();
        if (box == null || presenter == null) return Task.FromResult(false);
        var before = editor.Markdown;
        presenter.PreeditText = preedit;
        bool composingActive = box.IsComposing && editor.Markdown == before;
        // Verify structural Enter is suppressed while preedit composition is active.
        box.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Enter,
            KeyModifiers = KeyModifiers.None,
            Source = box
        });
        bool enterSuppressed = editor.Markdown == before;
        presenter.PreeditText = "";
        box.RaiseEvent(new TextInputEventArgs
        {
            RoutedEvent = InputElement.TextInputEvent,
            Text = commit,
            Source = box
        });
        return Task.FromResult(composingActive && enterSuppressed && editor.Markdown.Contains(commit, StringComparison.Ordinal));
    });
    // Keep only weak probes. Collection is explicit and never part of a timing sample.
    private readonly List<WeakReference<Group>> _sampledGroups = [];

    public Task<string> PerformanceAsync() => OnUi(() =>
    {
        foreach (var group in window.TabGroups.Groups)
            if (!_sampledGroups.Any(probe => probe.TryGetTarget(out var target) && target == group))
                _sampledGroups.Add(new(group));
        return Task.FromResult(window.PerformanceSample);
    });

    public Task<string> CollectClosedEditorsAsync() => OnUi(() =>
    {
        GC.Collect();
        _sampledGroups.RemoveAll(probe => !probe.TryGetTarget(out _));
        var closed = _sampledGroups.Select(probe => probe.TryGetTarget(out var group) ? group : null)
            .OfType<Group>().Except(window.TabGroups.Groups);
        return Task.FromResult(string.Join(", ", closed.Select(group => group.Id)));
    });
    public Task<int> ProblemIndexAsync() => OnUi(() => Task.FromResult(window.ProblemIndex));
    public Task<string> FocusedPaneAsync() => OnUi(() => Task.FromResult(window.FocusedPane));
    public Task<string> GroupsAsync() => OnUi(() => Task.FromResult(window.TabGroups.DescribeGroups() + "#" + window.TabGroups.GroupLayout()));
    public Task KeepTabSwitcherAsync(bool keep) => OnUi(() => { window.TabGroups.KeepTabSwitcher = keep; return Task.FromResult(true); });
    public Task<string> ShadowAsync() => OnUi(() => Task.FromResult(window.TabGroups.LastShadow));
    public Task<bool> DropWindowAsync(int group, double x, double y) => OnUi(() => window.TabGroups.DropWindow(group, x, y));
    public Task<string> TabSwitcherAsync() => OnUi(() => Task.FromResult(window.TabGroups.TabSwitcherState));
    public Task OpenManualAsync(string name) => OnUi(async () => { await window.Session.OpenManual(name); return true; });
    public Task ActivateAsync() => OnUi(() =>
    {
        window.Activate();
        window.C<Button>("SearchButton").Focus();
        return Task.FromResult(true);
    });
    public Task<int> PdfPageAsync() => OnUi(() => Task.FromResult(window.PdfPage));
    public Task<string> TopicAsync() => OnUi(() => Task.FromResult(window.OpenedTopic ?? ""));
    public Task OpenTopicAsync(string path) => OnUi(async () => { await window.Session.OpenTopic(path); return true; });
    public Task InsertTextAsync(string text) => OnUi(async () => { await window.ActiveEditor.Insert(text, true); return true; });
    public Task<string> MarkdownAsync() => OnUi(async () => await window.Session.EditorMarkdown() ?? "");
    public Task GoToLineAsync(int line) => OnUi(async () => { await window.ActiveEditor.GoToLine(line); return true; });
    public Task SelectTextAsync(string text) => OnUi(() => window.ActiveEditor.Find(new(text, "", "next", true)));
    public Task InsertBlockAsync(string text) => OnUi(async () => { await window.ActiveEditor.Insert(text, false); return true; });
    public Task<string> DragFigureAsync(bool cancel, bool copy = false) => OnUi(async () =>
    {
        var editor = ((EditorHost)window.ActiveEditor).Visual;
        var image = editor.GetVisualDescendants().OfType<Border>().First(b => b.Name?.StartsWith("FigureImage") == true);
        var tree = window.C<TreeView>("Tree");
        var group = window.TabGroups.Current;
        var row = tree.GetVisualDescendants().OfType<TreeViewItem>().First(t => t.IsEffectivelyVisible &&
            t.DataContext is TopicNode node && !group.Tabs.Contains(node.RelativePath) && t.TranslatePoint(new Point(50,12), tree) is { } pos &&
            pos.Y > 40 && pos.Y < tree.Bounds.Height-40);
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var down = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        var held = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other);
        var start = image.TranslatePoint(new Point(14,12),window)!.Value;
        var hover = row.TranslatePoint(new Point(60,12),window)!.Value;
        image.RaiseEvent(new PointerPressedEventArgs(image,pointer,window,start,1,down,KeyModifiers.None,1));
        image.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,image,pointer,window,hover,2,held,KeyModifiers.None));
        if (pointer.Captured != window) throw new InvalidOperationException("Drag did not reach window");
        for (int i = 0; i < 80 && group.HoverTab == null; i++) await Task.Delay(50);
        if (group.HoverTab == null) { pointer.Capture(null); throw new InvalidOperationException("No temporary topic tab"); }
        var target = group.HoverTab;
        if (cancel) pointer.Capture(null);
        else
        {
            var end = editor.TranslatePoint(new Point(editor.Bounds.Width/2,120),window)!.Value;
            window.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,window,pointer,window,end,3,held,KeyModifiers.None));
            window.RaiseEvent(new PointerReleasedEventArgs(window,pointer,window,end,4,new PointerPointProperties(),copy ? KeyModifiers.Control : KeyModifiers.None,MouseButton.Left));
        }
        for (int i = 0; i < 100 && group.HoverTab != null; i++) await Task.Delay(50);
        if (group.HoverTab != null) throw new InvalidOperationException("Temporary tab still active");
        return target;
    });

    public Task NewBoardAsync() => OnUi(() => { _ = window.Try(() => window.Tools.EditorCommand("whiteboard", "")); return Task.FromResult(true); });
    public Task<string> ExecutePreviewAsync(string script) => OnUi(() => window.ExecuteInPreview(script));
    public Task<bool> ReadyAsync() => OnUi(() => Task.FromResult(window.Ready));

    /// <summary>Runs a command without waiting for it to finish: it may open a dialog.</summary>
    public Task<string> CommandAsync(string id) => OnUi(() =>
    {
        Dispatcher.UIThread.Post(() => _ = window.Actions.Execute(id));
        return Task.FromResult(id);
    });

    public Task CaptureAsync(string file) => OnUi(async () =>
    {
        // the most recent child window; if there is none, the main one
        Window active = window;
        while (active.OwnedWindows.LastOrDefault() is { } child) active = child;
        await Task.Delay(300);
        Screenshot.Save(active, file);
        return true;
    });
}

/// <summary>What the window uses from the automation endpoint: it only exists in builds with automation.</summary>
public interface IAutomation
{
    void ReportError(string source, string text);
    IDisposable? Busy(string work);
}

public partial class MainWindow
{
    public IAutomation? Automation { get; set; }
    internal bool BrowserHasKeyboardFocus => PaneNavigation.BrowserFocused(this);
    internal string PerformanceSample
    {
        get
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var editor = ActiveEditor as EditorHost;
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                pid = process.Id,
                openTimings = Session.LastOpenTimings,
                nativeLoadMs = editor?.NativeLoadMs,
                native = editor != null,
                source = editor is { InSource: true },
                totalBlocks = editor?.Visual.SlotCount,
                realizedBlocks = editor?.Visual.RealizedSlotCount,
                tableRows = editor?.Visual.TableRowCount,
                realizedTableRows = editor?.Visual.RealizedTableRowCount,
                privateBytes = process.PrivateMemorySize64,
                workingSet = process.WorkingSet64,
                editors = TabGroups.Groups.Count(),
                webPreview = HelpPanel.Existing != null,
                pdfPreview = PdfView != null,
                pdfDrawn = PdfView is NativePdfView { CurrentPageDrawn: true },
            });
        }
    }

    internal int ProblemIndex => C<ListBox>("Problems").SelectedIndex;
    internal string FocusedPane => C<Avalonia.Controls.Control>("Sidebar").IsKeyboardFocusWithin ? "sidebar" :
        C<Avalonia.Controls.Control>("ProblemsArea").IsKeyboardFocusWithin ? "problems" :
        C<Avalonia.Controls.Control>("PreviewArea").IsKeyboardFocusWithin ? "preview" :
        ActiveEditor.Control.IsKeyboardFocusWithin ? "editor" : "none";
    internal string? OpenedTopic => Session.TopicPath;
    internal bool Ready { get; private set; }
    internal async Task<string> ExecuteInPreview(string script) => BrowserScript.Decode(await ((WebViewHost)HelpBrowser).EvaluateForAutomation(script));
}
