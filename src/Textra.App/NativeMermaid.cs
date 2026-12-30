using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace Textra.App;

// Mermaid completion works entirely on the diagram body, without the Markdown fence.
internal static class NativeMermaid
{
    private static readonly string[] Types = ("flowchart graph sequenceDiagram stateDiagram-v2 classDiagram erDiagram gantt pie mindmap " +
        "timeline journey gitGraph quadrantChart xychart-beta requirementDiagram C4Context C4Container sankey-beta kanban " +
        "architecture-beta block-beta packet-beta radar-beta treemap-beta").Split(' ');
    private static readonly Dictionary<string, string[]> Words = new()
    {
        ["flowchart"] = ["LR", "TD", "TB", "RL", "BT", "subgraph", "end", "direction", "classDef", "class", "style", "linkStyle", "click", "-->", "---", "-.->", "==>", "-->|text|", "<-->", "--o", "--x"],
        ["sequenceDiagram"] = ["participant", "actor", "as", "autonumber", "activate", "deactivate", "Note left of", "Note right of", "Note over", "loop", "alt", "else", "opt", "par", "and", "critical", "break", "rect", "box", "end", "->>", "-->>", "->", "-->", "-x", "-)"],
        ["stateDiagram-v2"] = ["state", "[*]", "note left of", "note right of", "end note", "direction", "<<choice>>", "<<fork>>", "<<join>>", "-->"],
        ["classDiagram"] = ["class", "namespace", "direction", "<<interface>>", "<<abstract>>", "<<enumeration>>", "note for", "<|--", "*--", "o--", "-->", "..>", "..|>"],
        ["erDiagram"] = ["PK", "FK", "UK", "string", "int", "date", "boolean", "||--o{", "||--||", "}o--o{"],
        ["gantt"] = ["title", "dateFormat", "axisFormat", "section", "excludes", "weekends", "todayMarker", "done", "active", "crit", "milestone", "after"],
        ["pie"] = ["title", "showData"], ["mindmap"] = ["root"], ["timeline"] = ["title", "section"],
        ["journey"] = ["title", "section"], ["gitGraph"] = ["commit", "branch", "checkout", "merge", "cherry-pick", "id:", "tag:"],
        ["quadrantChart"] = ["title", "x-axis", "y-axis", "quadrant-1", "quadrant-2", "quadrant-3", "quadrant-4"],
        ["xychart-beta"] = ["title", "x-axis", "y-axis", "bar", "line"]
    };

    private static string Type(string text) => text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l =>
        l.Length > 0 && !l.StartsWith("%%"))?.Split(' ', '\t')[0] switch
    {
        "graph" => "flowchart", "stateDiagram" => "stateDiagram-v2", var value => value ?? ""
    };

    internal static (int Start, string[] Options) Suggestions(string text, int caret)
    {
        string before = text[..caret];
        var prefix = Regex.Match(before, @"[-=.<|*}]+$|[\w-]+$").Value;
        var start = caret - prefix.Length;
        var type = Type(before[..start]);
        var nodes = Regex.Matches(text, @"(?m)^\s*(?:(?:participant|actor|class|state)\s+)?([\w]+)(?=\s*(?:[\[({]|--|->|$))")
            .Select(m => m.Groups[1].Value);
        IEnumerable<string> choices = type == "" ? Types : Words.GetValueOrDefault(type, []).Concat(nodes);
        return (start, choices.Where(w => w.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && w != prefix)
            .Distinct().Take(32).ToArray());
    }

    internal static List<NativeHighlight.Token> Colors(string text, bool dark)
    {
        var words = Words.GetValueOrDefault(Type(text), []);
        List<NativeHighlight.Token> tokens = [];
        foreach (Match m in Regex.Matches(text, "%%[^\\n]*|\"[^\"\\n]*\"|[-=.<|]+[>ox)]*|[\\w-]+"))
        {
            IBrush? color = m.Value.StartsWith("%%") ? Brushes.SeaGreen :
                m.Value.StartsWith('"') ? dark ? Brushes.LightSalmon : Brushes.SaddleBrown :
                words.Contains(m.Value) || Types.Contains(m.Value) ? dark ? Brushes.SkyBlue : Brushes.RoyalBlue : null;
            if (color != null) tokens.Add(new(m.Index, m.Length, color));
        }
        return tokens;
    }

    internal static bool IsCompleting(VisualField box) => box.Classes.Contains("suggesting");

    internal static void Complete(VisualField box)
    {
        var list = new ListBox { MinWidth = 160, MaxHeight = 170 };
        var popup = new Popup { PlacementTarget = box, Placement = PlacementMode.BottomEdgeAlignedLeft, Child = list };
        popup.Opened += (_, _) => box.Classes.Add("suggesting");
        popup.Closed += (_, _) => box.Classes.Remove("suggesting");
        int start = 0;
        void Suggest(bool force)
        {
            if (!box.IsFocused || box.IsReadOnly || box.SelectionStart != box.SelectionEnd) { popup.Close(); return; }
            var options = Suggestions(box.Model.Text, box.CaretIndex);
            start = options.Start;
            if ((!force && start == box.CaretIndex) || options.Options.Length == 0) { popup.Close(); return; }
            list.ItemsSource = options.Options;
            list.SelectedIndex = 0;
            popup.Open();
        }
        void Pick()
        {
            var word = list.SelectedItem as string;
            popup.Close();
            if (word == null || start > box.CaretIndex) return;
            int end = box.CaretIndex;
            box.Focus();
            box.SelectionStart = start;
            box.SelectionEnd = end;
            box.SelectedText = word;
        }
        box.TextChanged += (_, _) => Dispatcher.UIThread.Post(() => Suggest(false));
        box.DetachedFromVisualTree += (_, _) => popup.Close();
        box.LostFocus += (_, _) => Dispatcher.UIThread.Post(() => { if (!list.IsKeyboardFocusWithin) popup.Close(); });
        list.PointerReleased += (_, _) => Pick();
        box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control) Suggest(true);
            else if (!popup.IsOpen) return;
            else if (e.Key == Key.Escape) popup.Close();
            else if (e.Key is Key.Enter or Key.Tab) Pick();
            else if (e.Key is Key.Up or Key.Down)
            {
                list.SelectedIndex = (list.SelectedIndex + (e.Key == Key.Down ? 1 : -1) + list.ItemCount) % list.ItemCount;
                list.ScrollIntoView(list.SelectedIndex);
            }
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }
}
