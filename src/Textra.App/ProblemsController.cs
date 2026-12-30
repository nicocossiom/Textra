using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>Problems panel: filters, scope and automatic fixes.</summary>
internal sealed class ProblemsController(MainWindow shell)
{
    private ProblemIndex _index = new([]);
    private List<Problem> _problems
    {
        get => _index.All;
        set => _index = new(value);
    }
    internal IReadOnlyList<Problem> Items => _problems;

    internal void Replace(List<Problem> problems)
    {
        _problems = problems;
        ShowProblems();
    }
    private ProblemList _problemList = null!;
    /// <summary>What has been sent to each editor, by topic: with the split view, each side has its own list.</summary>
    private readonly Dictionary<string, List<Problem>> _sentToEditor = [];

    /// <summary>What can be done with each kind of problem.</summary>
    private static string? FixName(string type) => type switch
    {
        ProblemKinds.MissingCaption => L.T("Problems_AddCaption"),
        ProblemKinds.BrokenLink => L.T("Problems_ChooseTarget"),
        ProblemKinds.BadReference => L.T("Problems_ChooseFigure"),
        ProblemKinds.UnusedImage => L.T("Problems_DeleteImage"),
        ProblemKinds.Spelling => L.T("Problems_AddToDictionary"),
        _ => Fixes.FromText.TryGetValue(type, out var a) ? a.Name : null,
    };

    private static bool AllowsMultiple(string type) => type == ProblemKinds.UnusedImage || Fixes.FromText.ContainsKey(type);

