using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Textra.App;

internal sealed class PdfControls : WrapPanel
{
    private readonly TextBox _page = new() { Name = "PdfPage", Width = 46, MinHeight = 26, Height = 26, Padding = new Thickness(4, 1), TextAlignment = Avalonia.Media.TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _total = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _percent = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _previous, _next, _out, _in;
    private int _current, _pages;

    private readonly Button _outline;
    public bool OutlineAvailable { set => _outline.IsEnabled = value; }

    public PdfControls(IPdfView view, Action toggleOutline)
    {
        IsVisible = false;
        HorizontalAlignment = HorizontalAlignment.Center;
        Margin = new Thickness(4);
        Button Add(string name, string icon, string label, Func<Task> command)
        {
            var b = EditorControls.Tool(name, Ui.Render(icon), L.T(label), () => _ = command());
            b.Width = 30;
            b.Height = 30;
            Children.Add(b);
            return b;
        }
        void Divider()
        {
            var line = new Border { Width = 1, Height = 16, Margin = new Thickness(5, 0), VerticalAlignment = VerticalAlignment.Center };
            line.Bind(Border.BackgroundProperty, line.GetResourceObservable("PanelEdge"));
            Children.Add(line);
        }
        _outline = Add("PdfContents", "Topics", "Pdf_Contents", () => { toggleOutline(); return Task.CompletedTask; });
        Divider();
        _page.VerticalAlignment = VerticalAlignment.Center;
        _total.Margin = new Thickness(4, 0, 3, 0);
        _percent.Width = 48;
        _percent.TextAlignment = Avalonia.Media.TextAlignment.Center;
        _previous = Add("PdfPrev", "Left", "Editor_Previous", view.Previous);
        ToolTip.SetTip(_page, L.T("Pdf_Page"));
        Avalonia.Automation.AutomationProperties.SetName(_page, L.T("Pdf_Page"));
        _page.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            if (e.Key == Key.Enter && int.TryParse(_page.Text, out int page) && _pages > 0)
                _ = view.GoTo(Math.Clamp(page, 1, _pages));
            view.Control.Focus();
        };
        _page.LostFocus += (_, _) => _page.Text = _current.ToString();
        Children.Add(_page);
        Children.Add(_total);
        _next = Add("PdfNext", "Right", "Common_Next", view.Next);
        Divider();
        _out = Add("PdfZoomOut", "Minus", "Pdf_Out", view.ZoomOut);
        Children.Add(_percent);
        _in = Add("PdfZoomIn", "Plus", "Pdf_In", view.ZoomIn);
        Add("PdfFit", "FitWidth", "Pdf_Fit", view.Fit);
    }

    public void Update(PdfState state)
    {
        _current = state.Page;
        _pages = state.Total;
        int zoom = state.Percent;
        IsVisible = _pages > 0;
        if (!_page.IsKeyboardFocusWithin) _page.Text = _current.ToString();
        _total.Text = " / " + _pages;
        _percent.Text = zoom + "%";
        _previous.IsEnabled = _current > 1;
        _next.IsEnabled = _current < _pages;
        _in.IsEnabled = zoom < 400;
        _out.IsEnabled = zoom > 30;
    }
}

internal sealed class DiffControls : DockPanel
{
    private readonly IDiffView _view;
    private readonly Grid _bar = new()
    {
        ColumnDefinitions = new("Auto,*,Auto"), RowDefinitions = new("Auto,Auto"),
        Margin = new Thickness(14, 2, 14, 8), IsVisible = false
    };
    private readonly StackPanel _left = Row(8), _right = Row(8);
    private readonly TextBlock _count = Metric(), _added = Metric("change-A"), _removed = Metric("change-D");
    private readonly Dictionary<string, Button> _buttons = [];
    private readonly StackPanel _loading = new()
    {
        Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Children = { Ui.Render("Refresh", "spin muted"), Dialogs.Text(L.T("Diff_Loading"), "muted") }
    };
    private readonly TextBlock _error = new()
    {
        Text = L.T("Diff_LoadFailed"), HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, IsVisible = false
    };
    private readonly Avalonia.Threading.DispatcherTimer _timeout = new() { Interval = TimeSpan.FromSeconds(30) };
    private int _request;
    private readonly Button _split;

