using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.App;

// Source ranges belong to the parser. Updating a field splices only its inline
// content, keeping structural syntax and all untouched blocks byte-for-byte.
internal sealed partial class NativeVisualEditor : ScrollViewer
{
    [GeneratedRegex(@"\s+\{#[^\s{}]+\}$")]
    private static partial Regex HeadingAnchorPattern();
    [GeneratedRegex(@"^(?:[ \t]*>[ \t]*)*(?:[ \t]*(?:#{1,6}|[-+*]|\d+[.)])[ \t]+|[ \t]*)$")]
    private static partial Regex SafeJoinPrefixPattern();
    [GeneratedRegex(@"^(?<quote>(?:[ \t]*>[ \t]*)*)(?<indent>[ \t]*)(?<marker>[-+*]|\d+[.)])?[ \t]*$")]
    private static partial Regex ContainerPrefixPattern();

    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, monospace");
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables().UseEmphasisExtras().UsePreciseSourceLocation().Build();
    private readonly VirtualDocumentPanel _page;
    private readonly DispatcherTimer _save = new(), _draft = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly List<(Control Target, string Key, bool IsBackground)> _globalThemed = [];
    internal IBrush? InkBrush { get; private set; }
    internal IBrush? MutedBrush { get; private set; }
    internal IBrush? LineBrush { get; private set; }
    internal IBrush? RaisedBrush { get; private set; }
    internal IBrush? PanelBrush { get; private set; }
    internal IBrush? AccentBrush { get; private set; }

    private IBrush? ResolveThemeBrush(string key) => key switch
    {
        "Ink" => InkBrush, "Muted" => MutedBrush, "Line" => LineBrush,
        "Raised" => RaisedBrush, "Panel" => PanelBrush, "Accent" => AccentBrush,
        _ => null
    } ?? (this.TryFindResource(key, out var value) && value is IBrush brush ? brush : null);

    private void ApplyBrushList(List<(Control Target, string Key, bool IsBackground)> list)
    {
        foreach (var (target, key, isBg) in list)
        {
            var brush = ResolveThemeBrush(key);
            if (brush == null) continue;
            if (target is Border border)
            {
                if (isBg) border.Background = brush;
                else border.BorderBrush = brush;
            }
            else if (target is TextBlock tb)
            {
                if (!isBg) tb.Foreground = brush;
            }
            else if (target is Avalonia.Controls.Primitives.TemplatedControl tc)
            {
                if (isBg) tc.Background = brush;
                else tc.Foreground = brush;
            }
        }
    }

    private void RefreshThemeBrushes()
    {
        IBrush? Read(string key) => this.TryFindResource(key, out var value) && value is IBrush brush ? brush : null;
        InkBrush = Read("Ink");
        MutedBrush = Read("Muted");
        LineBrush = Read("Line");
        RaisedBrush = Read("Raised");
        PanelBrush = Read("Panel");
        AccentBrush = Read("Accent");
        ApplyBrushList(_globalThemed);
        foreach (var slot in _realized)
        {
            if (slot.Themed != null) ApplyBrushList(slot.Themed);
            if (slot.TableState is { } vt)
                foreach (var band in vt.RealizedBands)
                    if (band.Themed != null) ApplyBrushList(band.Themed);
        }
        foreach (var f in _fields)
        {
            if (f.Box == null) continue;
            f.RefreshTheme?.Invoke();
            if (f.Model.HasStyles) f.Box.Restyle();
        }
    }

    private void TrackThemed(Control target, string key, bool isBg)
    {
        if (_realizingBand != null) (_realizingBand.Themed ??= []).Add((target, key, isBg));
        else if (_realizingSlot != null) (_realizingSlot.Themed ??= []).Add((target, key, isBg));
        else _globalThemed.Add((target, key, isBg));
    }

    private void ApplyThemeBorder(Border border, string key)
    {
        border.BorderBrush = ResolveThemeBrush(key);
        TrackThemed(border, key, false);
    }

    private void ApplyThemeBackground(Control control, string key)
    {
        var brush = ResolveThemeBrush(key);
        if (control is Border border) border.Background = brush;
        else if (control is Avalonia.Controls.Primitives.TemplatedControl tc) tc.Background = brush;
        TrackThemed(control, key, true);
    }

    private void ApplyThemeForeground(Control control, string key)
    {
        var brush = ResolveThemeBrush(key);
        if (control is TextBlock tb) tb.Foreground = brush;
        else if (control is Avalonia.Controls.Primitives.TemplatedControl tc) tc.Foreground = brush;
        TrackThemed(control, key, false);
    }

    private sealed class Field(VisualText model, int start, int end, int block, string kind, BlockSlot slot, int id)
    {
        internal readonly VisualText Model = model;
        internal VisualField? Box;
        internal int Start = start, End = end, Block = block;
        internal readonly string Kind = kind;
        internal BlockSlot Slot = slot;
        internal readonly int Id = id;
        internal bool Tail, NeedsClosingLine, IsHeaderCell, IsDiagram, IsFigureCaption, IsHtmlInlineBlock, IsCalloutContinuation, CalloutMarkerOnly;
        // Only separators created for new paragraphs may be removed when their text is erased.
        internal string InsertedSeparator = "";
        internal bool SeparatorPending;
        internal int FenceLength, FigureNumber, FigureEndDelta, CalloutMarkerDelta;
        internal int SelectionStart, SelectionEnd, CaretIndex;
        internal int? VimHead;
        internal TextAlignment CellAlignment = TextAlignment.Left;
        internal string? DiagramCaption, CaptionEmpty, FigureUrl, FigureTitle, CalloutTitle, CodeLinePrefix, CaptionOriginal;
        internal char CalloutFold = ' ';
        internal TextBlock? CaptionLabel;
        internal Action? Expand, Zoom, FocusChanged, SelectionUpdated, RefreshTheme;
        internal Action<string>? RefreshDrawing;
        internal Cell? Cell;
        internal readonly List<(int Start, int End, int Index)> Problems = [];
        internal readonly List<(int Start, int Length, string Severity)> Underlines = [];
        internal readonly List<(int Start, int Length)> Matches = [];
        internal (int Start, int Length)[] Misspellings = [];
    }
    private sealed class HistoryEntry(string? fullBody, int index, int caret)
    {
        internal string? FullBody = fullBody;
        internal int Offset, AfterLength;
        internal string? BeforeSlice;
        internal readonly int Index = index;
        internal readonly int Caret = caret;

        internal void CompressAgainst(string nextBody)
        {
            if (FullBody is not { } before) return;
            int min = Math.Min(before.Length, nextBody.Length);
            int prefix = 0;
            while (prefix < min && before[prefix] == nextBody[prefix]) prefix++;
            int suffix = 0;
            int maxSuffix = min - prefix;
            while (suffix < maxSuffix && before[before.Length - 1 - suffix] == nextBody[nextBody.Length - 1 - suffix]) suffix++;
            Offset = prefix;
            AfterLength = nextBody.Length - prefix - suffix;
            BeforeSlice = before.Substring(prefix, before.Length - prefix - suffix);
            FullBody = null;
        }

        internal string RestoreFrom(string currentBody) =>
            FullBody ?? string.Concat(currentBody.AsSpan(0, Offset), BeforeSlice, currentBody.AsSpan(Offset + AfterLength));
    }

