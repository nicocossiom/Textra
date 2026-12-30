using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Textra.App;

/// <summary>Routes spatial commands and transfers focus between the browser and the desktop.</summary>
internal sealed class PaneNavigation
{
    private int _generation;

    public void CancelPending() => _generation++;

    public void AfterLayout(Action focus)
    {
        var generation = ++_generation;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation == _generation) focus();
        }, DispatcherPriority.Loaded);
    }

    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] private static extern nint SetFocus(nint window);

    public static bool BrowserFocused(Window window) => OperatingSystem.IsWindows() &&
        window.TryGetPlatformHandle() is { Handle: var hwnd } && IsChild(hwnd, GetFocus());

    public static void ReturnKeyboard(Window window)
    {
        if (BrowserFocused(window)) SetFocus(window.TryGetPlatformHandle()!.Handle);
    }

    public static (string Name, Control View, Group? Editor) Target(
        List<(string Name, Control View, Group? Editor)> panes, Window window, Group active, string direction, string origin)
    {
        var index = panes.FindIndex(p => p.Name == origin && (p.Editor == null || p.Editor == active));
        if (index < 0) index = 0;
        var next = (index + 1) % panes.Count;
        if (direction != "Next")
        {
            Rect BoundsOf(Control view) => new(view.TranslatePoint(default, window) ?? default, view.Bounds.Size);
            var start = BoundsOf(panes[index].View);
            var best = double.PositiveInfinity;
            next = index;
            for (int i = 0; i < panes.Count; i++)
            {
                var other = BoundsOf(panes[i].View);
                var delta = other.Center - start.Center;
                var horizontal = direction is "Right" or "Left";
                var distance = (horizontal ? delta.X : delta.Y) * (direction is "Left" or "Up" ? -1 : 1);
                var span = horizontal ? start.Width + other.Width : start.Height + other.Height;
                if (distance < span / 2 - 1 || i == index) continue;
                var score = distance + Math.Abs(horizontal ? delta.Y : delta.X);
                if (score < best) { best = score; next = i; }
            }
        }
        return panes[next];
    }

    public static List<Control> PanelRows(Control panel) => panel.GetVisualDescendants().OfType<Control>()
        .Where(c => c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.Focusable &&
            (panel is TreeView ? c is TreeViewItem : panel is ListBox ? c is ListBoxItem : c is Button or CheckBox))
        .ToList();

    public static bool MoveInPanel(Control panel, Key key)
    {
        // Docked action buttons can precede the file in visual-tree order.
        // Move past the whole current row and prefer the leftmost control.
        var rows = PanelRows(panel).Select(c => (Control: c,
            Bounds: new Rect(c.TranslatePoint(default, panel) ?? default, c.Bounds.Size))).ToList();
        var current = rows.FirstOrDefault(r => r.Control.IsKeyboardFocusWithin);
        if (key is Key.H or Key.L)
        {
            if (current.Control == null) return false;
            var line = rows.Where(r => r.Bounds.Top <= current.Bounds.Center.Y && r.Bounds.Bottom > current.Bounds.Center.Y)
                .OrderBy(r => r.Bounds.Left).ToList();
            var adjacent = line.IndexOf(current) + (key == Key.L ? 1 : -1);
            if (adjacent >= 0 && adjacent < line.Count)
            {
                line[adjacent].Control.Focus(NavigationMethod.Tab);
                line[adjacent].Control.BringIntoView();
            }
            return true;
        }
        bool down = key == Key.J;
        // In tree view a group heading between files may have only a stage
        // button. Continue to the next file across those headings.
        var file = rows.FirstOrDefault(r => r.Control.Classes.Contains("changeFile") &&
            r.Bounds.Top <= current.Bounds.Center.Y && r.Bounds.Bottom > current.Bounds.Center.Y);
        if (file.Control != null)
        {
            var files = rows.Where(r => r.Control.Classes.Contains("changeFile")).OrderBy(r => r.Bounds.Y).ToList();
            var index = files.IndexOf(file) + (down ? 1 : -1);
            if (index >= 0 && index < files.Count)
            {
                files[index].Control.Focus(NavigationMethod.Tab);
                files[index].Control.BringIntoView();
                return true;
            }
        }
        var next = rows.Where(r => current.Control == null || (down
                ? r.Bounds.Center.Y >= current.Bounds.Bottom
                : r.Bounds.Center.Y <= current.Bounds.Top))
            .OrderBy(r => down ? r.Bounds.Center.Y : -r.Bounds.Center.Y).FirstOrDefault();
        if (next.Control != null)
        {
            var target = rows.Where(r => r.Bounds.Top <= next.Bounds.Center.Y && r.Bounds.Bottom > next.Bounds.Center.Y)
                .MinBy(r => r.Bounds.Left).Control;
            target.Focus(NavigationMethod.Tab);
            target.BringIntoView();
        }
        return true;
    }
}
