using Avalonia.Input.Platform;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Textra.App;
using Textra.App.Theme;

internal static class NativeVirtualizationChecks
{
    internal static void Run(Action<bool, string> check, Action pump)
    {
        RunVirtualizationChecks(check, pump);
        RunTableVirtualizationChecks(check, pump);
        RunEditorLifecycleChecks(check, pump);
        RunPreviewBodyChecks(check);
        Console.WriteLine("Passed native virtualization, table row virtualization and lazy host lifecycle checks.");
    }

    private static void RunVirtualizationChecks(Action<bool, string> check, Action pump)
    {
        var editor = new NativeVisualEditor();
        var window = new Window { Content = editor, Width = 860, Height = 640 };
        window.Background = (IBrush)Application.Current!.Resources["Canvas"]!;
        window.Foreground = (IBrush)Application.Current!.Resources["Ink"]!;
        window.Show();
        const string folder = "file:///C:/manual/";

        // Build a long, diverse document (~260 blocks: headings, paragraphs, 10 figures, code blocks, table, condition).
        var sb = new StringBuilder();
        sb.AppendLine("# Large Topic Benchmark");
        sb.AppendLine();
        int figureNum = 0;
        for (int i = 1; i <= 240; i++)
        {
            if (i % 30 == 1)
            {
                sb.AppendLine($"## Section {(i / 30) + 1}");
                sb.AppendLine();
            }
            if (i % 24 == 0)
            {
                figureNum++;
                sb.AppendLine($"![Figure caption {figureNum}](img{figureNum}.png)");
                sb.AppendLine();
            }
            else if (i == 121)
            {
                sb.AppendLine("| Key | Value |");
                sb.AppendLine("| --- | --- |");
                sb.AppendLine("| Alpha | needle table |");
                sb.AppendLine("| Beta | second row |");
                sb.AppendLine();
            }
            else if (i == 160)
            {
                sb.AppendLine("```cs");
                sb.AppendLine("var target = \"needle code\";");
                sb.AppendLine("```");
                sb.AppendLine();
            }
            else if (i == 200)
            {
                sb.AppendLine("<!-- if: pro -->");
                sb.AppendLine();
                sb.AppendLine("Conditional needle paragraph 200.");
                sb.AppendLine();
                sb.AppendLine("<!-- end if -->");
                sb.AppendLine();
            }
            else
            {
                string extra = i % 25 == 0 ? " needle" : "";
                sb.AppendLine($"Paragraph {i} with enough realistic prose to represent a manual topic{extra}.");
                sb.AppendLine();
            }
        }
        var longDoc = sb.ToString();

        editor.Load("large.md", longDoc, folder);
        pump();
        window.UpdateLayout();

        // 1. Off-screen blocks stay unrealized on initial load.
        check(editor.SlotCount > 240, $"Expected > 240 slots, got {editor.SlotCount}");
        check(editor.RealizedSlotCount > 0 && editor.RealizedSlotCount < 60,
            $"Expected bounded realized slots on initial load, got {editor.RealizedSlotCount} / {editor.SlotCount}");
        int attachedFields = editor.GetVisualDescendants().OfType<VisualField>().Count();
        check(attachedFields > 0 && attachedFields < 70,
            $"Expected bounded VisualField instances in visual tree, got {attachedFields} / {editor.FieldCount}");
        check(editor.GetVisualDescendants().OfType<VisualField>().First().Name == "VisualField0",
            "First realized field retains VisualField0 automation name");

        // 2. Edit near the top, scroll far away so it recycles, then scroll back and verify edit & formatting survive.
        editor.Edit(2, 0);
        pump();
        var topField = editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused);
        topField.Text = "Edited top paragraph";
        topField.SelectionStart = 0;
        topField.SelectionEnd = 6;
        editor.Format("bold");
        pump();
        check(editor.Markdown.Contains("**Edited** top paragraph"), "Top edit applied to Markdown");

        // Scroll to the bottom so top slots recycle and the last figure realizes.
        editor.Edit(editor.FieldCount - 2);
        pump();
        window.UpdateLayout();
        check(editor.Offset.Y > 3000, $"Expected scrolled offset near bottom, got {editor.Offset.Y}");
        check(editor.RealizedSlotCount < 70,
            $"Recycling must bound realized slots near bottom, got {editor.RealizedSlotCount} / {editor.SlotCount}");
        check(!topField.IsAttachedToVisualTree(), "Off-screen top field should be detached after scrolling to bottom");

