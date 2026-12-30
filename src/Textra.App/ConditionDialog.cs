using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>What the conditions dialog returns: the conditions chosen, or that the part's markers go away.</summary>
public sealed record ConditionChoice(IReadOnlyList<string> Names, bool Not, bool Remove = false, bool AddElse = false);

/// <summary>
/// Chooses the conditions of a conditional block (or of a topic): typed with suggestions from the conditions the
/// project knows, or picked from them below; it says at once whether the part is published in the manual open.
/// </summary>
public static partial class ConditionDialog
{
    [GeneratedRegex(@"[^\p{L}\p{N}_.-]")]
    private static partial Regex NotInName();

    /// <summary>A condition name: letters, digits, "-", "_" and "."; spaces become "-".</summary>
    public static string Clean(string s) => NotInName().Replace(Regex.Replace(s.Trim(), @"\s+", "-"), "");

    /// <summary>A term: a condition's name, or a variable and its values ("platform = pda | web").</summary>
    public static string CleanTerm(string s)
    {
        if (!s.Contains('=')) return Clean(s);
        var term = ConditionTerm.Parse(s);
        var values = term.Values.Select(Clean).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var name = Clean(term.Name);
        return name.Length == 0 || values.Count == 0 ? "" : new ConditionTerm(name, values).ToString();
    }

    /// <summary>
    /// The suggestions for what is typed: conditions by name; for a variable, each of its values ("platform = pda"),
    /// and after "=" (or "|") the values not written yet.
    /// </summary>
    private static IEnumerable<(string Term, bool Variable)> Suggest(string typed, IReadOnlyList<string> conditions,
        IReadOnlyDictionary<string, VariableDefinition> variables)
    {
        static bool Has(string s, string part) => s.Contains(part, StringComparison.OrdinalIgnoreCase);
        static int Rank(string s, string part) => s.StartsWith(part, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        var eq = typed.IndexOf('=');
        if (eq >= 0)
        {
            var name = typed[..eq].Trim();
            if (!variables.TryGetValue(name, out var def)) yield break;
            var parts = typed[(eq + 1)..].Split('|').Select(x => x.Trim()).ToList();
            var last = parts[^1];
            var written = parts.Take(parts.Count - 1).Where(x => x.Length > 0).ToList();
            foreach (var o in def.Options.Where(o => Has(o, last) && !written.Contains(o, StringComparer.OrdinalIgnoreCase)).OrderBy(o => Rank(o, last)))
                yield return (new ConditionTerm(name, [.. written, o]).ToString(), true);
            yield break;
        }
        foreach (var n in conditions.Where(n => Has(n, typed)).OrderBy(n => Rank(n, typed)))
            yield return (n, false);
        foreach (var (name, def) in variables.Where(x => Has(x.Key, typed)).OrderBy(x => Rank(x.Key, typed)))
            foreach (var o in def.Options)
                yield return (new ConditionTerm(name, [o]).ToString(), true);
    }

    /// <param name="manual">The manual open, as its readers know it (the help's title).</param>
    /// <param name="block">A conditional block (it can be "hide if" and have an "otherwise"); otherwise a topic's conditions.</param>
    /// <param name="editing">The block exists: it can be removed and get an "otherwise".</param>
    /// <param name="context">The manual open's conditions and variable values, to say whether the part is published.</param>
    /// <param name="variables">The project's variables: those with options are suggested as terms ("platform = pda").</param>
    public static async Task<ConditionChoice?> Show(Window owner, string title, IReadOnlyList<string> known, ConditionContext context,
        IReadOnlyDictionary<string, VariableDefinition> variables, IReadOnlyDictionary<string, string> values, string manual,
        IReadOnlyList<string> chosen, bool not = false, bool block = true, bool editing = false, bool canAddElse = false)
    {
        Window v = null!;
        ConditionChoice? result = null;
        var active = context.Active;
        var all = known.Concat(chosen.Where(c => !c.Contains('='))).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var activeHere = L.T("Conditions_ActiveHere");
        bool Holds(string term) => context.Holds(ConditionTerm.Parse(term));

        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 20), Spacing = 14, Width = 460 };

        // show only if / hide if
        var show = new RadioButton { Content = L.T("Conditions_ShowIf"), GroupName = "kind", IsChecked = !not };
        var hide = new RadioButton { Content = L.T("Conditions_HideIf"), GroupName = "kind", IsChecked = not };
        if (block)
        {
            var segments = new StackPanel();
            segments.Classes.Add("segmented");
            segments.Children.Add(show);
            segments.Children.Add(hide);
            var seg = new Border { Child = segments };
            seg.Classes.Add("segmented");
            root.Children.Add(seg);
        }

        var hint = Dialogs.Text("", "muted small");
        root.Children.Add(hint);

        var green = Brush("PassSoft");
        var tokens = new TokenBox(chosen,
            typed => Suggest(typed, all, variables)
                .Select(x => new Suggestion(x.Term, Holds(x.Term) ? (x.Variable ? L.T("Conditions_ValueHere") : activeHere) : x.Variable ? L.T("Conditions_Variable") : "")),
            L.T(variables.Count > 0 ? "Conditions_TypeOrChooseVariables" : "Conditions_TypeOrChoose"), CleanTerm, n => Holds(n) ? green : null);
        Avalonia.Automation.AutomationProperties.SetName(tokens, L.T("Conditions_Choose"));
        root.Children.Add(tokens);

