using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Textra.App.Theme;
using SkiaSharp;
using UglyToad.PdfPig;

namespace Textra.App;

// The scroll extent represents all pages. Only the viewport and its neighbours own pictures.
internal sealed class NativePdfView : Control, IPdfView, IDisposable
{
    private const long MaxRasterPixels = 3_600_000;
    private const long MaxRasterCacheBytes = 32 * 1024 * 1024;

    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Dictionary<int, Page> _pages = [];
    private readonly LinkedList<int> _recent = [];
    private readonly SemaphoreSlim _workers = new(2);
    private string _folder = "";
    private int _count, _generation, _layoutRevision;
    private double _zoom = 1, _width = 1, _ratio = 1.4142;
    private long _rasterBytes;
    private double Step => _width * _ratio + 16;
    private int Current => Math.Clamp((int)((_scroll.Offset.Y + 0.5) / Step) + 1, 1, Math.Max(1, _count));
    private int _first = 1, _last;
    private bool _loading;
    private PdfState? _state;
    private string? _leader;
    private (int Page, int Start, int End)? _selection;
    private sealed record Word(string Text, Rect Box);

    private sealed class SharedPicture(SKPicture picture)
    {
        private int _refs = 1;
        public SKPicture Picture => picture;

        public bool TryAddRef()
        {
            while (true)
            {
                int current = Volatile.Read(ref _refs);
                if (current <= 0) return false;
                if (Interlocked.CompareExchange(ref _refs, current + 1, current) == current) return true;
            }
        }

        public void Release()
        {
            if (Interlocked.Decrement(ref _refs) == 0) picture.Dispose();
        }
    }

    private sealed class Page(SharedPicture picture, byte[] hash, List<Word> words, Bitmap? raster) : IDisposable
    {
        public SharedPicture Picture { get; } = picture;
        public byte[] Hash { get; } = hash;
        public List<Word> Words { get; } = words;
        public Bitmap? Raster { get; private set; } = raster;
        public long RasterBytes { get; private set; } = BytesOf(raster);

        public static long BytesOf(Bitmap? bitmap) =>
            bitmap == null ? 0L : (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;

        public long SetRaster(Bitmap? next)
        {
            long delta = BytesOf(next) - RasterBytes;
            if (!ReferenceEquals(Raster, next)) Raster?.Dispose();
            Raster = next;
            RasterBytes = BytesOf(next);
            return delta;
        }

        public void Dispose()
        {
            Picture.Release();
            Raster?.Dispose();
            Raster = null;
            RasterBytes = 0;
        }
    }

    private static bool CanRasterize(SKRect box, int width, out int height)
    {
        if (width <= 0 || box.Width <= 0 || box.Height <= 0) { height = 0; return false; }
        height = (int)Math.Ceiling(width * box.Height / box.Width);
        return height > 0 && (long)width * height <= MaxRasterPixels;
    }

