using Textra.Engine;
using Tessera.Editor;

namespace Textra.App;

internal sealed class BoardWindow : Tessera.Editor.BoardWindow
{
    internal BoardWindow(MainWindow shell, string file, Action<string> saved)
        : this(shell.Session.ActiveManual!, file, saved, () => shell.Session.ActiveManual,
            path => shell.Try(() => shell.Session.OpenTopic(path)), shell.CurrentSettings)
    { }

    static string Configure(Manual manual)
    {
        EditorDefaults.Language = L.Language;
        EditorDefaults.DataDirectory = Settings.Folder;
        return manual.Docs;
    }

    internal BoardWindow(Manual manual, string file, Action<string> saved, Func<Manual?> current,
        Func<string, Task> open, Settings? preferences = null)
        : base(Configure(manual), file, saved, preferences, () => current() == manual,
            path => manual.Topics.Any(t => t.RelativePath == path) ? open(path) : Task.CompletedTask,
            ProjectSidebar.TopicFormat, ProjectSidebar.ImageData)
    {
        Style.Setup(this, Title!, 1250, 800);
        var layout = (Avalonia.Controls.Control)Content!;
        Content = null;
        Content = Style.WithBar(this, layout);
    }
}