        // Verify last figure (figure 10) displays the exact global figure number despite unrealized earlier figures.
        editor.NavigateText("Figure caption 10");
        pump();
        window.UpdateLayout();
        var figure10Label = editor.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(tb => tb.Text?.Contains("10") == true);
        check(figure10Label != null, "Off-screen figure 10 retains exact global figure number upon realization");

        // Scroll back to top and verify the edited paragraph re-realizes with its text and bold mark intact.
        editor.NavigateLine(0, false);
        pump();
        window.UpdateLayout();
        var reRealized = editor.GetVisualDescendants().OfType<VisualField>()
            .FirstOrDefault(f => f.Text == "Edited top paragraph");
        check(reRealized != null && reRealized.Model.At(0).Bold,
            "Re-realized paragraph preserves edited text and inline marks");

        // 3. Diagnostics applied to an off-screen block appear once that block is realized.
        int targetLine = editor.Markdown.AsSpan(0, editor.Markdown.IndexOf("Paragraph 215", StringComparison.Ordinal)).Count('\n');
        editor.Metadata(JsonSerializer.SerializeToElement(new
        {
            problems = new[] { new { line = targetLine, match = "Paragraph 215", severity = "warning", message = "Offscreen check", fixes = Array.Empty<string>() } }
        }));
        editor.NavigateText("Paragraph 215");
        pump();
        window.UpdateLayout();
        var diagField = editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused);
        check(diagField.Underlines.Any(u => u.Severity == "warning" && u.Length == "Paragraph 215".Length),
            "Diagnostics apply to previously unrealized off-screen blocks");
        var diagPeer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(diagField);
        check(diagPeer.GetHelpText() == "Offscreen check" && !string.IsNullOrEmpty(diagPeer.GetName()),
            "Virtualized off-screen field exposes UIA Name and HelpText upon realization");
        // Recycle paragraph 215 by jumping to top, then return and verify UIA peer HelpText survives recycling.
        editor.NavigateLine(0, false);
        pump();
        window.UpdateLayout();
        check(!diagField.IsAttachedToVisualTree(), "Diagnostic field recycled when scrolled far away");
        editor.NavigateText("Paragraph 215");
        pump();
        window.UpdateLayout();
        var reDiagField = editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused);
        var reDiagPeer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(reDiagField);
        check(reDiagPeer.GetHelpText() == "Offscreen check",
            "Re-realized virtualized field preserves UIA diagnostic HelpText");
        editor.Metadata(JsonSerializer.SerializeToElement(new { problems = Array.Empty<string>() }));

        // 4. Find & Replace spans both realized and unrealized off-screen blocks.
        editor.NavigateLine(0, false);
        pump();
        var findStatus = editor.Find(new("needle", "", "first", false));
        check(findStatus.StartsWith("1 / ") && int.Parse(findStatus.Split('/')[1].Trim()) >= 10,
            "Find counts matches across unrealized blocks: " + findStatus);
        var replacedCount = editor.Find(new("needle", "REPLACED", "all", false));
        check(int.Parse(replacedCount) >= 10 && !editor.Markdown.Contains("needle") && editor.Markdown.Contains("REPLACED"),
            "Replace All updates unrealized blocks: " + replacedCount);
        editor.NavigateText("REPLACED table");
        pump();
        window.UpdateLayout();
        check(editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused).Text == "REPLACED table",
            "Navigating to replaced off-screen table cell shows updated text");

        // 5. Whole-document Ctrl+A formatting and undo across unrealized blocks.
        var beforeAll = editor.Markdown;
        editor.NavigateLine(0, false);
        pump();
        window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
        window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
        editor.Format("italic");
        pump();
        check(editor.Markdown.Contains("*Paragraph 230"), "Ctrl+A format reaches unrealized off-screen paragraphs");
        editor.Format("undo");
        pump();
        check(editor.Markdown == beforeAll, "Undo restores whole-document edit across virtualized blocks");

        // 6. Vim motions & ex commands across unrealized off-screen blocks.
        editor.Configure(new EditorOptions(new(" ", true, []), true, false, [], 400, 16, 760, "", null));
        editor.Edit(0);
        pump();
        editor.Vim("G");
        pump();
        window.UpdateLayout();
        var atEnd = editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused);
        check(atEnd.Text!.Contains("240") || atEnd.Text.Contains("caption 10"), "Vim G jumps to and realizes end of long topic: " + atEnd.Text);
        editor.Vim("g");
        editor.Vim("g");
        pump();
        window.UpdateLayout();
        check(editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused).Text == "Large Topic Benchmark",
            "Vim gg returns to and realizes top of long topic");
        editor.Ex("/Paragraph 195");
        pump();
        window.UpdateLayout();
        var vimFound = editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused);
        check(vimFound.Text!.StartsWith("Paragraph 195") && vimFound.Matches.Count == 1,
            "Vim /search jumps to and highlights off-screen block");
        editor.Ex(":%s/Paragraph 235/Changed 235/g");
        pump();
        check(editor.Markdown.Contains("Changed 235"), "Vim :%s substitutes text in unrealized off-screen block");

        // 7. Scroll(PreviewScroll.Offset) reaches off-screen lines and updates Position().
        editor.Scroll(new PreviewScroll.Offset(180, false, false));
        pump();
        window.UpdateLayout();
        var pos = editor.Position();
        check(pos.Line >= 120, $"Scroll to off-screen line should update Position(), got line {pos.Line}");

        window.Close();
        pump();
    }

    private static void RunTableVirtualizationChecks(Action<bool, string> check, Action pump)
    {
        var editor = new NativeVisualEditor();
        var window = new Window { Content = editor, Width = 860, Height = 640 };
        window.Background = (IBrush)Application.Current!.Resources["Canvas"]!;
        window.Foreground = (IBrush)Application.Current!.Resources["Ink"]!;
        window.Show();
        const string folder = "file:///C:/manual/";

        var sb = new StringBuilder();
        sb.AppendLine("# Large Table Topic");
        sb.AppendLine();
        sb.AppendLine("Intro paragraph before table.");
        sb.AppendLine();
        sb.AppendLine("| Code | Name | Description with wider text | Status |");
        sb.AppendLine("| --- | --- | --- | --- |");
        for (int r = 1; r <= 120; r++)
        {
            string extra = r % 20 == 0 ? " needle" : "";
            sb.AppendLine($"| K{r:000} | Row {r} | Detailed description for entry {r}{extra} | OK |");
        }
        sb.AppendLine();
        sb.AppendLine("Outro paragraph after table.");

        editor.Load("large-table.md", sb.ToString(), folder);
        pump();
        window.UpdateLayout();

        // 1. Row-level virtualization bounds realized rows and VisualFields on initial load.
        check(editor.TableRowCount == 121, $"Expected 121 table rows (header + 120), got {editor.TableRowCount}");
        check(editor.RealizedTableRowCount > 0 && editor.RealizedTableRowCount < 50,
            $"Expected bounded realized table rows on initial load, got {editor.RealizedTableRowCount}/{editor.TableRowCount}");
        int attachedFields = editor.GetVisualDescendants().OfType<VisualField>().Count();
        check(attachedFields > 0 && attachedFields < 220,
            $"Expected bounded VisualField count for 121-row table, got {attachedFields}/{editor.FieldCount}");

        // 2. Measure column widths near the top, scroll to bottom so top rows recycle, compare widths.
        double[] ReadRowColumnWidths(string firstCellText)
        {
            var firstCell = editor.GetVisualDescendants().OfType<VisualField>().First(f => f.Text == firstCellText);
            var rowGrid = firstCell.FindAncestorOfType<Grid>()!;
            return rowGrid.ColumnDefinitions.Select(c => c.ActualWidth).ToArray();
        }
        var topWidths = ReadRowColumnWidths("K001");
        check(topWidths.Length == 4 && topWidths.All(w => w > 30), "Top row measured 4 positive columns");

        // Edit row 2 cell, apply bold, then scroll far away so row 2 detaches and recycles.
        editor.NavigateText("Row 2");
        pump();
        var row2Field = editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused);
        row2Field.Text = "Edited Row 2";
        row2Field.SelectionStart = 0;
        row2Field.SelectionEnd = 6;
        editor.Format("bold");
        pump();
        check(editor.Markdown.Contains("| **Edited** Row 2 |"), "Edited table cell serialized to Markdown");

        // Jump to row 105 (far offscreen), verify recycling + exact column width preservation.
        editor.NavigateText("K105");
        pump();
        window.UpdateLayout();
        check(editor.Offset.Y > 2500, $"Expected scrolled offset near row 105, got {editor.Offset.Y}");
        check(editor.RealizedTableRowCount < 60,
            $"Expected bounded realized rows near bottom, got {editor.RealizedTableRowCount}/{editor.TableRowCount}");
        check(!row2Field.IsAttachedToVisualTree(), "Off-screen row 2 cell detached after scrolling to row 105");
        var bottomWidths = ReadRowColumnWidths("K105");
        check(bottomWidths.Length == 4 && Enumerable.Range(0, 4).All(i => Math.Abs(topWidths[i] - bottomWidths[i]) <= 1.0),
            $"Column widths drifted across virtualized rows: [{string.Join(", ", topWidths.Select(w => w.ToString("F1")))}] vs [{string.Join(", ", bottomWidths.Select(w => w.ToString("F1")))}]");

        // 3. Scroll stability across table actions deep inside the virtualized table (row 60).
        editor.NavigateText("K060");
        pump();
        window.UpdateLayout();
        var cell60 = editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused);
        editor.Offset += new Vector(0, cell60.TranslatePoint(default, editor)!.Value.Y - 180);
        pump();
        window.UpdateLayout();
        var stableY = editor.Offset.Y;
        var recordedOffsets = new List<double>();
        void TrackScroll(object? _, ScrollChangedEventArgs __) => recordedOffsets.Add(editor.Offset.Y);
        editor.ScrollChanged += TrackScroll;
        foreach (var act in new[] { "rowAfter", "rowDelete", "columnAfter", "columnDelete", "alignRight" })
        {
            editor.Format(act);
            pump();
            window.UpdateLayout();
            check(Math.Abs(editor.Offset.Y - stableY) < 1.5 && recordedOffsets.All(y => Math.Abs(y - stableY) < 1.5),
                $"Virtualized table scroll jump on {act}: {stableY:F1} -> {string.Join(", ", recordedOffsets.Select(y => y.ToString("F1")))}");
        }
        editor.ScrollChanged -= TrackScroll;

        // 4. Keyboard Tab / Shift+Tab navigation across cells and rows.
        editor.NavigateText("K105");
        pump();
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
        window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
        pump();
        check(editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused).Text == "Row 105",
            "Tab moves to next cell in virtualized table");
        window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, "\t");
        window.KeyRelease(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, "\t");
        pump();
        check(editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused).Text == "K105",
            "Shift+Tab moves back to previous cell in virtualized table");

        // 5. Scroll back to row 2 and verify edit + bold mark survived recycling.
        editor.NavigateText("K002");
        pump();
        window.UpdateLayout();
        var reRealizedRow2 = editor.GetVisualDescendants().OfType<VisualField>()
            .FirstOrDefault(f => f.Text == "Edited Row 2");
        check(reRealizedRow2 != null && reRealizedRow2.Model.At(0).Bold,
            "Re-realized table row preserves edited text and inline marks");

        // 6. Find & Replace spans unrealized offscreen table rows.
        var found = editor.Find(new("needle", "", "first", false));
        check(found == "1 / 6", $"Expected 6 needle matches across virtualized table rows, got {found}");
        var replaced = editor.Find(new("needle", "FOUND", "all", false));
        check(replaced == "6" && !editor.Markdown.Contains("needle") && editor.Markdown.Contains("entry 120 FOUND"),
            "Replace All updates unrealized table rows: " + replaced);

        // 7. Vim motions, /search and :%s across unrealized offscreen rows.
        editor.Configure(new EditorOptions(new(" ", true, []), true, false, [], 400, 16, 760, "", null));
        editor.Edit(0);
        pump();
        editor.Vim("G");
        pump();
        window.UpdateLayout();
        check(editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused).Text == "Outro paragraph after table.",
            "Vim G jumps past 120-row virtualized table");
        editor.Ex("/K115");
        pump();
        window.UpdateLayout();
        check(editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused).Text == "K115",
            "Vim /search realizes and focuses off-screen table cell K115");
        editor.Ex(":%s/K118/M118/g");
        pump();
        check(editor.Markdown.Contains("| M118 |"), "Vim :%s edits unrealized offscreen table cell");
        editor.Configure(new EditorOptions(new(" ", true, []), false, false, [], 400, 16, 760, "", null));

        // 8. Rectangular cell selection + deletion + single-step undo across rows.
        editor.NavigateText("K010");
        pump();
        for (int s = 0; s < 5; s++)
        {
            window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null);
            window.KeyRelease(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null);
        }
        pump();
        var beforeCut = editor.Markdown;
        window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        window.KeyRelease(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        pump();
        check(!editor.Markdown.Contains("| K010 |") && !editor.Markdown.Contains("| K011 |"),
            "Deleting rectangular table selection clears spanned cells");
        editor.Format("undo");
        pump();
        check(editor.Markdown == beforeCut, "Undo restores rectangular table deletion in one step");

        // 9. Virtualized table with merged cells (rowspan ^ and colspan <) keeps bands intact.
        var merged = new StringBuilder();
        merged.AppendLine("| H1 | H2 | H3 |");
        merged.AppendLine("| --- | --- | --- |");
        for (int r = 1; r <= 60; r++)
        {
            if (r == 45) merged.AppendLine("| SpanTop | Wide | < |");
            else if (r == 46) merged.AppendLine("| ^ | B46 | C46 |");
            else merged.AppendLine($"| A{r} | B{r} | C{r} |");
        }
        editor.Load("merged-large.md", merged.ToString(), folder);
        pump();
        window.UpdateLayout();
        check(editor.TableRowCount == 61 && editor.RealizedTableRowCount < 45,
            $"Merged 61-row table virtualizes rows: {editor.RealizedTableRowCount}/{editor.TableRowCount}");
        editor.NavigateText("SpanTop");
        pump();
        window.UpdateLayout();
        var spanCell = editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused);
        var spanBorder = spanCell.FindAncestorOfType<Border>()!;
        check(Grid.GetRowSpan(spanBorder) == 2, "Rowspan=2 cell stays intact inside a grouped virtualized band");
        editor.Format("splitCell");
        pump();
        check(!editor.Markdown.Contains("| ^ |"), "splitCell works inside a virtualized merged table");

        window.Close();
        pump();
    }

    internal static void RunEditorLifecycleChecks(Action<bool, string> check, Action pump)
    {
        // 1. Native-started EditorHost never constructs a NativeWebView during full authoring lifecycle.
        var host = new EditorHost();
        bool IsNative() => !host.Control.GetVisualDescendants().OfType<NativeWebView>().Any();
        var messages = new List<EditorMessage>();
        host.Message += messages.Add;
        check(IsNative(),
            "Native EditorHost starts without constructing NativeWebView");

        var window = new Window { Content = host.Control, Width = 800, Height = 600 };
        window.Show();
        pump();
        check(IsNative(),
            "Attaching native EditorHost to visual tree does not instantiate NativeWebView");

        host.Start();
        pump();
        check(IsNative(),
            "Start completes without constructing NativeWebView");
        check(messages.Any(m => m.Type == "tools") && messages.Any(m => m.Type == "toolState") && messages.Any(m => m.Type == "ready"),
            "Start emits tools, toolState and ready natively");

        var options = new EditorOptions(new(" ", true, []), false, true, new() { ["Ctrl+Shift+L"] = "insert.link" }, 400, 16, 760, "compact", null);
        host.Configure(options).GetAwaiter().GetResult();
        check(IsNative(),
            "Configure does not instantiate NativeWebView");

        var topicJson = JsonSerializer.SerializeToElement(new
        {
            topic = "chapter/topic.md",
            markdown = "# Heading\n\nBody paragraph here.\n",
            @base = "file:///C:/manual/chapter/",
            language = "en",
            firstFigure = 1,
            references = new Dictionary<string, int>(),
            variables = new Dictionary<string, string>(),
            problems = Array.Empty<object>(),
            people = new[] { "Alice", "Bob" },
            properties = new { status = "draft", owner = "Alice", hidden = false, keywords = new[] { "k1" }, conditions = Array.Empty<string>() }
        });
        host.Load(topicJson).GetAwaiter().GetResult();
        pump();
        check(IsNative(),
            "Loading a topic in native mode does not instantiate NativeWebView");
        check(messages.Any(m => m.Type == "topicInfo"), "Native load emits topicInfo");
        check(host.ReadMarkdown("chapter/topic.md").GetAwaiter().GetResult() == "# Heading\n\nBody paragraph here.\n",
            "ReadMarkdown returns native content without a host");

        // Exercise editing, find, formatting, navigation, properties, history, blame, scroll and flush.
        host.Find(new("Body", "Updated", "all", true)).GetAwaiter().GetResult();
        host.Visual.Flush();
        host.UpdateDetails("chapter/topic.md", new(Owner: "Bob", Status: "review")).GetAwaiter().GetResult();
        host.SetHistory(new TopicHistory(2, "Init", "Alice", "now")).GetAwaiter().GetResult();
        host.SetBlame(null).GetAwaiter().GetResult();
        host.GoToLine(2).GetAwaiter().GetResult();
        host.GoToText("Updated").GetAwaiter().GetResult();
        host.Tool("bold").GetAwaiter().GetResult();
        host.Visual.Flush();
        host.Position().GetAwaiter().GetResult();
        host.ScrollTo(new PreviewScroll.Offset(0, true, false)).GetAwaiter().GetResult();
        host.RefreshImage("missing.png").GetAwaiter().GetResult();
        pump();

        check(IsNative(),
            "Full native authoring session (open, find/replace, format, properties, history, blame, scroll, flush) never instantiates NativeWebView");
        check(messages.Any(m => m.Type == "change" && m.Text("markdown").Contains("**Updated**")),
            "Native edits publish change messages");
        check(messages.Any(m => m.Type == "properties" && m.Payload.GetProperty("properties").GetProperty("owner").GetString() == "Bob"),
            "Native property edits publish properties messages");

        host.ToggleMode().GetAwaiter().GetResult();
        pump();
        check(IsNative() && messages.Any(m => m.Type == "mode" && m.Text("mode") == "source"),
            "Source mode opens AvaloniaEdit without WebView");
        check(host.Find(new("Updated", "Source", "all", true)).Result == "1", "Source replace all");
        host.Tool("undo").GetAwaiter().GetResult();
        check(host.ReadMarkdown("chapter/topic.md").Result!.Contains("Updated"), "Source undo");
        host.Tool("redo").GetAwaiter().GetResult();
        host.ToggleMode().GetAwaiter().GetResult();
        pump();
        check(host.Visual.Markdown.Contains("**Source**") && IsNative(),
            "Source edits survive return to visual mode");
        host.Configure(options with { Mode = "source" }).GetAwaiter().GetResult();
        host.Load(topicJson).GetAwaiter().GetResult();
        pump();
        check(host.Find(new("Body", "Restart", "all", true)).Result == "1" && IsNative() &&
            host.ReadMarkdown("chapter/topic.md").Result!.Contains("Restart"), "Native source startup");
        host.Configure(options with { Vim = true }).GetAwaiter().GetResult();
        host.GoToLine(2).GetAwaiter().GetResult();
        host.Focus().GetAwaiter().GetResult();
        pump();
        window.KeyPress(Key.X, RawInputModifiers.None, PhysicalKey.X, "x");
        window.KeyRelease(Key.X, RawInputModifiers.None, PhysicalKey.X, "x");
        check(host.ReadMarkdown("chapter/topic.md").Result!.Contains("estart paragraph"),
            "Source Vim normal mode deletes a character");
        window.KeyPress(Key.U, RawInputModifiers.None, PhysicalKey.U, "u");
        window.KeyRelease(Key.U, RawInputModifiers.None, PhysicalKey.U, "u");
        check(host.ReadMarkdown("chapter/topic.md").Result!.Contains("Restart paragraph"), "Source Vim undo");
        void VimCase(string initial, string keys, string expected)
        {
            host.Load(JsonSerializer.SerializeToElement(new {topic = "vim.md", markdown = initial, @base = "file:///C:/manual/"})).GetAwaiter().GetResult();
            foreach (char key in keys)
            {
                if (key == '!') host.SourceStroke("Enter");
                else if (key == '|') host.SourceStroke("Block");
                else host.SourceStroke(key.ToString());
            }
            pump();
            var actual = host.ReadMarkdown("vim.md").Result;
            check(actual == expected, $"Source Vim {keys} expected {expected}, got {actual}");
        }
        VimCase("one two three", "2dw", "three");
        VimCase("one two three", "d2w", "three");
        VimCase("one two three", "dw.", "three");
        VimCase("one two three", "wdiw", "one  three");
        VimCase("(one) two", "ldi(", "() two");
        VimCase("abc def", "vllU", "ABC def");
        VimCase("abc def ghi", "vllUw.", "ABC DEF ghi");
        VimCase("abc\ndef\nghi", "Vd.", "ghi");
        VimCase("abc def", "viwd", " def");
        VimCase("abc def", "fdd$", "abc ");
        VimCase("abc def", "2rZ", "ZZc def");
        VimCase("abc def", "/def!d$", "abc ");
        VimCase("one\ntwo\nthree", "Vjd", "three");
        VimCase("one\ntwo\nthree", "2dd", "three");
        VimCase("one\ntwo\nthree", "jdG", "one");
        VimCase("abc\ndef", "|jld", "c\nf");
        VimCase("abc\ndef", "J", "abc def");
        VimCase("one\ntwo", "\"ayyG\"ap", "one\ntwo\none");
        VimCase("abc abc\nabc", ":%s/abc/test/g!", "test test\ntest");
        VimCase("one two three", "qadwq@a", "three");
        VimCase("(one(two)) three", "d%", " three");
        VimCase("one\ntwo", "yy", "one\ntwo");
        check(TopLevel.GetTopLevel(host.Control)!.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult()=="one\n", "Vim yank to clipboard");
        window.Clipboard!.SetTextAsync("abc\r\n").GetAwaiter().GetResult();
        host.SourceStroke("p");
        pump();
        check(host.ReadMarkdown("vim.md").Result=="one\nabc\ntwo","Vim paste current clipboard");
        VimCase("one two three", "daw", "two three");
        VimCase("one two three", "2wdb", "one three");
        VimCase("abc def", "de", " def");
        VimCase("one\r\ntwo\r\nthree", "dd", "two\r\nthree");
        VimCase("abc abc", "fbcf ", "aabc");
        VimCase("one two three", "wmaw`adw", "one three");
        VimCase("one\ntwo\nthree", "2Gdd", "one\nthree");
        VimCase("one\ntwo\nthree", "2>>", "    one\n    two\nthree");
        VimCase("one\ntwo\nthree", "G?two!dd", "one\nthree");
        VimCase("one\ntwo\nthree", "/two!ndd", "one\nthree");
        VimCase("one\ntwo\nthree", ":1,2s/o/O/g!", "One\ntwO\nthree");
        VimCase("one\ntwo\nthree", "gtgT]d[d", "one\ntwo\nthree");
        foreach (var id in new[] { "tab.next", "tab.previous", "problem.next", "problem.previous" })
            check(messages.Any(m => m.Type=="shortcut" && m.Text("id")==id), "Source Vim shortcut " + id);
        VimCase("one two", "ciw", " two");
        host.Insert("abc",true).GetAwaiter().GetResult();
        host.SourceStroke("Esc");
        host.SourceStroke("w");
        host.SourceStroke(".");
        check(host.ReadMarkdown("vim.md").Result == "abc abc", "Source Vim repeat insertion");
        // Additional Vim parity checks: dw line boundary, nested brackets, quotes, goal column, ge, g_, visual r/o/J, :s without trailing delimiter.
        VimCase("one\ntwo", "dw", "\ntwo");
        VimCase("one two\nthree", "wdw", "one \nthree");
        VimCase("(a (b) c)", "ldi(", "()");
        VimCase("\"first\" \"second\"", "ldi\"", "\"\" \"second\"");
        VimCase("abcdef\nx\nabcdef", "4ljjx", "abcdef\nx\nabcdf");
        VimCase("one two   ", "g_x", "one tw   ");
        VimCase("one two", "$gex", "on two");
        VimCase("abc def", "vllrx", "xxx def");
        VimCase("abc def", "2lvo0d", " def");
        VimCase("a\nb\nc", "VjJ", "a b\nc");
        VimCase("foo bar", ":s/foo/baz!", "baz bar");
        VimCase("abc\ndef", "|jI", "abc\ndef");
        host.Insert("X",true).GetAwaiter().GetResult();
        host.SourceStroke("Esc");
        check(host.ReadMarkdown("vim.md").Result=="Xabc\nXdef","Visual block I");
        VimCase("abc\ndef","|jlA","abc\ndef");
        host.Insert("Z",true).GetAwaiter().GetResult();
        host.SourceStroke("Esc");
        check(host.ReadMarkdown("vim.md").Result=="abZc\ndeZf","Visual block A");
        VimCase("one\ntwo\nthree","G","one\ntwo\nthree");
        host.SourceStroke("Older");
        check(messages.Last(m=>m.Type=="cursor").Number("line")==0,"Ctrl+O returns to origin");
        host.SourceStroke("Newer");
        check(messages.Last(m=>m.Type=="cursor").Number("line")==2,"Ctrl+I revisits jump");
        VimCase("one\ntwo\nthree","/two!:noh!ndd","one\nthree");
        VimCase("one",":vs!","one");
        check(messages.Any(m=>m.Type=="shortcut" && m.Text("id")=="editor.splitRight"),"Vim vsplit");
        // Source block insert, condition wrapping/replacement/else, and multi-line indent/outdent.
        host.Configure(options with { Mode = "source", Vim = false }).GetAwaiter().GetResult();
        host.Load(JsonSerializer.SerializeToElement(new { topic = "src.md", markdown = "Line one\nLine two", @base = "file:///C:/manual/" })).GetAwaiter().GetResult();
        host.Insert("## Block", false).GetAwaiter().GetResult();
        check(host.ReadMarkdown("src.md").Result == "Line one\n\n## Block\n\nLine two", "Source block insert separates paragraphs");
        host.Load(JsonSerializer.SerializeToElement(new { topic = "src.md", markdown = "Hello world", @base = "file:///C:/manual/" })).GetAwaiter().GetResult();
        host.WrapCondition("<!-- if: pro -->").GetAwaiter().GetResult();
        check(host.ReadMarkdown("src.md").Result == "<!-- if: pro -->\n\nHello world\n\n<!-- end if -->", "Source WrapCondition wraps block with blank lines");
        host.ReplaceCondition(0, "<!-- if: basic -->").GetAwaiter().GetResult();
        check(host.ReadMarkdown("src.md").Result!.StartsWith("<!-- if: basic -->", StringComparison.Ordinal), "Source ReplaceCondition updates opening marker");
        host.AddElse(0).GetAwaiter().GetResult();
        check(host.ReadMarkdown("src.md").Result!.Contains("<!-- else -->", StringComparison.Ordinal), "Source AddElse inserts else branch");
        host.ReplaceCondition(0, null).GetAwaiter().GetResult();
        check(host.ReadMarkdown("src.md").Result!.Trim() == "Hello world", "Source ReplaceCondition(null) removes all condition markers");
        host.Load(JsonSerializer.SerializeToElement(new { topic = "src.md", markdown = "a\nb", @base = "file:///C:/manual/" })).GetAwaiter().GetResult();
        host.Tool("selectAll").GetAwaiter().GetResult();
        host.Tool("indent").GetAwaiter().GetResult();
        check(host.ReadMarkdown("src.md").Result == "    a\n    b", "Source indent handles multi-line selection");
        host.Tool("selectAll").GetAwaiter().GetResult();
        host.Tool("outdent").GetAwaiter().GetResult();
        check(host.ReadMarkdown("src.md").Result == "a\nb", "Source outdent handles multi-line selection");
        host.ToggleMode().GetAwaiter().GetResult();

        // 2b. Embedded HTML and drawing views release NativeWebView on Dispose.
        using (var help = new HelpBrowser())
        {
            check(help.HasBrowser, "HelpBrowser constructs NativeWebView");
            help.Dispose();
            check(!help.HasBrowser && !help.HasAdapter, "HelpBrowser.Dispose releases NativeWebView");
        }
        window.Close();
        pump();
    }

    private static void RunPreviewBodyChecks(Action<bool, string> check)
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var manualRoot = Path.Combine(repoRoot, "tests", "test-manual");
        if (!File.Exists(Path.Combine(manualRoot, "project.yml"))) return;
        var project = Textra.Engine.Project.Open(manualRoot);
        var manual = project.Load(project.ManualNames().First());
        var topic = manual.Topics.First(t => !t.Data.Hidden).RelativePath;
        var (baseHref, body) = Textra.Engine.Html.PreviewBody(manual, topic);
        var full = Textra.Engine.Html.Preview(manual, topic, dark: false);
        check(full.Contains($"<base href=\"{baseHref}\">", StringComparison.Ordinal),
            "PreviewBody base href matches Html.Preview");
        check(full.Contains($"<main>{body}</main>", StringComparison.Ordinal),
            "PreviewBody main content matches Html.Preview");
    }
}
