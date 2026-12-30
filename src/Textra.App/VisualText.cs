using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Utilities;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.App;

// The TextBox, clipboard, IME and accessibility tree only ever see display text.
// Offsets in this model use the same UTF-16 units as the native caret.
internal sealed record InlineToken(string Source, string Display, int Marker = -1);

internal readonly record struct Mark(bool Bold = false, bool Italic = false, bool Code = false,
    bool Strike = false, string? Link = null, string? Title = null, InlineToken? Token = null);

internal sealed partial class VisualText
{
    [GeneratedRegex(@"\{\{([^{}\r\n]+)\}\}")]
    private static partial Regex VariablePattern();

    internal string Text { get; private set; } = "";
    private List<Mark>? _marks;
    private bool _hasTokens;
    internal bool HasStyles => _marks != null;
    internal Mark? Pending;
    internal Func<string, string?>? Variable;
    internal Func<int, int>? MarkerAt;
    internal Func<string, int?>? Reference;
    internal Func<SourceSpan, string>? Original;
    internal List<NativeHighlight.Token>? Colors;

    private List<Mark> EnsureMarks(int length)
    {
        if (_marks != null) return _marks;
        _marks = new List<Mark>(length);
        CollectionsMarshal.SetCount(_marks, length);
        return _marks;
    }

    private void AppendMarks(int priorLength, Mark style, int count)
    {
        if (count == 0) return;
        if (style.Token != null) _hasTokens = true;
        if (_marks == null && style == default) return;
        var marks = EnsureMarks(priorLength);
        int start = marks.Count;
        CollectionsMarshal.SetCount(marks, start + count);
        CollectionsMarshal.AsSpan(marks).Slice(start, count).Fill(style);
    }

    private static void InsertMarks(List<Mark> marks, int index, Mark style, int count)
    {
        if (count <= 0) return;
        int oldCount = marks.Count;
        CollectionsMarshal.SetCount(marks, oldCount + count);
        var span = CollectionsMarshal.AsSpan(marks);
        if (index < oldCount)
            span.Slice(index, oldCount - index).CopyTo(span.Slice(index + count));
        span.Slice(index, count).Fill(style);
    }

    // Partial edits must not turn a variable value or image label into document text.
    internal bool SplitsToken(string next)
    {
        if (!_hasTokens || _marks == null) return false;
        int left = 0, right = 0;
        int min = Math.Min(Text.Length, next.Length);
        while (left < min && Text[left] == next[left]) left++;
        while (right < min - left && Text[^(right + 1)] == next[^(right + 1)]) right++;
        bool Inside(int i) => i > 0 && i < _marks.Count && _marks[i].Token != null &&
            ReferenceEquals(_marks[i].Token, _marks[i - 1].Token);
        return Inside(left) || Inside(Text.Length - right);
    }

    private void AppendCore(string value, Mark style, StringBuilder sb)
    {
        if (value.Length == 0) return;
        int prior = sb.Length;
        sb.Append(value);
        AppendMarks(prior, style, value.Length);
    }

    private void Literal(string text, Mark style, StringBuilder sb)
    {
        if (!text.Contains("{{", StringComparison.Ordinal))
        {
            AppendCore(text, style, sb);
            return;
        }
        int start = 0;
        foreach (Match match in VariablePattern().Matches(text))
        {
            AppendCore(text[start..match.Index], style, sb);
            var key = match.Groups[1].Value.Trim();
            var display = "‹" + (Variable?.Invoke(key) ?? key) + "›";
            AppendCore(display, style with { Token = new(match.Value, display) }, sb);
            start = match.Index + match.Length;
        }
        AppendCore(text[start..], style, sb);
    }

    internal Mark At(int position) => _marks == null || _marks.Count == 0
        ? default
        : _marks[Math.Clamp(position, 0, _marks.Count - 1)];

