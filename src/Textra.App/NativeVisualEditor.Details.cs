using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    internal Func<HashSet<string>>? ProjectDictionary { get; set; }
    private JsonElement _problems, _blame, _variables, _references;
    private int? Reference(string url) => _references.ValueKind == JsonValueKind.Object &&
        _references.TryGetProperty(Uri.UnescapeDataString(url), out var number) && number.TryGetInt32(out int n) ? n : null;
    internal event Action<int, string>? Fix;
    internal event Action<PreviewScroll.Offset>? Scrolled;
    private readonly StackPanel _author = new() { Margin = new Thickness(12, 3), IsVisible = false };
    private readonly Border _blameButtonHost = new() { IsVisible = false, Background = Brushes.Transparent };
    private readonly Border _blameCard = new()
    {
        Name = "BlameCard",
        CornerRadius = new(7),
        BorderThickness = new(1),
        Padding = new(10, 8),
        MaxWidth = 380,
        Cursor = Cursor.Default,
        IsVisible = false,
        BoxShadow = BoxShadows.Parse("0 6 18 0 #2E000000")
    };
    private IDisposable? _blameHoverTimer;
    private (JsonElement Commit, bool Uncommitted)? _blameCardTarget;

    internal bool IsBlameCardOpen => _blameCard.IsVisible && _blameCard.Parent != null;

    private void InitializeBlameUi()
    {
        _selectionLayer.Children.Add(_blameButtonHost);
        _selectionLayer.Children.Add(_blameCard);
        _blameCard.PointerEntered += (_, _) => { _blameHoverTimer?.Dispose(); _blameHoverTimer = null; };
        _blameCard.PointerExited += (_, _) => ScheduleHideBlameCard();
        ScrollChanged += (_, _) =>
        {
            HideBlameCard();
            if (_blameButtonHost.IsVisible) PositionInlineBlame();
        };
        SizeChanged += (_, _) =>
        {
            if (_blameButtonHost.IsVisible) PositionInlineBlame();
        };
        DetachedFromVisualTree += (_, _) => HideBlameCard();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && IsBlameCardOpen)
            {
                HideBlameCard();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private void HideBlameCard()
    {
        _blameHoverTimer?.Dispose();
        _blameHoverTimer = null;
        _blameCard.IsVisible = false;
        _blameCard.Child = null;
    }

    private void ScheduleHideBlameCard()
    {
        _blameHoverTimer?.Dispose();
        _blameHoverTimer = DispatcherTimer.RunOnce(() =>
        {
            if (!_blameCard.IsPointerOver && !_blameButtonHost.IsPointerOver) HideBlameCard();
        }, TimeSpan.FromMilliseconds(220));
    }

    internal void Context(JsonElement data)
    {
        ReadContext(data);
        if (data.TryGetProperty("references", out var references)) _references = references;
    }

    internal void Metadata(JsonElement data)
    {
        if (data.TryGetProperty("references", out var references)) _references = references;
        if (data.TryGetProperty("variables", out var variables)) _variables = variables;
        if (data.TryGetProperty("firstFigure", out var number)) FirstFigure = number.GetInt32();
        if (!data.TryGetProperty("problems", out var problems)) return;
        _problems = problems;
        DecorateProblems();
        if (_hasMisspellings && ProjectDictionary != null)
            FilterMisspellingsWithDictionary(ProjectDictionary());
    }

    private void FilterMisspellingsWithDictionary(HashSet<string> dictionary)
    {
        bool any = false;
        foreach (var f in _fields)
        {
            if (f.Misspellings.Length == 0) continue;
            var filtered = f.Misspellings.Where(e =>
                e.Start >= 0 && e.Start + e.Length <= f.Model.Text.Length &&
                !dictionary.Contains(f.Model.Text.Substring(e.Start, e.Length))).ToArray();
            if (filtered.Length != f.Misspellings.Length)
            {
                f.Misspellings = filtered;
                if (f.Box != null)
                {
                    f.Box.Misspellings = filtered;
                    UpdateFieldHelpText(f);
                    f.Box.InvalidateVisual();
                }
            }
            if (filtered.Length != 0) any = true;
        }
        _hasMisspellings = any;
    }

    private void RemoveWordFromMisspellings(string word)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { word };
        FilterMisspellingsWithDictionary(set);
    }

    private bool _spelling, _hasMisspellings, _hasProblemDecorations;
    private int _spellRevision;

    private async void CheckSpelling()
    {
        var revision = ++_spellRevision;
        if (!_spelling || !OperatingSystem.IsWindows())
        {
            if (_hasMisspellings)
            {
                _hasMisspellings = false;
                foreach (var f in _fields)
                {
                    if (f.Misspellings.Length == 0) continue;
                    f.Misspellings = [];
                    if (f.Box != null)
                    {
                        f.Box.Misspellings = [];
                        f.Box.InvalidateVisual();
                    }
                }
            }
            return;
        }
        await Task.Delay(350);
        if (revision != _spellRevision || !IsEffectivelyVisible) return;
        var realized = new List<(Field Field, string Text)>();
        foreach (var slot in _realized)
        {
            for (int i = 0; i < slot.FieldCount; i++)
            {
                int idx = slot.FirstField + i;
                if (idx < 0 || idx >= _fields.Count) continue;
                var f = _fields[idx];
                if (f.Kind != "codeBlock" && f.Box != null)
                    realized.Add((f, f.Model.Text));
            }
        }
        if (realized.Count == 0) return;
        var fields = realized.ToArray();
        var tag = DiagnosticReview.Label(_language);
        var ownWords = ProjectDictionary?.Invoke() ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_variables.ValueKind == JsonValueKind.Object)
            foreach (var v in _variables.EnumerateObject()) ownWords.Add(v.Name);
        try
        {
            var results = await Task.Run(() =>
            {
                var checker = new WindowsSpellChecker(tag);
                return fields.Select(f => checker.Errors(f.Text).ToArray()).ToArray();
            });
            if (revision != _spellRevision) return;
            bool any = false;
            for (int i = 0; i < fields.Length; i++)
            {
                var field = fields[i].Field;
                if (field.Model.Text != fields[i].Text) continue;
                var next = results[i].Where(e =>
                    field.Model.At(e.Start) is { Code: false, Token: null } &&
                    e.Start + e.Length <= field.Model.Text.Length &&
                    !ownWords.Contains(field.Model.Text.Substring(e.Start, e.Length))).ToArray();
                if (next.Length != 0) any = true;
                if (next.Length != 0 || field.Misspellings.Length != 0)
                {
                    field.Misspellings = next;
                    if (field.Box != null)
                    {
                        field.Box.Misspellings = next;
                        UpdateFieldHelpText(field);
                        field.Box.InvalidateVisual();
                    }
                }
            }
            _hasMisspellings = any;
        }
        catch (System.Runtime.InteropServices.COMException) { /* Dictionary unavailable. */ }
    }

    private static string ProblemMessage(JsonElement problem) =>
        problem.TryGetProperty("message", out var message) ? message.GetString() ?? "" : "";

    private void DecorateProblems()
    {
        HideDiagnostic();
        bool hasNew = _problems.ValueKind == JsonValueKind.Array && _problems.GetArrayLength() > 0;
        if (!hasNew && !_hasProblemDecorations) return;
        if (_hasProblemDecorations)
        {
            foreach (var f in _fields)
            {
                if (f.Problems.Count == 0 && f.Underlines.Count == 0) continue;
                f.Problems.Clear();
                f.Underlines.Clear();
                if (f.Box != null)
                {
                    f.Box.Underlines.Clear();
                    f.Box.InvalidateVisual();
                    Avalonia.Automation.AutomationProperties.SetHelpText(f.Box, "");
                }
            }
        }
        _hasProblemDecorations = false;
        if (!hasNew) return;
        var lines = new Dictionary<int, List<(Field Field, int Start, int End)>>();
        int offset = 0, number = 0;
        foreach (var f in _fields)
        {
            if (f.Tail || f.Start < offset) continue;
            number += Markdown.AsSpan(offset, f.Start - offset).Count('\n');
            offset = f.Start;
            var text = f.Model.Text;
            int start = 0;
            for (int line = number; ; line++)
            {
                if (!lines.TryGetValue(line, out var fields)) lines[line] = fields = [];
                int end = LineEnd(text, start);
                fields.Add((f, start, end));
                if (end == text.Length) break;
                start = end + 1;
            }
        }
        foreach (var (problem, index) in Problems())
        {
            int line = problem.GetProperty("line").GetInt32();
            if (!lines.TryGetValue(line, out var fields)) continue;
            var word = problem.GetProperty("match").GetString() ?? "";
            var severity = problem.GetProperty("severity").GetString() ?? "info";
            foreach (var (field, start, end) in fields)
            {
                var text = field.Model.Text;
                void Highlight(int at, int count)
                {
                    field.Underlines.Add((at, count, severity));
                    field.Box?.Underlines.Add((at, count, severity));
                    field.Problems.Add((at, at + count, index));
                    _hasProblemDecorations = true;
                }
                int before = field.Underlines.Count;
                if (word.Length == 0)
                {
                    if (end > start) Highlight(start, end - start);
                }
                else
                {
                    int offsetInLine = start;
                    while (offsetInLine < end)
                    {
                        int at = text.IndexOf(word, offsetInLine, end - offsetInLine, StringComparison.OrdinalIgnoreCase);
                        if (at < 0) break;
                        Highlight(at, word.Length);
                        offsetInLine = at + word.Length;
                    }
                }
                if (field.Underlines.Count != before && field.Box is { } box)
                {
                    UpdateFieldHelpText(field);
                    box.InvalidateVisual();
                }
            }
        }
    }

    private IEnumerable<(JsonElement Problem, int Index)> Problems()
    {
        if (_problems.ValueKind != JsonValueKind.Array) yield break;
        int i = 0;
        foreach (var problem in _problems.EnumerateArray()) yield return (problem, i++);
    }

    private void ShowProblem()
    {
        if (_current == null) return;
        EnsureRealized(_current);
        if (_current.Box == null) return;
        if (!_current.Box.IsArrangeValid) UpdateLayout();
        int caret = _current.Box.CaretIndex;
        ShowDiagnostic(_current.Box, _current, caret, keyboard: true);
    }

    private void AddFixes(ItemCollection items, Field field)
    {
        VisitFixes(field, field.Box?.CaretIndex ?? field.CaretIndex, (text, _, action) =>
            items.Add(action == null ? new MenuItem { Header = text, IsEnabled = false } : Item(text, action)));
    }

    private void VisitFixes(Field field, int caret, Action<string, string?, Action?> add)
    {
        var covered = new List<(int Start, int End)>();
        int start = LineOf(field), end = start + field.Model.Text.Count(c => c == '\n');
        foreach (var (problem, index) in Problems())
        {
            int line = problem.GetProperty("line").GetInt32();
            if (line < start || line > end) continue;
            var match = problem.GetProperty("match").GetString();
            var severity = problem.TryGetProperty("severity", out var sev) ? sev.GetString() ?? "info" : "info";
            if (match is { Length: > 0 })
            {
                var hit = field.Problems.FirstOrDefault(r => r.Index == index && caret >= r.Start && caret <= r.End);
                if (hit.End <= hit.Start) continue;
                covered.Add((hit.Start, hit.End));
            }
            if (ProblemMessage(problem) is { Length: > 0 } message) add(message, severity, null);
            if (!problem.TryGetProperty("fixes", out var fixes) || fixes.ValueKind != JsonValueKind.Array) continue;
            foreach (var fix in fixes.EnumerateArray())
            {
                var fixId = fix.GetProperty("id").GetString()!;
                var capturedIndex = index;
                var capturedMatch = match;
                add(fix.GetProperty("name").GetString()!, fixId == Textra.Engine.ProblemKinds.Spelling ? "dictionary" : null, () =>
                {
                    if (fixId == Textra.Engine.ProblemKinds.Spelling && !string.IsNullOrEmpty(capturedMatch))
                        RemoveWordFromMisspellings(capturedMatch);
                    Fix?.Invoke(capturedIndex, fixId);
                });
            }
        }
        foreach (var (at, length) in field.Misspellings)
        {
            if (at > caret || at + length < caret || at + length > field.Model.Text.Length) continue;
            if (covered.Any(r => r.Start < at + length && at < r.End)) continue;
            var word = field.Model.Text.Substring(at, length);
            var msg = Label($"\"{word}\" is not in the dictionary", $"«{word}» no está en el diccionario");
            add(msg, "spelling", null);
            try
            {
                var checker = new WindowsSpellChecker(DiagnosticReview.Label(_language));
                foreach (var suggestion in checker.Suggestions(word).Take(5))
                {
                    var label = L.F("Problems_ChangeTo", suggestion);
                    add(label == "Problems_ChangeTo" ? suggestion : label, null, () =>
                    {
                        if (_fields.Contains(field) && at <= field.Model.Text.Length && field.Model.Text.AsSpan(at).StartsWith(word))
                            ChangeText(field, at, at + length, suggestion);
                    });
                }
            }
            catch (System.Runtime.InteropServices.COMException) { }
            add(L.T("Problems_AddToDictionary"), "dictionary", () =>
            {
                RemoveWordFromMisspellings(word);
                Command?.Invoke("addDictionary", word);
            });
        }
    }

    private string? _blameBaseMarkdown;
    private Field? _editingBlock;

    internal void Blame(JsonElement? data)
    {
        if (data != null && (!data.Value.Equals(_blame) || _blameBaseMarkdown == null))
            _blameBaseMarkdown = Markdown;
        if (data == null) _blameBaseMarkdown = null;
        _blame = data ?? default;
        HideBlameCard();
        _author.Children.Clear();
        _author.IsVisible = false;
        _blameButtonHost.Child = null;
        _blameButtonHost.IsVisible = false;
        _blameCardTarget = null;
        if (_current != _editingBlock) _editingBlock = null;
        if (_current == null || _current == _editingBlock || _current.Tail ||
            string.IsNullOrWhiteSpace(_current.Model.Text) || _blame.ValueKind != JsonValueKind.Object) return;
        var lines = _blame.GetProperty("lines");
        var line = LineOf(_current);
        bool locallyEdited = _blameBaseMarkdown != null && _blameBaseMarkdown != Markdown &&
            IsLineLocallyEdited(line);
        JsonElement commit = default;
        bool uncommitted = locallyEdited;
        if (!uncommitted)
        {
            if (line < 0 || line >= lines.GetArrayLength()) uncommitted = _blameBaseMarkdown != null && Markdown != _blameBaseMarkdown;
            else
            {
                int index = lines[line].GetInt32();
                var commits = _blame.GetProperty("commits");
                if (index < 0 || index >= commits.GetArrayLength()) return;
                commit = commits[index];
                uncommitted = commit.GetProperty("uncommitted").GetBoolean();
            }
        }
        string Read(string key) => commit.ValueKind == JsonValueKind.Object && commit.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";
        static string Shorten(string s, int max) => s.Length > max ? s[..(max - 1)].TrimEnd() + "…" : s;
        if (!uncommitted && (commit.ValueKind != JsonValueKind.Object || Read("id").Length == 0)) return;
        var summary = Shorten(Read("summary"), 60);
        var text = uncommitted ? Label("Uncommitted", "Sin confirmar") :
            $"{Read("author")}  ·  {Read("when")}  ·  {summary}";
        var id = uncommitted ? "" : Read("id");
        var tooltip = uncommitted ? Label("This text has changed since the last commit.", "Este texto ha cambiado desde el último commit.") : Read("message");
        var link = EditorControls.Tool("NativeBlame", text, tooltip, () =>
        {
            HideBlameCard();
            Command?.Invoke("showCommit", id);
        });
        link.FontSize = 12;
        link.Opacity = 0.68;
        link.Padding = new Thickness(6, 1);
        link.MinHeight = 20;
        link.ContextMenu = Ui.Menu(
            Ui.Entry(uncommitted ? Label("Show changes", "Ver cambios") : Label("Show commit", "Ver commit"), "Diff", () => Command?.Invoke("showCommit", id)),
            Ui.Entry(Label("Topic history", "Historial del tema"), "History", () => Command?.Invoke("topicHistory", "")),
            Ui.Entry(Label("Hide blame", "Ocultar el blame en línea"), "Hidden", () => Command?.Invoke("toggleBlame", "")));
        _blameCardTarget = (commit, uncommitted);
        link.PointerEntered += (_, _) =>
        {
            _blameHoverTimer?.Dispose();
            _blameHoverTimer = DispatcherTimer.RunOnce(ShowBlameCard, TimeSpan.FromMilliseconds(300));
        };
        link.PointerExited += (_, _) => ScheduleHideBlameCard();
        _blameButtonHost.Child = link;
        _blameButtonHost.IsVisible = true;
        PositionInlineBlame();
        Dispatcher.UIThread.Post(PositionInlineBlame, DispatcherPriority.Loaded);
    }

    private void PositionInlineBlame()
    {
        if (!_blameButtonHost.IsVisible || _blameButtonHost.Child is not Control link || _current is not { } field) return;
        double viewWidth = Viewport.Width > 0 ? Viewport.Width : Bounds.Width > 0 ? Bounds.Width : 760;
        double rightEdge = Math.Max(140, viewWidth - 16);
        Point anchorTopLeft;
        double lineBottom;
        double lineEndX;
        if (field.Box is { } box && box.LayoutForNavigation is { } layout &&
            box.TranslatePoint(default, _selectionLayer) is { } boxOrigin)
        {
            int endIdx = field.Model.Text.IndexOf('\n');
            if (endIdx < 0) endIdx = field.Model.Text.Length;
            var rect = layout.HitTestTextPosition(endIdx);
            anchorTopLeft = new Point(boxOrigin.X, boxOrigin.Y + rect.Top);
            lineEndX = boxOrigin.X + rect.Right + 14;
            lineBottom = boxOrigin.Y + rect.Bottom;
        }
        else if (field.Slot.Control is { } ctrl && ctrl.TranslatePoint(default, _selectionLayer) is { } slotOrigin)
        {
            anchorTopLeft = slotOrigin;
            lineEndX = slotOrigin.X + ctrl.Bounds.Width + 12;
            lineBottom = slotOrigin.Y + ctrl.Bounds.Height;
        }
        else
        {
            Canvas.SetLeft(_blameButtonHost, 12);
            Canvas.SetTop(_blameButtonHost, 4);
            return;
        }

        double availableInline = rightEdge - lineEndX;
        if (availableInline >= 110)
        {
            link.MaxWidth = availableInline;
            Canvas.SetLeft(_blameButtonHost, lineEndX);
            Canvas.SetTop(_blameButtonHost, Math.Max(0, anchorTopLeft.Y));
        }
        else
        {
            double maxBelow = Math.Max(100, rightEdge - anchorTopLeft.X);
            link.MaxWidth = maxBelow;
            _blameButtonHost.Measure(new Size(maxBelow, double.PositiveInfinity));
            double x = Math.Max(anchorTopLeft.X, rightEdge - _blameButtonHost.DesiredSize.Width);
            Canvas.SetLeft(_blameButtonHost, x);
            Canvas.SetTop(_blameButtonHost, lineBottom + 2);
        }
    }

    private void ShowBlameCard()
    {
        if (_blameCardTarget is not { } info || !_blameButtonHost.IsVisible) return;
        HideDiagnostic();
        var (commit, uncommitted) = info;
        string Read(string key) => commit.ValueKind == JsonValueKind.Object && commit.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";
        var id = uncommitted ? "" : Read("id");
        var stack = new StackPanel { Spacing = 6 };
        var head = new WrapPanel { ItemSpacing = 6, LineSpacing = 4 };
        if (uncommitted)
        {
            head.Children.Add(new TextBlock { Text = Label("Not committed yet", "Sin guardar en una versión"), FontWeight = FontWeight.SemiBold });
            stack.Children.Add(head);
            stack.Children.Add(new TextBlock
            {
                Text = Label("This text has changed since the last commit.", "Este texto ha cambiado desde el último commit."),
                TextWrapping = TextWrapping.Wrap, Opacity = 0.85
            });
        }
        else
        {
            var personIcon = Ui.Render("Person", "");
            personIcon.Width = personIcon.Height = 15;
            personIcon.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(personIcon);
            head.Children.Add(new TextBlock { Text = Read("author"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var when = Read("when");
            var date = Read("date");
            var meta = string.IsNullOrEmpty(date) ? when : $"{when} ({date})";
            head.Children.Add(new TextBlock { Text = meta, Opacity = 0.7, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            stack.Children.Add(head);
            var message = Read("message");
            if (string.IsNullOrEmpty(message)) message = Read("summary");
            if (!string.IsNullOrEmpty(message))
                stack.Children.Add(new TextBlock { Name = "BlameCardMessage", Text = message, TextWrapping = TextWrapping.Wrap });
            var shortHash = Read("short");
            if (string.IsNullOrEmpty(shortHash) && id.Length >= 7) shortHash = id[..7];
            if (!string.IsNullOrEmpty(shortHash))
                stack.Children.Add(new TextBlock { Text = shortHash, FontFamily = MonoFont, FontSize = 11.5, Opacity = 0.72 });
        }

        var actions = new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Margin = new Thickness(0, 2, 0, 0) };
        Button ActionBtn(string name, string iconName, string label, string cmd, string target)
        {
            var icon = Ui.Render(iconName, "");
            icon.Width = icon.Height = 14;
            var btn = new Button
            {
                Name = name,
                Padding = new Thickness(7, 3),
                MinHeight = 24,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 5,
                    Children = { icon, new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center } }
                }
            };
            AutomationProperties.SetName(btn, label);
            btn.Click += (_, _) =>
            {
                HideBlameCard();
                Command?.Invoke(cmd, target);
            };
            return btn;
        }
        actions.Children.Add(ActionBtn("BlameShowCommit", "Diff",
            uncommitted ? Label("Show changes", "Mostrar los cambios") : Label("Show this commit", "Mostrar este commit"),
            "showCommit", id));
        actions.Children.Add(ActionBtn("BlameTopicHistory", "History",
            Label("Topic history", "Historial del tema"),
            "topicHistory", ""));
        actions.Children.Add(ActionBtn("BlameHide", "Hidden",
            Label("Hide inline blame", "Ocultar el blame en línea"),
            "toggleBlame", ""));
        stack.Children.Add(actions);

        _blameCard.Background = this.FindResource("Canvas") as IBrush;
        _blameCard.BorderBrush = this.FindResource("Line") as IBrush;
        AutomationProperties.SetName(_blameCard, Label("Inline blame details", "Detalles de autoría en línea"));
        _blameCard.Child = stack;
        _blameCard.IsVisible = true;
        _blameCard.MaxWidth = Math.Min(520, Math.Max(180, Bounds.Width - 16));
        _blameCard.Measure(Size.Infinity);
        var cardSize = _blameCard.DesiredSize;
        double viewWidth = Viewport.Width > 0 ? Viewport.Width : Bounds.Width > 0 ? Bounds.Width : 760;
        double viewHeight = Viewport.Height > 0 ? Viewport.Height : Bounds.Height > 0 ? Bounds.Height : 500;
        double anchorLeft = Canvas.GetLeft(_blameButtonHost);
        double anchorTop = Canvas.GetTop(_blameButtonHost);
        double anchorHeight = Math.Max(20, _blameButtonHost.Bounds.Height);
        if (double.IsNaN(anchorLeft)) anchorLeft = 12;
        if (double.IsNaN(anchorTop)) anchorTop = 12;
        double left = Math.Max(4, Math.Min(anchorLeft, viewWidth - cardSize.Width - 8));
        double top = anchorTop + anchorHeight + 4 + cardSize.Height <= Offset.Y + viewHeight
            ? anchorTop + anchorHeight + 4
            : Math.Max(Offset.Y + 4, anchorTop - cardSize.Height - 4);
        Canvas.SetLeft(_blameCard, left);
        Canvas.SetTop(_blameCard, top);
    }

    private bool IsLineLocallyEdited(int line)
    {
        if (_blameBaseMarkdown == null || line < 0) return false;
        static ReadOnlySpan<char> LineSlice(string text, int target)
        {
            int pos = 0;
            for (int i = 0; i < target; i++)
            {
                int nl = text.IndexOf('\n', pos);
                if (nl < 0) return default;
                pos = nl + 1;
            }
            int end = text.IndexOf('\n', pos);
            var span = end < 0 ? text.AsSpan(pos) : text.AsSpan(pos, end - pos);
            return span.EndsWith('\r') ? span[..^1] : span;
        }
        return !LineSlice(Markdown, line).SequenceEqual(LineSlice(_blameBaseMarkdown, line));
    }

    internal PreviewScroll.Offset Position()
    {
        var top = Offset.Y < 1;
        var bottom = Offset.Y + Viewport.Height >= Extent.Height - 1;
        if (_slots.Count == 0) return new(0, top, bottom);
        int slotIdx = FindSlotAtY(Math.Max(0, Offset.Y - _page.Margin.Top));
        double viewTop = Math.Max(0, Offset.Y - _page.Margin.Top);
        for (int s = slotIdx; s < _slots.Count; s++)
        {
            var slot = _slots[s];
            if (slot.FieldCount == 0) continue;
            if (slot.TableState is { } vt && vt.Bands.Count > 0)
            {
                double localY = Math.Max(0, viewTop - (slot.Top + 18));
                int bIdx = vt.FindBandIndexAtY(localY);
                for (int b = bIdx; b < vt.Bands.Count; b++)
                {
                    var band = vt.Bands[b];
                    if (band.FieldCount == 0) continue;
                    var field = _fields[band.FirstField];
                    if (field.Box is { } box && box.TranslatePoint(default, this) is { } p)
                    {
                        if (p.Y + box.Bounds.Height <= 0) continue;
                        return new(LineOf(field), top, bottom);
                    }
                    return new(LineOf(field), top, bottom);
                }
                continue;
            }
            for (int i = 0; i < slot.FieldCount; i++)
            {
                var field = _fields[slot.FirstField + i];
                if (field.Box is { } box && box.TranslatePoint(default, this) is { } p)
                {
                    if (p.Y + box.Bounds.Height <= 0) continue;
                    return new(LineOf(field), top, bottom);
                }
                return new(LineOf(field), top, bottom);
            }
        }
        return new(0, top, bottom);
    }

    internal void Scroll(PreviewScroll.Offset position)
    {
        if (position.Top) { ScrollToHome(); SyncViewport(); return; }
        if (position.Bottom) { ScrollToEnd(); SyncViewport(); return; }
        var field = _fields.LastOrDefault(f => !f.Tail && LineOf(f) <= position.Line);
        if (field == null) return;
        if (field.Box is { } box && box.TranslatePoint(default, this) is { } p)
            Offset = new(0, Math.Max(0, Offset.Y + p.Y - 8));
        else if (field.Slot.TableState is { } vt && field.Cell is { } cell && vt.Bands.Count > 0)
            Offset = new(0, Math.Max(0, field.Slot.Top + 18 + vt.BandForRow(cell.Row).Top + _page.Margin.Top - 8));
        else
            Offset = new(0, Math.Max(0, field.Slot.Top + _page.Margin.Top - 8));
        SyncViewport();
    }
}
