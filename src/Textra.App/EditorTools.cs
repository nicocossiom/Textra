using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Textra.Engine;

namespace Textra.App;

/// <summary>The editor's toolbar: allowed styles and insertions.</summary>
internal sealed partial class EditorTools(MainWindow shell)
{
    internal async Task EditorCommand(string name, string target)
    {
        if (shell.Session.ActiveManual == null || shell.Session.TopicPath == null) return;
        switch (name)
        {
            case "figure": await InsertImage(); break;
            case "reference": await InsertReference(); break;
            case "link": await InsertLink(); break;
            case "variable": await InsertVariable(); break;
            case "shared": await InsertShared(); break;
            case "condition": await InsertCondition(); break;
            case "editCondition": await EditCondition(target); break;
            case "addDictionary": if (target.Length > 0) shell.Diagnostics.AddWordFromEditor(target); break;
            case "topicConditions": await EditTopicConditions(shell.Session.TopicPath); break;
            case "showCommit": await shell.Repository.ShowBlameCommit(target); break;
            case "toggleBlame": await shell.Repository.ToggleBlame(); break;
            case "topicHistory": if (shell.Session.TopicPath != null) await shell.Repository.ShowTopicHistory(shell.Session.TopicPath); break;
            case "anchor": await InsertAnchor(); break;
            case "editShared":
                if (target.Length > 0 && SharedItems().Contains(target)) await shell.Session.OpenTopic(MainWindow.Shared + target);
                else await EditShared();
                break;
            case "usages": await shell.Navigation.ShowUsages(Paths.Resolve(shell.Session.TopicPath, Uri.UnescapeDataString(target))); break;
            case "openImage":
            case "copyImage":
            case "locateImage":
            {
                var path = Paths.Resolve(shell.Session.TopicPath, Uri.UnescapeDataString(target));
                var file = Path.GetFullPath(shell.Session.ActiveManual.FilePath(path));
                if (!Manual.IsImage(file) || !Path.GetRelativePath(shell.Session.ActiveManual.Project.Root, file)
                    .StartsWith("manuals" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && !Path.GetRelativePath(shell.Session.ActiveManual.Project.Root, file)
                    .StartsWith("shared" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
                if (name == "openImage") await FigureViewer.OpenFile(shell, file);
                else if (name == "locateImage")
                {
                    shell.ShowPanel("images");
                    shell.C<TextBox>("FilterImages").Text = Path.GetFileName(file);
                }
                else if (shell.Clipboard != null)
                {
                    using var bitmap = new Bitmap(file);
                    await shell.Clipboard.SetBitmapAsync(bitmap);
                }
                break;
            }
            case "replace": await ReplaceImage(Paths.Resolve(shell.Session.TopicPath, Uri.UnescapeDataString(target))); break;
            case "pasteClipboard": await PasteClipboard(); break;
            case "whiteboard": await InsertBoard(); break;
            case "editDrawing": OpenDrawing(shell.Session.ActiveManual.FilePath(Paths.Resolve(shell.Session.TopicPath, Uri.UnescapeDataString(target)))); break;
        }
    }

    /// <summary>Opens the figure’s editor and refreshes the topic after saved changes.</summary>
    private void OpenDrawing(string file)
    {
        file = Path.GetFullPath(file);
        var opened = shell.OwnedWindows.FirstOrDefault(v => v is BoardWindow &&
            string.Equals(v.Tag as string, file, StringComparison.OrdinalIgnoreCase));
        if (opened != null) { opened.Activate(); return; }
        var changed = false;
        void Saved(string path)
        {
            changed = true;
            foreach (var group in shell.TabGroups.Groups)
                if (group.Editor is EditorHost editor)
                    editor.Visual.RefreshDrawing(path);
        }
        var window = new BoardWindow(shell, file, Saved);
        window.Tag = file;
        window.Closed += async (_, _) =>
        {
            if (!changed) return;
            await shell.Try(async () =>
            {
                var opened = shell.Session.TopicPath;
                await shell.Session.Flush();
                shell.Session.InvalidateTopic();
                await shell.Session.Reload(opened);
                // Refresh the drawing in both views without changing the Markdown.
                IImageRefreshTarget?[] views = [shell.ActiveEditor, shell.HelpPanel.Existing];
                foreach (var view in views.OfType<IImageRefreshTarget>())
                    try { await view.RefreshImage(Path.GetFileName(file)); }
                    catch (InvalidOperationException) { } // view with no page yet
            });
        };
        window.Show(shell);
    }

    private async Task PasteClipboard()
    {
        if (shell.Clipboard == null) return;
        if (await shell.Clipboard.TryGetBitmapAsync() is { } map)
        {
            using var m = new MemoryStream();
            map.Save(m, PngBitmapEncoderOptions.Default);
            await AddFigure(m.ToArray());
        }
        else if (await shell.Clipboard.TryGetTextAsync() is { Length: > 0 } text) await Insert(text, !text.Contains('\n'));
    }

    internal async Task Insert(string markdown, bool inLine)
    {
        shell.ActiveEditor.Control.Focus();
        await shell.ActiveEditor.Insert(markdown, inLine);
    }

    /// <summary>The open manual as its readers know it: the help's title, or its folder's name.</summary>
    private string ManualTitle => shell.Session.ActiveManual is { Config.HelpTitle: { Length: > 0 } t } ? t : shell.Session.ActiveManual?.Name ?? "";

    /// <summary>The words of the open manual's language, for what is written into its topics (not the UI's).</summary>
    internal ManualWords Words => ManualWords.For(shell.Session.ActiveManual?.Config.Language);

    private Task Warning(string type) => Insert($"> [!{type}]\n> {Words.CalloutText}", false);

    internal static string Escape(string s) => s.Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]");

    internal async Task InsertReference()
    {
        if (shell.Session.ActiveManual == null || shell.Session.TopicPath == null) return;
        await shell.Session.Flush();
        var figures = shell.Session.ActiveManual.Figures;
        var i = await Dialogs.Choose(shell, L.T("Tools_FigureReference"), L.T("Common_Insert"),
            figures.Select(f => new Option(L.F("Tools_FigureNumber", f.Number, f.Caption), shell.Session.ActiveManual.Topic(f.Page)?.Title ?? "", shell.Session.ActiveManual.FilePath(f.Image))).ToList());
        if (i >= 0) await Insert($"[{Words.Figure}]({shell.Session.ActiveManual.Link(shell.Session.TopicPath, figures[i].Image).Replace(" ", "%20")})", true);
    }

    /// <summary>A link to another topic, or to a section or anchor in it.</summary>
    internal async Task InsertLink()
    {
        if (shell.Session.ActiveManual == null || shell.Session.TopicPath == null) return;
        var topics = shell.Session.ActiveManual.Topics.Where(t => t.RelativePath != shell.Session.TopicPath && !t.Data.Hidden && !t.Excluded).ToList();
        var i = await Dialogs.Choose(shell, L.T("Tools_LinkToTopic"), L.T("Common_Insert"),
            topics.Select(t => new Option(new string(' ', 3 * (t.Depth - 1)) + t.Title)).ToList());
        if (i < 0)
            return;
        var target = topics[i];
        var link = shell.Session.ActiveManual.Link(shell.Session.TopicPath, target.RelativePath);
        var title = target.Title;
        // its sections (the headings after the title) and anchors, if it has any
        var places = new List<(string Text, string Detail, string Id)>();
        if (shell.Session.ActiveManual.Page(target.RelativePath) is { } page)
        {
            var headings = page
                .HeadingIds.OrderBy(h => h.Key.Span.Start)
                .Skip(1)
                .Select(h =>
                    (
                        Text: new string(' ', 3 * Math.Max(0, h.Key.Level - 2))
                            + Anchors.WithoutId(Manual.PlainText(h.Key)).Trim(),
                        Detail: "#" + h.Value,
                        Id: h.Value
                    )
                )
                .ToList();
            places.AddRange(headings);
            var ids = page.HeadingIds.Values.ToHashSet();
            places.AddRange(
                page.Anchors.Where(a => !ids.Contains(a))
                    .Order()
                    .Select(a => (L.F("Tools_AnchorPlace", a), "#" + a, a))
            );
        }
        if (places.Count > 0)
        {
            var options = places
                .Select(p => new Option(p.Text, p.Detail))
                .Prepend(new Option(L.T("Tools_TopicStart"), target.Title))
                .ToList();
            var k = await Dialogs.Choose(
                shell,
                L.F("Tools_LinkToPlace", target.Title),
                L.T("Common_Insert"),
                options
            );
            if (k < 0)
                return;
            if (k > 0)
            {
                link += "#" + places[k - 1].Id;
                title = places[k - 1].Text.Trim();
            }
        } await Insert($"[{Escape(title)}]({link})", true);
    }

    internal async Task InsertVariable()
    {
        if (shell.Session.ActiveManual == null) return;
        var names = shell.Session.ActiveManual.Variables.Keys.Order().ToList();
        if (names.Count == 0)
        {
            await Dialogs.Warn(shell, L.T("Tools_Variables"), L.T("Tools_NoVariables"));
            return;
        }
        var i = await Dialogs.Choose(shell, L.T("Tools_Variable"), L.T("Common_Insert"), names.Select(n => new Option(n, shell.Session.ActiveManual.Variables[n])).ToList());
        if (i >= 0) await Insert($"{{{{{names[i]}}}}}", true);
    }

    internal List<string> SharedItems() => Directory.Exists(shell.Session.ActiveProject!.SharedFolder)
        ? Directory.GetFiles(shell.Session.ActiveProject.SharedFolder, "*.md").Select(f => Path.GetFileName(f)!).Order().ToList()
        : [];

    private async Task<string?> ChooseShared(string accept)
    {
        if (shell.Session.ActiveProject == null) return null;
        var files = SharedItems();
        var i = await Dialogs.Choose(shell, L.T("Tools_SharedContent"), accept,
            files.Select(f => new Option(f, Text.Read(Path.Combine(shell.Session.ActiveProject.SharedFolder, f)).Split('\n')[0].TrimStart('#', ' '))).ToList());
        return i >= 0 ? files[i] : null;
    }

    internal async Task InsertShared()
    {
        if (await ChooseShared(L.T("Common_Insert")) is { } f) await Insert($"--8<-- \"{f}\"", false);
    }

    internal async Task EditShared()
    {
        if (await ChooseShared(L.T("Common_Edit")) is { } f) await shell.Session.OpenTopic(MainWindow.Shared + f);
    }

    /// <summary>The selection (or a new paragraph) goes inside a conditional block with the conditions chosen.</summary>
    internal async Task InsertCondition()
    {
        var known = shell.Session.ActiveManual!.KnownConditions();
        var r = await ConditionDialog.Show(
            shell,
            L.T("Tools_ConditionalBlock"),
            known,
            shell.Session.ActiveManual.Context,
            shell.Session.ActiveProject!.Config.Variables,
            shell.Session.ActiveManual.Variables,
            ManualTitle,
            []
        );
        if (r == null)
            return;
        shell.ActiveEditor.Control.Focus();
        await shell.ActiveEditor.WrapCondition(Conditions.Open(r.Names, r.Not));
    }

    /// <summary>A conditional block clicked in the editor: target is { index, not, names, hasElse, hasEnd }.</summary>
    private async Task EditCondition(string target)
    {
        using var json = JsonDocument.Parse(target);
        var t = json.RootElement;
        var index = t.GetProperty("index").GetInt32();
        var names = t.GetProperty("names").EnumerateArray().Select(n => n.GetString()!).ToList();
        var r = await ConditionDialog.Show(
            shell,
            L.T("Conditions_EditTitle"),
            shell.Session.ActiveManual!.KnownConditions(),
            shell.Session.ActiveManual.Context,
            shell.Session.ActiveProject!.Config.Variables,
            shell.Session.ActiveManual.Variables,
            ManualTitle,
            names,
            t.GetProperty("not").GetBoolean(),
            editing: true,
            canAddElse: !t.GetProperty("hasElse").GetBoolean()
                && t.GetProperty("hasEnd").GetBoolean()
        );
        if (r == null)
            return;
        shell.ActiveEditor.Control.Focus();
        var open = r.Remove ? null : Conditions.Open(r.Names, r.Not);
        await shell.ActiveEditor.ReplaceCondition(index, open);
        if (r.AddElse)
            await shell.ActiveEditor.AddElse(index);
    }

    /// <summary>The conditions in the topic's header: it (and its subtopics) is published only in some manuals.</summary>
    internal async Task EditTopicConditions(string? topic)
    {
        if (topic == null || topic.StartsWith(MainWindow.Shared))
            return;
        await shell.Session.Flush();
        if (shell.Session.ActiveManual!.Topic(topic) is not { } t)
            return;
        // for the first topic of a shared chapter, they go in the topic that includes it: they apply only to this manual
        var file = shell.Session.ActiveManual.FilePath(shell.Session.ActiveManual.ConditionsFile(t));
        var source = SourceText.Analyze(Text.Read(file));
        var r = await ConditionDialog.Show(
            shell,
            L.T("Conditions_TopicTitle"),
            shell.Session.ActiveManual!.KnownConditions(),
            shell.Session.ActiveManual.Context,
            shell.Session.ActiveProject!.Config.Variables,
            shell.Session.ActiveManual.Variables,
            ManualTitle,
            source.Data.Conditions,
            block: false
        );
        if (r == null || r.Names.SequenceEqual(source.Data.Conditions))
            return;
        Text.Write(
            file,
            source.WithKey("conditions", r.Names.Count == 0 ? null : r.Names.ToList()).ToString()
        );
        if (topic == shell.Session.TopicPath)
            await shell.ActiveEditor.SetProperties(new(Conditions: r.Names));
        if (shell.Session.TopicPath != null)
            await shell.Session.Refresh();
        else
            await shell.Navigation.AfterReorganizing(topic);
    }

    /// <summary>The manual as a CHM help file (HTML Help Workshop compiles it); it can be opened at the end.</summary>
    internal async Task ExportManual(bool pdf)
    {
        if (shell.Session.ActiveManual == null) return;
        await shell.Session.Flush();
        var publishing = new Publishing(shell.Session.ActiveProject!, shell.Session.ActiveManual.Name, null);
        var title = L.T(pdf ? "Export_Pdf" : "Export_Help");
        shell.Report(title);
        string file;
        var interactive = shell.CurrentSettings.ExportInteractiveDiagrams;
        using (shell.Automation?.Busy(title))
            file = await Task.Run(() => pdf ? publishing.ExportPdf() : publishing.ExportHelp(interactive));
        shell.Report(file);
        if (await Dialogs.Confirm(shell, title, file, L.T("Common_Open"), L.T("Common_Close")))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
    }

    internal async Task ExportChm()
    {
        if (shell.Session.ActiveManual == null)
            return;
        await shell.Session.Flush();
        var (project, name) = (shell.Session.ActiveProject!, shell.Session.ActiveManual.Name);
        shell.Report(L.T("Chm_Generating"));
        string file;
        using (shell.Automation?.Busy(L.T("Chm_Generating")))
            file = await Task.Run(() => Chm.Build(project.Load(name)));
        shell.Report(L.F("Chm_Generated", Path.GetFileName(file)));
        if (
            await Dialogs.Confirm(
                shell,
                L.T("Command_ExportChm"),
                L.F("Chm_GeneratedAt", file),
                L.T("Common_Open"),
                L.T("Common_Close")
            )
        )
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true }
            );
    }