    private readonly List<Field> _fields = [];
    private int _nextFieldId;
    private Field? _current;
    private readonly List<HistoryEntry> _undo = [], _redo = [];
    private Uri? _folder, _root;
    private double _size = 16;
    private string _nl = "\n";
    internal event Action<string, string>? Changed, Draft;
    internal event Action<int>? CursorMoved;
    internal event Action? SelectionChanged;
    internal string Topic { get; private set; } = "";
    internal string Markdown { get; private set; } = "";
    internal string Kind => _current?.Kind ?? "paragraph";
    internal Mark Style => _current is { } cur ? cur.Model.Pending ??
        cur.Model.At((cur.Box?.SelectionStart ?? cur.SelectionStart) == (cur.Box?.SelectionEnd ?? cur.SelectionEnd)
            ? (cur.Box?.CaretIndex ?? cur.CaretIndex) - 1
            : Math.Min(cur.Box?.SelectionStart ?? cur.SelectionStart, cur.Box?.SelectionEnd ?? cur.SelectionEnd)) : default;

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    internal NativeVisualEditor() : this(false) { }

    private NativeVisualEditor(bool preview)
    {
        _preview = preview;
        _page = new VirtualDocumentPanel(this) { Margin = new Thickness(30, 24, 30, 60), Footer = _author };
        if (preview) return;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Visible;
        AllowAutoHide = false;
        Background = Brushes.Transparent;
        this.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("Ink"));
        AttachedToVisualTree += (_, _) => RefreshThemeBrushes();
        ActualThemeVariantChanged += (_, _) => RefreshThemeBrushes();
        ResourcesChanged += (_, _) => RefreshThemeBrushes();
        RefreshThemeBrushes();
        Content = new Grid { Children = { _page, _selectionLayer } };
        _blinkTimer.Tick += BlinkTick;
        DetachedFromVisualTree += (_, _) => _blinkTimer.Stop();
        AddHandler(KeyDownEvent, (_, _) => ResetBlink(), RoutingStrategies.Tunnel, true);
        AddHandler(PointerPressedEvent, (_, _) => ResetBlink(), RoutingStrategies.Tunnel, true);
        AddHandler(PointerMovedEvent, (_, _) =>
        {
            if (_blinkTimer.IsEnabled) ResetBlink();
        }, RoutingStrategies.Tunnel, true);
        InitializeSelectionBar();
        InitializeDragDrop();
        InitializeBlameUi();
        TrackSelection();
        ScrollChanged += (_, e) =>
        {
            if (e.OffsetDelta.Y != 0 && _blinkTimer.IsEnabled) ResetBlink();
            if (!_adjustingScroll && (e.OffsetDelta.Y != 0 || e.ViewportDelta.Y != 0))
                SyncViewport();
            if (e.OffsetDelta.Y != 0 && IsEffectivelyVisible && !_adjustingScroll)
                Scrolled?.Invoke(Position());
        };
        SizeChanged += (_, _) => SyncViewport();
        _save.Interval = TimeSpan.FromMilliseconds(400);
        _save.Tick += (_, _) => Flush();
        _draft.Tick += (_, _) => { _draft.Stop(); Draft?.Invoke(Topic, Markdown); };
        AddHandler(KeyDownEvent, (_, e) => HandleDiagnosticKey(e), RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Avalonia.Automation.AutomationProperties.SetName(this, Label("Visual editor", "Editor visual"));
        AddHandler(PointerPressedEvent, OnEditorPointerPressed, RoutingStrategies.Bubble, true);
        AddHandler(PointerMovedEvent, OnEditorPointerMoved, RoutingStrategies.Tunnel, true);
        PointerExited += (_, _) => { if (!_diagnosticKeyboard) HideDiagnostic(); };
        _diagnosticCard.PointerEntered += (_, _) => CancelDiagnosticDismissal();
        _diagnosticCard.PointerExited += (_, _) => ScheduleDiagnosticDismissal();
        DetachedFromVisualTree += (_, _) => HideDiagnostic();
        ScrollChanged += (_, e) => { if (e.OffsetDelta != default) HideDiagnostic(); };
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!_diagnosticCard.IsPointerOver) HideDiagnostic();
            if (!_blameCard.IsPointerOver && !_blameButtonHost.IsPointerOver) HideBlameCard();
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnEditorPointerReleased, RoutingStrategies.Bubble, true);
        AddHandler(ContextRequestedEvent, OnEditorContextRequested, RoutingStrategies.Bubble);
        AddHandler(TextInputEvent, OnEditorTextInput, RoutingStrategies.Tunnel);
    }

    internal void Configure(EditorOptions options)
    {
        _blinkEnabled = options.VimCursorBlink;
        ResetBlink();
        _toolSize = options.Density == "normal" ? 32 : 28;
        bool layoutChanged = _page.MaxWidth != (options.FullWidth ? double.PositiveInfinity : options.TextWidth) || Math.Abs(_size - options.FontSize) > 0.01;
        _page.MaxWidth = options.FullWidth ? double.PositiveInfinity : options.TextWidth;
        _save.Interval = TimeSpan.FromMilliseconds(Math.Max(1, options.Delay));
        _size = options.FontSize;
        _spelling = options.Spelling;
        CheckSpelling();
        _leader = options.Leader;
        if (options.Vim != (VimMode != "")) Mode(options.Vim ? "normal" : "");
        foreach (var f in _fields)
        {
            if (f.Box != null)
            {
                f.Box.FontSize = SizeFor(f.Kind);
                f.Box.MinHeight = f.Box.FontSize * 1.4;
            }
            if (f.CaptionLabel != null && f.Kind == "figure")
                f.CaptionLabel.FontSize = SizeFor("figure");
        }
        if (layoutChanged && _slots.Count > 0)
        {
            OnContentWidthChanged(_page.LastAvailableWidth);
            _page.RecomputePositions();
            _page.InvalidateMeasure();
            SyncViewport();
        }
    }

    internal void Load(string topic, string text, string folder, string? docs = null)
    {
        HideDiagnostic();
        HideBlameCard();
        CancelDrag();
        HideBlockHandle();
        _save.Stop();
        _draft.Stop();
        _undo.Clear();
        _redo.Clear();
        if (Topic != topic)
        {
            _editingBlock = null;
            _blame = default;
            _blameBaseMarkdown = null;
        }
        _problems = default;
        _snippetOverrides.Clear();
        Topic = topic;
        if (VimMode != "") VimMode = "normal";
        _sequence = "";
        _leaderPrefix = null;
        _nl = text.Contains("\r\n") ? "\r\n" : "\n";
        Uri.TryCreate(folder, UriKind.Absolute, out _folder);
        _root = docs == null ? _folder : new Uri(Path.TrimEndingDirectorySeparator(docs) + Path.DirectorySeparatorChar);
        _adjustingScroll = true;
        try { Offset = default; }
        finally { _adjustingScroll = false; }
        Render(text);
    }

    internal void LoadTopic(System.Text.Json.JsonElement topic, string? docs = null)
    {
        Context(topic);
        if (topic.TryGetProperty("firstFigure", out var number)) _firstFigure = number.GetInt32();
        else _firstFigure = 1;
        var problems = topic.TryGetProperty("problems", out var p) ? p : default;
        _save.Stop();
        _draft.Stop();
        _undo.Clear();
        _redo.Clear();
        var topicName = topic.GetProperty("topic").GetString()!;
        if (Topic != topicName)
        {
            _editingBlock = null;
            _blame = default;
            _blameBaseMarkdown = null;
        }
        _problems = problems;
        _snippetOverrides.Clear();
        Topic = topicName;
        if (VimMode != "") VimMode = "normal";
        _sequence = "";
        _leaderPrefix = null;
        var text = topic.GetProperty("markdown").GetString()!;
        _nl = text.Contains("\r\n") ? "\r\n" : "\n";
        Uri.TryCreate(topic.GetProperty("base").GetString()!, UriKind.Absolute, out _folder);
        _root = docs == null ? _folder : new Uri(Path.TrimEndingDirectorySeparator(docs) + Path.DirectorySeparatorChar);
        _adjustingScroll = true;
        try { Offset = default; }
        finally { _adjustingScroll = false; }
        Render(text);
    }

    internal void ReleaseDocument()
    {
        HideDiagnostic();
        HideBlameCard();
        CancelDrag();
        HideBlockHandle();
        _blameButtonHost.IsVisible = false;
        _save.Stop();
        _draft.Stop();
        _spellRevision++;
        ClearRange();
        _selectionBar.Child = null;
        _current = null;
        _undo.Clear();
        _redo.Clear();
        foreach (var f in _fields)
        {
            if (f.Box != null) { f.Box.Editor = null; f.Box.FieldHandle = null; f.Box = null; }
        }
        _fields.Clear();
        _slots.Clear();
        _realized.Clear();
        _globalThemed.Clear();
        _hasProblemDecorations = false;
        _hasMisspellings = false;
        _page.Children.Clear();
        ClearFigureCache();
        _markers.Clear();
        _markerOffsets.Clear();
        _snippetOverrides.Clear();
        _history.Clear();
        _blameBaseMarkdown = null;
        _editingBlock = null;
        _problems = _blame = _variables = _references = default;
        Markdown = Topic = "";
    }

    internal void Flush()
    {
        if (!_save.IsEnabled) return;
        _draft.Stop();
        _save.Stop();
        Changed?.Invoke(Topic, Markdown);
    }

    internal void MarkDirty()
    {
        _save.Stop();
        _save.Start();
        _draft.Stop();
        _draft.Start();
    }

    internal event Action? BodyEdited;

    private void Schedule()
    {
        _editingBlock = _current;
        BodyEdited?.Invoke();
        HideDiagnostic();
        CheckSpelling();
        if (_blame.ValueKind == System.Text.Json.JsonValueKind.Object) Blame(_blame);
        _save.Stop();
        _save.Start();
        _draft.Stop();
        _draft.Start();
        SelectionChanged?.Invoke();
    }

    private void Render(string text, MarkdownDocument? parsed = null)
    {
        ClearRange();
        CancelDrag();
        HideBlockHandle();
        HideBlameCard();
        _blameButtonHost.IsVisible = false;
        _globalThemed.Clear();
        _hasProblemDecorations = false;
        _hasMisspellings = false;
        _author.IsVisible = false;
        _current = null;
        foreach (var f in _fields)
        {
            if (f.Box != null) { f.Box.Editor = null; f.Box.FieldHandle = null; f.Box = null; }
        }
        _fields.Clear();
        _slots.Clear();
        _realized.Clear();
        _nextFieldId = 0;
        _page.Children.Clear();
        _page.Children.Add(_author);
        Markdown = text;
        var document = parsed ?? Markdig.Markdown.Parse(text, Pipeline);
        ReadMarkers(document);
        PartitionDocument(document);
        Renumber();
        if (_problems.ValueKind == System.Text.Json.JsonValueKind.Array && _problems.GetArrayLength() > 0) DecorateProblems();
        _page.RecomputePositions();
        _current = _fields[0];
        SyncViewport(initial: true);
        CheckSpelling();
        SelectionChanged?.Invoke();
    }

    private Control Draw(Block block, string kind, int start)
    {
        switch (block)
        {
            case ListBlock list:
                var items = new StackPanel { Spacing = 4, Margin = new Thickness(14, 0, 0, 0) };
                int n = int.TryParse(list.OrderedStart, out var first) ? first : 1;
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    var row = new DockPanel();
                    var bullet = new TextBlock { Text = list.IsOrdered ? $"{n++}." : "•", MinWidth = 28, FontSize = _size };
                    DockPanel.SetDock(bullet, Dock.Left);
                    row.Children.Add(bullet);
                    row.Children.Add(Draw(item, list.IsOrdered ? "numberedList" : "bulletList", item.Span.Start));
                    items.Children.Add(row);
                }
                return items;
            case Table table: return DrawTable(table);
            case QuoteBlock quote:
                return DrawQuote(quote, start);
            case ListItemBlock { Count: 0 }:
                return BindNextField();
            case ContainerBlock container:
                if (container.Count == 1)
                    return Draw(container[0], kind, start);
                var children = new StackPanel { Spacing = 6 };
                foreach (var child in container)
                    children.Children.Add(Draw(child, kind, start));
                return children;
            case HtmlBlock html: return HtmlContent(html, kind, start);
            case ThematicBreakBlock:
                return Frame(new Border(), "Line", new Thickness(0, 1, 0, 0));
            case FencedCodeBlock code:
                if (code.ClosingFencedCharCount == 0 ||
                    !(_realizeCursor < _fields.Count && _fields[_realizeCursor].Slot == _realizingSlot && _fields[_realizeCursor].Kind == "codeBlock"))
                {
                    var warning = new TextBlock { Text = Label("Unclosed code block", "Bloque de código sin cerrar"),
                        FontWeight = FontWeight.SemiBold };
                    var body = new TextBlock { Text = code.Lines.ToString(), TextWrapping = TextWrapping.Wrap,
                        FontFamily = MonoFont, FontSize = SizeFor("codeBlock") };
                    return Frame(new StackPanel { Spacing = 6, Children = { warning, body } }, "Line", new Thickness(1));
                }
                var codeInput = BindNextField();
                return CodePanel(code, codeInput);
            case CodeBlock code:
                if (_realizeCursor < _fields.Count && _fields[_realizeCursor].Slot == _realizingSlot &&
                    _fields[_realizeCursor].Kind == "codeBlock")
                {
                    var input = BindNextField();
                    return Frame(input, "Line", new Thickness(1));
                }
                return new TextBlock { Text = code.Lines.ToString(), TextWrapping = TextWrapping.Wrap,
                    FontFamily = MonoFont, FontSize = SizeFor("codeBlock") };
            case LeafBlock { Inline: { FirstChild: { } a, LastChild: { } b } inline }:
                if (a == b && a is LinkInline { IsImage: true } image) return Figure(image);
                if (block is ParagraphBlock && a is LiteralInline firstLit && firstLit.Content.AsSpan().StartsWith("--8<-- "))
                {
                    var literalText = string.Concat(inline.Descendants<LiteralInline>().Select(l => l.Content.ToString()));
                    if (literalText.StartsWith("--8<-- ") && !literalText.Contains('\n'))
                    {
                        var path = literalText[7..].Trim().Trim('"');
                        return _preview ? Badge(path) : Snippet(path, start);
                    }
                }
                if (_realizeCursor < _fields.Count)
                {
                    var nextField = _fields[_realizeCursor];
                    if (nextField.Slot == _realizingSlot && nextField.Kind != "figure" && nextField.Kind != "codeBlock" &&
                        (kind != "cell" || nextField.Kind == "cell"))
                    {
                        return BindNextField();
                    }
                }
                return Badge(string.Join(" ", inline.Descendants<LiteralInline>().Select(l => l.Content.ToString())));
            default:
                return Badge("⋯");
        }
    }

    private Control DrawQuote(QuoteBlock quote, int start)
    {
        if (_realizeCursor < _fields.Count && _fields[_realizeCursor].Slot == _realizingSlot &&
            !_fields[_realizeCursor].IsCalloutContinuation &&
            _fields[_realizeCursor].CalloutTitle != null)
        {
            var calloutField = _fields[_realizeCursor];
            var title = calloutField.CalloutTitle!;
            var fold = calloutField.CalloutFold;
            var delta = calloutField.CalloutMarkerDelta;
            var label = L.Native("slash." + title.ToLowerInvariant() + ".label");
            if (label.StartsWith("slash.")) label = title;
            var heading = EditorControls.Tool("Callout" + calloutField.Id,
                (fold == '+' ? "⌄  " : fold == '-' ? "›  " : "") + label, label, () =>
                {
                    var at = calloutField.Block + delta;
                    Replace(at, at + (fold == ' ' ? 0 : 1), fold == '+' ? "-" : "+", _fields.IndexOf(calloutField));
                });
            heading.HorizontalAlignment = HorizontalAlignment.Left;
            heading.FontWeight = FontWeight.SemiBold;
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(heading);
            int firstChild = calloutField.CalloutMarkerOnly && quote.Count > 1 ? 1 : 0;
            for (int i = firstChild; i < quote.Count; i++)
                body.Children.Add(Draw(quote[i], "callout", start));
            var card = new Border
            {
                Child = body,
                Padding = new Thickness(12, 8),
                BorderThickness = new Thickness(3, 1, 1, 1),
                CornerRadius = new CornerRadius(6)
            };
            ApplyThemeBorder(card, "Accent");
            ApplyThemeBackground(card, "Raised");
            return card;
        }
        var children = new StackPanel { Spacing = 6 };
        foreach (var child in quote)
            children.Children.Add(Draw(child, "quote", start));
        return Frame(children, "Accent", new Thickness(3, 0, 0, 0));
    }

    private Border Frame(Control child, string color, Thickness thickness)
    {
        var box = new Border { Child = child, Padding = new Thickness(9, 6), BorderThickness = thickness };
        ApplyThemeBorder(box, color);
        return box;
    }

    private Control Badge(string label) => Frame(new TextBlock
        { Text = string.IsNullOrWhiteSpace(label) ? "⋯" : label, TextWrapping = TextWrapping.Wrap }, "Line", new Thickness(1));

    private double SizeFor(string kind) => _size * (kind switch
    {
        "codeBlock" => .9, "figure" => .86, "heading1" => 2, "heading2" => 1.65, "heading3" => 1.4, "heading4" => 1.2, _ => 1
    });

    private Field? FieldOf(VisualField box) => box.FieldHandle as Field;

    internal void OnFieldTextChanged(VisualField box)
    {
        if (FieldOf(box) is not { } field) return;
        var model = box.Model;
        if (model.Text == box.Text || !_fields.Contains(field)) return;
        if (model.SplitsToken(box.Text ?? ""))
        {
            box.Text = model.Text;
            return;
        }
        Remember();
        if (VimMode == "insert" && !_replaying && box.Text is { } value && value.Length > model.Text.Length)
        {
            var n = value.Length - model.Text.Length;
            var offset = 0;
            while (offset < model.Text.Length && value[offset] == model.Text[offset]) offset++;
            _insertion += value.Substring(offset, n);
        }
        model.Change(box.Text ?? "", box.CaretIndex);
        Commit(field);
    }

    internal void OnFieldSelectionChanged(VisualField box)
    {
        if (FieldOf(box) is not { } field) return;
        field.SelectionStart = box.SelectionStart;
        field.SelectionEnd = box.SelectionEnd;
        field.SelectionUpdated?.Invoke();
        if (!_dragging) QueueSelectionBar();
    }

    internal void OnFieldCaretChanged(VisualField box)
    {
        if (FieldOf(box) is not { } field) return;
        field.CaretIndex = box.CaretIndex;
        if (box.IsFocused) ResetBlink();
        if (_current != field || box.CaretIndex < 0) return;
        if (field.Kind == "codeBlock")
            CursorMoved?.Invoke(LineOf(field) + box.Model.Text.AsSpan(0, Math.Min(box.CaretIndex, box.Model.Text.Length)).Count('\n'));
        SelectionChanged?.Invoke();
    }

    internal void OnFieldFocusChanged(VisualField box)
    {
        if (FieldOf(box) is not { } field) return;
        if (field.Kind == "figure")
        {
            if (box.IsFocused) field.CaptionOriginal = field.Model.Text;
            else field.CaptionOriginal = null;
        }
        field.FocusChanged?.Invoke();
        if (!box.IsFocused)
        {
            if (_current == field) ResetBlink();
            return;
        }
        _current = field;
        ResetBlink();
        Blame(_blame);
        CursorMoved?.Invoke(LineOf(field));
        SelectionChanged?.Invoke();
    }

    private void OnEditorPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual v && v.FindAncestorOfType<VisualField>(true) is { } box)
        {
            box.Model.Pending = null;
            _goalX = null;
            if (FieldOf(box)?.Kind == "figure" && VimMode == "normal") BeginInsert("i");
        }
    }

    private string Separator(int offset)
    {
        if (offset == 0 || Markdown[..offset].EndsWith(_nl + _nl, StringComparison.Ordinal)) return "";
        return Markdown[..offset].EndsWith(_nl, StringComparison.Ordinal) ? _nl : _nl + _nl;
    }

    private void Commit(Field field, bool schedule = true)
    {
        var model = field.Model;
        var prefix = field.Tail ? Separator(field.Start) : field.SeparatorPending ? field.InsertedSeparator : "";
        var lineStart = LineStart(Markdown, field.Start);
        var linePrefix = Markdown.AsSpan(lineStart, Math.Max(0, field.Start - lineStart));
        var quoteCont = field.Kind is "quote" or "callout"
            ? (QuoteContinuationPrefix(linePrefix) is { Length: > 0 } q ? q : "> ")
            : field.Kind is "bulletList" or "numberedList"
                ? QuoteContinuationPrefix(linePrefix)
                : "";
        string text;
        if (field.Kind == "codeBlock")
        {
            text = model.Text;
            if (field.FenceLength > 0)
            {
                ProtectFence(field, text);
                if (!string.IsNullOrEmpty(field.CodeLinePrefix))
                    text = text.Length == 0 && field.NeedsClosingLine
                        ? ""
                        : field.CodeLinePrefix + text.ReplaceLineEndings(_nl + field.CodeLinePrefix);
            }
            else
            {
                var codePrefix = field.CodeLinePrefix ?? "    ";
                text = text.ReplaceLineEndings(_nl + codePrefix);
            }
        }
        else
        {
            text = model.Serialize(cell: field.Kind == "cell").ReplaceLineEndings(_nl + quoteCont);
        }
        var suffix = field.NeedsClosingLine && text.Length != 0 ? _nl : "";
        if (suffix.Length != 0) field.NeedsClosingLine = false;
        if (field.Tail) field.InsertedSeparator = prefix;
        if (text.Length == 0 && field.InsertedSeparator.Length > 0)
        {
            if (!field.SeparatorPending && !field.Tail &&
                Markdown.AsSpan(0, field.Start).EndsWith(field.InsertedSeparator, StringComparison.Ordinal))
            {
                field.Start -= field.InsertedSeparator.Length;
                if (field.Kind == "paragraph") field.Block = field.Start;
            }
            field.SeparatorPending = true;
            prefix = "";
        }
        else if (field.SeparatorPending)
        {
            if (field.Kind == "paragraph") field.Block = field.Start + prefix.Length;
            field.SeparatorPending = false;
        }
        var delta = prefix.Length + text.Length + suffix.Length - (field.End - field.Start);
        Markdown = Markdown[..field.Start] + prefix + text + suffix + Markdown[field.End..];
        field.Start += prefix.Length;
        field.End = field.Start + text.Length;
        if (field.Tail)
        {
            field.Block = field.Start;
            field.Tail = false;
            field.Slot.IsTail = false;
            field.Slot.IsSimpleText = true;
        }
        ShiftFields(_fields.IndexOf(field) + 1, field.Start, delta);
        if (field.Kind == "figure") Renumber();
        field.Box?.Restyle();
        if (schedule) Schedule();
    }

    private void ShiftFields(int index, int offset, int delta)
    {
        for (int i = index; i < _fields.Count; i++)
        {
            var later = _fields[i];
            if (later.Block >= offset) later.Block += delta;
            later.Start += delta;
            later.End += delta;
        }
    }

    private HistoryEntry Snapshot() => new(Markdown, _fields.IndexOf(_current!), _current?.Box?.CaretIndex ?? _current?.CaretIndex ?? 0);
    private void Remember()
    {
        _redo.Clear();
        if (_undo.Count > 0) _undo[^1].CompressAgainst(Markdown);
        _undo.Add(Snapshot());
        if (_undo.Count > 100) _undo.RemoveAt(0);
    }

    private void History(bool undo)
    {
        var (from, to) = undo ? (_undo, _redo) : (_redo, _undo);
        if (from.Count == 0) return;
        var entry = from[^1];
        from.RemoveAt(from.Count - 1);
        var text = entry.RestoreFrom(Markdown);
        if (to.Count > 0) to[^1].CompressAgainst(Markdown);
        to.Add(Snapshot());
        if (to.Count > 100) to.RemoveAt(0);
        Render(text);
        Edit(entry.Index, entry.Caret);
        Schedule();
    }

    internal IReadOnlyList<(int Index, string Kind, bool Tail, string Text)> FieldSnapshot() =>
        _fields.Select((f, i) => (i, f.Kind, f.Tail, f.Model.Text)).ToArray();

    internal (int Start, int End) FieldSpan(int index) =>
        index >= 0 && index < _fields.Count ? (_fields[index].Start, _fields[index].End) : (0, 0);

    internal int SafeInsertionOffset(int index)
    {
        if (index < 0 || index >= _fields.Count) return 0;
        var model = _fields[index].Model;
        if (!model.SplitsToken("X" + model.Text)) return 0;
        if (!model.SplitsToken(model.Text + "X")) return model.Text.Length;
        for (int i = 0; i <= model.Text.Length; i++)
            if (!model.SplitsToken(model.Text.Insert(i, "X"))) return i;
        return model.Text.Length;
    }

    internal void Edit(int index, int caret = 0)
    {
        _current = _fields[Math.Clamp(index, 0, _fields.Count - 1)];
        EnsureRealized(_current, aroundViewport: true);
        _current.Expand?.Invoke();
        var box = _current.Box!;
        // A newly attached field has no scroll coordinates until its first layout.
        if (!box.IsArrangeValid) UpdateLayout();
        box.Focus();
        box.CaretIndex = Math.Clamp(caret, 0, _current.Model.Text.Length);
        box.BringIntoView();
        SyncViewport();
    }

    internal void FocusBlock()
    {
        if (_current == null) return;
        EnsureRealized(_current, aroundViewport: true);
        _current.Expand?.Invoke();
        _current.Box?.Focus();
    }

    internal string Find(FindRequest request)
    {
        if (request.Query.Length == 0) return "";
        var comparison = request.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var matches = new List<(Field Field, int Start)>();
        foreach (var field in _fields)
        {
            var text = field.Model.Text;
            for (int i = 0; (i = text.IndexOf(request.Query, i, comparison)) >= 0; i += request.Query.Length)
                matches.Add((field, i));
        }
        if (matches.Count == 0) return "0 / 0";
        int selected = matches.FindIndex(m => m.Field == _current &&
            (m.Field.Box?.SelectionStart ?? m.Field.SelectionStart) == m.Start &&
            (m.Field.Box?.SelectionEnd ?? m.Field.SelectionEnd) == m.Start + request.Query.Length);
        if (request.Action == "all" || (request.Action == "replace" && selected >= 0))
        {
            var last = request.Action == "all" ? matches.Count - 1 : selected;
            var first = request.Action == "all" ? 0 : selected;
            Remember();
            int replaced = 0;
            for (int i = last; i >= first; i--)
            {
                var (field, at) = matches[i];
                var model = field.Model;
                var value = model.Text.Remove(at, request.Query.Length).Insert(at, request.Replacement);
                if (model.SplitsToken(value)) continue;
                replaced++;
                model.Pending = null;
                model.Change(value, at);
                if (field.Box != null) field.Box.Text = model.Text;
                Commit(field, schedule: false);
            }
            if (replaced > 0) Schedule();
            if (request.Action == "all") return replaced.ToString();
            return Find(request with { Action = "next" });
        }
        var index = request.Action switch
        {
            "previous" => selected <= 0 ? matches.Count - 1 : selected - 1,
            "next" => (selected + 1) % matches.Count,
            _ => 0
        };
        var (target, offset) = matches[index];
        _current = target;
        EnsureRealized(target, aroundViewport: true);
        var box = target.Box!;
        if (!box.IsArrangeValid) UpdateLayout();
        SetFieldSelection(target, offset, offset + request.Query.Length);
        box.BringIntoView();
        SyncViewport();
        return $"{index + 1} / {matches.Count}";
    }

    internal void NavigateText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        for (int i = 0; i < _fields.Count; i++)
        {
            var f = _fields[i];
            var model = f.Model;
            int at = model.Text.IndexOf(text, StringComparison.OrdinalIgnoreCase);
            int length = text.Length;
            if (at < 0)
            {
                foreach (var run in model.Runs(0, model.Text.Length))
                {
                    var mark = run.Style;
                    if (mark.Link?.Contains(text, StringComparison.OrdinalIgnoreCase) != true) continue;
                    (at, length, _) = run;
                    break;
                }
            }
            if (at < 0 && f.Kind == "figure" && Markdown.AsSpan(f.End, LineEnd(Markdown, f.End) - f.End)
                    .Contains(text, StringComparison.OrdinalIgnoreCase))
                (at, length) = (0, model.Text.Length);
            if (at < 0) continue;
            Edit(i, at);
            SetFieldSelection(f, at, at + length);
            return;
        }
    }

    internal void NavigateLine(int line, bool near)
    {
        int at = 0;
        for (int n = 0; n < line; n++)
        {
            int end = Markdown.IndexOf('\n', at);
            if (end < 0) return;
            at = end + 1;
        }
        int index = _fields.FindIndex(f => f.End >= at);
        if (index < 0) return;
        var field = _fields[index];
        int offset = 0;
        for (int n = LineOf(field); n < line; n++)
        {
            int end = field.Model.Text.IndexOf('\n', offset);
            if (end < 0) break;
            offset = end + 1;
        }
        Edit(index, offset);
        if (field.Box?.LayoutForNavigation?.HitTestTextPosition(offset) is not { } rect ||
            field.Box.TranslatePoint(rect.TopLeft, this) is not { } pos) return;
        var dy = near ? Math.Min(0, pos.Y) + Math.Max(0, pos.Y + rect.Height - Viewport.Height)
                      : pos.Y + (rect.Height - Viewport.Height) / 2;
        Offset += new Vector(0, dy);
        SyncViewport();
    }

    internal void NavigateTo(int offset, int length = 0)
    {
        var index = _fields.FindIndex(f => f.End >= offset);
        if (index < 0) return;
        var field = _fields[index];
        Edit(index, offset - field.Start);
        var caret = field.Box!.CaretIndex;
        SetFieldSelection(field, caret, Math.Min(caret + length, field.Model.Text.Length));
    }

    // A blank line has no node in the Markdown tree. Parse a temporary text node
    // to put the caret in the gap, then remove it before publishing the edit.
    private void EmptyField(int start, int end, string before, string after)
    {
        var offset = start + before.Length;
        var text = Markdown[..start] + before + after + Markdown[end..];
        if (!TryStructuralEdit(text.Insert(offset, "\uE000"))) return;
        var index = _fields.FindIndex(f => f.Start == offset && f.Model.Text == "\uE000");
        if (index < 0)
        {
            Render(text);
            NavigateTo(offset);
        }
        else
        {
            var field = _fields[index];
            field.Model.Change("", 0);
            if (field.Box != null) field.Box.Text = "";
            Commit(field);
            Edit(index);
        }
        Schedule();
    }

    private void Replace(int start, int end, string value, int focus, int caret = 0)
    {
        if (!TryStructuralEdit(Markdown[..start] + value + Markdown[end..])) return;
        Edit(focus, caret);
        Schedule();
    }

    // Check structural splices before replacing the live controls or recording undo.
    // Loading an existing malformed topic and undoing edits must still be possible.
    private bool TryStructuralEdit(string text)
    {
        static int Unclosed(MarkdownDocument doc) =>
            doc.Descendants<FencedCodeBlock>().Count(block => block.ClosingFencedCharCount == 0);

        var document = Markdig.Markdown.Parse(text, Pipeline);
        var count = Unclosed(document);
        if (count > 0 && count > Unclosed(Markdig.Markdown.Parse(Markdown, Pipeline)))
        {
            Message(Label("Edit cancelled because it would leave a code block open.",
                "Edición cancelada porque dejaría un bloque de código abierto."));
            return false;
        }
        Remember();
        Render(text, document);
        return true;
    }

    private (int Start, int End) BlockRange(Field field)
    {
        if (!field.Tail)
            foreach (var block in Markdig.Markdown.Parse(Markdown, Pipeline))
                if (block.Span.Start <= field.Start && block.Span.End >= field.End - 1)
                    return (block.Span.Start, block.Span.End + 1);
        return (field.Block, field.End);
    }

    private void OpenBeside(Field field, bool below)
    {
        var (start, end) = BlockRange(field);
        if (below) EmptyField(end, end, _nl + _nl, "");
        else EmptyField(start, start, "", _nl + _nl);
    }

    internal void Insert(string value, bool inline = true)
    {
        if (_current is not { } field) return;
        var index = _fields.IndexOf(field);
        if (!inline)
        {
            var end = BlockRange(field).End;
            var next = end;
            while (next < Markdown.Length && Markdown[next] is '\r' or '\n') next++;
            index = _fields.TakeWhile(f => f.Start < next && !f.Tail).Count() - 1;
            Replace(next, next, Separator(next) + value.ReplaceLineEndings(_nl) + _nl + _nl, index + 1);
            return;
        }
        EnsureRealized(field);
        var box = field.Box!;
        var left = Math.Min(box.SelectionStart, box.SelectionEnd);
        var right = Math.Max(box.SelectionStart, box.SelectionEnd);
        if (field.Kind == "codeBlock") { ChangeText(field, left, right, value); box.CaretIndex = Math.Min(left + value.Length, field.Model.Text.Length); return; }
        var before = field.Model.Serialize(0, left);
        var after = field.Model.Serialize(right);
        Replace(field.Start, field.End, (field.Tail ? Separator(field.Start) : "") + before + value + after,
            index, left + value.Length);
    }

    internal static bool Supports(string id) => id.StartsWith("admonition:") || id is "admonition" or "internal" or "indent" or "outdent" or "blame" or "condition" or "editShared" or "undo" or "redo" or "bold" or "italic" or "code" or "bulletList"
        or "numberedList" or "quote" or "paragraph" or "heading1" or "heading2" or "heading3" or "heading4"
        or "heading5" or "heading6" or "link" or "figure" or "reference" or "variable" or "shared" or "table" or "codeBlock";

    internal void Format(string id)
    {
        if (id is "undo" or "redo") { History(id == "undo"); return; }
        if (_current is not { } field) return;
        if ((_endSelection != null || VisualMode) && id is "bold" or "italic" or "code") { FormatRange(id); return; }
        if (MenuCommand(field, id)) return;
        if (!Supports(id)) return;
        if (id == "table")
        {
            var title = L.Native("table.column", _language);
            Insert($"| {title} 1 | {title} 2 |\n| --- | --- |\n|  |  |\n|  |  |", false);
            return;
        }
        if (field.Kind == "codeBlock") return;
        if (id == "codeBlock")
        {
            ConvertToCode(field);
            return;
        }
        EnsureRealized(field);
        var box = field.Box!;
        box.Focus();
        if (id is "bold" or "italic" or "code")
        {
            if (box.SelectionStart != box.SelectionEnd) Remember();
            field.Model.Toggle(id, Math.Min(box.SelectionStart, box.SelectionEnd), Math.Max(box.SelectionStart, box.SelectionEnd));
            if (box.SelectionStart != box.SelectionEnd) Commit(field);
            else SelectionChanged?.Invoke();
            return;
        }
        if (field.Kind is "cell" or "callout" or "figure" || field.Block < 0 || field.Block > field.Start ||
            Markdown.AsSpan(field.Block, field.Start - field.Block).Contains('\n')) return;
        var prefix = id switch
        {
            "bulletList" => "- ", "numberedList" => "1. ", "quote" => "> ", "paragraph" => "",
            _ when id.StartsWith("heading") => new string('#', id[^1] - '0') + " ",
            _ => null
        };
        if (prefix == null) return;
        if (field.Kind == id) prefix = "";
        if (field.Tail) prefix = Separator(field.Start) + prefix;
        if (field.Model.Text.Length == 0) { EmptyField(field.Block, field.Start, prefix, ""); return; }
        Replace(field.Block, field.Start, prefix,
            _fields.IndexOf(field), box.CaretIndex);
    }

    private void ConvertToCode(Field field)
    {
        int first = _fields.IndexOf(field), last = first;
        if (_endSelection != null) (first, last) = (OrderedRange().First.Field, OrderedRange().Last.Field);
        else if (VisualMode) (first, last) = (Math.Min(first, _anchorField), Math.Max(first, _anchorField));
        var range = _fields.GetRange(first, last - first + 1);
        if (range.Any(f => f.Kind != "paragraph"))
        {
            int curS = field.Box?.SelectionStart ?? field.SelectionStart, curE = field.Box?.SelectionEnd ?? field.SelectionEnd;
            if (first == last && curS == curE) Insert("```\n\n```", false);
            return;
        }
        var a = range[0];
        var b = range[^1];
        int left = a.Box != null ? Math.Min(a.Box.SelectionStart, a.Box.SelectionEnd) : Math.Min(a.SelectionStart, a.SelectionEnd);
        int right = b.Box != null ? Math.Max(b.Box.SelectionStart, b.Box.SelectionEnd) : Math.Max(b.SelectionStart, b.SelectionEnd);
        // A noneditable block (for example a snippet) can sit between two fields.
        for (int i = 1; i < range.Count; i++)
            if (!Markdown.AsSpan(range[i - 1].End, range[i].Start - range[i - 1].End).Trim().IsEmpty) return;
        if (a.Model.SplitsToken(a.Model.Text[..left]) ||
            b.Model.SplitsToken(b.Model.Text[right..])) return;
        var before = a.Model.Serialize(0, left).ReplaceLineEndings(_nl);
        var after = b.Model.Serialize(right).ReplaceLineEndings(_nl);
        var body = string.Join(_nl, range.Select(f => SelectedTextOf(f).ReplaceLineEndings(_nl)));
        int longest = 2, run = 0;
        foreach (var ch in body)
        {
            run = ch == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        var fence = new string('`', longest + 1);
        var prefix = a.Tail ? Separator(a.Start) : before.Length == 0 ? "" : before + _nl + _nl;
        var suffix = after.Length == 0 ? "" : _nl + _nl + after;
        if (VisualMode) Mode("normal");
        Replace(a.Start, b.End, prefix + fence + _nl + body + _nl + fence + suffix,
            first + (before.Length > 0 ? 1 : 0), body.Length);
    }

    private bool SplitParagraph(Field field, int start, int end, bool focusBefore = false)
    {
        if (field.Kind != "paragraph" || field.Box == null) return false;
        bool topLevel = field.Box.Parent == _page;
        var nestedParent = field.Box.Parent as StackPanel;
        if (!topLevel && nestedParent == null) return false;
        int index = _fields.IndexOf(field);
        var model = field.Model;
        if (model.SplitsToken(model.Text[..start]) || model.SplitsToken(model.Text[end..])) return true;

        Remember();
        var right = model.Split(start, end);
        var prefix = field.Tail ? Separator(field.Start) : field.SeparatorPending ? field.InsertedSeparator : "";
        field.SeparatorPending = false;
        var leftText = model.Serialize().ReplaceLineEndings(_nl);
        var rightText = right.Serialize().ReplaceLineEndings(_nl);
        var separator = _nl + _nl;
        var replacement = prefix + leftText + separator + rightText;
        int delta = replacement.Length - (field.End - field.Start);
        Markdown = Markdown[..field.Start] + replacement + Markdown[field.End..];
        field.Start += prefix.Length;
        field.End = field.Start + leftText.Length;
        if (field.Tail)
        {
            field.Block = field.Start;
            field.Tail = false;
            field.Slot.IsTail = false;
            field.Slot.IsSimpleText = true;
        }
        ShiftFields(index + 1, field.Start, delta);

        int next = field.End + separator.Length;
        int slotIndex = _slots.IndexOf(field.Slot);
        if (topLevel)
        {
            var newSlot = new BlockSlot
            {
                IsSimpleText = true,
                FirstField = index + 1,
                FieldCount = 1,
                EstimatedHeight = SizeFor("paragraph") * 1.4,
                Height = SizeFor("paragraph") * 1.4
            };
            var added = new Field(right, next, next + rightText.Length, next, "paragraph", newSlot, _nextFieldId++);
            if (rightText.Length == 0 && leftText.Length > 0) added.InsertedSeparator = separator;
            _fields.Insert(index + 1, added);
            _slots.Insert(slotIndex + 1, newSlot);
            ShiftSlotFieldIndices(slotIndex + 2, 1);
            var input = AttachBox(added);
            newSlot.Control = input;
            int realizedInsert = _realized.IndexOf(field.Slot) + 1;
            if (realizedInsert <= 0 || realizedInsert > _realized.Count) realizedInsert = _realized.Count;
            _realized.Insert(realizedInsert, newSlot);
            field.Box.Text = model.Text;
            ClearFieldSelection(field);
            field.Box.Restyle();
            _page.Children.Insert(realizedInsert, input);
            _page.RecomputePositions();
            _page.InvalidateMeasure();
            Edit(focusBefore ? index : index + 1);
            Schedule();
            return true;
        }
        else
        {
            field.Slot.PinRealized = true;
            field.Slot.FieldCount++;
            var added = new Field(right, next, next + rightText.Length, next, "paragraph", field.Slot, _nextFieldId++);
            _fields.Insert(index + 1, added);
            ShiftSlotFieldIndices(slotIndex + 1, 1);
            var input = AttachBox(added);
            field.Box.Text = model.Text;
            ClearFieldSelection(field);
            field.Box.Restyle();
            nestedParent!.Children.Insert(nestedParent.Children.IndexOf(field.Box) + 1, input);
            Edit(focusBefore ? index : index + 1);
            Schedule();
            return true;
        }
    }

    private int HeadingAnchorEnd(Field field)
    {
        if (!field.Kind.StartsWith("heading", StringComparison.Ordinal)) return field.End;
        int lineEnd = LineEnd(Markdown, field.End);
        if (lineEnd > field.End && Markdown[lineEnd - 1] == '\r') lineEnd--;
        if (lineEnd > field.End && HeadingAnchorPattern().IsMatch(Markdown[field.End..lineEnd]))
            return lineEnd;
        return field.End;
    }

    private static bool IsSafeBoundaryGap(ReadOnlySpan<char> gap)
    {
        foreach (var line in gap.EnumerateLines())
        {
            foreach (var ch in line)
                if (ch is not (' ' or '\t' or '>' or '\r')) return false;
        }
        return true;
    }

    private static string QuoteContinuationPrefix(ReadOnlySpan<char> linePrefix)
    {
        int end = 0;
        for (int i = 0; i < linePrefix.Length; i++)
        {
            if (linePrefix[i] == '>')
            {
                end = i + 1;
                if (end < linePrefix.Length && linePrefix[end] == ' ') end++;
            }
            else if (linePrefix[i] is not (' ' or '\t')) break;
        }
        return end > 0 ? linePrefix[..end].ToString() : "";
    }

    private (string Quote, string Indent, string Marker) ParseLineContainer(Field field)
    {
        int lineStart = LineStart(Markdown, field.Start);
        var raw = Markdown[lineStart..field.Start];
        var m = ContainerPrefixPattern().Match(raw);
        if (!m.Success) return ("", "", "");
        return (m.Groups["quote"].Value, m.Groups["indent"].Value, m.Groups["marker"].Value);
    }

    private int ContainerDepth(Field field)
    {
        var (quote, indent, _) = ParseLineContainer(field);
        int depth = 0;
        foreach (var ch in indent) depth += ch == '\t' ? 4 : 1;
        return quote.Count('>') * 100 + depth;
    }

    private bool CanMergeFields(int first, int last)
    {
        if (first < 0 || last >= _fields.Count || first > last) return false;
        for (int i = first; i <= last; i++)
        {
            var f = _fields[i];
            if (f.Tail || f.IsHtmlInlineBlock || f.Kind is "cell" or "figure" or "codeBlock")
                return false;
            if (f.Kind == "callout")
            {
                bool sameCallout = first < last && _fields[first].Kind == "callout" && f.Slot == _fields[first].Slot &&
                    (i == first || f.IsCalloutContinuation);
                if (!sameCallout) return false;
            }
            if (i > first)
            {
                var prev = _fields[i - 1];
                int prevAnchorEnd = HeadingAnchorEnd(prev);
                if (i - 1 > first && prevAnchorEnd > prev.End) return false;
                int curLineStart = LineStart(Markdown, f.Start);
                if (prevAnchorEnd > curLineStart) return false;
                if (!IsSafeBoundaryGap(Markdown.AsSpan(prevAnchorEnd, curLineStart - prevAnchorEnd))) return false;
                var prefix = Markdown.AsSpan(curLineStart, f.Start - curLineStart);
                if (!SafeJoinPrefixPattern().IsMatch(prefix)) return false;
            }
        }
        // Protect a heading anchor on the last field if merging into a different heading that already has one,
        // or into a non-heading where a trailing {#id} would become literal text.
        var lastField = _fields[last];
        if (last > first && HeadingAnchorEnd(lastField) > lastField.End) return false;
        return true;
    }

    private void JoinBoundary(int index)
    {
        if (index < 0 || index + 1 >= _fields.Count) return;
        var left = _fields[index];
        var right = _fields[index + 1];
        if (right.Tail)
        {
            Edit(index, left.Model.Text.Length);
            return;
        }
        if (!CanMergeFields(index, index + 1)) return;
        if (left.Kind.StartsWith("heading", StringComparison.Ordinal) && right.Model.Text.Contains('\n')) return;
        int leftAnchorEnd = HeadingAnchorEnd(left);
        int leftLineStart = LineStart(Markdown, left.Start);
        var leftCont = QuoteContinuationPrefix(Markdown.AsSpan(leftLineStart, left.Start - leftLineStart));
        if (leftAnchorEnd == left.End && !right.Model.Text.Contains('\n'))
        {
            Replace(left.End, right.Start, "", index, left.Model.Text.Length);
            return;
        }
        var rightBody = right.Model.Text.Contains('\n')
            ? right.Model.Serialize().ReplaceLineEndings(_nl + leftCont)
            : Markdown[right.Start..right.End];
        var anchor = leftAnchorEnd > left.End ? Markdown[left.End..leftAnchorEnd] : "";
        Replace(left.End, right.End, rightBody + anchor, index, left.Model.Text.Length);
    }

    private bool UnwrapLinePrefix(Field field)
    {
        int lineStart = LineStart(Markdown, field.Start);
        if (lineStart > field.Start) return false;
        var prefix = Markdown[lineStart..field.Start];
        if (field.Kind == "quote")
        {
            int gt = prefix.LastIndexOf('>');
            if (gt < 0) return false;
            int removeStart = gt;
            int fieldIndex = _fields.IndexOf(field);
            bool insideList = fieldIndex > 0 && _fields[fieldIndex - 1].Slot == field.Slot &&
                _fields[fieldIndex - 1].Kind is "bulletList" or "numberedList";
            if (!insideList && prefix.IndexOf('>') == gt)
                while (removeStart > 0 && prefix[removeStart - 1] is ' ' or '\t') removeStart--;
            int removeEnd = gt + 1;
            if (removeEnd < prefix.Length && prefix[removeEnd] == ' ') removeEnd++;
            Replace(lineStart + removeStart, lineStart + removeEnd, "", fieldIndex, 0);
            return true;
        }
        if (field.Kind is "bulletList" or "numberedList")
        {
            var m = ContainerPrefixPattern().Match(prefix);
            if (!m.Success || !m.Groups["marker"].Success) return false;
            int markerStart = lineStart + m.Groups["marker"].Index;
            Replace(markerStart, field.Start, "", _fields.IndexOf(field), 0);
            return true;
        }
        if (field.Kind.StartsWith("heading", StringComparison.Ordinal) &&
            Regex.IsMatch(prefix, @"^#{1,6}[ \t]+$"))
        {
            Format("paragraph");
            return true;
        }
        return false;
    }

    private string ContinuationSeparator(Field field)
    {
        if (field.Kind == "callout")
        {
            int calloutLine = LineStart(Markdown, field.Start);
            var q = QuoteContinuationPrefix(Markdown.AsSpan(calloutLine, Math.Max(0, field.Start - calloutLine)));
            if (q.Length == 0) q = "> ";
            return _nl + q.TrimEnd(' ') + _nl + q;
        }
        var (quote, indent, marker) = ParseLineContainer(field);
        return field.Kind switch
        {
            "bulletList" => marker.Length > 0 ? _nl + quote + indent + marker + " " : _nl + _nl + quote + indent,
            "numberedList" => marker.Length > 0 ? _nl + quote + indent + "1. " : _nl + _nl + quote + indent,
            "quote" => _nl + (quote.Length > 0 ? quote : "> "),
            _ => _nl + _nl
        };
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.DeadCharProcessed or Key.ImeProcessed) return;
        if (e.Source is not VisualField { IsComposing: false } || _current is not { Box: { } box } field) return;
        var index = _fields.IndexOf(field);
        if (SelectionKey(field, e)) { e.Handled = true; return; }
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Alt) { ShowProblem(); e.Handled = true; return; }
        if (e.Key == Key.Escape && field.Kind == "figure" && VimMode == "")
        {
            if (field.CaptionOriginal is { } original && field.Model.Text != original)
            {
                ChangeText(field, 0, field.Model.Text.Length, original);
                field.CaptionOriginal = original;
            }
            ClearFieldSelection(field);
            if (index + 1 < _fields.Count) Edit(index + 1);
            else if (index > 0) Edit(index - 1, int.MaxValue);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && field.Kind == "figure")
        {
            if (VimMode == "normal") field.Zoom?.Invoke();
            else
            {
                field.CaptionOriginal = field.Model.Text;
                if (index + 1 < _fields.Count) Edit(index + 1);
            }
            e.Handled = true;
            return;
        }
        if (NativeMermaid.IsCompleting(box) && e.Key is Key.Tab or Key.Enter or Key.Escape or Key.Up or Key.Down) return;
        if (e.Key == Key.Tab) { Tab(field, e.KeyModifiers.HasFlag(KeyModifiers.Shift)); e.Handled = true; return; }
        if (e.Key == Key.V && e.KeyModifiers == Ui.Primary && VimMode is "" or "insert") { Paste(field); e.Handled = true; return; }
        if (VimKey(e)) { e.Handled = true; return; }
        if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.Up or Key.Down) field.Model.Pending = null;
        if (e.Key is not (Key.Up or Key.Down)) _tableGoalCol = null;
        int start = Math.Min(box.SelectionStart, box.SelectionEnd), end = Math.Max(box.SelectionStart, box.SelectionEnd);
        if (e.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift) && e.Key == Key.Z && OperatingSystem.IsMacOS())
            Format("redo");
        else if (e.KeyModifiers == Ui.Primary && e.Key is Key.B or Key.I or Key.Z or Key.Y)
            Format(e.Key switch { Key.B => "bold", Key.I => "italic", Key.Z => "undo", _ => "redo" });
        else if (e.Key == Key.Enter && field.Kind == "cell") Edit(index + 1);
        else if (e.KeyModifiers != KeyModifiers.None) return;
        else if (e.Key is Key.Up or Key.Down && start == end)
        {
            double? x = null;
            var next = Vertical(new(index, start), e.Key == Key.Up ? -1 : 1, ref x, false);
            if (next.Field == index) return;
            Edit(next.Field, next.Offset);
        }
        else if (e.Key == Key.Left && start == end && start == 0 && index > 0) Edit(index - 1, int.MaxValue);
        else if (e.Key == Key.Right && start == end && start == field.Model.Text.Length && index + 1 < _fields.Count) Edit(index + 1);
        else if (start == end && (e.Key == Key.Back && start == 0 ||
            e.Key == Key.Delete && end == field.Model.Text.Length))
        {
            if (e.Key == Key.Back)
            {
                bool firstInSlot = index == 0 || _fields[index - 1].Slot != field.Slot;
                if (field.Kind == "quote" && (firstInSlot || ContainerDepth(field) > ContainerDepth(_fields[index - 1])))
                {
                    if (!UnwrapLinePrefix(field)) JoinBoundary(index - 1);
                }
                else if (field.Kind is "bulletList" or "numberedList")
                {
                    var (_, indent, marker) = ParseLineContainer(field);
                    if (firstInSlot)
                    {
                        if (indent.Length > 0) Indent(field, true);
                        else UnwrapLinePrefix(field);
                    }
                    else if (marker.Length > 0 && indent.Length > 0 && ContainerDepth(field) > ContainerDepth(_fields[index - 1]))
                        Indent(field, true);
                    else
                        JoinBoundary(index - 1);
                }
                else if (index == 0 && field.Kind.StartsWith("heading", StringComparison.Ordinal))
                    UnwrapLinePrefix(field);
                else
                    JoinBoundary(index - 1);
            }
            else JoinBoundary(index);
        }
        else if (e.Key == Key.Enter && field.Kind != "codeBlock")
        {
            if (SplitParagraph(field, start, end)) { e.Handled = true; return; }
            if (field.Kind is "bulletList" or "numberedList" && box.Model.Text.Length == 0)
            {
                Indent(field, true);
                e.Handled = true;
                return;
            }
            if (field.Kind == "quote" && box.Model.Text.Length == 0 && UnwrapLinePrefix(field))
            {
                e.Handled = true;
                return;
            }
            if (box.Model.SplitsToken(box.Model.Text[..start]) || box.Model.SplitsToken(box.Model.Text[end..]))
            {
                e.Handled = true;
                return;
            }
            int anchorEnd = HeadingAnchorEnd(field);
            var anchor = anchorEnd > field.End ? Markdown[field.End..anchorEnd] : "";
            var separator = ContinuationSeparator(field);
            var before = box.Model.Serialize(0, start);
            var after = box.Model.Serialize(end);
            if (field.Tail) before = Separator(field.Start) + before;
            if (before.Length == 0 && after.Length > 0 && field.Kind == "paragraph")
                Replace(field.Start, anchorEnd, separator + after + anchor, index);
            else if (after.Length == 0) EmptyField(field.Start, anchorEnd, before + anchor + separator, "");
            else Replace(field.Start, anchorEnd, before + anchor + separator + after, index + 1);
        }
        else return;
        e.Handled = true;
    }
}
