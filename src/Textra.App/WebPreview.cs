using Avalonia.Controls;
using Textra.Engine;

namespace Textra.App;

/// <summary>Creates one browser on demand and keeps the current preview alive across edits.</summary>
internal sealed class WebPreview(Panel slot, Action<PreviewMessage> receive, Func<Task> follow)
{
    private const string SitePrefix = "site:";
    private IHelpBrowser? _view;
    public IHelpBrowser? Existing => _view;
    public IHelpBrowser View
    {
        get
        {
            if (_view != null) return _view;
            _view = new HelpBrowser();
            _view.Message += receive;
            slot.Children.Add(_view.Control);
            return _view;
        }
    }

    private int _generation;
    private Manual? _siteManual;
    private bool _siteDark;
    private string? _siteStyle;
    private Manual? _bodyCacheManual;
    private const int MaxBodyChars = 2 * 1024 * 1024;
    private int _bodyChars;
    private void ClearBodies()
    {
        _bodyCache.Clear();
        _bodyChars = 0;
    }

    private readonly Dictionary<string, (string BaseHref, string Body)> _bodyCache = new(StringComparer.Ordinal);
    private static readonly System.Text.RegularExpressions.Regex DataRootPattern = new("<body data-root=\"([^\"]*)\"", System.Text.RegularExpressions.RegexOptions.Compiled);
    public string? Page { get; private set; }
    public void Invalidate() { _generation++; Page = null; _siteManual = null; _bodyCacheManual = null; ClearBodies(); }