    /// <summary>What an import or export of Help &amp; Manual did, and what it could not carry over.</summary>
    private static string HmSummary(HelpAndManualReport r)
    {
        var text = new System.Text.StringBuilder(L.F("Hm_Counts", r.Topics, r.Images));
        if (r.Conditions.Count > 0) text.Append("\n").Append(L.F("Hm_Conditions", string.Join(", ", r.Conditions)));
        if (r.Warnings.Count > 0)
        {
            text.Append("\n\n").Append(L.T("Hm_Notes"));
            foreach (var w in r.Warnings) text.Append("\n• ").Append(w);
            var more = r.Omitted.Sum(o => o.Count);
            if (more > 0) text.Append("\n").Append(L.F("Hm_MoreNotes", more));
        }
        return text.ToString();
    }

    /// <summary>
    /// A Help &amp; Manual project (.hmxz or .hmxp) as a new manual: of the open project, or of a new one in a folder chosen.
    /// </summary>
    internal async Task ImportHelpAndManual()
    {
        var chosen = await shell.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Command_ImportHm"),
            FileTypeFilter = [new FilePickerFileType("Help & Manual") { Patterns = ["*.hmxz", "*.hmxp"] }],
        });
        if (chosen.Count == 0) return;
        var source = chosen[0].Path.LocalPath;
        string root;
        if (shell.Session.ActiveProject != null) root = shell.Session.ActiveProject.Root;
        else
        {
            var folders = await shell.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L.T("Team_FolderForProject") });
            if (folders.Count == 0) return;
            root = Path.Combine(folders[0].Path.LocalPath, ProjectTemplate.Folder(Path.GetFileNameWithoutExtension(source)));
        }
        await shell.Session.Flush();
        shell.Report(L.T("Hm_Importing"));
        HelpAndManualReport r;
        using (shell.Automation?.Busy(L.T("Hm_Importing")))
            r = await Task.Run(() => HelpAndManual.Import(source, root));
        await shell.Session.OpenProject(root, r.Output);
        shell.Report(L.F("Hm_Imported", r.Output));
        await Dialogs.Warn(shell, L.T("Command_ImportHm"), HmSummary(r));
    }

    /// <summary>The manual as a Help &amp; Manual project (.hmxz), with its images in an Images folder beside it.</summary>
    internal async Task ExportHelpAndManual()
    {
        if (shell.Session.ActiveManual == null) return;
        var file = await shell.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("Command_ExportHm"),
            SuggestedFileName = shell.Session.ActiveManual.Name + ".hmxz",
            DefaultExtension = "hmxz",
            FileTypeChoices = [new FilePickerFileType("Help & Manual") { Patterns = ["*.hmxz"] }],
        });
        if (file == null) return;
        await shell.Session.Flush();
        var (project, name, target) = (shell.Session.ActiveProject!, shell.Session.ActiveManual.Name, file.Path.LocalPath);
        shell.Report(L.T("Hm_Exporting"));
        HelpAndManualReport r;
        using (shell.Automation?.Busy(L.T("Hm_Exporting")))
            r = await Task.Run(() => HelpAndManual.Export(project.Load(name), target));
        shell.Report(L.F("Hm_Exported", Path.GetFileName(r.Output)));
        if (await Dialogs.Confirm(shell, L.T("Command_ExportHm"), HmSummary(r), L.T("Hm_ShowFolder"), L.T("Common_Close")))
        {
            var reveal = OperatingSystem.IsWindows()
                ? new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{r.Output}\"")
                : OperatingSystem.IsMacOS()
                    ? new System.Diagnostics.ProcessStartInfo("open") { ArgumentList = { "-R", r.Output } }
                    : new System.Diagnostics.ProcessStartInfo("xdg-open") { ArgumentList = { Path.GetDirectoryName(r.Output)! } };
            System.Diagnostics.Process.Start(reveal);
        }
    }

    /// <summary>An anchor at the cursor: links to «topic.md#name» lead there.</summary>
    internal async Task InsertAnchor()
    {
        var r = await Dialogs.Ask(shell, L.T("Tools_Anchor"), L.T("Common_Insert"), new Field(L.T("Tools_AnchorName")));
        var name =r == null ? "" : System.Text.RegularExpressions.Regex.Replace( r[0].Trim(), @"\s+", "-");
        name = System.Text.RegularExpressions.Regex.Replace(name, @"[^\p{L}\p{N}_.:-]", "");
        if (name.Length == 0) return;
        await Insert($"<a id=\"{name}\"></a>", true);
    }

    internal async Task ReplaceImage(string path)
    {
        await shell.Session.Flush();
        var opened = shell.Session.TopicPath;
        var manual = shell.Session.ActiveManual!;
        var uses = await Task.Run(() => ImageReplacement.Find(manual, path));
        var index = 0;
        if (uses.Count > 1 || Paths.IsShared(path))
        {
            var choices = new List<Option> { new(L.T("Studio_AllImages"), path) };
            choices.AddRange(uses.Where(u => u.Offset >= 0).Select(u =>
                new Option($"{u.Topic.Title} · {u.Line + 1}", $"{u.Manual.Name}/{u.Topic.RelativePath} · {u.Offset}")));
            index = await Dialogs.Choose(shell, L.F("Studio_ImageUses", uses.Count,
                uses.DistinctBy(u => (u.Manual.Name, u.Topic.RelativePath)).Count()), L.T("Images_Replace"), choices);
            if (index < 0) return;
        }
        var ext = Path.GetExtension(path).ToLowerInvariant();
        string[] patterns = index != 0 || ext == ".png" ? ["*.png", "*.jpg", "*.jpeg", "*.bmp"] :
            ext is ".jpg" or ".jpeg" ? ["*.jpg", "*.jpeg"] : ["*" + ext];
        var chosen = await shell.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Tools_NewImage"),
            FileTypeFilter = [new FilePickerFileType(L.T("Tools_Images")) { Patterns = patterns }],
        });
        if (chosen.Count == 0) return;
        await using var s = await chosen[0].OpenReadAsync();
        using var bytes = new MemoryStream();
        if (index != 0 || ext == ".png")
        {
            using var map = new Bitmap(s);
            map.Save(bytes, PngBitmapEncoderOptions.Default);
        }
        else
        {
            if (!patterns.Contains("*" + Path.GetExtension(chosen[0].Name).ToLowerInvariant())) throw new IOException(chosen[0].Name);
            await s.CopyToAsync(bytes);
        }
        if (index != 0) uses.Where(u => u.Offset >= 0).ElementAt(index - 1).Replace(bytes.ToArray());
        else
        {
            var file = manual.FilePath(path);
            using var tx = new LocalHistory(manual.Project.Root).Begin();
            tx.Capture(file);
            File.WriteAllBytes(file, bytes.ToArray());
            tx.Commit();
        }
        shell.Session.InvalidateTopic();
        await shell.Session.Reload(opened);
    }

    /// <summary>Saves the image as PNG, asks for the caption and inserts the figure.</summary>
    private async Task AddFigure(byte[] image)
    {
        if (shell.Session.ActiveManual == null || shell.Session.TopicPath == null) return;
        if (shell.Session.TopicPath.StartsWith(MainWindow.Shared)) throw new InvalidOperationException(L.T("Tools_FiguresGoInTopics"));
        using var memory = new MemoryStream(image);
        using var map = new Bitmap(memory);
        using var png = new MemoryStream();
        map.Save(png, PngBitmapEncoderOptions.Default);
        var r = await Dialogs.Ask(shell, L.T("Tools_NewFigure"), L.T("Common_Insert"), new Field(L.T("Tools_FigureCaption")));
        if (r == null) return;
        var link = Editing.SaveImage(shell.Session.ActiveManual, shell.Session.TopicPath, png.ToArray());
        await Insert($"![{Escape(r[0].Trim())}]({link})", false);
    }

    internal Task PasteImage(byte[] data) => AddFigure(data);

    internal async Task InsertImage()
    {
        var chosen = await shell.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("Tools_ImageForFigure"),
            FileTypeFilter = [new FilePickerFileType(L.T("Tools_Images")) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp"] }],
        });
        if (chosen.Count == 0) return;
        await using var s = await chosen[0].OpenReadAsync();
        using var m = new MemoryStream();
        await s.CopyToAsync(m);
        await AddFigure(m.ToArray());
    }
}
