using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Textra.Engine;

namespace Textra.App;

// Index each snapshot once so topic switches and underlines only visit that topic's diagnostics.
internal sealed class ProblemIndex(List<Problem> problems)
{
    internal List<Problem> All { get; } = problems;
    internal ProblemCounts Totals { get; } = ProblemCounts.For(problems);
    private readonly Dictionary<string, List<Problem>> _topics = problems.GroupBy(p => p.Topic)
        .ToDictionary(g => g.Key, g => g.ToList());

    internal IReadOnlyList<Problem> Topic(string? path) =>
        !string.IsNullOrEmpty(path) && _topics.TryGetValue(path, out var rows) ? rows : [];
}

internal readonly record struct ProblemCounts(int Errors, int Warnings, int Notes, int Spelling)
{
    internal static ProblemCounts For(IReadOnlyList<Problem> rows)
    {
        int errors = 0, warnings = 0, spelling = 0;
        foreach (var p in rows)
            if (p.Kind == ProblemKinds.Spelling) spelling++;
            else if (p.Severity == Severity.Error) errors++;
            else if (p.Severity == Severity.Warning) warnings++;
        return new(errors, warnings, rows.Count - errors - warnings - spelling, spelling);
    }
}

/// <summary>Only realized rows allocate controls, menus or image thumbnails.</summary>
internal sealed class ProblemList
{
    private readonly ListBox _list;
    private readonly Func<Problem, Control?> _fix;
    private readonly Func<Problem, ContextMenu> _menu;
    private Manual? _manual;
    private int _grouping;
    private sealed record Heading(string Label, bool Empty = false, bool Filtered = false);

    public ProblemList(ListBox list, Func<Problem, Control?> fix, Func<Problem, ContextMenu> menu)
    {
        _list = list;
        _fix = fix;
        _menu = menu;
        list.Focusable = true;
        list.ContainerPrepared += (_, e) =>
        {
            if (e.Container is ListBoxItem item) Prepare(item, list.Items[e.Index]!);
        };
        list.ContainerClearing += (_, e) =>
        {
            if (e.Container is not ListBoxItem item) return;
            ToolTip.SetTip(item, null);
            item.ContextMenu = null;
            item.Content = null;
        };
    }

    public Problem? Selected => _list.SelectedItem as Problem;

    public void Show(Manual? manual, IEnumerable<Problem> visible, int grouping, int scopeCount, bool topicOnly, bool vim)
    {
        var restoreFocus = vim && _list.IsKeyboardFocusWithin;
        if (restoreFocus) _list.Focus(NavigationMethod.Tab);
        var previous = Selected;
        _grouping = grouping;
        _manual = manual;
        var rows = new List<object>();
        if (grouping == 0) rows.AddRange(visible);
        else
        {
            string Group(Problem p) => grouping == 2 ? TypeName(p) :
                manual?.Topic(p.Topic)?.Title ?? (p.Topic.Length == 0 ? L.T("Problems_Manual") : p.Topic);
            var groups = visible.GroupBy(Group);
            foreach (var group in groups.OrderBy(g => grouping == 1
                ? manual?.TopicIndex(g.First().Topic) ?? -1
                : -g.Count()))
            {
                rows.Add(new Heading($"{group.Key} ({group.Count()})"));
                rows.AddRange(group);
            }
        }
        if (rows.Count == 0)
        {
            var label = scopeCount > 0 ? L.T("Problems_NoneFiltered") :
                L.T(topicOnly ? "Problems_NoneTopic" : "Problems_None");
            rows.Add(new Heading(label, true, scopeCount > 0));
        }
        _list.ItemsSource = rows;
        if (previous != null) _list.SelectedIndex = rows.IndexOf(previous);
        if (restoreFocus && _list.IsKeyboardFocusWithin) FocusProblem(_list, 0);
    }

