using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Textra.App;

/// <summary>A suggestion of a <see cref="TokenBox"/>: the value, and a note beside it ("active in this manual").</summary>
public sealed record Suggestion(string Value, string Note = "");

/// <summary>
/// A list of names as chips, with a box to type more: what is typed is suggested from a list (arrows and Enter or
/// Tab choose; a comma or Enter adds what is typed); Backspace in the empty box removes the last chip.
/// </summary>
public sealed class TokenBox : Border
{
    private readonly WrapPanel _panel = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _input;
    private readonly Popup _popup;
    private readonly ListBox _list = new() { MaxHeight = 220, Padding = new Thickness(4) };
    private readonly Func<string, IEnumerable<Suggestion>> _suggest;
    private readonly Func<string, string> _clean;
    private readonly Func<string, IBrush?>? _chipColor;

    public List<string> Tokens { get; } = [];
    public event Action? Changed;

    /// <param name="suggest">Suggestions for the text typed (empty: all of them).</param>
    /// <param name="clean">What a typed name becomes (an empty result is not added).</param>
    /// <param name="chipColor">The background of a chip, or null for the usual one.</param>
    public TokenBox(IEnumerable<string> tokens, Func<string, IEnumerable<Suggestion>> suggest, string placeholder, Func<string, string>? clean = null,
        Func<string, IBrush?>? chipColor = null)
    {
        _suggest = suggest;
        _clean = clean ?? (s => s.Trim());
        _chipColor = chipColor;
        Classes.Add("tokens");
        _input = new TextBox { PlaceholderText = placeholder, MinWidth = 140, Padding = new Thickness(4, 3), VerticalAlignment = VerticalAlignment.Center };
        _input.Classes.Add("bare");
        Avalonia.Automation.AutomationProperties.SetName(_input, placeholder);
        _input.TextChanged += (_, _) => ShowSuggestions();
        _input.GotFocus += (_, _) => ShowSuggestions();
        _input.LostFocus += (_, _) => Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            if (!_list.IsKeyboardFocusWithin) _popup!.IsOpen = false;
        }, TimeSpan.FromMilliseconds(150));
        _input.AddHandler(KeyDownEvent, Key, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        var popupCard = new Border { Child = _list, MinWidth = 240 };
        popupCard.Classes.Add("popup");
        _popup = new Popup
        {
            Child = popupCard, PlacementTarget = this, Placement = PlacementMode.BottomEdgeAlignedLeft, VerticalOffset = 4,
            IsLightDismissEnabled = true,
        };
        _list.PointerReleased += (_, _) => Choose();
        PointerPressed += (_, _) => _input.Focus();
        Cursor = new Cursor(StandardCursorType.Ibeam);

        foreach (var t in tokens) AddChip(t, notify: false);
        _panel.Children.Add(_input);
        _panel.Children.Add(_popup);
        Child = _panel;
    }

    public void FocusInput() => _input.Focus();

    internal void CommitPending()
    {
        foreach (var part in (_input.Text ?? "").Split(',')) Add(part);
        _input.Text = "";
    }

    /// <summary>Adds a name (if it is not there already) as a chip.</summary>
    public void Add(string name)
    {
        name = _clean(name);
        if (name.Length == 0 || Tokens.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
        AddChip(name, notify: true);
    }

    public void Remove(string name)
    {
        var i = Tokens.FindIndex(t => string.Equals(t, name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return;
        Tokens.RemoveAt(i);
        _panel.Children.RemoveAt(i);
        Changed?.Invoke();
        if (_popup.IsOpen) ShowSuggestions();
    }

    /// <summary>The chips change colour (for example when what they mean changes).</summary>
    public void Repaint()
    {
        for (var i = 0; i < Tokens.Count; i++)
            if (_panel.Children[i] is Border chip) Paint(chip, Tokens[i]);
    }

    private void AddChip(string name, bool notify)
    {
        var remove = new Button { Content = Ui.Render("Close", "mini"), Padding = new Thickness(2), MinWidth = 0, Focusable = false };
        remove.Classes.Add("ghost");
        remove.Classes.Add("chip-remove");
        ToolTip.SetTip(remove, L.F("Inputs_Remove", name));
        remove.Click += (_, _) => Remove(name);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(remove);
        var chip = new Border { Child = row, Margin = new Thickness(0, 2, 4, 2), Padding = new Thickness(8, 1, 2, 1) };
        chip.Classes.Add("chip");
        Paint(chip, name);
        Tokens.Add(name);
        _panel.Children.Insert(Tokens.Count - 1, chip);
        if (notify) Changed?.Invoke();
    }

    private void Paint(Border chip, string name)
    {
        if (_chipColor?.Invoke(name) is { } brush) chip.Background = brush;
        else chip.ClearValue(BackgroundProperty);
    }

    private void ShowSuggestions()
    {
        var typed = (_input.Text ?? "").Trim();
        var items = _suggest(typed).Where(s => !Tokens.Contains(s.Value, StringComparer.OrdinalIgnoreCase)).Take(50)
            .Select(s => Item(s.Value, s.Note, s.Value)).ToList();
        var clean = _clean(typed);
        if (clean.Length > 0 && !items.Any(i => string.Equals((string)i.Tag!, clean, StringComparison.OrdinalIgnoreCase))
            && !Tokens.Contains(clean, StringComparer.OrdinalIgnoreCase))
            items.Add(Item(L.F("Inputs_Create", clean), "", clean));
        _list.ItemsSource = items;
        _list.SelectedIndex = items.Count > 0 && typed.Length > 0 ? 0 : -1;
        _popup.IsOpen = items.Count > 0 && _input.IsFocused;
    }

    private static ListBoxItem Item(string text, string note, string value)
    {
        var row = new DockPanel();
        if (note.Length > 0)
        {
            var n = new TextBlock { Text = note, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            n.Classes.Add("muted");
            n.Classes.Add("small");
            DockPanel.SetDock(n, Dock.Right);
            row.Children.Add(n);
        }
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return new ListBoxItem { Content = row, Tag = value, Padding = new Thickness(8, 5) };
    }

    private void Choose()
    {
        if (_list.SelectedItem is ListBoxItem { Tag: string value })
        {
            Add(value);
            _input.Text = "";
        }
        _input.Focus();
        ShowSuggestions();
    }

    private void Key(object? sender, KeyEventArgs e)
    {
        var count = _list.ItemCount;
        switch (e.Key)
        {
            case Avalonia.Input.Key.Down when _popup.IsOpen && count > 0:
                _list.SelectedIndex = (_list.SelectedIndex + 1) % count;
                _list.ScrollIntoView(_list.SelectedIndex);
                break;
            case Avalonia.Input.Key.Up when _popup.IsOpen && count > 0:
                _list.SelectedIndex = (_list.SelectedIndex + count - 1) % count;
                _list.ScrollIntoView(_list.SelectedIndex);
                break;
            case Avalonia.Input.Key.Enter or Avalonia.Input.Key.Tab when _popup.IsOpen && _list.SelectedIndex >= 0:
                Choose();
                break;
            case Avalonia.Input.Key.Enter or Avalonia.Input.Key.OemComma when !string.IsNullOrWhiteSpace(_input.Text):
                CommitPending();
                ShowSuggestions();
                break;
            case Avalonia.Input.Key.Back when string.IsNullOrEmpty(_input.Text) && Tokens.Count > 0:
                Remove(Tokens[^1]);
                break;
            case Avalonia.Input.Key.Escape when _popup.IsOpen:
                _popup.IsOpen = false;
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}

/// <summary>Rows of fields that can be added and removed: variables (name, value), the version history…</summary>
public sealed class RowsEditor : StackPanel
{
    private readonly (string Header, double Width)[] _columns;
    private readonly StackPanel _rows = new() { Spacing = 6 };

    /// <param name="columns">Header and width of each column; a width of 0 takes the rest.</param>
    public RowsEditor((string Header, double Width)[] columns, IEnumerable<string[]> rows, string addText)
    {
        _columns = columns;
        Spacing = 6;
        var header = Row(columns.Select(c => (Control)Label(c.Header)).ToArray(), null);
        Children.Add(header);
        Children.Add(_rows);
        foreach (var r in rows) AddRow(r);
        var add = new Button { Content = Ui.TextIcon("Plus", addText, "small"), HorizontalAlignment = HorizontalAlignment.Left };
        add.Classes.Add("ghost");
        add.Click += (_, _) =>
        {
            var boxes = AddRow(new string[_columns.Length]);
            boxes[0].Focus();
        };
        Children.Add(add);
    }

    /// <summary>The rows with something written in their first field.</summary>
    public List<string[]> Values => _rows.Children.OfType<Grid>()
        .Select(g => g.Children.OfType<TextBox>().Select(t => (t.Text ?? "").Trim()).ToArray())
        .Where(v => v[0].Length > 0).ToList();

    private static TextBlock Label(string text)
    {
        var t = new TextBlock { Text = text, Margin = new Thickness(2, 0) };
        t.Classes.Add("muted");
        t.Classes.Add("small");
        return t;
    }

    private Grid Row(Control[] cells, Control? end)
    {
        var g = new Grid { ColumnSpacing = 6 };
        foreach (var c in _columns) g.ColumnDefinitions.Add(c.Width > 0 ? new ColumnDefinition(c.Width, GridUnitType.Pixel) : new ColumnDefinition(1, GridUnitType.Star));
        g.ColumnDefinitions.Add(new ColumnDefinition(32, GridUnitType.Pixel));
        for (var i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn(cells[i], i);
            g.Children.Add(cells[i]);
        }
        if (end != null)
        {
            Grid.SetColumn(end, cells.Length);
            g.Children.Add(end);
        }
        return g;
    }

    private TextBox[] AddRow(string[] values)
    {
        var boxes = _columns.Select((c, i) =>
        {
            var b = new TextBox { Text = values.ElementAtOrDefault(i) ?? "", PlaceholderText = c.Header };
            Avalonia.Automation.AutomationProperties.SetName(b, c.Header);
            return b;
        }).ToArray();
        var remove = new Button { Content = Ui.Render("Delete"), VerticalAlignment = VerticalAlignment.Center };
        remove.Classes.Add("icon");
        ToolTip.SetTip(remove, L.T("Inputs_RemoveRow"));
        Grid row = null!;
        remove.Click += (_, _) => _rows.Children.Remove(row);
        row = Row(boxes, remove);
        _rows.Children.Add(row);
        return boxes;
    }
}

/// <summary>
/// A version number ("1.1", "2.0.3"): typed, checked, or raised with a click to the next minor or major version, which
/// the buttons show.
/// </summary>
public sealed class VersionBox : StackPanel
{
    private static readonly System.Text.RegularExpressions.Regex Valid = new(@"^\d+(\.\d+){0,3}$");
    private readonly TextBox _box;
    private readonly Button _minor;
    private readonly Button _major;
    private readonly TextBlock _error;

    public event Action? Changed;

    public VersionBox(string value, string name, string placeholder = "1.0")
    {
        Spacing = 4;
        _box = new TextBox { Text = value, PlaceholderText = placeholder, Width = 110, HorizontalAlignment = HorizontalAlignment.Left };
        Avalonia.Automation.AutomationProperties.SetName(_box, name);
        _minor = Bump(1);
        _major = Bump(0);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(_box);
        row.Children.Add(_minor);
        row.Children.Add(_major);
        _error = new TextBlock { Text = L.T("Inputs_BadVersion"), IsVisible = false };
        _error.Classes.Add("error");
        _error.Classes.Add("small");
        Children.Add(row);
        Children.Add(_error);
        _box.TextChanged += (_, _) => Update();
        Update();
    }

    public string Text
    {
        get => _box.Text?.Trim() ?? "";
        set => _box.Text = value;
    }

    public bool IsValid => Text.Length == 0 || Valid.IsMatch(Text);

    public new void Focus() => _box.Focus();

    /// <summary>The next version raising part <paramref name="part"/> (0 major, 1 minor), with the same number of parts.</summary>
    public static string Next(string version, int part)
    {
        var parts = Valid.IsMatch(version) ? version.Split('.').Select(int.Parse).ToList() : [1, 0];
        while (parts.Count <= part) parts.Add(0);
        parts[part]++;
        for (var i = part + 1; i < parts.Count; i++) parts[i] = 0;
        return string.Join('.', parts);
    }

    private Button Bump(int part)
    {
        var b = new Button { Padding = new Thickness(8, 4), VerticalAlignment = VerticalAlignment.Center };
        b.Classes.Add("chipbutton");
        b.Click += (_, _) => _box.Text = Next(Text.Length > 0 ? Text : _box.PlaceholderText ?? "", part);
        return b;
    }

    private void Update()
    {
        var from = Text.Length > 0 ? Text : _box.PlaceholderText ?? "";
        _minor.Content = Ui.TextIcon("Up", L.F("Inputs_MinorVersion", Next(from, 1)), "mini");
        _major.Content = Ui.TextIcon("Up", L.F("Inputs_MajorVersion", Next(from, 0)), "mini");
        _error.IsVisible = !IsValid;
        _box.Classes.Set("invalid", !IsValid);
        Changed?.Invoke();
    }
}

/// <summary>A date chosen from a calendar, kept as text in the manual's format ("dd/MM/yyyy" or "yyyy-MM-dd").</summary>
public sealed class DateBox : CalendarDatePicker
{
    private readonly string _format;
    private readonly string _original;

    public DateBox(string value, string format, string name)
    {
        _format = format;
        _original = value;
        SelectedDateFormat = CalendarDatePickerFormat.Custom;
        CustomDateFormatString = format;
        PlaceholderText = format.ToLowerInvariant();
        HorizontalAlignment = HorizontalAlignment.Stretch;
        IsTodayHighlighted = true;
        if (DateTime.TryParseExact(value, format, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d))
            SelectedDate = d;
        Avalonia.Automation.AutomationProperties.SetName(this, name);
    }

    protected override Type StyleKeyOverride => typeof(CalendarDatePicker);

    /// <summary>The date as the manual writes it; a date that could not be read stays as it was.</summary>
    public string Value => SelectedDate is { } d ? d.ToString(_format, System.Globalization.CultureInfo.InvariantCulture)
        : DateTime.TryParseExact(_original, _format, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _) ? "" : _original;
}

/// <summary>
/// The value of a variable, with the control its type asks for: a list of its options, a version, a date from a
/// calendar, a number or a text. Empty means the project's default, which the control shows.
/// </summary>
public sealed class VariableInput : StackPanel
{
    private readonly Textra.Engine.VariableDefinition _def;
    private readonly Func<string> _value;
    private readonly TextBlock _error = new() { IsVisible = false, TextWrapping = TextWrapping.Wrap };
    private readonly Control _control;

    public event Action? Changed;

    public VariableInput(string name, Textra.Engine.VariableDefinition def, string value, string dateFormat)
    {
        _def = def;
        Spacing = 4;
        _error.Classes.Add("error");
        _error.Classes.Add("small");
        var byDefault = def.Default.Length > 0 ? L.F("Inputs_ByDefault", def.Default) : L.T("Inputs_NoValue");
        switch (def.Type)
        {
            case Textra.Engine.VariableType.Choice:
            {
                var items = new List<string> { "" };
                items.AddRange(def.Options);
                if (value.Length > 0 && !def.Options.Contains(value, StringComparer.OrdinalIgnoreCase)) items.Add(value);
                var combo = new ComboBox
                {
                    ItemsSource = items.Select(i => new ComboBoxItem { Content = i.Length == 0 ? byDefault : i, Tag = i }).ToList(),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                combo.SelectedIndex = Math.Max(0, items.FindIndex(i => string.Equals(i, value, StringComparison.OrdinalIgnoreCase)));
                combo.SelectionChanged += (_, _) => Update();
                _value = () => (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
                _control = combo;
                break;
            }
            case Textra.Engine.VariableType.Version:
            {
                var box = new VersionBox(value, name, def.Default.Length > 0 ? def.Default : "1.0");
                box.Changed += Update;
                _value = () => box.Text;
                _control = box;
                break;
            }
            case Textra.Engine.VariableType.Date:
            {
                var date = new DateBox(value, dateFormat, name) { PlaceholderText = byDefault };
                date.SelectedDateChanged += (_, _) => Update();
                _value = () => date.Value;
                _control = date;
                break;
            }
            default:
            {
                var box = new TextBox { Text = value, PlaceholderText = byDefault };
                if (def.Type == Textra.Engine.VariableType.Number) box.HorizontalAlignment = HorizontalAlignment.Left;
                if (def.Type == Textra.Engine.VariableType.Number) box.Width = 160;
                box.TextChanged += (_, _) => Update();
                _value = () => box.Text?.Trim() ?? "";
                _control = box;
                break;
            }
        }
        Avalonia.Automation.AutomationProperties.SetName(_control, name);
        Children.Add(_control);
        Children.Add(_error);
        Update();
    }

    public string Value => _value();

    public bool IsValid => _def.Check(Value) == null;

    private void Update()
    {
        var bad = _def.Check(Value);
        _error.Text = bad == null ? "" : L.T(bad.Replace("Variable_", "Inputs_"));
        _error.IsVisible = bad != null;
        _control.Classes.Set("invalid", bad != null);
        Changed?.Invoke();
    }
}
