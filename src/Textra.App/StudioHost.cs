using Textra.Engine;

namespace Textra.App;

/// <summary>Installs the shared browser helpers on navigation. Frequent input only sends the call.</summary>
internal static class StudioHost
{
    private static readonly string Install = Html.Resource("host.js") + "\n";

    public static string ConfigurePreview(string? leader) =>
        Install + BrowserScript.Call("window.studioHost.previewKeys", leader);

    public static string Theme(string css, string selection) =>
        Install + BrowserScript.Call("window.studioHost.theme", css, selection);

    public static string RefreshImage(string file) =>
        Install + BrowserScript.Call("window.studioHost.refreshImage", file);

    public static string Scroll(int distance) => BrowserScript.Call("window.studioHost?.scroll", distance);
    public const string Blur = "window.studioHost?.blur()";
}
