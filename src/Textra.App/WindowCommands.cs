using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Textra.App.Theme;
using Textra.Engine;

namespace Textra.App;

internal sealed class WindowCommands(MainWindow shell)
{
    internal CommandRouter Router { get; } = new();

    internal IReadOnlyList<Command> Commands => Router.All;

    internal string GestureOf(Command o) => shell.CurrentSettings.Shortcuts.GetValueOrDefault(o.Id, o.Gesture);
    internal string GestureOf(string id) => Router.Find(id) is { } o ? GestureOf(o) : "";

    internal string Help(string id)
    {
        var o = Commands.First(x => x.Id == id);
        var g = GestureOf(o);
        var name = g.Length > 0 ? $"{o.Name} ({g})" : o.Name;
        return Explanations.TryGetValue(id, out var e) ? $"{name}\n{e}" : name;
    }

    /// <summary>What each Git and GitLab action does, in one line and without jargon (shown in its tooltip).</summary>
    internal static readonly Dictionary<string, string> Explanations = new()
    {
        ["work.commit"] = L.T("Explain_Commit"),
        ["work.pull"] = L.T("Explain_Pull"),
        ["work.push"] = L.T("Explain_Push"),
        ["work.fetch"] = L.T("Explain_Fetch"),
        ["work.compare"] = L.T("Explain_Compare"),
        ["work.changesSinceEdition"] = L.T("Explain_ChangesSinceEdition"),
        ["work.newBranch"] = L.T("Explain_NewBranch"),
        ["work.commitToNewBranch"] = L.T("Explain_CommitToNewBranch"),
        ["work.createMergeRequest"] = L.T("Explain_CreateMergeRequest"),
        ["work.mergeRequests"] = L.T("Explain_PendingMergeRequests"),
        ["work.publish"] = L.T("Explain_PublishEdition"),
        ["work.resolveConflicts"] = L.T("Explain_ResolveConflicts"),
        ["view.work"] = L.T("Explain_ShowWork"),
        ["view.mergeRequests"] = L.T("Explain_ShowMergeRequests"),
        ["view.history"] = L.T("Explain_ShowCommits"),
        ["view.topics"] = L.T("Explain_ShowIndex"),
    };

    internal async Task Execute(string id)
    {
        if (Router.Find(id) is { } command) await shell.Try(command.Action);
    }

    private async Task Format(string name) => await shell.ActiveEditor.Command(name);

