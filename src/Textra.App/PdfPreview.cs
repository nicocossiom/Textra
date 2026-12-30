using Avalonia.Controls;
using Avalonia.Threading;

namespace Textra.App;

/// <summary>Coalesces PDF builds and owns the viewer and its line-to-page index.</summary>
internal sealed class PdfPreview
{
    private readonly DispatcherTimer _soon = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private Func<Task>? _prepared;
    private readonly TreeView _outline = new() { Name = "PdfOutline", IsVisible = false, Width = 216 };
    private int _generation;
    private readonly Func<Task> _generate;
    private bool _again;
    private Dictionary<string, (int Line, int Page)[]> _positions = [];
    private PdfControls? _controls;
    public IPdfView? View { get; private set; }
    public bool Loaded { get; private set; }
    public bool Running { get; private set; }
    public bool Stale { get; private set; } = true;
    public int Page { get; private set; }

    private Action<PreviewMessage>? _viewMessageHandler;

    public void Dispose()
    {
        Reset();
        if (View != null && _viewMessageHandler != null)
        {
            View.Message -= _viewMessageHandler;
            _viewMessageHandler = null;
        }
        (View as IDisposable)?.Dispose();
        View = null;
    }

    public PdfPreview(Func<Task> generate, Func<Task> update)
    {
        _generate = generate;
        _soon.Tick += async (_, _) => { _soon.Stop(); await update(); };
    }

    public void Reset()
    {
        _soon.Stop();
        _generation++;
        _again = false;
        _prepared = null;
        _outline.Items.Clear();
        _outline.IsVisible = false;
        if (View is NativePdfView native) native.Reset();
        if (View != null) View.Control.IsVisible = false;
        if (_controls != null) _controls.IsVisible = false;
        Loaded = false;
        Stale = true;
        Page = 0;
        _positions.Clear();
    }

    public void Changed()
    {
        Stale = true;
        _soon.Stop();
        _prepared = null;
        _soon.Start();
    }

    public void Prepare(Func<Task> display)
    {
        _prepared = display;
        Loaded = false;
    }

    public async Task DisplayOrGenerate()
    {
        if (Running) return;
        if (Stale || _prepared == null) { await Generate(); return; }
        var display = _prepared;
        _prepared = null;
        Running = true;
        try { await display(); }
        catch { Stale = true; throw; }
        finally { Running = false; }
        if (_again) await Generate();
    }

    public async Task Generate()
    {
        if (Running) { _again = true; return; }
        Running = true;
        try
        {
            do
            {
                _again = false;
                _soon.Stop();
                Stale = false;
                _prepared = null;
                await _generate();
            }
            while (_again);
        }
        catch { Stale = true; throw; }
        finally { Running = false; }
    }

    public async Task Show(Panel slot, string pages, List<(string RelativePath, int Line, int Page)> positions,
        IReadOnlyList<Textra.Engine.Topic> topics, Action<bool> focus, Func<IPdfView,Task> configure)
    {
        int generation = _generation;
        if (View == null)
        {
            View = new NativePdfView();
            _controls = new PdfControls(View, () => _outline.IsVisible = !_outline.IsVisible);
            _outline.SelectionChanged += (_, _) =>
            {
                if (_outline.SelectedItem is TreeViewItem { Tag: int page }) _ = View.GoTo(page);
            };
            Grid.SetRow(_controls, 2);
            slot.Children.Add(_controls);
            _viewMessageHandler = message =>
            {
                if (message is PreviewFocus request) focus(request.Escape);
                if (message is PdfState state) _controls.Update(state);
            };
            View.Message += _viewMessageHandler;
            var body = new DockPanel();
            DockPanel.SetDock(_outline, Dock.Left);
            body.Children.Add(_outline);
            body.Children.Add(View.Control);
            Grid.SetRow(body, 1);
            slot.Children.Add(body);
            body.SizeChanged += (_, e) => _outline.Width = Math.Min(240, e.NewSize.Width * 0.44);
        }
        View.Control.IsVisible = true;
        await configure(View);
        if (generation != _generation) return;
        var count = Directory.GetFiles(pages, "p*.svg").Length;
        await View.Load(new Uri(pages), count, Environment.TickCount64);
        if (generation != _generation) return;
        _positions = positions.GroupBy(p => p.RelativePath).ToDictionary(g => g.Key,
            g => g.Select(p => (p.Line, p.Page)).OrderBy(p => p.Line).ToArray());
        _outline.Items.Clear();
        var nodes = new Dictionary<Textra.Engine.Topic, TreeViewItem>();
        foreach (var topic in topics)
        {
            if (!_positions.TryGetValue(topic.RelativePath, out var blocks)) continue;
            var item = new TreeViewItem
            {
                Header = new TextBlock { Text = topic.Title, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                Tag = blocks[0].Page, IsExpanded = topic.Depth <= 1
            };
            nodes[topic] = item;
            var parent = topic.Parent;
            while (parent != null && !nodes.ContainsKey(parent)) parent = parent.Parent;
            (parent == null ? _outline.Items : nodes[parent].Items).Add(item);
        }
        _controls!.OutlineAvailable = nodes.Count > 0;
        if (nodes.Count == 0) _outline.IsVisible = false;
        Loaded = true;
        Page = 0;
    }

    public void Follow(string topic, int line)
    {
        if (!Loaded || View == null || !_positions.TryGetValue(topic, out var blocks)) return;
        int low = 0, high = blocks.Length;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (blocks[mid].Line <= line) low = mid + 1;
            else high = mid;
        }
        var page = blocks[Math.Max(0, low - 1)].Page;
        if (page == Page) return;
        Page = page;
        _ = View.GoTo(page);
    }
}