    internal (int Start, int End, string Url, string? Title)? LinkSpanAt(int position)
    {
        if (_marks == null || _marks.Count == 0) return null;
        int idx = Math.Clamp(position, 0, _marks.Count - 1);
        if (_marks[idx].Link == null && position > 0 && position <= _marks.Count && _marks[position - 1].Link != null)
            idx = position - 1;
        var url = _marks[idx].Link;
        if (url == null) return null;
        var title = _marks[idx].Title;
        int start = idx, end = idx + 1;
        while (start > 0 && _marks[start - 1].Link == url && _marks[start - 1].Title == title && _marks[start - 1].Token == null)
            start--;
        while (end < _marks.Count && _marks[end].Link == url && _marks[end].Title == title && _marks[end].Token == null)
            end++;
        return (start, end, url, title);
    }

    internal void SetLink(int start, int end, string? url, string? title = null)
    {
        start = Math.Clamp(start, 0, Text.Length);
        end = Math.Clamp(end, start, Text.Length);
        if (end <= start) return;
        var list = EnsureMarks(Text.Length);
        for (int i = start; i < end; i++)
            if (list[i].Token == null) list[i] = list[i] with { Link = url, Title = url == null ? null : title };
    }

    internal void Append(string value, Mark style = default)
    {
        if (value.Length == 0) return;
        int prior = Text.Length;
        Text = prior == 0 ? value : Text + value;
        AppendMarks(prior, style, value.Length);
    }

    internal bool Read(ContainerInline parent, Mark style = default)
    {
        var sb = new StringBuilder(Text);
        if (!ReadCore(parent, style, sb)) return false;
        Text = sb.ToString();
        return true;
    }

    private bool ReadCore(ContainerInline parent, Mark style, StringBuilder sb)
    {
        foreach (var child in parent)
        {
            switch (child)
            {
                case LiteralInline literal:
                    Literal(literal.Content.ToString(), style, sb);
                    break;
                case HtmlInline html:
                    var index = MarkerAt?.Invoke(html.Span.Start) ?? -1;
                    var label = index >= 0 ? "◆" : html.Tag.StartsWith("<a ", StringComparison.OrdinalIgnoreCase) ? "⚑" : "·";
                    AppendCore(label, style with { Token = new(html.Tag, label, index) }, sb);
                    break;
                case HtmlEntityInline entity:
                    AppendCore(entity.Transcoded.ToString(), style, sb);
                    break;
                case LineBreakInline:
                    AppendCore("\n", style, sb);
                    break;
                case CodeInline code:
                    AppendCore(code.Content, style with { Code = true }, sb);
                    break;
                case EmphasisInline e:
                    var nested = e.DelimiterChar switch
                    {
                        '~' when e.DelimiterCount == 2 => style with { Strike = true },
                        '*' or '_' when e.DelimiterCount == 2 => style with { Bold = true },
                        '*' or '_' => style with { Italic = true },
                        _ => style
                    };
                    if (e.DelimiterChar is '*' or '_' || (e.DelimiterChar == '~' && e.DelimiterCount == 2))
                    {
                        if (!ReadCore(e, nested, sb)) return false;
                    }
                    else if (Original != null && e.Span.Start >= 0 && e.Span.End >= e.Span.Start)
                    {
                        var raw = Original(e.Span);
                        var inner = string.Concat(e.Descendants<LiteralInline>().Select(l => l.Content.ToString()));
                        var display = inner.Length > 0 ? inner : raw;
                        AppendCore(display, style with { Token = new(raw, display) }, sb);
                    }
                    else return false;
                    break;
                case LinkInline { IsImage: true } image when Original != null:
                    var name = "▧ " + string.Concat(image.Descendants<LiteralInline>().Select(l => l.Content.ToString()));
                    AppendCore(name, style with { Token = new(Original(image.Span), name) }, sb);
                    break;
                case LinkInline { IsImage: false, Url: { } url } link:
                    if (!ReadCore(link, style with { Link = url, Title = link.Title }, sb)) return false;
                    if (Reference?.Invoke(url) is { } number)
                    {
                        var display = " " + number;
                        AppendCore(display, style with { Link = url, Token = new("", display) }, sb);
                    }
                    break;
                case AutolinkInline auto:
                    AppendCore(auto.Url, style with { Link = auto.IsEmail ? "mailto:" + auto.Url : auto.Url }, sb);
                    break;
                default:
                    if (Original != null && child.Span.Start >= 0 && child.Span.End >= child.Span.Start)
                    {
                        var raw = Original(child.Span);
                        AppendCore(raw, style with { Token = new(raw, raw) }, sb);
                        break;
                    }
                    return false;
            }
        }
        return true;
    }

