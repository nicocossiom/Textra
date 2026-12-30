using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// Lays out the editor groups according to the tiling, with a 4 px splitter between every two pieces. Groups do not
/// change parent when splitting or joining. They are always children of
/// this panel and are only moved around. Moving a splitter only changes the two pieces on either side of it.
/// </summary>
internal sealed class TilingPanel : Panel
{
    public const double Thickness = 4;
    public const double Min = 60;

    private Tiling<Group>? _tiling;
    private readonly List<(Split Split, int Index, Border Splitter)> _splitters = [];
    private readonly Dictionary<Piece, Rect> _areas = [];
    private (Split Split, int Index, Point Origin, double Before, double After)? _moving;

    /// <summary>Captures the mouse in the window while a splitter moves.</summary>
    public Action<bool>? Capture;
    /// <summary>A splitter has been released: the weights have changed.</summary>
    public event Action? WeightsChanged;

    public Tiling<Group>? Tiling
    {
        get => _tiling;
        set { _tiling = value; Redo(); }
    }

    /// <summary>A group's area in panel coordinates.</summary>
    public Rect AreaOf(Group g) => _tiling?.Find(g) is { } h && _areas.TryGetValue(h, out var r) ? r : default;

    /// <summary>Adds and removes children to match the tiling, without touching the groups that remain.</summary>
    public void Redo()
    {
        var groups = _tiling?.Leaves.ToList() ?? [];
        foreach (var child in Children.OfType<DockPanel>().Where(c => c.Tag is Group g && !groups.Contains(g)).ToList()) Children.Remove(child);
        foreach (var g in groups.Where(g => !Children.Contains(g.Root))) Children.Add(g.Root);
        foreach (var (_, _, d) in _splitters) Children.Remove(d);
        _splitters.Clear();
        if (_tiling != null) CreateSplitters(_tiling.Root);
        InvalidateMeasure();
        InvalidateArrange();
    }

    private void CreateSplitters(Piece p)
    {
        if (p is not Split r) return;
        for (var i = 0; i < r.Children.Count; i++)
        {
            CreateSplitters(r.Children[i]);
            if (i == r.Children.Count - 1) continue;
            var d = new Border
            {
                BorderThickness = r.InColumn ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0),
                Cursor = new Cursor(r.InColumn ? StandardCursorType.SizeNorthSouth : StandardCursorType.SizeWestEast),
                ZIndex = 1,
            };
            d.Classes.Add("group-divider");
            Avalonia.Automation.AutomationProperties.SetName(d, L.T("Tiling_GroupSplitter"));
            var (split, index) = (r, i);
            d.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(d).Properties.IsLeftButtonPressed) return;
                var a = Size(split.Children[index], split.InColumn);
                var b = Size(split.Children[index + 1], split.InColumn);
                _moving = (split, index, e.GetPosition(this), a, b);
                d.Classes.Add("moving");
                e.Pointer.Capture(d);
                Capture?.Invoke(true);
                e.Handled = true;
            };
            d.PointerMoved += (_, e) =>
            {
                if (_moving is not { } m || m.Split != split || m.Index != index) return;
                var p = e.GetPosition(this);
                var delta = split.InColumn ? p.Y - m.Origin.Y : p.X - m.Origin.X;
                var total = m.Before + m.After;
                var before = Math.Clamp(m.Before + delta, Math.Min(Min, total / 2), Math.Max(total - Min, total / 2));
                var (x, y) = (split.Children[index], split.Children[index + 1]);
                var weights = x.Weight + y.Weight;
                x.Weight = weights * before / total;
                y.Weight = weights - x.Weight;
                InvalidateMeasure();
                InvalidateArrange();
            };
            void Finish()
            {
                if (_moving is not { } m || m.Split != split || m.Index != index) return;
                _moving = null;
                d.Classes.Remove("moving");
                Capture?.Invoke(false);
                WeightsChanged?.Invoke();
            }
            d.PointerReleased += (_, e) => { e.Pointer.Capture(null); Finish(); };
            d.PointerCaptureLost += (_, _) => Finish();
            _splitters.Add((r, i, d));
            Children.Add(d);
        }
    }

    private double Size(Piece p, bool inColumn) => _areas.TryGetValue(p, out var r) ? inColumn ? r.Height : r.Width : 0;

    protected override Size MeasureOverride(Size available)
    {
        var size = new Size(double.IsInfinity(available.Width) ? 800 : available.Width, double.IsInfinity(available.Height) ? 600 : available.Height);
        // Old leaves retain their entire editor and document.
        _areas.Clear();
        if (_tiling != null) Place(_tiling.Root, new Rect(size), measure: true);
        return size;
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (_tiling != null) Place(_tiling.Root, new Rect(final), measure: false);
        return final;
    }

    private void Place(Piece p, Rect r, bool measure)
    {
        _areas[p] = r;
        if (p is Leaf<Group> h)
        {
            if (measure) h.Value.Root.Measure(r.Size);
            else h.Value.Root.Arrange(r);
            return;
        }
        if (p is not Split split) return;
        var length = (split.InColumn ? r.Height : r.Width) - Thickness * (split.Children.Count - 1);
        var sum = split.Children.Sum(x => x.Weight);
        var from = split.InColumn ? r.Y : r.X;
        for (var i = 0; i < split.Children.Count; i++)
        {
            var part = Math.Max(0, length * split.Children[i].Weight / sum);
            var site = split.InColumn ? new Rect(r.X, from, r.Width, part) : new Rect(from, r.Y, part, r.Height);
            Place(split.Children[i], site, measure);
            from += part;
            if (i < split.Children.Count - 1)
            {
                var gap = split.InColumn ? new Rect(r.X, from, r.Width, Thickness) : new Rect(from, r.Y, Thickness, r.Height);
                if (_splitters.FirstOrDefault(d => d.Split == split && d.Index == i).Splitter is { } div)
                {
                    if (measure) div.Measure(gap.Size);
                    else div.Arrange(gap);
                }
                from += Thickness;
            }
        }
    }
}

