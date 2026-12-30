using Textra.App.Theme;

namespace Textra.App;

internal abstract class PreviewBrowser : WebViewHost<PreviewMessage>, IPreviewView
{
    public Task ConfigureKeys(string? leader) => Execute(StudioHost.ConfigurePreview(leader));
    public Task Scroll(int pixels) => Execute(StudioHost.Scroll(pixels));
}

internal interface IHelpBrowser : IPreviewView, IImageRefreshTarget
{
    void Navigate(Uri address);
    Task Back();
    Task Forward();
    Task<bool> ChangePage(HelpPage page);
    Task ScrollTo(PreviewScroll.Offset position);
}

internal sealed class HelpBrowser : PreviewBrowser, IHelpBrowser
{
    public Task Back() => Execute("history.back()");
    public Task Forward() => Execute("history.forward()");
    public Task RefreshImage(string file) => Execute(StudioHost.RefreshImage(file));
    public async Task<bool> ChangePage(HelpPage page) =>
        await Execute(BrowserScript.Call("window.changePage?.", page)) == "true";
    public Task ScrollTo(PreviewScroll.Offset p) =>
        Execute(BrowserScript.Call("window.scrollToLine?.", p.Line, p.Top, p.Bottom));
}