    internal VisualText Split(int start, int end)
    {
        var right = new VisualText { Text = Text[end..] };
        if (_marks != null)
        {
            right._marks = _marks.GetRange(end, _marks.Count - end);
            right._hasTokens = _hasTokens;
            _marks.RemoveRange(start, _marks.Count - start);
        }
        Text = Text[..start];
        Pending = null;
        return right;
    }

    internal void RemovePrefix(int count)
    {
        Text = Text[count..];
        _marks?.RemoveRange(0, count);
    }

    internal void Change(string value, int caret)
    {
        int start = 0, tail = 0;
        int min = Math.Min(Text.Length, value.Length);
        int limit = Math.Min(min, caret);
        while (start < limit && Text[start] == value[start]) start++;
        while (tail < min - start && Text[^(tail + 1)] == value[^(tail + 1)]) tail++;
        // Keep unaffected runs painted until the tokenizer catches up with typing.
        if (Colors is { } colors)
        {
            int delta = value.Length - Text.Length, oldEnd = Text.Length - tail;
            var shifted = new List<NativeHighlight.Token>(colors.Count);
            foreach (var token in colors)
            {
                var end = token.Start + token.Length;
                if (end <= start) shifted.Add(token);
                else if (token.Start >= oldEnd) shifted.Add(token with { Start = token.Start + delta });
                else
                {
                    var left = Math.Min(start, token.Start);
                    var right = Math.Max(start, end >= oldEnd ? end + delta : start);
                    if (right > left) shifted.Add(token with { Start = left, Length = right - left });
                }
            }
            Colors = shifted;
        }
        var style = Pending ?? At(start > 0 && start + tail == Text.Length ? start - 1 : start);
        if (start + tail == Text.Length && style.Link != null &&
            (start == Text.Length || At(start).Link != style.Link))
            style = style with { Link = null, Title = null };
        if (style.Token != null) style = style with { Token = null };
        if (start + tail < Text.Length) Pending = null;
        int removed = Text.Length - start - tail;
        int inserted = value.Length - start - tail;
        if (_marks != null)
        {
            if (removed > 0) _marks.RemoveRange(start, removed);
            if (inserted > 0) InsertMarks(_marks, start, style, inserted);
        }
        else if (style != default && inserted > 0)
        {
            var marks = EnsureMarks(Text.Length);
            if (removed > 0) marks.RemoveRange(start, removed);
            InsertMarks(marks, start, style, inserted);
        }
        Text = value;
    }

    internal void RestoreMarks(int start, Mark[] marks)
    {
        if (marks.Length == 0) return;
        var list = EnsureMarks(Text.Length);
        for (int i = 0; i < marks.Length; i++)
        {
            list[start + i] = marks[i];
            if (marks[i].Token != null) _hasTokens = true;
        }
    }

    internal void Toggle(string id, int start, int end)
    {
        bool Active(Mark m) => id == "bold" ? m.Bold : id == "italic" ? m.Italic : m.Code;
        bool enable;
        if (start == end)
        {
            enable = !Active(Pending ?? At(start - 1));
        }
        else if (_marks == null)
        {
            enable = true;
        }
        else
        {
            bool allActive = true;
            for (int i = start; i < end; i++)
            {
                if (!Active(_marks[i])) { allActive = false; break; }
            }
            enable = !allActive;
        }
        Mark Apply(Mark m) => id switch
        {
            "bold" => m with { Bold = enable }, "italic" => m with { Italic = enable }, _ => m with { Code = enable }
        };
        if (start == end) Pending = Apply(Pending ?? At(start - 1));
        else
        {
            var list = EnsureMarks(Text.Length);
            for (var i = start; i < end; i++)
                if (list[i].Token == null) list[i] = Apply(list[i]);
        }
    }

