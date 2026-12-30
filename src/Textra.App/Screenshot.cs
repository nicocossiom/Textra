using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Textra.App;

/// <summary>
/// An image of one of the app's windows with PrintWindow, which includes the embedded browser, at half size. Only the
/// tests use it.
/// PrintWindow renders the title bar strip light even when the window paints it dark, so that strip is drawn over
/// with what the app itself paints.
/// </summary>
internal static class Screenshot
{
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint dc, uint options);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rectangle r);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref Point p);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(nint dc, nint map, uint from, uint lines, byte[] bits, ref Header info, uint usage);

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rectangle { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ColorsUsed, ColorsImportant, Color;
    }

    public static void Save(Window window, string file)
    {
        if (!OperatingSystem.IsWindows())
        {
            using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size, 1));
            bitmap.Render(window);
            bitmap.Save(file, PngBitmapEncoderOptions.Default);
            return;
        }
        var hwnd = window.TryGetPlatformHandle()!.Handle;
        GetWindowRect(hwnd, out var r);
        int width = r.Right - r.Left, height = r.Bottom - r.Top;
        var screen = GetDC(0);
        var dc = CreateCompatibleDC(screen);
        var map = CreateCompatibleBitmap(screen, width, height);
        var before = SelectObject(dc, map);
        PrintWindow(hwnd, dc, 2); // PW_RENDERFULLCONTENT
        SelectObject(dc, before);
        var info = new Header { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        var bits = new byte[width * height * 4];
        GetDIBits(dc, map, 0, (uint)height, bits, ref info, 0);
        DeleteObject(map);
        DeleteDC(dc);
        ReleaseDC(0, screen);
        var client = new Point();
        ClientToScreen(hwnd, ref client);
        RenderTitle(window, bits, width, height, client.X - r.Left, client.Y - r.Top);
        for (var i = 3; i < bits.Length; i += 4) bits[i] = 255;
        var pinned = GCHandle.Alloc(bits, GCHandleType.Pinned);
        try
        {
            using var image = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, pinned.AddrOfPinnedObject(),
                new Avalonia.PixelSize(width, height), new Avalonia.Vector(96, 96), width * 4);
            using Bitmap half = image.CreateScaledBitmap(
                new Avalonia.PixelSize(Math.Max(1, width / 2), Math.Max(1, height / 2)), Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
            half.Save(file, PngBitmapEncoderOptions.Default);
        }
        finally { pinned.Free(); }
    }

    private static void RenderTitle(Window window, byte[] bits, int width, int height, int dx, int dy)
    {
        var title = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Control>()
            .FirstOrDefault(c => c.IsVisible && WindowDecorationProperties.GetElementRole(c) == WindowDecorationsElementRole.TitleBar);
        if (title == null || title.TranslatePoint(default, window) is not { } source) return;
        var scale = window.RenderScaling;
        var size = new Avalonia.PixelSize((int)(title.Bounds.Width * scale), (int)(title.Bounds.Height * scale));
        if (size.Width <= 0 || size.Height <= 0) return;
        using var image = new RenderTargetBitmap(size, new Avalonia.Vector(96 * scale, 96 * scale));
        image.Render(title);
        var strip = new byte[size.Width * size.Height * 4];
        var pinned = GCHandle.Alloc(strip, GCHandleType.Pinned);
        try { image.CopyPixels(new Avalonia.PixelRect(size), pinned.AddrOfPinnedObject(), strip.Length, size.Width * 4); }
        finally { pinned.Free(); }
        int x0 = dx + (int)(source.X * scale), y0 = dy + (int)(source.Y * scale);
        for (var y = 0; y < size.Height; y++)
        {
            var fy = y0 + y;
            if (fy < 0 || fy >= height) continue;
            var from = Math.Max(0, -x0);
            var to = Math.Min(size.Width, width - x0);
            if (to <= from) continue;
            Buffer.BlockCopy(strip, (y * size.Width + from) * 4, bits, (fy * width + x0 + from) * 4, (to - from) * 4);
        }
    }
}
