using Avalonia;

namespace Textra.App;

internal static class Program
{
    /// <summary>Command-line options: [project folder] [--prueba &lt;results folder&gt;].</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // install, update and uninstall with Velopack: handles its commands and exits; otherwise it does nothing
        if (OperatingSystem.IsWindows()) StartWindowsUpdater();
        else Velopack.VelopackApp.Build().Run();
        L.Init();
        // an error nothing caught closes the app: it is written to app.log first, to know why
        AppDomain.CurrentDomain.UnhandledException += (_, e) => MainWindow.Register($"closed by an error: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => MainWindow.Register($"error in background work: {e.Exception}");
        MainWindow.Register($"started {typeof(Program).Assembly.GetName().Version}");
        try
        {
            var code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            MainWindow.Register($"closed ({code})");
            return code;
        }
        catch (Exception e)
        {
            MainWindow.Register($"closed by an error: {e}");
            throw;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void StartWindowsUpdater()
    {
        Velopack.VelopackApp.Build()
            .OnAfterInstallFastCallback(_ => CommandLinePath.Add())
            .OnBeforeUninstallFastCallback(_ => CommandLinePath.Remove())
            .Run();
        try { if (CommandLinePath.Installed) CommandLinePath.Add(); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
        // Keep the Windows graphics driver and ANGLE allocation out of the default editing session.
        if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("TEXTRA_GPU") != "1")
            builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
        return builder;
    }
}
