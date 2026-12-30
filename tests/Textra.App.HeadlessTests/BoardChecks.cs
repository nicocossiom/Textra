using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Tessera.Canvas;
using Tessera.Core;
using Tessera.Exchange;
using BoardFiles = Tessera.Editor.BoardFiles;
using BoardFonts = Tessera.Editor.BoardFonts;
using VectorImages = Tessera.Editor.VectorImages;
using Textra.App;
using Textra.Engine;

internal static class BoardChecks
{
    internal static void Run(Action<bool, string> check, Action pump, Window owner)
    {
        var gridView = new BoardView(new Board());
        var gridWindow = new Window { Content = gridView, Width = 260, Height = 180 };
        gridWindow.Show(owner);
        pump();
        foreach (var factor in new[] { 1.0, 1.25, 0.4 })
        {
            gridView.SetPaper(factor == 1.25 ? "#000000" : "#FFFFFF");
            gridView.ScaleAt(default, factor);
            gridView.Pan(new Vector(-3, 5));
            pump();
            using var frame = gridWindow.CaptureRenderedFrame()!;
            using var pixels = frame.Lock();
            int Luma(int x, int y) => System.Runtime.InteropServices.Marshal.ReadByte(pixels.Address, y * pixels.RowBytes + x * 4 + 1);
            var dot = gridView.Screen(new Point(120, 80));
            var x = (int)Math.Round(dot.X);
            var y = (int)Math.Round(dot.Y);
            var background = Luma(x + 5, y);
            check(Math.Abs(Luma(x, y) - background) > 5 && Luma(x, y + 5) == background,
                "Dot grid follows world coordinates at zoom " + gridView.Zoom);
        }
        gridWindow.Close();
        const string excalidraw = """
            {"type":"excalidraw","elements":[
              {"type":"rectangle","id":"a","x":11,"y":7,"width":200,"height":120},
              {"type":"text","id":"label","containerId":"a","text":"Revisión"},
              {"type":"diamond","id":"b","x":311,"y":7,"width":120,"height":120},
              {"type":"arrow","id":"line","startBinding":{"elementId":"a"},"endBinding":{"elementId":"b"}}]}
            """;
        var converted = Tessera.Exchange.DrawingExchange.ReadExcalidrawFile(excalidraw);
        check(converted.Cards.Count == 2 && converted.Cards[0].Text == "Revisión", "Excalidraw labels");
        foreach (bool clipboard in new[] { false, true })
        {
            var tl = DrawingExchange.Tldraw(converted, clipboard);
            var ex = DrawingExchange.Excalidraw(converted, clipboard);
            foreach (var roundtrip in new[] { DrawingExchange.ReadTldraw(tl), DrawingExchange.ReadExcalidraw(ex) })
                check(roundtrip.Cards.Count == 2 && roundtrip.Cards[0].Text == "Revisión" && roundtrip.Serialize().Contains("fromNode"), "Editable clipboard and file roundtrip");
        }
        // Fixture encoded independently with @tldraw/tlschema b64Vecs and lz-string.
        const string pen = """
            <div data-tldraw>{"type":"application/tldraw","version":3,"data":{"assets":[],"otherCompressed":"N4IgzgFghgDgpmEAuA2qAlgE2ea8noB2A1iADQgAuAnvAHJQC2cOksLFN8OmATlAHdyIAB7IADBWoSKvAPaUoldHMIyQRTHDFIQAc3GGjAFmEwovOIUoBJbLvN64SRlCLD0YADJyAxsTh7ADMoABswOAo5c190GmQARgpmRWRgAF8KGHkYRCRQXzlQuV4cACNQqH9hIPRQ0JxCVQ4QTChIViKsYTB0AC8WXUQKTwBhOUYYULhKQcpeAFdIjTBR4ojgsIiRsAAFK2R5pYowXzDBpPAz6YANRJPruABNe/A4PWZrPLQqWkGQIKWFrmSgQHAAQUhUOhUJs4IA1OCAKKMcEAZQE4NM6QAuulcekgA==="}}</div>
            """;
        var stroke = DrawingExchange.ReadTldraw(pen);
        check(stroke.Cards.Single().Shape == "ink" && stroke.Cards.Single().Box.Size == new Size(10,15) &&
            stroke.Serialize().Contains("0.75"), "tldraw pressure and deltas");
        check(DrawingExchange.ReadTldraw(DrawingExchange.Tldraw(stroke)).Serialize().Contains("0.75"), "Roundtrip pen pressure");
        using var buffer = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(buffer, System.IO.Compression.CompressionLevel.Fastest, true))
            z.Write(System.Text.Encoding.UTF8.GetBytes(excalidraw));
        var envelope = System.Text.Json.JsonSerializer.Serialize(new
        {
            encoding = "bstring",
            compressed = true,
            encoded = System.Text.Encoding.Latin1.GetString(buffer.ToArray())
        });
        var svgData = "<!-- payload-start -->" + Convert.ToBase64String(System.Text.Encoding.Latin1.GetBytes(envelope)) + "<!-- payload-end -->";
        var baseline = Tessera.Exchange.DrawingExchange.ReadExcalidrawFile(svgData);
        check(baseline.Serialize() == converted.Serialize(), "Embedded scene");
        converted.Move(new HashSet<string> { "a" }, new Vector(30, 0));
        var diff = BoardWindow.Changes(converted, baseline).Single();
        converted.ReplaceFrom(diff.Restore());
        check(converted.Serialize() == baseline.Serialize(), "Revert a single changed object");
        converted.Undo();
        check(converted.Cards[0].Box.X == 41, "Undo object revert");
        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "Textra.slnx"))) repo = Directory.GetParent(repo)!.FullName;
        var root = Directory.CreateTempSubdirectory("board-check-").FullName;
        try
        {
            var fontDir = Path.Combine(root, "fonts");
            var fontStore = new BoardFonts(fontDir);
            var originalFont = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "Inkfree.ttf");
            if (File.Exists(originalFont))
            {
                var font = fontStore.Register(originalFont);
                check(fontStore.Custom(font) && new Avalonia.Media.Typeface(fontStore.Resolve(font)).GlyphTypeface.FamilyName == font, "Custom font loaded");
                var reopened = new BoardFonts(fontDir);
                reopened.Load();
                check(reopened.Custom(font), "Reload font from Textra storage");
                reopened.Remove(font);
                check(!Directory.EnumerateFiles(fontDir).Any() && File.Exists(originalFont), "Remove only Textra copy");
            }
            check(BoardWindow.ListText("a. One\nb. Two", "I") == "I. One\nII. Two", "Switch list style");
            var fixture = Path.Combine(repo, "tests", "test-manual");
            foreach (var file in Directory.EnumerateFiles(fixture, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(fixture, file);
                if (relative.StartsWith("output")) continue;
                var dest = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest);
            }
            var manual = Project.Open(root).Load("guide");
            check(!BoardFiles.ValidName("../bad") && !BoardFiles.ValidName("CON") && BoardFiles.ValidName("Diagrama número 2"), "Diagram filename validation");
            var svg = BoardFiles.Create(manual.Docs, "demo");
            check(Path.GetFileName(svg) == "demo.canvas.svg" && Path.GetFileName(BoardFiles.Create(manual.Docs, "demo")) == "demo-2.canvas.svg", "Protect existing diagram");
            var src = svg[..^4];
            var store = new BoardFiles(manual.Docs, svg);
            var image = "images/test.png";
            File.WriteAllBytes(manual.FilePath(image), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
            check(store.Image(image) != null && store.Image("../test.png") == null, "image resolution");
            var external = Path.Combine(root, "test.png");
            var original = File.ReadAllBytes(manual.FilePath(image));
            File.WriteAllBytes(external, [.. original, 0]);
            var imported = store.ImportImage(external);
            check(imported?.Path == "images/test-2.png" && store.ImportImage(external) == imported &&
                store.ImportImage(manual.FilePath(image))?.Path == image && store.Image(imported.Path) != null &&
                File.ReadAllBytes(manual.FilePath(image)).SequenceEqual(original), "External image import protects existing files and reuses duplicates");
            File.WriteAllText(external, "bad");
            check(store.ImportImage(external) == null, "Reject damaged image");
            var documents = new TopicDocument(manual,manual.Project);
            var fromFile = Path.Combine(manual.Docs,"transfer-source.md");
            var toFile = Path.Combine(manual.Docs,"transfer-target.md");
            File.WriteAllText(fromFile, "---\nid: demo\n---\n\nImage");
            File.WriteAllText(toFile, "External change");
            try
            {
                documents.TransferBlock("transfer-source.md","Image","", "transfer-target.md","Unchanged","Moved");
                throw new Exception("Expected a concurrent edit conflict");
            }
            catch (IOException) { }
            check(File.ReadAllText(fromFile).EndsWith("Image") && File.ReadAllText(toFile) == "External change", "No loss on stale drop");
            documents.TransferBlock("transfer-source.md","Image","Remaining", "transfer-target.md","External change","Moved");
            check(File.ReadAllText(fromFile).Contains("id: demo") && File.ReadAllText(toFile) == "Moved","Transfer preserves front matter");
            File.Delete(fromFile); File.Delete(toFile);
            var sourceFolder = new Uri("file:///C:/manual/chapter/");
            var targetFolder = new Uri("file:///C:/manual/");
            const string sampleFigure = "![Network](../images/demo.canvas.svg \"width=60%\")";
            var movedFigure = NativeVisualEditor.RebaseBlock(sampleFigure,sourceFolder,targetFolder);
            check(movedFigure == sampleFigure.Replace("../images","images"), "Rebase figure: " + movedFigure);
            var codeBlock = "```md\n" + sampleFigure + "\n```";
            check(NativeVisualEditor.RebaseBlock(codeBlock,sourceFolder,targetFolder) == codeBlock, "Keep code block literal");
            var editor = new NativeVisualEditor();
            var transferWindow = new Window { Width = 780, Height = 560, Content = editor };
            transferWindow.Show(owner);
            editor.Load("chapter/source.md", sampleFigure + "\n\nBody", sourceFolder.AbsoluteUri);
            pump();
            var figureFrame = editor.GetVisualDescendants().OfType<Border>().First(x => x.Name?.StartsWith("FigureImage") == true);
            figureFrame.Focus();
            transferWindow.KeyPress(Key.C,RawInputModifiers.Control,PhysicalKey.C,null); pump();
            editor.Load("target.md","Target",targetFolder.AbsoluteUri);
            editor.Edit(0,6); pump();
            transferWindow.KeyPress(Key.V,RawInputModifiers.Control,PhysicalKey.V,null); pump();
            check(editor.Markdown == "Target\n\n" + movedFigure, "Clipboard figure in target: " + editor.Markdown);
            figureFrame = editor.GetVisualDescendants().OfType<Border>().First(x => x.Name?.StartsWith("FigureImage") == true);
            figureFrame.Focus();
            transferWindow.KeyPress(Key.X,RawInputModifiers.Control,PhysicalKey.X,null); pump();
            check(editor.Markdown.Trim() == "Target","Cut whole figure");
            transferWindow.Close(); pump();
            var templates = BoardWindow.Templates();
            check(templates.Count == 23, "Diagram catalog");
            foreach (var template in templates)
            {
                var draft = new BoardWindow.DiagramDraft(template);
                for (int direction = 0; direction < 4; direction++)
                {
                    draft.Direction = direction;
                    draft.Spacing = direction % 3;
                    draft.Palette = direction;
                    var (cards, edges) = draft.Build(default);
                    check(!cards.Any(c => cards.Any(other => c != other && c.Box.Intersects(other.Box))), "Template overlap " + template.Title);
                    var sample = new Board();
                    sample.AddDiagram(cards, edges);
                    check(Board.Parse(sample.Serialize()).Svg() == sample.Svg(), "Template round trip " + template.Title);
                    if (cards.All(c => c.Shape == "entity"))
                        check(Schema.Import(Schema.Export(sample)).Cards.Count == cards.Length, "Template SQL " + template.Title);
                }
                draft.AddNode(0);
                draft.RemoveNode(1);
                var modified = draft.Build(default);
                new Board().AddDiagram(modified.Cards, modified.Edges);
            }
            var batch = new Board();
            var canvas = new BoardView(batch) { ResolvePng = store.Image };
            var batchWindow = new Window { Content = canvas, Width = 800, Height = 600 };
            batchWindow.Show(owner); pump();
            BoardWindow.InsertImages(canvas, [imported!, new(image, 640, 320)], new Point(400, 300));
            check(canvas.SelectionCount == 2 && !batch.Cards[0].Box.Intersects(batch.Cards[1].Box) &&
                canvas.ExportSvg(true).Split("data:image/png").Length == 3, "Multi-image insertion and export");
            batch.Undo();
            batchWindow.Close(); pump();
            check(batch.Cards.Count == 0, "Undo image batch together");
            store.Board.Add(Card.Create(new(0, 0, 180, 90), "Publish", "diamond"), Card.Create(new(240, 0, 140, 100), image, "file"));
            foreach (var restored in new[]
            {
                DrawingExchange.ReadTldraw(DrawingExchange.Tldraw(store.Board, true, store.Image), store.StoreImage),
                DrawingExchange.ReadExcalidraw(DrawingExchange.Excalidraw(store.Board, false, store.Image), store.StoreImage)
            })
                check(restored.Cards[1].Type == "file" && store.Image(restored.Cards[1].Text) != null, "Embedded image restored");
            store.Save();
            using var raster = VectorImages.RasterizeFileToBitmap(svg, 1, true).Bitmap;
            check(raster.PixelSize.Width > 300 && File.ReadAllText(svg).Contains("data:image/png"), "SVG preview");
            string? updated = null;
            var window = new BoardWindow(manual, svg, path => updated = path, () => manual, _ => Task.CompletedTask);
            window.Show(owner);
            pump();
            var view = window.GetVisualDescendants().OfType<BoardView>().Single();
            void ClickTemplate(Window host, string button)
            {
                host.GetVisualDescendants().OfType<Button>().Single(b => b.Name == button)
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                pump();
            }
            Window OpenTemplates()
            {
                ClickTemplate(window, "BoardLibrary");
                ClickTemplate(window, "BoardItem_lucide-layout-template");
                return window.OwnedWindows.Single();
            }
            var originalSvg = view.ExportSvg(false);
            var chooser = OpenTemplates();
            var selectTemplate = chooser.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "TemplateChoice");
            for (int n = 0; n < templates.Count; n++)
            {
                selectTemplate.SelectedIndex = n; pump();
                check(chooser.GetVisualDescendants().OfType<BoardView>().Single().Bounds.Width > 200, "Template preview visible");
            }
            chooser.Close(); pump();
            check(view.ExportSvg(false) == originalSvg, "Cancel preview without inserting");
            chooser = OpenTemplates();
            ClickTemplate(chooser, "AddStep2");
            chooser.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "TemplateNode3").Text = "Confirm delivery";
            pump();
            ClickTemplate(chooser, "InsertTemplate");
            check(view.SelectionCount == 4 && view.ExportSvg(true).Contains("Confirm delivery"), "Insert customized template");
            var editBefore = view.OpenDiagram()!;
            var originalIds = editBefore.Cards.Select(c => c.Id).ToArray();
            view.SelectRows([editBefore.Cards[0]]);
            ClickTemplate(window, "EditDiagram");
            chooser = window.OwnedWindows.Single();
            chooser.Width = 720; chooser.Height = 490; pump();
            var endpoint = chooser.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "DiagramTo0");
            var renamed = chooser.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "TemplateNode2");
            renamed.Text = "Confirm delivery"; pump();
            endpoint.SelectedIndex = 2; pump();
            check(endpoint.SelectedItem!.ToString()!.Contains("Confirm delivery") && endpoint.Bounds.Width > 160, "Object name fits narrow picker");
            foreach (var combo in chooser.GetVisualDescendants().OfType<ComboBox>())
            {
                var comboAt = combo.TranslatePoint(default, chooser)!.Value;
                check(comboAt.X > 0 && comboAt.X + combo.Bounds.Width <= chooser.Bounds.Width, "Combos inside dialog");
            }
            ClickTemplate(chooser, "InsertTemplate");
            var edited = view.OpenDiagram()!;
            check(edited.Links[0].To == 2 && edited.Cards[2].Text == "Confirm delivery" &&
                edited.Cards.Select(c => c.Id).SequenceEqual(originalIds) &&
                edited.Cards.Select(c => c.Box).SequenceEqual(editBefore.Cards.Select(c => c.Box)), "Rewire by identity with duplicate names");
            view.Focus(); window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null); pump();
            view.Focus(); window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null); pump();
            check(view.ExportSvg(false) == originalSvg, "Undo entire preset preserves existing content");
            view.Insert(Card.Create(new Rect(30, 180, 180, 80), "Reopened"));
            view.Focus();
            var center = view.Screen(default);
            window.KeyPress(Key.I, RawInputModifiers.None, PhysicalKey.I, null);
            pump();
            check(view.Screen(default) == center, "Opening inspector keeps viewport");
            var fill = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "QuickFill");
            var flyout = (Flyout)fill.Flyout!;
            flyout.ShowAt(fill); pump();
            var palette = (StackPanel)flyout.Content!;
            var hex = palette.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "BoardHex");
            hex.Text = "#336699"; pump();
            var opacity = palette.GetVisualDescendants().OfType<Slider>().Single();
            opacity.Value = 43; pump();
            check(view.Selection?.FillColor == "#336699" && view.Selection.FillOpacity == 43, "Toolbar fill and opacity");
            flyout.Hide(); pump();
            var ink = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "QuickType");
            var inkPicker = (Flyout)ink.Flyout!;
            inkPicker.ShowAt(ink); pump();
            ((StackPanel)inkPicker.Content!).GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "BoardHex").Text = "#BA1166";
            pump(); inkPicker.Hide(); pump();
            check(view.Selection?.TextColor == "#BA1166" && view.ExportSvg(true).Contains("#BA1166"), "Text color picker and SVG");
            var radiusInput = window.GetVisualDescendants().OfType<NumericUpDown>().Single(t => t.Name == "BoardRadius");
            radiusInput.Value = 18; pump();
            check(view.Selection?.CornerRadius == 18 && view.ExportSvg(true).Contains("rx=\"18\""), "Inspector corner radius and SVG");
            var x = window.GetVisualDescendants().OfType<NumericUpDown>().Single(t => t.Name == "BoardDimension0");
            var editorX = x.GetVisualDescendants().OfType<TextBox>().Single();
            editorX.Focus(); editorX.SelectAll();
            window.KeyTextInput("43"); pump();
            check(view.Selection?.Box.X == 43, "Type a position directly");
            var presenter = editorX.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Single();
            check(presenter.Text == "43" && editorX.FocusAdorner == null, "Numeric value is visible with one focus indicator");
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null); pump();
            check(view.Selection?.Box.X == 44 && editorX.Text == "44", "Increment with keyboard");
            window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null); pump();
            check(view.Selection?.Box.X == 34, "Shift steps by ten");
            window.KeyPress(Key.Up, RawInputModifiers.Shift, PhysicalKey.ArrowUp, null); pump();
            var steppers = x.GetVisualDescendants().OfType<RepeatButton>().ToArray();
            foreach (var stepper in steppers)
            {
                var point = stepper.TranslatePoint(new Point(12, 8), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left); pump();
                check(view.Selection?.Box.X == (stepper == steppers[0] ? 45 : 44), "Pointer on number stepper");
            }
            check(view.Selection?.Box.X == 44, "Immediate position");
            var content = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "BoardContent");
            content.Text = "Alpha\nBeta"; pump();
            void NumberList()
            {
                var lists = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BoardLists");
                var popup = (Flyout)lists.Flyout!;
                popup.ShowAt(lists); pump();
                var numbers = ((ScrollViewer)popup.Content!).GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BoardNumberList");
                numbers.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); pump();
            }
            NumberList();
            check(view.Selection?.Text.ReplaceLineEndings("\n") == "1. Alpha\n2. Beta", "Number lines from inspector");
            NumberList();
            check(view.Selection?.Text.ReplaceLineEndings("\n") == "Alpha\nBeta", "Toggle numbering off");
            content.Text = "Reopened **bold** ~italics~"; pump();
            check(view.ExportSvg(true).Contains("tspan"), "Live content formatting");
            using (var png = VectorImages.RasterizeToBitmap(view.ExportSvg(true), 2, true).Bitmap) check(png.PixelSize.Width > 100, "Rasterized selection");
            var at = view.TranslatePoint(view.Screen(view.Selection!.Box.Center), window)!.Value;
            window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            pump();
            using (var initial = window.CaptureRenderedFrame()) check(initial != null, "Textra drag begin");
            int staticPasses = view.ScenePasses;
            for (int i = 1; i <= 12; i++)
            {
                window.MouseMove(at + new Point(i * 3, i), RawInputModifiers.LeftMouseButton);
                using var frame = window.CaptureRenderedFrame();
            }
            check(view.ScenePasses == staticPasses, "Inspector and toolbar do not invalidate static scene during drag");
            at += new Point(36, 12);
            window.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
            pump();
            check(view.Selection?.Box.X == 80, "Textra drag with inspector");
            window.MouseDown(at, MouseButton.Right, RawInputModifiers.None);
            window.MouseUp(at, MouseButton.Right, RawInputModifiers.None);
            pump();
            check(view.ContextMenu is { IsOpen: true } menu && menu.Items.OfType<MenuItem>().Count(item => item.Header?.ToString()?.Contains("PNG") == true) == 1 && menu.Items.OfType<MenuItem>().Any(item => item.InputGesture is { Key: Key.C, KeyModifiers: KeyModifiers.Alt }) &&
                menu.Items.OfType<MenuItem>().Any(item => item.InputGesture is { Key: Key.D, KeyModifiers: KeyModifiers.Control }), "Right-click selection commands only");
            var svgItem = view.ContextMenu!.Items.OfType<MenuItem>().Single(i => i.Header?.ToString()?.Contains("SVG") == true);
            svgItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); pump();
            var svgBytes = window.Clipboard!.TryGetValueAsync(DataFormat.CreateBytesPlatformFormat("image/svg+xml")).GetAwaiter().GetResult();
            var svgText = window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult();
            check(svgBytes != null && System.Text.Encoding.UTF8.GetString(svgBytes) == svgText &&
                svgText == view.ExportSvg(true) && svgText != view.ExportSvg(false), "Selection SVG and markup clipboard formats");
            view.ContextMenu!.Close();
            pump();
            var rowId = view.Selection!.Id;
            var beforePaste = view.ExportSvg(false);
            view.Focus();
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null); pump();
            var localCopy = window.Clipboard!.TryGetValueAsync(BoardWindow.LocalDrawing).GetAwaiter().GetResult();
            check(localCopy?.Cards.Count == 1 && localCopy.Cards[0].Id == rowId, "Local clipboard keeps the selected board snapshot");
            var externalCopy = window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult();
            check(externalCopy?.Contains("excalidraw") == true, "External clipboard format still resolves on demand");
            window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, null); pump();
            check(view.Selection != null && view.Selection.Id != rowId && view.ExportSvg(false) != beforePaste, "Paste as a new editable object");
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null); pump();
            check(view.ExportSvg(false) == beforePaste, "Undo pasted selection");
            foreach (var tldraw in new[] { true, false })
            {
                var transfer = new DataTransfer();
                var item = DataTransferItem.CreateText(tldraw ? "drawing" : excalidraw);
                if (tldraw) item.Set(DataFormat.CreateBytesPlatformFormat("HTML Format"), BoardWindow.ClipboardHtml(pen));
                transfer.Add(item);
                window.Clipboard!.SetDataAsync(transfer).GetAwaiter().GetResult();
                view.Focus();
                window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, null); pump();
                check(tldraw ? view.Selection?.Shape == "ink" : view.SelectionBoard().Serialize().Contains("Revisión"),
                    "Paste external " + (tldraw ? "tldraw HTML" : "Excalidraw JSON"));
                window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null); pump();
                check(view.ExportSvg(false) == beforePaste, "Undo external paste");
            }
            window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(at, MouseButton.Left, RawInputModifiers.None); pump();
            Button FindButton(string name) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
            void ClickButton(string name)
            {
                FindButton(name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                pump();
            }
            var imageId = store.Board.Cards[1].Id;
            ClickButton("BoardObjects");
            ClickButton("LayerRow" + rowId);
            var stableLeaf = FindButton("LayerRow" + rowId);
            ClickButton("LayerRow" + imageId);
            check(ReferenceEquals(stableLeaf, FindButton("LayerRow" + rowId)) && !stableLeaf.Classes.Contains("format-active"),
                "Selecting a sibling updates highlights without rebuilding layer rows");
            ClickButton("LayerRow" + rowId);
            window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null); pump();
            check(view.SelectionCount == 2, "Shift+Down extends layer selection");
            check(FindButton("QuickGroup").IsVisible, "Group offered for separate objects");
            ClickButton("QuickGroup");
            check(view.CanUngroup && !view.CanGroup && FindButton("QuickUngroup").IsVisible, "Group action updates toolbar");
            ClickButton("QuickUngroup");
            check(view.CanGroup && !view.CanUngroup, "Ungroup from toolbar");
            ClickButton("LayerRow" + rowId);
            window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null); pump();
            window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null); pump();
            check(view.Selection?.Id == rowId, "Ctrl+Space toggles layer row");
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null); pump();
            check(view.SelectionCount == 0, "Delete selected rows");
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null); pump();
            ClickButton("LayerRow" + rowId);
            void DragRow(string id, string to, double y)
            {
                var sourceButton = FindButton("LayerRow" + id);
                var targetButton = FindButton(to);
                var from = sourceButton.TranslatePoint(new Point(45, 14), window)!.Value;
                var drop = targetButton.TranslatePoint(new Point(45, y), window)!.Value;
                window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(drop, RawInputModifiers.LeftMouseButton);
                window.MouseUp(drop, MouseButton.Left, RawInputModifiers.None); pump();
            }
            DragRow(rowId, "LayerRow" + imageId, 24);
            string FirstRow() => window.GetVisualDescendants().OfType<Button>().First(b => b.Name?.StartsWith("LayerRow") == true).Name!;
            check(FirstRow() == "LayerRow" + imageId, "Drag to reorder rows in same layer");
            DragRow(rowId, "LayerRow" + imageId, 4);
            check(FirstRow() == "LayerRow" + rowId, "Drag to front");
            view.AssignLayer("Review"); pump();
            DragRow(imageId, "LayerRow" + rowId, 24);
            check(view.Selection?.Layer == "Review" && view.Selection.Id == imageId, "Drag across layers");
            view.Focus();
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null); pump();
            ClickButton("LayerRow" + rowId);
            view.Focus();
            window.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, null);
            pump();
            check(updated == svg && new BoardFiles(manual.Docs, svg).Board.Cards.Count == 3 &&
                File.ReadAllText(svg).Contains("Reopened"), "Ctrl+S, refresh, reopen");
            var initialVariant = window.ActualThemeVariant;
            ClickButton("BoardMenu");
            ClickButton("BoardAppearance");
            ClickButton("BoardLight");
            ClickButton("PaperE3EFFB");
            check(view.Paper == "#E3EFFB" && view.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light, "Light canvas and controls");
            ClickButton("BoardDark");
            ClickButton("Paper343434");
            check(view.Paper == "#343434" && view.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark, "Dark canvas and controls");
            ClickButton("BoardLight");
            check(view.Paper == "#E3EFFB", "Separate paper colors per mode");
            ClickButton("BoardFollowTheme");
            check(window.ActualThemeVariant == initialVariant, "Return to application theme");
            ClickButton("BoardMenu");
            view.SetContent("Close immediately");
            window.Close();
            pump();
            check(new BoardFiles(manual.Docs, svg).Board.Cards.Last().Text == "Close immediately" && File.ReadAllText(svg).Contains("Close immediately"), "Close flushes pending autosave");
            var diagram = BoardFiles.Create(manual.Docs, "arrow-check");
            var lineStore = new BoardFiles(manual.Docs, diagram);
            var first = Card.Create(new Rect(0, 0, 80, 60), "From");
            var second = Card.Create(new Rect(320, 0, 80, 60), "To");
            lineStore.Board.AddDiagram([first, second], (0, 1, null));
            lineStore.Save();
            var lineWindow = new BoardWindow(manual, diagram, _ => { }, () => manual, _ => Task.CompletedTask);
            lineWindow.Show(owner); pump();
            var lineView = lineWindow.GetVisualDescendants().OfType<BoardView>().Single();
            lineView.SelectRows([first, second]);
            lineView.Focus();
            lineWindow.KeyPress(Key.C, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.C, null); pump();
            var connected = lineWindow.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult();
            check(connected == lineView.ExportSvg(true) && connected!.Contains("From") && connected.Contains("To") &&
                connected.Contains("polyline"), "Copy connected shapes as SVG");
            lineView.SelectRows([]);
            Flyout ConnectToEmpty()
            {
                lineView.Tool = Tool.Line;
                lineView.LineEndArrow = true;
                var start = lineView.TranslatePoint(lineView.Screen(new Point(40, 30)), lineWindow)!.Value;
                var end = start + new Point(140, 125);
                lineWindow.MouseDown(start, MouseButton.Left);
                lineWindow.MouseMove(end, RawInputModifiers.LeftMouseButton);
                lineWindow.MouseUp(end, MouseButton.Left); pump();
                return (Flyout)lineWindow.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DestinationAnchor").Flyout!;
            }
            var cancelPicker = ConnectToEmpty();
            cancelPicker.Hide(); pump();
            check(!lineView.Dragging && lineView.SelectionCount == 0, "Cancel pending connection");
            var targetPicker = ConnectToEmpty();
            var targetSearch = ((StackPanel)targetPicker.Content!).GetVisualDescendants().OfType<TextBox>().Single();
            targetSearch.Text = "postgresql"; pump();
            targetSearch.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            pump();
            check(lineView.Selection?.Symbol == "brand-postgresql", "Search and connect to a new logo");
            lineView.Focus(); lineWindow.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null); pump();
            var middle = lineView.TranslatePoint(lineView.Screen(new Point(200, 30)), lineWindow)!.Value;
            lineWindow.MouseDown(middle, MouseButton.Left);
            lineWindow.MouseUp(middle, MouseButton.Left); pump();
            check(lineView.HasWire, "Select connector for shared inspector");
            lineView.Focus(); lineWindow.KeyPress(Key.I, RawInputModifiers.None, PhysicalKey.I, null); pump();
            T FieldControl<T>(string name) where T : Control => lineWindow.GetVisualDescendants().OfType<T>().Single(t => t.Name == name);
            FieldControl<ComboBox>("HeadType").SelectedIndex = 2; pump();
            FieldControl<NumericUpDown>("HeadSize").Value = 21; pump();
            FieldControl<NumericUpDown>("WireWeight").Value = 6; pump();
            FieldControl<CheckBox>("WireJump").IsChecked = true; pump();
            FieldControl<TextBox>("BoardContent").Text = "Flow"; pump();
            FieldControl<NumericUpDown>("BoardFontSize").Value = 19; pump();
            check(lineView.StyleTarget is { HeadType: "diamond", HeadSize: 21, Weight: 6, Jumps: true, Text: "Flow", FontSize: 19 }, "Connector controls update together");
            lineWindow.Close(); pump();
            check(new BoardFiles(manual.Docs, diagram).Board.Svg().Contains("Flow"), "Persist connector edits");
            var changed = File.ReadAllText(src);
            try { store.Save(); throw new Exception("Stale save"); } catch (IOException) { }
            check(File.ReadAllText(src) == changed, "external change preserved");
            var fail = new BoardFiles(manual.Docs, svg);
            fail.Board.Add(Card.Create(new Rect(0, 0, 50, 50), "rollback"));
            using (var locked = new FileStream(svg, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { fail.Save(); throw new Exception("Locked SVG save"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            check(File.ReadAllText(src) == changed, "rollback");
            var link = manual.Link("index.md", "images/" + Path.GetFileName(svg));
            File.AppendAllText(manual.FilePath("index.md"), $"\n\n![Native board]({link})\n");
            manual = Project.Open(root).Load(manual.Name);
            var site = Path.GetDirectoryName(Html.Build(manual))!;
            check(File.ReadAllText(Path.Combine(site, "index.html")).Contains(Path.GetFileName(svg)) &&
                File.Exists(Path.Combine(site, "images", Path.GetFileName(svg))) &&
                !File.Exists(Path.Combine(site, "images", Path.GetFileName(src))), "published SVG only");
            check(!File.Exists(Path.Combine(site, "resources", "boards.js")), "Viewer absent by default");
            var interactive = new BoardFiles(manual.Docs, svg);
            interactive.Board.Add(Card.Create(new(0, 320, 180, 90), "index.md", "file"));
            interactive.Board.Add(Card.Create(new(250,320,220,90),"https://mqtt.org/","link"));
            interactive.Save();
            var canvasBeforeExport = File.ReadAllText(src);
            Html.Build(manual, interactiveDiagrams: true);
            check(File.ReadAllText(Path.Combine(site, "index.html")).Contains("resources/boards.js") &&
                File.ReadAllText(Path.Combine(site, "resources", "boards.js")).Contains("index.html") &&
                File.ReadAllText(Path.Combine(site, "resources", "boards.js")).Contains("Review") &&
                File.ReadAllText(Path.Combine(site, "resources", "boards.js")).Contains("https://mqtt.org/"), "Interactive figure, topic and web links");
            Html.Build(manual);
            check(!File.Exists(Path.Combine(site, "resources", "boards.js")) &&
                !File.ReadAllText(Path.Combine(site, "index.html")).Contains("resources/boards.js") &&
                File.ReadAllText(src) == canvasBeforeExport, "Static re-export leaves source unchanged");
            check(new FileInfo(Typst.Build(manual)).Length > 1000, "PDF publication");
            Console.WriteLine("Textra board window, save, rollback, SVG preview, HTML and PDF passed");
        }
        finally { Directory.Delete(root, true); }
    }
}
