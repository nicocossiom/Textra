using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.TextMate;
using Textra.Engine;
using TextMateSharp.Grammars;

namespace Textra.App;

internal sealed partial class EditorHost
{
    [GeneratedRegex(@"^\s*(?:`{3,}|~{3,})([\w.+#-]*)$")]
    private static partial Regex FenceStartPattern();
    [GeneratedRegex(@"(?m)^[ \t]*(?:>[ \t]*)*(?:`{3,}|~{3,})[ \t]*(?:\{\.)?([\w.+#-]+)")]
    private static partial Regex EmbeddedFencePattern();
    [GeneratedRegex(@"<[a-zA-Z/!?]")]
    private static partial Regex HtmlTagPattern();
    [GeneratedRegex(@"^\s*/([\p{L}\d_-]*)$")]
    private static partial Regex SlashPattern();
    [GeneratedRegex(@"<!--\s*if(?:\s+not)?\s*:([^>]*)$", RegexOptions.IgnoreCase)]
    private static partial Regex ConditionInsidePattern();
    [GeneratedRegex(@"<!--\s*([a-z ]*)$", RegexOptions.IgnoreCase)]
    private static partial Regex CommentOpenPattern();
    [GeneratedRegex(@"\{\{\s*([\w.-]*)$")]
    private static partial Regex VariableOpenPattern();
    [GeneratedRegex(@"<!--\s*(?:(?:if\s+not|if)\s*:[^>]*?|else|end\s*if)\s*-->", RegexOptions.IgnoreCase)]
    private static partial Regex AnyConditionMarkerPattern();
    [GeneratedRegex(@"^(?:\s*>)*\s*")]
    private static partial Regex LineIndentPatternRegex();
    [GeneratedRegex(@"^#{1,6}\s+")]
    private static partial Regex HeadingPrefixPattern();

    private TextEditor? _source;
    private TextMate.Installation? _highlighting;
    private HashSet<string>? _highlightingScopes;
    private ThemeName _highlightingTheme;

    // Markdown's bundled TextMate grammar transitively imports ~69 embedded languages.
    // Restrict grammar loading strictly to Markdown, YAML front matter and the exact
    // HTML/fenced languages present in the current document.
    private sealed class ScopedMarkdownRegistry(RegistryOptions options, HashSet<string> allowed) : TextMateSharp.Registry.IRegistryOptions
    {
        public TextMateSharp.Internal.Types.IRawGrammar GetGrammar(string scope) =>
            allowed.Contains(scope) ? options.GetGrammar(scope) : null!;
        public ICollection<string> GetInjections(string scope) => options.GetInjections(scope);
        public TextMateSharp.Themes.IRawTheme GetTheme(string scope) => options.GetTheme(scope);
        public TextMateSharp.Themes.IRawTheme GetDefaultTheme() => options.GetDefaultTheme();
    }

    private static HashSet<string> CollectSourceScopes(string text)
    {
        var scopes = new HashSet<string>(StringComparer.Ordinal) { "text.html.markdown", "source.yaml" };
        if (text.Contains('<') && HtmlTagPattern().IsMatch(text))
        {
            scopes.Add("text.html.basic");
            if (text.Contains("<style", StringComparison.OrdinalIgnoreCase)) scopes.Add("source.css");
            if (text.Contains("<script", StringComparison.OrdinalIgnoreCase)) scopes.Add("source.js");
        }
        if (text.Contains("```", StringComparison.Ordinal) || text.Contains("~~~", StringComparison.Ordinal))
        {
            foreach (Match m in EmbeddedFencePattern().Matches(text))
            {
                if (NativeHighlight.ResolveScope(m.Groups[1].Value) is not { } scope) continue;
                scopes.Add(scope);
                switch (scope)
                {
                    case "source.cpp":
                        scopes.Add("source.c");
                        scopes.Add("source.cpp.embedded.macro");
                        break;
                    case "source.ts" or "source.js":
                        scopes.Add("source.js.regexp");
                        break;
                    case "source.tsx" or "source.jsx":
                        scopes.Add("source.ts");
                        scopes.Add("source.js");
                        scopes.Add("source.js.regexp");
                        break;
                    case "source.python":
                        scopes.Add("source.regexp.python");
                        break;
                }
            }
        }
        return scopes;
    }

