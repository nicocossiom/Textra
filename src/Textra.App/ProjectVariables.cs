using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// The variables every manual of the project has (project.yml): their name, type, options, default value and what they
/// are for; and the conditions active in every manual.
/// </summary>
public static class ProjectVariables
{
    private static readonly Regex ValidName = new(@"^[\w.-]+$");

    private static readonly VariableType[] Types =
        [VariableType.Text, VariableType.Choice, VariableType.Number, VariableType.Version, VariableType.Date];

    /// <summary>One variable being edited.</summary>
    private sealed class Row
    {
        public required TextBox Name;
        public required ComboBox Type;
        public required TextBox Description;
        public required TokenBox Options;
        public required ContentControl DefaultHost;
        public VariableInput? Default;
        public required Control Card;
        public VariableType SelectedType => Types[Math.Max(0, Type.SelectedIndex)];
    }

    /// <summary>Shows the project's variables; true if they were saved to project.yml.</summary>
    public static async Task<bool> Show(Window owner, Project project, string dateFormat)
    {
        Window v = null!;
        var saved = false;
        var rows = new List<Row>();
        var list = new StackPanel { Spacing = 10 };

        void Rebuild(Row r, string value)
        {
            var def = new VariableDefinition { Type = r.SelectedType, Options = [.. r.Options.Tokens] };
            r.Default = new VariableInput(L.T("Variables_Default"), def, value, dateFormat);
            r.DefaultHost.Content = r.Default;
        }

        Row Add(string name, VariableDefinition def)
        {
            var nameBox = new TextBox { Text = name, PlaceholderText = L.T("Variables_NamePlaceholder"), FontFamily = new Avalonia.Media.FontFamily("Cascadia Mono, Consolas, monospace") };
            Avalonia.Automation.AutomationProperties.SetName(nameBox, L.T("Details_Name"));
            var type = new ComboBox
            {
                ItemsSource = Types.Select(t => L.T("Variables_Type" + t)).ToList(),
                SelectedIndex = Array.IndexOf(Types, def.Type), HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            Avalonia.Automation.AutomationProperties.SetName(type, L.T("Variables_Type"));
            var description = new TextBox { Text = def.Description, PlaceholderText = L.T("Variables_DescriptionPlaceholder") };
            Avalonia.Automation.AutomationProperties.SetName(description, L.T("Details_Description"));
            var options = new TokenBox(def.Options, _ => [], L.T("Variables_OptionsPlaceholder"));
            Avalonia.Automation.AutomationProperties.SetName(options, L.T("Variables_Options"));
            var optionsField = Field(L.T("Variables_Options"), options, L.T("Variables_OptionsHint"));
            var remove = Ui.Button("Delete", L.T("Common_Delete"), () => { }, "icon");

            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,160,Auto"), ColumnSpacing = 8 };
            var nameField = Field(L.T("Details_Name"), nameBox);
            var typeField = Field(L.T("Variables_Type"), type);
            Grid.SetColumn(typeField, 1);
            Grid.SetColumn(remove, 2);
            remove.VerticalAlignment = VerticalAlignment.Bottom;
            top.Children.Add(nameField);
            top.Children.Add(typeField);
            top.Children.Add(remove);
            var defaultHost = new ContentControl();
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(top);
            body.Children.Add(Field(L.T("Details_Description"), description));
            body.Children.Add(optionsField);
            body.Children.Add(Field(L.T("Variables_Default"), defaultHost, L.T("Variables_DefaultHint")));
            var card = new Border { Child = body, Padding = new Thickness(14) };
            card.Classes.Add("card");

            var r = new Row { Name = nameBox, Type = type, Description = description, Options = options, DefaultHost = defaultHost, Card = card };
            optionsField.IsVisible = def.Type == VariableType.Choice;
            type.SelectionChanged += (_, _) =>
            {
                optionsField.IsVisible = r.SelectedType == VariableType.Choice;
                Rebuild(r, r.Default?.Value ?? "");
            };
            options.Changed += () => Rebuild(r, r.Default?.Value ?? "");
            remove.Click += (_, _) => { rows.Remove(r); list.Children.Remove(card); };
            Rebuild(r, def.Default);
            rows.Add(r);
            list.Children.Add(card);
            return r;
        }

        foreach (var (name, def) in project.Config.Variables.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            Add(name, def);

        var addButton = new Button { Content = Ui.TextIcon("Plus", L.T("Variables_Add"), "small"), HorizontalAlignment = HorizontalAlignment.Left };
        addButton.Classes.Add("primary");
        addButton.Name = "AddVariable";
        addButton.Click += (_, _) => Add("", new VariableDefinition()).Name.Focus();

        var conditions = new TokenBox(project.Config.Conditions, _ => [], L.T("Conditions_TypeOrChoose"), ConditionDialog.Clean);
        Avalonia.Automation.AutomationProperties.SetName(conditions, L.T("Variables_ProjectConditions"));
        var error = new TextBlock { IsVisible = false, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        error.Classes.Add("error");

        var page = new StackPanel { Spacing = 12, Margin = new Thickness(24, 16, 28, 16) };
        page.Children.Add(Section(L.T("Details_Variables")));
        page.Children.Add(Dialogs.Text(L.T("Variables_Hint"), "muted small"));
        page.Children.Add(addButton);
        page.Children.Add(list);
        page.Children.Add(Section(L.T("Variables_ProjectConditions")));
        page.Children.Add(Dialogs.Text(L.T("Variables_ProjectConditionsHint"), "muted small"));
        page.Children.Add(conditions);

        var ok = Dialogs.Button(L.T("Common_Save"), () =>
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, VariableDefinition>();
            foreach (var r in rows)
            {
                var name = r.Name.Text?.Trim() ?? "";
                string? problem = name.Length == 0 ? L.T("Variables_NoName")
                    : !ValidName.IsMatch(name) ? L.F("Variables_BadName", name)
                    : !names.Add(name) ? L.F("Variables_Repeated", name)
                    : r.SelectedType == VariableType.Choice && r.Options.Tokens.Count == 0 ? L.F("Variables_NoOptions", name)
                    : r.Default?.IsValid == false ? L.F("Variables_BadDefault", name)
                    : null;
                if (problem != null)
                {
                    error.Text = problem;
                    error.IsVisible = true;
                    r.Card.BringIntoView();
                    r.Name.Focus();
                    return;
                }
                result[name] = new VariableDefinition
                {
                    Type = r.SelectedType,
                    Options = r.SelectedType == VariableType.Choice ? [.. r.Options.Tokens] : [],
                    Default = r.Default?.Value ?? "",
                    Description = r.Description.Text?.Trim() ?? "",
                };
            }
            project.Config.Variables = result;
            project.Config.Conditions = [.. conditions.Tokens];
            project.SaveVariables();
            saved = true;
            v.Close();
        }, true);
        ok.Name = "Accept";
        var footer = new DockPanel { Margin = new Thickness(24, 12, 24, 20) };
        var buttons = Dialogs.Footer(Dialogs.Button(L.T("Common_Cancel"), () => v.Close()), ok);
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        footer.Children.Add(error);
        error.VerticalAlignment = VerticalAlignment.Center;

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = page, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        v = Dialogs.Window(L.T("Variables_Title"), root, 680, 640);
        v.MinWidth = 520;
        v.MinHeight = 400;
        await v.ShowDialog(owner);
        return saved;
    }

    internal static TextBlock Section(string text)
    {
        var t = new TextBlock { Text = text };
        t.Classes.Add("section");
        return t;
    }

    internal static StackPanel Field(string label, Control input, string? hint = null)
    {
        var p = new StackPanel { Spacing = 4 };
        p.Children.Add(Dialogs.Text(label, "muted small"));
        p.Children.Add(input);
        if (hint != null) p.Children.Add(Dialogs.Text(hint, "muted small"));
        return p;
    }
}