    // The list virtualizes its rows. Navigate the items themselves, skipping headings
    // and the empty-state message, then scroll the selected item into view.
    public static bool FocusProblem(ListBox list, int step)
    {
        var index = list.SelectedIndex;
        if (index < 0 || step != 0)
        {
            var direction = step < 0 ? -1 : 1;
            var start = index < 0 ? (direction > 0 ? 0 : list.Items.Count - 1) : index + direction;
            for (int i = start; i >= 0 && i < list.Items.Count; i += direction)
            {
                if (list.Items[i] is not Problem) continue;
                index = i;
                break;
            }
        }
        if (index < 0 || list.Items[index] is not Problem item) return false;
        // Keep a stable focus target while the virtualizing panel realizes the row.
        if (!list.IsKeyboardFocusWithin) list.Focus(NavigationMethod.Tab);
        list.SelectedIndex = index;
        list.ScrollIntoView(index);
        bool Realized() => list.ContainerFromIndex(index) is ListBoxItem row && row.Focus(NavigationMethod.Tab);
        if (!Realized())
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(list.SelectedItem, item) && list.IsKeyboardFocusWithin) Realized();
            }, DispatcherPriority.Loaded);
        return true;
    }

    private void Prepare(ListBoxItem item, object model)
    {
        item.IsEnabled = model is Problem;
        item.Classes.Set("problem", item.IsEnabled);
        if (model is Heading heading)
        {
            item.MinHeight = 0;
            AutomationProperties.SetName(item, heading.Label);
            if (heading.Empty)
            {
                var icon = heading.Filtered ? Ui.Render("Filter", "small muted") : Ui.Render("Check", "small pass");
                icon.Margin = new(0, 0, 8, 0);
                item.Content = new DockPanel { Children = { icon, Dialogs.Text(heading.Label) } };
            }
            else
            {
                var header = new TextBlock { Text = heading.Label, FontWeight = FontWeight.SemiBold, Margin = new(2, 6, 0, 2) };
                header.Classes.Add("small");
                item.Content = header;
            }
            return;
        }
        item.ClearValue(Control.MinHeightProperty);
        var p = (Problem)model;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"), MinHeight = 22 };
        // the location and action columns are the same width in every row
        row.ColumnDefinitions[3].SharedSizeGroup = "lugar";
        row.ColumnDefinitions[4].SharedSizeGroup = "actions";
        if (_grouping == 1) row.Margin = new(10, 0, 0, 0);
        row.Children.Add(Ui.Render(p.Severity == Severity.Error ? "Error" : p.Severity == Severity.Warning ? "Warning" : "Info",
            p.Severity == Severity.Error ? "small fail" : p.Severity == Severity.Warning ? "small busy" : "small muted"));
        if (ProblemImage(p) is { } image && ThumbnailCache.GetOrDecode(image, 60) is { } bitmap)
        {
            var thumbnail = new Image { Height = 20, Width = 30, Margin = new(8, 0, 0, 0), Stretch = Stretch.UniformToFill, Source = bitmap };
            Grid.SetColumn(thumbnail, 1);
            row.Children.Add(thumbnail);
        }
        var message = new TextBlock { Text = ProblemText(p), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0) };
        Grid.SetColumn(message, 2);
        row.Children.Add(message);
        var location = new TextBlock { Text = _manual?.Topic(p.Topic)?.Title ?? (p.Topic.Length == 0 ? L.T("Problems_Manual") : p.Topic), VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0), MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis };
        location.Classes.AddRange(["muted", "small"]);
        // A long title must leave space for the actual message and fix buttons.
        row.SizeChanged += (_, e) => location.MaxWidth = Math.Min(220, e.NewSize.Width / 3);
        Grid.SetColumn(location, 3);
        row.Children.Add(location);
        if (_fix(p) is { } buttons)
        {
            Grid.SetColumn(buttons, 4);
            row.Children.Add(buttons);
        }
        item.Content = row;
        var detail = p.Topic.Length > 0 ? p.Message + "\n" + L.F("Common_AtLine", p.Topic, p.Line + 1) : p.Message;
        ToolTip.SetTip(item, detail);
        AutomationProperties.SetName(item, detail);
        item.ContextMenu = _menu(p);
    }

    /// <summary>A problem's group name when grouping by kind: the message up to the colon.</summary>
    private static string TypeName(Problem p) => p.Kind switch
    {
        ProblemKinds.Spelling => L.T("Problems_KindSpelling"),
        ProblemKinds.MissingCaption => L.T("Problems_KindNoCaption"),
        ProblemKinds.UnusedImage => L.T("Problems_KindUnused"),
        ProblemKinds.MissingImage => L.T("Problems_KindMissing"),
        _ => ProblemText(p) is var t && t.IndexOf(':') is > 0 and var i ? t[..i] : t,
    };

    private static readonly System.Text.RegularExpressions.Regex PathPrefix =
        new(@"(?:\.\./|[\w.-]+/)+([\w.#-]+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The message without paths: the full path stays in the tooltip.</summary>
    private static string ProblemText(Problem p) => p.Kind switch
    {
        ProblemKinds.MissingCaption => L.T("Problems_NoCaption"),
        ProblemKinds.UnusedImage => L.F("Problems_UnusedImage", Path.GetFileName(p.Search)),
        ProblemKinds.MissingImage => L.F("Problems_MissingImage", Path.GetFileName(p.Search)),
        _ => PathPrefix.Replace(p.Message, "$1"),
    };

    private string? ProblemImage(Problem p) => _manual == null ? null : p.Kind switch
    {
        ProblemKinds.MissingCaption or ProblemKinds.BadReference => _manual.FilePath(Paths.Resolve(p.Topic, p.Search)),
        ProblemKinds.UnusedImage => _manual.FilePath(p.Search),
        _ => null,
    };

}
