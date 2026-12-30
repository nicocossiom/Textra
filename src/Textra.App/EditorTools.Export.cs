using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Textra.Engine;

namespace Textra.App;

internal sealed partial class EditorTools
{
    private static async Task<string?> PickFolder(Window owner, string title)
    {
        var selected = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return selected.FirstOrDefault()?.TryGetLocalPath();
    }

    private static void OpenResult(string path) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });

    internal async Task ExportWizard(bool repeat)
    {
        await shell.Session.Flush();
        if (shell.Session.ActiveManual is not { } current) return;
        var settings = shell.CurrentSettings;
        var project = current.Project;
        var topic = current.Topic(shell.Session.TopicPath ?? "");
        var chapter = topic;
        while (chapter?.Parent != null) chapter = chapter.Parent;
        var reuse = settings.ExportManual == current.Folder && settings.ExportFolder != null;
        var folder = new TextBox { Text = reuse ? settings.ExportFolder : Path.Combine(project.OutputFolder, current.Name) };
        var options = new[] { "PDF", L.T("Transfer_Help"), "CHM", "Help & Manual" }
            .Select((name, i) => new CheckBox { Name = i == 1 ? "ExportHtmlFormat" : null, Content = name, IsChecked = (settings.ExportFormats & (1 << i)) != 0 }).ToArray();
        var scope = new ComboBox
        {
            ItemsSource = new[] { L.T("Problems_ScopeManual"), L.T("Transfer_Chapter"), L.T("Transfer_Topic") },
            SelectedIndex = topic == null ? 0 : Math.Clamp(settings.ExportScope, 0, 2),
            IsEnabled = topic != null, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var conditions = new TextBox { Text = string.Join(", ", reuse && settings.ExportConditions != null ? settings.ExportConditions.AsEnumerable() : current.Config.Conditions) };
        var templates = Directory.Exists(project.TemplateFolder) ? Directory.GetFiles(project.TemplateFolder, "*.typ")
            .Select(f => Path.GetFileName(f)).OrderBy(n => n != "manual.typ").ToArray() : [];
        var template = new ComboBox { ItemsSource = templates, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (reuse && templates.Contains(settings.ExportTemplate)) template.SelectedItem = settings.ExportTemplate;
        var open = new CheckBox { Name = "OpenExportFolder", Content = L.T("Transfer_Open"), IsChecked = settings.OpenExport };
        var form = new StackPanel { Margin = new Thickness(22), Spacing = 9 };
        var window = Dialogs.Window(L.T("Studio_Export"), new ScrollViewer { Content = form }, 560, 610);
        void Label(string key, Control control)
        {
            form.Children.Add(Dialogs.Text(L.T(key), "muted small"));
            Avalonia.Automation.AutomationProperties.SetName(control, L.T(key));
        }
        var doc = current.Config.Document;
        form.Children.Add(Dialogs.Text($"{doc.Title}   ·   {doc.Version}", "heading"));
        var formats = new WrapPanel();
        foreach (var option in options) { option.Margin = new(0, 0, 14, 0); formats.Children.Add(option); }
        form.Children.Add(formats);
        var viewer = new CheckBox
        {
            Name = "ExportInteractiveDiagrams",
            Content = L.Language == "es" ? "Diagramas interactivos en HTML" : "Interactive diagrams in HTML",
            Margin = new(12, 0, 0, 0),
            IsVisible = options[1].IsChecked == true,
            IsChecked = settings.ExportInteractiveDiagrams
        };
        ToolTip.SetTip(viewer, L.Language == "es"
            ? "Permite ampliar, desplazar, abrir enlaces y mostrar capas en los diagramas."
            : "Readers can zoom, pan, open links and toggle diagram layers.");
        options[1].IsCheckedChanged += (_, _) => viewer.IsVisible = options[1].IsChecked == true;
        form.Children.Add(viewer);
        if (templates.Length > 0)
        {
            Label("Studio_PdfTemplate", template);
            form.Children.Add(template);
        }
        Label("Transfer_Scope", scope);
        form.Children.Add(scope);
        var details = Dialogs.Text("", "muted small");
        void Describe() => details.Text = scope.SelectedIndex == 0 ? L.T("Transfer_PreviewHint") :
            $"{(scope.SelectedIndex == 1 ? chapter : topic)?.Title} · {L.T("Transfer_Links")}";
        scope.SelectionChanged += (_, _) => Describe();
        Describe();
        form.Children.Add(details);
        Label("Transfer_Conditions", conditions);
        form.Children.Add(conditions);
        Label("Transfer_Folder", folder);
        var browse = Dialogs.Button(L.T("Transfer_Choose"));
        browse.Click += async (_, _) => folder.Text = await PickFolder(window, L.T("Transfer_Folder")) ?? folder.Text;
        DockPanel.SetDock(browse, Dock.Right);
        form.Children.Add(new DockPanel { Children = { browse, folder } });
        form.Children.Add(open);
        string? SelectedPath() => scope.SelectedIndex == 1 ? chapter?.RelativePath : scope.SelectedIndex == 2 ? topic?.RelativePath : null;
        string[] Tags() => (conditions.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var review = Dialogs.Button(L.T("Transfer_Review"));
        List<Problem> problems = [];
        var revision = 0;
        async Task Review()
        {
            var request = ++revision;
            review.IsEnabled = false;
            var path = SelectedPath();
            var descendants = scope.SelectedIndex == 1;
            var tags = Tags();
            try
            {
                await Task.Delay(180);
                if (revision != request) return;
                var (count, found) = await Task.Run(() =>
                {
                    var manual = Manual.Load(project, current.Name, scope: path, descendants: descendants, conditions: tags);
                    return (manual.Pages.Count, manual.Check());
                });
                if (revision != request) return;
                problems = found;
                review.Content = L.F("Transfer_Summary", count, problems.Count(p => p.Severity == Severity.Error),
                    problems.Count(p => p.Severity == Severity.Warning));
                review.IsEnabled = true;
            }
            catch (Exception ex) { if (revision == request) review.Content = ex.Message; }
        }
        scope.SelectionChanged += (_, _) => _ = Review();
        conditions.TextChanged += (_, _) => _ = Review();
        window.Opened += (_, _) => _ = Review();
        window.Closed += (_, _) => revision++;
        review.Click += async (_, _) => await Dialogs.Warn(window, L.T("Transfer_Review"),
            problems.Count == 0 ? L.T("Publish_NoProblems") : string.Join('\n', problems.Select(p => $"{p.Topic}  {p.Message}")));
        form.Children.Add(review);
        var status = Dialogs.Text("", "muted");
        form.Children.Add(status);
        var preview = Dialogs.Button(L.T("Transfer_Preview"));
        preview.Name = "ExportPreview";
        var export = Dialogs.Button(L.T("Transfer_Export"), primary: true);
        export.Name = "ExportConfirm";
        form.Children.Add(Dialogs.Footer(Dialogs.Button(L.T("Common_Cancel"), window.Close), preview, export));
        var busy = false;
        window.Closing += (_, e) => e.Cancel = busy;
        async Task Run(bool quick)
        {
            if (busy) return;
            var flags = options.Select((b, i) => b.IsChecked == true ? 1 << i : 0).Sum();
            bool interactive = (flags & 2) != 0 && viewer.IsChecked == true;
            var destination = folder.Text?.Trim() ?? "";
            if (!quick && (flags == 0 || !Path.IsPathFullyQualified(destination)))
            { status.Text = L.T("Transfer_Empty"); return; }
            var pdfTemplate = template.SelectedItem as string ?? "manual.typ";
            var selection = scope.SelectedIndex;
            var path = SelectedPath();
            var tags = Tags();
            var temp = Directory.CreateTempSubdirectory("Textra-export-");
            var keep = false;
            busy = true;
            form.IsEnabled = false;
            try
            {
                var m = await Task.Run(() => Manual.Load(project, current.Name, scope: path, descendants: selection == 1, conditions: tags));
                if (m.Pages.Count == 0) throw new InvalidOperationException(L.T("Transfer_Excluded"));
                var name = ProjectTemplate.Folder($"{doc.Code}-v{doc.Version}" + (path == null ? "" : "-" + m.Topics[0].Title));
                var output = Path.Combine(temp.FullName, name);
                var site = Path.Combine(temp.FullName, "site");
                if (quick)
                {
                    var file = await Task.Run(() => (flags & 1) != 0 ? Typst.Build(m, output + ".pdf", pdfTemplate) : Html.Build(m, site, interactiveDiagrams: interactive));
                    OpenResult(file);
                    keep = true;
                    return;
                }
                for (int i = 0; i < options.Length; i++)
                {
                    if ((flags & (1 << i)) == 0) continue;
                    status.Text = L.F("Transfer_Running", options[i].Content);
                    Log(status.Text, 3);
                    await Task.Run(() =>
                    {
                        switch (i)
                        {
                            case 0: Typst.Build(m, output + ".pdf", pdfTemplate); break;
                            case 1:
                                Html.Build(m, site, interactiveDiagrams: interactive);
                                ZipFile.CreateFromDirectory(site, output + "-help.zip");
                                Directory.Delete(site, true);
                                break;
                            case 2: Chm.Build(m, output + ".chm"); break;
                            case 3: HelpAndManual.Export(m, output + ".hmxz"); break;
                        }
                    });
                }
                var existing = Transfer.Files(temp.FullName).Where(f => File.Exists(Path.Combine(destination, f))).ToList();
                if (existing.Count > 0 && !await Dialogs.Confirm(window, L.T("Transfer_Overwrite"),
                    string.Join('\n', existing), L.T("Transfer_Export"))) return;
                await Task.Run(() => Transfer.Install(temp.FullName, destination, existing));
                settings.ExportTemplate = pdfTemplate;
                settings.ExportManual = current.Folder;
                settings.ExportConditions = tags;
                settings.ExportFolder = destination;
                settings.ExportScope = selection;
                settings.ExportFormats = flags;
                if ((flags & 2) != 0) settings.ExportInteractiveDiagrams = interactive;
                settings.OpenExport = open.IsChecked == true;
                settings.Save();
                Log(destination, 3);
                shell.Report(destination);
                if (settings.OpenExport) OpenResult(destination);
                busy = false;
                window.Close();
            }
            catch (Exception ex) { status.Text = ex.Message; Log(ex.Message, 3); }
            finally
            {
                busy = false;
                form.IsEnabled = true;
                if (!keep) temp.Delete(true);
            }
        }
        preview.Click += async (_, _) => await Run(true);
        export.Click += async (_, _) => await Run(false);
        if (repeat && reuse) window.Opened += async (_, _) => await Run(false);
        await window.ShowDialog(shell);
    }
}