        // the project's conditions and the values of its variables, to add with a click
        var others = new WrapPanel();
        var othersGroup = new StackPanel { Spacing = 6 };
        othersGroup.Children.Add(Dialogs.Text(L.T("Conditions_ProjectConditions"), "muted small"));
        othersGroup.Children.Add(others);
        root.Children.Add(othersGroup);
        var choices = variables.Where(x => x.Value.Options.Count > 0).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var variableGroup = new StackPanel { Spacing = 6 };
        if (choices.Count > 0)
        {
            variableGroup.Children.Add(Dialogs.Text(L.T("Conditions_ProjectVariables"), "muted small"));
            foreach (var (name, def) in choices)
            {
                var row = new WrapPanel();
                row.Children.Add(new TextBlock
                {
                    Text = name + " =", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6),
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                });
                foreach (var o in def.Options)
                {
                    var b = new Button { Content = o, Margin = new Thickness(0, 0, 6, 6) };
                    b.Classes.Add("chipbutton");
                    var current = string.Equals(values.GetValueOrDefault(name), o, StringComparison.OrdinalIgnoreCase);
                    if (current) ToolTip.SetTip(b, L.T("Conditions_ValueHere"));
                    if (current) b.Classes.Add("current");
                    b.Click += (_, _) => AddValue(name, o);
                    row.Children.Add(b);
                }
                variableGroup.Children.Add(row);
            }
            root.Children.Add(variableGroup);
        }
        // a value of a variable that already has a term joins it ("platform = pda | web")
        void AddValue(string name, string value)
        {
            var existing = tokens.Tokens.Select(ConditionTerm.Parse).FirstOrDefault(t => t.IsVariable && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing == null) { tokens.Add(new ConditionTerm(name, [value]).ToString()); return; }
            if (existing.Values.Contains(value, StringComparer.OrdinalIgnoreCase)) return;
            tokens.Remove(existing.ToString());
            tokens.Add(new ConditionTerm(name, [.. existing.Values, value]).ToString());
        }

        // published or not in this manual
        var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
        var verdict = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        var here = active.Order().Concat(choices.Where(x => values.GetValueOrDefault(x.Key) is { Length: > 0 })
            .Select(x => $"{x.Key} = {values[x.Key]}")).ToList();
        var contextText = Dialogs.Text(here.Count == 0 ? L.T("Conditions_NoneActiveHere") : L.F("Conditions_ActiveHereList", string.Join(" · ", here)), "muted small");
        var texts = new StackPanel { Spacing = 2 };
        texts.Children.Add(verdict);
        texts.Children.Add(contextText);
        var stateRow = new DockPanel();
        DockPanel.SetDock(dot, Dock.Left);
        dot.Margin = new Thickness(0, 4, 10, 0);
        stateRow.Children.Add(dot);
        stateRow.Children.Add(texts);
        var state = new Border { Child = stateRow };
        state.Classes.Add("inset");
        root.Children.Add(state);

        var addElse = new CheckBox { Content = L.T("Conditions_AddElse") };
        if (block && editing && canAddElse) root.Children.Add(addElse);

        void Update()
        {
            var names = tokens.Tokens;
            var hiding = block && hide.IsChecked == true;
            hint.Text = !block ? L.T("Conditions_TopicHelp") : hiding ? L.T("Conditions_HideHelp") : L.T("Conditions_ShowHelp");
            others.Children.Clear();
            foreach (var n in all.Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)))
            {
                var b = new Button { Content = Ui.TextIcon("Plus", n, "mini"), Margin = new Thickness(0, 0, 6, 6) };
                b.Classes.Add("chipbutton");
                if (active.Contains(n)) ToolTip.SetTip(b, activeHere);
                b.Click += (_, _) => tokens.Add(n);
                others.Children.Add(b);
            }
            othersGroup.IsVisible = others.Children.Count > 0;
            bool published;
            if (names.Count == 0)
            {
                published = !block;
                verdict.Text = block ? L.T("Conditions_NoneChosen") : L.F("Conditions_EveryManual", manual);
            }
            else
            {
                var any = names.Any(Holds);
                published = hiding ? !any : any;
                verdict.Text = L.F(published ? "Conditions_Published" : "Conditions_NotPublished", manual);
            }
            dot.Background = names.Count == 0 && block ? Brush("Muted") : published ? Brush("Pass") : Brush("Muted");
        }
        tokens.Changed += Update;
        show.IsCheckedChanged += (_, _) => Update();

        var ok = Dialogs.Button(L.T(editing || !block ? "Common_Save" : "Common_Insert"), () =>
        {
            if (block && tokens.Tokens.Count == 0) { tokens.FocusInput(); return; }
            result = new ConditionChoice([.. tokens.Tokens], block && hide.IsChecked == true, AddElse: addElse.IsChecked == true);
            v.Close();
        }, true);
        ok.Name = "Accept";
        var footer = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var right = Dialogs.Footer(Dialogs.Button(L.T("Common_Cancel"), () => v.Close()), ok);
        DockPanel.SetDock(right, Dock.Right);
        footer.Children.Add(right);
        if (block && editing)
        {
            var remove = Dialogs.Button(L.T("Conditions_Remove"), () => { result = new ConditionChoice([], false, Remove: true); v.Close(); });
            remove.Name = "RemoveCondition";
            remove.Classes.Add("danger");
            remove.HorizontalAlignment = HorizontalAlignment.Left;
            ToolTip.SetTip(remove, L.T("Conditions_RemoveHelp"));
            footer.Children.Add(remove);
        }
        root.Children.Add(footer);

        Update();
        v = Dialogs.Window(title, root, 500);
        // Enter in the box adds a condition; Ctrl+Enter accepts
        v.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)) ok.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        };
        v.Opened += (_, _) => tokens.FocusInput();
        await v.ShowDialog(owner);
        return result;
    }

    private static IBrush? Brush(string key) =>
        Application.Current!.TryGetResource(key, Application.Current.ActualThemeVariant, out var b) ? b as IBrush : null;
}
