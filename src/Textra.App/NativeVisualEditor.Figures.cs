using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Textra.Engine;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    [GeneratedRegex(@"\s+(?:""width=\d+%""|'width=\d+%'|\(width=\d+%\))(?=\s*\)$)")]
    private static partial Regex FigureWidthSuffixPattern();

    private static readonly Cursor ResizeCursor = new(StandardCursorType.BottomRightCorner);
    private const long MaxFigureCacheBytes = 8 * 1024 * 1024;

    private readonly record struct FigureCacheKey(string File, int DecodeWidth);
    private sealed class FigureCacheEntry(FigureCacheKey key, long writeTicks, long length, Bitmap bitmap, Size natural, long bytes)
    {
        public readonly FigureCacheKey Key = key;
        public readonly long WriteTicks = writeTicks;
        public readonly long Length = length;
        public readonly Bitmap Bitmap = bitmap;
        public readonly Size Natural = natural;
        public readonly long Bytes = bytes;
        public int RefCount;
        public bool Evicted;
        public bool Disposed;

        public void Release()
        {
            RefCount--;
            if (Evicted && RefCount <= 0 && !Disposed)
            {
                Disposed = true;
                Bitmap.Dispose();
            }
        }
    }

    private readonly Dictionary<FigureCacheKey, LinkedListNode<FigureCacheEntry>> _figureCacheMap = [];
    private readonly LinkedList<FigureCacheEntry> _figureCacheOrder = [];
    private long _figureCacheBytes;

    private FigureCacheEntry? TryAcquireCachedFigure(string file, int decodeWidth)
    {
        var key = new FigureCacheKey(file, decodeWidth);
        if (!_figureCacheMap.TryGetValue(key, out var node)) return null;
        _figureCacheOrder.Remove(node);
        _figureCacheOrder.AddFirst(node);
        node.Value.RefCount++;
        return node.Value;
    }

    private FigureCacheEntry StoreAndAcquireFigure(string file, int decodeWidth, long writeTicks, long length, Bitmap bitmap, Size natural)
    {
        var key = new FigureCacheKey(file, decodeWidth);
        if (_figureCacheMap.TryGetValue(key, out var existing))
        {
            if (existing.Value.WriteTicks == writeTicks && existing.Value.Length == length)
            {
                bitmap.Dispose();
                _figureCacheOrder.Remove(existing);
                _figureCacheOrder.AddFirst(existing);
                existing.Value.RefCount++;
                return existing.Value;
            }
            EvictNode(existing);
        }
        long bytes = (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
        var entry = new FigureCacheEntry(key, writeTicks, length, bitmap, natural, bytes) { RefCount = 1 };
        var node = new LinkedListNode<FigureCacheEntry>(entry);
        _figureCacheOrder.AddFirst(node);
        _figureCacheMap[key] = node;
        _figureCacheBytes += bytes;
        TrimFigureCache();
        return entry;
    }

    private void EvictNode(LinkedListNode<FigureCacheEntry> node)
    {
        _figureCacheOrder.Remove(node);
        _figureCacheMap.Remove(node.Value.Key);
        _figureCacheBytes -= node.Value.Bytes;
        node.Value.Evicted = true;
        if (node.Value.RefCount <= 0 && !node.Value.Disposed)
        {
            node.Value.Disposed = true;
            node.Value.Bitmap.Dispose();
        }
    }

    private void TrimFigureCache()
    {
        var node = _figureCacheOrder.Last;
        while (_figureCacheBytes > MaxFigureCacheBytes && node != null)
        {
            var prev = node.Previous;
            if (node.Value.RefCount <= 0) EvictNode(node);
            node = prev;
        }
    }

    private void InvalidateCachedFigure(string file)
    {
        var node = _figureCacheOrder.First;
        while (node != null)
        {
            var next = node.Next;
            if (string.Equals(node.Value.Key.File, file, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(node.Value.Key.File), file, StringComparison.OrdinalIgnoreCase))
                EvictNode(node);
            node = next;
        }
    }

    private void ClearFigureCache()
    {
        while (_figureCacheOrder.First is { } node) EvictNode(node);
        _figureCacheBytes = 0;
    }

    private static int ComputeDecodeWidth(Size orig, bool explicitWidth, int percent, double renderScale)
    {
        if (orig.Width <= 0 || orig.Height <= 0) return explicitWidth ? 1000 : 640;
        double maxLogical = explicitWidth
            ? Math.Min(1000, Math.Max(560, orig.Width * percent / 100.0))
            : Math.Min(560, Math.Min(orig.Width, 318.0 * orig.Width / orig.Height));
        return Math.Min((int)Math.Ceiling(orig.Width), Math.Max(1, (int)Math.Ceiling(maxLogical * renderScale)));
    }

    private sealed class FigureFrame : Panel
    {
        public Size Natural;
        public bool ExplicitWidth;
        public int Percent = 100;

        protected override Size MeasureOverride(Size availableSize)
        {
            double availW = double.IsFinite(availableSize.Width) ? availableSize.Width : 560;
            Size target;
            if (Natural.Width > 0 && Natural.Height > 0 && availW > 2)
            {
                // Keep the source aspect ratio. Only a user-specified width can enlarge an image.
                double pixels = ExplicitWidth
                    ? Math.Max(1, availW * Percent / 100.0 - 2)
                    : Math.Min(Math.Min(availW, 560) - 2, Math.Min(Natural.Width, 318 * Natural.Width / Natural.Height));
                target = new Size(pixels + 2, pixels * Natural.Height / Natural.Width + 2);
            }
            else
            {
                target = default;
            }
            foreach (var child in Children)
            {
                child.Measure(target.Width > 0 ? target : availableSize);
                if (target.Width <= 0)
                    target = new Size(Math.Max(target.Width, child.DesiredSize.Width), Math.Max(target.Height, child.DesiredSize.Height));
            }
            return target;
        }
    }

    internal void RefreshDrawing(string file)
    {
        InvalidateCachedFigure(Path.GetFullPath(file));
        foreach (var field in _fields) field.RefreshDrawing?.Invoke(file);
    }

    internal void RefreshImage(string file)
    {
        InvalidateCachedFigure(file);
        foreach (var field in _fields) field.RefreshDrawing?.Invoke(file);
    }

    private Control Figure(LinkInline image)
    {
        var text = string.Concat(image.Descendants<LiteralInline>().Select(l => l.Content.ToString()));
        if (!(_realizeCursor < _fields.Count && _fields[_realizeCursor].Slot == _realizingSlot && _fields[_realizeCursor].Kind == "figure"))
            return Badge(text);
        var input = BindNextField();
        var field = _fields[_realizeCursor - 1];
        var start = field.Block;
        var url = field.FigureUrl ?? image.Url ?? "";

        var drawing = url.EndsWith(".canvas.svg", StringComparison.OrdinalIgnoreCase);
        var largeSvg = drawing || Editing.IsDrawing(url);
        var picture = new Image { Stretch = Stretch.Uniform, Name = drawing ? "DrawingPreview" + start : null };
        var frame = new Border
        {
            Name = "FigureImage" + field.Id, Focusable = !_preview, Child = picture, Background = Brushes.Transparent,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), ClipToBounds = true
        };
        ApplyThemeBorder(frame, "Line");
        var outline = new Border
        {
            Child = frame, BorderThickness = new Thickness(2), CornerRadius = new(6),
            Margin = new Thickness(-2), BorderBrush = Brushes.Transparent
        };
        AutomationProperties.SetName(frame, text);
        void SelectImage()
        {
            if (_preview) return;
            ClearRange();
            if (VisualMode) Mode("normal");
            _current = field;
            frame.Focus();
            CursorMoved?.Invoke(LineOf(field));
            SelectionChanged?.Invoke();
        }

        var row = new DockPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var number = new TextBlock
        {
            FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center, FontStyle = FontStyle.Italic,
            FontSize = input.FontSize
        };
        ApplyThemeForeground(number, "Muted");
        var captionFrame = new Border
        {
            Child = input, CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1), Padding = new Thickness(6, 1)
        };
        void CaptionStyle()
        {
            input.FontStyle = input.IsFocused ? FontStyle.Normal : FontStyle.Italic;
            input.TextAlignment = input.IsFocused ? TextAlignment.Left : TextAlignment.Center;
            input.Foreground = ResolveThemeBrush(input.IsFocused ? "Ink" : "Muted");
            captionFrame.BorderBrush = input.IsFocused ? ResolveThemeBrush("Ink")
                : captionFrame.IsPointerOver ? ResolveThemeBrush("Line") : Brushes.Transparent;
        }
        field.FocusChanged = CaptionStyle;
        field.RefreshTheme = CaptionStyle;
        captionFrame.PointerEntered += (_, _) => CaptionStyle();
        captionFrame.PointerExited += (_, _) => CaptionStyle();
        CaptionStyle();

        field.CaptionLabel = number;
        number.Text = FormatFigureLabel(field);
        DockPanel.SetDock(number, Dock.Left);
        row.Children.Add(number);
        row.Children.Add(captionFrame);
        ToolTip.SetTip(input, L.Native("figure.captionTitle"));

        var titleAttr = field.FigureTitle ?? image.Title;
        var (title, requestedWidth) = Manual.ParseFigureTitle(titleAttr);
        if (!string.IsNullOrEmpty(title)) ToolTip.SetTip(frame, title);
        int percent = requestedWidth ?? 100;
        bool explicitWidth = requestedWidth.HasValue;
        var visual = new FigureFrame
        {
            ExplicitWidth = explicitWidth,
            Percent = percent,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { outline }
        };
        var panel = new StackPanel { Spacing = 4, Children = { visual, row } };

        int CurrentEnd() => field.End + field.FigureEndDelta;
        void PreviewWidth(int? value)
        {
            visual.ExplicitWidth = value.HasValue;
            visual.Percent = value ?? 100;
            visual.InvalidateMeasure();
        }
        void SetWidth(int? value)
        {
            int index = _fields.IndexOf(field);
            if (_preview || index < 0 || field.Box != input) return;
            var end = CurrentEnd();
            var old = Markdown[field.End..end];
            // Edit only the metadata in the raw suffix so quote style, escapes,
            // entities, whitespace and the URL survive resizing and reset.
            string suffix;
            string? updatedTitle;
            if (!string.IsNullOrEmpty(title))
            {
                var closing = old.AsSpan(0, old.Length - 1).TrimEnd().Length - 1;
                if (closing < 0 || old[closing] is not ('"' or '\'' or ')')) return;
                var marker = value.HasValue ? $" {{width={value}%}}" : "";
                int markerLength = (field.FigureTitle?.Length ?? 0) - title.Length;
                suffix = old[..(closing - markerLength)] + marker + old[closing..];
                updatedTitle = title + marker;
            }
            else
            {
                suffix = FigureWidthSuffixPattern().Replace(old, "");
                updatedTitle = value.HasValue ? $"width={value}%" : "";
                if (value.HasValue) suffix = suffix[..^1] + $" \"{updatedTitle}\")";
            }
            PreviewWidth(value);
            if (old == suffix) return;
            Remember();
            Markdown = Markdown[..field.End] + suffix + Markdown[end..];
            explicitWidth = value.HasValue;
            percent = value ?? 100;
            field.FigureTitle = updatedTitle;
            int delta = suffix.Length - old.Length;
            field.FigureEndDelta += delta;
            ShiftFields(index + 1, end, delta);
            Schedule();
        }

        Uri? uri = null;
        bool validUri = _folder != null && Uri.TryCreate(_folder, url, out uri) && uri.IsFile &&
            !uri.IsUnc && string.IsNullOrEmpty(uri.Host) && _root?.IsBaseOf(uri) == true;
        Bitmap? ownedSvg = null;
        FigureCacheEntry? heldCache = null;

        field.Zoom = () =>
        {
            if (picture.Source is Bitmap bitmap && TopLevel.GetTopLevel(frame) is Window owner)
                _ = FigureViewer.Open(owner, bitmap, validUri ? uri!.LocalPath : null);
        };

        if (!_preview)
        {
            var zoom = EditorControls.Tool("ZoomFigure" + field.Id, Ui.Render("ArrowExpand"),
                Label("View larger", "Ver más grande"), () => field.Zoom?.Invoke());
            zoom.HorizontalAlignment = HorizontalAlignment.Right;
            zoom.VerticalAlignment = VerticalAlignment.Top;
            zoom.Margin = new Thickness(4);
            zoom.Background = ResolveThemeBrush("Panel");
            zoom.Focusable = false;
            var grip = new Border
            {
                Name = "FigureResize" + field.Id, Width = 24, Height = 24, Margin = new Thickness(0, 0, -12, -12),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Background = Brushes.Transparent, Cursor = ResizeCursor,
                Child = new Border
                {
                    Width = 20, Height = 20, CornerRadius = new(5), BorderThickness = new(1),
                    BorderBrush = ResolveThemeBrush("Line"), Background = ResolveThemeBrush("Panel"),
                    Child = Ui.Render("ArrowBottomRight"), IsHitTestVisible = false
                }
            };
            AutomationProperties.SetName(grip, L.Native("figure.resizeHandle"));
            ToolTip.SetTip(grip, L.Native("figure.resizeHandle"));
            var badge = new TextBlock { Foreground = Brushes.White, FontSize = 12 };
            var indicator = new Border
            {
                Background = Brushes.Black, CornerRadius = new(4), Padding = new Thickness(6, 2),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 26, 4), IsHitTestVisible = false, IsVisible = false, Child = badge
            };
            visual.Children.Add(zoom);
            visual.Children.Add(grip);
            visual.Children.Add(indicator);
            IPointer? pointer = null;
            Point initialPoint = default;
            double initialWidth = 0, columnWidth = 0;
            int? pending = null;
            void UpdateControls()
            {
                bool selected = frame.IsFocused || pointer != null;
                outline.BorderBrush = selected ? AccentBrush ?? Brushes.DodgerBlue : Brushes.Transparent;
                grip.IsVisible = selected || visual.IsPointerOver;
                zoom.IsVisible = pointer == null && (selected || visual.IsPointerOver);
            }
            void FinishResize(bool commit)
            {
                var captured = pointer;
                if (captured == null) return;
                pointer = null;
                if (captured.Captured == grip) captured.Capture(null);
                indicator.IsVisible = false;
                if (commit && pending.HasValue) SetWidth(pending);
                else PreviewWidth(explicitWidth ? percent : null);
                UpdateControls();
            }
            visual.PointerEntered += (_, _) => UpdateControls();
            visual.PointerExited += (_, _) => UpdateControls();
            frame.GotFocus += (_, _) => UpdateControls();
            frame.LostFocus += (_, _) => { FinishResize(false); UpdateControls(); };
            UpdateControls();
            grip.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed || panel.Bounds.Width < 1) return;
                e.Handled = true;
                SelectImage();
                if (e.ClickCount == 2) { SetWidth(null); return; }
                initialPoint = e.GetPosition(this);
                initialWidth = visual.Bounds.Width;
                columnWidth = panel.Bounds.Width;
                pending = null;
                pointer = e.Pointer;
                pointer.Capture(grip);
                UpdateControls();
            };
            grip.PointerMoved += (_, e) =>
            {
                if (pointer != e.Pointer) return;
                var delta = e.GetPosition(this) - initialPoint;
                var dx = Math.Abs(delta.X) >= Math.Abs(delta.Y) ? delta.X :
                    delta.Y * visual.Bounds.Width / Math.Max(1, visual.Bounds.Height) / 2;
                if (pending == null && Math.Abs(dx) < 2) return;
                // The image grows on both sides of the column center.
                pending = Math.Clamp(5 * (int)Math.Round((initialWidth + 2 * dx) * 20 / columnWidth), 10, 100);
                badge.Text = $"{pending}%";
                indicator.IsVisible = true;
                PreviewWidth(pending);
                e.Handled = true;
            };
            grip.PointerReleased += (_, e) =>
            {
                if (pointer != e.Pointer) return;
                FinishResize(true);
                e.Handled = true;
            };
            grip.PointerCaptureLost += (_, _) => FinishResize(false);
            frame.TextInput += (_, e) =>
            {
                if (pointer != null || string.IsNullOrEmpty(e.Text) || VimMode is not ("" or "insert")) return;
                int next = _fields.IndexOf(field) + 1;
                if (next <= 0 || next >= _fields.Count) return;
                if (_fields[next].Kind != "paragraph") EmptyField(CurrentEnd(), CurrentEnd(), _nl + _nl, _nl + _nl);
                else Edit(next);
                if (_current is { Kind: "paragraph", Box: { } target } && target.IsFocused)
                    target.SelectedText = e.Text;
                e.Handled = true;
            };
            frame.KeyDown += (_, e) =>
            {
                int index = _fields.IndexOf(field);
                if (index < 0) return;
                if (pointer != null)
                {
                    if (e.Key == Key.Escape) FinishResize(false);
                }
                else if (e.KeyModifiers == Ui.Primary && e.Key is Key.C or Key.X) CopyBlock(_slots.IndexOf(field.Slot), e.Key == Key.X);
                else if (e.KeyModifiers == Ui.Primary && e.Key == Key.V) Paste(field, _slots.IndexOf(field.Slot)+1);
                else if (OperatingSystem.IsMacOS() && e.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift) && e.Key == Key.Z) History(false);
                else if (e.KeyModifiers == Ui.Primary && e.Key is Key.Z or Key.Y) History(e.Key == Key.Z);
                else if (e.KeyModifiers != KeyModifiers.None) return;
                else if (e.Key == Key.F2) EditCaption();
                else if (e.Key == Key.Space) field.Zoom?.Invoke();
                else if (e.Key == Key.Escape) TopLevel.GetTopLevel(frame)?.FocusManager?.Focus(null);
                else if (e.Key is Key.Left or Key.Up or Key.Right or Key.Down or Key.Enter)
                {
                    bool forward = e.Key is Key.Right or Key.Down or Key.Enter;
                    if (!forward && index == 0) EmptyField(field.Block, field.Block, "", _nl + _nl);
                    else Edit(forward ? index + 1 : index - 1, forward ? 0 : int.MaxValue);
                }
                else if (e.Key == Key.Delete) Replace(field.Block, CurrentEnd(), "", index);
                else return;
                e.Handled = true;
            };
        }

        if (drawing)
        {
            var edit = EditorControls.Tool("EditDrawing" + start, "✎", L.Native("ctx.editDrawing"),
                () => Command?.Invoke("editDrawing", url));
            DockPanel.SetDock(edit, Dock.Right);
            row.Children.Insert(0, edit);
            ToolTip.SetTip(frame, L.Native("ctx.editDrawing"));
        }
        frame.DoubleTapped += (_, e) =>
        {
            if (drawing) Command?.Invoke("editDrawing", url);
            else EditCaption();
            e.Handled = true;
        };
        void EditCaption()
        {
            if (VimMode != "" && VimMode != "insert") BeginInsert("i");
            _current = field;
            input.Focus();
            input.SelectAll();
            QueueSelectionBar();
        }
        frame.PointerPressed += (_, e) =>
        {
            if (!_preview && e.GetCurrentPoint(frame).Properties.IsLeftButtonPressed)
            {
                SelectImage();
                if (e.ClickCount == 1) _figurePress = (_slots.IndexOf(field.Slot), e.GetPosition(this));
            }
        };
        number.PointerPressed += (_, _) => EditCaption();

        frame.ContextRequested += (_, e) =>
        {
            if (e.Handled || !_fields.Contains(field)) return;
            var menu = new ContextMenu();
            if (!_preview) { BlockActions(menu, _slots.IndexOf(field.Slot)); menu.Items.Add(new Separator()); }
            foreach (var id in new[] { "editCaption", "size", "copyReference", "openImage", "locateImage", "copyImage",
                "showUsages", "replaceImage", "editDrawing", "removeFigure" })
            {
                if (id == "editDrawing" && !drawing) continue;
                if (id == "size")
                {
                    var sizes = new MenuItem { Header = Label("Image width", "Ancho de imagen"), Icon = Ui.Render("FitWidth") };
                    sizes.Items.Add(Item(Label("Automatic", "Automático"), () => SetWidth(null)));
                    foreach (int preset in new[] { 25, 50, 75, 100 })
                        sizes.Items.Add(Item($"{preset}%", () => SetWidth(preset)));
                    menu.Items.Add(sizes);
                    continue;
                }
                menu.Items.Add(Item(L.Native("ctx." + id), () =>
                {
                    if (!_fields.Contains(field)) return;
                    switch (id)
                    {
                        case "editCaption": EditCaption(); break;
                        case "copyReference":
                            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip)
                                _ = clip.SetTextAsync($"[{L.Native("figure.referenceText")}]({url})");
                            break;
                        case "removeFigure": Replace(field.Block, CurrentEnd(), "", _fields.IndexOf(field)); break;
                        default: Command?.Invoke(id switch { "replaceImage" => "replace", "showUsages" => "usages", _ => id }, url); break;
                    }
                }, id switch
                {
                    "editCaption" => "Rename", "copyReference" => "Link", "openImage" => "External",
                    "locateImage" => "Open", "copyImage" => "Copy", "showUsages" => "Search", "replaceImage" => "Image",
                    "editDrawing" => "Editor", "removeFigure" => "Delete", _ => null
                }));
            }
            menu.Open(frame);
            e.Handled = true;
        };

        if (!validUri)
        {
            frame.Child = Badge("▧  " + text);
            return panel;
        }

        var localFile = uri!.LocalPath;
        bool isSvg = localFile.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
        var initialScale = Math.Clamp(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0, 1.0, 1.5);
        if (!isSvg && ThumbnailCache.TryGetCachedSize(localFile, out var cachedSize))
        {
            visual.Natural = cachedSize;
            int expectedWidth = ComputeDecodeWidth(cachedSize, explicitWidth, percent, initialScale);
            if (!_preview && TryAcquireCachedFigure(localFile, expectedWidth) is { } hit)
            {
                heldCache = hit;
                picture.Source = hit.Bitmap;
            }
        }

        int revision = 0;
        async void Refresh(bool force)
        {
            if (!force && heldCache != null) return;
            var current = ++revision;
            var renderScale = Math.Clamp(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0, 1.0, 1.5);
            try
            {
                if (isSvg)
                {
                    const float density = 1.5f;
                    int svgMaxW = explicitWidth ? 1500 : 840;
                    int svgMaxH = explicitWidth ? 1500 : 720;
                    var raster = await Task.Run(() =>
                    {
                        var info = new FileInfo(localFile);
                        if (!info.Exists || info.Length > (largeSvg ? VectorImages.MaxDrawingSize : 1_000_000))
                            return (VectorImages.RasterizedBitmap?)null;
                        return VectorImages.RasterizeFileToBitmap(localFile, density, largeSvg, svgMaxW, svgMaxH);
                    });
                    if (raster is not { } r)
                    {
                        if (current == revision && picture.Source == null) frame.Child = Badge("▧  " + text);
                        return;
                    }
                    if (current != revision) { r.Bitmap.Dispose(); return; }
                    var size = new Size(r.Width / r.Scale, r.Height / r.Scale);
                    bool changed = visual.Natural != size;
                    visual.Natural = size;
                    if (changed) visual.InvalidateMeasure();
                    if (!ReferenceEquals(frame.Child, picture)) frame.Child = picture;
                    picture.Source = r.Bitmap;
                    ownedSvg?.Dispose();
                    ownedSvg = r.Bitmap;
                    return;
                }

                var decoded = await Task.Run(() =>
                {
                    var info = new FileInfo(localFile);
                    if (!info.Exists) return ((Bitmap?)null, default(Size), 0L, 0L, 0);
                    long ticks = info.LastWriteTimeUtc.Ticks, len = info.Length;
                    var orig = ThumbnailCache.ReadImageSize(localFile, ticks, len);
                    int decodeW = ComputeDecodeWidth(orig, explicitWidth, percent, renderScale);
                    var bmp = ThumbnailCache.DecodeFitted(localFile, decodeW, out var nat);
                    return (bmp, nat, ticks, len, decodeW);
                });
                var (bitmap, natSize, writeTicks, fileLen, decodeWidth) = decoded;
                if (current != revision) { bitmap?.Dispose(); return; }
                if (bitmap == null)
                {
                    if (picture.Source == null) frame.Child = Badge("▧  " + text);
                    return;
                }
                bool sizeChanged = visual.Natural != natSize;
                visual.Natural = natSize;
                if (sizeChanged) visual.InvalidateMeasure();
                if (!ReferenceEquals(frame.Child, picture)) frame.Child = picture;
                if (_preview)
                {
                    picture.Source = bitmap;
                    ownedSvg?.Dispose();
                    ownedSvg = bitmap;
                }
                else
                {
                    var prev = heldCache;
                    heldCache = StoreAndAcquireFigure(localFile, decodeWidth, writeTicks, fileLen, bitmap, natSize);
                    picture.Source = heldCache.Bitmap;
                    prev?.Release();
                }
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or
                InvalidDataException or System.Xml.XmlException or InvalidOperationException or NotSupportedException)
            {
                if (current == revision && picture.Source == null) frame.Child = Badge("▧  " + text);
            }
        }
        frame.AttachedToVisualTree += (_, _) => Refresh(false);
        frame.DetachedFromVisualTree += (_, _) =>
        {
            revision++;
            picture.Source = null;
            heldCache?.Release();
            heldCache = null;
            ownedSvg?.Dispose();
            ownedSvg = null;
        };
        field.RefreshDrawing = file =>
        {
            if (string.Equals(localFile, file, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(localFile), file, StringComparison.OrdinalIgnoreCase) ||
                (Path.IsPathRooted(file) && string.Equals(localFile, Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase)))
                Refresh(true);
        };
        return panel;
    }
}