    private void UpdateSourceTheme()
    {
        if (_source == null || _highlighting == null) return;
        var nextTheme = _source.ActualThemeVariant == ThemeVariant.Dark ? ThemeName.DarkPlus : ThemeName.LightPlus;
        if (nextTheme == _highlightingTheme) return;
        _highlightingTheme = nextTheme;
        var options = NativeHighlight.GetRegistryOptions(nextTheme);
        _highlighting.SetTheme(options.LoadTheme(nextTheme));
    }

    private void HighlightSource(string text, bool allowShrink = false)
    {
        var editor = _source!;
        var needed = CollectSourceScopes(text);
        if (_highlighting != null && _highlightingScopes != null)
        {
            bool matches = allowShrink ? _highlightingScopes.SetEquals(needed) : needed.IsSubsetOf(_highlightingScopes);
            if (matches) return;
        }
        _highlighting?.Dispose();
        _highlighting = null;
        _highlightingTheme = editor.ActualThemeVariant == ThemeVariant.Dark ? ThemeName.DarkPlus : ThemeName.LightPlus;
        var options = NativeHighlight.GetRegistryOptions(_highlightingTheme);
        var installation = editor.InstallTextMate(new ScopedMarkdownRegistry(options, needed));
        installation.SetGrammar("text.html.markdown");
        _highlighting = installation;
        _highlightingScopes = needed;
    }

    private void ReleaseSource()
    {
        _sourceDraft.Stop();
        _sourceSave.Stop();
        _completion?.Close();
        _completion = null;
        _highlighting?.Dispose();
        _highlighting = null;
        _highlightingScopes = null;
        if (_source != null)
        {
            _source.Document.Changed -= RecordInsert;
            _source.IsVisible = false;
            _source = null;
        }
        if (_sourcePanel != null)
        {
            _sourcePanel.Children.Clear();
            _host.Children.Remove(_sourcePanel);
            _sourcePanel = null;
        }
        _sourceTopic = "";
        _sourceIssues.Clear();
        _sourceStatus.Text = "";
        _sourceStatus.IsVisible = false;
        _searchHighlight = null;
        _blockInsert = null;
        _insertEdits.Clear();
        _jumps.Clear();
        _jumpIndex = 0;
    }
    private readonly DispatcherTimer _sourceSave = new();
    private readonly DispatcherTimer _sourceDraft = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private bool _sourceTimersWired;
    private bool _settingSource;
    private string _sourceVim = "", _vimPending = "", _yank = "";
    private string? _sourceLeader;
    private int _visualAnchor;
    internal bool InSource => _source?.IsVisible == true;
    private CompletionWindow? _completion;
    private readonly Dictionary<int, string> _sourceIssues = [];
    private readonly TextBlock _sourceStatus = new() { Margin = new Thickness(8, 3), TextTrimming = TextTrimming.CharacterEllipsis };
    private DockPanel? _sourcePanel;
    private string _sourceTopic = "";

