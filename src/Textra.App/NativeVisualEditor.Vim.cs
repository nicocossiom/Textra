using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    [GeneratedRegex(@"^([1-9]\d*)?([dcy])?([1-9]\d*)?(.*)$")]
    private static partial Regex VimMotionPattern();
    [GeneratedRegex(@"^(%|\d+(?:,\d+)?)?s(.)(.*?)\2(.*?)\2([gi]*)$")]
    private static partial Regex VimSubstitutePattern();
    [GeneratedRegex(@"\\(\d)")]
    private static partial Regex VimBackrefPattern();

    internal string VimMode { get; private set; } = "";
    internal event Action<string, bool>? Hints;
    private LeaderOptions? _leader;
    private string? _leaderPrefix;
    private string _searchOperator = "";
    private Flyout? _message;
    private void Message(string value)
    {
        _message?.Hide();
        _message = new Flyout { Content = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, MaxWidth = 340 },
            ShowMode = FlyoutShowMode.Transient };
        if (_current?.Box?.IsEffectivelyVisible == true) _message.ShowAt(_current.Box);
    }
    private string _sequence = "", _register = "", _registerClipboard = "", _lastFind = "", _search = "", _repeat = "";
    private string? _registerMarkdown;
    private Mark[]? _registerMarks;
    private bool _linewise, _registerMultiBlock, _backward, _replaying;
    private double? _goalX;
    private int _anchor, _anchorField, _visualHead;
    private string _insertion = "", _insertCommand = "";
    private readonly List<string> _history = [];
    private bool VisualMode => VimMode.StartsWith("visual", StringComparison.Ordinal);

    private readonly DispatcherTimer _blinkTimer = new();
    private bool _blinkEnabled;
    private long _blinkAfter;
    internal bool VimCursorHidden { get; private set; }

    private void ResetBlink()
    {
        if (VimCursorHidden)
        {
            VimCursorHidden = false;
            _current?.Box?.InvalidateVisual();
        }
        if (!_blinkEnabled || VimMode is "" or "insert" || _current?.Box?.IsFocused != true)
        {
            _blinkTimer.Stop();
            return;
        }
        _blinkAfter = Environment.TickCount64 + 1000;
        if (_blinkTimer.IsEnabled) return;
        _blinkTimer.Interval = TimeSpan.FromSeconds(1);
        _blinkTimer.Start();
    }

    private void BlinkTick(object? sender, EventArgs e)
    {
        if (_current?.Box is not { IsFocused: true, IsEffectivelyVisible: true } box)
        {
            _blinkTimer.Stop();
            VimCursorHidden = false;
            return;
        }
        var remaining = _blinkAfter - Environment.TickCount64;
        if (remaining > 0)
        {
            _blinkTimer.Interval = TimeSpan.FromMilliseconds(remaining);
            return;
        }
        _blinkTimer.Interval = TimeSpan.FromMilliseconds(500);
        if (_dragging || IsDragActive) return;
        VimCursorHidden = !VimCursorHidden;
        box.InvalidateVisual();
    }

    private void Mode(string mode)
    {
        if (VisualMode && !mode.StartsWith("visual", StringComparison.Ordinal))
        {
            foreach (var f in _fields)
            {
                f.VimHead = null;
                ClearFieldSelection(f);
                if (f.Box != null)
                {
                    f.Box.VimHead = null;
                    f.Box.InvalidateVisual();
                }
            }
        }
        _goalX = null;
        VimMode = mode;
        ResetBlink();
        QueueSelectionBar();
        _sequence = "";
        bool readOnly = mode is "normal" or "visual" or "visual line";
        foreach (var f in _fields)
            if (f.Box != null) f.Box.IsReadOnly = readOnly;
        if (_current != null) CursorMoved?.Invoke(LineOf(_current));
    }

    private int LineOf(Field f) => Markdown.AsSpan(0, f.Start).Count('\n');

    private bool VimKey(KeyEventArgs e)
    {
        if (VimMode == "" || e.Source is not VisualField || _current == null) return false;
        if (e.Key is Key.DeadCharProcessed or Key.ImeProcessed) return false;
        if (e.Key == Key.Escape || e.KeyModifiers == KeyModifiers.Control && e.PhysicalKey == PhysicalKey.BracketLeft)
        {
            _leaderPrefix = null;
            Hints?.Invoke("", false);
            Vim("Esc");
            return true;
        }
        if (VimMode == "insert") return false;
        if (e.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Control) && e.KeySymbol is { Length: 1 } symbol)
        {
            Vim(symbol);
            return true;
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (e.Key == Key.R) { Vim("Ctrl+r"); return true; }
            if (e.Key == Key.V) { PasteRegister(); return true; }
            return false;
        }
        if ((e.KeyModifiers & ~KeyModifiers.Shift) != 0) return false;
        var key = e.Key switch
        {
            Key.Up => "k", Key.Down => "j", Key.Left => "h", Key.Right => "l",
            Key.Home => "0", Key.End => "$", Key.Space => " ", Key.Enter => "+",
            Key.Back => "h", Key.Delete => "x",
            >= Key.A and <= Key.Z => ((char)((e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 'A' : 'a') + (e.Key - Key.A))).ToString(),
            _ => e.KeySymbol
        };
        if (key?.Length != 1) return false;
        if (key is "p" or "P" && _leaderPrefix == null && _sequence == "") PasteRegister(key);
        else Vim(key);
        return true;
    }

    private async void PasteRegister(string key = "p")
    {
        if (_current is not { } field) return;
        EnsureRealized(field);
        if (field.Box == null) return;
        var mode = VimMode;
        var caret = field.Box.CaretIndex;
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip)
        {
            string? text;
            try { text = await clip.TryGetTextAsync(); }
            catch (System.Runtime.InteropServices.COMException) { text = null; }
            if (_current != field || mode != VimMode || field.Box == null || caret != field.Box.CaretIndex) return;
            if (!string.IsNullOrEmpty(text))
            {
                var incoming = text.ReplaceLineEndings(_nl);
                if (incoming != _registerClipboard)
                {
                    _registerMarks = null;
                    _registerMarkdown = null;
                    _registerMultiBlock = false;
                    _linewise = incoming.EndsWith('\n');
                    _register = _linewise ? incoming[..^_nl.Length] : incoming;
                    _registerClipboard = incoming;
                }
            }
        }
        Vim(key);
    }

    internal void Vim(string token)
    {
        if (_current is not { } field || VimMode == "") return;
        ResetBlink();
        EnsureRealized(field);
        var box = field.Box!;
        _message?.Hide();
        var index = _fields.IndexOf(field);
        var text = field.Model.Text;
        int pos = VisualMode ? _visualHead : box.CaretIndex;
        pos = Math.Clamp(pos, 0, text.Length);
        if (token == "Esc")
        {
            if (VimMode == "insert" && !_replaying && _insertion.Length > 0) _repeat = _insertCommand;
            var at = VimMode == "insert" ? Math.Max(0, pos - 1) : pos;
            Mode("normal");
            Move(index, at);
            return;
        }
        if (VimMode == "insert") return;
        if (_leader is { } leader && (_leaderPrefix != null || token == leader.Key && _sequence == ""))
        {
            _leaderPrefix = _leaderPrefix == null ? "" : _leaderPrefix + token;
            var binding = leader.Bindings.FirstOrDefault(b => b.Sequence == _leaderPrefix);
            if (binding != null || !leader.Bindings.Any(b => b.Sequence.StartsWith(_leaderPrefix, StringComparison.Ordinal)))
            {
                _leaderPrefix = null;
                Hints?.Invoke("", false);
                if (binding != null) Shortcut?.Invoke(binding.Id);
            }
            else if (leader.Hints) Hints?.Invoke(_leaderPrefix, true);
            return;
        }
        if (token == "Ctrl+r") { History(false); return; }
        if (token == "." && !_replaying && _repeat.Length > 0)
        {
            _replaying = true;
            try
            {
                var insertion = _insertion;
                foreach (var c in _repeat) Vim(c.ToString());
                if (VimMode == "insert" && _current?.Box != null) { _current.Box.SelectedText = insertion; Vim("Esc"); }
                _insertion = insertion;
            }
            finally { _replaying = false; }
            return;
        }
        if (token is "S" or "Y" && !VisualMode && !_sequence.EndsWith('r'))
        {
            Vim(token == "S" ? "c" : "y");
            Vim(token == "S" ? "c" : "y");
            return;
        }
        if (VisualMode && token == "o")
        {
            var otherField = _anchorField;
            var other = _anchor;
            _anchorField = index;
            _anchor = pos;
            Move(otherField, other);
            return;
        }
        if (VisualMode && token is ">" or "<") { Mode("normal"); Format(token == ">" ? "indent" : "outdent"); return; }
        var keys = _sequence + token;
        _sequence = "";
        var match = VimMotionPattern().Match(keys);
        int Count(int group) => int.TryParse(match.Groups[group].Value, out var n) ? Math.Clamp(n, 1, 999) : 1;
        int count = Math.Min(999, Count(1) * Count(3));
        var op = match.Groups[2].Value;
        var motion = match.Groups[4].Value;
        if (VisualMode && motion.Length == 0 && op != "") { motion = op; op = ""; }
        if (motion.Length == 0 || motion is "g" or "[" or "]" or "f" or "F" or "t" or "T" or "r" or ">" or "<" ||
            (op != "" || VisualMode) && motion is "i" or "a")
        {
            if (keys.Length < 12) _sequence = keys;
            return;
        }
        if (motion is not ("j" or "k")) { _goalX = null; _tableGoalCol = null; }
        if (motion is "gt" or "gT" or "]d" or "[d" or "K")
        {
            if (motion == "K") ShowProblem();
            else Shortcut?.Invoke(motion switch { "gt" => "tab.next", "gT" => "tab.previous", "]d" => "problem.next", _ => "problem.previous" });
            return;
        }
        if (motion is ":" or "/" or "?") { _searchOperator = op; Prompt(motion); return; }
        if (motion is "n" or "N" or "*" or "#")
        {
            if (motion is "*" or "#")
            {
                var (a, b) = Word(text, pos, false);
                if (b <= a) return;
                _search = @"\b" + Regex.Escape(text[a..b]) + @"\b";
                _backward = motion == "#";
            }
            _searchOperator = op;
            Search(_backward ^ motion == "N", count);
            return;
        }
        if (motion is "v" or "V")
        {
            if (VisualMode)
            {
                var wanted = motion == "V" ? "visual line" : "visual";
                if (VimMode == wanted) Vim("Esc");
                else { Mode(wanted); Move(index, pos); }
                return;
            }
            _anchorField = index;
            _anchor = _visualHead = pos;
            Mode(motion == "V" ? "visual line" : "visual");
            Move(index, pos);
            return;
        }
        if (motion == "u" && !VisualMode) { for (int i = 0; i < count && _undo.Count > 0; i++) History(true); return; }
        if (VisualMode && motion is "s" or "S" or "C" or "D" or "Y" or "X" or "R")
            motion = motion switch { "X" or "D" => "d", "Y" => "y", _ => "c" };
        if (motion is ">>" or "<<") { Format(motion == ">>" ? "indent" : "outdent"); return; }
        if (motion is "p" or "P")
        {
            if (VisualMode)
            {
                var incoming = _register;
                var incomingMd = _registerMarkdown;
                var incomingMarks = _registerMarks;
                bool incomingLinewise = _linewise;
                bool incomingMultiBlock = _registerMultiBlock;
                var first = Math.Min(index, _anchorField);
                var last = Math.Max(index, _anchorField);
                bool lines = VimMode == "visual line";
                int a = Math.Min(_anchor, pos), b = Math.Min(text.Length, Math.Max(_anchor, pos) + 1);
                if (incoming.Length == 0 && string.IsNullOrEmpty(incomingMd)) { Mode("normal"); Move(first, lines ? 0 : a); return; }
                if (lines)
                {
                    int start = _fields[first].Kind is "cell" or "figure" or "codeBlock"
                        ? BlockRange(_fields[first]).Start : _fields[first].Block;
                    int end = _fields[last].Kind is "cell" or "figure" or "codeBlock"
                        ? BlockRange(_fields[last]).End : BlockEnd(last);
                    if (start >= 0 && end > start)
                    {
                        var yanked = Markdown[start..end];
                        Mode("normal");
                        Register(yanked, true, markdown: yanked, multiBlock: true);
                        Replace(start, end, incomingMd ?? incoming, first, 0);
                    }
                    else Mode("normal");
                    return;
                }
                if (first != last)
                {
                    var startPt = new PointInText(first, first == index ? pos : _anchor);
                    var endPt = new PointInText(last, Math.Min(_fields[last].Model.Text.Length, (last == index ? pos : _anchor) + 1));
                    var (yankedPlain, yankedMd) = CaptureMixedRange(startPt.Field, startPt.Offset, endPt.Field, endPt.Offset);
                    Mode("normal");
                    Register(yankedPlain, false, markdown: yankedMd, multiBlock: true);
                    Select(startPt, endPt);
                    ReplaceRange(incomingLinewise ? incoming.ReplaceLineEndings(" ") : incoming);
                    return;
                }
                var oldText = text[a..b];
                var oldMarks = field.Kind != "codeBlock"
                    ? Enumerable.Range(a, b - a).Select(field.Model.At).ToArray() : null;
                bool oldHasTokens = oldMarks != null && Array.Exists(oldMarks, m => m.Token != null);
                var oldMd = field.Kind == "codeBlock" ? null : field.Model.Serialize(a, b, cell: field.Kind == "cell");
                Mode("normal");
                Register(oldText, false, markdown: oldMd, marks: oldHasTokens ? null : oldMarks);
                if (field.Kind != "codeBlock" && incomingMd is { Length: > 0 } && (incomingMultiBlock || incomingMarks == null))
                {
                    if (!field.Model.SplitsToken(field.Model.Text[..a]) && !field.Model.SplitsToken(field.Model.Text[b..]))
                    {
                        var payload = field.Kind is "cell" or "figure" ? incomingMd.ReplaceLineEndings(" ") : incomingMd;
                        var prefix = field.Tail ? Separator(field.Start) : "";
                        Replace(field.Start, field.End,
                            prefix + field.Model.Serialize(0, a, cell: field.Kind == "cell") + payload + field.Model.Serialize(b, cell: field.Kind == "cell"),
                            index, Math.Min(a + incoming.Length, a + payload.Length));
                    }
                    return;
                }
                ChangeText(field, a, b, incoming, field.Kind == "codeBlock" ? null : incomingMarks);
                Move(index, Math.Min(Math.Max(0, a + incoming.Length - 1), Math.Max(0, field.Model.Text.Length - 1)));
                return;
            }
            if (_register.Length == 0 && string.IsNullOrEmpty(_registerMarkdown)) return;
            if (_linewise)
            {
                var range = field.Kind is "cell" or "figure" or "codeBlock" or "callout"
                    ? BlockRange(field) : (field.Block, BlockEnd(index));
                var at = motion == "P" ? range.Item1 : range.Item2;
                var blockContent = _registerMarkdown ?? _register;
                var value = motion == "P" ? blockContent + _nl + _nl : _nl + _nl + blockContent;
                Replace(at, at, value, index + (motion == "p" ? 1 : 0));
            }
            else
            {
                var at = Math.Min(text.Length, pos + (motion == "p" ? 1 : 0));
                if (field.Kind != "codeBlock" && _registerMarkdown is { Length: > 0 } richMd &&
                    (_registerMultiBlock || _registerMarks == null))
                {
                    if (field.Model.SplitsToken(field.Model.Text[..at])) return;
                    if (_registerMultiBlock && field.Kind is "cell" or "figure")
                    {
                        ChangeText(field, at, at, _register.ReplaceLineEndings(" "));
                        return;
                    }
                    var payload = field.Kind is "cell" or "figure" ? richMd.ReplaceLineEndings(" ") : richMd;
                    var prefix = field.Tail ? Separator(field.Start) : "";
                    Replace(field.Start, field.End,
                        prefix + field.Model.Serialize(0, at, cell: field.Kind == "cell") + payload + field.Model.Serialize(at, cell: field.Kind == "cell"),
                        index, at);
                }
                else
                {
                    var plain = field.Kind is "cell" or "figure" ? _register.ReplaceLineEndings(" ") : _register;
                    ChangeText(field, at, at, plain, field.Kind == "codeBlock" ? null : _registerMarks);
                }
            }
            return;
        }
        if (VisualMode && motion.StartsWith('r') && motion.Length == 2)
        {
            var first = Math.Min(index, _anchorField);
            var last = Math.Max(index, _anchorField);
            bool lines = VimMode == "visual line";
            int firstStart = lines ? 0 : first == last ? Math.Min(_anchor, pos) : first == index ? pos : _anchor;
            int lastEnd = lines ? _fields[last].Model.Text.Length : first == last
                ? Math.Min(text.Length, Math.Max(_anchor, pos) + 1)
                : Math.Min(_fields[last].Model.Text.Length, (last == index ? pos : _anchor) + 1);
            char replacement = motion[1];
            Mode("normal");
            Remember();
            for (int i = last; i >= first; i--)
            {
                var f = _fields[i];
                var m = f.Model;
                int s = i == first ? firstStart : 0;
                int e = i == last ? lastEnd : m.Text.Length;
                if (e <= s) continue;
                var chars = m.Text.ToCharArray();
                bool changed = false;
                for (int k = s; k < e; k++)
                {
                    if (chars[k] == '\n' || m.At(k).Token != null) continue;
                    chars[k] = replacement;
                    changed = true;
                }
                if (!changed) continue;
                var updated = new string(chars);
                if (m.SplitsToken(updated)) continue;
                m.Change(updated, s);
                if (f.Box != null) f.Box.Text = m.Text;
                Commit(f, schedule: false);
            }
            Schedule();
            Move(first, firstStart);
            return;
        }
        if (motion == "J")
        {
            if (VisualMode)
            {
                var first = Math.Min(index, _anchorField);
                var last = Math.Max(index, _anchorField);
                Mode("normal");
                if (first == last)
                {
                    var next = text.IndexOf('\n', Math.Min(_anchor, pos));
                    if (next >= 0) ChangeText(field, next > 0 && text[next - 1] == '\r' ? next - 1 : next, next + 1, " ");
                }
                else if (CanMergeFields(first, last))
                {
                    int anchorEnd = HeadingAnchorEnd(_fields[first]);
                    var anchor = anchorEnd > _fields[first].End ? Markdown[_fields[first].End..anchorEnd] : "";
                    var parts = new List<string>(last - first + 1);
                    for (int i = first; i <= last; i++)
                    {
                        var part = _fields[i].Model.Serialize().ReplaceLineEndings(" ").Trim();
                        if (part.Length > 0) parts.Add(part);
                    }
                    Replace(_fields[first].Start, _fields[last].End, string.Join(" ", parts) + anchor, first, _fields[first].Model.Text.Length);
                }
                return;
            }
            var nextNl = text.IndexOf('\n', pos);
            if (nextNl >= 0) ChangeText(field, nextNl > 0 && text[nextNl - 1] == '\r' ? nextNl - 1 : nextNl, nextNl + 1, " ");
            else if (index + 1 < _fields.Count && !_fields[index + 1].Tail && CanMergeFields(index, index + 1))
            {
                int leftAnchorEnd = HeadingAnchorEnd(field);
                var anchor = leftAnchorEnd > field.End ? Markdown[field.End..leftAnchorEnd] : "";
                var rightText = _fields[index + 1].Model.Text.TrimStart();
                var space = text.Length > 0 && !char.IsWhiteSpace(text[^1]) && rightText.Length > 0 && !rightText.StartsWith(')') ? " " : "";
                if (anchor.Length == 0)
                    Replace(field.End, _fields[index + 1].Start, space, index, text.Length);
                else
                    Replace(field.End, _fields[index + 1].End, space + Markdown[_fields[index + 1].Start.._fields[index + 1].End] + anchor, index, text.Length);
            }
            return;
        }
        if (VisualMode && motion is "d" or "x" or "y" or "c" or "U" or "u" or "~")
        {
            var first = Math.Min(index, _anchorField);
            var last = Math.Max(index, _anchorField);
            int a = Math.Min(_anchor, pos), b = Math.Min(text.Length, Math.Max(_anchor, pos) + 1);
            var lines = VimMode == "visual line";
            if (!lines && first != last)
            {
                var start = new PointInText(first, first == index ? pos : _anchor);
                var finish = new PointInText(last, Math.Min(_fields[last].Model.Text.Length, (last == index ? pos : _anchor) + 1));
                var (selectedPlain, selectedMd) = CaptureMixedRange(start.Field, start.Offset, finish.Field, finish.Offset);
                Mode("normal");
                if (motion is "d" or "x" or "c" or "y")
                    Register(selectedPlain, false, markdown: selectedMd, multiBlock: true);
                if (motion == "y") { Move(first, start.Offset); return; }
                if (motion is "U" or "u" or "~")
                {
                    for (int i = first; i <= last; i++)
                        Apply(_fields[i], i == first ? start.Offset : 0, i == last ? finish.Offset : _fields[i].Model.Text.Length, motion);
                    Move(first, start.Offset);
                    return;
                }
                Select(start, finish);
                ReplaceRange("");
                if (motion == "c") BeginInsert(keys);
                return;
            }
            string repeat = lines ? "V" + new string('j', last - first) + motion : "v" + new string('l', Math.Max(0, b - a - 1)) + motion;
            Mode("normal");
            if (lines) Lines(first, last, motion);
            else Apply(field, a, b, motion);
            if (motion == "c") BeginInsert(repeat);
            else if (motion != "y" && !_replaying) _repeat = repeat;
            return;
        }
        if (op == "" && motion is "i" or "a" or "A" or "I" or "o" or "O")
        {
            if (motion is "o" or "O")
            {
                if (field.Kind == "codeBlock")
                {
                    int at = motion == "o" ? LineEnd(text, pos) : LineStart(text, pos);
                    if (motion == "o" && at > 0 && text[at - 1] == '\r') at--;
                    ChangeText(field, at, at, _nl);
                    if (motion == "o") box.CaretIndex = at + _nl.Length;
                    BeginInsert(keys);
                    return;
                }
                int boundary = motion == "o" ? text.Length : 0;
                if (SplitParagraph(field, boundary, boundary, motion == "O"))
                {
                    BeginInsert(keys);
                    return;
                }
                if (field.Kind is "cell" or "figure") OpenBeside(field, motion == "o");
                else if (motion == "o")
                {
                    var sep = ContinuationSeparator(field);
                    int endAt = HeadingAnchorEnd(field);
                    EmptyField(endAt, endAt, sep, "");
                }
                else
                {
                    var sep = ContinuationSeparator(field);
                    var prefix = sep.StartsWith(_nl + _nl, StringComparison.Ordinal) ? "" : sep[_nl.Length..];
                    var split = prefix.Length == 0 ? _nl + _nl : _nl;
                    int blockStart = field.Kind is "bulletList" or "numberedList" or "quote"
                        ? LineStart(Markdown, field.Start) : field.Block;
                    EmptyField(blockStart, blockStart, prefix, split);
                }
            }
            else box.CaretIndex = motion switch { "a" => Math.Min(text.Length, pos + 1), "A" => text.Length, "I" => 0, _ => pos };
            BeginInsert(keys);
            return;
        }
        if (motion == op || op != "" && motion is "G" or "gg" or "j" or "k")
        {
            if (field.Kind == "codeBlock" && motion == op)
            {
                int a = LineStart(text, pos), b = LineEnd(text, pos);
                Apply(field, a, Math.Min(text.Length, b + 1), op);
            }
            else
            {
                int to = motion switch { "G" => Last, "gg" => 0, "k" => index - count, "j" => index + count, _ => index + count - 1 };
                Lines(Math.Max(0, Math.Min(index, to)), Math.Min(Last, Math.Max(index, to)), op);
            }
            if (op == "c") BeginInsert(keys);
            else if (op == "d") _repeat = keys;
            return;
        }
        if (motion is "D" or "C" or "x" or "X" or "~" or "s" || motion.StartsWith('r'))
        {
            int a = motion == "X" ? Math.Max(0, pos - count) : pos;
            int b = motion switch { "X" => pos, "D" or "C" => LineEnd(text, pos), _ => Math.Min(text.Length, a + count) };
            if (motion.StartsWith('r')) ChangeText(field, a, b, new string(motion[1], b - a));
            else if (motion == "D" && pos == 0 && field.Kind == "paragraph") Lines(index, index, "d");
            else Apply(field, a, b, motion == "~" ? "~" : "d");
            if (motion is "s" or "C") BeginInsert(keys); else _repeat = keys;
            return;
        }
        if (motion.Length == 2 && motion[0] is 'i' or 'a')
        {
            var (a, b) = ObjectRange(text, pos, motion[1], motion[0] == 'a');
            if (b <= a) return;
            if (VisualMode) { _anchor = a; Move(index, b - 1); return; }
            Apply(field, a, b, op);
            if (op == "c") BeginInsert(keys); else if (op == "d") _repeat = keys;
            return;
        }
        int target = pos, destination = index;
        bool inclusive = false;
        if (motion is ";" or ",")
        {
            if (_lastFind == "") return;
            motion = token == ";" ? _lastFind : (char)(_lastFind[0] ^ 32) + _lastFind[1..];
        }
        switch (motion)
        {
            case "h": target -= count; break;
            case " ": case "l": target += count; break;
            case "{": case "-": destination = index - count; target = 0; break;
            case "}": case "+": destination = index + count; target = 0; break;
            case "_": destination = index + count - 1; target = 0; break;
            case "ge": case "gE":
                for (int n = 0; n < count; n++)
                {
                    target = WordMotion(text, target, motion == "ge" ? 'b' : 'B') - 1;
                    while (target > 0 && char.IsWhiteSpace(text[target])) target--;
                }
                inclusive = true;
                break;
            case "0": target = LineStart(text, pos); break;
            case "^": target = LineStart(text, pos); while (target < text.Length && text[target] == ' ') target++; break;
            case "$": target = LineEnd(text, pos) - 1; inclusive = true; break;
            case "gg": destination = count - 1; target = 0; break;
            case "G": destination = keys == "G" ? Last : count - 1; target = 0; break;
            case "j": case "k":
                int step = motion == "j" ? 1 : -1;
                var point = new PointInText(index, pos);
                for (int i = 0; i < count; i++) point = Vertical(point, step, ref _goalX, true);
                destination = point.Field;
                target = point.Offset;
                break;
            case "w": case "W": case "e": case "E": case "b": case "B":
                for (int i = 0; i < count; i++) target = WordMotion(text, target, motion[0]);
                inclusive = motion is "e" or "E";
                if (op == "c" && motion == "w") while (target > pos && char.IsWhiteSpace(text[target - 1])) target--;
                if (op == "" && target >= text.Length && index < Last) { destination++; target = 0; }
                break;
            case "f" or "t" or "F" or "T": return;
            default:
                if (motion.Length != 2 || !"fFtT".Contains(motion[0])) return;
                _lastFind = motion;
                var forward = char.IsLower(motion[0]);
                for (var i = 0; i < count; i++)
                {
                    target = forward ? text.IndexOf(motion[1], Math.Min(text.Length, target + 1)) :
                        target > 0 ? text.LastIndexOf(motion[1], target - 1) : -1;
                    if (target < 0) return;
                }
                if (motion[0] is 't' or 'T') target += forward ? -1 : 1;
                inclusive = forward;
                break;
        }
        if (op == "") Move(destination, target);
        else
        {
            target = Math.Clamp(target, 0, text.Length);
            Apply(field, Math.Min(pos, target), Math.Min(text.Length, Math.Max(pos, target) + (inclusive ? 1 : 0)), op);
            if (op == "c") BeginInsert(keys); else if (op == "d") _repeat = keys;
        }
    }

    private int Last => Math.Max(0, _fields.Count - (_fields[^1].Tail ? 2 : 1));
    private int BlockEnd(int index)
    {
        var offset = _fields[index].End;
        while (offset < Markdown.Length && Markdown[offset] is not ('\n' or '\r')) offset++;
        return offset;
    }

    private void BeginInsert(string keys)
    {
        _insertCommand = keys;
        _insertion = "";
        Mode("insert");
    }

    private void Move(int index, int position)
    {
        index = Math.Clamp(index, 0, Last);
        position = Math.Clamp(position, 0, Math.Max(0, _fields[index].Model.Text.Length - 1));
        Edit(index, position);
        _visualHead = position;
        var box = _fields[index].Box!;
        if (VisualMode)
        {
            var first = Math.Min(index, _anchorField);
            var last = Math.Max(index, _anchorField);
            int start = index == _anchorField ? Math.Min(_anchor, position) : first == index ? position : _anchor;
            int end = index == _anchorField ? Math.Max(_anchor, position) : last == index ? position : _anchor;
            for (int i = 0; i < _fields.Count; i++)
            {
                var item = _fields[i];
                item.VimHead = i == index ? position : null;
                if (i < first || i > last) ClearFieldSelection(item);
                else
                {
                    SetFieldSelection(item,
                        i == first && VimMode != "visual line" ? start : 0,
                        i == last && VimMode != "visual line" ? Math.Min(item.Model.Text.Length, end + 1) : item.Model.Text.Length);
                }
                if (item.Box != null)
                {
                    item.Box.VimHead = item.VimHead;
                    item.Box.InvalidateVisual();
                }
            }
        }
        else { ClearFieldSelection(_fields[index]); box.CaretIndex = position; }
    }

    private static int LineStart(string s, int p) => p <= 0 ? 0 : s.LastIndexOf('\n', Math.Min(s.Length, p) - 1) + 1;
    private static int LineEnd(string s, int p) => s.IndexOf('\n', p) is >= 0 and var end ? end : s.Length;
    private static int Category(char c, bool big) => char.IsWhiteSpace(c) ? 0 : big || char.IsLetterOrDigit(c) || c == '_' ? 1 : 2;
    internal static int WordMotion(string text, int p, char key)
    {
        var big = char.IsUpper(key);
        int At(int i) => i >= 0 && i < text.Length ? Category(text[i], big) : -1;
        switch (char.ToLowerInvariant(key))
        {
            case 'b':
                while (p > 0 && At(p - 1) == 0) p--;
                var back = At(p - 1);
                while (p > 0 && At(p - 1) == back) p--;
                break;
            case 'w':
                var group = At(p);
                while (p < text.Length && At(p) == group) p++;
                while (At(p) == 0) p++;
                break;
            case 'e':
                p = Math.Min(p + 1, text.Length);
                while (At(p) == 0) p++;
                while (p + 1 < text.Length && At(p) == At(p + 1)) p++;
                break;
        }
        return p;
    }

    private static (int, int) Word(string text, int pos, bool big)
    {
        if (pos >= text.Length) return (pos, pos);
        int a = pos, b = pos, category = Category(text[pos], big);
        while (a > 0 && Category(text[a - 1], big) == category) a--;
        while (b < text.Length && Category(text[b], big) == category) b++;
        return (a, b);
    }

    internal static (int, int) ObjectRange(string text, int pos, char key, bool around)
    {
        if (key == 'p') return (0, text.Length);
        if (key is 'w' or 'W')
        {
            var (a, b) = Word(text, pos, key == 'W');
            if (around)
            {
                int next = b;
                while (next < text.Length && char.IsWhiteSpace(text[next]) && text[next] is not ('\r' or '\n')) next++;
                if (next > b) b = next;
                else while (a > 0 && char.IsWhiteSpace(text[a - 1]) && text[a - 1] is not ('\r' or '\n')) a--;
            }
            return (a, b);
        }
        if (text.Length == 0) return default;
        pos = Math.Clamp(pos, 0, text.Length - 1);
        if (key is '"' or '\'' or '`')
        {
            int lineStart = LineStart(text, pos);
            int lineEnd = LineEnd(text, pos);
            var quotes = new List<int>();
            for (int i = lineStart; i < lineEnd; i++)
            {
                if (text[i] == key && (i == lineStart || text[i - 1] != '\\'))
                    quotes.Add(i);
            }
            for (int i = 0; i + 1 < quotes.Count; i += 2)
            {
                int q1 = quotes[i], q2 = quotes[i + 1];
                if (pos >= q1 && pos <= q2) return around ? (q1, q2 + 1) : (q1 + 1, q2);
            }
            for (int i = 0; i + 1 < quotes.Count; i += 2)
            {
                int q1 = quotes[i], q2 = quotes[i + 1];
                if (q1 > pos) return around ? (q1, q2 + 1) : (q1 + 1, q2);
            }
            return default;
        }
        var pair = key switch
        {
            '(' or ')' or 'b' => "()", '[' or ']' => "[]", '{' or '}' or 'B' => "{}",
            '<' or '>' => "<>", _ => new string(key, 2)
        };
        char open = pair[0], close = pair[1];
        if (open == close)
        {
            int f = text.LastIndexOf(open, pos);
            int l = f >= 0 ? text.IndexOf(close, Math.Max(pos, f + 1)) : -1;
            return f < 0 || l < 0 ? default : around ? (f, l + 1) : (f + 1, l);
        }
        int first = -1;
        if (text[pos] == open) first = pos;
        else
        {
            int depth = 0;
            for (int i = pos; i >= 0; i--)
            {
                char c = text[i];
                if (c == close && i != pos) depth++;
                else if (c == open)
                {
                    if (depth == 0) { first = i; break; }
                    depth--;
                }
            }
            if (first < 0)
            {
                int lineEnd = LineEnd(text, pos);
                for (int i = pos + 1; i < lineEnd; i++)
                    if (text[i] == open) { first = i; break; }
            }
        }
        if (first < 0) return default;
        int matchDepth = 0;
        for (int i = first + 1; i < text.Length; i++)
        {
            char c = text[i];
            if (c == open) matchDepth++;
            else if (c == close)
            {
                if (matchDepth == 0) return around ? (first, i + 1) : (first + 1, i);
                matchDepth--;
            }
        }
        return default;
    }

    private void ChangeText(Field f, int start, int end, string value, Mark[]? marks = null)
    {
        var model = f.Model;
        start = Math.Clamp(start, 0, model.Text.Length);
        end = Math.Clamp(end, start, model.Text.Length);
        if (start < model.Text.Length && char.IsLowSurrogate(model.Text[start])) start--;
        if (end < model.Text.Length && char.IsLowSurrogate(model.Text[end])) end++;
        var updated = model.Text[..start] + value + model.Text[end..];
        if (model.SplitsToken(updated)) return;
        Remember();
        model.Change(updated, start);
        if (marks != null) model.RestoreMarks(start, marks);
        f.CaretIndex = Math.Min(start, model.Text.Length);
        ClearFieldSelection(f);
        if (f.Box != null)
        {
            f.Box.Text = model.Text;
            f.Box.CaretIndex = f.CaretIndex;
        }
        Commit(f);
    }

    private (string Plain, string MarkdownSlice) CaptureMixedRange(int firstField, int firstOffset, int lastField, int lastOffset)
    {
        var a = _fields[firstField];
        var b = _fields[lastField];
        firstOffset = Math.Clamp(firstOffset, 0, a.Model.Text.Length);
        lastOffset = Math.Clamp(lastOffset, 0, b.Model.Text.Length);
        var plainParts = new List<string>(lastField - firstField + 1);
        for (int i = firstField; i <= lastField; i++)
        {
            var f = _fields[i];
            int s = i == firstField ? firstOffset : 0;
            int e = i == lastField ? lastOffset : f.Model.Text.Length;
            plainParts.Add(e > s ? f.Model.Text[s..e] : "");
        }
        var plain = string.Join(_nl, plainParts);
        string headMd = a.Kind == "figure" && firstOffset == 0
            ? Markdown[BlockRange(a).Start..a.End]
            : a.Kind == "codeBlock" ? a.Model.Text[firstOffset..] : a.Model.Serialize(firstOffset, cell: a.Kind == "cell");
        string middleMd = b.Start >= a.End ? Markdown[a.End..b.Start] : _nl + _nl;
        string tailMd = b.Kind == "figure" && lastOffset == b.Model.Text.Length
            ? Markdown[b.Start..BlockRange(b).End]
            : b.Kind == "codeBlock" ? b.Model.Text[..lastOffset] : b.Model.Serialize(0, lastOffset, cell: b.Kind == "cell");
        return (plain, headMd + middleMd + tailMd);
    }

    private void Register(string text, bool linewise, string? markdown = null, Mark[]? marks = null, bool multiBlock = false)
    {
        _register = text;
        _registerMarkdown = markdown;
        _registerMarks = marks;
        _linewise = linewise;
        _registerMultiBlock = multiBlock;
        _registerClipboard = (linewise ? text + _nl : text).ReplaceLineEndings(_nl);
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            _ = clipboard.SetTextAsync(_registerClipboard);
    }

    private void Apply(Field field, int start, int end, string op)
    {
        if (end <= start) return;
        var text = field.Model.Text[start..end];
        if (op is "d" or "c" or "y" or "x")
        {
            Mark[]? marks = null;
            bool hasTokens = false;
            string? md = null;
            if (field.Kind != "codeBlock")
            {
                marks = Enumerable.Range(start, end - start).Select(field.Model.At).ToArray();
                hasTokens = Array.Exists(marks, mark => mark.Token != null);
                md = field.Model.Serialize(start, end, cell: field.Kind == "cell");
            }
            Register(text, false, markdown: md, marks: hasTokens ? null : marks);
        }
        if (op == "y") { Move(_fields.IndexOf(field), start); return; }
        ChangeText(field, start, end, op switch
        {
            "U" => text.ToUpperInvariant(), "u" => text.ToLowerInvariant(),
            "~" => new string(text.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)).ToArray()),
            _ => ""
        });
    }

    private void Lines(int first, int last, string op)
    {
        if (first < 0 || first > last || last > Last) return;
        var field = _fields[first];
        if (first == last && field.Kind is "cell" or "codeBlock") { Apply(field, 0, field.Model.Text.Length, op); return; }
        if (first == last && field.Kind == "figure" && op == "c") { Apply(field, 0, field.Model.Text.Length, op); return; }
        int start = field.Kind is "cell" or "figure" or "codeBlock" or "callout"
            ? BlockRange(field).Start : field.Block;
        int end = _fields[last].Kind is "cell" or "figure" or "codeBlock" or "callout"
            ? BlockRange(_fields[last]).End : BlockEnd(last);
        if (start < 0 || end <= start) return;
        var slice = Markdown[start..end];
        Register(slice, true, markdown: slice, multiBlock: true);
        if (op == "y") { Move(first, 0); return; }
        if (op == "c") { EmptyField(start, end, "", ""); return; }
        if (op is "U" or "u" or "~")
        {
            for (int i = first; i <= last; i++) Apply(_fields[i], 0, _fields[i].Model.Text.Length, op);
            return;
        }
        if (last == Last && first > 0)
        {
            var prev = BlockEnd(first - 1);
            if (prev <= start && Markdown.AsSpan(prev, start - prev).Trim().IsEmpty) start = prev;
        }
        else while (end < Markdown.Length && Markdown[end] is '\n' or '\r') end++;
        Replace(start, end, "", Math.Min(first, Math.Max(0, Last - (last - first + 1))));
    }

    private void Prompt(string prefix)
    {
        if (_current == null) return;
        EnsureRealized(_current);
        if (_current.Box == null) return;
        var input = new TextBox { Name = "VimPrompt", MinWidth = 280, FontFamily = new FontFamily("Consolas"),
            Text = prefix, CaretIndex = 1 };
        var popup = new Flyout { Content = input, Placement = PlacementMode.BottomEdgeAlignedLeft };
        int historyIndex = _history.Count;
        input.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down)
            {
                historyIndex = Math.Clamp(historyIndex + (e.Key == Key.Up ? -1 : 1), 0, _history.Count);
                input.Text = historyIndex == _history.Count ? prefix : _history[historyIndex];
                input.CaretIndex = input.Text.Length;
            }
            else if (e.Key is Key.Enter or Key.Escape)
            {
                popup.Hide();
                FocusBlock();
                if (e.Key == Key.Enter && input.Text is { Length: > 1 } value) Ex(value);
            }
            else return;
            e.Handled = true;
        };
        popup.ShowAt(_current.Box);
        Dispatcher.UIThread.Post(() => input.Focus());
    }

    internal void Ex(string line)
    {
        if (line.Length < 2 || _current == null) return;
        _history.Add(line);
        var body = line[1..];
        if (line[0] is '/' or '?') { _search = body; _backward = line[0] == '?'; Search(_backward, 1); return; }
        if (int.TryParse(body, out var address)) { Move(address - 1, 0); return; }
        if (body is "w" or "write" or "wq") { Flush(); SaveRequested?.Invoke(); }
        if (body is "q" or "quit" or "wq") Shortcut?.Invoke("tab.close");
        if (body is "q" or "quit" or "wq" or "w" or "write") return;
        if (body is "noh" or "nohlsearch")
        {
            foreach (var f in _fields)
            {
                f.Matches.Clear();
                if (f.Box != null) { f.Box.Matches.Clear(); f.Box.InvalidateVisual(); }
            }
            return;
        }
        var match = VimSubstitutePattern().Match(body);
        if (!match.Success) { Message(Label("Not an editor command", "Orden desconocida") + ": " + body); return; }
        int first = _fields.IndexOf(_current), last = first;
        if (VisualMode) { last = Math.Max(first, _anchorField); first = Math.Min(first, _anchorField); Mode("normal"); }
        if (match.Groups[1].Value == "%") { first = 0; last = Last; }
        else if (match.Groups[1].Success)
        {
            var numbers = match.Groups[1].Value.Split(',');
            if (!int.TryParse(numbers[0], out first) || !int.TryParse(numbers[^1], out last)) return;
            first--; last--;
        }
        var flags = match.Groups[5].Value;
        try
        {
            var regex = new Regex(match.Groups[3].Value, flags.Contains('i') ? RegexOptions.IgnoreCase : RegexOptions.None, TimeSpan.FromMilliseconds(100));
            var replacement = VimBackrefPattern().Replace(match.Groups[4].Value, "$$$1");
            var changes = new List<(Field Field, int At, int End, string Text)>();
            for (int i = Math.Max(0, first); i <= Math.Min(last, Last); i++)
            {
                var f = _fields[i];
                foreach (Match m in regex.Matches(f.Model.Text))
                {
                    changes.Add((f, m.Index, m.Index + m.Length, m.Result(replacement)));
                    if (!flags.Contains('g')) break;
                }
            }
            if (changes.Count == 0) { Message(Label("Pattern not found", "Patrón no encontrado") + ": " + match.Groups[3].Value); return; }
            Remember();
            bool anyChanged = false;
            foreach (var (f, at, end, value) in changes.AsEnumerable().Reverse())
            {
                var model = f.Model;
                var updated = model.Text[..at] + value + model.Text[end..];
                if (model.SplitsToken(updated)) continue;
                model.Change(updated, at);
                if (f.Box != null) f.Box.Text = model.Text;
                Commit(f, schedule: false);
                anyChanged = true;
            }
            if (anyChanged) Schedule();
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException) { Message(ex.Message); }
    }

    private void Search(bool backwards, int count)
    {
        if (_current == null || _search == "") return;
        try
        {
            var pattern = new Regex(_search.Replace(@"\<", @"\b").Replace(@"\>", @"\b"),
                _search.Any(char.IsUpper) ? RegexOptions.None : RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
            var matches = new List<(int Field, int Offset)>();
            for (int i = 0; i <= Last; i++)
            {
                var field = _fields[i];
                field.Matches.Clear();
                field.Box?.Matches.Clear();
                foreach (Match m in pattern.Matches(field.Model.Text))
                {
                    matches.Add((i, m.Index));
                    field.Matches.Add((m.Index, m.Length));
                    field.Box?.Matches.Add((m.Index, m.Length));
                }
                field.Box?.InvalidateVisual();
            }
            if (matches.Count == 0) { Message(Label("Pattern not found", "Patrón no encontrado") + ": " + _search); return; }
            var here = (_fields.IndexOf(_current), _current.Box?.CaretIndex ?? _current.CaretIndex);
            var next = backwards ? matches.FindLastIndex(p => p.CompareTo(here) < 0) : matches.FindIndex(p => p.CompareTo(here) > 0);
            if (next < 0) next = backwards ? matches.Count - 1 : 0;
            var target = matches[(next + (backwards ? 1 - count : count - 1) % matches.Count + matches.Count) % matches.Count];
            if (_searchOperator != "" && target.Field == here.Item1)
                Apply(_current, Math.Min(here.Item2, target.Offset), Math.Max(here.Item2, target.Offset), _searchOperator);
            else Move(target.Field, target.Offset);
            _searchOperator = "";
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException) { Message(ex.Message); }
    }
}