    // Decode and paint at display density off the compositor thread into an immutable Bitmap
    // so Avalonia's Skia compositor caches it without per-frame re-uploads.
    // Keep vector drawing for deeply zoomed pages and bound total cached raster bytes.
    private static Bitmap? Rasterize(SKPicture picture, int width)
    {
        var box = picture.CullRect;
        if (!CanRasterize(box, width, out int height)) return null;
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface == null) return null;
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.Scale(width / box.Width, height / box.Height);
        surface.Canvas.DrawPicture(picture);
        using var pixels = surface.PeekPixels();
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels.GetPixels(),
            new PixelSize(width, height), new Vector(96, 96), pixels.RowBytes);
    }

    private double ViewHeight => _scroll.Viewport.Height > 0 ? _scroll.Viewport.Height : _scroll.Bounds.Height;
    private int TargetRasterWidth() => (int)Math.Ceiling(_width * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1));
    internal bool Visible(int page) => _fresh.Contains(page) &&
        (page - 1) * Step < _scroll.Offset.Y + _scroll.Viewport.Height && page * Step > _scroll.Offset.Y;
    private int _drawnPage;
    internal bool CurrentPageDrawn => _drawnPage == Current && Visible(Current);
    internal int WordCount(int page) => _pages.GetValueOrDefault(page)?.Words.Count ?? 0;
    public Control Control => _scroll;
    public event Action<PreviewMessage>? Message;
    public Task ConfigureKeys(string? leader) { _leader = leader; return Task.CompletedTask; }

    internal NativePdfView()
    {
        Focusable = true;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        _scroll.Content = this;
        _prefetch.Tick += (_, _) =>
        {
            _prefetch.Stop();
            if (_loading || _count == 0) return;
            for (int n = _first; n <= _last; n++)
                if (!_fresh.Contains(n)) _ = LoadPage(n, _generation);
        };
        _reraster.Tick += (_, _) =>
        {
            _reraster.Stop();
            if (_loading || _count == 0) return;
            int targetWidth = TargetRasterWidth();
            var (visFirst, visLast) = VisibleRange();
            for (int n = visFirst; n <= visLast; n++)
                if (_pages.TryGetValue(n, out var page) &&
                    page.Raster?.PixelSize.Width != targetWidth &&
                    CanRasterize(page.Picture.Picture.CullRect, targetWidth, out _))
                    _ = RerasterPage(n, page, targetWidth, _generation);
        };
        _scroll.SizeChanged += (_, _) => Resize(_zoom, 0);
        _scroll.ScrollChanged += (_, _) => UpdatePages();
        _scroll.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            Resize(_zoom * Math.Pow(1.1, e.Delta.Y), e.GetPosition(_scroll).Y);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        PointerPressed += (_, e) =>
        {
            Focus();
            _selection = Hit(e.GetPosition(this)) is { } hit ? (hit.page, hit.word, hit.word) : null;
            e.Pointer.Capture(this);
            InvalidateVisual();
        };
        PointerMoved += (_, e) =>
        {
            if (e.Pointer.Captured == this && _selection is { } s && Hit(e.GetPosition(this)) is { } hit && hit.page == s.Page)
            {
                _selection = (s.Page, s.Start, hit.word);
                InvalidateVisual();
            }
        };
        PointerReleased += (_, e) => e.Pointer.Capture(null);
        _scroll.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control) && _selection is { } s &&
                _pages.TryGetValue(s.Page, out var p) && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                e.Handled = true;
                await clipboard.SetTextAsync(string.Join(" ", Selected(p, s.Start, s.End).Select(w => w.Text)));
            }
            else if (e.Key == Key.Escape || (_leader != null && e.KeySymbol == _leader))
            {
                e.Handled = true;
                Message?.Invoke(new PreviewFocus(e.Key == Key.Escape));
            }
        };
    }

    private (int First, int Last) VisibleRange()
    {
        if (_count <= 0) return (1, 0);
        int visFirst = Math.Clamp((int)(_scroll.Offset.Y / Step) + 1, 1, _count);
        int visLast = Math.Clamp((int)((_scroll.Offset.Y + ViewHeight) / Step) + 1, visFirst, _count);
        return (visFirst, visLast);
    }

    private static IEnumerable<Word> Selected(Page page, int a, int b) =>
        page.Words.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1);

    private (int page, int word)? Hit(Point point)
    {
        int n = (int)(point.Y / Step) + 1;
        if (!_pages.TryGetValue(n, out var page)) return null;
        var local = new Point(point.X / _width, (point.Y - (n - 1) * Step) / (Step - 16));
        int word = page.Words.FindIndex(w => w.Box.Contains(local));
        return word < 0 ? null : (n, word);
    }

    private void Resize(double zoom, double anchor)
    {
        double position = (_scroll.Offset.Y + anchor) / Step;
        _zoom = Math.Clamp(zoom, .3, 4);
        Width = _width = Math.Max(1, _scroll.Bounds.Width - 48) * _zoom;
        Height = Step * _count;
        SetPosition(position * Step - anchor);
        UpdatePages();
    }

    private bool SetPosition(double y)
    {
        int revision = ++_layoutRevision;
        var before = _scroll.Offset;
        _scroll.Offset = new Vector(_scroll.Offset.X, y);
        // Offset is clamped against the old extent until the next arrange pass.
        if (y > _scroll.Offset.Y + 1 && Height > _scroll.Extent.Height)
            Dispatcher.UIThread.Post(() =>
            {
                if (revision == _layoutRevision) _scroll.Offset = new Vector(_scroll.Offset.X, y);
            }, DispatcherPriority.Loaded);
        return _scroll.Offset != before;
    }

    public async Task Load(Uri folder, int pages, long version)
    {
        int generation = ++_generation;
        _selection = null;
        if (_folder != folder.LocalPath) { Clear(); _scroll.Offset = default; }
        _folder = folder.LocalPath;
        _count = pages;
        _state = null;
        _fresh.Clear();
        if (pages == 0) Clear();
        _loading = true;
        Resize(_zoom, 0);
        try
        {
            // The first page may arrive in the same turn that attached the viewer.
            // Wait for its actual viewport before choosing the cached raster size.
            if (_scroll.Bounds.Width < 50 && _scroll.IsEffectivelyVisible)
                await Dispatcher.UIThread.InvokeAsync(() => _scroll.UpdateLayout(), DispatcherPriority.Loaded);
            if (generation != _generation) return;
            await LoadPage(Current, generation);
            if (generation != _generation) return;
            if (_pages.TryGetValue(Current, out var page))
                _ratio = page.Picture.Picture.CullRect.Height / page.Picture.Picture.CullRect.Width;
            Resize(_zoom, 0);
        }
        finally
        {
            if (generation == _generation) { _loading = false; UpdatePages(); }
        }
    }

    private readonly HashSet<(int, int)> _pending = [];
    private readonly HashSet<(int, int)> _pendingReraster = [];
    private readonly HashSet<int> _fresh = [];
    private readonly DispatcherTimer _prefetch = new() { Interval = TimeSpan.FromMilliseconds(125) };
    private readonly DispatcherTimer _reraster = new() { Interval = TimeSpan.FromMilliseconds(80) };

    private void TrimRasterBudget()
    {
        if (_rasterBytes <= MaxRasterCacheBytes) return;
        var (visFirst, visLast) = VisibleRange();
        for (var node = _recent.Last; node != null && _rasterBytes > MaxRasterCacheBytes; node = node.Previous)
        {
            int n = node.Value;
            if (n >= visFirst && n <= visLast) continue;
            if (_pages.TryGetValue(n, out var page) && page.Raster != null)
                _rasterBytes += page.SetRaster(null);
        }
    }

    private bool _active = true;

    // Keep the page index and scroll position, but release decoded pages while hidden.
    internal void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        if (active) { UpdatePages(); return; }
        _prefetch.Stop();
        _reraster.Stop();
        ++_generation;
        _loading = false;
        Clear();
        InvalidateVisual();
    }

    private void UpdatePages()
    {
        if (!_active || _loading || _count == 0 || _scroll.Bounds.Width < 50) return;
        _first = Math.Max(1, Current - 1);
        _last = Math.Min(_count, Current + 2 + (int)(_scroll.Bounds.Height / Step));
        for (int n = _last; n >= _first; n--)
        {
            _recent.Remove(n);
            _recent.AddFirst(n);
        }
        _recent.Remove(Current);
        _recent.AddFirst(Current);
        while (_recent.Count > _last - _first + 7)
        {
            int n = _recent.Last!.Value;
            _recent.RemoveLast();
            if (_pages.Remove(n, out var old))
            {
                _rasterBytes -= old.RasterBytes;
                old.Dispose();
            }
            _fresh.Remove(n);
        }
        // A far jump should not compete with decoding another graphics-heavy
        // page that has never been on screen. Warm neighbours once scrolling settles.
        _prefetch.Stop();
        _prefetch.Start();
        var (visFirst, visLast) = VisibleRange();
        int targetWidth = TargetRasterWidth();
        bool needsReraster = false;
        for (int n = visFirst; n <= visLast; n++)
        {
            if (!_fresh.Contains(n)) _ = LoadPage(n, _generation);
            else if (_pages.TryGetValue(n, out var page))
            {
                QueueText(n, page);
                if (page.Raster?.PixelSize.Width != targetWidth &&
                    CanRasterize(page.Picture.Picture.CullRect, targetWidth, out _))
                    needsReraster = true;
            }
        }
        if (needsReraster)
        {
            _reraster.Stop();
            _reraster.Start();
        }
        var state = new PdfState(Current, _count, (int)Math.Round(_zoom * 100));
        if (state != _state) Message?.Invoke(_state = state);
        InvalidateVisual();
    }

    private async Task RerasterPage(int n, Page page, int width, int generation)
    {
        if (!_pendingReraster.Add((n, width))) return;
        if (!page.Picture.TryAddRef()) { _pendingReraster.Remove((n, width)); return; }
        await _workers.WaitAsync();
        try
        {
            if (generation != _generation || _pages.GetValueOrDefault(n) != page || TargetRasterWidth() != width)
                return;
            var raster = await Task.Run(() => Rasterize(page.Picture.Picture, width));
            if (generation != _generation || _pages.GetValueOrDefault(n) != page || TargetRasterWidth() != width)
            {
                raster?.Dispose();
                return;
            }
            _rasterBytes += page.SetRaster(raster);
            TrimRasterBudget();
            if (Visible(n)) InvalidateVisual();
        }
        finally
        {
            page.Picture.Release();
            _workers.Release();
            _pendingReraster.Remove((n, width));
        }
    }

    private async Task LoadPage(int n, int generation)
    {
        if (!_active || n > _count || !_pending.Add((n, generation))) return;
        await _workers.WaitAsync();
        try
        {
            bool Needed() => generation == _generation && (_loading || n >= _first && n <= _last);
            if (!Needed()) return;
            var folder = _folder;
            var width = TargetRasterWidth();
            _pages.TryGetValue(n, out var previous);
            var previousWidth = previous?.Raster?.PixelSize.Width;
            bool heldPrevious = previous != null && previous.Picture.TryAddRef();
            try
            {
                var (result, reusedBitmap) = await Task.Run(() =>
                {
                    var bytes = File.ReadAllBytes(Path.Combine(folder, $"p{n}.svg"));
                    var hash = System.Security.Cryptography.SHA256.HashData(bytes);
                    if (heldPrevious && previous!.Hash.AsSpan().SequenceEqual(hash))
                    {
                        bool rasterOk = previousWidth == width ||
                            (previousWidth == null && !CanRasterize(previous.Picture.Picture.CullRect, width, out _));
                        return (previous, rasterOk ? null : Rasterize(previous.Picture.Picture, width));
                    }
                    var picture = TypstPage.Read(bytes);
                    var shared = new SharedPicture(picture);
                    try { return (new Page(shared, hash, [], Rasterize(picture, width)), (Bitmap?)null); }
                    catch { shared.Release(); throw; }
                });
                if (!Needed() || (previous != null && !_pages.ContainsKey(n)))
                {
                    reusedBitmap?.Dispose();
                    if (result != previous) result.Dispose();
                    return;
                }
                if (result == previous)
                {
                    if (reusedBitmap != null) _rasterBytes += previous.SetRaster(reusedBitmap);
                }
                else
                {
                    if (previous != null)
                    {
                        _rasterBytes -= previous.RasterBytes;
                        previous.Dispose();
                    }
                    _pages[n] = result;
                    _rasterBytes += result.RasterBytes;
                }
                TrimRasterBudget();
                _fresh.Add(n);
                if (Visible(n)) InvalidateVisual();
                QueueText(n, result);
            }
            finally
            {
                if (heldPrevious) previous!.Picture.Release();
            }
        }
        catch (Exception ex)
        {
            if (generation == _generation && _loading && n == Current) throw;
            System.Diagnostics.Trace.TraceError(ex.ToString());
        }
        finally { _workers.Release(); _pending.Remove((n, generation)); }
    }

    private readonly HashSet<Page> _reading = [];
    private async void QueueText(int n, Page page)
    {
        if (page.Words.Count != 0 || !Visible(n) || !_reading.Add(page)) return;
        try { await ReadText(_folder, n, _generation, page); }
        finally { _reading.Remove(page); }
    }

    private readonly SemaphoreSlim _textWorker = new(1);
    private async Task ReadText(string folder, int n, int generation, Page page)
    {
        // Avoid opening the PDF for every page crossed during rapid navigation.
        await Task.Delay(180);
        if (!Visible(n) || generation != _generation) return;
        await _textWorker.WaitAsync();
        try
        {
            bool Needed() => generation == _generation && _pages.GetValueOrDefault(n) == page;
            if (!Needed()) return;
            var words = await Task.Run(() =>
            {
                using var input = new FileStream(Path.Combine(folder, "text.pdf"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var pdf = PdfDocument.Open(input);
                var p = pdf.GetPage(n);
                return p.GetWords().Select(word =>
                {
                    var r = word.BoundingBox;
                    return new Word(word.Text, new Rect(r.Left / p.Width, 1 - r.Top / p.Height, r.Width / p.Width, r.Height / p.Height));
                }).ToList();
            });
            if (Needed()) page.Words.AddRange(words);
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
        finally { _textWorker.Release(); }
    }

    public override void Render(DrawingContext context)
    {
        var (visFirst, visLast) = VisibleRange();
        _drawnPage = 0;
        int targetWidth = TargetRasterWidth();
        for (int n = visFirst; n <= visLast; n++)
        {
            var rect = new Rect(0, (n - 1) * Step, _width, Step - 16);
            context.FillRectangle(Brushes.White, rect);
            if (!_pages.TryGetValue(n, out var page)) continue;
            if (page.Raster is { } raster &&
                (raster.PixelSize.Width == targetWidth || CanRasterize(page.Picture.Picture.CullRect, targetWidth, out _)))
                context.DrawImage(raster, rect);
            else if (DrawPage.TryCreate(rect, page.Picture) is { } draw)
                context.Custom(draw);
            if (n == Current) _drawnPage = n;
            if (_selection is { } s && s.Page == n)
                foreach (var word in Selected(page, s.Start, s.End))
                {
                    var b = word.Box;
                    context.FillRectangle(Highlight, new Rect(b.X * rect.Width, rect.Y + b.Y * rect.Height, b.Width * rect.Width, b.Height * rect.Height));
                }
        }
    }

    private static readonly IBrush Highlight = new SolidColorBrush(Color.FromArgb(90, 40, 130, 245));

    private sealed class DrawPage : ICustomDrawOperation
    {
        public Rect Bounds { get; }
        private readonly SharedPicture _picture;

        private DrawPage(Rect rect, SharedPicture picture)
        {
            Bounds = rect;
            _picture = picture;
        }

        public static DrawPage? TryCreate(Rect rect, SharedPicture picture) =>
            picture.TryAddRef() ? new DrawPage(rect, picture) : null;

        public bool HitTest(Point p) => Bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() => _picture.Release();
        public void Render(ImmediateDrawingContext context)
        {
            using var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>()?.Lease();
            if (lease == null) return;
            var canvas = lease.SkCanvas;
            var pic = _picture.Picture;
            using var restore = new SKAutoCanvasRestore(canvas);
            canvas.Translate(0, (float)Bounds.Y);
            canvas.Scale((float)Bounds.Width / pic.CullRect.Width, (float)Bounds.Height / pic.CullRect.Height);
            canvas.DrawPicture(pic);
        }
    }

    private void Clear()
    {
        _selection = null;
        foreach (var page in _pages.Values) page.Dispose();
        _pages.Clear();
        _recent.Clear();
        _fresh.Clear();
        _rasterBytes = 0;
        _first = 1; _last = 0;
    }

    internal void Reset()
    {
        _active = true;
        _prefetch.Stop();
        _reraster.Stop();
        ++_generation;
        ++_layoutRevision;
        _count = 0;
        _loading = false;
        _selection = null;
        _scroll.Offset = default;
        Clear();
        InvalidateVisual();
    }

    public void Dispose() => Reset();
    public Task Scroll(int pixels) { _scroll.Offset += new Vector(0, pixels); return Task.CompletedTask; }
    public Task GoTo(int page)
    {
        // ScrollChanged is deferred and can be coalesced during rapid backtracking.
        // Invalidate the retained drawing as soon as the target changes.
        _drawnPage = 0;
        SetPosition((Math.Clamp(page, 1, Math.Max(1, _count)) - 1) * Step);
        UpdatePages();
        return Task.CompletedTask;
    }
    public Task Previous() => GoTo(Current - 1);
    public Task Next() => GoTo(Current + 1);
    public Task ZoomIn() { Resize(_zoom * 1.15, 0); return Task.CompletedTask; }
    public Task ZoomOut() { Resize(_zoom / 1.15, 0); return Task.CompletedTask; }
    public Task Fit() { Resize(1, 0); return Task.CompletedTask; }
}