    public DiffControls(IDiffView? view = null)
    {
        _view = view ?? new NativeDiffView();
        _split = EditorControls.Tool("Diff_Split", Ui.Render("Split"), L.T("Diff_Split"), () => _ = _view.Command("split"));
        _left.Children.AddRange([_count, _added, _removed]);
        _right.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(_right, 2);
        _bar.Children.AddRange([_left, _right]);
        _bar.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 435;
            Grid.SetRow(_right, narrow ? 1 : 0);
            Grid.SetColumnSpan(_left, narrow ? 3 : 1);
            Grid.SetColumn(_right, narrow ? 0 : 2);
            Grid.SetColumnSpan(_right, narrow ? 3 : 1);
            _right.Margin = new Thickness(0, narrow ? 4 : 0, 0, 0);
        };
        SetDock(_bar, Dock.Top);
        Children.Add(_bar);
        Children.Add(new Grid { Children = { _view.Control, _loading, _error } });
        _view.Message += Display;
        _timeout.Tick += (_, _) => ShowError(_request);
        DetachedFromVisualTree += (_, _) => _timeout.Stop();
    }

    private static StackPanel Row(double spacing) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center
    };

    private static TextBlock Metric(string? style = null)
    {
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = Avalonia.Media.FontWeight.SemiBold };
        if (style != null) label.Classes.Add(style);
        return label;
    }

    private void Display(DiffState state)
    {
        if (state.Request != _request) return;
        _timeout.Stop();
        _error.IsVisible = false;
        _loading.IsVisible = false;
        _view.Control.IsVisible = true;
        if (state.Items.Length == 0) return;
        if (_buttons.Count == 0)
        {
            AddPair(_left, state.Items, "previous", "ArrowUp", "next", "ArrowDown");
            AddPair(_right, state.Items, "rendered", "View", "source", "Source");
            _right.Children.Add(_split);
            AddPair(_right, state.Items, "only-changes", "Diff", "whole-topic", "Topic");
        }
        foreach (var item in state.Items)
        {
            if (!_buttons.TryGetValue(item.Id, out var button)) continue;
            button.IsEnabled = !item.Disabled;
            button.Classes.Set("format-active", item.Pressed);
        }
        _split.Classes.Set("format-active", state.Split);
        _count.Text = state.Count;
        _added.Text = state.Added;
        _removed.Text = state.Removed;
        _bar.IsVisible = true;
    }

    private void AddPair(StackPanel parent, DiffItem[] items, string first, string firstIcon, string second, string secondIcon)
    {
        var a = Array.Find(items, i => i.Id == first);
        var b = Array.Find(items, i => i.Id == second);
        if (a == null || b == null) return;
        Button Segment(DiffItem item, string icon)
        {
            var button = EditorControls.Tool("Diff_" + item.Id.Replace('-', '_'), Ui.Render(icon),
                string.IsNullOrEmpty(item.Title) ? item.Label : item.Title, () => _ = _view.Command(item.Id));
            button.Width = 32;
            button.Height = 28;
            button.CornerRadius = new CornerRadius(0);
            _buttons.Add(item.Id, button);
            return button;
        }
        var divider = new Border { Width = 1 };
        divider.Bind(Border.BackgroundProperty, divider.GetResourceObservable("PanelEdge"));
        var row = Row(0);
        row.Children.AddRange([Segment(a, firstIcon), divider, Segment(b, secondIcon)]);
        var pair = new Border { Child = row, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), ClipToBounds = true };
        pair.Bind(Border.BorderBrushProperty, pair.GetResourceObservable("PanelEdge"));
        parent.Children.Add(pair);
    }

    public int BeginLoading()
    {
        _timeout.Stop();
        _error.IsVisible = false;
        _view.Control.IsVisible = false;
        _loading.IsVisible = true;
        ResetToolbar();
        return ++_request;
    }

    private void ResetToolbar()
    {
        _bar.IsVisible = false;
        _buttons.Clear();
        if (_left.Children.Count > 3) _left.Children.RemoveAt(3);
        _right.Children.Clear();
    }

    public bool IsCurrent(int request) => request == _request;

    public void ShowError(int request)
    {
        if (!IsCurrent(request)) return;
        _timeout.Stop();
        _loading.IsVisible = false;
        _error.IsVisible = true;
    }

    public void Dispose()
    {
        _timeout.Stop();
        _view.Message -= Display;
        (_view as IDisposable)?.Dispose();
    }

    public async Task Display(Comparison page, int request)
    {
        if (!IsCurrent(request)) return;
        _timeout.Start();
        try
        {
            if (IsCurrent(request)) await _view.Display(page, request);
        }
        catch (Exception e)
        {
            MainWindow.Register("Diff preview: " + e.Message);
            ShowError(request);
        }
    }
}