    internal void PrepareProblems()
    {
        var list = shell.C<ListBox>("Problems");
        _problemList = new ProblemList(list, p => FixName(p.Kind) is { } fix ? FixButton(p, fix) : null, ProblemMenu);
        foreach (var filter in new[] { "FilterErrors", "FilterWarnings", "FilterNotes", "FilterSpelling" })
        {
            var button = shell.C<ToggleButton>(filter);
            if (shell.CurrentSettings.ProblemFilters.TryGetValue(filter, out var enabled)) button.IsChecked = enabled;
            button.IsCheckedChanged += (_, _) =>
            {
                shell.C<DockPanel>("OutputPanel").IsVisible = false;
                shell.CurrentSettings.ProblemFilters[filter] = button.IsChecked == true;
                shell.CurrentSettings.Save();
                ShowProblems();
            };
        }
        shell.C<ToggleButton>("FilterSpelling").ContextMenu = Ui.Menu(
            Ui.Entry(L.T("Problems_AddRepeated"), "Spelling", () => _ = shell.Try(AddRepeated)),
            Ui.Entry(L.T("Problems_AddAllInManual"), "Spelling", () => _ = shell.Try(() => AddSeveral(null))));
        var scope = shell.C<ComboBox>("Scope");
        shell.C<DockPanel>("ProblemsToolbar").SizeChanged += (_, e) =>
        {
            if (shell.CurrentSettings.ShowProblems)
                shell.C<Grid>("Center").RowDefinitions[3].MinHeight = Math.Max(80, e.NewSize.Height + 36);
        };
        scope.ItemsSource = new[] { L.T("Problems_ScopeManual"), L.T("Problems_ScopeTopic") };
        scope.SelectedIndex = shell.CurrentSettings.CurrentTopicOnly ? 1 : 0;
        scope.SelectionChanged += (_, _) =>
        {
            shell.C<DockPanel>("OutputPanel").IsVisible = false;
            shell.CurrentSettings.CurrentTopicOnly = scope.SelectedIndex == 1;
            shell.CurrentSettings.Save();
            ShowProblems();
        };
        _grouping = Math.Clamp(shell.CurrentSettings.ProblemGrouping, 0, Groupings.Length - 1);
        // a context menu that a click also opens: that way the keyboard, screen readers and the tests can use it
        var groupButton = shell.C<Button>("GroupBy");
        var groupMenu = new ContextMenu();
        void FillGrouping()
        {
            groupMenu.Items.Clear();
            for (var i = 0; i < Groupings.Length; i++)
            {
                var n = i;
                groupMenu.Items.Add(Ui.Entry(Groupings[i], n == _grouping ? "Check" : null, () =>
                {
                    _grouping = shell.CurrentSettings.ProblemGrouping = n;
                    shell.CurrentSettings.Save();
                    SetHelp(groupButton, L.F("Problems_GroupTip", Groupings[n].ToLower(System.Globalization.CultureInfo.CurrentCulture)));
                    FillGrouping();
                    ShowProblems();
                }));
            }
        }
        FillGrouping();
        groupButton.ContextMenu = groupMenu;
        groupButton.Click += (_, _) => groupMenu.Open(groupButton);
        shell.C<Button>("CloseProblems").Click += (_, _) => shell.TogglePanel("problems");
        shell.C<Button>("ProblemsHeader").Click += (_, _) => shell.TogglePanel("problems");
        shell.C<Button>("FixAll").Click += (_, _) => MenuFixAll();
        list.DoubleTapped += async (_, _) => await shell.Try(() => GoToProblem(Selected()));
        list.KeyDown += async (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) await shell.Try(() => GoToProblem(Selected())); };
    }

    private static string[] Groupings => [L.T("Problems_NoGrouping"), L.T("Problems_ByTopic"), L.T("Problems_ByType")];
    private int _grouping;

    private Problem? Selected() => _problemList.Selected;

    internal void RefreshProblems()
    {
        // spelling for the whole manual takes a while: it is added when it finishes, without blocking the window
        var m = shell.Session.ActiveManual!;
        // while it is checked, the misspellings of the previous check stay, so that the underlines do not disappear
        var generation = ++_reviewGeneration;
        var key = KeyOf(m);
        var previous = _problemsManual == key ? _problems.Where(p => p.Kind == ProblemKinds.Spelling).ToList() : [];
        _problemsManual = key;
        _problems = [.. m.Check(), .. shell.CurrentSettings.Spelling ? previous : []];
        ShowProblems();
        if (!shell.CurrentSettings.Spelling) return;
        _ = shell.Try(async () =>
        {
            List<Problem> spelling;
            using (shell.Automation?.Busy("checking spelling"))
                spelling = await Task.Run(() => _review.ReviewSpelling(m));
            if (shell.Session.ActiveManual != m || generation != _reviewGeneration || !shell.CurrentSettings.Spelling) return;
            _problems = [.. _problems.Where(p => p.Kind != ProblemKinds.Spelling), .. spelling];
            ShowProblems();
            await Underline();
        });
    }

    private int _reviewGeneration;
    private string? _problemsManual;
    private string KeyOf(Manual m) => $"{shell.Session.ActiveProject?.Root}|{m.Name}";

    /// <summary>Sends the problems to the open editors, so that they underline whatever has changed.</summary>
    private async Task Underline()
    {
        if (shell.Session.TopicPath != null && shell.Session.Exists(shell.Session.TopicPath)) await shell.ActiveEditor.Numbering(shell.Session.EditorData(shell.Session.TopicPath, null));
        await shell.TabGroups.NumberInactive();
    }

    private readonly DiagnosticReview _review = new();
    internal List<Problem> Review(Manual m) => _review.Review(m, shell.CurrentSettings.Spelling);

    /// <summary>Replaces the misspelt word with the suggestion, on the problem's line or the following ones of the paragraph.</summary>
    private async Task Correct(Problem p, string suggestion)
    {
        if (shell.Session.ActiveManual == null) return;
        await shell.Session.Flush();
        var file = shell.Session.ActiveManual.FilePath(p.Topic);
        var source = SourceText.Analyze(Text.Read(file));
        var lines = source.Body.Split('\n');
        var pattern = new System.Text.RegularExpressions.Regex($@"(?<![\p{{L}}\d]){System.Text.RegularExpressions.Regex.Escape(p.Search)}(?![\p{{L}}\d])");
        for (var i = p.Line; i < Math.Min(lines.Length, p.Line + 40); i++)
        {
            // search the visible text: not code, link targets or URLs
            var visible = Mask(lines[i]);
            var found = pattern.Match(visible);
            if (!found.Success) continue;
            lines[i] = lines[i][..found.Index] + suggestion + lines[i][(found.Index + found.Length)..];
            Text.Write(file, (source with { Body = string.Join('\n', lines) }).ToString());
            await shell.Session.Reload(p.Topic);
            shell.Report(L.F("Problems_Corrected", p.Search, suggestion));
            return;
        }
    }

    /// <summary>All the words flagged in a topic (or in the manual) to the project dictionary, after confirming.</summary>
    private async Task AddSeveral(string? topic)
    {
        var words = _problems.Where(x => x.Kind == ProblemKinds.Spelling && (topic == null || x.Topic == topic)).Select(x => x.Search)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (words.Count == 0) return;
        var sample = string.Join(", ", words.Take(40));
        if (words.Count > 40) sample = L.F("Problems_SampleMore", sample, words.Count - 40);
        var question = words.Count == 1 ? L.F("Problems_AddWordsConfirm_One", sample) : L.F("Problems_AddWordsConfirm_Other", words.Count, sample);
        if (!await Dialogs.Confirm(shell, L.T("Problems_AddToDictionary"), question, L.T("Common_Add"))) return;
        Spelling.Add(shell.Session.ActiveProject!, words);
        RefreshProblems();
        shell.Report(WordsAdded(words.Count));
    }

    private static string WordsAdded(int count) =>
        count == 1 ? L.T("Problems_WordsAdded_One") : L.F("Problems_WordsAdded_Other", count);

    private static readonly System.Text.RegularExpressions.Regex NotVisible =
        new(@"`[^`]*`|\]\([^)]*\)|<[^>\s]+>|https?://\S+", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The line with code, link targets and URLs replaced by spaces of the same length.</summary>
    private static string Mask(string line) => NotVisible.Replace(line, x => new string(' ', x.Length));

    internal void AddWordFromEditor(string word) => AddToDictionary(word);

    private void AddToDictionary(string word)
    {
        Spelling.Add(shell.Session.ActiveProject!, word);
        // the word leaves the list now; the underlines are redone when the check finishes
        _problems = [.. _problems.Where(p => !(p.Kind == ProblemKinds.Spelling && p.Search.Equals(word, StringComparison.OrdinalIgnoreCase)))];
        RefreshProblems();
        _ = shell.Try(Underline);
        shell.Report(L.F("Problems_WordAdded", word));
    }

    private static void SetHelp(Control control, string text)
    {
        ToolTip.SetTip(control, text);
        Avalonia.Automation.AutomationProperties.SetName(control, text);
    }

    private (ProblemIndex Index, bool TopicOnly, string? Topic, int Grouping, bool Errors, bool Warnings, bool Notes, bool Spelling, bool SpellingEnabled, bool Vim)? _lastShown;

    internal void ShowProblems()
    {
        var topicOnly = shell.C<ComboBox>("Scope").SelectedIndex == 1;
        var topic = topicOnly ? shell.Session.TopicPath : null;
        var errors = shell.C<ToggleButton>("FilterErrors").IsChecked == true;
        var warnings = shell.C<ToggleButton>("FilterWarnings").IsChecked == true;
        var notes = shell.C<ToggleButton>("FilterNotes").IsChecked == true;
        var spellingEnabled = shell.CurrentSettings.Spelling;
        var spelling = shell.C<ToggleButton>("FilterSpelling").IsChecked == true && spellingEnabled;
        var state = (_index, topicOnly, topic, _grouping, errors, warnings, notes, spelling, spellingEnabled, shell.CurrentSettings.Vim);
        if (_lastShown == state) return;
        _lastShown = state;

        var scope = topicOnly ? _index.Topic(topic) : _index.All;
        var counts = topicOnly ? ProblemCounts.For(scope) : _index.Totals;
        void UpdateFilter(string name, int count, string message)
        {
            shell.C<TextBlock>("Num" + name).Text = count.ToString();
            var toggle = shell.C<ToggleButton>("Filter" + name);
            SetHelp(toggle, L.F(message, count));
        }
        shell.C<ToggleButton>("FilterSpelling").IsVisible = shell.CurrentSettings.Spelling;
        UpdateFilter("Errors", counts.Errors, "Problems_ShowErrors");
        UpdateFilter("Warnings", counts.Warnings, "Problems_ShowWarnings");
        UpdateFilter("Notes", counts.Notes, "Problems_ShowNotes");
        UpdateFilter("Spelling", counts.Spelling, "Problems_ShowSpelling");

        var total = _index.Totals;
        shell.C<TextBlock>("StatusErrors").Text = total.Errors.ToString();
        shell.C<TextBlock>("StatusWarnings").Text = total.Warnings.ToString();
        shell.C<TextBlock>("StatusNotes").Text = total.Notes.ToString();
        shell.Navigation.Badge("ProblemsBadge", total.Errors + total.Warnings, total.Errors > 0);

        bool Visible(Problem p) => p.Kind == ProblemKinds.Spelling ? spelling :
            p.Severity == Severity.Error ? errors : p.Severity == Severity.Warning ? warnings : notes;
        _problemList.Show(shell.Session.ActiveManual, scope.Where(Visible), _grouping,
            scope.Count, topicOnly, shell.CurrentSettings.Vim);
    }

    /// <summary>Fix button, with a drop-down to apply it to several topics at once.</summary>
    private Control FixButton(Problem p, string fix)
    {
        const int arrowWidth = 20;
        var fixButton = Ui.Button("Fix", fix, () => _ = shell.Try(() => Fix(p)));
        Avalonia.Automation.AutomationProperties.SetName(fixButton, L.F("Problems_FixName", fix));
        fixButton.Width = 28;
        fixButton.Padding = new(0);
        fixButton.Height = 20;
        fixButton.MinHeight = 0;
        if (!AllowsMultiple(p.Kind))
        {
            // Reserve the split button's outline, divider and arrow in the shared actions column.
            fixButton.Margin = new(1, 1, arrowWidth + 2, 1);
            return fixButton;
        }

        fixButton.CornerRadius = new(3, 0, 0, 3);
        var heading = L.F("Problems_ApplyFixIn", fix);
        var more = Ui.Button("Down", heading, () => { });
        more.Width = arrowWidth;
        more.Padding = new(0);
        more.Height = 20;
        more.MinHeight = 0;
        more.CornerRadius = new(0, 3, 3, 0);
        var divider = new Border { Width = 1, Classes = { "fix-divider" } };
        var split = new Border
        {
            Classes = { "fix-split" },
            CornerRadius = new(4),
            BorderThickness = new(1),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { fixButton, divider, more } }
        };
        more.Click += (_, _) =>
        {
            var menu = new MenuFlyout();
            menu.Items.Add(new MenuItem { Header = heading, IsEnabled = false, Classes = { "heading" } });
            menu.Items.Add(new Separator());
            if (Fixes.FromText.ContainsKey(p.Kind))
                menu.Items.Add(Ui.Entry(L.T("Problems_InThisTopic"), "Topic", () => _ = shell.Try(() => FixSeveral(p.Kind, "topic", p.Topic))));
            menu.Items.Add(Ui.Entry(L.T("Problems_InWholeManual"), "Manual", () => _ = shell.Try(() => FixSeveral(p.Kind, "manual", p.Topic))));
            menu.Items.Add(Ui.Entry(L.T("Problems_InWholeProject"), "Book", () => _ = shell.Try(() => FixSeveral(p.Kind, "project", p.Topic))));
            menu.ShowAt(split);
        };
        return split;
    }

    internal async Task Rules(Problem? ignore = null)
    {
        await shell.Session.Flush();
        if (shell.Session.ActiveManual is not { } m) return;
        var policy = ValidationPolicy.Load(m.Project);
        var title = L.T("Rules_Title");
        if (ignore != null)
        {
            if (!m.Check().Contains(ignore)) { await shell.Session.Reload(); return; }
            var reason = await Dialogs.Ask(shell, ignore.Message, L.T("Rules_Ignore"), new Field(L.T("Rules_Reason")));
            if (reason == null || string.IsNullOrWhiteSpace(reason[0])) return;
            policy.Exceptions[ValidationPolicy.Key(m, ignore)] = reason[0].Trim();
        }
        else
        {
            var labels = new[] { L.T("Rules_Caption"), L.T("Rules_Image"), L.T("Rules_Draft"), L.T("Rules_Note"),
                L.T("Rules_Emphasis"), L.T("Rules_TitleStyle"), L.T("Rules_List") };
            var levels = new[] { "default", "error", "warning", "suggestion", "off" };
            var names = L.T("Rules_Levels").Split('/');
            int Level(string kind) => Math.Max(0, Array.IndexOf(levels, policy.Levels.GetValueOrDefault(kind)));
            var keys = policy.Exceptions.Keys.ToList();
            var items = ValidationPolicy.Optional.Select((k, i) => new Option(labels[i] + " · " + names[Level(k)]))
                .Concat(keys.Select(k => new Option($"{L.T("Rules_Restore")} · {k} · {policy.Exceptions[k]}"))).ToList();
            var index = await Dialogs.Choose(shell, title, title, items);
            if (index < 0) return;
            if (index >= labels.Length)
            {
                var key = keys[index - labels.Length];
                if (!await Dialogs.Confirm(shell, title, key, L.T("Rules_Restore"))) return;
                policy.Exceptions.Remove(key);
            }
            else
            {
                var kind = ValidationPolicy.Optional[index];
                var fields = await Dialogs.Ask(shell, labels[index], L.T("Common_Save"),
                    new Field(title, names[Level(kind)], Options: names));
                if (fields == null) return;
                var n = Array.IndexOf(names, fields[0]);
                if (n <= 0) policy.Levels.Remove(kind);
                else policy.Levels[kind] = levels[n];
            }
        }
        policy.Save(m.Project);
        await shell.Session.Reload();
    }

    private ContextMenu ProblemMenu(Problem p)
    {
        var menu = Ui.Menu(Ui.Entry(L.T("Problems_GoTo"), "Editor", () => _ = shell.Try(() => GoToProblem(p)), active: p.Topic.Length > 0));
        // suggestions are asked for when the menu opens: asking for hundreds of rows takes seconds
        if (p.Kind == ProblemKinds.Spelling && shell.Session.ActiveManual != null)
        {
            var manual = shell.Session.ActiveManual;
            var requested = false;
            void Request()
            {
                if (requested) return;
                requested = true;
                var i = 1;
                foreach (var x in DiagnosticReview.SpellChecker(manual).Suggestions(p.Search))
                    menu.Items.Insert(i++, Ui.Entry(L.F("Problems_ChangeTo", x), "Fix", () => _ = shell.Try(() => Correct(p, x))));
            }
            menu.Opening += (_, _) => Request();
            menu.Opened += (_, _) => Request();
        }
        // a fix that can go further than this problem: the fix, and where to apply it in its submenu
        if (FixName(p.Kind) is { } name)
            menu.Items.Add(AllowsMultiple(p.Kind)
                ? FixEntry(name, p.Kind, p.Topic, () => Fix(p))
                : Ui.Entry(name, p.Kind == ProblemKinds.Spelling ? "Book" : "Fix", () => _ = shell.Try(() => Fix(p))));
        if (p.Kind == ProblemKinds.Spelling)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.Entry(L.T("Problems_AddAllInTopicToDictionary"), "Topic", () => _ = shell.Try(() => AddSeveral(p.Topic))));
            menu.Items.Add(Ui.Entry(L.T("Problems_AddAllInManualToDictionary"), "Manual", () => _ = shell.Try(() => AddSeveral(null))));
        }
        menu.Items.Add(new Separator());
        if (ValidationPolicy.Optional.Contains(p.Kind))
        {
            menu.Items.Add(Ui.Entry(L.T("Rules_Ignore"), "Check", () => _ = shell.Try(() => Rules(p))));
            menu.Items.Add(Ui.Entry(L.T("Rules_Title"), "Fix", () => _ = shell.Try(() => Rules())));
        }
        menu.Items.Add(Ui.Entry(L.T("Problems_CopyMessage"), "Copy", () => _ = shell.CopyText(p.Message)));
        return menu;
    }

    /// <summary>
    /// A fix as one menu entry, with where to apply it in its submenu: only here (when there is a problem to fix), in the
    /// topic, in the manual or in the whole project. With several fixes one chooses the fix, then how far it goes.
    /// </summary>
    private MenuItem FixEntry(string name, string kind, string? topic, Func<Task>? here)
    {
        var entry = new MenuItem { Header = name, Icon = Ui.Render("Fix") };
        Avalonia.Automation.AutomationProperties.SetName(entry, name);
        if (here != null) entry.Items.Add(Ui.Entry(L.T("Problems_FixHere"), "Fix", () => _ = shell.Try(here)));
        if (Fixes.FromText.ContainsKey(kind) && !string.IsNullOrEmpty(topic))
            entry.Items.Add(Ui.Entry(L.T("Problems_InThisTopic"), "Topic", () => _ = shell.Try(() => FixSeveral(kind, "topic", topic))));
        entry.Items.Add(Ui.Entry(L.T("Problems_InThisManual"), "Manual", () => _ = shell.Try(() => FixSeveral(kind, "manual", topic ?? ""))));
        entry.Items.Add(Ui.Entry(L.T("Problems_InWholeProject"), "Book", () => _ = shell.Try(() => FixSeveral(kind, "project", topic ?? ""))));
        return entry;
    }

    private void MenuFixAll()
    {
        var menu = new MenuFlyout();
        foreach (var group in _problems.Where(p => AllowsMultiple(p.Kind)).GroupBy(p => p.Kind))
            menu.Items.Add(FixEntry($"{FixName(group.Key)} ({group.Count()})", group.Key, shell.Session.TopicPath, null));
        var repeated = Spelling.Repeated(_problems);
        if (repeated.Count > 0)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(Ui.Entry(L.F("Problems_AddRepeatedCount", repeated.Count), "Spelling",
                () => _ = shell.Try(AddRepeated)));
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = L.T("Problems_NoAutoFixes"), IsEnabled = false });
        menu.ShowAt(shell.C<Button>("FixAll"));
    }

    /// <summary>
    /// Starts the project dictionary with the most repeated unknown words, which are almost always product terms.
    /// Shows first how dictionary.txt will look.
    /// </summary>
    internal async Task AddRepeated()
    {
        if (shell.Session.ActiveProject == null || shell.Session.ActiveManual == null) return;
        // counted on a fresh check: the list's one may be half done after saving
        var m = shell.Session.ActiveManual;
        List<Problem> spelling;
        using (shell.Automation?.Busy("checking spelling"))
            spelling = await Task.Run(() => _review.ReviewSpelling(m));
        var repeated = Spelling.Repeated(spelling);
        if (repeated.Count == 0)
        {
            shell.Report(L.T("Problems_NoRepeated"));
            return;
        }
        var file = Path.Combine(shell.Session.ActiveProject.Root, Spelling.FilePath);
        var before = File.Exists(file) ? Text.Read(file) : "";
        var copy = Path.Combine(Path.GetTempPath(), $"dictionary-{Guid.NewGuid():N}");
        Directory.CreateDirectory(copy);
        try
        {
            if (File.Exists(file)) File.Copy(file, Path.Combine(copy, Spelling.FilePath));
            Spelling.Add(new Project { Root = copy }, repeated.Select(r => r.Word));
            var after = Text.Read(Path.Combine(copy, Spelling.FilePath));
            var summary = string.Join(", ", repeated.Take(12).Select(r => $"{r.Word} ({r.Times})")) + (repeated.Count > 12 ? "…" : "");
            if (!await Dialogs.ChangesView(shell, repeated.Count == 1 ? L.F("Problems_AddRepeatedTitle_One", summary) : L.F("Problems_AddRepeatedTitle_Other", repeated.Count, summary),
                    [(Spelling.FilePath, before, after)], L.T("Common_Add"))) return;
        }
        finally { Directory.Delete(copy, true); }
        Spelling.Add(shell.Session.ActiveProject, repeated.Select(r => r.Word));
        RefreshProblems();
        shell.Report(WordsAdded(repeated.Count));
    }

    /// <summary>The open topic's problems, to underline them in the text.</summary>
    internal object[] EditorProblems(string topic)
    {
        var list = _sentToEditor[topic] = _index.Topic(topic).Where(p => (int)p.Severity <= shell.CurrentSettings.Diagnostics || p.Kind == ProblemKinds.Spelling).ToList();
        var spellChecker = shell.Session.ActiveManual != null && list.Any(p => p.Kind == ProblemKinds.Spelling)
            ? DiagnosticReview.SpellChecker(shell.Session.ActiveManual)
            : null;
        return list.Select(p => (object)new
        {
            line = p.Line,
            severity = p.Severity == Severity.Error ? "error" : p.Severity == Severity.Warning ? "warning" : "info",
            message = p.Message,
            match = p.Kind is ProblemKinds.Emphasis or ProblemKinds.FakeTitle or ProblemKinds.Variable or ProblemKinds.Spelling ? p.Search : "",
            fixes = p.Kind == ProblemKinds.Spelling && spellChecker != null
                ? spellChecker.Suggestions(p.Search).Select(x => new { id = "change:" + x, name = L.F("Problems_ChangeTo", x) }).Append(new { id = p.Kind, name = FixName(p.Kind)! }).ToArray()
                : FixName(p.Kind) is { } n ? new[] { new { id = p.Kind, name = n } } : [],
        }).ToArray();
    }

    internal Task FixFromEditor(int index, string fix)
    {
        // a side's message activates it before getting here: the open topic is that of the side that sends it
        if (shell.Session.TopicPath == null || !_sentToEditor.TryGetValue(shell.Session.TopicPath, out var list) || index < 0 || index >= list.Count) return Task.CompletedTask;
        var p = list[index];
        return fix.StartsWith("change:") ? Correct(p, fix["change:".Length..]) : Fix(p);
    }

    private async Task GoToProblem(Problem? p)
    {
        if (p == null || p.Topic.Length == 0) return;
        await shell.Session.OpenTopic(p.Topic);
        await shell.ActiveEditor.GoToLine(p.Line);
    }

    internal async Task Fix(Problem p)
    {
        if (shell.Session.ActiveManual == null) return;
        await shell.Session.Flush();
        if (p.Kind == ProblemKinds.Spelling)
        {
            AddToDictionary(p.Search);
            return;
        }
        if (p.Kind == ProblemKinds.UnusedImage)
        {
            if (!await Dialogs.Confirm(shell, L.T("Problems_DeleteImage"), L.F("Problems_DeleteImageConfirm", p.Search), L.T("Common_Delete"))) return;
            using var deletion = new LocalHistory(shell.Session.ActiveManual.Project.Root).Begin();
            deletion.Delete(shell.Session.ActiveManual.FilePath(p.Search));
            deletion.Commit();
            await shell.Session.Reload();
            return;
        }
        var file = shell.Session.ActiveManual.FilePath(p.Topic);
        var source = SourceText.Analyze(Text.Read(file));
        string? body = null;
        if (Fixes.FromText.TryGetValue(p.Kind, out var fix))
        {
            var corrected = Fixes.ApplyOne(p, source.Body);
            if (corrected == source.Body) { shell.Report(L.T("Problems_NothingToChange")); return; }
            await PreviewFix(fix.Name, [new Change(file, source.ToString(), (source with { Body = corrected }).ToString())]);
            return;
        }
        if (p.Kind == ProblemKinds.MissingCaption)
        {
            var r = await Dialogs.Ask(shell, L.T("Images_Caption"), L.T("Common_Add"), new Field(L.T("Images_Caption")));
            if (r == null || r[0].Trim().Length == 0) return;
            body = Fixes.SetCaption(source.Body, p.Search, r[0].Trim());
        }
        else if (p.Kind == ProblemKinds.BrokenLink)
        {
            var topics = shell.Session.ActiveManual.Topics.Where(t => !t.Data.Hidden).ToList();
            var i = await Dialogs.Choose(shell, L.T("Problems_LinkTarget"), L.T("Problems_Link"), topics.Select(t => new Option(t.Title, t.RelativePath)).ToList());
            if (i < 0) return;
            body = Fixes.ChangeTarget(source.Body, p.Search,
                shell.Session.ActiveManual!.Link(p.Topic, topics[i].RelativePath));
        }
        else if (p.Kind == ProblemKinds.BadReference)
        {
            var figures = shell.Session.ActiveManual.Figures;
            var i = await Dialogs.Choose(shell, L.T("Problems_ReferencedFigure"), L.T("Common_Choose"),
                figures.Select(f => new Option(L.F("Problems_FigureOption", f.Number, f.Caption), shell.Session.ActiveManual.Topic(f.Page)?.Title ?? "", shell.Session.ActiveManual.FilePath(f.Image))).ToList());
            if (i < 0) return;
            body = Fixes.ChangeTarget(source.Body, p.Search,
                shell.Session.ActiveManual!.Link(p.Topic, figures[i].Image));
        }
        if (body == null || body == source.Body) return;
        using var undo = new LocalHistory(shell.Session.ActiveManual.Project.Root).Begin();
        if (SourceText.Analyze(Text.Read(file)).Body != source.Body) throw new IOException(L.T("Recovery_Changed"));
        undo.Write(file, (source with { Body = body }).ToString());
        undo.Commit();
        await shell.Session.Reload(p.Topic);
    }

    /// <summary>Applies a fix to a topic, the manual or the project, showing the changes first.</summary>
    private async Task FixSeveral(string type, string scope, string topic)
    {
        if (shell.Session.ActiveManual == null || shell.Session.ActiveProject == null) return;
        await shell.Session.Flush();
        var manuals = scope == "project" ? shell.Session.ActiveProject.ManualNames().Select(n => shell.Session.ActiveProject.Load(n)).ToList() : [shell.Session.ActiveManual];
        if (type == ProblemKinds.UnusedImage)
        {
            var leftover = manuals.SelectMany(m => m.Check().Where(p => p.Kind == type).Select(p => m.FilePath(p.Search))).ToList();
            if (leftover.Count == 0 || !await Dialogs.Confirm(shell, L.T("Problems_DeleteUnused"),
                string.Join('\n', leftover.Select(f => Path.GetRelativePath(shell.Session.ActiveProject.Root, f))), L.F("Problems_DeleteCount", leftover.Count))) return;
            using var deletion = new LocalHistory(shell.Session.ActiveProject.Root).Begin();
            foreach (var item in leftover.Distinct(StringComparer.OrdinalIgnoreCase)) deletion.Delete(item);
            deletion.Commit();
            await shell.Session.Reload();
            return;
        }
        var files = scope == "topic" ? [shell.Session.ActiveManual.FilePath(topic)] : manuals.SelectMany(m => m.Topics.Select(t => m.FilePath(t.RelativePath))).ToList();
        var changes = Fixes.Propose(type, files);
        if (changes.Count == 0) { shell.Report(L.T("Problems_NothingToChange")); return; }
        await PreviewFix(Fixes.FromText[type].Name, changes);
    }

    private async Task PreviewFix(string name, List<Change> changes)
    {
        if (shell.Session.ActiveProject == null) return;
        if (!await Dialogs.ChangesView(shell, name,
            changes.Select(c => (Path.GetRelativePath(shell.Session.ActiveProject.Root, c.FilePath), c.Before, c.After)).ToList(),
            changes.Count == 1 ? L.T("Problems_Apply") : L.F("Problems_ApplyToTopics", changes.Count))) return;
        using var undo = new LocalHistory(shell.Session.ActiveProject.Root).Begin();
        foreach (var change in changes.DistinctBy(c => c.FilePath))
        {
            if (Text.Read(change.FilePath) != change.Before) throw new IOException(L.T("Recovery_Changed"));
            undo.Write(change.FilePath, change.After);
        }
        undo.Commit();
        await shell.Session.Reload();
        shell.Report(changes.Count == 1 ? L.T("Problems_FixApplied") : L.F("Problems_FixAppliedToTopics", changes.Count));
    }
}