/// <summary>
/// A layered native window keeps the translucent drop target above editor windows.
/// </summary>
internal sealed class TargetShadow : IDisposable
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WindowClass className);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(int ex, string className, string title, int style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint options);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint options);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int showMode);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint window, nint region, bool repaint);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(nint window, nint rect, bool delete);
    [DllImport("user32.dll")] private static extern nint SetClassLongPtrW(nint window, int index, nint value);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int x1, int y1, int x2, int y2, int width, int height);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? module);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern nint GetProcAddress(nint module, string name);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public int Size, Style;
        public nint Procedure;
        public int Extra, ExtraWindow;
        public nint Instance, Icon, Cursor, Background;
        public string? Menu, Name;
        public nint SmallIcon;
    }

    private const string Class = "Textra.Desktop.DropTarget";
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExLayered = 0x80000, WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExNoActivate = 0x8000000, WsExTopmost = 0x8;
    private const uint SwpNoActivate = 0x10, SwpShowWindow = 0x40, LwaAlpha = 0x2;
    private const int GclpHbrBackground = -10;
    private static bool _registered;

    private nint _window;
    private nint _brush;
    private uint _color = uint.MaxValue;
    private (int X, int Y, int Width, int Height) _area;

    /// <summary>Shows the rectangle in screen pixels.</summary>
    public void Set(PixelRect site, Color accent)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (_window == 0 && !Create()) return;
        var color = (uint)(accent.R | (accent.G << 8) | (accent.B << 16));
        if (color != _color)
        {
            var brush = CreateSolidBrush(color);
            SetClassLongPtrW(_window, GclpHbrBackground, brush);
            if (_brush != 0) DeleteObject(_brush);
            _brush = brush;
            _color = color;
            InvalidateRect(_window, 0, true);
        }
        var width = Math.Max(8, site.Width);
        var height = Math.Max(8, site.Height);
        if (_area.Width != width || _area.Height != height) SetWindowRgn(_window, CreateRoundRectRgn(0, 0, width + 1, height + 1, 16, 16), true);
        _area = (site.X, site.Y, width, height);
        SetWindowPos(_window, -1, site.X, site.Y, width, height, SwpNoActivate | SwpShowWindow);
    }

    public void Hide()
    {
        if (_window != 0) ShowWindow(_window, 0);
    }

    private bool Create()
    {
        var instance = GetModuleHandleW(null);
        if (!_registered)
        {
            var className = new WindowClass
            {
                Size = Marshal.SizeOf<WindowClass>(), Instance = instance, Name = Class,
                Procedure = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW"),
            };
            if (RegisterClassExW(ref className) == 0) return false;
            _registered = true;
        }
        _window = CreateWindowExW(WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopmost, Class, "", WsPopup, 0, 0, 8, 8, 0, 0, instance, 0);
        if (_window == 0) return false;
        SetLayeredWindowAttributes(_window, 0, 102, LwaAlpha);
        return true;
    }

    public void Dispose()
    {
        if (_window != 0) DestroyWindow(_window);
        if (_brush != 0) DeleteObject(_brush);
        _window = _brush = 0;
    }
}