    internal IEnumerable<(int Start, int Length, Mark Style)> Runs(int start, int end)
    {
        if (_marks == null)
        {
            if (start < end) yield return (start, end - start, default);
            yield break;
        }
        while (start < end)
        {
            int next = start + 1;
            while (next < end && _marks[next] == _marks[start] && ReferenceEquals(_marks[next].Token, _marks[start].Token)) next++;
            yield return (start, next - start, _marks[start]);
            start = next;
        }
    }

    internal string Serialize(int start = 0, int? end = null, bool cell = false)
    {
        int stop = end ?? Text.Length;
        if (_marks == null)
        {
            var plain = new StringBuilder(stop - start + 4);
            AppendEscaped(plain, Text.AsSpan(start, stop - start), code: false, cell: cell);
            return plain.ToString();
        }
        var result = new StringBuilder(stop - start + 8);
        var open = new List<(string Left, string Right)>();
        void Transition(List<(string Left, string Right)> next)
        {
            var same = 0;
            while (same < Math.Min(open.Count, next.Count) && open[same] == next[same]) same++;
            for (var i = open.Count - 1; i >= same; i--) result.Append(open[i].Right);
            for (var i = same; i < next.Count; i++) result.Append(next[i].Left);
            open = next;
        }
        foreach (var (offset, length, mark) in Runs(start, stop))
        {
            var value = Text.Substring(offset, length);
            if (mark.Token is { } token && value == token.Display)
            {
                Transition([]);
                result.Append(token.Source);
                continue;
            }
            // Emphasis delimiters next to whitespace would become visible punctuation on reload.
            var padding = "";
            if (!mark.Code && (mark.Bold || mark.Italic || mark.Strike))
            {
                var trimmed = value.TrimStart();
                if (trimmed.Length != value.Length)
                {
                    Transition([]);
                    result.Append(value.AsSpan(0, value.Length - trimmed.Length));
                }
                value = trimmed.TrimEnd();
                if (value.Length == 0) continue;
                padding = trimmed[value.Length..];
            }
            var tags = new List<(string, string)>();
            if (mark.Link is { } url)
            {
                var title = string.IsNullOrEmpty(mark.Title) ? "" : " \"" + mark.Title.Replace("\"", "\\\"") + "\"";
                tags.Add(("[", "](" + url.Replace(" ", "%20").Replace("(", "%28").Replace(")", "%29") + title + ")"));
            }
            if (mark.Strike) tags.Add(("~~", "~~"));
            if (mark.Bold) tags.Add(("**", "**"));
            if (mark.Italic) tags.Add(("*", "*"));
            if (mark.Code)
            {
                var fence = "`";
                while (value.Contains(fence)) fence += "`";
                var pad = value.StartsWith('`') || value.EndsWith('`') ? " " : "";
                tags.Add((fence + pad, pad + fence));
            }
            Transition(tags);
            AppendEscaped(result, value, mark.Code, cell);
            if (padding.Length > 0) { Transition([]); result.Append(padding); }
        }
        Transition([]);
        return result.ToString();
    }

    private static void AppendEscaped(StringBuilder result, ReadOnlySpan<char> value, bool code, bool cell)
    {
        for (int i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\\' && !code && i + 1 < value.Length && char.IsLetterOrDigit(value[i + 1]))
            {
                result.Append(c);
                continue;
            }
            if ((!code && c is '\\' or '*' or '_' or '`' or '[' or ']' or '<' or '~') || (cell && c == '|'))
                result.Append('\\');
            result.Append(c);
        }
    }
}

