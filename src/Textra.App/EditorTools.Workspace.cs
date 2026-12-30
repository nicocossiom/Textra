using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Textra.Engine;

namespace Textra.App;

internal sealed partial class EditorTools
{
    private readonly Queue<(int Channel, string Text)> _log = new();
    private (bool Side, bool Preview, bool Problems)? _layout;

    internal async Task Sample()
    {
        var root = Directory.CreateTempSubdirectory("Textra-").FullName;
        var language = L.Language;
        await Task.Run(() => StudioGuide.Create(root, language));
        await shell.Session.OpenProject(root);
        Inspector(false);
        shell.Report(root);
    }

    internal void SetupWorkspace()
    {
        shell.C<Button>("OutputButton").Click += (_, _) => Output();
        shell.C<Expander>("TopicProperties").Expanded += (_, _) => Inspect();
        shell.C<Button>("CloseOutput").Click += (_, _) => Output();
        var filter = shell.C<ComboBox>("OutputFilter");
        filter.ItemsSource = new[] { L.T("Studio_All"), L.T("Studio_Activity"), L.T("Studio_Import"), L.T("Studio_Export"), "Git" };
        filter.SelectionChanged += (_, _) => RenderLog();
        filter.SelectedIndex = 0;
    }

    internal void Inspector(bool references) => shell.TabGroups.Current.Inspector.Show(references);

    internal void Inspect()
    {
        var props = shell.C<Expander>("TopicProperties");
        if (props.IsExpanded)
        {
            var items = shell.C<StackPanel>("PropertyItems").Children;
            items.Clear();
            if (shell.Session.ActiveManual?.Topic(shell.Session.TopicPath ?? "") is { } current)
            {
                var d = current.Data;
                items.Add(Dialogs.Text(current.Title, "heading"));
                items.Add(Dialogs.Text(current.RelativePath, "muted small"));
                items.Add(Dialogs.Text(string.Join(" · ", new[] { d.Id, d.Owner, d.Status }.Where(v => !string.IsNullOrEmpty(v)))));
                if (d.Keywords.Count > 0) items.Add(Dialogs.Text(string.Join(", ", d.Keywords)));
                if (d.Conditions.Count > 0) items.Add(Dialogs.Text(string.Join(", ", d.Conditions)));
                items.Add(Dialogs.Button(L.T("Command_TopicConditions"), () => _ = shell.Try(() => EditTopicConditions(current.RelativePath))));
                items.Add(Dialogs.Button(L.T("Studio_References"), () => Inspector(true)));
            }
        }
        foreach (var group in shell.TabGroups.Groups) group.Inspector.Refresh();
    }

    internal void Log(string text, int channel = 1)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (_log.Count >= 300) _log.Dequeue();
        _log.Enqueue((channel, $"{DateTime.Now:HH:mm:ss}   {text}"));
        RenderLog();
    }

    internal void Output()
    {
        var panel = shell.C<DockPanel>("OutputPanel");
        if (!shell.CurrentSettings.ShowProblems) shell.TogglePanel("problems");
        panel.IsVisible = !panel.IsVisible;
        RenderLog();
    }

    private void RenderLog()
    {
        if (!shell.C<DockPanel>("OutputPanel").IsVisible) return;
        var filter = shell.C<ComboBox>("OutputFilter").SelectedIndex;
        var box = shell.C<TextBox>("OutputLog");
        box.Text = string.Join('\n', _log.Where(x => filter <= 0 || x.Channel == filter).Select(x => x.Text));
        box.CaretIndex = box.Text.Length;
    }

    internal void FocusWriting()
    {
        var s = shell.CurrentSettings;
        var target = _layout ?? (Side: false, Preview: false, Problems: false);
        _layout = _layout == null ? (s.ShowSide, s.ShowPreview, s.ShowProblems) : null;
        if (target.Side != s.ShowSide) shell.TogglePanel("sidebar");
        if (target.Preview != s.ShowPreview && (target.Preview || shell.C<DockPanel>("PreviewArea").IsVisible)) shell.TogglePanel("preview");
        if (target.Problems != s.ShowProblems) shell.TogglePanel("problems");
        shell.ActiveEditor.Control.Focus();
    }

    internal async Task Template()
    {
        if (shell.Session.TopicPath == null) return;
        string T(string key) => L.T($"Studio_{key}");
        var choices = new[] { "Procedure", "Prereq", "Result", "Trouble", "Setting", "Key", "Warning" };
        var i = await Dialogs.Choose(shell, L.T("Studio_Template"), L.T("Common_Insert"), choices.Select(k => new Option(T(k))).ToList());
        if (i < 0) return;
        var name = T(choices[i]);
        var text = i switch
        {
            0 => $"## {name}\n\n1. {T("Step")} 1\n2. {T("Step")} 2\n\n**{T("Result")}** …",
            1 => $"### {name}\n\n- …",
            2 => $"**{name}** …",
            3 => $"### {name}\n\n**{T("Cause")}** …\n\n**{T("Fix")}** …",
            4 => $"| {name} | {T("Default")} | {T("Value")} |\n|---|---|---|\n| … | … | … |",
            5 => $"| {name} | {T("Value")} |\n|---|---|\n| Ctrl+K | … |",
            _ => "> [!WARNING]\n> …"
        };
        await Insert(text, false);
    }
}
