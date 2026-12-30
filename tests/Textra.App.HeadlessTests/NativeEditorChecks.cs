using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.VisualTree;
using Textra.App;

internal static class NativeEditorChecks
{
    internal static void Run(Action<bool, string> check, Action pump)
    {
        var editor = new NativeVisualEditor();
        var window = new Window { Content = editor, Width = 700, Height = 550 };
        window.Background = (IBrush)Application.Current!.Resources["Canvas"]!;
        window.Foreground = (IBrush)Application.Current!.Resources["Ink"]!;
        window.Show();
        const string tail = "\r\n\r\nSome **bold** text.\r\n\r\n<!-- if: internal -->\r\n\r\n~~~js\r\nfoo()\r\n~~~\r\n";
        const string original = "## Heading" + tail;
        const string folder = "file:///C:/manual/";
        var saves = new List<(string, string)>();
        editor.Changed += (topic, body) => saves.Add((topic, body));
        TextBox Input() => editor.GetVisualDescendants().OfType<VisualField>().Single(b => b.IsFocused);
        foreach (var (beforeJoin, joined) in new[]
        {
            ("One\r\n\r\n**Two**", "One**Two**"),
            ("# One\n\nTwo", "# OneTwo"),
            ("One\n\n## Two", "OneTwo"),
            ("- One\n- Two", "- OneTwo"),
            ("One\n\n<!-- if: internal -->\n\nTwo", "One\n\n<!-- if: internal -->\n\nTwo"),
            ("One\n\n~~~cs\nTwo\n~~~", "One\n\n~~~cs\nTwo\n~~~")
        })
        foreach (var back in new[] { true, false })
        {
            editor.Load("join", beforeJoin, folder);
            editor.Edit(back ? 1 : 0, back ? 0 : 3);
            pump();
            window.KeyPress(back ? Key.Back : Key.Delete, RawInputModifiers.None,
                back ? PhysicalKey.Backspace : PhysicalKey.Delete, null);
            pump();
            check(editor.Markdown == joined, $"Boundary join (back={back}) {beforeJoin} became {editor.Markdown}");
            if (joined != beforeJoin)
            {
                editor.Format("undo");
                check(editor.Markdown == beforeJoin, "Undo boundary join");
            }
        }
        foreach (var prefix in new[] { "## ", "> ", "- ", "1. " })
        {
            editor.Load("unwrap", prefix + "Text", folder);
            editor.Edit(0);
            pump();
            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            check(editor.Markdown == "Text", "Unwrap first block " + prefix + " got " + editor.Markdown);
        }
        editor.Load("navigation", "| A | B |\n|---|---|\n| C | D |\n| E | F |", folder);
        editor.Edit(1);
        pump();
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        pump();
        check(Input().Text == "D" && Avalonia.Automation.AutomationProperties.GetName(Input())?.Contains("2") == true,
            "Arrow preserves column and exposes accessible cell coordinates");
        editor.Configure(new EditorOptions(new(" ", true, []), true, false, [], 400, 16, 760, "", null));
        editor.Edit(3);
        editor.Vim("j");
        pump();
        check(Input().Text == "F", "Vim down preserves table column");
        editor.Vim("k");
        pump();
        check(Input().Text == "D", "Vim up preserves table column");
        editor.Configure(new EditorOptions(new(" ", true, []), false, false, [], 400, 16, 760, "", null));
        editor.Load("composition", "First\n\nSecond", folder);
        editor.Edit(0, 5);
        pump();
        var composing = Input().GetVisualDescendants().OfType<TextPresenter>().Single();
        composing.PreeditText = "に";
        pump();
        check(((VisualField)Input()).IsComposing && editor.Markdown == "First\n\nSecond", "IME preedit stays local");
        composing.PreeditText = "";
        window.KeyTextInput("日本語");
        check(editor.Markdown == "First日本語\n\nSecond", "Commit composition once");
        editor.Load("hover", "Broken link", folder);
        editor.Edit(0, 10);
        pump();
        int applied = -1;
        editor.Fix += (i, id) => { if (id == "repair") applied = i; };
        editor.Metadata(System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            problems = new[] { new { line = 0, match = "Broken", severity = "warning", message = "Check link",
                fixes = new[] { new { name = "Repair", id = "repair" } } } }
        }));
        check(Avalonia.Automation.AutomationProperties.GetHelpText(Input()) == "Check link", "Accessible diagnostic");
        window.UpdateLayout();
        var hoverPoint = Input().TranslatePoint(new Point(12, 9), window)!.Value;
        window.MouseMove(hoverPoint, RawInputModifiers.None);
        pump();
        var frame = new Avalonia.Threading.DispatcherFrame();
        using (Avalonia.Threading.DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(440)))
            Avalonia.Threading.Dispatcher.UIThread.PushFrame(frame);
        pump();
        window.UpdateLayout();
        var repair = editor.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.Content as string == "Repair");
        check(repair != null && Input().CaretIndex == 10, "Hover shows fixes without moving caret");
        var wordBounds = ((VisualField)Input()).LayoutForNavigation!.HitTestTextRange(0, 6).Single();
        foreach (var x in new[] { wordBounds.Left + 1, wordBounds.Center.X, wordBounds.Right - 1 })
        {
            window.MouseMove(Input().TranslatePoint(new Point(x, wordBounds.Center.Y), window)!.Value, RawInputModifiers.None);
            pump();
            check(repair!.IsAttachedToVisualTree(), "Moving within a word keeps the same diagnostic open");
        }
        // Leave the word briefly, then return before the dismissal timer expires.
        window.MouseMove(Input().TranslatePoint(new Point(wordBounds.Right + 6, 9), window)!.Value, RawInputModifiers.None);
        window.MouseMove(hoverPoint, RawInputModifiers.None);
        var returnFrame = new Avalonia.Threading.DispatcherFrame();
        using (Avalonia.Threading.DispatcherTimer.RunOnce(() => returnFrame.Continue = false, TimeSpan.FromMilliseconds(350)))
            Avalonia.Threading.Dispatcher.UIThread.PushFrame(returnFrame);
        check(repair!.IsAttachedToVisualTree(), "Returning to the word cancels dismissal without rebuilding actions");
        var click = repair!.TranslatePoint(new Point(12, 10), window)!.Value;
        window.MouseMove(click, RawInputModifiers.None);
        window.MouseDown(click, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(click, MouseButton.Left, RawInputModifiers.None);
        pump();
        check(applied == 0, "Hover action targets the hovered diagnostic");
        editor.Load("one", original, folder);
        pump();
        check(editor.Markdown == original && saves.Count == 0, "Rendering must preserve source");
        var heading = editor.GetVisualDescendants().OfType<VisualField>().First();
        window.UpdateLayout();
        var point = heading.TranslatePoint(new Point(18, heading.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        pump();
        check(heading.IsFocused && heading.CaretIndex > 0,
            $"Pointer places a native caret in the heading at {point} (bounds {heading.Bounds}, focus {window.FocusManager?.GetFocusedElement()})");
        check(Input().Text == "Heading", "Edit the heading without its prefix");
        Input().Text = "New";
        check(editor.Markdown == "## New" + tail, "Read in-flight changes without modifying CRLF or raw blocks");
        editor.Edit(1);
        pump();
        check(Input().Text == "Some bold text.", "Rebase later block after shortening heading");
        Input().SelectionStart = 0;
        Input().SelectionEnd = 4;
        editor.Format("italic");
        pump();
        var presenter = Input().GetVisualDescendants().OfType<TextPresenter>().Single();
        var runs = presenter.TextLayout.TextLines.SelectMany(l => l.TextRuns).ToList();
        check(runs.Any(r => r.Properties?.Typeface.Weight == FontWeight.Bold) &&
            runs.Any(r => r.Properties?.Typeface.Style == FontStyle.Italic), "Bold and italic glyphs inside focused editor");
        check(presenter.SelectionEnd == 4 && presenter.SelectionStart == 0, "Selection stays visible while formatting");
        editor.Flush();
        check(saves.SequenceEqual([("one", "## New" + tail.Replace("Some", "*Some*"))]), "Format selection and coalesce saves");
        editor.Load("two", "", folder);
        editor.Edit(0);
        editor.Insert("Hello");
        editor.Format("heading2");
        pump();
        check(editor.Markdown == "## Hello", "Create a heading in an empty topic");
        Input().CaretIndex = 5;
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        pump();
        check(editor.Markdown == "## Hello\n\n", "Enter creates a paragraph");
        editor.Insert("Second");
        check(editor.Markdown == "## Hello\n\nSecond", "Type in the new paragraph");
        editor.Load("three", "untouched", folder);
        editor.Flush();
        check(saves.Count == 1 && editor.Markdown == "untouched", "Discard timers when reloading");
        const string rich = "- First\n- **Next**\n\n> A [link](guide.md) and `code`\n\n| Header | More |\n| --- | --- |\n| A | B |\n\n```cs\nint i;\n```";
        editor.Load("rich", rich, folder);
        pump();
        var fields = editor.GetVisualDescendants().OfType<VisualField>().ToArray();
        check(fields.Select(b => b.Text).SequenceEqual(["First", "Next", "A link and code", "Header", "More", "A", "B", "int i;", ""]),
            "Show only content in nested blocks: " + string.Join(" / ", fields.Select(f => f.Text)));
        window.UpdateLayout();
        var columnHandle = editor.GetVisualDescendants().OfType<Button>().Single(b => b.Name?.StartsWith("TableColumn") == true);
        var columnHover = editor.GetVisualDescendants().OfType<Border>().Single(b => b.Name?.StartsWith("TableHighlight") == true);
        var above = columnHandle.TranslatePoint(new Point(columnHandle.Bounds.Width * .75, 8), window)!.Value;
        window.MouseMove(above.WithY(1), RawInputModifiers.None);
        window.MouseMove(above, RawInputModifiers.None);
        pump();
        check(columnHover.IsVisible && Grid.GetRowSpan(columnHover) == 2 && Grid.GetColumn(columnHover) == 1,
            "Enter column gutter directly from above");
        editor.Edit(1);
        fields[1].Text = "Next!";
        editor.Edit(5);
        fields[5].Text = "Longer";
        editor.Edit(7);
        fields[7].Text = "int x;";
        check(editor.Markdown == rich.Replace("Next", "Next!").Replace("| A |", "| Longer |").Replace("int i;", "int x;"),
            "Edit nested content without damaging its delimiters: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown.Contains("int i;"), "Undo across native controls");
        editor.Format("redo");
        check(editor.Markdown.Contains("int x;"), "Redo across native controls");
        editor.Load("keys", "First\n\nLast", folder);
        editor.Edit(0, 5);
        pump();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        pump();
        editor.Format("bold");
        window.KeyTextInput("Middle");
        pump();
        check(editor.Markdown == "First\n\n**Middle**\n\nLast" && Input().Text == "Middle",
            "Keyboard input into formatted empty paragraph: " + editor.Markdown);
        editor.Format("bold");
        window.KeyTextInput("!");
        check(editor.Markdown == "First\n\n**Middle**!\n\nLast", "Toggle bold off at caret: " + editor.Markdown);
        check(editor.Find(new("Middle", "New", "all", false)) == "1" && editor.Markdown.Contains("**New**!"),
            "Native find and replace respects formatting: " + editor.Markdown);
        editor.Load("notice", "> [!NOTE]\n> Text here.", folder);
        editor.Edit(0);
        pump();
        check(Input().Text == "Text here.", "Hide callout syntax: " + Input().Text);
        Input().Text = "Changed.";
        check(editor.Markdown == "> [!NOTE]\n> Changed.", "Preserve callout marker: " + editor.Markdown);
        editor.Load("space", "Read this", folder);
        editor.Edit(0);
        Input().SelectionStart = 0;
        Input().SelectionEnd = 5;
        editor.Format("bold");
        check(editor.Markdown == "**Read** this", "Keep trailing spaces outside emphasis");
        editor.Load("slash", "path", folder);
        editor.Edit(0, 4);
        window.KeyTextInput("/");
        window.KeyTextInput("file");
        check(editor.Markdown == "path/file", "A slash inside a path stays literal");
        editor.Load("goto", "**Intro** [documentation](ref.md)\nSecond line", folder);
        editor.NavigateLine(1, true);
        check(Input().Text![Input().CaretIndex..] == "Second line", "Navigate a formatted multiline block by displayed line");
        editor.Load("convert", "Left **bold** and [link](doc.md) right", folder);
        editor.NavigateText("right");
        check(Input().SelectedText == "right", "Navigate using displayed offsets after formatting");
        editor.NavigateText("doc.md");
        check(Input().SelectedText == "link", "Navigate by link target");
        editor.NavigateText("bold");
        editor.Format("codeBlock");
        check(editor.Markdown == "Left \n\n```\nbold\n```\n\n and [link](doc.md) right",
            "Convert selected text in place: " + editor.Markdown);
        editor.Load("rect", "| H | I | J |\n| --- | --- | --- |\n| A | B | C |\n| D | E | F |", folder);
        editor.Edit(3);
        pump();
        window.UpdateLayout();
        var cells = editor.GetVisualDescendants().OfType<VisualField>().Take(9).ToArray();
        Point InCell(int i) => cells[i].TranslatePoint(new Point(2, 6), window)!.Value;
        var unchanged = editor.Markdown;
        window.MouseDown(InCell(4), MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(InCell(6), RawInputModifiers.LeftMouseButton);
        window.MouseUp(InCell(6), MouseButton.Left, RawInputModifiers.None);
        check(string.Concat(cells.Select(f => f.SelectedText)) == "ABDE", "Rectangular cell selection");
        editor.Format("deleteCells");
        check(editor.Markdown.EndsWith("|  |  | C |\n|  |  | F |"), "Delete only selected cells: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == unchanged, "Undo rectangular deletion in one step");
        editor.Load("drag", "abcdef\n\nmiddle\n\nghijkl", folder);
        editor.Edit(0);
        pump();
        window.UpdateLayout();
        var drag = editor.GetVisualDescendants().OfType<VisualField>().Take(3).ToArray();
        Point At(int index, int offset)
        {
            var view = drag[index].GetVisualDescendants().OfType<TextPresenter>().Single();
            var rect = view.TextLayout.HitTestTextPosition(offset);
            return view.TranslatePoint(new Point(rect.Left + 1, rect.Center.Y), window)!.Value;
        }
        void Drag(Point from, Point to)
        {
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            pump();
            check(drag.Select(b => b.SelectedText).SequenceEqual(["cdef", "middle", "ghi"]),
                "Cross-paragraph drag: " + string.Join("|", drag.Select(b => b.SelectedText)));
        }
        Drag(At(0, 2), At(2, 3));
        Drag(At(2, 3), At(0, 2));
        editor.Metadata(System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            problems = new[] { new { line = 2, match = "idd", severity = "warning", message = "Check", fixes = Array.Empty<string>() } }
        }));
        check(drag[1].Underlines.Any(u => u.Start == 1 && u.Length == 3), "Highlight exact warning text");
        editor.Metadata(System.Text.Json.JsonSerializer.SerializeToElement(new { problems = Array.Empty<string>() }));
        window.KeyTextInput("X");
        check(editor.Markdown == "abXjkl", "Replace only the selected text across paragraphs: " + editor.Markdown);
        foreach (var tool in new[] { "bold", "italic", "code", "link" })
            editor.SelectionTools[tool] = ("M0,0 L10,0 L10,10 L0,10 Z", tool);
        editor.Load("scroll", "# Review and export\n\n<!-- if: pro -->\n\nBefore delivery\n\n<!-- else -->\n\nOther text\n\n<!-- end if -->\n\n| Pane | Purpose |\n| --- | --- |\n| Index | Organize your topics |\n\n" +
            string.Join("\n\n", Enumerable.Repeat("More content", 40)), folder);
        editor.Edit(1);
        pump();
        window.UpdateLayout();
        drag = editor.GetVisualDescendants().OfType<VisualField>().Take(3).ToArray();
        var topLeft = editor.GetVisualDescendants().OfType<VisualField>().ElementAt(3)
            .GetVisualAncestors().OfType<Border>().First();
        check(topLeft.BorderThickness == new Thickness(1), "Table draws its top and left edge");
        check(drag[1].Cursor != null && drag[1].GetVisualDescendants().OfType<TextPresenter>().Single().Cursor == drag[1].Cursor,
            "The text presenter uses the field's I-beam");
        check(editor.GetVisualDescendants().OfType<Border>().Any(b => b.Name == "ConditionGuide0" && b.Bounds.Height > 80),
            "Condition guide spans both branches");
        check(editor.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
            .Any(b => b.Orientation == Avalonia.Layout.Orientation.Vertical && b.IsEffectivelyVisible && b.Bounds.Width > 0),
            "Long topic shows vertical scrollbar");
        window.MouseDown(At(1, 0), MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(At(1, 6), RawInputModifiers.LeftMouseButton);
        window.MouseUp(At(1, 6), MouseButton.Left, RawInputModifiers.None);
        pump();
        window.UpdateLayout();
        var floating = editor.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Floating_bold");
        check(floating.IsEffectivelyVisible && floating.Bounds.Height == 28, "Selection toolbar follows web sizing");
        var ifButton = editor.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Condition0");
        check(floating.TranslatePoint(default, window)!.Value.X > ifButton.TranslatePoint(new Point(ifButton.Bounds.Width, 0), window)!.Value.X,
            "Floating toolbar keeps the condition label visible");
        var buttonPoint = floating.TranslatePoint(new Point(14, 14), window)!.Value;
        window.MouseDown(buttonPoint, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(buttonPoint, MouseButton.Left, RawInputModifiers.None);
        pump();
        check(editor.Markdown.Contains("**Before** delivery"), "Floating toolbar formats the selection: " + editor.Markdown[..80]);
        window.MouseWheel(At(1, 2), new Vector(0, -.25), RawInputModifiers.None);
        pump();
        var initialScroll = editor.Offset.Y;
        check(initialScroll > 0, "Fractional wheel input over text scrolls the topic");
        window.MouseWheel(At(1, 2), new Vector(0, -1), RawInputModifiers.None);
        pump();
        check(editor.Offset.Y > initialScroll, "Wheel over text scrolls the topic");
        editor.SelectionTools.Clear();
        var tallTable = "Intro\n\n| A | B |\n| --- | --- |\n" +
            string.Join("\n", Enumerable.Range(1, 50).Select(n => $"| Row {n} | Value |")) + "\n\nAfter";
        editor.Load("table-scroll", tallTable, folder);
        editor.Edit(1 + 2 * 25);
        pump();
        window.UpdateLayout();
        var intro = editor.GetVisualDescendants().OfType<VisualField>().First();
        var target = Input();
        editor.Offset += new Vector(0, target.TranslatePoint(default, editor)!.Value.Y - 175);
        pump();
        window.UpdateLayout();
        var originalY = editor.Offset.Y;
        check(originalY > 0, "Test table must extend above the viewport");
        var offsets = new List<double>();
        var focusLines = new List<int>();
        void RecordScroll(object? sender, ScrollChangedEventArgs args) => offsets.Add(editor.Offset.Y);
        editor.ScrollChanged += RecordScroll;
        editor.CursorMoved += focusLines.Add;
        foreach (var action in new[] { "rowAfter", "rowDelete", "columnAfter", "columnDelete", "alignCenter" })
        {
            editor.Format(action);
            pump();
            window.UpdateLayout();
            check(intro.IsAttachedToVisualTree(), "Table edits keep the rest of the topic mounted");
            check(Math.Abs(editor.Offset.Y - originalY) < 1 && offsets.All(y => Math.Abs(y - originalY) < 1),
                $"Table scroll jump on {action}: {originalY} -> {string.Join(", ", offsets)}");
            check(focusLines.All(line => line > 20), "Table edit must not focus the header: " + action);
        }
        var plus = editor.GetVisualDescendants().OfType<Button>().Single(b => b.Name?.StartsWith("TableAddColumn") == true);
        var gutter = editor.GetVisualDescendants().OfType<Button>().Single(b => b.Name?.StartsWith("TableRow") == true);
        var hover = editor.GetVisualDescendants().OfType<Border>().Single(b => b.Name?.StartsWith("TableHighlight") == true);
        var leftEdge = gutter.TranslatePoint(new Point(gutter.Bounds.Width / 2, 0), window)!.Value.WithY(180);
        window.MouseMove(leftEdge.WithX(1), RawInputModifiers.None);
        window.MouseMove(leftEdge, RawInputModifiers.None);
        pump();
        check(hover.IsVisible && Grid.GetColumnSpan(hover) == 2 && Grid.GetRow(hover) > 0 && gutter.Opacity == 1,
            "Enter row gutter directly from the left");
        var edge = plus.TranslatePoint(new Point(plus.Bounds.Width / 2, 0), window)!.Value.WithY(180);
        window.MouseMove(edge, RawInputModifiers.None);
        window.MouseDown(edge, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(edge, MouseButton.Left, RawInputModifiers.None);
        pump();
        window.UpdateLayout();
        check(editor.Markdown.Contains("| A | B |  |"), "Clicking the right edge appends a column");
        check(Math.Abs(editor.Offset.Y - originalY) < 1 && offsets.All(y => Math.Abs(y - originalY) < 1),
            "Column handle keeps the clicked row in view");
        editor.Format("columnDelete");
        editor.ScrollChanged -= RecordScroll;
        editor.CursorMoved -= focusLines.Add;
        editor.Edit(103);
        Input().Text = "Updated";
        check(editor.Markdown.EndsWith("\n\nUpdated"), "Rebase following text after local table changes");
        Console.WriteLine("Passed table viewport and focus checks.");
        foreach (bool vim in new[] { true, false })
        {
            editor.Configure(new EditorOptions(new(" ", true, []), vim, false, [], 400, 16, 760, "", null));
            var topic = string.Join("\n\n", Enumerable.Range(1, 100).Select(n => $"Paragraph {n}"));
            editor.Load("enter", topic, folder);
            pump();
            window.UpdateLayout();
            editor.Edit(85, "Paragraph 86".Length);
            if (vim) editor.Vim("A");
            window.KeyTextInput(" here");
            pump();
            window.UpdateLayout();
            editor.Offset += new Vector(0, Input().TranslatePoint(default, editor)!.Value.Y - 200);
            pump();
            window.UpdateLayout();
            originalY = editor.Offset.Y;
            offsets.Clear();
            editor.ScrollChanged += RecordScroll;
            var firstParagraph = editor.GetVisualDescendants().OfType<VisualField>().First();
            void Enter()
            {
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                pump();
                window.UpdateLayout();
                check(originalY > 0 && Math.Abs(editor.Offset.Y - originalY) < 1 && offsets.All(y => Math.Abs(y - originalY) < 1),
                    $"Enter scroll jump (Vim={vim}): {originalY} -> {string.Join(", ", offsets)}");
            }
            Enter();
            window.KeyTextInput("New paragraph");
            Input().CaretIndex = 3;
            Enter();
            check(editor.Markdown.Contains("Paragraph 86 here\n\nNew\n\n paragraph\n\nParagraph 87"),
                "Split and continue typing in place: " + editor.Markdown.Substring(topic.IndexOf("Paragraph 86"), 60));
            check(firstParagraph.IsAttachedToVisualTree(), "Enter keeps unrelated paragraphs mounted");
            Input().CaretIndex = Input().Text!.Length;
            Enter();
            Enter();
            window.KeyTextInput("Continue");
            check(editor.Markdown.Contains(" paragraph\n\n\n\nContinue\n\nParagraph 87"), "Repeated Enter preserves empty lines");
            if (vim)
            {
                editor.Vim("Esc");
                editor.Vim("o");
                window.KeyTextInput("Below");
                editor.Vim("Esc");
                editor.Vim("O");
                window.KeyTextInput("Above");
                pump();
                check(editor.Markdown.Contains("Continue\n\nAbove\n\nBelow\n\nParagraph 87") &&
                    offsets.All(y => Math.Abs(y - originalY) < 1), "Vim open above and below preserve the viewport");
            }
            editor.ScrollChanged -= RecordScroll;
            editor.Load("enter-list", topic.Replace("Paragraph 86", "- Item"), folder);
            pump();
            editor.Edit(85, 4);
            if (vim) editor.Vim("A");
            pump();
            editor.Offset += new Vector(0, Input().TranslatePoint(default, editor)!.Value.Y - 200);
            pump();
            originalY = editor.Offset.Y;
            offsets.Clear();
            editor.ScrollChanged += RecordScroll;
            Enter();
            window.KeyTextInput("Next");
            check(editor.Markdown.Contains("- Item\n- Next"), "Enter continues a list at the current position");
            editor.ScrollChanged -= RecordScroll;
        }
        Console.WriteLine("Passed Enter viewport checks in Vim insert and regular editing.");
        Image WaitForFigure()
        {
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while (timeout.ElapsedMilliseconds < 5000)
            {
                pump();
                window.UpdateLayout();
                if (editor.GetVisualDescendants().OfType<Image>().FirstOrDefault(i => i.Source != null && i.Bounds.Width > 0) is { } img)
                    return img;
                Thread.Sleep(10);
            }
            throw new InvalidOperationException("Figure did not load");
        }
        var temp = Directory.CreateTempSubdirectory("studio-figure-");
        try
        {
            var project = Textra.Engine.StudioGuide.Create(Path.Combine(temp.FullName, "guide"), "en");
            var manual = project.Load(project.ManualNames().Single());
            const string page = "01-write/index.md";
            var file = manual.FilePath(page);
            var chapter = new Uri(Path.GetDirectoryName(file)! + Path.DirectorySeparatorChar).AbsoluteUri;
            var docs = Directory.GetParent(Path.GetDirectoryName(file)!)!.FullName;
            var body = Textra.Engine.SourceText.Analyze(Textra.Engine.Text.Read(file)).Body;
            editor.SharedFolder = () => project.SharedFolder;
            File.WriteAllText(Path.Combine(project.SharedFolder, "sample.md"), "### A shared heading\n\nOnly the **source** can change this.");
            const string host = "Speling warning error\n\n--8<-- \"sample.md\"\n\nNext paragraph\n\n--8<-- \"practice.md\"";
            editor.Load("lines.md", "repeated\nrepeated", chapter, docs);
            editor.Metadata(System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                problems = new[] { new { line = 1, match = "repeated", severity = "info" } }
            }));
            check(editor.GetVisualDescendants().OfType<VisualField>().First().Underlines is [{ Start: 9, Length: 8 }],
                "Only highlight the reported line of a multiline paragraph");
            editor.Load("host.md", host, chapter, docs);
            editor.Metadata(System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                problems = new[] { new { line = 0, match = "Speling", severity = "info" },
                    new { line = 0, match = "warning", severity = "warning" },
                    new { line = 0, match = "error", severity = "error" } }
            }));
            var marked = editor.GetVisualDescendants().OfType<VisualField>().First();
            check(marked.Underlines.Select(u => u.Severity).SequenceEqual(["info", "warning", "error"]), "Distinct diagnostic styles");
            void ClickSnippet(string prefix)
            {
                pump();
                window.UpdateLayout();
                var button = editor.GetVisualDescendants().OfType<Button>().First(b => b.Name?.StartsWith(prefix) == true);
                var pt = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(pt, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(pt, MouseButton.Left, RawInputModifiers.None);
                pump();
            }
            int Expanded() => editor.GetVisualDescendants().OfType<Border>().Count(b => b.Name?.StartsWith("SnippetPreview") == true && b.IsVisible);
            check(Expanded() == 0, "Snippets start collapsed");
            ClickSnippet("ToggleSnippet" + host.IndexOf("--8<--", StringComparison.Ordinal));
            for (int i = 0; i < 100 && !editor.GetVisualDescendants().OfType<VisualField>().Any(f => f.Text == "A shared heading"); i++)
            {
                Thread.Sleep(10);
                pump();
            }
            window.UpdateLayout();
            var shared = editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.Text == "Only the source can change this.");
            check(Expanded() == 1 && shared.IsReadOnly && !shared.Focusable && shared.Model.At(9).Bold, "Read-only formatted snippet");
            string? opened = null;
            void OpenShared(string name, string target) { if (name == "editShared") opened = target; }
            editor.Command += OpenShared;
            ClickSnippet("Shared");
            editor.Command -= OpenShared;
            check(opened == "sample.md", "Open the shared source while expanded");
            ClickSnippet("ToggleSnippets");
            check(Expanded() == 2 && editor.Markdown == host, "Expand all snippets without modifying the host");
            editor.Load("host2.md", host, chapter, docs);
            check(Expanded() == 2, "Keep all previews on for subsequent topics");
            ClickSnippet("ToggleSnippets");
            check(Expanded() == 0 && editor.Markdown == host, "Collapse without editing the host");
            editor.Metadata(System.Text.Json.JsonSerializer.SerializeToElement(new { problems = Array.Empty<string>() }));
            editor.Load(page, body, chapter, docs);
            var image = WaitForFigure();
            pump();
            window.UpdateLayout();
            check(Math.Abs(image.Bounds.Width - 558) <= 1 && Math.Abs(image.Bounds.Height - 194) <= 1,
                "Guide figure uses the default dimensions: " + image.Bounds);
            var caption = editor.GetVisualDescendants().OfType<VisualField>().Single(b => b.Text == "From the index to the preview");
            var row = caption.GetVisualAncestors().OfType<DockPanel>().First();
            check(Math.Abs(row.TranslatePoint(new Point(row.Bounds.Width / 2, 0), image)!.Value.X - image.Bounds.Width / 2) < 2 &&
                caption.FontStyle == FontStyle.Italic && caption.FontSize < 16, "Centered italic caption");
            window.Width = 430;
            pump();
            window.UpdateLayout();
            check(image.Bounds.Width < 400 && Math.Abs(image.Bounds.Width / image.Bounds.Height - 720d / 250) < .04,
                "Narrow figure preserves the original aspect ratio");
            window.Width = 700;
            pump();
            window.UpdateLayout();
            editor.Load(page, "![Small](../images/workspace.svg \"width=50%\")", chapter, docs);
            image = WaitForFigure();
            check(Math.Abs(image.Bounds.Width + 2 - (editor.Viewport.Width - 60) / 2) <= 1, "Explicit width honored");
            var center = image.TranslatePoint(new Point(image.Bounds.Width / 2, image.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
            pump();
            window.UpdateLayout();
            var figure = image.FindAncestorOfType<Border>()!;
            var resize = editor.GetVisualDescendants().OfType<Border>().Single(x => x.Name?.StartsWith("FigureResize") == true);
            check(figure.IsFocused && resize.IsVisible && !editor.GetVisualDescendants().OfType<VisualField>().Any(x => x.IsFocused),
                "Click selects the image without editing its caption");
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            pump();
            var dialog = window.OwnedWindows.Single();
            dialog.UpdateLayout();
            pump();
            dialog.UpdateLayout();
            var live = dialog.GetVisualDescendants().OfType<FigureViewer>().Single();
            var close = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ViewerClose");
            var liveCenter = live.TranslatePoint(live.ImageBounds.Center, dialog)!.Value;
            check(Math.Abs(liveCenter.Y - dialog.ClientSize.Height / 2) <= 1 &&
                Math.Abs(liveCenter.X - dialog.ClientSize.Width / 2) <= 1 &&
                live.TranslatePoint(live.ImageBounds.BottomRight, dialog)!.Value.Y <= close.TranslatePoint(default, dialog)!.Value.Y,
                "Modal viewer centers the image clear of the toolbar");
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            pump();
            check(!dialog.IsVisible, "Escape closes viewer");
            window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
            pump();
            window.UpdateLayout();
            var viewport = new FigureViewer((Avalonia.Media.Imaging.Bitmap)image.Source!);
            viewport.Measure(new Size(650, 400));
            viewport.Arrange(new Rect(0, 0, 650, 400));
            pump();
            var fitted = viewport.ImageBounds;
            check(Math.Abs(fitted.Center.X - 325) < 1 && Math.Abs(fitted.Center.Y - 200) < 1 &&
                fitted.Width <= 651 && fitted.Height <= 401, "Viewer initially fits and centers the image");
            viewport.Zoom(2, fitted.Center);
            viewport.Pan(new Vector(50, 0));
            check(viewport.ImageBounds.Width > 1000 && viewport.ImageBounds.Center.X > 350, "Zoom and pan");
            var originalSize = viewport.OutputSize;
            viewport.Rotate(1);
            check(viewport.OutputSize.Width == originalSize.Height && viewport.OutputSize.Height == originalSize.Width,
                "Rotation swaps PNG dimensions independently of pan and zoom");
            using (var png = new MemoryStream())
            {
                viewport.WritePng(png, new PixelSize(50, 144));
                png.Position = 0;
                using var result = new Avalonia.Media.Imaging.Bitmap(png);
                check(result.PixelSize == new PixelSize(50, 144), "Export resized PNG");
            }
            var corner = resize.TranslatePoint(new Point(12, 12), image)!.Value;
            check(Math.Abs(corner.X - image.Bounds.Width) < 3 && Math.Abs(corner.Y - image.Bounds.Height) < 3,
                "Grip centers on image corner: " + corner);
            var grab = resize.TranslatePoint(new Point(12, 12), window)!.Value;
            var resizePoint = grab + new Vector((editor.Viewport.Width - 60) / 8, 0);
            window.MouseMove(grab, RawInputModifiers.None);
            window.MouseDown(grab, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(resizePoint, RawInputModifiers.LeftMouseButton);
            pump();
            window.UpdateLayout();
            check(Math.Abs(image.Bounds.Width + 2 - (editor.Viewport.Width - 60) * .75) <= 2,
                "Resize previews a centered 75% image: " + image.Bounds);
            window.MouseUp(resizePoint, MouseButton.Left, RawInputModifiers.None);
            pump();
            check(editor.Markdown == "![Small](../images/workspace.svg \"width=75%\")" && figure.IsFocused,
                "Resize saves width without entering caption: " + editor.Markdown);
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, null);
            pump();
            check(editor.Markdown == "![Small](../images/workspace.svg \"width=50%\")", "Undo restores original width");
            image = WaitForFigure();
            window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
            window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
            pump();
            check(Input().SelectedText == "Small", "F2 on selected image edits caption");
            window.KeyTextInput("Updated");
            check(editor.Markdown == "![Updated](../images/workspace.svg \"width=50%\")", "Caption editing preserves image metadata");
            editor.Load(page, "![Small](../images/workspace.svg)\n\nNext paragraph", chapter, docs);
            image = WaitForFigure();
            center = image.TranslatePoint(new Point(image.Bounds.Width / 2, image.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            pump();
            check(Input().Text == "Next paragraph" && Input().CaretIndex == 0, "Enter leaves selected figure for the next paragraph");

            const string titled = "![Small](../images/workspace.svg 'Work &amp; play')\n\nAfter";
            editor.Load(page, titled, chapter, docs);
            void ResizeTitled(int targetWidth)
            {
                var img = WaitForFigure();
                window.UpdateLayout();
                var point = img.TranslatePoint(new Point(20, 20), window)!.Value;
                window.MouseMove(point, RawInputModifiers.None);
                pump();
                window.UpdateLayout();
                var handle = editor.GetVisualDescendants().OfType<Border>().Single(x => x.Name?.StartsWith("FigureResize") == true);
                check(handle.IsVisible, "Titled image exposes resize handle");
                var start = handle.TranslatePoint(new Point(12, 12), window)!.Value;
                var stop = start + new Vector(((editor.Viewport.Width - 60) * targetWidth / 100 - img.Bounds.Width - 2) / 2, 0);
                window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(stop, RawInputModifiers.LeftMouseButton);
                window.MouseUp(stop, MouseButton.Left, RawInputModifiers.None);
                pump();
            }
            ResizeTitled(60);
            check(editor.Markdown == titled.Replace("play'", "play {width=60%}'"), "Preserve raw title during resize: " + editor.Markdown);
            editor.Load(page, editor.Markdown, chapter, docs);
            image = WaitForFigure();
            check(Math.Abs(image.Bounds.Width + 2 - (editor.Viewport.Width - 60) * .6) <= 2, "Reload titled image width");
            ResizeTitled(40);
            check(editor.Markdown == titled.Replace("play'", "play {width=40%}'"), "Replace existing width exactly once");
            editor.Format("undo");
            check(editor.Markdown == titled.Replace("play'", "play {width=60%}'"), "Undo titled resize");
        }
        finally { temp.Delete(true); }
        var samples = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../test-manual/manuals"));
        if (!Directory.Exists(samples)) samples = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../test-manual/manuals"));
        if (Directory.Exists(samples))
        {
            var count = 0;
            var mutatedBlocks = 0;
            var coveredKinds = new HashSet<string>();
            var shared = Path.Combine(Path.GetDirectoryName(samples)!, "shared");
            var corpusTemp = Directory.CreateTempSubdirectory("studio-corpus-");
            try
            {
                foreach (var path in new[] { samples, shared }.Where(Directory.Exists)
                    .SelectMany(folder => Directory.EnumerateFiles(folder, "*.md", SearchOption.AllDirectories)))
                {
                    var originalFile = File.ReadAllText(path);
                    var parsedSource = Textra.Engine.SourceText.Analyze(originalFile);
                    var body = parsedSource.Body;
                    editor.Load(path, body, folder);
                    pump();
                    check(editor.Markdown == body, "Loading a manual must not rewrite " + path);
                    var snapshot = editor.FieldSnapshot();
                    // Pick one representative field per distinct editable block kind in this topic (plus last non-tail field if distinct).
                    var targets = new List<(int Index, string Kind, bool Tail)>();
                    var seenKinds = new HashSet<string>();
                    foreach (var f in snapshot)
                    {
                        if (f.Tail) continue;
                        var bucket = f.Kind.StartsWith("heading", StringComparison.Ordinal) ? "heading" : f.Kind;
                        if (seenKinds.Add(bucket)) targets.Add((f.Index, f.Kind, false));
                    }
                    var lastReal = snapshot.LastOrDefault(f => !f.Tail);
                    if (!lastReal.Tail && lastReal.Kind != null && targets.All(t => t.Index != lastReal.Index))
                        targets.Add((lastReal.Index, lastReal.Kind, false));
                    if (targets.Count == 0) targets.Add((0, "tail", true));

                    var topicCopy = Path.Combine(corpusTemp.FullName, $"topic-{count}.md");
                    for (int t = 0; t < targets.Count; t++)
                    {
                        var (fieldIdx, kind, isTail) = targets[t];
                        if (t > 0)
                        {
                            editor.Load(path, body, folder);
                            pump();
                        }
                        var (origStart, origEnd) = editor.FieldSpan(fieldIdx);
                        int insertAt = editor.SafeInsertionOffset(fieldIdx);
                        editor.Edit(fieldIdx, insertAt);
                        pump();
                        const string probe = "編集Test";
                        window.KeyTextInput(probe);
                        var edited = editor.Markdown;
                        var appended = isTail && edited.StartsWith(body, StringComparison.Ordinal) && edited.EndsWith(probe, StringComparison.Ordinal)
                            && edited.Length >= body.Length + probe.Length && edited[body.Length..^probe.Length].TrimEnd('\r', '\n') == "";
                        // Every byte outside the mutated field span must remain byte-for-byte untouched.
                        int tailLen = body.Length - origEnd;
                        bool untouchedOutsideField = origStart <= edited.Length && tailLen <= edited.Length - origStart &&
                            edited.AsSpan(0, origStart).SequenceEqual(body.AsSpan(0, origStart)) &&
                            edited.AsSpan(edited.Length - tailLen).SequenceEqual(body.AsSpan(origEnd)) &&
                            edited.AsSpan(origStart, edited.Length - origStart - tailLen).Contains(probe, StringComparison.Ordinal);
                        check(appended || untouchedOutsideField,
                            $"Preserve untouched sample bytes ({kind} #{fieldIdx}) in {path}");
                        editor.Flush();
                        check(saves.Last() == (path, edited), $"Save edited sample ({kind} #{fieldIdx}) {path}");
                        editor.Format("undo");
                        check(editor.Markdown == body, $"Undo must restore exact sample ({kind} #{fieldIdx}) {path}");

                        // Real save/reopen round trip on disposable on-disk copy (preserving YAML frontmatter).
                        var fullSaved = (parsedSource with { Body = edited }).ToString();
                        File.WriteAllText(topicCopy, fullSaved);
                        var diskParsed = Textra.Engine.SourceText.Analyze(File.ReadAllText(topicCopy));
                        check(diskParsed.Header == parsedSource.Header && diskParsed.Body == edited,
                            $"Disk round trip preserved frontmatter and body ({kind} #{fieldIdx}) {path}");
                        editor.Load(topicCopy, diskParsed.Body, folder);
                        pump();
                        editor.NavigateText(probe);
                        pump();
                        check(editor.Markdown == edited && editor.GetVisualDescendants().OfType<VisualField>()
                            .Any(b => b.Text?.Contains(probe) == true),
                            $"Reopen edited sample from disk ({kind} #{fieldIdx}) {path}");
                        mutatedBlocks++;
                        coveredKinds.Add(kind);
                    }
                    count++;
                }
            }
            finally { corpusTemp.Delete(true); }
            var docs = Path.Combine(samples, "guide", "docs");
            var picture = Path.Combine(docs, "images", "ventana.png");
            var baseUri = new Uri(Path.Combine(docs, "chapter") + Path.DirectorySeparatorChar);
            Textra.App.ThumbnailCache.GetOrDecode(picture, 1000);
            editor.Load("chapter/page.md", "![Welcome](../images/ventana.png)", baseUri.AbsoluteUri, docs);
            pump();
            check(WaitForFigure().Bounds.Height <= 320, "Resolve and constrain local figures within the manual");
            Console.WriteLine($"Rendered {count} sample manual topics ({mutatedBlocks} per-block disk round trips across {string.Join(", ", coveredKinds.Order())}) and a local figure.");
        }
        var drawing = Path.Combine(Path.GetTempPath(), $"native-{Guid.NewGuid():N}.excalidraw.svg");
        var source = $"![Sketch]({Path.GetFileName(drawing)})";
        void SaveDrawing(int width) => File.WriteAllText(drawing,
            $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"100\"><!-- payload-type:application/vnd.excalidraw+json --><!--{new string('x', 1_100_000)}--><rect width=\"90\" height=\"50\" fill=\"red\"/></svg>");
        void WaitForWidth(int expected)
        {
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while (timeout.ElapsedMilliseconds < 5000)
            {
                pump();
                if (editor.GetVisualDescendants().OfType<Image>().Any(i => i.Source is Avalonia.Media.Imaging.Bitmap b &&
                    b.PixelSize.Width == expected)) return;
                Thread.Sleep(10);
            }
            check(false, "Timed out waiting for Excalidraw width " + expected);
        }
        try
        {
            SaveDrawing(200);
            editor.Load("drawing.md", source, new Uri(Path.GetTempPath()).AbsoluteUri);
            WaitForWidth(300);
            window.UpdateLayout();
            var sketch = editor.GetVisualDescendants().OfType<Image>().Single(i => i.Source != null);
            check(Math.Abs(sketch.Bounds.Width - 200) <= 1, "Do not enlarge small SVG figures");
            SaveDrawing(400);
            editor.RefreshDrawing(drawing);
            WaitForWidth(600);
            check(editor.Markdown == source, "Refreshing a drawing must preserve the figure reference");
            Console.WriteLine("Passed native Excalidraw preview and live refresh checks.");
        }
        finally { File.Delete(drawing); }
        Console.WriteLine("Passed native visual editing checks.");
        window.Close();
    }
}