internal sealed class VisualField : TextBox
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, monospace");
    private static readonly IBrush CodeFill = new ImmutableSolidColorBrush(Color.FromArgb(32, 128, 128, 128));
    private static readonly IBrush SelectionFill = new ImmutableSolidColorBrush(Color.FromArgb(115, 64, 140, 212));
    private static readonly Pen ErrorPen = new(new ImmutableSolidColorBrush(Color.Parse("#E5334F")));
    private static readonly Pen WarningPen = new(new ImmutableSolidColorBrush(Color.Parse("#BF9000")));
    private static readonly IBrush ErrorFill = new ImmutableSolidColorBrush(Color.Parse("#1AE5334F"));
    private static readonly IBrush WarningFill = new ImmutableSolidColorBrush(Color.Parse("#1ABF9000"));
    private static readonly IBrush Highlight = new ImmutableSolidColorBrush(Color.FromArgb(95, 235, 169, 40));
    private static readonly Cursor TextCursor = new(StandardCursorType.Ibeam);
    private static readonly IBrush DarkCursor = new ImmutableSolidColorBrush(Color.FromRgb(255, 208, 99));
    private static readonly IBrush LightCursor = new ImmutableSolidColorBrush(Color.FromRgb(24, 78, 162));
    private static readonly Pen DarkCursorPen = new(DarkCursor, 1.5);
    private static readonly Pen LightCursorPen = new(LightCursor, 1.5);

    private static readonly IControlTemplate FieldTemplate = new FuncControlTemplate<VisualField>((box, scope) =>
    {
        var presenter = new StyledPresenter(box)
        {
            Cursor = TextCursor,
            Background = Brushes.Transparent,
            Name = "PART_" + nameof(TextPresenter),
            TextWrapping = TextWrapping.Wrap
        };
        scope.Register(presenter.Name, presenter);
        box.AttachPresenter(presenter);
        return presenter;
    });

    private static readonly ControlTheme FieldTheme = new(typeof(VisualField))
    {
        Setters =
        {
            new Setter(TemplateProperty, FieldTemplate),
            new Setter(CursorProperty, TextCursor),
            new Setter(SelectionBrushProperty, SelectionFill),
            new Setter(IsUndoEnabledProperty, false),
            new Setter(AcceptsReturnProperty, true),
            new Setter(ClearSelectionOnLostFocusProperty, false),
            new Setter(TextWrappingProperty, TextWrapping.Wrap),
            new Setter(BackgroundProperty, Brushes.Transparent),
            new Setter(BorderThicknessProperty, new Thickness(0)),
            new Setter(PaddingProperty, new Thickness(0)),
            new Setter(MinHeightProperty, 0.0)
        }
    };

    internal VisualText Model { get; }
    internal NativeVisualEditor? Editor { get; set; }
    internal object? FieldHandle { get; set; }
    internal List<(int Start, int Length, string Severity)> Underlines { get; } = [];
    internal (int Start, int Length)[] Misspellings { get; set; } = [];
    internal int? VimHead { get; set; }
    internal List<(int Start, int Length)> Matches { get; } = [];
    internal string? EmptyHint { get; set; }
    private StyledPresenter? _presenter;
    internal bool IsComposing => !string.IsNullOrEmpty(_presenter?.PreeditText);
    internal TextLayout? LayoutForNavigation => _presenter?.TextLayout;
    internal void Restyle() => _presenter?.Refresh();

    internal VisualField(VisualText model)
    {
        Model = model;
        Theme = FieldTheme;
        Text = model.Text;
    }

    private void AttachPresenter(StyledPresenter presenter)
    {
        _presenter = presenter;
        presenter.TextAlignment = TextAlignment;
        presenter.Text = Text;
        presenter.SelectionStart = SelectionStart;
        presenter.SelectionEnd = SelectionEnd;
        presenter.CaretIndex = CaretIndex;
        presenter.SelectionBrush = SelectionBrush;
        presenter.LineHeight = FontSize * 1.5;
        presenter.CaretBrush = IsReadOnly ? Brushes.Transparent : CaretBrush ?? Foreground;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        var p = change.Property;
        if (p == TextProperty)
        {
            if (Matches.Count != 0) Matches.Clear();
            if (_presenter != null) _presenter.Text = Text;
            Editor?.OnFieldTextChanged(this);
        }
        else if (p == SelectionStartProperty)
        {
            if (_presenter != null) _presenter.SelectionStart = SelectionStart;
            Editor?.OnFieldSelectionChanged(this);
        }
        else if (p == SelectionEndProperty)
        {
            if (_presenter != null) _presenter.SelectionEnd = SelectionEnd;
            Editor?.OnFieldSelectionChanged(this);
        }
        else if (p == CaretIndexProperty)
        {
            if (_presenter != null) _presenter.CaretIndex = CaretIndex;
            InvalidateVisual();
            Editor?.OnFieldCaretChanged(this);
        }
        else if (p == IsFocusedProperty)
        {
            InvalidateVisual();
            Editor?.OnFieldFocusChanged(this);
        }
        else if (p == IsReadOnlyProperty)
        {
            if (_presenter != null) _presenter.CaretBrush = IsReadOnly ? Brushes.Transparent : CaretBrush ?? Foreground;
            InvalidateVisual();
        }
        else if (p == CaretBrushProperty || p == ForegroundProperty)
        {
            if (_presenter != null) _presenter.CaretBrush = IsReadOnly ? Brushes.Transparent : CaretBrush ?? Foreground;
        }
        else if (p == FontSizeProperty)
        {
            if (_presenter != null) _presenter.LineHeight = FontSize * 1.5;
        }
        else if (p == TextAlignmentProperty)
        {
            if (_presenter != null) _presenter.TextAlignment = TextAlignment;
        }
        else if (p == SelectionBrushProperty)
        {
            if (_presenter != null) _presenter.SelectionBrush = SelectionBrush;
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_presenter == null) return;
        bool hasUnderlines = Underlines.Count != 0;
        bool hasMisspellings = Misspellings.Length != 0;
        bool hasMatches = Matches.Count != 0;
        bool hasVimBlock = IsReadOnly && IsFocused && Editor?.VimCursorHidden != true && (VimHead != null || SelectionStart == SelectionEnd);
        bool hasHint = !IsReadOnly && IsFocused && string.IsNullOrEmpty(Text) && !IsComposing && !string.IsNullOrEmpty(EmptyHint);
        if (!hasUnderlines && !hasMisspellings && !hasMatches && !hasVimBlock && !hasHint) return;
        if (hasHint)
        {
            var hintBrush = Editor?.MutedBrush ?? this.FindResource("Muted") as IBrush ?? Foreground;
            var formatted = new FormattedText(EmptyHint!, System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection, new Typeface(FontFamily, FontStyle.Normal, FontWeight.Normal), FontSize, hintBrush);
            using (context.PushOpacity(.6))
                context.DrawText(formatted, new Point(0, Math.Max(0, (FontSize * 1.5 - formatted.Height) / 2)));
        }

        IBrush? mutedDots = null;
        void MarkRange(int at, int count, string severity)
        {
            if (at < 0 || count <= 0 || at + count > Model.Text.Length) return;
            var pen = severity switch { "error" => ErrorPen, "warning" => WarningPen, _ => null };
            foreach (var rect in _presenter.TextLayout.HitTestTextRange(at, count))
            {
                if (rect.Width <= 0) continue;
                var area = rect.Deflate(new Thickness(0, rect.Height * .08));
                context.FillRectangle(severity == "error" ? ErrorFill : WarningFill, area, 2);
                var y = area.Bottom - 1;
                if (pen == null)
                {
                    mutedDots ??= Editor?.MutedBrush ?? this.FindResource("Muted") as IBrush ?? Foreground;
                    for (double x = area.Left + .7; x < area.Right; x += 2.7)
                        context.DrawEllipse(mutedDots, null, new Point(x, y), .7, .7);
                }
                else
                {
                    var wave = new StreamGeometry();
                    using (var path = wave.Open())
                    {
                        path.BeginFigure(new Point(area.Left, y), false);
                        for (double x = area.Left, dy = -1.5; x < area.Right; x += 3, dy = -dy)
                        {
                            var end = Math.Min(x + 3, area.Right);
                            path.QuadraticBezierTo(new Point((x + end) / 2, y + dy), new Point(end, y));
                        }
                        path.EndFigure(false);
                    }
                    context.DrawGeometry(null, pen, wave);
                }
            }
        }
        if (hasUnderlines)
            foreach (var (at, count, severity) in Underlines) MarkRange(at, count, severity);
        if (hasMisspellings)
            foreach (var (at, count) in Misspellings)
                if (!hasUnderlines || !Underlines.Any(u => u.Start == at && u.Length == count)) MarkRange(at, count, "info");
        if (hasMatches)
            foreach (var (start, length) in Matches)
                if (start + length <= Model.Text.Length)
                    foreach (var rect in _presenter.TextLayout.HitTestTextRange(start, length)) context.FillRectangle(Highlight, rect);
        if (hasVimBlock)
        {
            var rect = _presenter.TextLayout.HitTestTextPosition(Math.Clamp(VimHead ?? CaretIndex, 0, Model.Text.Length));
            bool dark = Foreground is ISolidColorBrush fg && fg.Color.R > 140;
            var fill = dark ? DarkCursor : LightCursor;
            var pen = dark ? DarkCursorPen : LightCursorPen;
            var block = new Rect(rect.X, rect.Y + rect.Height * .08, Math.Max(rect.Width, FontSize * .32), rect.Height * .84);
            using (context.PushOpacity(.38)) context.FillRectangle(fill, block);
            context.DrawRectangle(null, pen, block.Deflate(.75));
            context.FillRectangle(fill, new Rect(block.X, block.Bottom - 2, block.Width, 2));
        }
    }

    private sealed class StyledPresenter(VisualField owner) : TextPresenter
    {
        private double _availableWidth = double.PositiveInfinity;
        public void Refresh() => InvalidateTextLayout();

        protected override Size MeasureOverride(Size availableSize)
        {
            _availableWidth = availableSize.Width;
            return base.MeasureOverride(availableSize);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (double.IsFinite(finalSize.Width) && finalSize.Width > 0)
                _availableWidth = finalSize.Width;
            return base.ArrangeOverride(finalSize);
        }

        protected override TextLayout CreateTextLayout()
        {
            var text = Text;
            var model = owner.Model;
            var colors = model.Colors;
            bool hasColors = colors is { Count: > 0 };
            if (text != model.Text || !string.IsNullOrEmpty(PreeditText) || string.IsNullOrEmpty(text) ||
                (!model.HasStyles && !hasColors))
                return base.CreateTextLayout();

            List<ValueSpan<TextRunProperties>>? styles = null;
            IBrush? accent = null;
            if (model.HasStyles)
            {
                foreach (var (start, length, mark) in model.Runs(0, text.Length))
                {
                    if (mark == default) continue;
                    var type = new Typeface(mark.Code ? MonoFont : FontFamily,
                        mark.Italic ? FontStyle.Italic : FontStyle, mark.Bold ? FontWeight.Bold : FontWeight);
                    var decoration = mark.Link != null ? TextDecorations.Underline : mark.Strike ? TextDecorations.Strikethrough : null;
                    IBrush? ink = Foreground;
                    if (mark.Link != null || mark.Token != null)
                    {
                        accent ??= owner.Editor?.AccentBrush ?? (this.TryFindResource("Accent", out var color) && color is IBrush brush ? brush : Foreground);
                        ink = accent;
                    }
                    (styles ??= []).Add(new(start, length, new GenericTextRunProperties(type, FontSize, decoration, ink,
                        mark.Code ? CodeFill : null)));
                }
            }
            if (hasColors)
            {
                styles ??= new List<ValueSpan<TextRunProperties>>(colors!.Count);
                var type = new Typeface(FontFamily);
                foreach (var token in colors!)
                    styles.Add(new(token.Start, token.Length, new GenericTextRunProperties(type, FontSize, null, token.Ink)));
            }
            if (styles == null || styles.Count == 0) return base.CreateTextLayout();
            double maxWidth = TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity
                : double.IsFinite(_availableWidth) ? Math.Max(0, _availableWidth)
                : Bounds.Width > 0 ? Bounds.Width : double.PositiveInfinity;
            return new TextLayout(text, new Typeface(FontFamily, FontStyle, FontWeight), FontSize, Foreground,
                textAlignment: TextAlignment, textWrapping: TextWrapping, flowDirection: FlowDirection, maxWidth: maxWidth,
                lineHeight: LineHeight, textStyleOverrides: styles);
        }
    }
}
