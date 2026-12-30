using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// The manual's details (manual.yml) in three tabs: the document (cover and status sheet), its version history, and the
/// variables and conditions of this manual next to those of the whole project.
/// </summary>
public static class ManualDetails
{
    /// <summary>Shows the details; true if they were saved (cfg is then changed).</summary>
    public static async Task<bool> Show(Window owner, ManualConfig cfg, Project projectFiles, IReadOnlyList<string> knownConditions)
    {
        var d = cfg.Document;
        var project = projectFiles.Config;
        Window v = null!;
        var saved = false;

        // ---- document
        TextBox Box(string value, string label)
        {
            var b = new TextBox { Text = value };
            Avalonia.Automation.AutomationProperties.SetName(b, label);
            return b;
        }
        var helpTitle = Box(cfg.HelpTitle, L.T("Team_HelpTitle"));
        var projectName = Box(d.Project, L.T("Team_Project"));
        var dossier = Box(d.Dossier, L.T("Team_Dossier"));
        var classification = Box(d.Classification, L.T("Team_Classification"));
        Avalonia.Automation.AutomationProperties.SetName(classification, L.T("Team_Classification"));
        var title = Box(d.Title, L.T("Common_Title"));
        var subtitle = Box(d.Subtitle, L.T("Team_Subtitle"));
        var shortName = Box(d.ShortName, L.T("Team_ShortName"));
        var code = Box(d.Code, L.T("Team_Code"));
        var dateFormat = ManualWords.For(cfg.Language).DateFormat;
        var version = new VersionBox(d.Version, L.T("Team_Version"));
        var appVersion = new VersionBox(d.AppVersion, L.T("Team_AppVersion"));
        var date = new DateBox(d.Date, dateFormat, L.T("Team_Date"));
        var internalCode = Box(d.InternalCode, L.T("Team_InternalCode"));
        var preparedBy = Box(d.PreparedBy, L.T("Team_PreparedBy"));
        var approvedBy = Box(d.ApprovedBy, L.T("Team_ApprovedBy"));
        var authorizedBy = Box(d.AuthorizedBy, L.T("Team_AuthorizedBy"));
        var keywordIndex = new CheckBox { Content = L.T("Details_KeywordIndex"), IsChecked = cfg.KeywordIndex };

        var document = Page(
            Section(L.T("Details_Help")),
            Field(L.T("Team_HelpTitle"), helpTitle, L.T("Details_HelpTitleHint")),
            Section(L.T("Details_Cover")),
            Field(L.T("Team_Project"), projectName),
            Columns(Field(L.T("Common_Title"), title), Field(L.T("Team_Subtitle"), subtitle)),
            Columns(Field(L.T("Team_ShortName"), shortName), Field(L.T("Team_Code"), code)),
            Columns(Field(L.T("Team_Version"), version), Field(L.T("Team_AppVersion"), appVersion)),
            Columns(Field(L.T("Team_Date"), date), new Panel()),
            Columns(Field(L.T("Team_Dossier"), dossier), Field(L.T("Team_Classification"), classification), Field(L.T("Team_InternalCode"), internalCode)),
            Section(L.T("Details_Signatures")),
            Columns(Field(L.T("Team_PreparedBy"), preparedBy), Field(L.T("Team_ApprovedBy"), approvedBy), Field(L.T("Team_AuthorizedBy"), authorizedBy)),
            Section(L.T("Details_Pdf")),
            keywordIndex);

        // ---- history: one card per version, newest first; each is edited in its own window
        var entries = d.History.Select(h => new HistoryData { Version = h.Version, Date = h.Date, Changes = h.Changes, Description = h.Description }).ToList();
        var cards = new StackPanel { Spacing = 8 };
        async Task EditEntry(HistoryData? entry)
        {
            var isNew = entry == null;
            entry ??= new HistoryData
            {
                Version = VersionBox.Next(entries.LastOrDefault()?.Version ?? version.Text, 1),
                Date = DateTime.Today.ToString(dateFormat, System.Globalization.CultureInfo.InvariantCulture),
            };
            var (ok, current) = await VersionEntry.Show(v, entry, dateFormat, isNew);
            if (!ok) return;
            if (isNew) entries.Add(entry);
            if (current)
            {
                version.Text = entry.Version;
                date.SelectedDate = DateTime.TryParseExact(entry.Date, dateFormat, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var x) ? x : date.SelectedDate;
            }
            FillCards();
        }
        void FillCards()
        {
            cards.Children.Clear();
            if (entries.Count == 0) cards.Children.Add(Dialogs.Text(L.T("Details_NoVersions"), "muted"));
            foreach (var entry in Enumerable.Reverse(entries))
                cards.Children.Add(VersionCard(entry, () => _ = EditEntry(entry), () => { entries.Remove(entry); FillCards(); }));
        }
        FillCards();
        var addVersion = new Button { Content = Ui.TextIcon("Plus", L.T("Details_AddVersion"), "small"), HorizontalAlignment = HorizontalAlignment.Left };
        addVersion.Classes.Add("primary");
        addVersion.Name = "AddVersion";
        addVersion.Click += (_, _) => _ = EditEntry(null);
        var historyPage = Page(Dialogs.Text(L.T("Details_HistoryHint"), "muted small"), addVersion, cards);

        // ---- variables: one row per variable of the project, with the control its type asks for
        var values = cfg.Variables.ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);
        var inputs = new Dictionary<string, VariableInput>();
        var valuesPanel = new StackPanel { Spacing = 8 };
        var others = new RowsEditor([(L.T("Details_Name"), 180), (L.T("Details_Value"), 0)],
            values.Where(x => !project.Variables.ContainsKey(x.Key)).Select(x => new[] { x.Key, x.Value }), L.T("Details_AddVariable"));
        var othersField = new StackPanel { Spacing = 6 };
        othersField.Children.Add(Dialogs.Text(L.T("Details_OtherVariables"), "muted small"));
        othersField.Children.Add(others);
        othersField.IsVisible = values.Keys.Any(k => !project.Variables.ContainsKey(k));
        var projectConditions = new Border { Child = Inherited(L.T("Details_ProjectConditions"), project.Conditions) };
        void FillValues()
        {
            foreach (var (name, input) in inputs) values[name] = input.Value;
            inputs.Clear();
            valuesPanel.Children.Clear();
            if (project.Variables.Count == 0)
            {
                var empty = new StackPanel { Spacing = 8 };
                empty.Children.Add(Dialogs.Text(L.T("Details_NoProjectVariables"), "muted"));
                var declare = new Button { Content = Ui.TextIcon("Plus", L.T("Details_DeclareVariables"), "small") };
                declare.Classes.Add("primary");
                declare.Click += (_, _) => _ = ManageVariables();
                empty.Children.Add(declare);
                var card = new Border { Child = empty, Padding = new Thickness(16) };
                card.Classes.Add("inset");
                valuesPanel.Children.Add(card);
                return;
            }
            foreach (var (name, def) in project.Variables.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            {
                var input = new VariableInput(name, def, values.GetValueOrDefault(name) ?? "", dateFormat);
                inputs[name] = input;
                valuesPanel.Children.Add(VariableRow(name, def, input));
            }
        }
        async Task ManageVariables()
        {
            foreach (var (name, input) in inputs) values[name] = input.Value;
            if (!await ProjectVariables.Show(v, projectFiles, dateFormat)) return;
            FillValues();
            projectConditions.Child = Inherited(L.T("Details_ProjectConditions"), project.Conditions);
        }
        FillValues();
        var manage = new Button { Content = Ui.TextIcon("Settings", L.T("Details_ManageVariables"), "small"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        manage.Classes.Add("ghost");
        manage.Name = "ManageVariables";
        manage.Click += (_, _) => _ = ManageVariables();
        var variablesHeader = new DockPanel();
        DockPanel.SetDock(manage, Dock.Right);
        variablesHeader.Children.Add(manage);
        variablesHeader.Children.Add(Section(L.T("Details_Variables")));

        var allConditions = knownConditions.Concat(project.Conditions).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var conditions = new TokenBox(cfg.Conditions,
            typed => allConditions.Where(n => n.Contains(typed, StringComparison.OrdinalIgnoreCase)).Select(n => new Suggestion(n)),
            L.T("Conditions_TypeOrChoose"), ConditionDialog.Clean);
        Avalonia.Automation.AutomationProperties.SetName(conditions, L.T("Details_ActiveConditions"));
        var varsPage = Page(
            variablesHeader,
            Dialogs.Text(L.T("Details_VariablesHint"), "muted small"),
            valuesPanel,
            othersField,
            Section(L.T("Details_ActiveConditions")),
            Dialogs.Text(L.T("Details_ConditionsHint"), "muted small"),
            conditions,
            projectConditions);

        // ---- tabs
        var body = new ContentControl { Content = document };
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 4, 24, 0) };
        foreach (var (text, page, isChecked) in new[] { (L.T("Details_Document"), document, true), (L.T("Details_History"), historyPage, false), (L.T("Details_VariablesAndConditions"), varsPage, false) })
        {
            var tab = new RadioButton { Content = text, GroupName = "details", IsChecked = isChecked };
            tab.Classes.Add("tab");
            tab.IsCheckedChanged += (_, _) => { if (tab.IsChecked == true) body.Content = page; };
            tabs.Children.Add(tab);
        }
        var line = new Border();
        line.Classes.Add("divider");

        var ok = Dialogs.Button(L.T("Common_Save"), () =>
        {
            cfg.HelpTitle = helpTitle.Text?.Trim() ?? "";
            d.Project = T(projectName); d.Dossier = T(dossier); d.Classification = classification.Text?.Trim() ?? "";
            d.Title = T(title); d.Subtitle = T(subtitle); d.ShortName = T(shortName); d.Code = T(code);
            if (!version.IsValid || !appVersion.IsValid) { body.Content = document; return; }
            d.Version = version.Text; d.AppVersion = appVersion.Text; d.Date = date.Value; d.InternalCode = T(internalCode);
            d.PreparedBy = T(preparedBy); d.ApprovedBy = T(approvedBy); d.AuthorizedBy = T(authorizedBy);
            cfg.KeywordIndex = keywordIndex.IsChecked == true;
            d.History = entries;
            if (inputs.Values.FirstOrDefault(i => !i.IsValid) is { } wrong) { body.Content = varsPage; wrong.BringIntoView(); return; }
            cfg.Variables = others.Values.Where(r => !project.Variables.ContainsKey(r[0]))
                .Concat(inputs.Where(x => x.Value.Value.Length > 0).Select(x => new[] { x.Key, x.Value.Value }))
                .GroupBy(r => r[0]).ToDictionary(g => g.Key, g => g.Last()[1]);
            cfg.Conditions = [.. conditions.Tokens];
            saved = true;
            v.Close();
        }, true);
        ok.Name = "Accept";
        var footer = Dialogs.Footer(Dialogs.Button(L.T("Common_Cancel"), () => v.Close()), ok);
        footer.Margin = new Thickness(24, 12, 24, 20);

        var root = new DockPanel();
        DockPanel.SetDock(tabs, Dock.Top);
        DockPanel.SetDock(line, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(tabs);
        root.Children.Add(line);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });

