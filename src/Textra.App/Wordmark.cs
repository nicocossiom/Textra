using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Textra.App;

/// <summary>Upright lettering on a 283 × 88 grid. One stroke of the x forms a bookmark.</summary>
public sealed class Wordmark : Control
{
    private static readonly Geometry Letters = Geometry.Parse("""
        M 2 17 Q 2 9 10 9 H 62 V 15 Q 62 22 55 22 H 39 V 76 H 24 V 22 H 2 Z

        M 94 55 H 57 Q 59 67 72 67 Q 81 67 88 61 L 93 70
        Q 84 78 71 78 C 34 78 34 23 69 23 Q 95 23 94 55 Z
        M 57 46 H 81 Q 80 34 69 34 Q 59 34 57 46 Z

        M 133 25 H 149 L 113 76 H 97 Z

        M 150 25 H 158 V 14 L 172 9 V 25 H 187 V 36 H 172 V 58
        Q 172 70 186 64 L 188 75 Q 158 85 158 59 V 36 H 150 Z

        M 194 76 V 25 H 207 V 34 Q 213 22 228 24 L 227 38
        Q 208 36 208 54 V 76 Z

        M 233 30 Q 242 23 256 23 Q 279 23 279 45 V 76 H 266 V 70
        C 257 83 230 80 230 62 Q 230 44 257 44 H 265
        Q 265 28 238 40 Z
        M 265 53 H 257 Q 244 53 244 61 C 244 72 265 69 265 56 Z
        """);

    private static readonly Geometry Ribbon = Geometry.Parse("""
        M 96 25 H 112 L 151 81 L 140 77 L 137 85 Z
        """);

    private static readonly IBrush Blue = Brush.Parse("#153660"), Cream = Brush.Parse("#FFF2D9");
    private static readonly IBrush Red = Brush.Parse("#EB341C");

    public Wordmark()
    {
        Avalonia.Automation.AutomationProperties.SetName(this, "Textra");
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        var scale = Math.Min(Bounds.Width / 283, Bounds.Height / 88);
        using var transform = context.PushTransform(Matrix.CreateScale(scale, scale));
        context.DrawGeometry(dark ? Cream : Blue, null, Letters);
        context.DrawGeometry(Red, null, Ribbon);
    }
}
