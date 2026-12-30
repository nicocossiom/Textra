using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DiffPlex;
using DiffPlex.Chunkers;
using Textra.Engine;

namespace Textra.App;

internal sealed partial class GitWorkspace
{
    internal void SetGutter(bool enabled)
    {
        shell.CurrentSettings.GitGutter = enabled;
        shell.CurrentSettings.Save();
        RefreshGutters();
    }

    private void RefreshGutters()
    {
        foreach (var group in shell.TabGroups.Groups)
            if (group.Editor is EditorHost editor) editor.RefreshGutter();
    }

    internal async Task<string?> ReadGutterBase(string topic)
    {
        if (!shell.CurrentSettings.GitGutter || Git is not { } git || shell.Session.ActiveManual == null) return null;
        var file = shell.Session.FileOf(topic);
        var head = await git.Head();
        string path = Path.GetRelativePath(await git.Root(), file).Replace('\\', '/');
        if (path.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(path)) return null;
        var files = head == null ? new Dictionary<string, string>() : await git.Contents(head, [path]);
        if (!files.TryGetValue(path, out var text))
        {
            // Only treat a missing blob as an addition if Git reports a new file.
            if (!(await git.ChangeList()).Any(c => c.Path == path && c.Status is 'A' or '?')) return null;
            return "";
        }
        return SourceText.Analyze(text.Replace("\r\n", "\n").TrimStart('\uFEFF')).Body;
    }
}

internal sealed record EditorChange(int Line, int Count, int Offset, string Before, string After, int OldLine, int OldCount)
{
    internal string Revert(string body) => body.Remove(Offset, After.Length).Insert(Offset, Before);
    internal string Preview(string value) => string.IsNullOrWhiteSpace(value) ? L.T("Git_Blank") : value.TrimEnd('\r', '\n');
    internal string Kind => Before.Length == 0 ? "Added" : After.Length == 0 ? "Deleted" : "Modified";
    internal static List<EditorChange> Compare(string original, string current)
    {
        if (original == current) return [];
        var diff = new Differ().CreateDiffs(original, current, false, false, LineEndingsPreservingChunker.Instance);
        var changes = new List<EditorChange>();
        int line = 0, offset = 0;
        foreach (var block in diff.DiffBlocks)
        {
            while (line < block.InsertStartB) offset += diff.PiecesNew[line++].Length;
            // DiffPlex groups adjacent replacements and insertions into a single run.
            // Keep the paired lines blue and let surplus lines be reverted independently.
            int removed = block.DeleteCountA, added = block.InsertCountB;
            int paired = Math.Min(removed, added);
            void Add(int skip, int oldCount, int newCount)
            {
                string before = string.Concat(diff.PiecesOld.Skip(block.DeleteStartA + skip).Take(oldCount));
                string after = string.Concat(diff.PiecesNew.Skip(block.InsertStartB + skip).Take(newCount));
                changes.Add(new(block.InsertStartB + skip, newCount, offset, before, after,
                    block.DeleteStartA + skip, oldCount));
                offset += after.Length;
                line += newCount;
            }
            if (paired > 0 && removed != added &&
                diff.PiecesOld[block.DeleteStartA + paired - 1].EndsWith('\n') &&
                diff.PiecesNew[block.InsertStartB + paired - 1].EndsWith('\n'))
            {
                Add(0, paired, paired);
                Add(paired, removed - paired, added - paired);
            }
            else Add(0, removed, added);
        }
        return changes;
    }
}

internal sealed partial class NativeVisualEditor
{
    internal (double Top, double Bottom)? ChangeBounds(EditorChange change, Visual target)
    {
        if (_fields.Count == 0) return null;
        int Find(int offset)
        {
            int low = 0, high = _fields.Count - 1;
            while (low < high)
            {
                int mid = (low + high) / 2;
                if (_fields[mid].End < offset) low = mid + 1;
                else high = mid;
            }
            return low;
        }
        var first = _fields[Find(change.Offset)];
        var last = _fields[Find(change.Offset + Math.Max(0, change.After.AsSpan().TrimEnd("\r\n").Length - 1))];
        if (_page.TranslatePoint(default, target) is not { } origin) return null;
        double Top(Field f) => f.Box?.TranslatePoint(default, target)?.Y ?? origin.Y + f.Slot.Top;
        double Bottom(Field f) => f.Box?.TranslatePoint(new Point(0, f.Box.Bounds.Height), target)?.Y
            ?? origin.Y + f.Slot.Top + f.Slot.Height;
        if (change.Count == 0 && change.Offset > first.End) return (Bottom(first), Bottom(first));
        return (Top(first), Bottom(last));
    }

    internal void RevertChange(EditorChange change)
    {
        if (!TryStructuralEdit(change.Revert(Markdown))) return;
        NavigateLine(change.Line, true);
        Schedule();
    }
}