        v = Dialogs.Window(L.T("Team_ManualDetails"), root, 760, 640);
        v.MinWidth = 560;
        v.MinHeight = 420;
        v.Opened += (_, _) => helpTitle.Focus();
        await v.ShowDialog(owner);
        return saved;
    }

    /// <summary>A variable of the project: its name, what it is for and its type on the left; its value on the right.</summary>
    private static Control VariableRow(string name, VariableDefinition def, VariableInput input)
    {
        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock
        {
            Text = name, FontWeight = Avalonia.Media.FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new Avalonia.Media.FontFamily("Cascadia Mono, Consolas, monospace"),
        });
        var type = new Border { Child = new TextBlock { Text = L.T("Variables_Type" + def.Type) }, VerticalAlignment = VerticalAlignment.Center };
        type.Classes.Add("chip");
        type.Classes.Add("small");
        title.Children.Add(type);
        info.Children.Add(title);
        if (def.Description.Length > 0)
        {
            var description = Dialogs.Text(def.Description, "muted small");
            description.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            info.Children.Add(description);
        }
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*"), ColumnSpacing = 16 };
        Grid.SetColumn(input, 1);
        g.Children.Add(info);
        g.Children.Add(input);
        var card = new Border { Child = g, Padding = new Thickness(14, 10) };
        card.Classes.Add("card");
        return card;
    }

    /// <summary>A version of the history: its number and date, its title and the start of its description.</summary>
    private static Control VersionCard(HistoryData h, Action edit, Action remove)
    {
        var number = new Border { Child = new TextBlock { Text = h.Version, FontWeight = Avalonia.Media.FontWeight.SemiBold }, VerticalAlignment = VerticalAlignment.Top };
        number.Classes.Add("chip");
        number.Classes.Add("accent");
        var texts = new StackPanel { Spacing = 2, Margin = new Thickness(12, 0) };
        texts.Children.Add(new TextBlock { Text = h.Changes.Length > 0 ? h.Changes : L.T("Details_NoTitle"), FontWeight = Avalonia.Media.FontWeight.SemiBold, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        texts.Children.Add(Dialogs.Text(h.Date, "muted small"));
        if (h.Description.Length > 0)
        {
            var desc = Dialogs.Text(h.Description, "muted");
            desc.MaxLines = 2;
            desc.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
            desc.Margin = new Thickness(0, 4, 0, 0);
            texts.Children.Add(desc);
        }
        var editButton = Ui.Button("Rename", L.T("Common_Edit"), edit, "icon");
        var removeButton = Ui.Button("Delete", L.T("Common_Delete"), remove, "icon");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Top };
        buttons.Children.Add(editButton);
        buttons.Children.Add(removeButton);
        var row = new DockPanel();
        DockPanel.SetDock(number, Dock.Left);
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(number);
        row.Children.Add(buttons);
        row.Children.Add(texts);
        var card = new Border { Child = row, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
        card.Classes.Add("card");
        card.Padding = new Thickness(12);
        card.DoubleTapped += (_, _) => edit();
        return card;
    }

    private static string T(TextBox b) => b.Text?.Trim() ?? "";

    private static StackPanel Page(params Control[] children)
    {
        // room on the right so that the scroll bar never touches the fields
        var p = new StackPanel { Spacing = 12, Margin = new Thickness(24, 16, 28, 16) };
        p.Children.AddRange(children);
        return p;
    }

    private static TextBlock Section(string text)
    {
        var t = new TextBlock { Text = text };
        t.Classes.Add("section");
        return t;
    }

    private static StackPanel Field(string label, Control input, string? hint = null)
    {
        var p = new StackPanel { Spacing = 4 };
        p.Children.Add(Dialogs.Text(label, "muted small"));
        p.Children.Add(input);
        if (hint != null) p.Children.Add(Dialogs.Text(hint, "muted small"));
        return p;
    }

    /// <summary>Fields side by side, of equal width.</summary>
    private static Grid Columns(params Control[] fields)
    {
        var g = new Grid { ColumnSpacing = 12 };
        for (var i = 0; i < fields.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            Grid.SetColumn(fields[i], i);
            g.Children.Add(fields[i]);
        }
        return g;
    }

    /// <summary>What comes from project.yml for every manual: shown, not edited here.</summary>
    private static Control Inherited(string title, IEnumerable<string> items)
    {
        var list = items.ToList();
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(Dialogs.Text(title, "muted small"));
        if (list.Count == 0) p.Children.Add(Dialogs.Text(L.T("Details_NoneInProject"), "muted small"));
        else
        {
            var wrap = new WrapPanel();
            foreach (var i in list)
            {
                var chip = new Border { Child = new TextBlock { Text = i }, Margin = new Thickness(0, 0, 6, 6) };
                chip.Classes.Add("chip");
                wrap.Children.Add(chip);
            }
            p.Children.Add(wrap);
        }
        var box = new Border { Child = p };
        box.Classes.Add("inset");
        return box;
    }
}

/// <summary>One version of the history: number, date, a short title (the status sheet's line) and its description.</summary>
public static class VersionEntry
{
    /// <returns>Whether it was saved, and whether it becomes the document's current version.</returns>
    public static async Task<(bool Saved, bool Current)> Show(Window owner, HistoryData entry, string dateFormat, bool isNew)
    {
        Window v = null!;
        var saved = false;
        var version = new VersionBox(entry.Version, L.T("Team_Version"));
        var date = new DateBox(entry.Date, dateFormat, L.T("Team_Date"));
        var title = new TextBox { Text = entry.Changes, PlaceholderText = L.T("Details_TitlePlaceholder"), MaxLength = 200 };
        Avalonia.Automation.AutomationProperties.SetName(title, L.T("Details_Title"));
        var description = new TextBox
        {
            Text = entry.Description, PlaceholderText = L.T("Details_DescriptionPlaceholder"), AcceptsReturn = true,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, Height = 180, VerticalContentAlignment = VerticalAlignment.Top,
        };
        Avalonia.Automation.AutomationProperties.SetName(description, L.T("Details_Description"));
        var current = new CheckBox { Content = L.T("Details_MakeCurrent"), IsChecked = isNew };

        var grid = new Grid { ColumnSpacing = 12, ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var versionField = Labeled(L.T("Team_Version"), version);
        var dateField = Labeled(L.T("Team_Date"), date);
        Grid.SetColumn(dateField, 1);
        grid.Children.Add(versionField);
        grid.Children.Add(dateField);

        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 20), Spacing = 14, Width = 520 };
        root.Children.Add(grid);
        root.Children.Add(Labeled(L.T("Details_Title"), title, L.T("Details_TitleHint")));
        root.Children.Add(Labeled(L.T("Details_Description"), description));
        root.Children.Add(current);
        var ok = Dialogs.Button(L.T(isNew ? "Common_Add" : "Common_Save"), () =>
        {
            if (!version.IsValid || version.Text.Length == 0) { version.Focus(); return; }
            if (string.IsNullOrWhiteSpace(title.Text)) { title.Focus(); return; }
            entry.Version = version.Text;
            entry.Date = date.Value;
            entry.Changes = title.Text.Trim();
            entry.Description = description.Text?.Replace("\r\n", "\n").Trim() ?? "";
            saved = true;
            v.Close();
        }, true);
        ok.Name = "Accept";
        root.Children.Add(Dialogs.Footer(Dialogs.Button(L.T("Common_Cancel"), () => v.Close()), ok));
        v = Dialogs.Window(L.T(isNew ? "Details_NewVersion" : "Details_EditVersion"), root, 560);
        v.Opened += (_, _) => (isNew ? title : (Control)title).Focus();
        await v.ShowDialog(owner);
        return (saved, saved && current.IsChecked == true);
    }

    private static StackPanel Labeled(string label, Control input, string? hint = null)
    {
        var p = new StackPanel { Spacing = 4 };
        p.Children.Add(Dialogs.Text(label, "muted small"));
        p.Children.Add(input);
        if (hint != null) p.Children.Add(Dialogs.Text(hint, "muted small"));
        return p;
    }
}
