using Tessera.Editor;
using Textra.Engine;

namespace Textra.App;

internal sealed partial class EditorTools
{
    private async Task InsertBoard()
    {
        if (shell.Session.ActiveManual is not { } manual || shell.Session.TopicPath is not { } topic) return;
        if (topic.StartsWith(MainWindow.Shared)) throw new InvalidOperationException(L.T("Tools_FiguresGoInTopics"));
        bool es = L.Language == "es";
        string title = es ? "Pizarra" : "Whiteboard";
        string name = "", caption = "";
        while (true)
        {
            var result = await Dialogs.Ask(shell, title, L.T("Tools_InsertAndDraw"),
                new Field(es ? "Nombre del diagrama" : "Diagram name", name),
                new Field(L.T("Tools_FigureCaption"), caption));
            if (result == null) return;
            name = result[0].Trim();
            caption = result[1].Trim();
            if (BoardFiles.ValidName(name)) break;
            await Dialogs.Warn(shell, title, es ? "Usa letras, números, espacios, guiones o puntos para el nombre del archivo." :
                "Use letters, numbers, spaces, underscores, hyphens or dots for the filename.");
        }
        var file = BoardFiles.Create(manual.Docs, name);
        var link = manual.Link(topic, "images/" + Path.GetFileName(file));
        await Insert($"![{Escape(caption)}]({link.Replace(" ", "%20")})", false);
        OpenDrawing(file);
    }
}
