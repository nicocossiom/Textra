using System.Text.Json.Nodes;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Tessera.Canvas;
using Tessera.Core;
using Tessera.Exchange;
using BoardFiles = Tessera.Editor.BoardFiles;
using Textra.App;
using Avalonia.Media.Imaging;

static class UpstreamChecks
{
    public static void Run(string directory, bool sdk)
    {
        (string Name, int Cards, int Wires)[] cases = [
            ("scene.excalidraw", 12, 7), ("bound-arrows.excalidraw", 2, 1),
            ("bound-elbow-arrows.excalidraw", 2, 1), ("line-drawing.excalidraw", 34, 0),
            ("image.excalidraw", 1, 0), ("selection.tldr", 14, 12),
            ("v2.tldr", 1, 0), ("v2a.tldr", 1, 0), ("arrow-binding.tldr", 2, 1),
            ("exact-arrow-binding.tldr", 2, 1), ("incorrect-arrow-binding.tldr", 3, 0)
        ];
        var scratch = Directory.CreateTempSubdirectory();
        var storage = new BoardFiles(scratch.FullName, BoardFiles.Create(scratch.FullName, "test"));
        var errors = new List<string>();
        try
        {
            foreach (var (name, cards, wires) in cases)
            {
                try
                {
                    var raw = File.ReadAllText(Path.Combine(directory, name));
                    string? Save(string url) => storage.StoreImage(url);
                    var board = name.EndsWith(".tldr") ? DrawingExchange.ReadTldraw(raw, Save) : DrawingExchange.ReadExcalidraw(raw, Save);
                    void Verify(Board actual, string stage)
                    {
                        var json = JsonNode.Parse(actual.Serialize())!;
                        var edges = json["edges"]!.AsArray();
                        var ids = actual.Cards.Select(c => c.Id).ToHashSet();
                        if (actual.Cards.Count != cards || edges.Count != wires ||
                            edges.Any(e => !ids.Contains((string)e!["fromNode"]!) || !ids.Contains((string)e["toNode"]!)))
                            throw new Exception($"{stage}: {actual.Cards.Count} cards / {edges.Count} wires, expected {cards} / {wires}");
                        if (name == "image.excalidraw" && (actual.Cards[0].Type != "file" || storage.Image(actual.Cards[0].Text) == null)) throw new Exception(stage + ": missing image");
                        if (name == "scene.excalidraw" && (actual.Cards.Count(c => c.Shape == "sticky") != 2 ||
                            !actual.Cards.Any(c => c.Text.Contains("Friday") && Math.Abs(c.Box.Width - 134) < 1 && c.FillColor.Equals("#ffec99", StringComparison.OrdinalIgnoreCase)))) throw new Exception(stage + ": sticky labels");
                        if (name == "selection.tldr" && actual.Cards.Count(c => c.Shape == "diamond") != 6) throw new Exception(stage + ": diamonds");
                        if (name == "line-drawing.excalidraw" && actual.Cards.Count(c => c.IsLine) != 26) throw new Exception(stage + ": lines");
                        XElement.Parse(actual.Svg(storage.Image));
                    }
                    Verify(board, "import");
                    var saved = board.Serialize();
                    var reopened = Board.Parse(saved);
                    if (reopened.Serialize() != saved) throw new Exception("Unstable native save");
                    var stem = Path.Combine(directory, name);
                    if (sdk)
                    {
                        Verify(DrawingExchange.ReadExcalidraw(File.ReadAllText(stem + ".sdk.excalidraw"), Save), "Excalidraw SDK");
                        Verify(DrawingExchange.ReadTldraw(File.ReadAllText(stem + ".sdk.tldr"), Save), "tldraw SDK");
                        Console.WriteLine($"SDK PASS {name}");
                        continue;
                    }
                    var view = new BoardView(reopened) { ResolvePng = storage.Image };
                    var host = new Window { Width = 1024, Height = 720, Content = view };
                    try
                    {
                        host.Show();
                        Dispatcher.UIThread.RunJobs();
                        view.Fit();
                        foreach (var paper in new[] { "#171717", "#FFFFFF" })
                        {
                            view.SetPaper(paper);
                            Dispatcher.UIThread.RunJobs();
                            using var frame = new RenderTargetBitmap(new Avalonia.PixelSize(1024, 720));
                            frame.Render(view);
                            frame.Save(Path.Combine(directory, name + "." + paper[1..] + ".png"), PngBitmapEncoderOptions.Default);
                        }
                    }
                    finally { host.Close(); }
                    var ex = DrawingExchange.Excalidraw(reopened, image: storage.Image);
                    var tl = DrawingExchange.Tldraw(reopened, image: storage.Image);
                    if (name == "scene.excalidraw")
                    {
                        var notes = JsonNode.Parse(tl)!["records"]!.AsArray().Where(x => (string?)x!["type"] == "note").ToArray();
                        if (notes.Length != 2 || !notes.Any(n => (string?)n!["props"]!["color"] == "light-red"))
                            throw new Exception("Expected two native notes including a pink note");
                    }
                    Verify(DrawingExchange.ReadExcalidraw(ex, Save), "Excalidraw");
                    Verify(DrawingExchange.ReadTldraw(tl, Save), "tldraw");
                    File.WriteAllText(stem + ".studio.excalidraw", ex);
                    File.WriteAllText(stem + ".studio.tldr", tl);
                    Console.WriteLine($"PASS {name} ({cards} cards, {wires} wires)");
                }
                catch (Exception ex) { errors.Add(name + ": " + ex.ToString()); }
            }
        }
        finally { scratch.Delete(true); }
        foreach (var error in errors) Console.Error.WriteLine(error);
        if (errors.Count != 0) Environment.ExitCode = 1;
    }
}
