using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Textra.App.Theme;

namespace Textra.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var settings = Settings.Read();
        Themes.Accent = settings.Accent;
        Themes.AccentSelection = settings.AccentSelection;
        Themes.Apply(this, settings.Theme);
        AppIcons.Apply(this, settings.AppIcon);
        ActualThemeVariantChanged += (_, _) => AppIcons.Apply(this, settings.AppIcon);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow(settings, desktop.Args ?? []);
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
