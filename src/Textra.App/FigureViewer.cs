using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;

namespace Textra.App;

// The viewport transform is independent of the rotation and output dimensions.
internal sealed class FigureViewer : Control
{
    private Bitmap _image;
    private readonly TextBlock _scale = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 48, TextAlignment = TextAlignment.Center };
    private readonly NumericUpDown _width = new() { Minimum = 1, Maximum = 16384, Width = 108, FormatString = "0", Increment = 1 };
    private readonly TextBlock _height = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new(8) };
    private int _turn;
    private double _zoom = 1;
    private Vector _pan;
    private Point? _last;
    private bool _fit = true;
    private int W => _turn % 2 == 0 ? _image.PixelSize.Width : _image.PixelSize.Height;
    private int H => _turn % 2 == 0 ? _image.PixelSize.Height : _image.PixelSize.Width;
    private double FitScale => Math.Max(.001, Math.Min(Bounds.Width / W, Bounds.Height / H));
    private static string T(string en, string es) => L.Language == "es" ? es : en;

    internal FigureViewer(Bitmap image)
    {
        _image = image;
        ClipToBounds = true;
        Focusable = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        Name = "FigureViewport";
        AutomationProperties.SetName(this, T("Image viewer", "Visor de imágenes"));
        AutomationProperties.SetName(_width, T("PNG width in pixels", "Ancho del PNG en píxeles"));
        _width.ValueChanged += (_, _) => _height.Text = $"× {OutputSize.Height} px";
        _width.Value = Math.Min(16384, W);
        SizeChanged += (_, _) => UpdateView();
        PointerWheelChanged += (_, e) =>
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y))
                Pan(new Vector(48 * (e.Delta.X == 0 ? e.Delta.Y : e.Delta.X), 0));
            else Zoom(Math.Pow(1.15, e.Delta.Y), e.GetPosition(this));
            e.Handled = true;
        };
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            Focus();
            if (e.ClickCount == 2) { Fit(); return; }
            _last = e.GetPosition(this);
            e.Pointer.Capture(this);
        };
        PointerMoved += (_, e) =>
        {
            if (_last is not { } last) return;
            var point = e.GetPosition(this);
            Pan(point - last);
            _last = point;
        };
        PointerReleased += (_, e) => { if (e.Pointer.Captured == this) e.Pointer.Capture(null); };
        PointerCaptureLost += (_, _) => _last = null;
    }

    internal PixelSize OutputSize
    {
        get
        {
            int w = (int)Math.Round(_width.Value ?? W);
            return new(w, Math.Max(1, (int)Math.Round(w * (double)H / W)));
        }
    }

    internal void SetImage(Bitmap image)
    {
        var oldW = W;
        var oldH = H;
        _image = image;
        if (!_fit && oldW > 0 && W > 0) _zoom *= (double)oldW / W;
        if (oldW != W || oldH != H)
        {
            _width.Value = Math.Min(16384, W);
            _height.Text = $"× {OutputSize.Height} px";
        }
        UpdateView();
    }

    private void Fit() { _fit = true; _pan = default; UpdateView(); }
    internal void Pan(Vector delta) { _pan += delta; UpdateView(); }
    internal void Zoom(double factor, Point anchor)
    {
        if (!double.IsFinite(factor) || factor <= 0) return;
        _fit = false;
        double current = _zoom > 0 && double.IsFinite(_zoom) ? _zoom : FitScale;
        var next = Math.Clamp(current * factor, Math.Min(1, FitScale), Math.Max(16, FitScale * 4));
        var offset = anchor - new Point(Bounds.Width / 2, Bounds.Height / 2);
        _pan = offset - (offset - _pan) * (next / current);
        _zoom = next;
        UpdateView();
    }

    private void UpdateView()
    {
        if (_fit) _zoom = FitScale;
        double x = Math.Max(0, (W * _zoom - Bounds.Width) / 2);
        double y = Math.Max(0, (H * _zoom - Bounds.Height) / 2);
        _pan = new(Math.Clamp(_pan.X, -x, x), Math.Clamp(_pan.Y, -y, y));
        _scale.Text = $"{_zoom:P0}";
        Cursor = x > 0 || y > 0 ? MoveCursor : Cursor.Default;
        InvalidateVisual();
    }

    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);

    internal void Rotate(int direction)
    {
        var size = OutputSize;
        _turn = (_turn + direction + 4) % 4;
        _width.Value = Math.Min(16384, size.Height);
        _height.Text = $"× {OutputSize.Height} px";
        Fit();
    }

    private void Draw(DrawingContext context, Point center, double width, double height)
    {
        if (_turn % 2 != 0) (width, height) = (height, width);
        using var transform = context.PushTransform(Matrix.CreateRotation(_turn * Math.PI / 2) *
            Matrix.CreateTranslation(center.X, center.Y));
        context.DrawImage(_image, new Rect(-width / 2, -height / 2, width, height));
    }

    internal Rect ImageBounds
    {
        get
        {
            var center = new Rect(Bounds.Size).Center + _pan;
            return new Rect(center.X - W * _zoom / 2, center.Y - H * _zoom / 2, W * _zoom, H * _zoom);
        }
    }

    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Transparent, rect);
        var image = ImageBounds;
        Draw(context, image.Center, image.Width, image.Height);
    }

    internal void WritePng(Stream output, PixelSize size)
    {
        if (size.Width < 1 || size.Height < 1 || size.Width > 16384 || size.Height > 16384 ||
            (long)size.Width * size.Height > 40_000_000)
            throw new InvalidOperationException(T("Choose smaller dimensions (40 MP maximum).", "Elige dimensiones menores (máximo 40 MP)."));
        using var rendered = new RenderTargetBitmap(size, new Vector(96, 96));
        using (var context = rendered.CreateDrawingContext())
            Draw(context, new Point(size.Width / 2.0, size.Height / 2.0), size.Width, size.Height);
        rendered.Save(output, PngBitmapEncoderOptions.Default);
    }

    private async Task Export(Window dialog, string? original)
    {
        _error.IsVisible = false;
        try
        {
            var size = OutputSize;
            var file = await dialog.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = T("Export PNG copy", "Exportar copia PNG"),
                SuggestedFileName = (Path.GetFileNameWithoutExtension(original) ?? "diagram") + "-copy.png",
                DefaultExtension = "png", ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }]
            });
            if (file == null) return;
            var path = file.Path.LocalPath;
            if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || string.Equals(path, original, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(T("Choose a different PNG filename.", "Elige otro nombre de archivo PNG."));
            using var output = new MemoryStream();
            WritePng(output, size);
            using var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
            if (output.TryGetBuffer(out var segment))
                await target.WriteAsync(segment.AsMemory());
            else
            {
                output.Position = 0;
                await output.CopyToAsync(target);
            }
        }
        catch (Exception ex) { _error.Text = ex.Message; _error.IsVisible = true; }
    }

    private Control Toolbar(Window dialog, string? file)
    {
        var bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        void Tool(string icon, string label, Action action)
        {
            var b = EditorControls.Tool("Viewer" + icon, Ui.Render(icon, ""), label, action);
            b.Focusable = true;
            b.Width = b.Height = 34;
            bar.Children.Add(b);
        }
        Point Center() => new Rect(Bounds.Size).Center;
        Tool("MagnifyMinusOutline", T("Zoom out", "Alejar"), () => Zoom(.8, Center()));
        bar.Children.Add(_scale);
        Tool("MagnifyPlusOutline", T("Zoom in", "Acercar"), () => Zoom(1.25, Center()));
        Tool("ArrowExpandAll", T("Fit to window", "Ajustar a la ventana"), Fit);
        Tool("ImageSizeSelectActual", T("Actual pixels", "Píxeles reales"), () => Zoom(1 / _zoom, Center()));
        Tool("RotateLeft", T("Rotate left", "Girar a la izquierda"), () => Rotate(-1));
        Tool("RotateRight", T("Rotate right", "Girar a la derecha"), () => Rotate(1));
        _width.Margin = new Thickness(12, 0, 5, 0);
        bar.Children.Add(_width);
        bar.Children.Add(_height);
        var export = EditorControls.Tool("ViewerExport", Ui.TextIcon("Download", T("Export PNG", "Exportar PNG")),
            T("Save a resized copy", "Guardar una copia redimensionada"), () => _ = Export(dialog, file));
        export.Margin = new Thickness(8, 0);
        export.Focusable = true;
        bar.Children.Add(export);
        Tool("Close", T("Close (Esc)", "Cerrar (Esc)"), dialog.Close);
        dialog.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) dialog.Close();
            else if (_width.IsKeyboardFocusWithin) return;
            else if (e.Key is Key.Add or Key.OemPlus) Zoom(1.25, Center());
            else if (e.Key is Key.Subtract or Key.OemMinus) Zoom(.8, Center());
            else if (e.Key is Key.D0 or Key.NumPad0) Fit();
            else if (e.Key == Key.Left) Pan(new Vector(48, 0));
            else if (e.Key == Key.Right) Pan(new Vector(-48, 0));
            else if (e.Key == Key.Up) Pan(new Vector(0, 48));
            else if (e.Key == Key.Down) Pan(new Vector(0, -48));
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        var panel = new Border { CornerRadius = new(10), Padding = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new StackPanel { Children = { _error, bar } } };
        panel.Bind(Border.BackgroundProperty, panel.GetResourceObservable("Panel"));
        return panel;
    }

    internal static async Task OpenFile(Window owner, string file)
    {
        using var bitmap = await Task.Run(() =>
            file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
                ? VectorImages.RasterizeFileToBitmap(file, 3, drawing: true).Bitmap
                : ThumbnailCache.DecodeFitted(file, 8192, out _) ?? throw new InvalidDataException(file));
        await Open(owner, bitmap, file, fullSize: true);
    }

    internal static async Task Open(Window owner, Bitmap preview, string? file, bool fullSize = false)
    {
        bool isSvg = file != null && file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
        using var original = !fullSize && file != null && !isSvg
            ? await Task.Run(() => ThumbnailCache.DecodeFitted(file, 8192, out _)) : null;
        if (!owner.IsVisible) return;
        var viewer = new FigureViewer(original ?? preview);
        Bitmap? upgradedSvg = null;
        bool closed = false;
        var dialog = new Window
        {
            Title = T("Image viewer", "Visor de imágenes"),
            WindowDecorations = WindowDecorations.None, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = owner.ClientSize.Width, Height = owner.ClientSize.Height,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            Background = new SolidColorBrush(Color.Parse("#CF101114"))
        };
        var tools = viewer.Toolbar(dialog, file);
        var body = new Grid { Margin = new Thickness(20, 16), Children = { viewer, tools } };
        // Keep equal space above and below the picture even if the toolbar wraps.
        tools.SizeChanged += (_, e) => viewer.Margin = new Thickness(12, e.NewSize.Height + 8);
        body.Background = Brushes.Transparent;
        body.PointerPressed += (_, e) =>
        {
            if (e.Source == body) dialog.Close();
        };
        dialog.Content = body;
        dialog.Opened += (_, _) => viewer.Focus();
        if (!fullSize && isSvg)
        {
            _ = Task.Run(() =>
            {
                try { return File.Exists(file!) ? VectorImages.RasterizeFileToBitmap(file!, 3, drawing: true).Bitmap : null; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException) { return null; }
            }).ContinueWith(t =>
            {
                var hiRes = t.IsCompletedSuccessfully ? t.Result : null;
                if (hiRes == null) return;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (closed) { hiRes.Dispose(); return; }
                    upgradedSvg?.Dispose();
                    upgradedSvg = hiRes;
                    viewer.SetImage(hiRes);
                });
            }, TaskScheduler.Default);
        }
        try { await dialog.ShowDialog(owner); }
        finally
        {
            closed = true;
            upgradedSvg?.Dispose();
        }
    }
}