    public void Dispose()
    {
        Invalidate();
        if (_view != null)
        {
            _view.Message -= receive;
            slot.Children.Remove(_view.Control);
            (_view as IDisposable)?.Dispose();
            _view = null;
        }
        if (_previewFile != null)
        {
            try { File.Delete(_previewFile); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            _previewFile = null;
        }
    }

    public async Task Render(Manual manual, string topic, bool shared, Topic? siteTopic, bool dark, string style, IAutomation? automation, bool atTop = false)
    {
        var generation = ++_generation;
        bool Current() => generation == _generation;
        if (siteTopic != null)
        {
            await PreviewInSite(manual, siteTopic, dark, style, Current, automation?.Busy(L.T("Preview_BusyFullHelp")));
            return;
        }
        string html;
        if (shared)
        {
            html = $"<!doctype html><meta charset=\"utf-8\"><body style=\"font:13px Segoe UI;color:#666;padding:24px\">{System.Net.WebUtility.HtmlEncode(L.T("Preview_SharedContent"))}</body>";
        }
        else
        {
            if (!ReferenceEquals(_bodyCacheManual, manual))
            {
                _bodyCacheManual = manual;
                ClearBodies();
            }
            if (!_bodyCache.TryGetValue(topic, out var rendered))
            {
                rendered = await Task.Run(() => Html.PreviewBody(manual, topic));
                if (!Current()) return;
                int chars = rendered.BaseHref.Length + rendered.Body.Length;
                if (chars <= MaxBodyChars)
                {
                    if (_bodyCache.Count >= 64 || _bodyChars + chars > MaxBodyChars) ClearBodies();
                    _bodyCache[topic] = rendered;
                    _bodyChars += chars;
                }
            }
            var otherPage = Page != topic;
            // the view is not reloaded: the content is changed in place, without flicker; on changing topic, from the top
            if (Page != null && !Page.StartsWith(SitePrefix, StringComparison.Ordinal))
            {
                var updated = await ChangeBodyInPlace(rendered.BaseHref, rendered.Body, otherPage, dark);
                if (!Current()) return;
                if (updated)
                {
                    Page = topic;
                    if (!(otherPage && atTop)) await follow();
                    return;
                }
            }
            html = Html.PreviewDocument(manual, rendered.BaseHref, rendered.Body, dark);
        }

        if (!Current()) return;
        // one file per load: two loads in a row do not write the same one at once, nor the one the browser is still reading
        string folder = Path.Combine(Settings.Folder, "preview");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, $"preview-{Environment.ProcessId}-{GetHashCode()}-{Interlocked.Increment(ref _previewLoads)}.html");
        await File.WriteAllTextAsync(file, html + style);
        if (!Current()) { File.Delete(file); return; }
        Page = topic;
        View.Navigate(new Uri(file));
        string? previous = _previewFile;
        _previewFile = file;
        if (previous != null)
        {
            try { File.Delete(previous); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private int _previewLoads;
    private string? _previewFile;

    /// <summary>
    /// The topic inside the full help, with its index and its search. The site is rebuilt in a folder of its own on
    /// every change; if the page is the same only its content changes, without losing the position.
    /// </summary>
    // in a folder with a short path: the browser does not open files with paths over 260 characters, and the help's
    // pages repeat the topics' folder structure
    // one folder per window ("New window" opens another in the same process), with a short path: the embedded
    // browser does not open file:// pages over 260 characters
    public readonly string PreviewSite = Path.Combine(Path.GetTempPath(), $"textra-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..6]}");
    private readonly SemaphoreSlim _buildingSite = new(1, 1);

    private async Task PreviewInSite(Manual m, Topic t, bool dark, string style, Func<bool> Current, IDisposable? busy)
    {
        var site = PreviewSite;

        var file = Path.Combine(site, t.HtmlPage);
        using (busy)
        {
            // two saves in a row do not build into the same folder at once
            await _buildingSite.WaitAsync();
            try
            {
                if (!Current()) return;
                // Skip rebuilding all pages when switching topics within the same manual snapshot and theme.
                var needsBuild = !ReferenceEquals(_siteManual, m) || _siteDark != dark || _siteStyle != style || !File.Exists(file);
                if (needsBuild)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    await Task.Run(() => Html.Build(m, site, preview: true, dark: dark));
                    if (!Current()) return;
                    _siteManual = m;
                    _siteDark = dark;
                    _siteStyle = style;
                    MainWindow.Register($"whole help in {clock.ElapsedMilliseconds} ms");
                }
            }
            finally { _buildingSite.Release(); }
        }
        // while it was building, the topic may have changed or the full help been switched off
        if (!Current()) return;
        var key = SitePrefix + t.RelativePath;
        // inside the help the page is not reloaded on changing topic either: the index and the text change
        if (Page?.StartsWith(SitePrefix, StringComparison.Ordinal) == true && File.Exists(file))
        {
            var html = await File.ReadAllTextAsync(file);
            if (!Current()) return;
            var updated = await ChangeInPlace(html, new Uri(file).AbsoluteUri, Page != key, dark);
            if (!Current()) return;
            if (updated)
            {
                Page = key;
                await follow();
                return;
            }
        }
        if (File.Exists(file) && style.Length > 0)
        {
            var existing = await File.ReadAllTextAsync(file);
            if (!existing.EndsWith(style, StringComparison.Ordinal))
                await File.AppendAllTextAsync(file, style);
        }
        Page = key;
        var uri = new Uri(new Uri(file).AbsoluteUri + "?" + Environment.TickCount64);
        MainWindow.Register("whole help: " + uri.AbsoluteUri);
        View.Navigate(uri);
    }

    private async Task<bool> ChangeBodyInPlace(string baseHref, string main, bool otherPage, bool dark)
    {
        var data = new HelpPage(baseHref, null, main, "", null, otherPage, dark);
        try { return await View.ChangePage(data); }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Puts the content of <paramref name="html"/> (text, index, title and base address for relative paths) into the
    /// open page without reloading it. False if that was not possible and it has to be loaded.
    /// </summary>
    private async Task<bool> ChangeInPlace(string html, string baseHref, bool otherPage, bool dark)
    {
        static string? Between(string html, string opens, string closing)
        {
            var from = html.IndexOf(opens, StringComparison.Ordinal);
            if (from < 0) return null;
            from = html.IndexOf('>', from) + 1;
            var to = html.IndexOf(closing, from, StringComparison.Ordinal);
            return to > from ? html[from..to] : null;
        }
        var main = Between(html, "<main", "</main>");
        if (main == null) return false;
        var data = new HelpPage(baseHref, Between(html, "<nav id=\"contents\"", "</nav>"), main,
            System.Net.WebUtility.HtmlDecode(Between(html, "<title", "</title>") ?? ""),
            DataRootPattern.Match(html) is { Success: true } r ? r.Groups[1].Value : null,
            otherPage, dark);
        try { return await View.ChangePage(data); }
        catch (Exception) { return false; }
    }

}
