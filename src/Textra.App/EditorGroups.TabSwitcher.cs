using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// Ctrl+Tab: the topics open in all groups, the last used first, each with a small view of its page. With Ctrl held,
/// each Tab moves to the next one (Shift, to the previous one) and releasing Ctrl opens the chosen one; a quick press
/// goes back to the previous topic without showing anything, as in VS Code.
/// </summary>
internal sealed partial class EditorGroups
{
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int pressedKey);
    private const int ControlKey = 0x11;
    private static bool CtrlPressed => OperatingSystem.IsWindows() && (GetAsyncKeyState(ControlKey) & 0x8000) != 0;

    private const int MaxTabSwitcher = 15;
    private const double ThumbnailWidth = 176;

    private sealed record SwitcherEntry(string RelativePath, Group Group);

    private OverlaySurface? _tabSwitcher;
    private Action<int>? _moveTabSwitcher;
    private Func<string>? _tabSwitcherState;

    /// <summary>For the tests: the switcher does not close on seeing Ctrl released (the tests' keyboard is not the physical one).</summary>
    internal bool KeepTabSwitcher { get; set; }
    /// <summary>The topics of the open switcher, * marking the chosen one («a|b*|c»); empty if it is closed.</summary>
    internal string TabSwitcherState => _tabSwitcherState?.Invoke() ?? "";

    /// <summary>The topics open in some group, the last used first, with the group where each was last used.</summary>
    private List<SwitcherEntry> OpenTopics()
    {
        var groups = Groups.ToList();
        var order = (_active is { } active ? new[] { active } : []).Concat(_recent).Concat(groups.SelectMany(g => g.Tabs)).Distinct();
        var list = new List<SwitcherEntry>();
        foreach (var path in order)
        {
            var group = (path == _active ? _group : null)
                ?? _groupUsage.FirstOrDefault(g => groups.Contains(g) && g.Tabs.Contains(path))
                ?? groups.FirstOrDefault(g => g.Tabs.Contains(path));
            if (group != null) list.Add(new(path, group));
        }
        return list;
    }

    private async Task ChooseEntry(SwitcherEntry a)
    {
        if (a.Group != _group && Groups.Contains(a.Group)) await Activate(a.Group);
        await shell.Session.OpenTopic(a.RelativePath);
        shell.ActiveEditor.Control.Focus();
    }

    internal async Task OpenTabSwitcher(int step)
    {
        if (_tabSwitcher != null)
        {
            _moveTabSwitcher?.Invoke(step);
            return;
        }
        if (shell.Session.ActiveManual == null) return;
        await shell.Session.Flush();
        var list = OpenTopics().Take(MaxTabSwitcher).ToList();
        if (list.Count < 2) return;
        var chosen = step > 0 ? 1 : list.Count - 1;
        // quick press: Ctrl is already released, go back to the previous one without showing the window
        if (OperatingSystem.IsWindows() && !CtrlPressed && !KeepTabSwitcher)
        {
            await ChooseEntry(list[chosen]);
            return;
        }

        var columns = Math.Clamp((int)((shell.Bounds.Width - 56) / 204), 1, Math.Min(list.Count, 5));
        var rows = (list.Count + columns - 1) / columns;
        var grid = new WrapPanel { Orientation = Orientation.Horizontal, MaxWidth = columns * 204, HorizontalAlignment = HorizontalAlignment.Center };
        var cards = new List<Border>();
        var numbered = Groups.ToList();
        SwitcherEntry? confirmed = null;
        var v = new OverlaySurface(shell, L.T("Switcher_OpenTopics"), columns * 204 + 32,
            Math.Min(shell.Bounds.Height - 60, 52 + rows * 300));

        void Render()
        {
            for (var k = 0; k < cards.Count; k++)
            {
                cards[k].Classes.Set("chosen", k == chosen);
                if (k == chosen) cards[k].BringIntoView();
            }
        }
        void Move(int n)
        {
            chosen = ((chosen + n) % list.Count + list.Count) % list.Count;
            Render();
        }
        void Confirm(int? k = null)
        {
            if (confirmed != null || !v.Visible) return;
            confirmed = list[k ?? chosen];
            v.Close();
        }

        for (var k = 0; k < list.Count; k++)
        {
            var a = list[k];
            var number = k;
            var body = shell.Session.Exists(a.RelativePath) ? SourceText.Analyze(Text.Read(shell.Session.FileOf(a.RelativePath))).Body : "";
            var page = new Border
            {
                Child = Thumbnail.Page(body, url => FigureThumbnail(a.RelativePath, url), ThumbnailWidth),
                CornerRadius = new CornerRadius(6), ClipToBounds = true, BorderThickness = new Thickness(1),
            };
            page.Bind(Border.BorderBrushProperty, page.GetResourceObservable("Line"));
            var title = Ui.TextIcon(a.RelativePath.StartsWith(MainWindow.Shared) ? "Shared" : "Topic", TabTitle(a.RelativePath), "small");
            ((TextBlock)title.Children[1]).MaxWidth = 150;
            ((TextBlock)title.Children[1]).TextTrimming = TextTrimming.CharacterEllipsis;
            if (shell.Navigation.Changes.TryGetValue(a.RelativePath, out var change))
            {
                title.Children[1].Classes.Add("change-" + change);
                var letter = new TextBlock { Text = change.ToString() };
                letter.Classes.Add("change-letter");
                letter.Classes.Add("change-" + change);
                title.Children.Add(letter);
            }
            var location = new List<string>();
            if (shell.Session.ActiveManual?.Topic(a.RelativePath)?.Parent is { IsStart: false } parent) location.Add(parent.Title);
            if (numbered.Count > 1) location.Add(GroupName(a.Group));
            var detail = new TextBlock { Text = location.Count > 0 ? string.Join(" · ", location) : " ", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(22, 0, 0, 0) };
            detail.Classes.Add("muted");
            var stack = new StackPanel { Spacing = 6, Children = { page, title, detail } };
            var card = new Border { Name = "OpenItem" + k, Child = stack, Width = 196, Padding = new Thickness(9), Margin = new Thickness(4), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), Tag = a.RelativePath };
            card.Classes.Add("switcher-card");
            Avalonia.Automation.AutomationProperties.SetName(card, L.F("Switcher_OpenEntry", TabTitle(a.RelativePath)));
            ToolTip.SetTip(card, shell.Session.FileOf(a.RelativePath));
            card.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                Confirm(number);
            };
            cards.Add(card);
            grid.Children.Add(card);
        }

        var header = new TextBlock { Text = L.T("Switcher_OpenTopics"), Margin = new Thickness(12, 0, 0, 6) };
        header.Classes.Add("label");
        var root = new DockPanel { Margin = new Thickness(12, 14, 12, 12) };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        Render();

        v.OnKeyDown = e =>
        {
            var backwards = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            switch (e.Key)
            {
                case Key.Tab: Move(backwards ? -1 : 1); break;
                case Key.Right: Move(1); break;
                case Key.Left: Move(-1); break;
                case Key.Down: Move(columns); break;
                case Key.Up: Move(-columns); break;
                case Key.Enter: Confirm(); break;
                case Key.Escape: v.Close(); break;
                default: return;
            }
            e.Handled = true;
        };
        v.OnKeyUp = e =>
        {
            if (e.Key is Key.LeftCtrl or Key.RightCtrl && !KeepTabSwitcher) Confirm();
        };
        // in case Ctrl is released while the window does not have the focus yet
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        clock.Tick += (_, _) => { if (!KeepTabSwitcher && !CtrlPressed) Confirm(); };

        _tabSwitcher = v;
        _moveTabSwitcher = Move;
        _tabSwitcherState = () => string.Join('|', list.Select((a, k) => k == chosen ? a.RelativePath + "*" : a.RelativePath));
        try
        {
            if (OperatingSystem.IsWindows()) clock.Start();
            await v.Show(root);
        }
        finally
        {
            clock.Stop();
            _tabSwitcher = null;
            _moveTabSwitcher = null;
            _tabSwitcherState = null;
        }
        if (confirmed != null) await ChooseEntry(confirmed);

    }

    /// <summary>«Group 2» by its reading order; «Separate window» if it is in another window.</summary>
    private string GroupName(Group g) => IsFloating(g) ? L.T("Switcher_SeparateWindow") : L.F("Groups_GroupName", Groups.ToList().IndexOf(g) + 1);

    /// <summary>A topic's figure, scaled down for the thumbnail via the bounded thumbnail cache.</summary>
    private Bitmap? FigureThumbnail(string topic, string url)
    {
        try
        {
            if (url.Contains("://")) return null;
            var file = Path.GetFullPath(Path.Combine(shell.Session.BaseFolder(topic), Uri.UnescapeDataString(url)));
            return ThumbnailCache.GetOrDecode(file, 260);
        }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }
}
