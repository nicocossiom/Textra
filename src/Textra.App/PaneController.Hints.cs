using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Controls.Primitives.PopupPositioning;

namespace Textra.App;

internal sealed partial class PaneController
{
    private Popup? _hints;
    internal WrapPanel? HintRows { get; private set; }

    internal void EditorHints(string prefix, bool visible)
    {
        if (_showHints) return;
        if (visible && shell.ActiveSurface == null) ShowHints("editor", prefix);
        else HideHints();
    }

    private void HideHints()
    {
        _hints?.Close();
        _hints = null;
        HintRows = null;
    }

    private void ShowHints(string pane, string prefix)
    {
        HideHints();
        var owner = pane == "editor" ? TopLevel.GetTopLevel(shell.ActiveEditor.Control) : shell;
        if (owner is not Window { IsVisible: true } window) return;
        var entries = new Dictionary<char, string>();
        foreach (var command in shell.Actions.Router.Bindings(pane, shell.CurrentPanel, shell.CurrentSettings))
        {
            var sequence = Sequence(command);
            if (!sequence.StartsWith(prefix, StringComparison.Ordinal) || sequence.Length <= prefix.Length) continue;
            var key = sequence[prefix.Length];
            var next = prefix + key;
            entries[key] = sequence == next ? command.Name : "+ " + GroupLabel(next);
        }
        if (entries.Count == 0) return;
        var rows = new WrapPanel { MaxWidth = Math.Clamp(window.ClientSize.Width - 64, 0, 720) };
        foreach (var (key, label) in entries)
        {
            var badge = new Border
            {
                Padding = new Thickness(7, 2), CornerRadius = new CornerRadius(4),
                Child = new TextBlock { Name = "HintKey", Text = Pretty(key.ToString()) }
            };
            badge.Bind(Border.BackgroundProperty, badge.GetResourceObservable("Raised"));
            rows.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8, Width = 232, Margin = new Thickness(4),
                Children = { badge, new TextBlock { Name = "HintLabel", Text = label, VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 192, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis } }
            });
        }
        var card = new Border
        {
            Name = "LeaderHints", IsHitTestVisible = false, CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1), Padding = new Thickness(14),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Child = new StackPanel { Spacing = 6, Children = { Dialogs.Text(Pretty(shell.CurrentSettings.LeaderKey + prefix), "label"), rows } }
        };
        card.Classes.Add("floating-card");
        HintRows = rows;
        var popup = _hints = BrowserPopup.Create(window, card, anchor: PopupAnchor.Bottom, gravity: PopupGravity.Top);
        popup.VerticalOffset = -28;
        popup.Closed += (_, _) =>
        {
            if (_hints != popup) return;
            _hints = null;
            HintRows = null;
        };
        popup.Open();
    }

    private static string Pretty(string keys) => keys.Replace(' ', '␣');
    private static string GroupLabel(string path) => path switch
    {
        "w" => L.T("Vim_Panes"), "p" => L.T("Settings_Preview"),
        "i" => L.T("CommandGroup_Insert"), "t" => L.T("CommandGroup_Topics"),
        _ => Pretty(path)
    };
}
