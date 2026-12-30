using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;

namespace Textra.App;

internal static class AppIcons
{
    private static readonly Dictionary<string, (Bitmap Logo, WindowIcon Icon)> Icons = new();

    internal static void Apply(Application app, string preference)
    {
        var style = preference switch
        {
            "soft-sky" or "soft-night" or "dove" => preference,
            _ => app.ActualThemeVariant == ThemeVariant.Dark ? "soft-night" : "soft-sky"
        };
        var images = Get(style);
        app.Resources["TextraLogo"] = images.Logo;
        app.Resources["TextraWindowIcon"] = images.Icon;
    }

    internal static Bitmap Preview(string style) => Get(style).Logo;
    internal static Bitmap Dove => Get("dove").Logo;

    private static (Bitmap Logo, WindowIcon Icon) Get(string style)
    {
        if (!Icons.TryGetValue(style, out var images))
        {
            Stream Open(string extension) => AssetLoader.Open(new Uri($"avares://Textra.Desktop/Assets/{style}.{extension}"));
            using var png = Open("png");
            using var ico = Open("ico");
            Icons[style] = images = (new Bitmap(png), new WindowIcon(ico));
        }
        return images;
    }
}
