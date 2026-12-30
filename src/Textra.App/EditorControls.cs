using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Textra.App;

// Each split owns its controls. Formatting always targets the selection in that split.
internal sealed partial class EditorControls
{
    private readonly MainWindow _shell;
    private readonly Group _group;
    internal StackPanel Root { get; } = new();
    private readonly Grid _tools = new() { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(5, 2) };
    private readonly StackPanel _left = Row(), _right = Row();
    private readonly Dictionary<string, Button> _buttons = [];
    private readonly Dictionary<string, List<(string Id, string Label)>> _menus = [];
    private string _block = "";
    private bool? _sourceMode;
    private JsonElement _state;
    private string _sourceIcon = "", _visualIcon = "", _sourceTitle = "", _visualTitle = "";

    internal EditorControls(MainWindow shell, Group group)
    {
        _shell = shell;
        _group = group;
        if (group.Editor is EditorHost editor) editor.NativeChanged += Paint;
        Grid.SetColumn(_right, 1);
        _tools.Children.Add(_left);
        _tools.Children.Add(_right);
        _tools.SizeChanged += (_, _) => Fit();
        Root.Children.Add(_tools);
        var separator = new Border { Height = 1, Margin = new Thickness(9, 1) };
        separator.Bind(Border.BackgroundProperty, separator.GetResourceObservable("Line"));
        separator.Bind(Visual.IsVisibleProperty, _details.GetObservable(Visual.IsVisibleProperty));
        Root.Children.Add(separator);
        Root.Children.Add(_details);
        Root.Children.Add(_search);
        PrepareDetails();
        PrepareSearch();
        DockPanel.SetDock(Root, Dock.Top);
    }

    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal };
    private static string Text(JsonElement item, string key) => item.GetProperty(key).GetString() ?? "";
    private static string Json(object? value) => JsonSerializer.Serialize(value);
    private static PathIcon Icon(string path) => new() { Data = Geometry.Parse(path), Width = 17, Height = 17 };

    private static void Label(Control control, string title)
    {
        ToolTip.SetTip(control, title);
        AutomationProperties.SetName(control, title);
    }

    internal static Button Tool(string name, object content, string label, Action click)
    {
        var b = new Button
        {
            Name = name, Content = content, Classes = { "tool" }, Focusable = false,
            Padding = new Thickness(5, 2), MinWidth = 0, HorizontalContentAlignment = HorizontalAlignment.Center
        };
        Label(b, label);
        b.Click += (_, _) => click();
        return b;
    }

    private void Invoke(Func<IEditorHost, Task> action, bool focus = true) => _ = _shell.Try(async () =>
    {
        if (_shell.TabGroups.Current != _group) await _shell.TabGroups.Activate(_group);
        if (focus) _group.Editor.Control.Focus();
        await action(_group.Editor);
    });

    internal void Update(string type, JsonElement message)
    {
        if (type == "topicInfo") { Properties(message); return; }
        if (type == "toolState") { _state = message; Paint(); return; }
        _sourceMode = null;
        _buttons.Clear();
        _menus.Clear();
        _left.Children.Clear();
        _right.Children.Clear();
        _visualIcon = Text(message, "visual");
        _visualTitle = Text(message, "visualTitle");
        foreach (var item in message.GetProperty("items").EnumerateArray())
        {
            var id = Text(item, "id");
            var path = Text(item, "path");
            var title = id == "blame" ? L.T("Git_EditorOptions") : Text(item, "title");
            if (id is "bold" or "italic" or "code" or "link" && _group.Editor is EditorHost host)
                host.Visual.SelectionTools[id] = (path, title);
            if (id == "mode") { _sourceIcon = path; _sourceTitle = title; }
            var b = Tool("Format_" + id, path.Length > 0 ? Icon(path) : "▾", title, () => Click(id));
            b.Width = id == "block" ? 114 : EditorLayout.ToolWidth;
            _buttons.Add(id, b);
            foreach (var choice in item.GetProperty("choices").EnumerateArray())
            {
                if (!_menus.TryGetValue(id, out var list)) _menus.Add(id, list = []);
                list.Add((choice[0].GetString()!, choice[1].GetString()!));
            }
            (id is "more" or "mode" or "blame" ? _right : _left).Children.Add(b);
        }
        var width = Tool("FormatFullWidth", Ui.Render("FitWidth"), L.T("Editor_FullWidth"), () => Click("fullWidth"));
        width.Width = EditorLayout.ToolWidth;
        _buttons.Add("fullWidth", width);
        _right.Children.Insert(0, width);
        Paint();
        Fit();
    }

    internal string ToolbarState => Json(new
    {
        overflow = _buttons.TryGetValue("more", out var more) && more.IsVisible,
        fits = _left.Children.Concat(_right.Children).Where(b => b.IsVisible).Sum(b => b.Width) <= _tools.Bounds.Width + 1,
        active = _buttons.Where(p => p.Value.Classes.Contains("format-active")).Select(p => p.Key)
    });

    private void Fit()
    {
        if (!_buttons.TryGetValue("more", out var more)) return;
        var layout = EditorLayout.Toolbar(_tools.Bounds.Width, _left.Children.Sum(c => c.Width), _sourceMode != true);
        _buttons["fullWidth"].IsVisible = layout.FullWidth;
        more.IsVisible = layout.More;
        _buttons["mode"].IsVisible = layout.Mode;
        _buttons["blame"].IsVisible = layout.Blame;
        var remaining = layout.Remaining;
        foreach (var b in _left.Children)
        {
            b.IsVisible = b.Width <= remaining;
            if (b.IsVisible) remaining -= b.Width;
        }
    }

    internal static MenuItem OverflowItem(Button button) => new()
    {
        Header = AutomationProperties.GetName(button),
        IsEnabled = button.IsEnabled,
        // Share the geometry, since the toolbar still owns the original visual.
        Icon = button.Content is PathIcon icon
            ? new PathIcon { Data = icon.Data, Width = 17, Height = 17 }
            : new TextBlock { Text = "¶", FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center }
    };

    internal static MenuFlyout ToolbarMenu() => new() { Placement = PlacementMode.BottomEdgeAlignedLeft };

    private void Click(string id)
    {
        if (id == "blame")
        {
            var options = ToolbarMenu();
            void Toggle(string key, bool value, Action action)
            {
                var item = new MenuItem { Header = L.T(key), ToggleType = MenuItemToggleType.CheckBox, IsChecked = value };
                item.Click += (_, _) => action();
                options.Items.Add(item);
            }
            Toggle("Settings_InlineBlame", _shell.CurrentSettings.InlineBlame,
                () => _ = _shell.Try(() => _shell.Repository.ToggleBlame()));
            Toggle("Git_Markers", _shell.CurrentSettings.GitGutter, () =>
            {
                _shell.Repository.SetGutter(!_shell.CurrentSettings.GitGutter);
                Paint();
            });
            options.ShowAt(_buttons[id].IsVisible ? _buttons[id] : _buttons["more"]);
            return;
        }
        if (id == "fullWidth")
        {
            _shell.CurrentSettings.FullWidth = !_shell.CurrentSettings.FullWidth;
            _shell.CurrentSettings.Save();
            _ = _shell.Try(() => _shell.ConfigureEditor());
            return;
        }
        if (id != "more" && !_menus.ContainsKey(id)) { Invoke(view => view.Tool(id)); return; }
        var menu = ToolbarMenu();
        if (id == "more")
        {
            foreach (var (key, b) in _buttons.Where(pair => !pair.Value.IsVisible && pair.Key != "more"))
            {
                if (key == "fullWidth" && _sourceMode == true) continue;
                var item = OverflowItem(b);
                if (_menus.ContainsKey(key)) Fill(item.Items, key);
                else item.Click += (_, _) => Click(key);
                menu.Items.Add(item);
            }
        }
        else Fill(menu.Items, id);
        menu.ShowAt(_buttons[id]);

        void Fill(ItemCollection items, string key)
        {
            foreach (var (value, label) in _menus[key])
            {
                var option = new MenuItem { Header = label, Icon = value == _block ? Ui.Render("Check") : null };
                option.Click += (_, _) => Click(value);
                items.Add(option);
            }
        }
    }

    private void Paint()
    {
        if (_buttons.Count == 0 || _state.ValueKind != JsonValueKind.Object) return;
        var source = Text(_state, "mode") == "source";
        var active = new HashSet<string?>(6);
        _block = Text(_state, "activeBlock");
        var block = _buttons["block"];
        if (block.Content is not TextBlock) block.Content = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        ((TextBlock)block.Content).Text = Text(_state, "block") + " ▾";
        if (_sourceMode != source)
        {
            _sourceMode = source;
            Fit();
            block.IsEnabled = !source;
            _buttons["mode"].Content = Icon(source ? _visualIcon : _sourceIcon);
            Label(_buttons["mode"], source ? _visualTitle : _sourceTitle);
        }
        if (!source)
        {
            active.Clear();
            var host = (EditorHost)_group.Editor;
            if (host.BlameEnabled) active.Add("blame");
            var visual = host.Visual;
            _block = visual.Kind;
            active.Add(_block);
            if (visual.Style.Bold) active.Add("bold");
            if (visual.Style.Italic) active.Add("italic");
            if (visual.Style.Code) active.Add("code");
            if (visual.Style.Link != null) active.Add("link");
            var title = _menus["block"].FirstOrDefault(choice => choice.Id == _block).Label;
            ((TextBlock)block.Content).Text = (title ?? (_block == "cell" ? L.Native("slash.table.label") :
                _block == "callout" ? L.Native("tb.callout") : L.Native($"slash.{_block}.label"))) + " ▾";
        }
        foreach (var (key, button) in _buttons)
            if (key is not ("block" or "mode" or "more" or "fullWidth"))
                button.IsEnabled = NativeVisualEditor.Supports(key);
        if (source) active.Add("mode");
        if (_shell.CurrentSettings.InlineBlame || _shell.CurrentSettings.GitGutter) active.Add("blame");
        foreach (var (key, b) in _buttons) b.Classes.Set("format-active", active.Contains(key));
        _buttons["indent"].IsEnabled = _buttons["outdent"].IsEnabled =
            source || active.Contains("bulletList") || active.Contains("numberedList");
    }
}
