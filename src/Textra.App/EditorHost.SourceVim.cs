using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;

namespace Textra.App;

internal sealed partial class EditorHost
{
    private readonly Dictionary<char, string> _registers = [];
    private readonly Dictionary<char, int> _marks = [];
    private string _lastChange = "", _findChar = "", _pattern = "", _inserted = "";
    private bool _backwards, _repeating, _playing;
    private readonly Dictionary<char, List<string>> _macros = [];
    private char? _recording, _lastMacro;
    private int _insertStart, _head;
    private int? _vimGoalColumn;
    private readonly List<int> _jumps = [];
    private int _jumpIndex;
    private (string Mode, int Rows, int Columns)? _repeatSelection;

    private void RepeatSourceChange()
    {
        if (_repeatSelection is { } shape)
        {
            var editor = _source!;
            var doc = editor.Document;
            _sourceVim = shape.Mode;
            _visualAnchor = editor.CaretOffset;
            var start = doc.GetLocation(_visualAnchor);
            var end = doc.GetLineByNumber(Math.Min(doc.LineCount, start.Line + shape.Rows));
            int column = shape.Rows == 0 || shape.Mode == "visual block"
                ? start.Column - 1 + shape.Columns : shape.Columns;
            SelectSource(end.Offset + Math.Min(end.Length, column));
        }
        SourceStroke(_lastChange);
    }
    private (int First, int Last, int Column, bool Append)? _blockInsert;
    private readonly List<(int Delta, int Remove, string Text)> _insertEdits = [];
    private int _insertExit;
    private Regex? _searchHighlight;

    private void RememberJump(int offset)
    {
        if (_jumpIndex < _jumps.Count) _jumps.RemoveRange(_jumpIndex, _jumps.Count - _jumpIndex);
        if (_jumps.Count == 0 || _jumps[^1] != offset) _jumps.Add(offset);
        if (_jumps.Count > 100) _jumps.RemoveAt(0);
        _jumpIndex = _jumps.Count;
    }

    private void RecordInsert(object? sender, DocumentChangeEventArgs e)
    {
        if (_sourceVim == "insert" && !_repeating && !_settingSource)
            _insertEdits.Add((e.Offset - _insertStart, e.RemovalLength, e.InsertedText.Text));
    }

    private void HighlightSearch(bool show)
    {
        _searchHighlight = show && _pattern.Length > 0 ? new Regex(_pattern, RegexOptions.Multiline, TimeSpan.FromMilliseconds(30)) : null;
        _source!.TextArea.TextView.Redraw();
    }

    private void FinishBlock(TextDocument doc)
    {
        if (_blockInsert is not { } block) return;
        _blockInsert = null;
        if (_inserted.Length == 0 || _inserted.Contains('\n')) return;
        using (doc.RunUpdate())
            for (int n = Math.Min(block.Last, doc.LineCount); n > block.First; n--)
            {
                var row = doc.GetLineByNumber(n);
                if (block.Column > row.Length && !block.Append) continue;
                var column = Math.Min(row.Length, block.Column);
                if (column < row.Length && char.IsLowSurrogate(doc.GetCharAt(row.Offset + column))) column--;
                doc.Insert(row.Offset + column, new string(' ', block.Column - column) + _inserted);
            }
    }
    private bool Selecting => _sourceVim.StartsWith("visual", StringComparison.Ordinal);
    private string Newline => _source!.Document.GetLineByNumber(1).DelimiterLength == 2 ? "\r\n" : "\n";
    private static readonly Regex Sequence = new("""^(?:"(.))?([1-9]\d*)?(g[Uu~]|[dcy><])?([1-9]\d*)?(.*)$""", RegexOptions.Compiled);
    private static readonly Regex Substitute = new(@"^(%|\d+(?:,\d+)?)?s(.)(.*?)\2(.*?)(?:\2([gi]*))?$", RegexOptions.Compiled);

    private static int CharEnd(TextDocument doc, int p)
    {
        int len = doc.TextLength;
        if (p >= len) return len;
        return p + (p + 1 < len && char.IsHighSurrogate(doc.GetCharAt(p)) && char.IsLowSurrogate(doc.GetCharAt(p + 1)) ? 2 : 1);
    }

    // Window shortcuts run in the tunnel before the editor sees the event.
    internal bool OwnsVimGesture(KeyEventArgs e) =>
        InSource && _source!.IsKeyboardFocusWithin && _sourceVim is not ("" or "insert") &&
        e.KeyModifiers == KeyModifiers.Control && e.Key is Key.O or Key.I or Key.V or Key.R or Key.D or Key.U or Key.B or Key.F;

