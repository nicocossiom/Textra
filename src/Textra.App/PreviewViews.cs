namespace Textra.App;

internal interface IImageRefreshTarget
{
    Task RefreshImage(string file);
}

internal interface IPreviewView
{
    Avalonia.Controls.Control Control { get; }
    event Action<PreviewMessage>? Message;
    Task ConfigureKeys(string? leader);
    Task Scroll(int pixels);
}

internal interface IPdfView : IPreviewView
{
    Task Load(Uri folder, int pages, long version);
    Task GoTo(int page);
    Task Previous();
    Task Next();
    Task ZoomIn();
    Task ZoomOut();
    Task Fit();
}
