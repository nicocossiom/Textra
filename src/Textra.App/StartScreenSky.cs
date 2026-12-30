using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Textra.App.Theme;

namespace Textra.App;

/// <summary>A paper wash across the start screen. Render on palette changes and stretch with the window.</summary>
internal sealed class StartScreenSky : Control
{
    private static readonly StyledProperty<Palette?> PaletteProperty =
        AvaloniaProperty.Register<StartScreenSky, Palette?>("Palette");
    private Bitmap? _paper;

    public StartScreenSky()
    {
        Bind(PaletteProperty, this.GetResourceObservable("CurrentPalette"));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != PaletteProperty) return;
        _paper?.Dispose();
        _paper = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (GetValue(PaletteProperty) is { } palette)
            context.DrawImage(_paper ??= Paper(palette), new Rect(Bounds.Size));
    }

    private static Bitmap Paper(Palette palette)
    {
        const int width = 1140, height = 960;
        var dark = palette.Dark;
        var canvas = Color.Parse(palette.Canvas);
        var line = Color.Parse(palette.Line);
        static Color Mix(Color a, Color b, double amount)
        {
            byte Blend(byte x, byte y) => (byte)(x + (y - x) * amount);
            return Color.FromRgb(Blend(a.R, b.R), Blend(a.G, b.G), Blend(a.B, b.B));
        }
        var top = dark ? Mix(canvas, Color.Parse("#020408"), .78)
            : Mix(canvas, Color.Parse("#A6CFF2"), palette.Id == "light" ? 1 : .28);
        var bottom = dark ? Mix(line, Color.Parse("#263647"), .26)
            : Mix(canvas, Color.Parse("#FFF4E4"), .85);
        var dawn = Color.Parse("#CF8B57");
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var buffer = bitmap.Lock();
        var random = new Random(17);
        var row = new byte[width * 4];
        var strokes = new double[width + height * 2];
        for (int i = 0; i < strokes.Length; i++) strokes[i] = random.NextDouble() - .5;
        for (int y = 0; y < height; y++)
        {
            double altitude = (double)y / height;
            // First light is confined to the horizon, strongest just right of centre.
            double horizon = dark ? .34 * Math.Pow(altitude, 12) : 0;
            for (int x = 0; x < width; x++)
            {
                double t = altitude * (dark ? 1 : 1.3);
                t = Math.Clamp(t + .06 * Math.Sin(x * .006 + t) + .025 * Math.Sin(x * .017 + 3 * t), 0, 1);
                if (dark) t *= t;
                double offset = ((double)x / width - .68) * 3.2;
                double glow = horizon / (1 + offset * offset);
                var grain = (random.NextDouble() + random.NextDouble() - 1) * 17 + strokes[x + 2 * y] * 6;
                if (dark) grain *= .45 + .4 * t;
                byte Channel(byte a, byte b, byte warm) =>
                    (byte)Math.Clamp((a + (b - a) * t) * (1 - glow) + warm * glow + grain, 0, 255);
                row[x * 4] = Channel(top.B, bottom.B, dawn.B);
                row[x * 4 + 1] = Channel(top.G, bottom.G, dawn.G);
                row[x * 4 + 2] = Channel(top.R, bottom.R, dawn.R);
                row[x * 4 + 3] = 255;
            }
            Marshal.Copy(row, 0, buffer.Address + y * buffer.RowBytes, row.Length);
        }
        return bitmap;
    }
}
