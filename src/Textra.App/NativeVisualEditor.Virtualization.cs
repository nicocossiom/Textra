using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Textra.Engine;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    private const double OverscanPixels = 320;
    private const double RecycleMarginPixels = 960;

    private sealed class BlockSlot
    {
        internal Block[] Blocks = [];
        internal bool IsTail;
        internal bool IsSimpleText;
        internal bool PinRealized;
        internal int FirstField;
        internal int FieldCount;
        internal double EstimatedHeight = 32;
        internal double Height = 32;
        internal double Top;
        internal bool HasMeasuredHeight;
        internal Control? Control;
        internal List<(Control Target, string Key, bool IsBackground)>? Themed;
        internal List<Button>? ConditionLabels;
        internal List<Action>? Snippets;
        internal VirtualTableState? TableState;
    }

    private sealed class VirtualDocumentPanel(NativeVisualEditor owner) : Panel
    {
        internal const double Spacing = 12;
        internal double LastAvailableWidth { get; private set; } = 760;
        internal Control? Footer { get; set; }

        internal void RecomputePositions()
        {
            double y = 0;
            var slots = owner._slots;
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                slot.Top = y;
                y += slot.Height;
                if (i + 1 < slots.Count) y += Spacing;
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width : MaxWidth;
            if (!double.IsFinite(width) || width <= 0) width = 760;
            if (Math.Abs(width - LastAvailableWidth) > 2)
            {
                LastAvailableWidth = width;
                owner.OnContentWidthChanged(width);
            }
            var constraint = new Size(width, double.PositiveInfinity);
            double y = 0;
            double aboveDelta = 0;
            double viewTop = owner.Offset.Y - Margin.Top;
            var slots = owner._slots;
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                slot.Top = y;
                if (slot.Control is { } control)
                {
                    double oldHeight = slot.Height;
                    bool wasAbove = slot.HasMeasuredHeight && y + oldHeight <= viewTop;
                    control.Measure(constraint);
                    double measured = control.DesiredSize.Height;
                    if (measured > 0 || !slot.HasMeasuredHeight)
                    {
                        slot.Height = measured;
                        slot.HasMeasuredHeight = true;
                        if (wasAbove && Math.Abs(measured - oldHeight) > 0.5)
                            aboveDelta += measured - oldHeight;
                    }
                }
                y += slot.Height;
                if (i + 1 < slots.Count) y += Spacing;
            }
            if (Footer is { IsVisible: true } footer)
            {
                footer.Measure(constraint);
                y += Spacing + footer.DesiredSize.Height;
            }
            if (Math.Abs(aboveDelta) > 0.5 && !owner._adjustingScroll && owner.Offset.Y > 0)
                owner.QueueScrollAnchorAdjustment(aboveDelta);
            return new Size(width, y);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double width = finalSize.Width;
            double y = 0;
            var slots = owner._slots;
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                slot.Top = y;
                if (slot.Control is { } control)
                {
                    double h = slot.HasMeasuredHeight ? slot.Height : control.DesiredSize.Height;
                    slot.Height = h;
                    control.Arrange(new Rect(0, y, width, h));
                }
                y += slot.Height;
                if (i + 1 < slots.Count) y += Spacing;
            }
            if (Footer is { IsVisible: true } footer)
            {
                footer.Arrange(new Rect(0, y + Spacing, width, footer.DesiredSize.Height));
                y += Spacing + footer.DesiredSize.Height;
            }
            return new Size(width, Math.Max(finalSize.Height, y));
        }
    }

    private readonly List<BlockSlot> _slots = [];
    private readonly List<BlockSlot> _realized = [];
    private Func<string, string?>? _varFn;
    private Func<string, int?>? _refFn;
    private Func<int, int>? _markerFn;
    private Func<SourceSpan, string>? _origFn;
    private BlockSlot? _indexingSlot;
    private BlockSlot? _realizingSlot;
    private TableBand? _realizingBand;
    private int _realizeCursor;
    private bool _adjustingScroll;
    private bool _syncScheduled;
    private double _pendingAnchorDelta;

    private void EnsureIndexDelegates()
    {
        _varFn ??= Variable;
        _refFn ??= Reference;
        _markerFn ??= at => _markerOffsets.GetValueOrDefault(at, -1);
        _origFn ??= span => Markdown[span.Start..(span.End + 1)];
    }

    internal int SlotCount => _slots.Count;
    internal int RealizedSlotCount => _realized.Count;
    internal int FieldCount => _fields.Count;
    internal int RealizedFieldCount
    {
        get
        {
            int count = 0;
            foreach (var slot in _realized)
            {
                if (slot.TableState is { } vt)
                {
                    foreach (var band in vt.RealizedBands) count += band.FieldCount;
                }
                else count += slot.FieldCount;
            }
            return count;
        }
    }
    internal int TableRowCount
    {
        get
        {
            int count = 0;
            foreach (var slot in _slots)
                if (slot.TableState is { } vt) count += vt.RowCount;
            return count;
        }
    }
    internal int RealizedTableRowCount
    {
        get
        {
            int count = 0;
            foreach (var slot in _realized)
                if (slot.TableState is { } vt)
                    foreach (var band in vt.RealizedBands) count += band.RowCount;
            return count;
        }
    }

    private void QueueScrollAnchorAdjustment(double delta)
    {
        _pendingAnchorDelta += delta;
        if (_syncScheduled) return;
        _syncScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _syncScheduled = false;
            var d = _pendingAnchorDelta;
            _pendingAnchorDelta = 0;
            if (Math.Abs(d) < 0.5 || _slots.Count == 0) return;
            _adjustingScroll = true;
            try { Offset = new Vector(Offset.X, Math.Max(0, Offset.Y + d)); }
            finally { _adjustingScroll = false; }
        }, DispatcherPriority.Render);
    }

    private void OnContentWidthChanged(double width)
    {
        for (int i = 0; i < _slots.Count; i++)
        {
            var slot = _slots[i];
            if (slot.TableState is { } vt)
            {
                EstimateAllTableBands(vt, width);
                if (slot.Control == null)
                {
                    slot.HasMeasuredHeight = false;
                    slot.Height = slot.EstimatedHeight = 36 + vt.TotalHeight;
                }
                continue;
            }
            if (slot.Control != null) continue;
            slot.HasMeasuredHeight = false;
            slot.Height = slot.EstimatedHeight = EstimateSlotHeight(slot, width);
        }
    }

    private double EstimateSlotHeight(BlockSlot slot, double width)
    {
        if (slot.TableState is { } vt) return 36 + vt.TotalHeight;
        if (slot.IsTail) return SizeFor("paragraph") * 1.4;
        if (slot.IsSimpleText && slot.FieldCount == 1 && slot.FirstField < _fields.Count)
            return EstimateTextHeight(_fields[slot.FirstField], width);
        double total = 0;
        for (int i = 0; i < slot.Blocks.Length; i++)
        {
            if (i > 0) total += 10;
            total += EstimateBlockHeight(slot.Blocks[i], width);
        }
        return Math.Max(SizeFor("paragraph") * 1.4, total);
    }

    private double EstimateTextHeight(Field field, double width)
    {
        double fontSize = SizeFor(field.Kind);
        double lineHeight = fontSize * 1.5;
        var text = field.Model.Text;
        if (text.Length == 0) return fontSize * 1.4;
        double charsPerLine = Math.Max(12, width / (fontSize * 0.54));
        int lines = 0;
        int start = 0;
        while (start <= text.Length)
        {
            int nl = text.IndexOf('\n', start);
            int len = (nl < 0 ? text.Length : nl) - start;
            lines += Math.Max(1, (int)Math.Ceiling(len / charsPerLine));
            if (nl < 0) break;
            start = nl + 1;
        }
        return Math.Max(fontSize * 1.4, lines * lineHeight);
    }

    private double EstimateBlockHeight(Block block, double width)
    {
        switch (block)
        {
            case ThematicBreakBlock: return 14;
            case HtmlBlock: return 34;
            case FencedCodeBlock code:
                if (Diagrams.IsDiagram(code)) return 260;
                int codeLines = Math.Max(1, code.Lines.Count);
                return 38 + 28 + codeLines * SizeFor("codeBlock") * 1.5;
            case CodeBlock code:
                return 14 + Math.Max(1, code.Lines.Count) * SizeFor("codeBlock") * 1.5;
            case Table table:
                int rows = 0;
                foreach (var child in table)
                    if (child is TableRow) rows++;
                return 36 + Math.Max(1, rows) * (SizeFor("cell") * 1.5 + 14);
            case ListBlock list:
                double listH = 0;
                int itemCount = 0;
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    if (itemCount++ > 0) listH += 4;
                    if (item.Count == 0) listH += SizeFor("paragraph") * 1.5;
                    foreach (var child in item) listH += EstimateBlockHeight(child, Math.Max(120, width - 42));
                }
                return Math.Max(28, listH);
            case ContainerBlock container:
                double containerH = 0;
                for (int i = 0; i < container.Count; i++)
                {
                    if (i > 0) containerH += 6;
                    containerH += EstimateBlockHeight(container[i], Math.Max(120, width - 20));
                }
                return Math.Max(28, containerH + (block is QuoteBlock ? 12 : 0));
            case LeafBlock { Inline: { FirstChild: { } a, LastChild: { } b } } leaf:
                if (a == b && a is LinkInline { IsImage: true } image)
                    return EstimateFigureHeight(image, width);
                string kind = leaf is HeadingBlock h ? "heading" + h.Level : "paragraph";
                double fontSize = SizeFor(kind);
                double charsPerLine = Math.Max(12, width / (fontSize * 0.54));
                int len = Math.Max(1, leaf.Span.Length);
                int lines = Math.Max(1, (int)Math.Ceiling(len / charsPerLine));
                return Math.Max(fontSize * 1.4, lines * fontSize * 1.5);
            default:
                return 32;
        }
    }

    private double EstimateFigureHeight(LinkInline image, double width)
    {
        var url = image.Url ?? "";
        if (_folder != null && Uri.TryCreate(_folder, url, out var uri) && uri.IsFile &&
            !uri.IsUnc && string.IsNullOrEmpty(uri.Host) && _root?.IsBaseOf(uri) == true &&
            !uri.LocalPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) &&
            ThumbnailCache.TryGetCachedSize(uri.LocalPath, out var nat) && nat.Width > 0 && nat.Height > 0)
        {
            var requestedWidth = Textra.Engine.Manual.RequestedWidth(image);
            bool explicitWidth = requestedWidth.HasValue;
            int percent = requestedWidth ?? 100;
            double availW = Math.Max(100, width);
            double pixels = explicitWidth
                ? Math.Max(1, availW * percent / 100.0 - 2)
                : Math.Min(Math.Min(availW, 560) - 2, Math.Min(nat.Width, 318 * nat.Width / nat.Height));
            return pixels * nat.Height / nat.Width + 34;
        }
        return 260;
    }

    private void PartitionDocument(MarkdownDocument document)
    {
        EnsureIndexDelegates();
        var width = _page.LastAvailableWidth > 0 ? _page.LastAvailableWidth : 760;
        int count = document.Count;
        int i = 0;
        while (i < count)
        {
            var block = document[i];
            if (block is HtmlBlock && _markerOffsets.TryGetValue(block.Span.Start, out int markerIndex) &&
                !_markers[markerIndex].Inline &&
                _markers[markerIndex].Data.Kind is ConditionMarkerKind.If or ConditionMarkerKind.IfNot &&
                _markers.Any(m => m.Owner == markerIndex && !m.Inline && m.Data.Kind == ConditionMarkerKind.End))
            {
                int depth = 0;
                int start = i;
                while (i < count)
                {
                    var cur = document[i++];
                    if (cur is HtmlBlock && _markerOffsets.TryGetValue(cur.Span.Start, out int idx) && !_markers[idx].Inline)
                    {
                        var kind = _markers[idx].Data.Kind;
                        if (kind is ConditionMarkerKind.If or ConditionMarkerKind.IfNot &&
                            _markers.Any(m => m.Owner == idx && !m.Inline && m.Data.Kind == ConditionMarkerKind.End))
                            depth++;
                        else if (kind == ConditionMarkerKind.End)
                        {
                            depth--;
                            if (depth <= 0) break;
                        }
                    }
                }
                var group = new Block[i - start];
                for (int k = 0; k < group.Length; k++) group[k] = document[start + k];
                AddIndexedSlot(group, width);
                continue;
            }
            AddIndexedSlot([block], width);
            i++;
        }

        // Trailing empty paragraph slot so the user can always click/type at the end.
        var tailSlot = new BlockSlot { IsTail = true, IsSimpleText = true, FirstField = _fields.Count };
        _indexingSlot = tailSlot;
        AddField(new(), Markdown.Length, Markdown.Length, Markdown.Length, "paragraph");
        _indexingSlot = null;
        tailSlot.FieldCount = 1;
        _fields[^1].Tail = true;
        tailSlot.EstimatedHeight = tailSlot.Height = SizeFor("paragraph") * 1.4;
        _slots.Add(tailSlot);
        // Detach top-level blocks from MarkdownDocument so GC can reclaim simple-text AST nodes.
        document.Clear();
    }

    private void AddIndexedSlot(Block[] blocks, double width)
    {
        var slot = new BlockSlot { Blocks = blocks, FirstField = _fields.Count };
        _indexingSlot = slot;
        try
        {
            for (int i = 0; i < blocks.Length; i++)
                IndexBlock(blocks[i], "paragraph", blocks[i].Span.Start);
        }
        finally { _indexingSlot = null; }
        slot.FieldCount = _fields.Count - slot.FirstField;
        if (blocks.Length == 1 && slot.FieldCount == 1 && blocks[0] is LeafBlock &&
            _fields[slot.FirstField].Kind is "paragraph" or "heading1" or "heading2" or "heading3" or "heading4" or "heading5" or "heading6")
        {
            slot.IsSimpleText = true;
            slot.Blocks = [];
        }
        slot.EstimatedHeight = slot.Height = EstimateSlotHeight(slot, width);
        _slots.Add(slot);
    }

    private void IndexBlock(Block block, string kind, int start)
    {
        switch (block)
        {
            case ListBlock list:
                foreach (var item in list.OfType<ListItemBlock>())
                    IndexBlock(item, list.IsOrdered ? "numberedList" : "bulletList", item.Span.Start);
                return;
            case Table table:
                IndexTable(table);
                return;
            case QuoteBlock quote:
                IndexQuote(quote, start);
                return;
            case ListItemBlock { Count: 0 }:
                int end = Markdown.IndexOf('\n', start);
                if (end < 0) end = Markdown.Length;
                if (end > start && Markdown[end - 1] == '\r') end--;
                var empty = AddField(new(), end, end, start, kind);
                if (end > start && !char.IsWhiteSpace(Markdown[end - 1]))
                {
                    empty.InsertedSeparator = " ";
                    empty.SeparatorPending = true;
                }
                return;
            case ContainerBlock container:
                if (container.Count == 1)
                {
                    IndexBlock(container[0], kind, start);
                    return;
                }
                foreach (var child in container)
                    IndexBlock(child, kind, start);
                return;
            case HtmlBlock html:
                IndexHtml(html, kind, start);
                return;
            case ThematicBreakBlock:
                return;
            case FencedCodeBlock code:
                IndexFencedCode(code);
                return;
            case CodeBlock code:
                IndexIndentedCode(code);
                return;
            case LeafBlock { Inline: { FirstChild: { } a, LastChild: { } b } inline }:
                if (a == b && a is LinkInline { IsImage: true } image)
                {
                    IndexFigure(image);
                    return;
                }
                int left = a.Span.Start, right = b.Span.End + 1;
                if (left < 0 || right <= left || right > Markdown.Length) return;
                VisualText model;
                if (a == b && a is LiteralInline singleLiteral && !singleLiteral.Content.AsSpan().Contains("{{", StringComparison.Ordinal))
                {
                    model = new VisualText();
                    model.Append(singleLiteral.Content.ToString());
                }
                else
                {
                    model = new VisualText
                    {
                        Variable = _varFn, Reference = _refFn,
                        MarkerAt = _markerFn, Original = _origFn
                    };
                    if (!model.Read(inline)) return;
                }
                if (kind == "cell")
                {
                    while (left < right && char.IsWhiteSpace(Markdown[left])) left++;
                    while (right > left && char.IsWhiteSpace(Markdown[right - 1])) right--;
                }
                if (block is ParagraphBlock && model.Text.StartsWith("--8<-- ") && !model.Text.Contains('\n'))
                    return;
                if (kind == "callout")
                {
                    var cf = AddField(model, left, right, start, "callout");
                    cf.IsCalloutContinuation = true;
                    return;
                }
                if (block is HeadingBlock h)
                {
                    kind = "heading" + h.Level;
                    if (model.Text.Contains("{#", StringComparison.Ordinal))
                    {
                        var anchor = HeadingAnchorPattern().Match(model.Text);
                        if (anchor.Success && Markdown[left..right].EndsWith(anchor.Value, StringComparison.Ordinal))
                        {
                            model.Change(model.Text[..anchor.Index], anchor.Index);
                            right -= anchor.Length;
                        }
                    }
                }
                AddField(model, left, right, start, kind);
                return;
        }
    }

    private static string BlankListMarker(string rawPrefix)
    {
        // Replace any list marker (-, +, *, 1.) in a first-line container prefix with spaces of matching width.
        var m = ContainerPrefixPattern().Match(rawPrefix);
        if (!m.Success || !m.Groups["marker"].Success) return rawPrefix;
        var g = m.Groups["marker"];
        return rawPrefix[..g.Index] + new string(' ', g.Length) + rawPrefix[(g.Index + g.Length)..];
    }

    private static string StripContainerLinePrefix(string blockText, string containerPrefix)
    {
        if (containerPrefix.Length == 0 || blockText.Length == 0) return blockText;
        int quotesNeeded = containerPrefix.Count('>');
        int trailingSpaces = 0;
        for (int i = containerPrefix.Length - 1; i >= 0 && containerPrefix[i] is ' ' or '\t'; i--)
            trailingSpaces += containerPrefix[i] == '\t' ? 4 : 1;
        var sb = new System.Text.StringBuilder(blockText.Length);
        int pos = 0;
        while (pos <= blockText.Length)
        {
            int nl = blockText.IndexOf('\n', pos);
            int lineEnd = nl < 0 ? blockText.Length : nl;
            bool hasCr = lineEnd > pos && blockText[lineEnd - 1] == '\r';
            int contentEnd = hasCr ? lineEnd - 1 : lineEnd;
            int idx = pos;
            int quotesSeen = 0;
            while (quotesSeen < quotesNeeded && idx < contentEnd)
            {
                while (idx < contentEnd && blockText[idx] is ' ' or '\t') idx++;
                if (idx < contentEnd && blockText[idx] == '>')
                {
                    quotesSeen++;
                    idx++;
                    if (idx < contentEnd && blockText[idx] == ' ' && quotesSeen < quotesNeeded) idx++;
                }
                else break;
            }
            int spacesRemoved = 0;
            while (spacesRemoved < trailingSpaces && idx < contentEnd && blockText[idx] is ' ' or '\t')
            {
                spacesRemoved += blockText[idx] == '\t' ? 4 : 1;
                idx++;
            }
            sb.Append(blockText, idx, contentEnd - idx);
            if (nl < 0) break;
            sb.Append(hasCr ? "\r\n" : "\n");
            pos = nl + 1;
        }
        return sb.ToString();
    }

    private void IndexQuote(QuoteBlock quote, int start)
    {
        if (quote.Count > 0 && quote[0] is ParagraphBlock { Inline: { FirstChild: { } a, LastChild: { } b } inline })
        {
            int left = a.Span.Start, right = b.Span.End + 1;
            if (left >= 0 && right > left && right <= Markdown.Length)
            {
                var model = new VisualText
                {
                    Variable = _varFn, Reference = _refFn,
                    MarkerAt = _markerFn, Original = _origFn
                };
                if (model.Read(inline) && model.Text.StartsWith("[!") && model.Text.IndexOf(']') is > 2 and var close)
                {
                    var title = model.Text[2..close];
                    var skip = close + 1;
                    var fold = skip < model.Text.Length && model.Text[skip] is '+' or '-' ? model.Text[skip++] : ' ';
                    while (skip < model.Text.Length && char.IsWhiteSpace(model.Text[skip])) skip++;
                    model.RemovePrefix(skip);
                    var content = Markdown.IndexOf(']', left, right - left) + 1;
                    var markerEnd = content;
                    if (fold != ' ') content++;
                    while (content < right && Markdown[content] is ' ' or '\r' or '\n' or '>') content++;
                    bool markerOnly = model.Text.Length == 0 && content >= right && quote.Count > 1;
                    int firstFieldIdx = _fields.Count;
                    if (!markerOnly)
                    {
                        var cf = AddField(model, content, right, start, "callout");
                        cf.CalloutTitle = title;
                        cf.CalloutFold = fold;
                        cf.CalloutMarkerDelta = markerEnd - start;
                    }
                    for (int i = 1; i < quote.Count; i++)
                        IndexBlock(quote[i], "callout", start);
                    for (int i = firstFieldIdx; i < _fields.Count; i++)
                    {
                        if (_fields[i].Kind == "callout" && _fields[i].CalloutTitle == null)
                            _fields[i].CalloutTitle = title;
                    }
                    if (markerOnly && firstFieldIdx < _fields.Count)
                    {
                        var host = _fields[firstFieldIdx];
                        host.CalloutTitle = title;
                        host.CalloutFold = fold;
                        host.CalloutMarkerDelta = markerEnd - start;
                        host.IsCalloutContinuation = false;
                        host.CalloutMarkerOnly = true;
                        host.Block = start;
                    }
                    return;
                }
            }
        }
        foreach (var child in quote)
            IndexBlock(child, "quote", start);
    }

    private void IndexFencedCode(FencedCodeBlock code)
    {
        int from = Markdown.IndexOf('\n', code.Span.Start) + 1;
        int to = Markdown.LastIndexOf('\n', Math.Min(code.Span.End, Markdown.Length - 1));
        if (from <= 0 || code.ClosingFencedCharCount == 0) return;
        bool empty = to < from;
        if (empty) to = from;
        else if (Markdown[to - 1] == '\r') to--;
        int openLineStart = LineStart(Markdown, code.Span.Start);
        var rawPrefix = Markdown[openLineStart..code.Span.Start];
        var contPrefix = rawPrefix.Length == 0 ? "" : BlankListMarker(rawPrefix);
        var literal = new VisualText();
        var body = empty ? "" : contPrefix.Length == 0
            ? Markdown[from..to]
            : StripContainerLinePrefix(Markdown[from..to], contPrefix);
        literal.Append(body);
        var f = AddField(literal, from, to, code.Span.Start, "codeBlock");
        f.NeedsClosingLine = empty;
        f.FenceLength = code.OpeningFencedCharCount;
        if (contPrefix.Length > 0) f.CodeLinePrefix = contPrefix;
        f.IsDiagram = Diagrams.IsDiagram(code);
        if (f.IsDiagram)
        {
            f.DiagramCaption = Diagrams.Caption(code);
            f.IsFigureCaption = true;
            f.CaptionEmpty = "";
        }
    }

    private void IndexIndentedCode(CodeBlock code)
    {
        if (code.Lines.Count == 0) return;
        int startOfLine = LineStart(Markdown, code.Span.Start);
        int endOfLine = LineEnd(Markdown, Math.Min(code.Span.End, Markdown.Length));
        if (endOfLine > startOfLine && Markdown[endOfLine - 1] == '\r') endOfLine--;
        int contentPos = code.Lines.Lines[0].Slice.Start;
        if (contentPos <= startOfLine || contentPos > endOfLine)
            contentPos = Math.Clamp(code.Span.Start, startOfLine, endOfLine);
        var rawPrefix = Markdown[startOfLine..contentPos];
        var contPrefix = BlankListMarker(rawPrefix);
        if (contPrefix.Length == 0) contPrefix = "    ";
        var indented = new VisualText();
        indented.Append(code.Lines.ToString().ReplaceLineEndings(_nl));
        var f = AddField(indented, contentPos, endOfLine, startOfLine, "codeBlock");
        f.CodeLinePrefix = contPrefix;
    }

    private void IndexHtml(HtmlBlock html, string kind, int start)
    {
        int left = html.Span.Start, right = Math.Min(Markdown.Length, html.Span.End + 1);
        while (right > left && Markdown[right - 1] is '\r' or '\n') right--;
        var content = Markdown[left..right];
        if (_markerOffsets.TryGetValue(left, out var index) && !_markers[index].Inline) return;
        if (content.StartsWith("<!--") && content.IndexOf("-->", StringComparison.Ordinal) is >= 0 and var close && close + 3 != content.Length)
        {
            var fragment = Markdig.Markdown.Parse("x" + content, Pipeline);
            if (fragment is [ParagraphBlock { Inline: { } inline }])
            {
                var model = new VisualText
                {
                    Variable = Variable, Reference = Reference,
                    MarkerAt = at => _markerOffsets.GetValueOrDefault(left + at - 1, -1),
                    Original = span => content[Math.Clamp(span.Start - 1, 0, content.Length)..Math.Clamp(span.End, 0, content.Length)]
                };
                if (model.Read(inline))
                {
                    model.RemovePrefix(1);
                    AddField(model, left, right, start, kind).IsHtmlInlineBlock = true;
                }
            }
        }
    }

    private void IndexFigure(LinkInline image)
    {
        var start = image.Span.Start;
        var end = image.Span.End + 1;
        if (start < 0 || end > Markdown.Length || end <= start + 2) return;
        var close = Markdown.IndexOf("](", start, end - start, StringComparison.Ordinal);
        if (close < 0) return;
        var caption = new VisualText();
        if (!caption.Read(image)) caption = new VisualText();
        var f = AddField(caption, start + 2, close, start, "figure");
        f.IsFigureCaption = true;
        f.CaptionEmpty = L.Native("figure.noCaption");
        f.FigureUrl = image.Url ?? "";
        f.FigureTitle = image.Title;
        f.FigureEndDelta = end - close;
    }

    private void IndexTable(Table table)
    {
        var rows = Tables.Layout(table);
        int columns = 0;
        foreach (var child in table)
            if (child is TableRow row && row.Count > columns) columns = row.Count;
        if (columns == 0) return;
        var start = table.Span.Start;
        var lines = TableLines(start, rows.Count + 1);
        if (lines.Count < rows.Count + 1) return;
        var alignRanges = CellRanges(lines[1].Text);
        var alignments = new string[alignRanges.Count];
        for (int i = 0; i < alignRanges.Count; i++)
            alignments[i] = lines[1].Text[alignRanges[i].Start..alignRanges[i].End].Trim();
        var rowFieldStart = new int[rows.Count];
        var rowFieldEnd = new int[rows.Count];
        var columnWeights = new int[columns];
        for (int r = 0; r < rows.Count; r++)
        {
            rowFieldStart[r] = _fields.Count;
            var line = lines[r == 0 ? 0 : r + 1];
            var ranges = CellRanges(line.Text);
            foreach (var span in rows[r])
            {
                var c = span.Column;
                var before = _fields.Count;
                if (span.Cell != null) IndexBlock(span.Cell, "cell", start);
                if (_fields.Count == before && c < ranges.Count && string.IsNullOrWhiteSpace(line.Text[ranges[c].Start..ranges[c].End]))
                {
                    var offset = line.At + ranges[c].Start + (ranges[c].End - ranges[c].Start) / 2;
                    AddField(new(), offset, offset, start, "cell");
                }
                if (_fields.Count > before)
                {
                    var f = _fields[before];
                    f.Cell = new(r, c, rows.Count, columns, _indexingSlot!, span.Rows, span.Columns);
                    f.IsHeaderCell = r == 0;
                    if (c < alignments.Length && alignments[c].EndsWith(':'))
                        f.CellAlignment = alignments[c].StartsWith(':') ? TextAlignment.Center : TextAlignment.Right;
                    columnWeights[c] = Math.Max(columnWeights[c], Math.Clamp(f.Model.Text.Length, 8, 52));
                }
                else if (span.Cell != null)
                {
                    columnWeights[c] = Math.Max(columnWeights[c], Math.Clamp(Manual.PlainText(span.Cell).Length, 8, 52));
                }
            }
            rowFieldEnd[r] = _fields.Count;
        }
        if (!_preview && rows.Count >= TableVirtualizationThreshold && _indexingSlot != null && _indexingSlot.Blocks.Length == 1)
        {
            double width = _page.LastAvailableWidth > 0 ? _page.LastAvailableWidth : 760;
            _indexingSlot.TableState = BuildVirtualTableState(table, rows, columns, columnWeights, start, rowFieldStart, rowFieldEnd, width);
        }
    }

    private Field AddField(VisualText model, int start, int end, int block, string kind)
    {
        var field = new Field(model, start, end, block, kind, _indexingSlot!, _nextFieldId++);
        _fields.Add(field);
        return field;
    }

    private VisualField BindNextField()
    {
        var field = _fields[_realizeCursor++];
        return AttachBox(field);
    }

    private string AccessibleFieldName(Field field)
    {
        if (field.Cell is { } cell)
        {
            var baseName = cell.Row == 0
                ? Label($"Header, Row {cell.Row + 1}, column {cell.Column + 1}", $"Encabezado, Fila {cell.Row + 1}, columna {cell.Column + 1}")
                : Label($"Row {cell.Row + 1}, column {cell.Column + 1}", $"Fila {cell.Row + 1}, columna {cell.Column + 1}");
            if (cell.Row > 0 && FindTableField(cell.TableSlot, row: 0, column: cell.Column) is { } header &&
                !string.IsNullOrWhiteSpace(header.Model.Text))
                baseName += $" ({header.Model.Text.Trim()})";
            if (cell.RowSpan > 1 || cell.ColumnSpan > 1)
            {
                var spans = new List<string>(2);
                if (cell.RowSpan > 1) spans.Add(Label($"{cell.RowSpan} rows", $"{cell.RowSpan} filas"));
                if (cell.ColumnSpan > 1) spans.Add(Label($"{cell.ColumnSpan} columns", $"{cell.ColumnSpan} columnas"));
                baseName += Label($", spans {string.Join(" by ", spans)}", $", abarca {string.Join(" por ", spans)}");
            }
            return baseName;
        }
        if (field.Kind == "figure")
        {
            var title = L.Native("figure.captionTitle");
            return field.FigureNumber > 0 ? $"{FormatFigureLabel(field)} {title}" : title;
        }
        if (field.Kind == "callout")
            return string.IsNullOrWhiteSpace(field.CalloutTitle)
                ? Label("Callout", "Aviso")
                : $"{Label("Callout", "Aviso")}: {field.CalloutTitle}";
        if (field.Kind == "codeBlock" && field.IsDiagram)
            return Label("Mermaid diagram code", "Código del diagrama Mermaid");
        return L.Native($"slash.{field.Kind}.label");
    }

    private void UpdateFieldHelpText(Field field)
    {
        if (field.Box == null) return;
        var messages = new List<string>();
        if (_problems.ValueKind == System.Text.Json.JsonValueKind.Array && field.Problems.Count > 0)
        {
            int count = _problems.GetArrayLength();
            foreach (var p in field.Problems)
            {
                if (p.Index < 0 || p.Index >= count) continue;
                var msg = ProblemMessage(_problems[p.Index]);
                if (!string.IsNullOrEmpty(msg) && !messages.Contains(msg))
                    messages.Add(msg);
            }
        }
        if (messages.Count == 0 && field.Misspellings.Length > 0)
        {
            var (start, length) = field.Misspellings[0];
            if (start >= 0 && start + length <= field.Model.Text.Length)
            {
                var word = field.Model.Text.Substring(start, length);
                messages.Add(Label($"\"{word}\" is not in the dictionary", $"«{word}» no está en el diccionario"));
            }
        }
        Avalonia.Automation.AutomationProperties.SetHelpText(field.Box, string.Join(" · ", messages));
    }

    private VisualField AttachBox(Field field)
    {
        if (field.Box != null) return field.Box;
        double fontSize = SizeFor(field.Kind);
        var box = new VisualField(field.Model)
        {
            Name = _preview ? null : "VisualField" + field.Id,
            IsReadOnly = _preview || VimMode is "normal" or "visual" or "visual line",
            FontSize = fontSize,
            MinHeight = fontSize * 1.4,
            FontWeight = field.IsHeaderCell || field.Kind.StartsWith("heading", StringComparison.Ordinal) ? FontWeight.Bold : FontWeight.Normal,
            TextAlignment = field.CellAlignment
        };
        if (field.Kind == "codeBlock") box.FontFamily = MonoFont;
        if (field.Kind == "figure") box.MinWidth = 32;
        if (field.Kind == "paragraph") box.EmptyHint = Label("Type / to insert", "Escribir / para insertar");
        if (field.SelectionStart != 0 || field.SelectionEnd != 0)
        {
            box.SelectionStart = Math.Clamp(field.SelectionStart, 0, field.Model.Text.Length);
            box.SelectionEnd = Math.Clamp(field.SelectionEnd, 0, field.Model.Text.Length);
        }
        box.VimHead = field.VimHead;
        if (field.Underlines.Count > 0) box.Underlines.AddRange(field.Underlines);
        if (field.Matches.Count > 0) box.Matches.AddRange(field.Matches);
        if (field.Misspellings.Length > 0) box.Misspellings = field.Misspellings;
        field.Box = box;
        if (_preview)
        {
            box.Focusable = false;
            return box;
        }
        Avalonia.Automation.AutomationProperties.SetName(box, AccessibleFieldName(field));
        UpdateFieldHelpText(field);
        box.Editor = this;
        box.FieldHandle = field;
        return box;
    }

    private void RealizeSlot(BlockSlot slot)
    {
        if (slot.Control != null) return;
        _realizingSlot = slot;
        _realizeCursor = slot.FirstField;
        Control control;
        try
        {
            if (slot.IsTail || slot.IsSimpleText)
                control = AttachBox(_fields[slot.FirstField]);
            else if (slot.Blocks.Length == 1)
                control = Draw(slot.Blocks[0], "paragraph", slot.Blocks[0].Span.Start);
            else
                control = DrawSlotGroup(slot.Blocks);
        }
        finally
        {
            _realizingSlot = null;
        }
        slot.Control = control;
        int slotIdx = _slots.IndexOf(slot);
        int insertAt = 0;
        while (insertAt < _realized.Count &&
            (_realized[insertAt].FirstField < slot.FirstField ||
             (_realized[insertAt].FirstField == slot.FirstField && _slots.IndexOf(_realized[insertAt]) < slotIdx)))
            insertAt++;
        _realized.Insert(insertAt, slot);
        _page.Children.Insert(insertAt, control);
    }

    private void UnrealizeSlot(BlockSlot slot)
    {
        if (slot.Control == null || slot.PinRealized) return;
        if (_current != null && _current.Slot == slot) return;
        if (slot.Control.IsKeyboardFocusWithin) return;
        if (_dragging && _startSelection is { } s && s.Field >= 0 && s.Field < _fields.Count && _fields[s.Field].Slot == slot) return;
        if (slot.TableState is { } vt)
        {
            if (vt.MenuOpen) return;
            UnrealizeTable(vt);
        }
        for (int i = 0; i < slot.FieldCount; i++)
        {
            int idx = slot.FirstField + i;
            if (idx < 0 || idx >= _fields.Count) continue;
            var f = _fields[idx];
            if (f.Box is { } box)
            {
                f.SelectionStart = box.SelectionStart;
                f.SelectionEnd = box.SelectionEnd;
                f.CaretIndex = box.CaretIndex;
                box.Editor = null;
                box.FieldHandle = null;
                f.Box = null;
            }
            f.Expand = f.Zoom = f.FocusChanged = f.SelectionUpdated = f.RefreshTheme = null;
            f.RefreshDrawing = null;
            f.CaptionLabel = null;
        }
        _page.Children.Remove(slot.Control);
        slot.Control = null;
        slot.Themed = null;
        slot.ConditionLabels = null;
        slot.Snippets = null;
        _realized.Remove(slot);
    }

    private bool IsSlotPinned(BlockSlot slot)
    {
        if (slot.PinRealized) return true;
        if (_current != null && _current.Slot == slot) return true;
        if (slot.Control?.IsKeyboardFocusWithin == true) return true;
        if (slot.TableState is { MenuOpen: true }) return true;
        if ((_dragging || IsDragActive) && _startSelection is { } s && s.Field >= 0 && s.Field < _fields.Count && _fields[s.Field].Slot == slot) return true;
        if (_draggingBlock && _dragBlockSource >= 0 && _dragBlockSource < _slots.Count && _slots[_dragBlockSource] == slot) return true;
        return false;
    }

    private int FindSlotAtY(double y)
    {
        int lo = 0, hi = _slots.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            var s = _slots[mid];
            if (s.Top + s.Height + VirtualDocumentPanel.Spacing < y) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private void SyncViewport(bool initial = false)
    {
        if (_slots.Count == 0 || _preview) return;
        double viewHeight = Viewport.Height > 1 ? Viewport.Height : Bounds.Height > 1 ? Bounds.Height : 760;
        double viewTop = Math.Max(0, Offset.Y - _page.Margin.Top);
        double realizeTop = Math.Max(0, viewTop - OverscanPixels);
        double realizeBottom = viewTop + viewHeight + OverscanPixels;
        double keepTop = Math.Max(0, viewTop - RecycleMarginPixels);
        double keepBottom = viewTop + viewHeight + RecycleMarginPixels;

        int first = FindSlotAtY(realizeTop);
        bool changed = false;
        double aboveDelta = 0;
        double width = _page.LastAvailableWidth > 0 ? _page.LastAvailableWidth : 760;
        var constraint = new Size(width, double.PositiveInfinity);

        for (int i = first; i < _slots.Count; i++)
        {
            var slot = _slots[i];
            if (slot.Top > realizeBottom) break;
            if (slot.Control == null)
            {
                double oldHeight = slot.Height;
                bool strictlyAbove = !initial && slot.Top + oldHeight <= viewTop;
                RealizeSlot(slot);
                changed = true;
                if (strictlyAbove && slot.Control != null && Bounds.Width > 0)
                {
                    slot.Control.Measure(constraint);
                    double measured = slot.Control.DesiredSize.Height;
                    if (measured > 0)
                    {
                        slot.Height = measured;
                        slot.HasMeasuredHeight = true;
                        aboveDelta += measured - oldHeight;
                    }
                }
            }
        }

        // Always keep slot 0 realized on initial load so focus and VisualField0 are immediately ready.
        if (initial && _slots.Count > 0 && _slots[0].Control == null)
        {
            RealizeSlot(_slots[0]);
            changed = true;
        }

        if (!initial && _realized.Count > 0)
        {
            for (int i = _realized.Count - 1; i >= 0; i--)
            {
                var slot = _realized[i];
                if (slot.Top + slot.Height < keepTop || slot.Top > keepBottom)
                {
                    if (!IsSlotPinned(slot))
                    {
                        UnrealizeSlot(slot);
                        changed = true;
                    }
                }
            }
        }

        for (int i = 0; i < _realized.Count; i++)
        {
            var slot = _realized[i];
            if (slot.TableState is { } vt && slot.Control != null)
            {
                var (tableChanged, tableAboveDelta) = SyncTableViewport(slot, vt, viewTop, viewHeight, initial);
                if (tableChanged) changed = true;
                aboveDelta += tableAboveDelta;
            }
        }

        if (changed)
        {
            _page.RecomputePositions();
            _page.InvalidateMeasure();
            if (Math.Abs(aboveDelta) > 0.5 && !_adjustingScroll && Offset.Y > 0)
            {
                _adjustingScroll = true;
                try { Offset = new Vector(Offset.X, Math.Max(0, Offset.Y + aboveDelta)); }
                finally { _adjustingScroll = false; }
            }
            if (!initial && _spelling) CheckSpelling();
        }
    }

    private void EnsureRealized(Field field, bool aroundViewport = false)
    {
        if (_preview) return;
        EnsureRealized(field.Slot, aroundViewport);
        if (field.Slot.TableState is { } vt && field.Cell is { } cell)
            EnsureTableBandRealized(field.Slot, vt, cell.Row, aroundViewport);
    }

    private void EnsureRealized(BlockSlot slot, bool aroundViewport = false)
    {
        if (_preview) return;
        bool changed = false;
        if (slot.Control == null)
        {
            RealizeSlot(slot);
            changed = true;
        }
        if (aroundViewport && _slots.Count > 0)
        {
            double viewHeight = Viewport.Height > 1 ? Viewport.Height : Bounds.Height > 1 ? Bounds.Height : 760;
            double top = Math.Max(0, slot.Top - viewHeight * 0.5 - OverscanPixels);
            double bottom = slot.Top + slot.Height + viewHeight * 0.5 + OverscanPixels;
            int idx = FindSlotAtY(top);
            for (int i = idx; i < _slots.Count; i++)
            {
                var s = _slots[i];
                if (s.Top > bottom) break;
                if (s.Control == null)
                {
                    RealizeSlot(s);
                    changed = true;
                }
            }
        }
        if (changed)
        {
            _page.RecomputePositions();
            _page.InvalidateMeasure();
        }
    }

    private void ShiftSlotFieldIndices(int fromSlotIndex, int delta)
    {
        for (int i = fromSlotIndex; i < _slots.Count; i++)
        {
            _slots[i].FirstField += delta;
            if (_slots[i].TableState is { } vt)
                foreach (var band in vt.Bands) band.FirstField += delta;
        }
    }

    private static string SelectedTextOf(Field f)
    {
        int a = f.Box != null ? Math.Min(f.Box.SelectionStart, f.Box.SelectionEnd) : Math.Min(f.SelectionStart, f.SelectionEnd);
        int b = f.Box != null ? Math.Max(f.Box.SelectionStart, f.Box.SelectionEnd) : Math.Max(f.SelectionStart, f.SelectionEnd);
        var text = f.Model.Text;
        a = Math.Clamp(a, 0, text.Length);
        b = Math.Clamp(b, a, text.Length);
        return text[a..b];
    }

    private static void SetFieldSelection(Field f, int start, int end)
    {
        f.SelectionStart = start;
        f.SelectionEnd = end;
        if (f.Box != null)
        {
            f.Box.SelectionStart = start;
            f.Box.SelectionEnd = end;
        }
    }

    private static void ClearFieldSelection(Field f)
    {
        f.SelectionStart = 0;
        f.SelectionEnd = 0;
        f.Box?.ClearSelection();
    }

    private StackPanel RenderAllToStackPanel(MarkdownDocument document)
    {
        var panel = new StackPanel { Spacing = 12 };
        _slots.Clear();
        _realized.Clear();
        PartitionDocument(document);
        // Remove tail slot for read-only snippet previews.
        if (_slots.Count > 0 && _slots[^1].IsTail)
        {
            _slots.RemoveAt(_slots.Count - 1);
            if (_fields.Count > 0 && _fields[^1].Tail) _fields.RemoveAt(_fields.Count - 1);
        }
        Renumber();
        foreach (var slot in _slots)
        {
            _realizingSlot = slot;
            _realizeCursor = slot.FirstField;
            Control control;
            try
            {
                control = slot.IsSimpleText ? AttachBox(_fields[slot.FirstField])
                    : slot.Blocks.Length == 1 ? Draw(slot.Blocks[0], "paragraph", slot.Blocks[0].Span.Start)
                    : DrawSlotGroup(slot.Blocks);
            }
            finally { _realizingSlot = null; }
            panel.Children.Add(control);
        }
        return panel;
    }
}