    private void CreateSource()
    {
        var editor = _source = new TextEditor
        {
            Name = "MarkdownSource",
            ShowLineNumbers = true,
            WordWrap = true,
            IsVisible = false,
            FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"),
            Padding = new Thickness(8)
        };
        DockPanel.SetDock(_sourceStatus, Dock.Bottom);
        _sourcePanel = new DockPanel { IsVisible = false, Children = { _sourceStatus, editor } };
        _host.Children.Add(_sourcePanel);
        editor.TextArea.TextView.LineTransformers.Add(new SourceDiagnostics(_sourceIssues, this));
        editor.ActualThemeVariantChanged += (_, _) => UpdateSourceTheme();
        editor.GotFocus += (_, _) => Publish(new { type = "focus" });
        editor.TextChanged += (_, _) =>
        {
            if (_settingSource || !InSource) return;
            QueueChanges(editing: true);
            _sourceSave.Stop();
            _sourceSave.Start();
            if (!_sourceDraft.IsEnabled) _sourceDraft.Start();
        };
        if (!_sourceTimersWired)
        {
            _sourceTimersWired = true;
            _sourceDraft.Tick += (_, _) =>
            {
                _sourceDraft.Stop();
                if (_source != null && InSource)
                {
                    var text = _source.Text;
                    HighlightSource(text);
                    Publish(new { type = "draft", topic = _sourceTopic, markdown = text });
                }
            };
            _sourceSave.Tick += (_, _) => FlushSource();
        }
        editor.TextArea.Caret.PositionChanged += (_, _) => SourceCursor();
        editor.TextArea.TextView.VisualLinesChanged += (_, _) => PositionChanges();
        editor.TextArea.TextView.ScrollOffsetChanged += (_, _) =>
        {
            if (!InSource || _settingSource) return;
            PositionChanges();
            var p = SourcePosition();
            Publish(new { type = "scroll", line = p.Line, top = p.Top, bottom = p.Bottom });
        };
        editor.TextArea.TextEntered += (_, e) =>
        {
            if (_sourceVim is not ("" or "insert")) return;
            if (e.Text is "/" or "{" or ":" or "`" or "~" or "-" or "," or "=" or "|" || e.Text?.Any(char.IsLetter) == true)
                CompleteSource(false);
        };
        editor.AddHandler(InputElement.KeyDownEvent, SourceKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        editor.AddHandler(InputElement.TextInputEvent, (_, e) =>
        {
            if (_sourceVim is not ("" or "insert") && _completion == null)
                e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void SyncSourceVimCaret()
    {
        if (_source != null)
            _source.TextArea.OverstrikeMode = _sourceVim is not ("" or "insert");
    }

    private void ConfigureSource()
    {
        if (_source == null) return;
        UpdateSourceStatus();
        _source.FontSize = _lastOptions?.FontSize ?? 15;
        _sourceSave.Interval = TimeSpan.FromMilliseconds(Math.Max(1, _lastOptions?.Delay ?? 500));
        bool wantVim = _lastOptions?.Vim == true;
        if (wantVim != (_sourceVim != ""))
        {
            _sourceVim = wantVim ? "normal" : "";
            _vimPending = "";
            _sourceLeader = null;
            _vimGoalColumn = null;
            SyncSourceVimCaret();
            if (InSource && !_settingSource) SourceCursor();
        }
    }

    private void FlushSource()
    {
        _sourceDraft.Stop();
        if (!_sourceSave.IsEnabled) return;
        _sourceSave.Stop();
        Publish(new { type = "change", topic = _sourceTopic, markdown = _source!.Text, revision = 0, line = _line });
    }

    private sealed class SourceDiagnostics(Dictionary<int, string> issues, EditorHost host) : AvaloniaEdit.Rendering.DocumentColorizingTransformer
    {
        private static readonly IBrush Background = new SolidColorBrush(Color.FromArgb(46, 235, 125, 30));
        private static readonly IBrush MatchBrush = new SolidColorBrush(Color.FromArgb(110, 235, 185, 40));
        protected override void ColorizeLine(DocumentLine line)
        {
            if (host._searchHighlight is { } regex && host._sourceVim != "" && line.Length > 0)
            {
                try
                {
                    foreach (var hit in regex.EnumerateMatches(CurrentContext.Document.GetText(line).AsSpan()))
                        if (hit.Length > 0) ChangeLinePart(line.Offset + hit.Index, line.Offset + hit.Index + hit.Length, part => part.TextRunProperties.SetBackgroundBrush(MatchBrush));
                }
                catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { host._searchHighlight = null; }
            }
            if (line.Length > 0 && issues.ContainsKey(line.LineNumber - 1))
                ChangeLinePart(line.Offset, line.EndOffset, part => part.TextRunProperties.SetBackgroundBrush(Background));
        }
    }

    private void SourceMetadata(JsonElement data)
    {
        if (!InSource || !data.TryGetProperty("problems", out var issues)) return;
        _sourceIssues.Clear();
        if (issues.ValueKind == JsonValueKind.Array)
            foreach (var problem in issues.EnumerateArray())
                if (problem.TryGetProperty("message", out var message))
                    _sourceIssues[problem.GetProperty("line").GetInt32()] = message.GetString() ?? "";
        _source!.TextArea.TextView.Redraw();
        UpdateSourceStatus();
    }

    private void UpdateSourceStatus()
    {
        if (!InSource) return;
        string? text = _sourceIssues.GetValueOrDefault(_line);
        if (text == null && _nativeBlameEnabled && _nativeBlame is { ValueKind: JsonValueKind.Object } blame &&
            blame.TryGetProperty("lines", out var lines) && _line >= 0 && _line < lines.GetArrayLength() &&
            blame.TryGetProperty("commits", out var commits))
        {
            int index = lines[_line].GetInt32();
            if (index >= 0 && index < commits.GetArrayLength())
            {
                var commit = commits[index];
                string Read(string key) => commit.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";
                if (Read("id").Length != 0) text = $"{Read("author")}  ·  {Read("when")}  ·  {Read("summary")}";
            }
        }
        _sourceStatus.Text = text;
        _sourceStatus.IsVisible = !string.IsNullOrEmpty(text);
    }

    private void SourceCursor()
    {
        if (!InSource || _settingSource) return;
        _line = _source!.TextArea.Caret.Line - 1;
        UpdateSourceStatus();
        Publish(new { type = "cursor", line = _line, mode = "source", vim = _sourceVim });
    }

    private PreviewScroll.Offset SourcePosition()
    {
        var view = _source!.TextArea.TextView;
        int line = view.VisualLinesValid && view.VisualLines.Count > 0 ? view.VisualLines[0].FirstDocumentLine.LineNumber - 1 : _line;
        return new(line, _source.VerticalOffset <= 1, _source.VerticalOffset + _source.ViewportHeight >= _source.ExtentHeight - 1);
    }

    private void SetSource(string topic, string text, int line, bool reset)
    {
        _completion?.Close();
        if (_source == null) CreateSource();
        _settingSource = true;
        try
        {
            ConfigureSource();
            if (reset) { _marks.Clear(); _recording = null; _lastChange = ""; }
            _sourceTopic = topic;
            _sourceLeader = null;
            _vimPending = "";
            _vimGoalColumn = null;
            if (_sourceVim != "") _sourceVim = "normal";
            SyncSourceVimCaret();
            _native.IsVisible = false;
            _sourcePanel!.IsVisible = true;
            _source!.IsVisible = true;
            SourceMetadata(_loaded);
            if (_updates.Count > 0) SourceMetadata(JsonSerializer.SerializeToElement(_updates));
            if (reset || _source.Document.TextLength != text.Length || _source.Text != text)
            {
                _source.Document.Changed -= RecordInsert;
                _source.Document = new TextDocument(text);
                _source.Document.Changed += RecordInsert;
                _jumps.Clear();
                _jumpIndex = 0;
                _searchHighlight = null;
                _blockInsert = null;
                _insertEdits.Clear();
            }
            HighlightSource(text, allowShrink: reset);
            SourceLine(line);
        }
        finally { _settingSource = false; }
        Publish(new { type = "toolState", mode = "source", block = "Markdown", activeBlock = "", active = Array.Empty<string>() });
        SourceCursor();
    }

    private void SwitchSource()
    {
        if (_loaded.ValueKind != JsonValueKind.Object) return;
        if (InSource)
        {
            FlushSource();
            var text = _source!.Text;
            var line = _line;
            // Preserve undo history on a same-topic round trip. Load releases the
            // inactive document when the user actually changes topics.
            _completion?.Close();
            _source.IsVisible = false;
            _sourcePanel!.IsVisible = false;
            _native.IsVisible = true;
            if (_native.Topic != _sourceTopic || text != _native.Markdown)
            {
                _native.LoadTopic(JsonSerializer.SerializeToElement(WithMarkdown(_loaded, text)), DocsFolder?.Invoke());
                if (_nativeBlame != null) _native.Blame(_nativeBlame);
            }
            _native.NavigateLine(line, true);
            Publish(new { type = "toolState", mode = "visual", activeBlock = _native.Kind, block = L.Native("slash.paragraph.label"), active = Array.Empty<string>() });
        }
        else
        {
            _native.Flush();
            var topic = _native.Topic;
            var text = _native.Markdown;
            var reset = _sourceTopic != topic;
            SetSource(topic, text, _line, reset);
        }
        QueueChanges();
        Publish(new { type = "mode", mode = InSource ? "source" : "visual", vim = InSource ? _sourceVim : _native.VimMode });
        NativeChanged?.Invoke();
        _ = Focus();
    }

    private void SourceLine(int line)
    {
        var editor = _source!;
        var target = editor.Document.GetLineByNumber(Math.Clamp(line + 1, 1, editor.Document.LineCount));
        editor.CaretOffset = target.Offset;
        editor.ScrollToLine(target.LineNumber);
    }

    private void InsertSource(string markdown, bool inline)
    {
        var editor = _source!;
        var doc = editor.Document;
        string nl = Newline;
        string normalized = markdown.ReplaceLineEndings(nl);
        if (inline)
        {
            int from = editor.SelectionStart;
            doc.Replace(from, editor.SelectionLength, normalized);
            editor.Select(from + normalized.Length, 0);
            editor.CaretOffset = from + normalized.Length;
        }
        else
        {
            var line = doc.GetLineByOffset(editor.SelectionStart);
            string piece = (line.Length > 0 ? nl + nl : "") + normalized + nl;
            int at = line.EndOffset;
            doc.Insert(at, piece);
            editor.Select(at + piece.Length, 0);
            editor.CaretOffset = at + piece.Length;
        }
        editor.TextArea.Focus();
    }

    private void WrapConditionSource(string open)
    {
        var editor = _source!;
        var doc = editor.Document;
        string close = Conditions.End;
        string nl = Newline;
        int from = editor.SelectionStart;
        int to = from + editor.SelectionLength;
        var first = doc.GetLineByOffset(from);
        var last = doc.GetLineByOffset(to);
        if (from != to && first.LineNumber == last.LineNumber && (from > first.Offset || to < last.EndOffset))
        {
            using (doc.RunUpdate())
            {
                doc.Insert(to, close);
                doc.Insert(from, open);
            }
            editor.Select(from + open.Length, to - from);
        }
        else
        {
            string firstText = doc.GetText(first);
            string indent = LineIndentPatternRegex().Match(firstText).Value;
            indent = indent.TrimEnd();
            if (firstText.Contains('>')) indent += " ";
            if (from == to && string.IsNullOrWhiteSpace(firstText))
            {
                string piece = $"{open}{nl}{nl}{nl}{nl}{close}";
                doc.Replace(first.Offset, first.Length, piece);
                editor.CaretOffset = first.Offset + open.Length + nl.Length * 2;
            }
            else
            {
                using (doc.RunUpdate())
                {
                    doc.Insert(last.EndOffset, $"{nl}{nl}{indent}{close}");
                    doc.Insert(first.Offset, $"{indent}{open}{nl}{nl}");
                }
            }
        }
        editor.TextArea.Focus();
    }

    private void ReplaceConditionSource(int index, string? open)
    {
        var editor = _source!;
        var doc = editor.Document;
        string text = doc.Text;
        var matches = AnyConditionMarkerPattern().Matches(text);
        var list = new List<(int From, int To, ConditionMarker Data)>(matches.Count);
        foreach (Match m in matches)
            if (Conditions.Parse(m.Value) is { } parsed)
                list.Add((m.Index, m.Index + m.Length, parsed));
        if (index < 0 || index >= list.Count) return;
        var group = new List<(int From, int To, ConditionMarker Data)>();
        int depth = 0;
        for (int k = index; k < list.Count; k++)
        {
            var m = list[k];
            if (m.Data.Kind is ConditionMarkerKind.If or ConditionMarkerKind.IfNot) depth++;
            if (depth == 1 || k == index) group.Add(m);
            if (m.Data.Kind == ConditionMarkerKind.End && --depth == 0) break;
        }
        if (group.Count == 0) return;
        if (open != null)
        {
            doc.Replace(group[0].From, group[0].To - group[0].From, open);
        }
        else
        {
            using (doc.RunUpdate())
            {
                for (int k = group.Count - 1; k >= 0; k--)
                {
                    var m = group[k];
                    var line = doc.GetLineByOffset(m.From);
                    string lineText = doc.GetText(line);
                    if (lineText.Trim() != text.AsSpan(m.From, m.To - m.From).Trim().ToString())
                    {
                        doc.Remove(m.From, m.To - m.From);
                        continue;
                    }
                    int removeEnd = line.Offset + line.TotalLength;
                    if (line.NextLine is { } next && string.IsNullOrWhiteSpace(doc.GetText(next)) && next.LineNumber < doc.LineCount)
                        removeEnd = next.Offset + next.TotalLength;
                    doc.Remove(line.Offset, Math.Min(removeEnd, doc.TextLength) - line.Offset);
                }
            }
        }
        editor.TextArea.Focus();
    }

    private void AddElseSource(int index)
    {
        var editor = _source!;
        var doc = editor.Document;
        string text = doc.Text;
        var matches = AnyConditionMarkerPattern().Matches(text);
        var list = new List<(int From, int To, ConditionMarker Data)>(matches.Count);
        foreach (Match m in matches)
            if (Conditions.Parse(m.Value) is { } parsed)
                list.Add((m.Index, m.Index + m.Length, parsed));
        if (index < 0 || index >= list.Count) return;
        int depth = 0;
        (int From, int To, ConditionMarker Data)? endMarker = null;
        for (int k = index; k < list.Count; k++)
        {
            var m = list[k];
            if (m.Data.Kind is ConditionMarkerKind.If or ConditionMarkerKind.IfNot) depth++;
            else if (depth == 1 && m.Data.Kind == ConditionMarkerKind.Else) return;
            else if (m.Data.Kind == ConditionMarkerKind.End && --depth == 0) { endMarker = m; break; }
        }
        if (endMarker is not { } end) return;
        var line = doc.GetLineByOffset(end.From);
        bool inline = doc.GetText(line).Trim() != text.AsSpan(end.From, end.To - end.From).Trim().ToString();
        string nl = Newline;
        string insert = inline ? Conditions.Else : $"{Conditions.Else}{nl}{nl}{nl}{nl}";
        doc.Insert(end.From, insert);
        editor.CaretOffset = end.From + (inline ? Conditions.Else.Length : Conditions.Else.Length + nl.Length * 2);
        editor.TextArea.Focus();
    }

    private string SourceFind(FindRequest request)
    {
        if (request.Query.Length == 0) return "";
        var editor = _source!;
        var text = editor.Text;
        var comparison = request.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var offsets = new List<int>();
        for (int i = 0; (i = text.IndexOf(request.Query, i, comparison)) >= 0; i += request.Query.Length) offsets.Add(i);
        if (offsets.Count == 0) return "0 / 0";
        int selected = editor.SelectionLength == request.Query.Length ? offsets.IndexOf(editor.SelectionStart) : -1;
        if (request.Action == "all")
        {
            using (editor.Document.RunUpdate())
                for (int i = offsets.Count - 1; i >= 0; i--) editor.Document.Replace(offsets[i], request.Query.Length, request.Replacement);
            return offsets.Count.ToString();
        }
        if (request.Action == "replace" && selected >= 0)
        {
            editor.SelectedText = request.Replacement;
            return SourceFind(request with { Action = "next" });
        }
        int index = request.Action switch
        {
            "previous" => selected <= 0 ? offsets.Count - 1 : selected - 1,
            "next" => (selected + 1) % offsets.Count,
            _ => 0
        };
        editor.Select(offsets[index], request.Query.Length);
        editor.ScrollToLine(editor.Document.GetLineByOffset(offsets[index]).LineNumber);
        return $"{index + 1} / {offsets.Count}";
    }

    private void SourceTool(string id)
    {
        var editor = _source!;
        var doc = editor.Document;
        switch (id)
        {
            case "undo": editor.Undo(); return;
            case "redo": editor.Redo(); return;
            case "cut": editor.Cut(); return;
            case "copy": editor.Copy(); return;
            case "paste": editor.Paste(); return;
            case "selectAll": editor.SelectAll(); return;
            case "indent":
            case "outdent":
                {
                    int startLine = doc.GetLineByOffset(editor.SelectionStart).LineNumber;
                    int endOffset = editor.SelectionLength > 0 ? editor.SelectionStart + editor.SelectionLength - 1 : editor.SelectionStart;
                    int endLine = doc.GetLineByOffset(Math.Max(editor.SelectionStart, endOffset)).LineNumber;
                    using (doc.RunUpdate())
                    {
                        for (int n = endLine; n >= startLine; n--)
                        {
                            var line = doc.GetLineByNumber(n);
                            if (id == "indent")
                            {
                                doc.Insert(line.Offset, "    ");
                            }
                            else if (line.Length > 0)
                            {
                                string value = doc.GetText(line);
                                int remove = value[0] == '\t' ? 1 : Math.Min(4, value.Length - value.TrimStart(' ').Length);
                                if (remove > 0) doc.Remove(line.Offset, remove);
                            }
                        }
                    }
                    return;
                }
            case "paragraph":
                {
                    var line = doc.GetLineByOffset(editor.CaretOffset);
                    var match = HeadingPrefixPattern().Match(doc.GetText(line));
                    if (match.Success) doc.Remove(line.Offset, match.Length);
                    return;
                }
        }
        if (id is "link" or "figure" or "shared" or "blame")
        {
            Publish(new { type = "command", name = id == "blame" ? "toggleBlame" : id, target = "" });
            return;
        }
        if (id.StartsWith("admonition:", StringComparison.Ordinal) || id == "internal")
        {
            string nl = Newline;
            string kind = id.Split(':')[^1].ToUpperInvariant();
            string body = editor.SelectedText.ReplaceLineEndings(nl);
            string quoted = string.Join(nl, body.Split(nl).Select(l => "> " + l));
            editor.SelectedText = $"> [!{kind}]{nl}{quoted}";
            return;
        }
        if (Snippets.TryGetValue(id, out var snippet))
        {
            int offset = editor.SelectionStart;
            var selected = editor.SelectedText;
            string nl = Newline;
            string normalized = snippet.Replace("\n", nl);
            int marker = normalized.IndexOf("|^|", StringComparison.Ordinal);
            editor.SelectedText = normalized.Replace("|^|", selected);
            if (marker >= 0) editor.Select(offset + marker, selected.Length);
        }
        else Publish(new { type = "command", name = id, target = "" });
    }

    private static readonly Dictionary<string, string> Snippets = new()
    {
        ["bold"] = "**|^|**",
        ["italic"] = "*|^|*",
        ["code"] = "`|^|`",
        ["link"] = "[|^|]()",
        ["heading1"] = "# |^|",
        ["heading2"] = "## |^|",
        ["heading3"] = "### |^|",
        ["heading4"] = "#### |^|",
        ["heading5"] = "##### |^|",
        ["heading6"] = "###### |^|",
        ["bulletList"] = "- |^|",
        ["numberedList"] = "1. |^|",
        ["quote"] = "> |^|",
        ["figure"] = "![|^|]()",
        ["table"] = "| |^| | |\n| --- | --- |\n| | |",
        ["codeBlock"] = "```\n|^|\n```",
        ["note"] = "> [!NOTE]\n> |^|",
        ["warning"] = "> [!WARNING]\n> |^|",
        ["shared"] = "--8<-- \"|^|\""
    };

    private sealed class Suggestion(string label, string insert, string? detail = null) : ICompletionData
    {
        public IImage? Image => null;
        public string Text => label;
        public object Content => label;
        public object Description => detail ?? insert.Replace("|^|", "");
        public double Priority => 0;
        public void Complete(TextArea area, ISegment segment, EventArgs e)
        {
            int cursor = insert.IndexOf("|^|", StringComparison.Ordinal);
            string text = cursor < 0 ? insert : insert.Replace("|^|", "");
            area.Document.Replace(segment, text);
            area.Caret.Offset = segment.Offset + (cursor < 0 ? text.Length : cursor);
        }
    }

    private void CompleteSource(bool explicitRequest)
    {
        if (_completion != null || _source == null || !InSource) return;
        var editor = _source;
        var doc = editor.Document;
        int caret = editor.CaretOffset;
        var line = doc.GetLineByOffset(caret);
        string before = doc.GetText(line.Offset, caret - line.Offset);
        string after = doc.GetText(caret, line.EndOffset - caret);
        var choices = new List<Suggestion>();
        int start = caret;

        // 1. Conditional markers and variables (matching src/editor-web/src/conditions.ts).
        if (ConditionInsidePattern().Match(before) is { Success: true } inside)
        {
            var terms = inside.Groups[1].Value.Split(',');
            string current = terms[^1];
            int eq = current.IndexOf('=');
            bool hasCond = _loaded.TryGetProperty("conditions", out var cond) && cond.ValueKind == JsonValueKind.Object;
            if (eq >= 0 && hasCond && cond.TryGetProperty("options", out var optObj) && optObj.ValueKind == JsonValueKind.Object)
            {
                string varName = current[..eq].Trim();
                JsonProperty? match = null;
                foreach (var prop in optObj.EnumerateObject())
                    if (prop.Name.Equals(varName, StringComparison.OrdinalIgnoreCase)) { match = prop; break; }
                if (match is { Value.ValueKind: JsonValueKind.Array } found)
                {
                    var parts = current[(eq + 1)..].Split('|');
                    string typed = parts[^1].TrimStart();
                    var written = parts[..^1].Select(p => p.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    start = caret - typed.Length;
                    foreach (var o in found.Value.EnumerateArray())
                        if (o.GetString() is { } val && !written.Contains(val) &&
                            val.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                            choices.Add(new Suggestion(val, val));
                }
            }
            else if (hasCond)
            {
                string typed = current.TrimStart();
                var earlier = terms[..^1].Select(t => t.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                start = caret - typed.Length;
                if (cond.TryGetProperty("known", out var known) && known.ValueKind == JsonValueKind.Array)
                    foreach (var c in known.EnumerateArray())
                        if (c.GetString() is { } name && !earlier.Contains(name) &&
                            name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                            choices.Add(new Suggestion(name, name));
                if (cond.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Object)
                    foreach (var prop in options.EnumerateObject())
                        if (prop.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                            choices.Add(new Suggestion(prop.Name, prop.Name + " = "));
            }
        }
        else if (CommentOpenPattern().Match(before) is { Success: true } openComment)
        {
            start = caret - openComment.Length;
            choices.Add(new Suggestion("<!-- if: ", "<!-- if: |^| -->", "Conditional block"));
            choices.Add(new Suggestion("<!-- if not: ", "<!-- if not: |^| -->", "Negated conditional block"));
            choices.Add(new Suggestion(Conditions.Else, Conditions.Else, "Otherwise branch"));
            choices.Add(new Suggestion(Conditions.End, Conditions.End, "End condition"));
        }
        else if (VariableOpenPattern().Match(before) is { Success: true } varMatch &&
                 _loaded.TryGetProperty("variables", out var vars) && vars.ValueKind == JsonValueKind.Object)
        {
            string typed = varMatch.Groups[1].Value;
            start = caret - typed.Length;
            string suffix = after.StartsWith("}}", StringComparison.Ordinal) ? "" : "}}";
            foreach (var v in vars.EnumerateObject())
                if (v.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                    choices.Add(new Suggestion(v.Name, v.Name + suffix, v.Value.ToString()));
        }
        else if (FenceStartPattern().Match(before) is { Success: true } fence)
        {
            string typed = fence.Groups[1].Value;
            start = caret - typed.Length;
            foreach (var lang in NativeHighlight.LanguagesForEditor())
                if (lang.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                    choices.Add(new Suggestion(lang, lang));
        }
        else if (SlashPattern().Match(before) is { Success: true } slash)
        {
            string typed = slash.Groups[1].Value;
            start = caret - typed.Length - 1;
            foreach (var pair in Snippets)
                if (pair.Key.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                    choices.Add(new Suggestion("/" + pair.Key, pair.Value));
        }
        else
        {
            // Scan backwards for an enclosing ```mermaid fence without allocating strings for prose lines.
            for (var prev = line.PreviousLine; prev != null && line.LineNumber - prev.LineNumber <= 256; prev = prev.PreviousLine)
            {
                if (prev.Length < 3) continue;
                char firstChar = doc.GetCharAt(prev.Offset);
                if (firstChar is not ('`' or '~' or ' ' or '\t')) continue;
                var fenceLine = doc.GetText(prev).Trim();
                if (!fenceLine.StartsWith("```", StringComparison.Ordinal) && !fenceLine.StartsWith("~~~", StringComparison.Ordinal))
                    continue;
                if (fenceLine.StartsWith("```mermaid", StringComparison.Ordinal) || fenceLine.StartsWith("~~~mermaid", StringComparison.Ordinal))
                {
                    int from = prev.Offset + prev.TotalLength;
                    var (at, options) = NativeMermaid.Suggestions(doc.GetText(from, caret - from), caret - from);
                    start = from + at;
                    choices.AddRange(options.Select(o => new Suggestion(o, o)));
                }
                break;
            }
            if (explicitRequest && choices.Count == 0)
                choices.AddRange(Snippets.Select(p => new Suggestion(p.Key, p.Value)));
        }

        if (choices.Count == 0) return;
        var popup = _completion = new CompletionWindow(editor.TextArea) { StartOffset = start };
        foreach (var choice in choices) popup.CompletionList.CompletionData.Add(choice);
        popup.Closed += (_, _) => _completion = null;
        popup.Show();
    }
}
