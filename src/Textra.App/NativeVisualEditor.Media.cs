using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Textra.Engine;
using Markdig.Syntax;
using Avalonia.Controls.Templates;
using Textra.App.Theme;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    private static readonly SemaphoreSlim LayoutSlots = new(2);
    private int _firstFigure = 1;
    internal int FirstFigure
    {
        get => _firstFigure;
        set { _firstFigure = value; Renumber(); }
    }

    private static string FormatFigureLabel(Field f) =>
        f.FigureNumber > 0 ? string.Format(L.Native("figure.number"), f.FigureNumber) : (f.CaptionEmpty ?? "");

    private void Renumber()
    {
        int number = FirstFigure;
        foreach (var f in _fields)
        {
            if (!f.IsFigureCaption) continue;
            var caption = f.IsDiagram ? (f.DiagramCaption ?? "") : f.Model.Text;
            f.FigureNumber = string.IsNullOrWhiteSpace(caption) ? 0 : number++;
            if (f.CaptionLabel != null) f.CaptionLabel.Text = FormatFigureLabel(f);
            if (f.Box != null && f.Kind == "figure")
                Avalonia.Automation.AutomationProperties.SetName(f.Box, AccessibleFieldName(f));
        }
    }

    internal event Action<string, string>? Command;
    internal event Action<string>? Shortcut;
    internal event Action? SaveRequested;
    private static string Label(string en, string es) => L.Language == "es" ? es : en;

    // A pasted fence is literal content. Grow both delimiters together without
    // rewriting the language, caption, line endings or any following block.
    private void ProtectFence(Field field, string body)
    {
        char marker = Markdown[field.Block];
        int length = field.FenceLength;
        if (!body.Contains(new string(marker, length), StringComparison.Ordinal)) return;
        foreach (var line in body.AsSpan().EnumerateLines())
        {
            var trimmed = line.Trim();
            if (trimmed.Length >= length && trimmed.Trim(marker).IsEmpty) length = trimmed.Length + 1;
        }
        if (length == field.FenceLength) return;
        int close = field.End;
        while (close < Markdown.Length && Markdown[close] is ' ' or '\t' or '\r' or '\n' or '>') close++;
        int last = close;
        while (last < Markdown.Length && Markdown[last] == marker) last++;
        int left = length - field.FenceLength, right = Math.Max(0, length - (last - close));
        Markdown = Markdown.Insert(close, new string(marker, right)).Insert(field.Block, new string(marker, left));
        field.FenceLength = length;
        field.Start += left;
        field.End += left;
        ShiftFields(_fields.IndexOf(field) + 1, field.End, left + right);
    }

    private Control CodePanel(FencedCodeBlock block, VisualField box)
    {
        var field = FieldOf(box) ?? _fields[_realizeCursor - 1];
        bool diagram = field.IsDiagram;
        var arguments = block.Arguments;
        var panel = new StackPanel { Spacing = diagram ? 6 : 0 };
        var bar = new DockPanel();
        var copy = EditorControls.Tool("CopyCode", Ui.Render("Copy"), Label("Copy", "Copiar"), async () =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(box.Model.Text);
        });
        copy.MinHeight = 0;
        copy.Width = copy.Height = 26;
        copy.Bind(ForegroundProperty, copy.GetResourceObservable("Muted"));
        DockPanel.SetDock(copy, Dock.Right);
        bar.Children.Add(copy);
        Bitmap? bitmap = null;
        if (diagram && !_preview)
        {
            field.Zoom = () =>
            {
                if (bitmap != null && TopLevel.GetTopLevel(bar) is Window owner)
                    _ = FigureViewer.Open(owner, bitmap, null);
            };
            var zoomDiagram = EditorControls.Tool("ZoomDiagram" + field.Id, Ui.Render("ArrowExpand"),
                Label("View larger", "Ver más grande"), field.Zoom);
            zoomDiagram.MinHeight = 0;
            zoomDiagram.Width = zoomDiagram.Height = 26;
            zoomDiagram.Bind(ForegroundProperty, zoomDiagram.GetResourceObservable("Muted"));
            DockPanel.SetDock(zoomDiagram, Dock.Right);
            bar.Children.Add(zoomDiagram);
        }
        static PathIcon CodeIcon()
        {
            var icon = Ui.Render("CodeBlock", "");
            icon.Width = icon.Height = 17;
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Bind(ForegroundProperty, icon.GetResourceObservable("Muted"));
            return icon;
        }
        var language = new AutoCompleteBox { Name = "CodeLanguage", MinimumPrefixLength = 0, Text = block.Info, PlaceholderText = Label("Language", "Lenguaje"),
            ItemsSource = NativeHighlight.LanguagesForEditor(), TextFilter = (query, item) =>
                string.Equals(query, block.Info, StringComparison.OrdinalIgnoreCase) ||
                item?.Contains(query ?? "", StringComparison.OrdinalIgnoreCase) == true,
            MaxDropDownHeight = 270, FontSize = 13, MinHeight = 0, Height = 26,
            ItemTemplate = new FuncDataTemplate<string>((name, _) => new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 9,
                Children = { CodeIcon(), new TextBlock { Text = name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center } }
            })
        };
        language.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<TextBox>("PART_TextBox") is not { } input) return;
            input.Classes.Add("bare");
            input.MinHeight = 0;
            input.Padding = new Thickness(6, 0, 27, 0);
            input.VerticalContentAlignment = VerticalAlignment.Center;
            input.Bind(TextBox.ForegroundProperty, input.GetResourceObservable("Ink"));
            Avalonia.Automation.AutomationProperties.SetName(input, Label("Code language", "Lenguaje de código"));
        };
        Avalonia.Automation.AutomationProperties.SetName(language, Label("Code language", "Lenguaje de código"));
        void CommitLanguage()
        {
            var name = language.Text?.Trim() ?? "";
            if (name == (block.Info ?? "") || !_fields.Contains(field) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && !"#+.-_".Contains(c))) return;
            var at = field.Block + field.FenceLength;
            var end = Markdown.IndexOf('\n', at);
            if (end < at) return;
            Replace(at, end, name + (string.IsNullOrEmpty(arguments) ? "" : " " + arguments) +
                (_nl == "\r\n" ? "\r" : ""), _fields.IndexOf(field));
        }
        language.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!language.IsKeyboardFocusWithin && !language.IsDropDownOpen) CommitLanguage();
        });
        language.DropDownClosed += (_, _) =>
        {
            if (language.SelectedItem != null) Dispatcher.UIThread.Post(CommitLanguage);
        };
        language.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter) Dispatcher.UIThread.Post(CommitLanguage);
            if (e.Key == Key.Down && !language.IsDropDownOpen) language.IsDropDownOpen = true;
        }, RoutingStrategies.Tunnel, true);
        var dropdown = EditorControls.Tool("CodeLanguages", Ui.Render("Down"), Label("Language", "Lenguaje"), () =>
        {
            language.Focus();
            language.IsDropDownOpen = !language.IsDropDownOpen;
        });
        dropdown.MinHeight = 0;
        dropdown.Width = dropdown.Height = 24;
        dropdown.HorizontalAlignment = HorizontalAlignment.Right;
        dropdown.Bind(ForegroundProperty, dropdown.GetResourceObservable("Muted"));
        var picker = new Border
        {
            CornerRadius = new(5), BorderThickness = new(1),
            Child = new Grid { Children = { language, dropdown } }
        };
        picker.Bind(Border.BackgroundProperty, picker.GetResourceObservable("Panel"));
        picker.Classes.Add("code-language");
        var selector = new Grid { ColumnDefinitions = new("Auto,*"), Width = 207, HorizontalAlignment = HorizontalAlignment.Left };
        picker.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(picker, 1);
        selector.Children.Add(CodeIcon());
        selector.Children.Add(picker);
        bar.Children.Add(selector);
        var header = new Border
        {
            Child = bar, Padding = new Thickness(12, 5), BorderThickness = new Thickness(0, 0, 0, 1)
        };
        header.Bind(Border.BackgroundProperty, header.GetResourceObservable("Raised"));
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Line"));
        if (!_preview) panel.Children.Add(header);
        var output = new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(4) };
        if (diagram)
        {
            NativeMermaid.Complete(box);
            panel.Children.Add(output);
            var caption = field.DiagramCaption ?? Diagrams.Caption(block);
            var row = new DockPanel();
            var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            field.CaptionLabel = label;
            label.Text = FormatFigureLabel(field);
            row.Children.Add(label);
            var title = new TextBox { Text = caption, PlaceholderText = L.T("Images_Caption"), FontStyle = FontStyle.Italic };
            ToolTip.SetTip(title, L.Native("figure.captionTitle"));
            Avalonia.Automation.AutomationProperties.SetName(title, L.T("Images_Caption"));
            string diagramCaptionOriginal = caption;
            title.GotFocus += (_, _) => diagramCaptionOriginal = title.Text ?? "";
            title.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    if ((title.Text ?? "") != diagramCaptionOriginal) title.Text = diagramCaptionOriginal;
                    FocusBlock();
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter)
                {
                    diagramCaptionOriginal = title.Text ?? "";
                    FocusBlock();
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
            title.PropertyChanged += (_, e) =>
            {
                if (e.Property != TextBox.TextProperty || !_fields.Contains(field)) return;
                var at = field.Block + field.FenceLength;
                var end = Markdown.IndexOf('\n', at);
                if (end <= at) return;
                if (Markdown[end - 1] == '\r') end--;
                arguments = title.Text?.Trim() ?? "";
                field.DiagramCaption = arguments;
                var header = ("mermaid " + arguments).TrimEnd();
                if (Markdown[at..end] == header) return;
                Remember();
                Markdown = Markdown[..at] + header + Markdown[end..];
                ShiftFields(_fields.IndexOf(field), end, header.Length - (end - at));
                Renumber();
                Schedule();
            };
            row.Children.Add(title);
            panel.Children.Add(row);
            var edit = new Expander { Header = Label("Edit Mermaid diagram", "Editar diagrama Mermaid"), Content = box,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Avalonia.Automation.AutomationProperties.SetName(edit, Label("Edit Mermaid diagram", "Editar diagrama Mermaid"));
            if (!_preview) panel.Children.Add(edit);
            field.Expand = () => edit.IsExpanded = true;
        }
        else panel.Children.Add(new Border { Child = box, Padding = new Thickness(14) });

        int revision = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(diagram ? 240 : 45) };
        async void Refresh()
        {
            timer.Stop();
            var current = ++revision;
            var text = box.Model.Text;
            try
            {
                if (!diagram)
                {
                    var palette = Themes.Web;
                    var tokens = await Task.Run(() => NativeHighlight.Tokenize(text, block.Info, palette));
                    if (current == revision && text == box.Model.Text)
                    {
                        box.Model.Colors = tokens;
                        box.Restyle();
                    }
                    return;
                }
                box.Model.Colors = NativeMermaid.Colors(text, box.Foreground is ISolidColorBrush fg && fg.Color.R > 150);
                box.Restyle();
                string? ColorOf(string key) => panel.TryFindResource(key, out var value) && value is ISolidColorBrush brush
                    ? $"#{brush.Color.R:X2}{brush.Color.G:X2}{brush.Color.B:X2}" : null;
                var (image, error) = await DiagramImage(text, ColorOf("Canvas"), ColorOf("Ink"));
                if (current != revision || text != box.Model.Text) { image?.Dispose(); return; }
                bitmap?.Dispose();
                bitmap = image;
                output.Child = image != null
                    ? new Image { Source = image, MaxHeight = 600, Stretch = Stretch.Uniform, StretchDirection = Avalonia.Media.StretchDirection.DownOnly }
                    : new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed, Margin = new Thickness(10) };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (current == revision) output.Child = new TextBlock { Text = ex.Message, Foreground = Brushes.IndianRed };
            }
        }
        panel.AttachedToVisualTree += (_, _) => Refresh();
        panel.DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            revision++;
            output.Child = null;
            bitmap?.Dispose();
            bitmap = null;
        };
        timer.Tick += (_, _) => Refresh();
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty && e.Property != TextBox.ForegroundProperty) return;
            timer.Stop();
            timer.Start();
        };
        var frame = new Border
        {
            CornerRadius = new(8), BorderThickness = new(1), ClipToBounds = true,
            Child = panel
        };
        frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("Panel"));
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("Line"));
        return frame;
    }

    internal static async Task<(Bitmap? Image, string? Message)> DiagramImage(string code, string? bg = null, string? fg = null)
    {
        await LayoutSlots.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run<(Bitmap?, string?)>(() =>
            {
                var (svg, error) = Diagrams.Draw(code, true, bg, fg);
                if (error != null) return (null, error.Line > 0 ? L.F("Shell_DiagramErrorAtLine", error.Line, error.Message) : error.Message);
                return (VectorImages.RasterizeToBitmap(svg!, 1.5f, maxWidth: 1500, maxHeight: 900).Bitmap, null);
            }).ConfigureAwait(false);
        }
        finally { LayoutSlots.Release(); }
    }
}
