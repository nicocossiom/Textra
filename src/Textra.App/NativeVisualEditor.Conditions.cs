using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Layout;
using Textra.Engine;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    [GeneratedRegex(@"<!--[^>]*?-->")]
    private static partial Regex HtmlCommentPattern();
    [GeneratedRegex(@"^<a\s+(?:id|name)\s*=\s*""([^""]+)""")]
    private static partial Regex HtmlAnchorPattern();

    private static readonly IBrush GuideBrushEven = new ImmutableSolidColorBrush(Color.FromRgb(67, 151, 178));
    private static readonly IBrush GuideBrushOdd = new ImmutableSolidColorBrush(Color.FromRgb(161, 130, 212));

    private sealed record Marker(int Start, int End, ConditionMarker Data, int Owner, bool Inline);
    private readonly Dictionary<int, int> _markerOffsets = [];
    private List<Marker> _markers = [];
    private ConditionContext _context = new(new HashSet<string>(), new Dictionary<string, string>());

    private void ReadMarkers(MarkdownDocument document)
    {
        _markerOffsets.Clear();
        _markers.Clear();
        if (!Markdown.Contains("<!--", StringComparison.Ordinal)) return;
        var stack = new Stack<int>();
        foreach (var node in document.Descendants())
        {
            if (node is not (HtmlBlock or HtmlInline)) continue;
            var start = node.Span.Start;
            var end = Math.Min(Markdown.Length, node.Span.End + 1);
            if (start < 0 || end <= start) continue;
            var fragment = Markdown[start..end];
            if (!fragment.Contains("<!--", StringComparison.Ordinal)) continue;
            foreach (Match comment in HtmlCommentPattern().Matches(fragment))
            {
                var marker = Conditions.Parse(comment.Value);
                if (marker == null) continue;
                int at = start + comment.Index, index = _markers.Count;
                if (marker.Kind is ConditionMarkerKind.If or ConditionMarkerKind.IfNot) stack.Push(index);
                var owner = stack.TryPeek(out var outer) ? outer : -1;
                _markerOffsets[at] = index;
                _markers.Add(new(at, at + comment.Length, marker, owner, node is HtmlInline || fragment.Trim() != comment.Value));
                if (marker.Kind == ConditionMarkerKind.End && stack.Count > 0) stack.Pop();
            }
        }
    }

    private static IBrush GuideBrush(int depth) => depth % 2 == 0 ? GuideBrushEven : GuideBrushOdd;

    private Control DrawSlotGroup(Block[] blocks)
    {
        var output = new List<Control>(blocks.Length);
        var parents = new Stack<(int Owner, StackPanel? Panel)>();
        StackPanel? nestedBody = null;
        void Emit(Control control)
        {
            if (nestedBody != null) nestedBody.Children.Add(control);
            else output.Add(control);
        }
        foreach (var block in blocks)
        {
            var control = Draw(block, "paragraph", block.Span.Start);
            if (block is not HtmlBlock || !_markerOffsets.TryGetValue(block.Span.Start, out int index) ||
                _markers[index].Inline)
            {
                Emit(control);
                continue;
            }
            var marker = _markers[index];
            if (marker.Data.Kind is ConditionMarkerKind.If or ConditionMarkerKind.IfNot &&
                _markers.Any(m => m.Owner == index && !m.Inline && m.Data.Kind == ConditionMarkerKind.End))
            {
                var nested = new StackPanel { Spacing = 10, Margin = new Thickness(18, 0, 0, 0) };
                var guide = new Border
                {
                    Name = "ConditionGuide" + index, Margin = new Thickness(0, 12, 0, 12),
                    BorderThickness = new Thickness(2, 2, 0, 2), Width = 18, HorizontalAlignment = HorizontalAlignment.Left,
                    CornerRadius = new CornerRadius(6, 0, 0, 6), IsHitTestVisible = false,
                    BorderBrush = GuideBrush(parents.Count)
                };
                Emit(new Grid { Margin = new Thickness(parents.Count == 0 ? -18 : -3, 0, 0, 0),
                    Children = { guide, nested } });
                parents.Push((index, nestedBody));
                nestedBody = nested;
            }
            if (marker.Data.Kind == ConditionMarkerKind.Else && parents.Count > 0)
            {
                var branch = new Border { Width = 18, Height = 2, VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-18, 0, 0, 0),
                    Background = GuideBrush(parents.Count - 1) };
                control = new Grid { Children = { branch, control } };
            }
            Emit(control);
            if (marker.Data.Kind == ConditionMarkerKind.End && parents.TryPeek(out var pair) && pair.Owner == marker.Owner)
                nestedBody = parents.Pop().Panel;
        }
        if (output.Count == 1) return output[0];
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.AddRange(output);
        return panel;
    }

    private Control HtmlContent(HtmlBlock html, string kind, int start)
    {
        int left = html.Span.Start;
        if (_markerOffsets.TryGetValue(left, out var index) && !_markers[index].Inline)
            return MarkerControl(index);
        if (_realizeCursor < _fields.Count && _fields[_realizeCursor].Slot == _realizingSlot &&
            _fields[_realizeCursor].IsHtmlInlineBlock)
            return BindNextField();
        var content = html.Lines.ToString().TrimEnd('\r', '\n');
        if (content.StartsWith("<!--") && content.IndexOf("-->", StringComparison.Ordinal) is >= 0 and var close && close + 3 == content.Length)
            return Badge(content[4..close].Trim());
        var anchor = HtmlAnchorPattern().Match(content);
        return Badge(anchor.Success ? "⚑  " + anchor.Groups[1].Value : "⋯");
    }

    private void EditCondition(int index)
    {
        if (index < 0 || index >= _markers.Count || _markers[index].Owner < 0) return;
        index = _markers[index].Owner;
        var opening = _markers[index];
        Command?.Invoke("editCondition", JsonSerializer.Serialize(new
        {
            index, not = opening.Data.Kind == ConditionMarkerKind.IfNot, names = opening.Data.Names,
            hasElse = _markers.Any(m => m.Owner == index && m.Data.Kind == ConditionMarkerKind.Else),
            hasEnd = _markers.Any(m => m.Owner == index && m.Data.Kind == ConditionMarkerKind.End)
        }));
    }

    private Control MarkerControl(int index)
    {
        var marker = _markers[index];
        var text = marker.Data.Kind switch
        {
            ConditionMarkerKind.Else => Label("Otherwise", "En otro caso"),
            ConditionMarkerKind.End => Label("End condition", "Fin de condición"),
            _ => (marker.Data.Kind == ConditionMarkerKind.IfNot ? Label("Unless ", "Si no ") : Label("If ", "Si ")) +
                string.Join(", ", marker.Data.Names)
        };
        var button = EditorControls.Tool("Condition" + index, text, L.T("Conditions_EditTitle"), () => EditCondition(index));
        if (_realizingSlot != null) (_realizingSlot.ConditionLabels ??= []).Add(button);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.FontSize = 12;
        button.FontWeight = FontWeight.SemiBold;
        button.Padding = new Thickness(7, 2);
        button.MinHeight = 24;
        button.CornerRadius = new(6);
        button.Bind(Button.ForegroundProperty, button.GetResourceObservable("Ink"));
        if (marker.Owner >= 0)
        {
            bool active = _markers[marker.Owner].Data.Holds(_context);
            if (marker.Data.Kind == ConditionMarkerKind.Else) active = !active;
            button.Opacity = active || marker.Data.Kind == ConditionMarkerKind.End ? 1 : .72;
            button.Bind(Button.BackgroundProperty, button.GetResourceObservable("Raised"));
        }
        return button;
    }

    internal void WrapCondition(string opening)
    {
        if (_current is not { } f) return;
        var first = f.Box != null ? Math.Min(f.Box.SelectionStart, f.Box.SelectionEnd) : Math.Min(f.SelectionStart, f.SelectionEnd);
        var last = f.Box != null ? Math.Max(f.Box.SelectionStart, f.Box.SelectionEnd) : Math.Max(f.SelectionStart, f.SelectionEnd);
        int index = _fields.IndexOf(f);
        if (_endSelection != null)
        {
            var (a, b) = OrderedRange();
            int start = _wholeDocument ? 0 : BlockRange(_fields[a.Field]).Start;
            int end = _wholeDocument ? Markdown.Length : BlockRange(_fields[b.Field]).End;
            Replace(start, end, Separator(start) + opening + _nl + _nl + Markdown[start..end] + _nl + _nl + Conditions.End, a.Field);
        }
        else if (first < last && f.Kind is not ("codeBlock" or "figure"))
        {
            string value = f.Model.Serialize(0, first) + opening + f.Model.Serialize(first, last) +
                Conditions.End + f.Model.Serialize(last);
            Replace(f.Start, f.End, value, index);
        }
        else
        {
            int start = f.Block;
            int end = f.Tail ? f.End : BlockEnd(index);
            if (f.Cell != null || f.Kind is "codeBlock" or "figure") (start, end) = BlockRange(f);
            var before = Separator(start) + opening + _nl + _nl;
            var after = _nl + _nl + Conditions.End;
            if (f.Tail) EmptyField(start, end, before, after);
            else Replace(start, end, before + Markdown[start..end] + after, index);
        }
    }

    internal void ReplaceCondition(int index, string? opening)
    {
        ReadMarkers(Markdig.Markdown.Parse(Markdown, Pipeline));
        if (index < 0 || index >= _markers.Count || _markers[index].Owner != index) return;
        var marker = _markers[index];
        if (opening != null) { Replace(marker.Start, marker.End, opening, _fields.IndexOf(_current!)); return; }
        var body = Markdown;
        foreach (var m in _markers.Where(m => m.Owner == index).Reverse())
        {
            int end = m.End;
            if (!m.Inline) while (end < body.Length && body[end] is '\r' or '\n') end++;
            body = body.Remove(m.Start, end - m.Start);
        }
        Replace(0, Markdown.Length, body, _fields.IndexOf(_current!));
    }

    internal void AddElse(int index)
    {
        ReadMarkers(Markdig.Markdown.Parse(Markdown, Pipeline));
        if (index < 0 || _markers.Any(m => m.Owner == index && m.Data.Kind == ConditionMarkerKind.Else)) return;
        var end = _markers.FirstOrDefault(m => m.Owner == index && m.Data.Kind == ConditionMarkerKind.End);
        if (end == null) return;
        if (end.Inline) Replace(end.Start, end.Start, Conditions.Else, _fields.IndexOf(_current!));
        else EmptyField(end.Start, end.Start, Conditions.Else + _nl + _nl, _nl + _nl);
    }

    private string? Variable(string key) => _variables.ValueKind == JsonValueKind.Object &&
        _variables.TryGetProperty(key, out var value) ? value.ToString() : null;

    private void ReadContext(JsonElement data)
    {
        if (data.TryGetProperty("language", out var lang)) _language = lang.GetString() ?? "en";
        if (data.TryGetProperty("variables", out var variables)) _variables = variables;
        if (data.TryGetProperty("conditions", out var conditions) && conditions.TryGetProperty("active", out var active))
            _context = new ConditionContext(active.EnumerateArray().Select(e => e.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase),
                variables.ValueKind == JsonValueKind.Object ? variables.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString()) : []);
    }
}