internal sealed partial class EditorHost
{
    internal Func<string, Task<string?>>? ReadBaseline;
    private readonly Canvas _gutter = new()
    {
        Width = 12, HorizontalAlignment = HorizontalAlignment.Left, ClipToBounds = true,
        ZIndex = 5, IsVisible = false
    };
    private readonly DispatcherTimer _changeDelay = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private string? _baseline, _compared;
    private List<EditorChange> _changes = [];
    private int _revision, _baselineRequest;
    private Flyout? _changePopup;

    private void InitializeGutter()
    {
        _host.Children.Add(_gutter);
        _native.BodyEdited += () => QueueChanges(editing: true);
        _native.ScrollChanged += (_, _) => PositionChanges();
        _gutter.SizeChanged += (_, _) => PositionChanges();
        _changeDelay.Tick += async (_, _) =>
        {
            _changeDelay.Stop();
            if (_baseline is not { } original) return;
            var revision = _revision;
            var text = CurrentBody;
            var result = await Task.Run(() => EditorChange.Compare(original, text));
            if (revision != _revision) return;
            _compared = text;
            _changes = result;
            _gutter.IsHitTestVisible = true;
            PositionChanges();
        };
    }

    private string CurrentBody => InSource ? _source!.Text : _native.Markdown;

    private void ResetGutter()
    {
        _baselineRequest++;
        _baseline = null;
        QueueChanges();
    }

    internal async void RefreshGutter()
    {
        if (ReadBaseline == null || _loaded.ValueKind != System.Text.Json.JsonValueKind.Object) return;
        var request = ++_baselineRequest;
        string? value;
        try { value = await ReadBaseline(_loaded.GetProperty("topic").GetString()!); }
        catch (Exception ex) when (ex is GitError or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            MainWindow.Register("Git gutter: " + ex.Message);
            value = null;
        }
        if (request != _baselineRequest || _baseline == value) return;
        _baseline = value;
        QueueChanges();
    }

    private void QueueChanges(bool editing = false)
    {
        if (editing && _baseline == null) return;
        _revision++;
        _changePopup?.Hide();
        _changePopup = null;
        _changeDelay.Stop();
        _compared = null;
        // Keep the last paint during a typing burst, but never let it act on stale offsets.
        _gutter.IsHitTestVisible = false;
        if (!editing)
        {
            _changes.Clear();
            _gutter.Children.Clear();
        }
        _gutter.IsVisible = _baseline != null;
        if (_baseline != null) _changeDelay.Start();
    }

    private (double Top, double Bottom)? SourceBounds(EditorChange change)
    {
        var view = _source!.TextArea.TextView;
        if (!view.VisualLinesValid || view.TranslatePoint(default, _gutter) is not { } origin) return null;
        var doc = _source.Document;
        int first = Math.Min(change.Line + 1, doc.LineCount);
        int next = first + Math.Max(1, change.Count);
        double y = origin.Y - view.ScrollOffset.Y;
        if (change.Line >= doc.LineCount) return (y + view.DocumentHeight, y + view.DocumentHeight);
        return (y + view.GetVisualTopByDocumentLine(first),
            y + (next <= doc.LineCount ? view.GetVisualTopByDocumentLine(next) : view.DocumentHeight));
    }

    private void PositionChanges()
    {
        if (_compared == null || !_gutter.IsVisible) return;
        int visible = 0;
        var groups = new List<(double Top, double Bottom, List<EditorChange> Changes)>();
        foreach (var change in _changes)
        {
            var bounds = InSource ? SourceBounds(change) : _native.ChangeBounds(change, _gutter);
            if (bounds == null) continue;
            var (top, bottom) = bounds.Value;
            if (change.Count == 0) { top -= 4; bottom = top + 9; }
            if (bottom <= 0 || top >= _gutter.Bounds.Height) continue;
            top = Math.Max(0, top);
            bottom = Math.Max(top + 8, Math.Min(_gutter.Bounds.Height, bottom));
            if (groups.Count > 0 && groups[^1].Bottom > top)
            {
                var prior = groups[^1];
                prior.Changes.Add(change);
                groups[^1] = (prior.Top, Math.Max(prior.Bottom, bottom), prior.Changes);
            }
            else groups.Add((top, bottom, [change]));
        }
        foreach (var group in groups)
        {
            if (visible == _gutter.Children.Count)
            {
                var button = new Button
                {
                    Name = "GitChange" + visible, Width = 12, MinWidth = 0, MinHeight = 0,
                    Padding = default, BorderThickness = default, Background = Brushes.Transparent,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Stretch, Focusable = false,
                    Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
                };
                button.Click += (_, _) => Review(button);
                _gutter.Children.Add(button);
            }
            var marker = (Button)_gutter.Children[visible++];
            if (marker.Tag is not List<EditorChange> old || !old.SequenceEqual(group.Changes))
            {
                marker.Tag = group.Changes;
                var stripe = new Grid();
                foreach (var c in group.Changes)
                {
                    stripe.RowDefinitions.Add(new RowDefinition(GridLength.Star));
                    var bar = new Border
                    {
                        Width = c.Kind == "Deleted" ? 11 : 4, CornerRadius = new CornerRadius(2),
                        Background = c.Kind switch { "Added" => Brushes.SeaGreen, "Deleted" => Brushes.IndianRed, _ => Brushes.DodgerBlue }
                    };
                    Grid.SetRow(bar, stripe.Children.Count);
                    stripe.Children.Add(bar);
                }
                marker.Content = stripe;
                var label = string.Join(", ", group.Changes.Select(c => L.T("Gutter_" + c.Kind)).Distinct());
                ToolTip.SetTip(marker, label);
                Avalonia.Automation.AutomationProperties.SetName(marker, label);
            }
            marker.Height = group.Bottom - group.Top;
            Canvas.SetTop(marker, group.Top);
        }
        while (_gutter.Children.Count > visible) _gutter.Children.RemoveAt(visible);
    }

