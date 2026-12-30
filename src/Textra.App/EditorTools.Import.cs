using Avalonia.Platform.Storage;
using Textra.Engine;

namespace Textra.App;

internal sealed partial class EditorTools
{
    internal async Task ImportWizard()
    {
        var title = L.T("Studio_Import");
        var type = await Dialogs.Choose(shell, L.T("Transfer_Source"), L.T("Common_Open"),
            [new("Help & Manual", L.T("Transfer_HelpHint"), Icon: "Book"),
             new(L.T("Transfer_File"), L.T("Transfer_FileHint"), Icon: "Source"),
             new(L.T("Transfer_Markdown"), L.T("Transfer_FolderHint"), Icon: "Open"),
             new(L.T("Transfer_Studio"), L.T("Transfer_ProjectHint"), Icon: "Manual")]);
        if (type < 0) return;
        string? source;
        if (type < 2)
        {
            var picked = await shell.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title, FileTypeFilter = [new FilePickerFileType(type == 0 ? "Help & Manual" : "Markdown")
                    { Patterns = type == 0 ? ["*.hmxz", "*.hmxp"] : ["*.md"] }]
            });
            source = picked.FirstOrDefault()?.TryGetLocalPath();
        }
        else source = await PickFolder(shell, title);
        if (source == null) return;
        await shell.Session.Flush();
        var current = shell.Session.ActiveProject;
        var choices = new List<Option> { new(L.T("Transfer_New")) };
        if (current != null) choices.Add(new(L.T("Transfer_Add"), current.Root));
        if (shell.Session.ActiveManual != null) choices.Add(new(L.T("Transfer_AsChapter"), ManualTitle));
        var mode = choices.Count == 1 ? 0 : await Dialogs.Choose(shell, L.T("Transfer_Move"), L.T("Transfer_Choose"), choices);
        if (mode < 0) return;
        var parent = mode == 0 ? await PickFolder(shell, L.T("Transfer_Folder")) : current!.Root;
        if (parent == null) return;
        var staging = Directory.CreateTempSubdirectory("Textra-import-");
        try
        {
            var root = Path.Combine(staging.FullName, "project");
            var report = "";
            Manual? manual = null;
            if (type == 3)
            {
                var other = Project.Open(source);
                var names = other.ManualNames();
                var index = await Dialogs.Choose(shell, L.T("Transfer_Select"), L.T("Common_Open"), names.Select(n => new Option(n)).ToList());
                if (index < 0) return;
                var selected = names[index];
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(root);
                    File.Copy(Path.Combine(source, "project.yml"), Path.Combine(root, "project.yml"));
                    foreach (var part in new[] { "template", "shared", "manuals/" + selected })
                    {
                        var folder = Path.Combine(source, part);
                        if (!Directory.Exists(folder)) continue;
                        foreach (var relative in Transfer.Files(folder))
                        {
                            var target = Path.Combine(root, part, relative);
                            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                            File.Copy(Path.Combine(folder, relative), target);
                        }
                    }
                });
                manual = Project.Open(root).Load(selected);
            }
            if (type == 0)
            {
                shell.Report(L.T("Hm_Importing"));
                var hm = await Task.Run(() => HelpAndManual.Import(source, root));
                report = HmSummary(hm);
                manual = Project.Open(root).Load(hm.Output);
            }
            var inputs = new List<Field> {
                new Field(L.T("Team_FirstManualTitle"), manual?.Config.Document.Title ?? Path.GetFileNameWithoutExtension(source)),
                new Field(L.T("Studio_Language"), (manual?.Config.Language ?? L.Language) == "es" ? "Español" : "English", Options: ["Español", "English"]) };
            if (mode == 0) inputs.Add(new Field(L.T("Team_ProjectName"), manual?.Project.Config.Name ?? Path.GetFileNameWithoutExtension(source)));
            var fields = await Dialogs.Ask(shell, title, L.T("Transfer_Analyze"), [.. inputs]);
            if (fields == null || string.IsNullOrWhiteSpace(fields[0])) return;
            var caption = fields[0].Trim();
            var lang = fields[1] == "English" ? "en" : "es";
            var name = ProjectTemplate.Folder(caption);
            shell.Report(L.T("StartScreen_Analyzing"));
            manual ??= await Task.Run(() => Transfer.Markdown(root, source, caption, lang));
            if (mode == 0 && !string.IsNullOrWhiteSpace(fields[2]))
            {
                var config = Path.Combine(root, "project.yml");
                Text.Write(config, Yaml.WithKey(Text.Read(config), "name", fields[2].Trim()));
                if (type is 1 or 2) manual.Config.Document.Project = fields[2].Trim();
            }
            manual.Config.Language = lang;
            manual.Config.HelpTitle = manual.Config.Document.Title = caption;
            manual.SaveConfig();
            var targetRoot = mode == 0 ? Path.Combine(parent,
                string.IsNullOrWhiteSpace(fields[2]) ? name : ProjectTemplate.Folder(fields[2])) : parent;
            var destination = mode switch
            {
                1 => Path.Combine(current!.ManualsFolder, name),
                2 => shell.Session.ActiveManual!.Docs,
                _ => targetRoot
            };
            if (mode != 2 && Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
                throw new IOException(L.T("Transfer_Conflict") + " " + destination);
            manual = Project.Open(root).Load(manual.Name);
            var issues = await Task.Run(manual.Check);
            report += "\n" + L.F("Transfer_Assets", Transfer.Files(manual.Docs).Count(Manual.IsImage),
                manual.ActiveConditions.Count, manual.Variables.Count);
            var staged = mode == 0 ? root : Path.Combine(staging.FullName, "addition");
            if (mode != 0)
            {
                await Task.Run(() => Transfer.StageShared(manual, current!, staged));
                manual.Config.Conditions = manual.ActiveConditions.ToList();
                foreach (var (key, value) in manual.Variables)
                    manual.Config.Variables.TryAdd(key, value);
                manual.SaveConfig();
            }
            if (mode == 1)
            {
                var target = Path.Combine(staged, "manuals", name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(manual.Folder, target);
            }
            if (mode == 2)
            {
                var original = shell.Session.ActiveManual!;
                await Task.Run(() => Transfer.StageChapter(manual, original,
                    Path.Combine(staged, "manuals", original.Name, "docs")));
                var differences = manual.Variables.Where(k => original.Variables.GetValueOrDefault(k.Key) != k.Value)
                    .Select(k => k.Key).ToList();
                if (differences.Count > 0) report += "\n" + L.T("Transfer_Differences") + " " + string.Join(", ", differences);
            }

            report = $"{caption}  →  {destination}\n{report}\n" + L.F("Transfer_Summary", manual.Topics.Count,
                issues.Count(p => p.Severity == Severity.Error), issues.Count(p => p.Severity == Severity.Warning)) +
                "\n" + L.T("Transfer_ReviewTip") + "\n" + string.Join('\n', issues.Select(p => $"{p.Topic}  {p.Message}"));
            Log(report, 2);
            if (!await Dialogs.Confirm(shell, L.T("Transfer_Check"), report, L.T("Transfer_Import"))) return;
            shell.Report(L.T("StartScreen_Installing"));
            await Task.Run(() => Transfer.Install(staged, targetRoot, projectRoot: targetRoot));
            var opened = mode == 2 ? shell.Session.ActiveManual!.Name : mode == 1 ? name : manual.Name;
            await shell.Session.OpenProject(targetRoot, opened);
            if (await Dialogs.Confirm(shell, title, report, L.T("Transfer_Report"), L.T("Common_Close")))
            {
                var chosen = await shell.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = name + "-import.txt" });
                if (chosen?.TryGetLocalPath() is { } path) await File.WriteAllTextAsync(path, report);
            }
        }
        finally { staging.Delete(true); }
    }
}