    private void SourceKey(object? sender, KeyEventArgs e)
    {
        if (_completion != null) return;
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Space)
        {
            CompleteSource(true);
            e.Handled = true;
            return;
        }
        if (_sourceVim == "") return;
        var ctrl = e.KeyModifiers == KeyModifiers.Control;
        string? key = e.Key switch
        {
            Key.Escape => "Esc",
            _ when ctrl && e.PhysicalKey == PhysicalKey.BracketLeft => "Esc",
            _ when _sourceVim == "insert" => null,
            Key.R when ctrl => "Redo",
            Key.O when ctrl => "Older",
            Key.I when ctrl => "Newer",
            Key.V when ctrl => "Block",
            Key.D or Key.U or Key.B or Key.F when ctrl => "Ctrl" + e.Key,
            _ when (e.KeyModifiers & ~KeyModifiers.Shift) != 0 && e.KeyModifiers != (KeyModifiers.Alt | KeyModifiers.Control) => null,
            Key.Space => " ",
            Key.Enter => "Enter",
            Key.Back => "Back",
            Key.Up => "k",
            Key.Down => "j",
            Key.Left => "h",
            Key.Right => "l",
            Key.Home => "0",
            Key.End => "$",
            Key.Delete => "x",
            >= Key.A and <= Key.Z => ((char)((e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 'A' : 'a') + (e.Key - Key.A))).ToString(),
            _ => e.KeySymbol
        };
        if (string.IsNullOrEmpty(key)) return;
        e.Handled = true;
        SourceStroke(key);
    }

    private void Normal(int position)
    {
        var editor = _source!;
        var doc = editor.Document;
        position = Math.Clamp(position, 0, doc.TextLength);
        var line = doc.GetLineByOffset(position);
        position = Math.Min(position, Math.Max(line.Offset, line.EndOffset - 1));
        if (position > 0 && position < doc.TextLength && char.IsLowSurrogate(doc.GetCharAt(position))) position--;
        _sourceVim = "normal";
        SyncSourceVimCaret();
        editor.Select(position, 0);
        editor.CaretOffset = position;
    }

    private void InsertAt(int at)
    {
        var editor = _source!;
        _sourceVim = "insert";
        _vimGoalColumn = null;
        SyncSourceVimCaret();
        editor.Select(at, 0);
        editor.CaretOffset = _insertStart = at;
        if (!_repeating)
        {
            _inserted = "";
            _insertEdits.Clear();
            _insertExit = 0;
        }
        else
        {
            var doc = editor.Document;
            foreach (var edit in _insertEdits)
            {
                int start = Math.Clamp(at + edit.Delta, 0, doc.TextLength);
                int end = Math.Min(start + edit.Remove, doc.TextLength);
                if (start < doc.TextLength && char.IsLowSurrogate(doc.GetCharAt(start))) start--;
                if (end < doc.TextLength && char.IsLowSurrogate(doc.GetCharAt(end))) end++;
                doc.Replace(start, end - start, edit.Text);
            }
            FinishBlock(doc);
            Normal(at + _insertExit);
        }
    }

    internal void SourceStroke(string key)
    {
        var editor = _source!;
        var doc = editor.Document;
        if (!_playing && _recording is { } recording)
        {
            if (key == "q" && _vimPending == "" && _sourceVim == "normal")
            {
                _recording = null;
                UpdateSourceStatus();
                return;
            }
            if (_sourceVim == "insert" && key == "Esc" && editor.CaretOffset >= _insertStart)
                _macros[recording].Add("Insert:" + doc.GetText(_insertStart, editor.CaretOffset - _insertStart));
            _macros[recording].Add(key);
        }
        int length = doc.TextLength;
        int pos = Math.Clamp(Selecting ? _head : editor.CaretOffset, 0, length);
        var line = doc.GetLineByOffset(pos);
        if (key == "Esc")
        {
            _sourceLeader = null;
            _vimPending = "";
            _vimGoalColumn = null;
            if (_sourceVim == "insert" && pos >= _insertStart)
            {
                _inserted = doc.GetText(_insertStart, pos - _insertStart);
                if (pos > line.Offset) pos--;
            }
            if (_sourceVim == "insert")
            {
                _insertExit = pos - _insertStart;
                _sourceVim = "normal";
                FinishBlock(doc);
            }
            Normal(pos);
            Publish(new { type = "leaderHints", prefix = "", visible = false });
            SourceCursor();
            return;
        }
        if (_vimPending.Length > 0 && _vimPending[0] is '/' or '?' or ':')
        {
            if (key == "Enter")
            {
                var command = _vimPending;
                _vimPending = "";
                try { CommandLine(command); SourceCursor(); }
                catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
                {
                    _sourceStatus.Text = ex.Message;
                }
                editor.TextArea.Caret.BringCaretToView();
                return;
            }
            _vimPending = key == "Back" ? _vimPending[..^1] : _vimPending + key;
            _sourceStatus.Text = _vimPending;
            _sourceStatus.IsVisible = _vimPending.Length > 0;
            return;
        }
        if (_lastOptions?.Leader is { } leader && (_sourceLeader != null || key == leader.Key && _vimPending == ""))
        {
            _sourceLeader = _sourceLeader == null ? "" : _sourceLeader + key;
            var binding = leader.Bindings.FirstOrDefault(b => b.Sequence == _sourceLeader);
            if (binding != null || !leader.Bindings.Any(b => b.Sequence.StartsWith(_sourceLeader, StringComparison.Ordinal))) _sourceLeader = null;
            Publish(new { type = "leaderHints", prefix = _sourceLeader ?? "", visible = leader.Hints && _sourceLeader != null });
            if (binding != null) Publish(new { type = "shortcut", id = binding.Id });
            return;
        }
        var token = _vimPending + key;
        _vimPending = "";
        if (token is ":" or "/" or "?")
        {
            _sourceStatus.Text = _vimPending = token;
            _sourceStatus.IsVisible = true;
            return;
        }
        var parts = Sequence.Match(token);
        char register = parts.Groups[1].Value.FirstOrDefault();
        int Count(int i) => parts.Groups[i].Success ? int.TryParse(parts.Groups[i].Value, out int n) ? Math.Min(n, 10000) : 10000 : 1;
        int count = Math.Min(10000, Count(2) * Count(4));
        string op = parts.Groups[3].Value, motion = parts.Groups[5].Value;
        if (Selecting && op != "" && motion == "") { motion = op; op = ""; }
        if (motion is "" or "q" or "@" or "g" or "z" or "f" or "F" or "t" or "T" or "r" or "[" or "]" or "m" or "'" or "\u0060" or "\"" ||
            (op != "" || Selecting) && motion is "a" or "i")
        {
            _vimPending = token;
            return;
        }

        if (motion is not ("j" or "k" or "CtrlU" or "CtrlD" or "CtrlB" or "CtrlF"))
            _vimGoalColumn = null;

        string? cachedText = null;
        string FullText() => cachedText ??= doc.Text;
        int End(int p) => CharEnd(doc, p);
        DocumentLine Line(int n) => doc.GetLineByNumber(Math.Clamp(n, 1, doc.LineCount));
        int Indent(DocumentLine l)
        {
            int o = l.Offset, end = l.EndOffset;
            while (o < end && char.IsWhiteSpace(doc.GetCharAt(o))) o++;
            return o;
        }
        void StoreYank(string value, string operation, bool lines)
        {
            if (register == '_') return;
            if (register != '\0')
                _registers[char.ToLowerInvariant(register)] = (char.IsUpper(register) ? _registers.GetValueOrDefault(char.ToLowerInvariant(register)) : "") + value;
            _yank = value;
            if (operation == "y") _registers['0'] = value;
            else if (lines || value.Contains('\n'))
            {
                for (char j = '9'; j > '1'; j--) _registers[j] = _registers.GetValueOrDefault((char)(j - 1), "");
                _registers['1'] = value;
            }
            else _registers['-'] = value;
            if (TopLevel.GetTopLevel(editor)?.Clipboard is { } clipboard) _ = clipboard.SetTextAsync(value);
        }
        (string Mode, int Rows, int Columns)? shape = null;
        if (Selecting)
        {
            var a = doc.GetLocation(Math.Clamp(_visualAnchor,0,length));
            var b = doc.GetLocation(pos);
            int rows = Math.Abs(a.Line-b.Line);
            shape = (_sourceVim, rows, rows==0 || _sourceVim=="visual block"
                ? Math.Abs(a.Column-b.Column) : (a.Line>b.Line?a:b).Column-1);
        }
        void Change()
        {
            if (_repeating) return;
            _lastChange = token;
            _repeatSelection = shape;
        }
        void Apply(int from, int to, string operation, bool lines = false, bool recordRegister = true)
        {
            int docLen = doc.TextLength;
            from = Math.Clamp(from, 0, docLen);
            to = Math.Clamp(to, from, docLen);
            if (from > 0 && from < docLen && char.IsLowSurrogate(doc.GetCharAt(from))) from--;
            if (to < docLen && char.IsLowSurrogate(doc.GetCharAt(to))) to++;
            string original = doc.GetText(from, to - from);
            if (operation is "y" or "d" or "c")
            {
                if (recordRegister)
                {
                    var value = lines && !original.EndsWith('\n') ? original + Newline : original;
                    StoreYank(value, operation, lines);
                }
                if (operation == "y") { Normal(from); return; }
            }
            Change();
            if (lines && operation == "d" && from > 0 && to == docLen && !original.EndsWith('\n'))
                from = doc.GetLineByOffset(from).PreviousLine!.EndOffset;
            string replacement = operation switch
            {
                "U" or "gU" => original.ToUpperInvariant(),
                "u" or "gu" => original.ToLowerInvariant(),
                "~" or "g~" => new string(original.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)).ToArray()),
                ">" => Regex.Replace(original, @"(?m)^(?=.)", "    "),
                "<" => Regex.Replace(original, @"(?m)^(?: {1,4}|\t)", ""),
                "c" when lines && original.EndsWith('\n') => Newline,
                _ => ""
            };
            doc.Replace(from, to - from, replacement);
            cachedText = null;
            if (operation == "c") InsertAt(from);
            else Normal(operation == "~" ? to : from);
        }
        void Lines(int target, string operation)
        {
            var a = Line(Math.Min(target, line.LineNumber));
            var b = Line(Math.Max(target, line.LineNumber));
            Apply(a.Offset, b.Offset + b.TotalLength, operation, true);
        }

        if (_sourceVim == "visual block" && motion is "I" or "A")
        {
            var a = doc.GetLocation(_visualAnchor);
            var b = doc.GetLocation(pos);
            bool append = motion == "A";
            int first = Math.Min(a.Line, b.Line);
            int column = append ? Math.Max(a.Column, b.Column) : Math.Min(a.Column, b.Column) - 1;
            var row = Line(first);
            if (column > row.Length && append) doc.Insert(row.EndOffset, new string(' ', column - row.Length));
            Change();
            _blockInsert = (first, Math.Max(a.Line, b.Line), column, append);
            InsertAt(row.Offset + Math.Min(row.Length, column));
            SourceCursor();
            return;
        }
        if (Selecting && motion == "o")
        {
            (_visualAnchor, pos) = (pos, _visualAnchor);
            SelectSource(pos);
            editor.TextArea.Caret.BringCaretToView();
            SourceCursor();
            return;
        }
        if (Selecting && motion.Length == 2 && motion[0] == 'r')
        {
            char rep = motion[1];
            Change();
            var ranges = _sourceVim == "visual block"
                ? editor.TextArea.Selection.Segments.OrderByDescending(s => s.StartOffset).Select(s => (s.StartOffset, s.EndOffset)).ToArray()
                : [(editor.SelectionStart, editor.SelectionStart + editor.SelectionLength)];
            int firstStart = ranges.Length > 0 ? ranges[^1].Item1 : pos;
            using (doc.RunUpdate())
            {
                foreach (var (s, eOffset) in ranges)
                {
                    if (eOffset <= s) continue;
                    var chars = doc.GetText(s, eOffset - s).ToCharArray();
                    for (int k = 0; k < chars.Length; k++)
                        if (chars[k] is not ('\r' or '\n')) chars[k] = rep;
                    doc.Replace(s, eOffset - s, new string(chars));
                }
            }
            Normal(firstStart);
            editor.TextArea.Caret.BringCaretToView();
            SourceCursor();
            return;
        }
        if (Selecting && motion == "J")
        {
            Change();
            int firstLine = Math.Min(line.LineNumber, doc.GetLineByOffset(Math.Clamp(_visualAnchor, 0, length)).LineNumber);
            int lastLine = Math.Max(line.LineNumber, doc.GetLineByOffset(Math.Clamp(_visualAnchor, 0, length)).LineNumber);
            if (firstLine == lastLine) lastLine = Math.Min(doc.LineCount, firstLine + 1);
            var a = Line(firstLine);
            var b = Line(lastLine);
            string slice = doc.GetText(a.Offset, b.EndOffset - a.Offset);
            doc.Replace(a.Offset, b.EndOffset - a.Offset, Regex.Replace(slice, @"\r?\n[ \t]*", " "));
            Normal(a.Offset);
            editor.TextArea.Caret.BringCaretToView();
            SourceCursor();
            return;
        }
        if (Selecting && motion is "s" or "S" or "C" or "D" or "Y" or "X" or "R")
            motion = motion switch { "X" or "D" => "d", "Y" => "y", _ => "c" };

        if (Selecting && motion is "d" or "x" or "c" or "y" or "U" or "u" or "~" or ">" or "<")
        {
            string action = motion == "x" ? "d" : motion;
            if (_sourceVim == "visual line" || action is ">" or "<") Lines(doc.GetLineByOffset(Math.Clamp(_visualAnchor, 0, length)).LineNumber, action);
            else if (_sourceVim == "visual block")
            {
                var ranges = editor.TextArea.Selection.Segments.ToArray();
                var block = string.Join(Newline, ranges.Select(s => doc.GetText(s)));
                if (action is "d" or "y" or "c") StoreYank(block, action, false);
                if (action == "y")
                {
                    Normal(ranges.Length > 0 ? ranges[0].StartOffset : pos);
                }
                else
                {
                    using (doc.RunUpdate())
                        for (int k = ranges.Length - 1; k >= 0; k--)
                            Apply(ranges[k].StartOffset, ranges[k].EndOffset, action == "c" ? "d" : action, recordRegister: false);
                    int targetOffset = ranges.Length > 0 ? ranges[0].StartOffset : pos;
                    if (action == "c")
                    {
                        var start = doc.GetLocation(targetOffset);
                        _blockInsert = (start.Line,start.Line+ranges.Length-1,start.Column-1,false);
                        InsertAt(targetOffset);
                    }
                    else Normal(targetOffset);
                }
            }
            else Apply(Math.Min(_visualAnchor, pos), End(Math.Max(_visualAnchor, pos)), action);
        }
        else if (op != "" && motion == op[^1..]) Lines(line.LineNumber + count - 1, op);
        else if (op == "" && motion is "p" or "P") { Change(); PasteSource(register, count, motion == "P"); return; }
        else if (motion is "v" or "V" or "Block")
        {
            var mode = motion == "v" ? "visual" : motion == "V" ? "visual line" : "visual block";
            if (_sourceVim == mode) Normal(pos);
            else { if (!Selecting) _visualAnchor = pos; _sourceVim = mode; SyncSourceVimCaret(); SelectSource(pos); }
        }
        else if (motion.Length == 2 && motion[0] is 'a' or 'i' && (op != "" || Selecting))
        {
            int a, b;
            if (motion[1] == 'p')
            {
                var first = line; var last = line;
                while (first.PreviousLine is { Length: > 0 } prev) first = prev;
                while (last.NextLine is { Length: > 0 } next) last = next;
                a = first.Offset; b = last.EndOffset;
                if (motion[0] == 'a') b = last.NextLine?.EndOffset ?? b;
            }
            else (a, b) = NativeVisualEditor.ObjectRange(FullText(), pos, motion[1], motion[0] == 'a');
            if (b <= a) return;
            if (Selecting) { _visualAnchor = a; SelectSource(b - 1); }
            else Apply(a, b, op);
        }
        else switch (motion)
            {
                case var macro when macro.Length == 2 && macro[0] == 'q' && !_playing:
                    _recording = macro[1];
                    _macros[macro[1]] = [];
                    _sourceStatus.Text = "● @" + macro[1];
                    _sourceStatus.IsVisible = true;
                    return;
                case var macro when macro.Length == 2 && macro[0] == '@' && !_playing:
                    var name = macro[1] == '@' ? _lastMacro : macro[1];
                    if (name == null || !_macros.TryGetValue(name.Value, out var strokes)) return;
                    _lastMacro = name;
                    _playing = true;
                    try
                    {
                        using (doc.RunUpdate())
                            for (int i = 0; i < count; i++)
                                foreach (var stroke in strokes)
                                    if (stroke.StartsWith("Insert:", StringComparison.Ordinal)) editor.SelectedText = stroke[7..];
                                    else SourceStroke(stroke);
                    }
                    finally { _playing = false; }
                    break;
                case "." when !_repeating && _lastChange != "":
                    _repeating = true;
                    try { using (doc.RunUpdate()) for (int i = 0; i < count; i++) RepeatSourceChange(); }
                    finally { _repeating = false; }
                    break;
                case "gt":
                case "gT":
                case "[d":
                case "]d":
                    Publish(new { type = "shortcut", id = motion switch { "gt" => "tab.next", "gT" => "tab.previous", "[d" => "problem.previous", _ => "problem.next" } });
                    return;
                case "Older":
                case "Newer":
                    if (_jumps.Count == 0) return;
                    if (_jumpIndex == _jumps.Count)
                    {
                        if (motion == "Newer") return;
                        _jumps.Add(pos);
                    }
                    _jumpIndex = Math.Clamp(_jumpIndex + (motion == "Older" ? -count : count), 0, _jumps.Count - 1);
                    Normal(_jumps[_jumpIndex]);
                    break;
                case "K": SourceFix(); return;
                case "zz":
                case "zt":
                case "zb":
                    ScrollCursor(motion);
                    return;
                case "u":
                case "Redo":
                    for (int i = 0; i < count; i++) { if (motion == "u") editor.Undo(); else editor.Redo(); }
                    Normal(editor.CaretOffset); break;
                case "i":
                case "I":
                case "a":
                case "A":
                    Change(); InsertAt(motion switch { "I" => Indent(line), "A" => line.EndOffset, "a" => Math.Min(End(pos), line.EndOffset), _ => pos }); break;
                case "o":
                case "O":
                    Change();
                    int at = motion == "o" ? line.EndOffset : line.Offset;
                    string nl = Newline;
                    doc.Insert(at, nl);
                    InsertAt(at + (motion == "o" ? nl.Length : 0)); break;
                case "J":
                    Change();
                    var last = Line(line.LineNumber + Math.Max(2, count) - 1);
                    string joinSlice = doc.GetText(line.Offset, last.EndOffset - line.Offset);
                    doc.Replace(line.Offset, last.EndOffset - line.Offset, Regex.Replace(joinSlice, @"\r?\n[ \t]*", " "));
                    Normal(pos); break;
                case "D": case "C": Apply(pos, Line(line.LineNumber + count - 1).EndOffset, motion == "C" ? "c" : "d"); break;
                case "S": case "Y": Lines(line.LineNumber + count - 1, motion == "S" ? "c" : "y"); break;
                case "X": Apply(Math.Max(line.Offset, pos - count), pos, "d"); break;
                case "x":
                case "s":
                case "~":
                    int end = pos;
                    for (int i = 0; i < count && end < line.EndOffset; i++) end = End(end);
                    Apply(pos, end, motion == "x" ? "d" : motion == "s" ? "c" : "~"); break;
                case var r when r.Length == 2 && r[0] == 'r':
                    if (pos + count > line.EndOffset) return;
                    Change(); int stop = pos;
                    for (int i = 0; i < count && stop < line.EndOffset; i++) stop = End(stop);
                    doc.Replace(pos, stop - pos, new string(r[1], count)); Normal(pos + count - 1); break;
                case var mark when mark.Length == 2 && mark[0] == 'm': _marks[mark[1]] = pos; break;
                default:
                    int dest = pos;
                    bool inclusive = false, vertical = false;
                    for (int i = 0; i < count; i++)
                    {
                        int prior = dest;
                        switch (motion)
                        {
                            case "h": case "Back": dest = Math.Max(line.Offset, dest - 1); break;
                            case "l": case " ": dest = Math.Min(line.EndOffset, End(dest)); break;
                            case "w":
                            case "W":
                            case "b":
                            case "B":
                            case "e":
                            case "E":
                                {
                                    string text = FullText();
                                    char kind = motion[0];
                                    if (op == "c" && kind is 'w' or 'W' && dest < length && !char.IsWhiteSpace(text[dest]))
                                    {
                                        int tail = NativeVisualEditor.ObjectRange(text, dest, kind, false).Item2;
                                        dest = tail - 1; inclusive = true;
                                        if (i + 1 < count) dest = NativeVisualEditor.WordMotion(text, dest, kind);
                                    }
                                    else
                                    {
                                        dest = NativeVisualEditor.WordMotion(text, dest, kind);
                                        inclusive = kind is 'e' or 'E';
                                        if (op is "d" or "c" && kind is 'w' or 'W' && dest > line.EndOffset && pos < line.EndOffset)
                                        {
                                            dest = line.EndOffset;
                                            i = count;
                                        }
                                    }
                                    break;
                                }
                            case "ge":
                            case "gE":
                                {
                                    string text = FullText();
                                    dest = NativeVisualEditor.WordMotion(text, dest, motion == "ge" ? 'b' : 'B') - 1;
                                    while (dest > 0 && char.IsWhiteSpace(text[dest])) dest--;
                                    dest = Math.Max(0, dest);
                                    inclusive = true;
                                    break;
                                }
                            case "j":
                            case "k":
                            case "Enter":
                            case "+":
                            case "-":
                            case "CtrlU":
                            case "CtrlD":
                            case "CtrlB":
                            case "CtrlF":
                                {
                                    int delta = motion.StartsWith("Ctrl", StringComparison.Ordinal)
                                        ? Math.Max(1, (int)(editor.ViewportHeight / Math.Max(1, editor.FontSize) / (motion is "CtrlD" or "CtrlU" ? 3 : 1.5)))
                                        : 1;
                                    var target = Line(line.LineNumber + count * delta * (motion is "k" or "-" or "CtrlU" or "CtrlB" ? -1 : 1));
                                    if (motion is "+" or "-" or "Enter")
                                    {
                                        dest = Indent(target);
                                    }
                                    else
                                    {
                                        int col = _vimGoalColumn ?? (pos - line.Offset);
                                        _vimGoalColumn = col;
                                        dest = Math.Min(target.EndOffset, target.Offset + col);
                                    }
                                    vertical = true;
                                    i = count;
                                    break;
                                }
                            case "H":
                            case "M":
                            case "L":
                                {
                                    var view = editor.TextArea.TextView;
                                    int topLine = view.VisualLinesValid && view.VisualLines.Count > 0
                                        ? view.VisualLines[0].FirstDocumentLine.LineNumber : 1;
                                    int botLine = view.VisualLinesValid && view.VisualLines.Count > 0
                                        ? view.VisualLines[^1].LastDocumentLine.LineNumber : doc.LineCount;
                                    int targetLine = motion switch
                                    {
                                        "H" => Math.Min(botLine, topLine + count - 1),
                                        "L" => Math.Max(topLine, botLine - count + 1),
                                        _ => (topLine + botLine) / 2
                                    };
                                    dest = Indent(Line(targetLine));
                                    vertical = true;
                                    i = count;
                                    break;
                                }
                            case "%":
                                {
                                    const string brackets = "()[]{}";
                                    int bracket = dest;
                                    while (bracket < line.EndOffset && !brackets.Contains(doc.GetCharAt(bracket))) bracket++;
                                    if (bracket >= line.EndOffset) return;
                                    char open = doc.GetCharAt(bracket);
                                    int index = brackets.IndexOf(open), direction = index % 2 == 0 ? 1 : -1, depth = 1;
                                    char close = brackets[index + direction];
                                    dest = bracket;
                                    while (depth > 0)
                                    {
                                        dest += direction;
                                        if (dest < 0 || dest >= length) return;
                                        char c = doc.GetCharAt(dest);
                                        if (c == open) depth++;
                                        else if (c == close) depth--;
                                    }
                                    inclusive = true; i = count; break;
                                }
                            case "{":
                            case "}":
                                int deltaLine = motion == "}" ? 1 : -1;
                                var paragraph = doc.GetLineByOffset(dest);
                                do
                                {
                                    var neighbor = deltaLine > 0 ? paragraph.NextLine : paragraph.PreviousLine;
                                    if (neighbor == null) { dest = deltaLine > 0 ? length : 0; break; }
                                    paragraph = neighbor;
                                    dest = paragraph.Offset;
                                } while (paragraph.Length > 0);
                                break;
                            case "0": dest = line.Offset; break;
                            case "^": dest = Indent(line); break;
                            case "$": dest = Math.Max(line.Offset, line.EndOffset - 1); inclusive = true; break;
                            case "g_":
                                {
                                    int endIdx = line.EndOffset - 1;
                                    while (endIdx > line.Offset && char.IsWhiteSpace(doc.GetCharAt(endIdx))) endIdx--;
                                    dest = Math.Max(line.Offset, endIdx);
                                    inclusive = true;
                                    break;
                                }
                            case "gg": case "G": dest = Indent(Line(parts.Groups[2].Success ? count : motion == "gg" ? 1 : doc.LineCount)); vertical = true; i = count; break;
                            case "n":
                            case "N":
                            case "*":
                            case "#":
                                {
                                    string text = FullText();
                                    if (motion is "*" or "#")
                                    {
                                        var (a, b) = NativeVisualEditor.ObjectRange(text, pos, 'w', false);
                                        _pattern = @"\b" + Regex.Escape(text[a..b]) + @"\b"; _backwards = motion == "#";
                                    }
                                    try { dest = SearchSource(text, dest, _backwards ^ motion == "N"); }
                                    catch (RegexMatchTimeoutException) { return; }
                                    break;
                                }
                            case var m when m.Length == 2 && m[0] is '\'' or '\u0060':
                                if (!_marks.TryGetValue(m[1], out dest)) return;
                                dest = Math.Min(length, dest);
                                if (m[0] == '\'') dest = Indent(doc.GetLineByOffset(dest));
                                break;
                            case var f when (f.Length == 2 && f[0] is 't' or 'T' or 'f' or 'F') || f is ";" or ",":
                                if (f.Length == 2) _findChar = f;
                                if (_findChar.Length != 2) return;
                                bool reverse = char.IsUpper(_findChar[0]) ^ f == ",";
                                bool till = char.ToLowerInvariant(_findChar[0]) == 't';
                                int step = reverse ? -1 : 1;
                                dest += step;
                                if (till && f.Length == 1) dest += step;
                                while (dest >= line.Offset && dest < line.EndOffset && doc.GetCharAt(dest) != _findChar[1]) dest += step;
                                if (dest < line.Offset || dest >= line.EndOffset) return;
                                if (till) dest -= step;
                                inclusive = !reverse; break;
                            default: return;
                        }
                        if (dest == prior) break;
                    }
                    if (op == "" && dest != pos && motion is "G" or "gg" or "%" or "n" or "N" or "*" or "#" or "{" or "}") RememberJump(pos);
                    if (motion is "n" or "N" or "*" or "#") HighlightSearch(true);
                    if (Selecting) SelectSource(dest);
                    else if (op == "") Normal(dest);
                    else if (vertical || op is ">" or "<") Lines(doc.GetLineByOffset(dest).LineNumber, op);
                    else Apply(Math.Min(pos, dest), inclusive ? End(Math.Max(pos, dest)) : Math.Max(pos, dest), op);
                    break;
            }
        editor.TextArea.Caret.BringCaretToView();
        SourceCursor();
    }

    private void ScrollCursor(string mode)
    {
        var editor = _source!;
        var view = editor.TextArea.TextView;
        view.EnsureVisualLines();
        double lineTop = view.GetVisualTopByDocumentLine(editor.TextArea.Caret.Line);
        double lineHeight = view.DefaultLineHeight;
        double target = mode switch
        {
            "zt" => lineTop,
            "zb" => lineTop + lineHeight - editor.ViewportHeight,
            _ => lineTop - (editor.ViewportHeight - lineHeight) / 2
        };
        editor.ScrollToVerticalOffset(Math.Max(0, target));
    }

    private void SelectSource(int dest)
    {
        var e = _source!;
        var doc = e.Document;
        _head = Math.Clamp(dest, 0, doc.TextLength);
        _visualAnchor = Math.Min(_visualAnchor, doc.TextLength);
        int a = Math.Min(_head, _visualAnchor), b = Math.Max(_head, _visualAnchor);
        int after = b < doc.TextLength ? CharEnd(doc, b) : b;
        var area = e.TextArea;
        if (_sourceVim == "visual line")
        {
            a = doc.GetLineByOffset(a).Offset;
            var end = doc.GetLineByOffset(b);
            after = end.Offset + end.TotalLength;
        }
        area.Caret.Offset = _head;
        if (_sourceVim == "visual block")
        {
            var start = doc.GetLocation(_visualAnchor);
            var stop = doc.GetLocation(_head);
            area.Selection = new RectangleSelection(area,
                new AvaloniaEdit.TextViewPosition(start.Line, start.Column + (start.Column > stop.Column ? 1 : 0)),
                new AvaloniaEdit.TextViewPosition(stop.Line, stop.Column + (start.Column <= stop.Column ? 1 : 0)));
        }
        else area.Selection = Selection.Create(area, a, after);
    }

    private async void PasteSource(char register, int count, bool before)
    {
        var e = _source!;
        var doc = e.Document;
        var version = doc.Version;
        int pos = e.CaretOffset;
        var selection = e.TextArea.Selection;
        var value = _registers.GetValueOrDefault(register);
        if (register is '\0' or '"' or '+' or '*')
        {
            value = _yank;
            if (!_repeating)
            {
                try
                {
                    if (TopLevel.GetTopLevel(e)?.Clipboard is { } clip) value = await clip.TryGetTextAsync() ?? value;
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
            }
        }
        if (!InSource || doc != e.Document || version != doc.Version || pos != e.CaretOffset || selection != e.TextArea.Selection ||
            _sourceVim is "" or "insert" || string.IsNullOrEmpty(value)) return;
        value = value.ReplaceLineEndings(Newline);
        if ((long)value.Length * count > 64 * 1024 * 1024) return;
        value = string.Concat(Enumerable.Repeat(value, count));
        var line = doc.GetLineByOffset(pos);
        bool lines = value.EndsWith('\n');
        if (Selecting)
        {
            string replaced = e.SelectedText;
            if (register != '_' && replaced.Length > 0)
            {
                _yank = replaced;
                if (TopLevel.GetTopLevel(e)?.Clipboard is { } clipboard) _ = clipboard.SetTextAsync(replaced);
            }
            pos = e.SelectionStart;
            e.SelectedText = value;
        }
        else if (lines)
        {
            pos = before ? line.Offset : line.Offset + line.TotalLength;
            if (!before && line.DelimiterLength == 0)
            {
                doc.Insert(pos, Newline + value[..^Newline.Length]);
                pos += Newline.Length;
            }
            else doc.Insert(pos, value);
        }
        else
        {
            if (!before && pos < line.EndOffset) pos = CharEnd(doc, pos);
            doc.Insert(pos, value);
        }
        Normal(lines ? pos : pos + value.Length - 1);
        e.TextArea.Caret.BringCaretToView();
        SourceCursor();
    }

    private int SearchSource(string text, int pos, bool backwards)
    {
        if (_pattern == "") return pos;
        var regex = new Regex(_pattern, RegexOptions.Multiline | (backwards ? RegexOptions.RightToLeft : RegexOptions.None), TimeSpan.FromMilliseconds(150));
        var match = regex.Match(text, backwards ? pos : Math.Min(text.Length, pos + 1));
        if (!match.Success) match = regex.Match(text);
        return match.Success ? match.Index : pos;
    }

    private void CommandLine(string command)
    {
        var e = _source!;
        var doc = e.Document;
        var body = command[1..].Trim();
        if (command[0] != ':')
        {
            if (body.Length > 0)
            {
                _ = new Regex(body);
                _pattern = body;
            }
            _backwards = command[0] == '?';
            int to = SearchSource(e.Text, e.CaretOffset, _backwards);
            HighlightSearch(true);
            if (to != e.CaretOffset) RememberJump(e.CaretOffset);
            if (Selecting) SelectSource(to); else Normal(to);
            return;
        }
        if (body is "w" or "write" or "wq" or "wq!" or "x") { FlushSource(); Publish(new { type = "save" }); }
        if (body is "q" or "quit" or "q!" or "wq" or "wq!" or "x") { Publish(new { type = "shortcut", id = "tab.close" }); return; }
        if (body is "w" or "write") return;
        if (body is "noh" or "nohlsearch") { HighlightSearch(false); return; }
        if (body is "vs" or "vsplit" or "sp" or "split")
        {
            Publish(new { type = "shortcut", id = body.StartsWith('v') ? "editor.splitRight" : "editor.splitDown" });
            return;
        }
        if (int.TryParse(body, out int number)) { SourceLine(Math.Clamp(number, 1, doc.LineCount) - 1); return; }
        var match = Substitute.Match(body);
        if (!match.Success) return;
        var range = match.Groups[1].Value;
        int first = e.TextArea.Caret.Line, last = first;
        if (Selecting)
        {
            first = doc.GetLineByOffset(e.SelectionStart).LineNumber;
            last = doc.GetLineByOffset(e.SelectionStart + Math.Max(0, e.SelectionLength - 1)).LineNumber;
        }
        if (range == "%") { first = 1; last = doc.LineCount; }
        else if (range != "")
        {
            var bounds = range.Split(',');
            if (!int.TryParse(bounds[0], out first) || !int.TryParse(bounds[^1], out last) || first < 1 || last > doc.LineCount || first > last) return;
        }
        var flags = match.Groups[5].Value;
        var regex = new Regex(match.Groups[3].Value, flags.Contains('i') ? RegexOptions.IgnoreCase : RegexOptions.None, TimeSpan.FromMilliseconds(150));
        var replacement = Regex.Replace(match.Groups[4].Value, @"\\(\d)", m => "$" + m.Groups[1].Value);
        var changes = new List<(DocumentLine line, string value)>();
        for (int i = last; i >= first; i--)
        {
            var line = doc.GetLineByNumber(i);
            var text = doc.GetText(line);
            var next = regex.Replace(text, replacement, flags.Contains('g') ? -1 : 1);
            if (next != text) changes.Add((line, next));
        }
        using (doc.RunUpdate())
            foreach (var (line, value) in changes) doc.Replace(line.Offset, line.Length, value);
        Normal(doc.GetLineByNumber(first).Offset);
    }

    private void SourceFix()
    {
        var data = _updates.GetValueOrDefault("problems");
        if (data.ValueKind != System.Text.Json.JsonValueKind.Array && !_loaded.TryGetProperty("problems", out data)) return;
        if (data.ValueKind != System.Text.Json.JsonValueKind.Array) return;
        var menu = new ContextMenu();
        for (int i = 0; i < data.GetArrayLength(); i++)
        {
            var issue = data[i];
            if (issue.GetProperty("line").GetInt32() != _line || !issue.TryGetProperty("fixes", out var fixes) || fixes.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
            int problem = i;
            foreach (var f in fixes.EnumerateArray())
            {
                var id = f.GetProperty("id").GetString();
                var item = new MenuItem { Header = f.GetProperty("name").GetString() };
                item.Click += (_, _) => Publish(new { type = "fix", problem, fix = id });
                menu.Items.Add(item);
            }
        }
        if (menu.Items.Count > 0) menu.Open(_source!);
    }
}