    internal void PrepareCommands()
    {
        void O(string id, string group, string name, string icon, string gesture, Func<Task> action) =>
            Router.Register(new(id, name, group, icon, gesture, action));
        void S(string id, string group, string name, string icon, string gesture, Action action) =>
            O(id, group, name, icon, gesture, () => { action(); return Task.CompletedTask; });

        string go = L.T("CommandGroup_Go"), view = L.T("CommandGroup_View"), topics = L.T("CommandGroup_Topics"), edit = L.T("CommandGroup_Edit"),
            insert = L.T("CommandGroup_Insert"), work = L.T("CommandGroup_Work"), project = L.T("CommandGroup_Project"), app = L.T("CommandGroup_Application");

        S("edit.find", edit, L.T("Editor_Find"), "Search", "Ctrl+F", () => shell.TabGroups.Current.Controls.Search(false));
        S("edit.replace", edit, L.T("Editor_Replace"), "Search", "Ctrl+H", () => shell.TabGroups.Current.Controls.Search(true));
        O("search.all", go, L.T("Command_SearchAll"), "Search", "Ctrl+K", () => shell.Palette.OpenPalette(""));
        O("search.commands", go, L.T("Command_ShowAllCommands"), "Command", "Ctrl+Shift+P", () => shell.Palette.OpenPalette(">"));
        O("search.topics", go, L.T("Command_GoToTopic"), "Topic", "Ctrl+P", () => shell.Palette.OpenPalette("#"));
        O("tab.recent", go, L.T("Command_SwitchTab"), "Window", "Ctrl+Tab", () => shell.TabGroups.OpenTabSwitcher(1));
        O("tab.recentBack", go, L.T("Command_SwitchTabBack"), "Window", "Ctrl+Shift+Tab", () => shell.TabGroups.OpenTabSwitcher(-1));
        O("tab.next", go, L.T("Command_NextTab"), "Right", "Ctrl+PageDown", () => shell.TabGroups.SwitchTab(1));
        O("tab.previous", go, L.T("Command_PreviousTab"), "Left", "Ctrl+PageUp", () => shell.TabGroups.SwitchTab(-1));
        O("tab.close", go, L.T("Command_CloseTab"), "Close", "Ctrl+W", () => shell.TabGroups.CloseTab(shell.TabGroups.ActiveTab));
        O("editor.splitRight", view, L.T("Command_SplitRight"), "Split", "", () => shell.TabGroups.OpenToSide(shell.Session.TopicPath, Side.Right));
        O("editor.splitDown", view, L.T("Command_SplitDown"), "SplitDown", "", () => shell.TabGroups.OpenToSide(shell.Session.TopicPath, Side.Bottom));
        O("editor.join", view, L.T("Command_JoinGroups"), "Close", "", shell.TabGroups.JoinGroups);
        O("group.close", view, L.T("Command_CloseGroup"), "Close", "", () => shell.TabGroups.CloseGroup());
        O("group.move", view, L.T("Command_MoveToNextGroup"), "Right", "", () => shell.TabGroups.MoveToGroup(Side.Right));
        O("group.toWindow", view, L.T("Command_MoveToNewWindow"), "Window", "", () => shell.TabGroups.MoveToWindow());
        O("group.dock", view, L.T("Command_BackToMainWindow"), "Window", "", () => shell.TabGroups.DockGroup());
        for (var n = 1; n <= 3; n++)
        {
            var number = n;
            O($"group.{n}", view, L.F("Command_GoToGroup", n), "Topics", $"Ctrl+{n}", () => shell.TabGroups.GoToGroup(number));
        }

        O("topic.new", topics, L.T("Command_NewTopic"), "New", "Ctrl+N", () => shell.Navigation.NewTopic(false));
        O("topic.newSubtopic", topics, L.T("Command_NewSubtopic"), "Subtopic", "Ctrl+Alt+N", () => shell.Navigation.NewTopic(true));
        O("topic.rename", topics, L.T("Command_RenameTopic"), "Rename", "F2", shell.Navigation.RenameTopic);
        O("topic.delete", topics, L.T("Command_DeleteTopic"), "Delete", "", shell.Navigation.DeleteTopic);
        O("topic.history", topics, L.T("Command_TopicHistory"), "History", "", () => shell.Session.TopicPath != null && !shell.Session.TopicPath.StartsWith(MainWindow.Shared) ? shell.Repository.ShowTopicHistory(shell.Session.TopicPath) : Task.CompletedTask);
        O("topic.editShared", topics, L.T("Command_EditShared"), "Shared", "", shell.Tools.EditShared);
        O("project.guide", project, L.T("Studio_Guide"), "Book", "", shell.Tools.Sample);
        S("view.outline", view, L.T("Studio_Outline"), "List", "", () => shell.Tools.Inspector(false));
        S("view.references", view, L.T("Studio_References"), "Link", "", () => shell.Tools.Inspector(true));
        S("view.output", view, L.T("Studio_Output"), "History", "", shell.Tools.Output);
        S("view.focusWriting", view, L.T("Studio_Focus"), "Editor", "Ctrl+Alt+W", shell.Tools.FocusWriting);
        O("insert.template", insert, L.T("Studio_Template"), "Topic", "", shell.Tools.Template);
        O("project.validation", project, L.T("Rules_Title"), "Fix", "", () => shell.Diagnostics.Rules());
        O("project.import", project, L.T("Studio_Import"), "Download", "", shell.Tools.ImportWizard);
        O("manual.export", topics, L.T("Studio_Export"), "Publish", "", () => shell.Tools.ExportWizard(false));
        O("manual.again", topics, L.T("Studio_Again"), "Publish", "", () => shell.Tools.ExportWizard(true));
        O("manual.data", topics, L.T("Command_ManualData"), "Data", "", shell.Repository.ManualData);
        O("manual.exportPdf", topics, L.T("Export_Pdf"), "Publish", "", () => shell.Tools.ExportManual(true));
        O("manual.exportHelp", topics, L.T("Export_Help"), "Publish", "", () => shell.Tools.ExportManual(false));
        O("manual.prepare", topics, L.T("Prepare_Title"), "Data", "", shell.Repository.PrepareEdition);
        O("manual.exportChm", topics, L.T("Command_ExportChm"), "Chm", "", shell.Tools.ExportChm);
        O("manual.exportHm", topics, L.T("Command_ExportHm"), "Publish", "", shell.Tools.ExportHelpAndManual);
        O(
            "manual.repeatedWords", topics, L.T("Command_AddRepeatedWords"), "Spelling", "", shell.Diagnostics.AddRepeated);

        O("edit.bold", edit, L.T("Command_Bold"), "Editor", "", () => Format("bold"));
        O("edit.toggleMode", edit, L.T("Command_ToggleMode"), "Source", "Ctrl+E", () => shell.ActiveEditor.ToggleMode());
        O("edit.toggleVim", edit, L.T("Command_ToggleVim"), "Keyboard", "", async () =>
        {
            shell.CurrentSettings.Vim = !shell.CurrentSettings.Vim;
            shell.CurrentSettings.Save();
            await shell.ConfigureEditor();
            shell.Report(shell.CurrentSettings.Vim ? L.T("Shell_VimOn") : L.T("Shell_VimOff"));
        });
        O("edit.toggleGutter", edit, L.T("Gutter_Toggle"), "Diff", "", () =>
        {
            shell.Repository.SetGutter(!shell.CurrentSettings.GitGutter);
            return Task.CompletedTask;
        });
        O("edit.toggleBlame", edit, L.T("Command_ToggleBlame"), "Person", "", () => shell.Repository.ToggleBlame());
        O("insert.figure", insert, L.T("Command_InsertFigure"), "Figure", "Ctrl+Shift+F", shell.Tools.InsertImage);
        O("insert.reference", insert, L.T("Command_InsertReference"), "Reference", "Ctrl+Shift+R", shell.Tools.InsertReference);
        O("insert.link", insert, L.T("Command_InsertLink"), "Link", "Ctrl+Shift+L", shell.Tools.InsertLink);
        O("insert.variable", insert, L.T("Command_InsertVariable"), "Data", "", shell.Tools.InsertVariable);
        O("insert.shared", insert, L.T("Command_InsertShared"), "Shared", "", shell.Tools.InsertShared);
        O("insert.condition", insert, L.T("Command_InsertCondition"), "Condition", "", shell.Tools.InsertCondition
        );
        O("insert.anchor", insert, L.T("Command_InsertAnchor"), "Anchor", "", shell.Tools.InsertAnchor);
        O("topic.conditions", topics, L.T("Command_TopicConditions"), "Condition", "", () =>
            shell.Tools.EditTopicConditions(shell.Navigation.SelectedTopic)
        );
        O("topic.shareChapter", topics, L.T("Command_ShareChapter"), "SharedChapter", "", () =>
            shell.Navigation.SelectedTopic is { } t ? shell.Navigation.ShareChapter(t) : Task.CompletedTask
        );
        O(
            "topic.includeChapter",
            topics,
            L.T("Command_IncludeChapter"),
            "SharedChapter",
            "",
            () => shell.Navigation.IncludeChapter());

        foreach (var direction in new[] { "Left", "Down", "Up", "Right", "Next" })
            O("pane." + direction, view, L.T("Vim_" + direction), "Window", "", () => shell.Panes.MovePane(direction, "editor"));

        S("view.indexToggle", view, L.T("Vim_Index"), "Topics", "", () =>
        {
            if (shell.CurrentSettings.ShowSide && shell.CurrentPanel == "topics") shell.TogglePanel("sidebar");
            else shell.ShowPanel("topics");
        });
        S("preview.pdf", view, "PDF", "PanelRight", "", () => shell.Panes.SelectPreview("PdfTab"));
        S("preview.web", view, "Web", "PanelRight", "", () => shell.Panes.SelectPreview("WebTab"));
        S("preview.follow", view, L.T("Preview_Follow"), "PanelRight", "", () =>
            shell.C<ToggleButton>("PreviewFollow").IsChecked = !shell.CurrentSettings.PreviewFollows);
        S("view.sidebar", view, L.T("Command_ToggleSidebar"), "PanelLeft", "Ctrl+Alt+B", () => shell.TogglePanel("sidebar"));
        S("view.preview", view, L.T("Command_TogglePreview"), "PanelRight", "Ctrl+Alt+V", () => shell.TogglePanel("preview"));
        S("view.problems", view, L.T("Command_ToggleProblems"), "PanelBottom", "Ctrl+J", () => shell.TogglePanel("problems"));
        S("view.topics", view, L.T("Command_ShowIndex"), "Topics", "Ctrl+Shift+E", () => shell.ShowPanel("topics"));
        S("view.work", view, L.T("Command_ShowWork"), "Work", "Ctrl+Shift+G", () => shell.ShowPanel("work"));
        S("view.images", view, L.T("Command_ShowImages"), "Images", "Ctrl+Shift+I", () => shell.ShowPanel("images"));
        S("view.search", view, L.T("Command_SearchProject"), "SearchFiles", "Ctrl+Shift+F", () => shell.ShowPanel("search"));
        S("view.mergeRequests", view, L.T("Command_ShowMergeRequests"), "Pending", "", () => shell.ShowPanel("review"));
        S("view.history", view, L.T("Command_ShowCommits"), "History", "Ctrl+Shift+H", () => shell.ShowPanel("history"));
        S("view.shared", view, L.T("Command_ShowShared"), "Shared", "", () => shell.ShowPanel("shared"));
        O("view.pdf", view, L.T("Command_GeneratePdfPreview"), "Pdf", "Ctrl+Shift+B", shell.GeneratePdf);
        O("appearance." + Themes.System, view, L.T("Command_AppearanceSystem"), "Palette", "", () => shell.Appearance(Themes.System));
        foreach (var palette in Themes.All)
        {
            // Spanish writes "Aspecto oscuro"; English keeps the theme's own capitals
            var name = L.Language == "es" ? palette.Name.ToLower(CultureInfo.CurrentCulture) : palette.Name;
            O("appearance." + palette.Id, view, L.F("Command_Appearance", name), "Palette", "", () => shell.Appearance(palette.Id));
        }

        O("work.branches", work, L.T("Studio_Branches"), "Branch", "", shell.Repository.BrowseBranches);
        O("work.restoreStash", work, L.T("Studio_Restore"), "Branch", "", shell.Repository.RestoreStash);
        O("work.sync", work, L.T("Studio_Sync"), "Refresh", "", shell.Repository.SyncPreview);
        O("work.commit", work, L.T("Command_Commit"), "Check", "Ctrl+Shift+S", () => shell.Repository.CommitChanges());
        O("work.pull", work, L.T("Command_Pull"), "ArrowDown", "Ctrl+Shift+U", shell.Repository.Update);
        O("work.push", work, L.T("Command_Push"), "ArrowUp", "", shell.Repository.PushBranch);
        O("work.fetch", work, L.T("Command_Fetch"), "Refresh", "", shell.Repository.FetchBranches);
        O("work.newBranch", work, L.T("Command_NewBranch"), "Branch", "", shell.Repository.NewWorkItem);
        O("work.commitToNewBranch", work, L.T("Command_CommitToNewBranch"), "Branch", "", () => shell.Repository.SaveInNewWorkItem());
        O("work.createMergeRequest", work, L.T("Command_CreateMergeRequest"), "Review", "", shell.Repository.SendForReview);
        O("work.mergeRequests", work, L.T("Command_PendingMergeRequests"), "Pending", "", shell.Repository.Reviews);
        O("work.releaseCurrent", work, L.T("Release_Current"), "Publish", "", shell.Repository.ReleaseCurrent);
        O("work.publish", work, L.T("Command_PublishEdition"), "Publish", "", shell.Repository.Publish);
        O("work.compare", work, L.T("Command_Compare"), "Split", "", () => shell.Repository.CompareVersions());
        O("work.changesSinceEdition", work, L.T("Command_ChangesSinceEdition"), "Publish", "", shell.Repository.ChangesSinceEdition);
        O("work.resolveConflicts", work, L.T("Command_ResolveConflicts"), "Diff", "", shell.Repository.ResolveConflicts);

        O("project.history", project, L.T("Recovery_Title"), "History", "", shell.Session.History);
        O("project.new", project, L.T("Command_NewProject"), "New", "", shell.Repository.NewProject);
        O("project.open", project, L.T("Command_OpenProjectFolder"), "Open", "Ctrl+O", shell.Repository.OpenFolder);
        O("project.importHm", project, L.T("Command_ImportHm"), "Download", "", shell.Tools.ImportHelpAndManual);
        O("project.publishToGitLab", project, L.T("Command_PublishToGitLab"), "Gitlab", "", shell.Repository.PublishToGitLab);
        O("project.download", project, L.T("Command_DownloadManual"), "Download", "", () => shell.Repository.DownloadManual());
        O("project.startScreen", project, L.T("Command_StartScreen"), "Open", "", shell.Repository.ShowStartScreen);
        S("project.newWindow", project, L.T("Command_NewWindow"), "Window", "Ctrl+Shift+N", () => shell.NewWindow(null));
        O("settings.open", app, L.T("Command_Settings"), "Settings", "Ctrl+,", () => shell.Preferences.OpenSettings("appearance"));
        O("settings.ai", app, L.T("Command_SettingsAi"), "Assistant", "", () => shell.Preferences.OpenSettings("ai"));
        O("settings.shortcuts", app, L.T("Command_KeyboardShortcuts"), "Keyboard", "", () => shell.Preferences.OpenSettings("shortcuts"));
        O("app.checkForUpdates", app, L.T("Command_CheckForUpdates"), "Download", "", shell.Updates.CheckForUpdates);
        O("help.workflow", app, L.T("Command_HowItWorks"), "Help", "", () => Workflow.Display(shell, firstTime: false));
        O("help.about", app, L.T("Command_About"), "Help", "", () => About.Display(shell));

        shell.Panes.PreparePanelLeader();
        shell.AddHandler(InputElement.KeyDownEvent, (_, e) => KeyboardShortcut(e), RoutingStrategies.Tunnel);
    }

    /// <summary>Shortcuts work in the main window and in floating windows.</summary>
    internal async void KeyboardShortcut(KeyEventArgs e)
    {
        if (shell.C<ContentControl>("StartHost").IsVisible) return;
        if (shell.ActiveSurface != null) return;
        if (shell.ActiveEditor is EditorHost editor && editor.OwnsVimGesture(e)) return;
        if (shell.Panes.NavigateVimPanel(e)) { e.Handled = true; return; }
        var gesture = Ui.Gesture(e);
        if (gesture.Length == 0 || Router.Shortcut(gesture, shell.CurrentSettings) is not { } command) return;
        e.Handled = true;
        await Execute(command.Id);
    }
}
