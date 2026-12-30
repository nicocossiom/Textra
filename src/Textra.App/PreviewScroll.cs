using System.Text.Json;

namespace Textra.App;

/// <summary>Synchronizes the active editor and the visible preview. Newer scroll events win over pending position reads.</summary>
internal sealed class PreviewScroll(Settings settings, Func<IEditorHost> editor, Func<IHelpBrowser?> web,
    Func<bool> pdfShows, Action<int?> followPdf)
{
    /// <summary>
    /// What shows at the top of the editor, in Markdown lines with decimals; the preview shows the same at its top.
    /// Without it (a topic just opened) both start from the top.
    /// </summary>
    internal sealed record Offset(double Line, bool Top, bool Bottom)
    {
        public static Offset From(JsonElement r) => new(
            r.GetProperty("line").GetDouble(),
            r.TryGetProperty("top", out var a) && a.GetBoolean(),
            r.TryGetProperty("bottom", out var b) && b.GetBoolean());
    }

    private Offset? _offset;
    private long _revision;
    private bool Enabled => settings.PreviewFollows && settings.ShowPreview;

    public void ResetTop()
    {
        _revision++;
        _offset = new(0, true, false);
    }

    public Task FromEditor(JsonElement message)
    {
        _revision++;
        _offset = Offset.From(message);
        return ScrollPreview();
    }

    public async Task FromPreview(HelpScroll message)
    {
        if (!Enabled || pdfShows()) return;
        _revision++;
        _offset = new(message.Line, message.Top, message.Bottom);
        try { await editor().ScrollTo(_offset); }
        catch (Exception) { } // Browser closed or navigating.
    }

    private async Task ScrollPreview()
    {
        if (!Enabled) return;
        if (pdfShows()) { FollowPdf(); return; }
        if (_offset is { } d && web() is { Control.IsVisible: true } view)
            try { await view.ScrollTo(d); }
            catch (Exception) { } // A loading preview retries on ready.
    }

    public async Task Refresh()
    {
        if (!Enabled) return;
        var source = editor();
        var revision = ++_revision;
        try
        {
            var position = await source.Position();
            if (revision != _revision || source != editor()) return;
            if (position != null) _offset = position;
        }
        catch (Exception) { return; }
        await ScrollPreview();
    }

    public void FollowPdf()
    {
        if (Enabled && pdfShows())
            followPdf(_offset is { Top: true } ? 0 : _offset is { } d ? (int)Math.Floor(d.Line) : null);
    }
}