    private bool _renderChanges;

    private void Review(Button button)
    {
        if (button.Tag is not List<EditorChange> changes || _compared == null) return;
        var revision = _revision;
        var snapshot = _compared;
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(2), MaxWidth = Math.Clamp(_host.Bounds.Width - 64, 180, 330) };
        _changePopup?.Hide();
        var flyout = _changePopup = new Flyout { Content = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Clamp(_host.Bounds.Height - 40, 180, 520) } };
        var sections = new List<(Border Box, string Text)>();
        var segments = new StackPanel { Orientation = Orientation.Horizontal };
        void Paint()
        {
            foreach (var (box, value) in sections)
                box.Child = _renderChanges && !string.IsNullOrWhiteSpace(value)
                    ? NativeDiffView.RenderFragment(value, _loaded.TryGetProperty("base", out var folder) ? folder.GetString() : null)
                    : new SelectableTextBlock { Text = string.IsNullOrWhiteSpace(value) ? L.T("Git_Blank") : value,
                        FontSize = 12, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas") };
            foreach (var option in segments.Children.OfType<Button>())
                option.Classes.Set("format-active", (bool)option.Tag! == _renderChanges);
        }
        foreach (bool rendered in new[] { true, false })
        {
            var option = EditorControls.Tool(rendered ? "GutterVisual" : "GutterSource",
                Ui.Render(rendered ? "View" : "Source"), Diff.Label(rendered ? "RenderedTip" : "SourceTip"),
                () => { _renderChanges = rendered; Paint(); });
            option.Tag = rendered;
            option.Width = 28;
            option.Height = 24;
            option.Padding = new Thickness(3);
            option.CornerRadius = default;
            segments.Children.Add(option);
        }
        var pair = new Border { Child = segments, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), ClipToBounds = true };
        pair.Bind(Border.BorderBrushProperty, pair.GetResourceObservable("PanelEdge"));
        foreach (var change in changes)
        {
            var header = new DockPanel();
            if (change == changes[0])
            {
                DockPanel.SetDock(pair, Dock.Right);
                header.Children.Add(pair);
            }
            header.Children.Add(new TextBlock { Text = L.T("Gutter_" + change.Kind) + " · " + (change.Line + 1),
                FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,12,0) });
            panel.Children.Add(header);
            void Section(string key, string text, Color color)
            {
                if (text.Length == 0) return;
                panel.Children.Add(Dialogs.Text(L.T(key), "muted small"));
                var box = new Border { Background = new SolidColorBrush(color, 0.15), Padding = new Thickness(5) };
                sections.Add((box, text.Trim('\r', '\n')));
                panel.Children.Add(box);
            }
            Section("Gutter_Before", change.Before, Colors.IndianRed);
            Section("Gutter_After", change.After, Colors.SeaGreen);
            var revert = Dialogs.Button(L.T("Gutter_Revert"), () =>
            {
                flyout.Hide();
                if (revision != _revision || snapshot != CurrentBody) return;
                if (InSource)
                {
                    _source!.Document.Replace(change.Offset, change.After.Length, change.Before);
                    _source.Focus();
                }
                else _native.RevertChange(change);
            });
            revert.Name = "RevertGitChange" + change.Line;
            revert.Padding = new Thickness(7, 3);
            revert.MinHeight = 24;
            revert.FontSize = 12;
            panel.Children.Add(revert);
        }
        Paint();
        flyout.ShowAt(button);
    }
}
