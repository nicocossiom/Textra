using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Textra.App;

internal static class NativeParityChecks
{
    internal static void Run(Action<bool, string> check, Action pump)
    {
        var editor = new NativeVisualEditor();
        var window = new Window { Content = editor, Width = 860, Height = 680 };
        window.Show();
        var options = new EditorOptions(new(" ", true, [new("tw", "tab.close")]), true, false, [], 400, 16, 760, "", null);
        editor.Configure(options);
        const string doc = "# Título\n\nUno dos tres.\n\nCuatro cinco seis.\n\nSiete (ocho nueve) diez.\n";
        void Load(string text = doc)
        {
            editor.Load("page.md", text, "file:///C:/manual/");
            editor.Edit(0);
            pump();
        }
        void Keys(string keys) { foreach (var c in keys) editor.Vim(c.ToString()); }
        void Verify(string keys, string expected)
        {
            Load();
            Keys(keys);
            check(editor.Markdown == expected, $"Vim {keys}: {editor.Markdown}");
        }
        Load();
        var blinkFrame = new Avalonia.Threading.DispatcherFrame();
        using (Avalonia.Threading.DispatcherTimer.RunOnce(() => blinkFrame.Continue = false, TimeSpan.FromMilliseconds(1150)))
            Avalonia.Threading.Dispatcher.UIThread.PushFrame(blinkFrame);
        check(editor.VimCursorHidden, "Idle Vim cursor blinks");
        Keys("l");
        check(!editor.VimCursorHidden, "Vim motion immediately restores a solid cursor");
        editor.Configure(options with { VimCursorBlink = false });
        var solidFrame = new Avalonia.Threading.DispatcherFrame();
        using (Avalonia.Threading.DispatcherTimer.RunOnce(() => solidFrame.Continue = false, TimeSpan.FromMilliseconds(1150)))
            Avalonia.Threading.Dispatcher.UIThread.PushFrame(solidFrame);
        check(!editor.VimCursorHidden, "Disabled blink keeps idle cursor solid");
        editor.Configure(options);
        Verify("dd", doc[10..]);
        Verify("ddu", doc);
        Verify("jdw", doc.Replace("Uno dos", "dos"));
        Verify("j2dw", doc.Replace("Uno dos ", ""));
        Verify("jeD", doc.Replace("Uno dos tres.", "Un"));
        Verify("j$x", doc.Replace("tres.", "tres"));
        Verify("j$b0de", doc.Replace("Uno dos", " dos"));
        Verify("jjdtc", doc.Replace("Cuatro cinco", "cinco"));
        Verify("jjfi;D", doc.Replace("Cuatro cinco seis.", "Cuatro cinco se"));
        Verify("jjjwwdi(", doc.Replace("(ocho nueve)", "()"));
        Verify("jyyp", doc.Replace("Uno dos tres.\n", "Uno dos tres.\n\nUno dos tres.\n"));
        Verify("jddp", "# Título\n\nCuatro cinco seis.\n\nUno dos tres.\n\nSiete (ocho nueve) diez.\n");
        Verify("jywjP", doc.Replace("Cuatro", "Uno Cuatro"));
        Load("**Bold** here\n\nnext");
        Keys("veyjP");
        check(editor.Markdown == "**Bold** here\n\n**Bold**next", "Vim yank preserves inline marks: " + editor.Markdown);
        Load("abc");
        window.Clipboard!.SetTextAsync("outside").GetAwaiter().GetResult();
        window.KeyPress(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
        window.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
        pump();
        check(editor.Markdown == "aoutsidebc", "Vim p reads a newer clipboard: " + editor.Markdown);
        Verify("jrX", doc.Replace("Uno", "Xno"));
        Verify("jJ", doc.Replace("tres.\n\nCuatro", "tres. Cuatro"));
        Verify("jdG", "# Título\n");
        Verify("GD", "# Título\n\nUno dos tres.\n\nCuatro cinco seis.\n");
        Verify("jved", doc.Replace("Uno dos", " dos"));
        Load("abcdef\n\nghijkl");
        Keys("llvjd");
        check(editor.Markdown == "abjkl", "Vim characterwise cross-paragraph delete: " + editor.Markdown);
        Load("abcdef\n\nghijkl");
        Keys("jllvkd");
        check(editor.Markdown == "abjkl", "Vim reverse cross-paragraph delete: " + editor.Markdown);
        Load(string.Concat(Enumerable.Repeat("word ", 80)) + "\n\nNext");
        window.UpdateLayout();
        Keys("vj");
        var wrapped = editor.GetVisualDescendants().OfType<VisualField>().First();
        check(wrapped.SelectedText.Length > 5 && wrapped.SelectedText.Length < wrapped.Model.Text.Length,
            "Vim j must select one wrapped row: " + wrapped.SelectedText.Length);
        Keys("k");
        check(wrapped.SelectedText.Length == 1, "Vim k returns to the anchor");
        editor.Vim("Esc");
        check(wrapped.SelectedText.Length == 0, "Escape clears the selection");
        Verify("jVjd", "# Título\n\nSiete (ocho nueve) diez.\n");
        Verify("jv$U", doc.Replace("Uno dos tres.", "UNO DOS TRES."));
        Load();
        Keys("jciw");
        check(editor.VimMode == "insert", "ciw enters insert");
        window.KeyTextInput("One");
        editor.Vim("Esc");
        check(editor.Markdown == doc.Replace("Uno", "One"), "Vim insert text: " + editor.Markdown);
        editor.Ex(":3");
        editor.Ex(":s/o/0/g");
        check(editor.Markdown.Contains("Cuatr0 cinc0"), "Vim substitution");
        editor.Vim("u");
        editor.Ex("/nueve");
        var focused = editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused);
        check(focused.Text![focused.CaretIndex..].StartsWith("nueve"), "Vim search");
        string action = "";
        editor.Shortcut += name => action = name;
        Keys(" tw");
        check(action == "tab.close", "Vim leader");
        Load("Title\n\n```cs\nuno\ndos\ntres\n```\n");
        Keys("jjdd");
        check(editor.Markdown.Contains("uno\ntres"), "Vim code line delete: " + editor.Markdown);
        Keys("kJ");
        check(editor.Markdown.Contains("uno tres"), "Vim join code lines: " + editor.Markdown);
        Load("~~~cs\r\nfirst\r\nlast\r\n~~~\r\n\r\nAfter");
        Keys("o");
        window.KeyTextInput("~~~");
        editor.Vim("Esc");
        check(editor.Markdown == "~~~~cs\r\nfirst\r\n~~~\r\nlast\r\n~~~~\r\n\r\nAfter", "Vim open line stays within protected fences: " + editor.Markdown);
        Load("Before\n\n![Caption](photo.png)\n\nAfter");
        Keys("j0v$");
        check(editor.GetVisualDescendants().OfType<VisualField>().Single(b => b.IsFocused).SelectedText == "Caption",
            "Vim navigation and visual selection reach figure captions");
        Keys("c");
        window.KeyTextInput("Edited");
        editor.Vim("Esc");
        check(editor.Markdown == "Before\n\n![Edited](photo.png)\n\nAfter", "Vim replaces only the caption: " + editor.Markdown);
        Load("- uno\n- dos\n");
        Keys("j>>");
        check(editor.Markdown == "- uno\n  - dos\n", "Vim indent: " + editor.Markdown);
        Keys("<<");
        check(editor.Markdown == "- uno\n- dos\n", "Vim outdent: " + editor.Markdown);
        Load("- uno\n- dos\n");
        Keys("o");
        window.KeyTextInput("medio");
        editor.Vim("Esc");
        check(editor.Markdown == "- uno\n- medio\n- dos\n", "Vim open list item: " + editor.Markdown);
        Load("abc def ghi\n");
        Keys("vllUw.");
        check(editor.Markdown == "ABC DEF ghi\n", "Repeat visual uppercase: " + editor.Markdown);
        Load("abc def ghi\n");
        Keys("vllc");
        window.KeyTextInput("X");
        editor.Vim("Esc");
        Keys("w.");
        check(editor.Markdown == "X X ghi\n", "Repeat visual change: " + editor.Markdown);
        Load("abc\n\ndef\n\nghi\n");
        Keys("Vd.");
        check(editor.Markdown == "ghi\n", "Repeat line delete: " + editor.Markdown);
        Load();
        editor.Ex(@":%s/(\w+) (\w+)/\2 \1/");
        check(editor.Markdown == doc.Replace("Uno dos", "dos Uno").Replace("Cuatro cinco", "cinco Cuatro")
            .Replace("ocho nueve", "nueve ocho"), "Vim regex replace: " + editor.Markdown);
        editor.Vim("u");
        check(editor.Markdown == doc, "Undo substitution");
        editor.Ex("/cinco|seis");
        check(editor.GetVisualDescendants().OfType<VisualField>().Sum(b => b.Matches.Count) == 2, "Vim search decorations");
        editor.Ex(":noh");
        check(editor.GetVisualDescendants().OfType<VisualField>().All(b => b.Matches.Count == 0), "Clear Vim highlights");
        editor.Configure(options with { Vim = false });
        Load("Before\n\n![Caption](photo.png)\n\nAfter");
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        check(editor.GetVisualDescendants().OfType<VisualField>().Single(b => b.IsFocused).Text == "Caption",
            "Down arrow enters a figure caption");
        Load("```csharp\r\n```\r\n\r\nNext");
        var emptyCode = editor.GetVisualDescendants().OfType<VisualField>().First();
        emptyCode.Text = "var x = 1;";
        check(editor.Markdown == "```csharp\r\nvar x = 1;\r\n```\r\n\r\nNext", "Preserve closing fence in empty code blocks");
        emptyCode.Model.Colors = [new(0, 3, Avalonia.Media.Brushes.Blue)];
        emptyCode.CaretIndex = emptyCode.Text.Length;
        window.KeyTextInput(" ");
        check(emptyCode.Model.Colors is [{ Start: 0, Length: 3 }], "Typing keeps syntax colors visible");
        emptyCode.Text = "first\r\n```\r\nlast";
        var next = editor.GetVisualDescendants().OfType<VisualField>().Single(b => b.Text == "Next");
        next.Text = "After";
        check(editor.Markdown == "````csharp\r\nfirst\r\n```\r\nlast\r\n````\r\n\r\nAfter",
            "A literal fence must not close the block or corrupt following offsets: " + editor.Markdown);
        Load(editor.Markdown);
        var body = editor.GetVisualDescendants().OfType<VisualField>().First();
        check(body.Text == "first\r\n```\r\nlast", "Literal fence survives reparse");
        body.SelectAll();
        window.KeyTextInput("x");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyTextInput("y");
        check(editor.Markdown.ReplaceLineEndings("\n") == "````csharp\nx\ny\n````\n\nAfter",
            "Replacing the entire body preserves the closing fence: " + editor.Markdown);
        var language = editor.GetVisualDescendants().OfType<AutoCompleteBox>().Single(b => b.Name == "CodeLanguage");
        var toggle = editor.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CodeLanguages");
        window.UpdateLayout();
        var arrow = toggle.TranslatePoint(new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2), language);
        check(arrow is { } center && new Rect(language.Bounds.Size).Contains(center),
            "Language chevron stays inside the searchable field");
        var point = toggle.TranslatePoint(new Avalonia.Point(8, 8), window)!.Value;
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        pump();
        check(language.IsDropDownOpen, "Open code languages with the chevron");
        var search = language.GetVisualDescendants().OfType<TextBox>().First();
        search.Focus();
        search.SelectAll();
        window.KeyTextInput("pyth");
        pump();
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        pump();
        check(editor.Markdown.StartsWith("````python\r\n"), "Search and choose language by keyboard: " + editor.Markdown);
        var intact = editor.Markdown;
        editor.Insert("~~~cs\nunclosed", false);
        check(editor.Markdown == intact, "Reject structural changes that would leave a code block open");
        Load("    first\r\n    second\r\n\r\nAfter");
        var indentCode = editor.GetVisualDescendants().OfType<VisualField>().First();
        check(indentCode.Text == "first\r\nsecond", "Indented code hides whitespace prefix: " + indentCode.Text);
        indentCode.Text = "one\r\ntwo\r\nthree";
        check(editor.Markdown == "    one\r\n    two\r\n    three\r\n\r\nAfter", "Indented edits preserve following prose: " + editor.Markdown);
        Load("~~~cs\nexample\n\nNext");
        check(editor.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text?.Contains("Next") == true),
            "An unclosed fence must not hide trailing text");
        var (image, error) = NativeVisualEditor.DiagramImage("flowchart LR\n A --> B").GetAwaiter().GetResult();
        check(error == null && image is { PixelSize.Width: > 50 }, "Native Mermaid raster: " + error);
        image?.Dispose();
        var (bad, message) = NativeVisualEditor.DiagramImage("??? not a chart").GetAwaiter().GetResult();
        check(bad == null && message?.Length > 0, "Invalid Mermaid gives diagnostic");
        Load("```mermaid Flow\nflowchart LR\n A --> B\n```\n");
        var code = editor.GetVisualDescendants().OfType<VisualField>().First();
        check(code.Text == "flowchart LR\n A --> B", "Mermaid editing hides fences");
        var diagramCaption = editor.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "Flow");
        diagramCaption.Text = "Updated flow";
        check(editor.Markdown.StartsWith("```mermaid Updated flow\n"), "Save Mermaid caption before focus changes");
        code.Text += "\n B --> C";
        check(editor.Markdown.EndsWith(" B --> C\n```\n"), "Edit diagram body");
        check(!editor.PasteTable("one\ttwo") && !editor.PasteTable("x\ty\none"), "Do not turn arbitrary tabs into a table");
        Load("First\n\n<!-- untouched -->\n\nSecond");
        editor.Insert("Inserted", false);
        check(editor.Markdown == "First\n\nInserted\n\n<!-- untouched -->\n\nSecond", "Insert before read-only block: " + editor.Markdown);
        Load("First\n\nSecond");
        editor.WrapCondition("<!-- if: pro -->");
        check(editor.Markdown.Contains("<!-- if: pro -->\n\nFirst\n\n<!-- end if -->"), "Wrap condition: " + editor.Markdown);
        editor.ReplaceCondition(0, "<!-- if: test -->");
        editor.AddElse(0);
        check(editor.Markdown.Contains("<!-- if: test -->") && editor.Markdown.Contains("<!-- else -->"), "Edit conditional branch: " + editor.Markdown);
        editor.ReplaceCondition(0, null);
        check(!editor.Markdown.Contains("<!--"), "Unwrap condition");
        Load("Hello {{product}}.");
        var title = editor.GetVisualDescendants().OfType<VisualField>().First();
        check(title.Text == "Hello ‹product›.", "Show variable badge: " + title.Text);
        editor.Ex(":%s/product/item/g");
        check(editor.Markdown == "Hello {{product}}.", "Vim substitutions preserve variable tokens");
        check(editor.Find(new("product", "item", "all", true)) == "0" && editor.Markdown == "Hello {{product}}.",
            "Find and replace preserves variable tokens");
        title.CaretIndex = title.Text!.Length;
        window.KeyTextInput(" End");
        check(editor.Markdown == "Hello {{product}}. End", "Keep variable token: " + editor.Markdown);
        Load("| A | B |\n| --- | --- |\n| a | b |\n");
        editor.Edit(2);
        editor.Format("rowAfter");
        window.KeyTextInput("New");
        check(editor.Markdown.Contains("| New |  |"), "Type in inserted table row: " + editor.Markdown);
        editor.Format("alignCenter");
        check(editor.Markdown.Contains(":---:"), "Table alignment");
        editor.Format("columnAfter");
        check(editor.Markdown.Contains("| A |  | B |"), "Insert column: " + editor.Markdown);
        editor.Format("columnDelete");
        check(editor.Markdown.Contains("| A | B |"), "Delete column");
        editor.Edit(2);
        editor.PasteTable("x\ty\n1\t2");
        check(editor.Markdown.Contains("| x | y |\n| 1 | 2 |"), "Spreadsheet paste: " + editor.Markdown);
        Load("![Start](a.png \"width=50%\")");
        var caption = editor.GetVisualDescendants().OfType<VisualField>().First();
        caption.Text = "Welcome";
        check(editor.Markdown == "![Welcome](a.png \"width=50%\")", "Caption preserves width and URL");
        Load("");
        editor.Format("flowchart");
        check(editor.Markdown.Contains("flowchart LR") && !editor.Markdown.Contains("tpl."), "Localized Mermaid template");
        Load("First\n\nSecond");
        window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
        window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
        editor.Format("bold");
        check(editor.Markdown == "**First**\n\n**Second**", "Multi-block formatting: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == "First\n\nSecond", "Undo multi-block formatting");
        check(NativeMermaid.Suggestions("flowchart LR\n A --", 18).Options.Contains("-->"), "Mermaid arrow completion");
        Load("# Título {#titulo}\n\nPrimer párrafo con C:\\Textra.\n\n> [!DETAILS]- Pasos avanzados\n> Primer paso.\n\n<!-- if: pda -->el botón táctil<!-- end if --> y nada más\n\n- <!-- if: pda -->dos<!-- end if -->\n");
        var before = editor.Markdown;
        check(editor.GetVisualDescendants().OfType<VisualField>().First().Text == "Título", "Hide heading anchors");
        foreach (var part in new[] { "párrafo", "Pasos avanzados", "botón táctil", "dos" })
        {
            var target = editor.GetVisualDescendants().OfType<VisualField>().Single(f => part == "dos" ? f.Model.Text.Contains("◆dos") : f.Model.Text.Contains(part));
            target.Focus();
            target.CaretIndex = target.Model.Text.IndexOf(part, StringComparison.Ordinal) + part.Length;
            window.KeyTextInput(" más");
            before = part == "dos" ? before.Replace("dos<", "dos más<") : before.Replace(part, part + " más");
            check(editor.Markdown == before, $"Edit '{part}' in place: " + editor.Markdown);
        }

        // --- Priority 1: Mixed-block & nested list/quote boundary editing, anchors, protected directives & selections ---
        Load("- Parent\n  - Child 1\n  - Child 2");
        editor.Edit(1, "Child 1".Length);
        pump();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyTextInput("Inserted");
        pump();
        check(editor.Markdown == "- Parent\n  - Child 1\n  - Inserted\n  - Child 2",
            "Enter inside nested list preserves indentation: " + editor.Markdown);
        editor.Format("undo");
        editor.Format("undo");
        check(editor.Markdown == "- Parent\n  - Child 1\n  - Child 2", "Undo nested list Enter");

        // Backspace at start of nested list item outdents first, then joins with parent.
        editor.Edit(1, 0);
        pump();
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        pump();
        check(editor.Markdown == "- Parent\n- Child 1\n  - Child 2", "Backspace on nested item outdents first: " + editor.Markdown);
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        pump();
        check(editor.Markdown == "- ParentChild 1\n  - Child 2", "Second Backspace joins sibling list items: " + editor.Markdown);
        editor.Format("undo");
        editor.Format("undo");
        check(editor.Markdown == "- Parent\n  - Child 1\n  - Child 2", "Undo nested list Backspace sequence");

        // Numbered list Tab / Shift+Tab uses 3-space CommonMark nesting (and normalizes nested start to 1.).
        Load("1. First\n2. Second");
        editor.Edit(1, 0);
        pump();
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
        pump();
        check(editor.Markdown == "1. First\n   1. Second", "Tab nests numbered list item by 3 spaces: " + editor.Markdown);
        window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, "\t");
        pump();
        check(editor.Markdown == "1. First\n1. Second", "Shift+Tab restores numbered list item: " + editor.Markdown);

        // Mixed list boundary & nested/multi-paragraph quote boundaries.
        Load("- Bullet\n\n1. **Numbered**");
        editor.Edit(0, "Bullet".Length);
        pump();
        window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        pump();
        check(editor.Markdown == "- Bullet**Numbered**", "Delete joins mixed list boundary keeping inline marks: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == "- Bullet\n\n1. **Numbered**", "Undo mixed list join");

        Load("> First\n>\n> Second");
        editor.Edit(1, 0);
        pump();
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        pump();
        check(editor.Markdown == "> FirstSecond", "Backspace joins multi-paragraph quote: " + editor.Markdown);

        Load("> > Nested");
        editor.Edit(0, 0);
        pump();
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        pump();
        check(editor.Markdown == "> Nested", "Backspace peels one nested quote layer: " + editor.Markdown);
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        pump();
        check(editor.Markdown == "Nested", "Second Backspace unwraps outer quote: " + editor.Markdown);

        // Heading anchor preservation on Enter and boundary join.
        Load("## Title {#my-anchor}\n\nNext");
        editor.Edit(0, "Title".Length);
        pump();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyTextInput("Below");
        pump();
        check(editor.Markdown == "## Title {#my-anchor}\n\nBelow\n\nNext", "Enter preserves heading anchor: " + editor.Markdown);
        Load("## Title {#my-anchor}\n\nNext");
        editor.Edit(0, "Title".Length);
        pump();
        window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        pump();
        check(editor.Markdown == "## TitleNext {#my-anchor}", "Delete join preserves heading anchor: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == "## Title {#my-anchor}\n\nNext", "Undo heading anchor join");

        // Cross-block selection across protected directives, anchors, snippets, tables, figures, and code fences.
        const string protectedDoc = "Start\n\n<!-- if: pro -->\n\nInside\n\n<!-- end if -->\n\n<a id=\"a1\"></a>\n\n--8<-- \"shared.md\"\n\nEnd";
        Load(protectedDoc);
        editor.Edit(0, 0);
        pump();
        window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
        window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null);
        window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null);
        pump();
        window.KeyTextInput("X");
        pump();
        check(editor.Markdown.Contains("<!-- if: pro -->") && editor.Markdown.Contains("<!-- end if -->") &&
            editor.Markdown.Contains("<a id=\"a1\"></a>") && editor.Markdown.Contains("--8<-- \"shared.md\""),
            "Cross-block selection replacement protects directives, anchors and snippets: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == protectedDoc, "Single-step undo restores protected cross-block replacement");

        // --- Priority 2: Diagnostics Alt+Enter, Vim K, keyboard navigation, Escape dismissal & project dictionary ---
        Load("Broken link here");
        editor.Edit(0, 2);
        pump();
        int appliedDiag = -1;
        string? appliedFix = null;
        editor.Fix += (idx, id) => { appliedDiag = idx; appliedFix = id; };
        editor.Metadata(System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            problems = new[]
            {
                new
                {
                    line = 0, match = "Broken", severity = "warning", message = "Broken link",
                    fixes = new[] { new { id = "first", name = "First fix" }, new { id = "second", name = "Second fix" } }
                }
            }
        }));
        window.UpdateLayout();
        window.KeyPress(Key.Enter, RawInputModifiers.Alt, PhysicalKey.Enter, null);
        pump();
        check(editor.IsDiagnosticOpen && editor.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "DiagnosticFix0" && b.IsFocused),
            "Alt+Enter opens DiagnosticCard and focuses first fix");
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        pump();
        check(editor.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "DiagnosticFix1" && b.IsFocused),
            "ArrowDown cycles diagnostic fixes");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        pump();
        check(!editor.IsDiagnosticOpen && editor.GetVisualDescendants().OfType<VisualField>().First().IsFocused,
            "Escape dismisses DiagnosticCard and restores editor focus");
        window.KeyPress(Key.Enter, RawInputModifiers.Alt, PhysicalKey.Enter, null);
        pump();
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        pump();
        check(!editor.IsDiagnosticOpen && appliedDiag == 0 && appliedFix == "second",
            "Keyboard Enter applies selected diagnostic fix");

        // Vim K opens DiagnosticCard and Escape dismisses while remaining in normal mode.
        editor.Configure(options with { Vim = true });
        editor.Edit(0, 2);
        pump();
        editor.Vim("K");
        pump();
        check(editor.IsDiagnosticOpen, "Vim K opens DiagnosticCard");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        pump();
        check(!editor.IsDiagnosticOpen && editor.VimMode == "normal", "Escape dismisses Vim K DiagnosticCard keeping normal mode");
        editor.Configure(options with { Vim = false });
        editor.Metadata(System.Text.Json.JsonSerializer.SerializeToElement(new { problems = Array.Empty<object>() }));

        // --- Priority 3: Dead keys, IME guard & UI Automation peers ---
        Load("**Hola**");
        editor.Edit(0, 4);
        pump();
        window.KeyPress(Key.DeadCharProcessed, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyTextInput("á");
        pump();
        check(editor.Markdown == "**Holaá**", "Dead key accent preserves inline bold mark: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == "**Hola**", "Undo dead key input");

        // UIA peers on editor, merged table cells (header + span names), callout, code language & virtualized fields.
        Load("| Col1 | Col2 | Col3 |\n| --- | --- | --- |\n| Span | < | R1C3 |\n| ^ | R2C2 | R2C3 |");
        pump();
        window.UpdateLayout();
        var editorPeer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(editor);
        check(!string.IsNullOrEmpty(editorPeer.GetName()), "NativeVisualEditor exposes accessible UIA name");
        var mergedField = editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.Text == "Span");
        var mergedPeer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(mergedField);
        var mergedName = mergedPeer.GetName() ?? "";
        check(mergedPeer.GetAutomationControlType() == Avalonia.Automation.Peers.AutomationControlType.Edit &&
            mergedName.Contains("Col1") && (mergedName.Contains("2 rows") || mergedName.Contains("2 filas")),
            "Merged table cell UIA peer exposes header and span info: " + mergedName);

        // --- Priority 4: Merged table navigation/selection, inline link editor, rich HTML paste, Vim visual ops, slash menu & blame ---
        // Merged table column-preserving Down navigation & expanded rectangular selection.
        Load("| H1 | H2 | H3 |\n| --- | --- | --- |\n| A1 | B1 | C1 |\n| Wide | < | C2 |\n| A3 | B3 | C3 |");
        editor.Edit(4); // B1 (row 1, col 1)
        pump();
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        pump();
        check(editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused).Text == "Wide",
            "Down enters horizontally merged cell");
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        pump();
        check(editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused).Text == "B3",
            "Down after horizontal merge preserves original target column: " +
            editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused).Text);

        // mergeLeft into an already-merged < cell appends to the left owner without corrupting <.
        editor.Edit(7); // C2 (row 2, col 2, right of Wide | <)
        pump();
        editor.Format("mergeLeft");
        pump();
        check(editor.Markdown.Contains("| Wide C2 | < | < |"), "mergeLeft into already-merged cell preserves < markers: " + editor.Markdown);

        // Inline link editing & removal via Flyout popup.
        Load("Read [old guide](old.md) today.");
        editor.Edit(0, 7);
        pump();
        var linkField = editor.GetVisualDescendants().OfType<VisualField>().First();
        var span = linkField.Model.LinkSpanAt(7);
        check(span is { Url: "old.md" } && linkField.Model.Text[span.Value.Start..span.Value.End] == "old guide",
            "LinkSpanAt locates full link range");
        editor.Format("link");
        pump();
        var linkPopupRoot = ((Avalonia.Controls.Primitives.PopupRoot?)Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(window)?.GetVisualDescendants().FirstOrDefault())
            ?? TopLevel.GetTopLevel(editor)?.GetVisualDescendants().FirstOrDefault() as Avalonia.Controls.Primitives.PopupRoot;
        var linkTextBox = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBox>().FirstOrDefault(t => t.Name == "LinkText")
            ?? (window.FocusManager?.GetFocusedElement() as Control)?.FindAncestorOfType<StackPanel>(true)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "LinkText");
        var linkUrlBox = (window.FocusManager?.GetFocusedElement() as Control)?.FindAncestorOfType<StackPanel>(true)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "LinkUrl");
        check(linkTextBox != null && linkUrlBox != null && linkTextBox.Text == "old guide" && linkUrlBox.Text == "old.md",
            "Inline link editor opens populated with existing link text and destination");
        linkTextBox!.Text = "new guide";
        linkUrlBox!.Text = "new.md";
        var applyLinkBtn = linkUrlBox.FindAncestorOfType<StackPanel>(true)!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "LinkApply");
        applyLinkBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        pump();
        check(editor.Markdown == "Read [new guide](new.md) today.", "Inline link editor updates link text and URL: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == "Read [old guide](old.md) today.", "Undo inline link edit");

        // Slash menu Escape closes cleanly without leaving "/" in Markdown.
        Load("");
        editor.Edit(0, 0);
        pump();
        window.KeyTextInput("/");
        pump();
        var slashInput = window.FocusManager?.GetFocusedElement() as TextBox;
        check(slashInput?.Name == "NativeSlash", "Typing / in empty paragraph opens NativeSlash popup");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        pump();
        check(editor.Markdown == "", "Escape in slash menu leaves Markdown clean without '/': " + editor.Markdown);

        // Rich HTML paste (CF_HTML fragment with marks, link, list, table).
        Load("Intro: end");
        editor.Edit(0, 7);
        pump();
        check(editor.PasteHtml("<!--StartFragment-->See <strong>bold</strong>, <em>italic</em>, <code>code</code> and <a href=\"doc.md\">link</a> <!--EndFragment-->"),
            "PasteHtml converts inline rich HTML");
        check(editor.Markdown == "Intro: See **bold**, *italic*, `code` and [link](doc.md)end",
            "Rich inline HTML paste output: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == "Intro: end", "Undo rich inline HTML paste");

        Load("");
        editor.Edit(0, 0);
        pump();
        check(editor.PasteHtml("<table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2</td></tr></table>"),
            "PasteHtml converts HTML table");
        check(editor.Markdown.Contains("| A | B |") && editor.Markdown.Contains("| 1 | 2 |"),
            "Rich HTML table paste output: " + editor.Markdown);

        // Vim visual mode parity: r<char>, J, p/P replace-selection.
        editor.Configure(options with { Vim = true });
        Load("abcdef");
        Keys("llvllrX");
        check(editor.Markdown == "abXXXf", "Vim visual r<char>: " + editor.Markdown);
        editor.Vim("u");
        check(editor.Markdown == "abcdef", "Undo Vim visual r<char>");
        Load("First line\n\nSecond line\n\nThird line");
        Keys("VjJ");
        check(editor.Markdown == "First line Second line\n\nThird line", "Vim visual J joins selected blocks: " + editor.Markdown);
        Load("alpha beta");
        Keys("yw"); // yank "alpha "
        Keys("wvllp"); // replace "bet" with "alpha "
        check(editor.Markdown == "alpha alpha a", "Vim visual p replaces selection: " + editor.Markdown);
        editor.Configure(options with { Vim = false });

        // Callout DETAILS default fold marker & empty-paragraph hint.
        Load("");
        editor.Edit(0, 0);
        pump();
        check(!string.IsNullOrEmpty(editor.GetVisualDescendants().OfType<VisualField>().First().EmptyHint),
            "Empty paragraph exposes slash hint");
        editor.Format("details");
        check(editor.Markdown.StartsWith("> [!DETAILS]- ", StringComparison.Ordinal),
            "DETAILS admonition includes default closed fold marker: " + editor.Markdown);

        // Mermaid zoom button & Git blame uncommitted marking.
        Load("```mermaid Flow\nflowchart LR\n A --> B\n```\n");
        pump();
        check(editor.GetVisualDescendants().OfType<Button>().Any(b => b.Name?.StartsWith("ZoomDiagram") == true),
            "Mermaid diagram exposes zoom button");

        Load("Line one\n\nLine two");
        editor.Edit(0, 0);
        pump();
        editor.Blame(System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            lines = new[] { 0, -1, 0 },
            commits = new[] { new { id = "abc1234567", @short = "abc1234", author = "Ada", when = "2d ago", date = "2026-12-26", summary = "Init", message = "Initial commit details", uncommitted = false } }
        }));
        pump();
        window.UpdateLayout();
        var blameBtn = editor.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NativeBlame");
        check(blameBtn.Content?.ToString()?.Contains("Ada") == true, "Blame shows commit author initially");
        // Inline blame hover card shows commit details and invokes actions.
        var blameActions = new List<(string Name, string Target)>();
        editor.Command += (name, target) => blameActions.Add((name, target));
        var blamePt = blameBtn.TranslatePoint(new Point(8, 8), window)!.Value;
        window.MouseMove(blamePt, RawInputModifiers.None);
        pump();
        var blameFrame = new Avalonia.Threading.DispatcherFrame();
        using (Avalonia.Threading.DispatcherTimer.RunOnce(() => blameFrame.Continue = false, TimeSpan.FromMilliseconds(380)))
            Avalonia.Threading.Dispatcher.UIThread.PushFrame(blameFrame);
        pump();
        window.UpdateLayout();
        check(editor.IsBlameCardOpen, "Hovering inline blame opens BlameCard");
        var blameHistoryBtn = editor.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.Name == "BlameTopicHistory");
        check(blameHistoryBtn != null && editor.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "BlameShowCommit") &&
            editor.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "BlameHide"),
            "BlameCard exposes Show commit, Topic history and Hide blame actions");
        blameHistoryBtn!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        pump();
        check(!editor.IsBlameCardOpen && blameActions.Any(a => a.Name == "topicHistory"),
            "Clicking BlameCard action dispatches command and hides card");
        editor.Edit(0, 0);
        window.KeyTextInput("Edited ");
        pump();
        check(!editor.IsBlameCardOpen && !editor.GetVisualDescendants().OfType<Button>()
            .Any(b => b.Name == "NativeBlame" && b.IsEffectivelyVisible), "Hide inline blame while editing");
        editor.Blame(null);

        // --- New closure checks: Drag-and-drop text & block reordering with single-step Undo ---
        Load("Alpha **bold** omega");
        editor.Edit(0);
        pump();
        window.UpdateLayout();
        var dragField = editor.GetVisualDescendants().OfType<VisualField>().First();
        var dragPres = dragField.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Single();
        // Pointer drag of selected bold word within the same paragraph.
        dragField.SelectionStart = 6;
        dragField.SelectionEnd = 10; // "bold"
        pump();
        var dragFrom = dragPres.TranslatePoint(dragPres.TextLayout.HitTestTextPosition(8).Center, window)!.Value;
        var dragTo = dragPres.TranslatePoint(dragPres.TextLayout.HitTestTextPosition(0).TopLeft + new Point(1, 4), window)!.Value;
        window.MouseDown(dragFrom, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(dragTo, RawInputModifiers.LeftMouseButton);
        window.MouseUp(dragTo, MouseButton.Left, RawInputModifiers.None);
        pump();
        check(editor.Markdown == "**bold**Alpha  omega", "Pointer drag moves bold word keeping mark: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == "Alpha **bold** omega", "Single-step undo restores pointer text drag: " + editor.Markdown);

        // Cross-paragraph drag move and Ctrl-copy with single-step Undo.
        Load("First **mark** end\n\nTarget here");
        editor.Edit(0);
        pump();
        check(editor.DropTextRange(0, 6, 0, 10, 1, 7, copy: false), "Cross-paragraph text move succeeds");
        check(editor.Markdown == "First  end\n\nTarget **mark**here", "Cross-paragraph move preserves inline marks: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == "First **mark** end\n\nTarget here", "Single-step undo restores cross-paragraph move: " + editor.Markdown);
        check(editor.DropTextRange(0, 6, 0, 10, 1, 7, copy: true), "Cross-paragraph Ctrl-copy succeeds");
        check(editor.Markdown == "First **mark** end\n\nTarget **mark**here", "Cross-paragraph copy keeps source intact: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == "First **mark** end\n\nTarget here", "Single-step undo restores cross-paragraph copy");

        // Token-safe drag: refuses splitting {{var}}, moves whole {{var}} intact.
        Load("Use {{product}} now");
        editor.Edit(0);
        pump();
        check(!editor.DropTextRange(0, 0, 0, 3, 0, 6, copy: false), "Refuses dropping inside variable token");
        var varEnd = editor.GetVisualDescendants().OfType<VisualField>().First().Model.Text.IndexOf(" now", StringComparison.Ordinal);
        check(editor.DropTextRange(0, 4, 0, varEnd, 0, 0, copy: false), "Moves whole variable token intact");
        check(editor.Markdown == "{{product}}Use  now", "Moved variable preserves original token syntax: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == "Use {{product}} now", "Undo restores variable token drag");

        // A grab in the handle padding must work just like a grab on the dots.
        foreach (var hitX in new[] { 2, 13, 24 })
        {
            Load("First\n\nSecond\n\nThird");
            pump();
            window.UpdateLayout();
            var fields = editor.GetVisualDescendants().OfType<VisualField>().ToArray();
            var hover = fields[0].TranslatePoint(new Point(18, 8), window)!.Value;
            window.MouseMove(hover, RawInputModifiers.None);
            pump();
            window.UpdateLayout();
            var grip = editor.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "BlockDragHandle");
            check(grip.IsVisible, "Block grip appears on hover");
            var dots = grip.GetVisualDescendants().OfType<Canvas>().Single();
            var topLeft = dots.TranslatePoint(default, grip)!.Value;
            var bottomRight = dots.TranslatePoint(new Point(dots.Bounds.Width, dots.Bounds.Height), grip)!.Value;
            var lineHeight = fields[0].LayoutForNavigation!.TextLines[0].Height;
            check(dots.Children.Count == 6 && Math.Abs(topLeft.X + bottomRight.X - grip.Bounds.Width) <= 1 &&
                bottomRight.Y - topLeft.Y < lineHeight && Math.Abs(grip.Child!.Bounds.Height - lineHeight) <= 1 &&
                Math.Abs(grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), fields[0])!.Value.Y - lineHeight / 2) <= 1,
                $"Six centered dots fit inside the first text line: {topLeft} {bottomRight}, grip {grip.Bounds}, child {grip.Child!.Bounds}, line {lineHeight}, field {fields[0].TranslatePoint(default, grip)}");
            var grab = grip.TranslatePoint(new Point(hitX, 12), window)!.Value;
            var destination = fields[2].TranslatePoint(new Point(12, 0), window)!.Value;
            window.MouseMove(grab, RawInputModifiers.None);
            pump();
            var highlight = editor.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "BlockDragHighlight");
            check(highlight.IsVisible && highlight.Height >= fields[0].Bounds.Height, "Handle hover highlights the whole block");
            var sourceY = Canvas.GetTop(highlight);
            window.MouseDown(grab, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(destination, RawInputModifiers.LeftMouseButton);
            check(highlight.IsVisible && Canvas.GetTop(highlight) == sourceY, "Drag keeps the source highlighted");
            window.MouseUp(destination, MouseButton.Left, RawInputModifiers.None);
            pump();
            check(!highlight.IsVisible, "Drop clears the highlight");
            check(editor.Markdown == "Second\n\nFirst\n\nThird", $"Drag from grip x={hitX}: {editor.Markdown}");
            editor.Format("undo");
            check(editor.Markdown == "First\n\nSecond\n\nThird", "Undo pointer block drag");
        }

        // Block reordering via BlockDragHandle and MoveBlock (including condition groups & heading anchors) with single-step Undo.
        const string blocksDoc = "# Heading {#h1}\n\nFirst block\n\n<!-- if: pro -->\n\nConditional body\n\n<!-- end if -->\n\nLast block\n";
        Load(blocksDoc);
        pump();
        window.UpdateLayout();
        check(editor.MoveBlock(2, 1), "Move condition group slot above First block");
        check(editor.Markdown == "# Heading {#h1}\n\n<!-- if: pro -->\n\nConditional body\n\n<!-- end if -->\n\nFirst block\n\nLast block\n",
            "Condition group moved atomically preserving byte-exact Markdown and trailing newline: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == blocksDoc, "Single-step undo restores block reorder");
        check(editor.MoveBlock(0, 4), "Move heading with anchor to end");
        check(editor.Markdown == "First block\n\n<!-- if: pro -->\n\nConditional body\n\n<!-- end if -->\n\nLast block\n\n# Heading {#h1}\n",
            "Heading anchor preserved across block reorder: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == blocksDoc, "Undo restores heading reorder");

        // --- New closure checks: Multi-paragraph callouts & nested list/quote/code without raw Markdown ---
        const string multiCallout = "> [!NOTE]\n> First callout paragraph.\n>\n> Second callout paragraph.\n>\n> - Callout bullet 1\n> - Callout bullet 2\n\nOutside";
        Load(multiCallout);
        pump();
        var calloutFields = editor.GetVisualDescendants().OfType<VisualField>().ToArray();
        check(calloutFields.Any(f => f.Text == "First callout paragraph.") &&
            calloutFields.Any(f => f.Text == "Second callout paragraph.") &&
            calloutFields.Any(f => f.Text == "Callout bullet 1") &&
            calloutFields.All(f => !f.Text!.Contains("[!NOTE]") && !f.Text!.StartsWith("> ")),
            "Multi-paragraph callout renders all paragraphs and list items without raw Markdown");
        var secondCalloutField = calloutFields.Single(f => f.Text == "Second callout paragraph.");
        secondCalloutField.Text = "Updated second paragraph.";
        check(editor.Markdown == multiCallout.Replace("Second callout paragraph.", "Updated second paragraph."),
            "Editing trailing callout paragraph preserves untouched source: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == multiCallout, "Undo trailing callout paragraph edit");
        // Enter in callout creates a new callout paragraph, Backspace joins it back.
        editor.Edit(0, "First callout paragraph.".Length);
        pump();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyTextInput("Inserted");
        pump();
        check(editor.Markdown.Contains("> First callout paragraph.\n>\n> Inserted\n>\n> Second callout paragraph."),
            "Enter inside callout inserts a new callout paragraph: " + editor.Markdown);
        editor.Edit(1, 0);
        pump();
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        pump();
        check(editor.Markdown.Contains("> First callout paragraph.Inserted\n>\n> Second callout paragraph."),
            "Backspace joins continuation paragraph inside same callout: " + editor.Markdown);

        // Marker-only callout followed by a list renders with callout header and editable list without phantom field.
        Load("> [!TIP]\n>\n> - Tip item one\n> - Tip item two");
        pump();
        var tipFields = editor.GetVisualDescendants().OfType<VisualField>().ToArray();
        check(tipFields[0].Text == "Tip item one" && tipFields[1].Text == "Tip item two" &&
            editor.GetVisualDescendants().OfType<Button>().Any(b => b.Name?.StartsWith("Callout") == true),
            "Marker-only callout with list renders unified header and editable list items");

        // Nested indented code blocks inside lists and quotes are editable without raw prefixes.
        const string nestedIndentedList = "- List item\n\n      ind1();\n      ind2();\n\nAfter list";
        Load(nestedIndentedList);
        pump();
        var listCode = editor.GetVisualDescendants().OfType<VisualField>().SingleOrDefault(f => f.Text == "ind1();\nind2();");
        check(listCode != null, "Nested indented code inside list is editable without leading spaces");
        listCode!.Text = "ind1();\nind2();\nind3();";
        check(editor.Markdown == "- List item\n\n      ind1();\n      ind2();\n      ind3();\n\nAfter list",
            "Editing nested indented code in list preserves 6-space indent and untouched prose: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown == nestedIndentedList, "Undo nested indented code edit in list");

        const string nestedIndentedQuote = "> Quote intro\n>\n>     q1();\n>     q2();\n\nAfter quote";
        Load(nestedIndentedQuote);
        pump();
        var quoteIndCode = editor.GetVisualDescendants().OfType<VisualField>().SingleOrDefault(f => f.Text == "q1();\nq2();");
        check(quoteIndCode != null, "Nested indented code inside quote is editable without > prefix");
        quoteIndCode!.Text = "q1();\nq3();";
        check(editor.Markdown == "> Quote intro\n>\n>     q1();\n>     q3();\n\nAfter quote",
            "Editing nested indented code in quote preserves >     prefix: " + editor.Markdown);

        // Nested fenced code blocks inside quotes, lists and callouts hide container prefixes and edit cleanly.
        const string nestedFencedQuote = "> ```cs\n> var a = 1;\n> var b = 2;\n> ```\n\nAfter";
        Load(nestedFencedQuote);
        pump();
        var qFence = editor.GetVisualDescendants().OfType<VisualField>().SingleOrDefault(f => f.Text == "var a = 1;\nvar b = 2;");
        check(qFence != null, "Nested fenced code inside quote hides > prefix");
        qFence!.Text = "var a = 1;\nvar c = 3;";
        check(editor.Markdown == "> ```cs\n> var a = 1;\n> var c = 3;\n> ```\n\nAfter",
            "Editing nested fenced code inside quote preserves > prefix: " + editor.Markdown);

        const string nestedFencedList = "- Step\n  ```cs\n  run();\n  ```\n\nDone";
        Load(nestedFencedList);
        pump();
        var lFence = editor.GetVisualDescendants().OfType<VisualField>().SingleOrDefault(f => f.Text == "run();");
        check(lFence != null, "Nested fenced code inside list hides list indentation");
        lFence!.Text = "run();\nstop();";
        check(editor.Markdown == "- Step\n  ```cs\n  run();\n  stop();\n  ```\n\nDone",
            "Editing nested fenced code inside list preserves list indentation: " + editor.Markdown);

        // Unsupported/extra inline combinations remain editable and preserve untouched syntax.
        const string inlineExtras = "Water H~2~O and x^2^ and **outer **inner**** here.";
        Load(inlineExtras);
        pump();
        var extrasField = editor.GetVisualDescendants().OfType<VisualField>().FirstOrDefault(f => f.Text!.Contains("Water"));
        check(extrasField != null, "Inline emphasis extras remain editable instead of falling back to read-only Badge");
        extrasField!.CaretIndex = extrasField.Text!.Length;
        window.KeyTextInput("!");
        check(editor.Markdown.Contains("H~2~O") && editor.Markdown.Contains("x^2^") && editor.Markdown.EndsWith("here.!"),
            "Editing paragraph with inline extras preserves raw tokens: " + editor.Markdown);

        // --- New closure checks: Mixed-content Vim registers ---
        editor.Configure(options with { Vim = true });
        Load("Intro\n\n![Pic](fig.png)\n\nOutro\n\nDest");
        // Characterwise visual yank across paragraph + figure + paragraph, paste into Dest.
        Keys("vjj$y");
        Keys("jjjp");
        check(editor.Markdown.Split("![Pic](fig.png)").Length == 3,
            "Mixed-content characterwise Vim register reproduces intermediate figure: " + editor.Markdown);
        editor.Vim("u");
        check(editor.Markdown == "Intro\n\n![Pic](fig.png)\n\nOutro\n\nDest", "Undo mixed-content Vim paste");

        // Linewise yy + p on a figure duplicates the full figure block.
        Load("Top\n\n![Diagram](d.png)\n\nBottom");
        Keys("jyyp");
        check(editor.Markdown == "Top\n\n![Diagram](d.png)\n\n![Diagram](d.png)\n\nBottom",
            "Vim yy + p on a figure duplicates the complete figure block: " + editor.Markdown);

        // Single-field yank containing inline variable token preserves {{product}}.
        Load("Use {{product}} here\n\nTarget");
        Keys("v$yjP");
        check(editor.Markdown == "Use {{product}} here\n\nUse {{product}} hereTarget",
            "Vim register preserves inline variable token on paste: " + editor.Markdown);
        editor.Configure(options with { Vim = false });

        // --- New closure checks: Diagnostic severity icons ---
        Load("ErrorWord WarningWord InfoWord");
        editor.Edit(0, 2);
        pump();
        editor.Metadata(System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            problems = new[]
            {
                new { line = 0, match = "ErrorWord", severity = "error", message = "Critical issue", fixes = new[] { new { id = "f1", name = "Fix err" } } },
                new { line = 0, match = "WarningWord", severity = "warning", message = "Warn issue", fixes = new[] { new { id = "f2", name = "Fix warn" } } },
                new { line = 0, match = "InfoWord", severity = "info", message = "Info note", fixes = new[] { new { id = "f3", name = "Fix info" } } }
            }
        }));
        window.UpdateLayout();
        foreach (var (offset, expectedSev) in new[] { (2, "error"), (12, "warning"), (24, "info") })
        {
            editor.Edit(0, offset);
            pump();
            window.KeyPress(Key.Enter, RawInputModifiers.Alt, PhysicalKey.Enter, null);
            pump();
            var sevIcon = editor.GetVisualDescendants().OfType<PathIcon>().FirstOrDefault(i => i.Name == "DiagnosticSeverityIcon");
            check(sevIcon != null && sevIcon.Tag?.ToString() == expectedSev,
                $"DiagnosticCard renders severity icon '{expectedSev}' (got '{sevIcon?.Tag}')");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            pump();
        }
        editor.Metadata(System.Text.Json.JsonSerializer.SerializeToElement(new { problems = Array.Empty<object>() }));

        // --- New closure checks: Slash menu descriptions & keyword filtering ---
        Load("");
        editor.Edit(0, 0);
        pump();
        window.KeyTextInput("/");
        pump();
        var slashBox = window.FocusManager?.GetFocusedElement() as TextBox;
        var slashPanel = slashBox?.FindAncestorOfType<StackPanel>(true);
        var slashDescs = slashPanel?.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "SlashDescription").ToList() ?? [];
        check(slashDescs.Count >= 5, $"Slash menu renders localized descriptions (found {slashDescs.Count})");
        var slashList = slashPanel!.GetVisualDescendants().OfType<ListBox>().Single();
        check(slashList.Items.OfType<ListBoxItem>().Where(item => item.IsEnabled)
            .All(item => item.Content is DockPanel row && row.Children.OfType<PathIcon>().Any()), "Every slash command has an icon");
        slashBox!.Text = "mermaid";
        pump();
        check(slashList.Items.OfType<ListBoxItem>().Select(item => item.Content).OfType<DockPanel>()
            .SelectMany(row => row.Children.OfType<PathIcon>()).Select(icon => icon.Data).Distinct().Count() >= 9,
            "Mermaid commands have distinct diagram icons");
        slashBox.Text = "accordion";
        pump();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        pump();
        check(editor.Markdown.StartsWith("> [!DETAILS]- ", StringComparison.Ordinal),
            "Slash menu filters by localized keywords ('accordion' -> DETAILS): " + editor.Markdown);

        // --- New closure checks: Figure & Diagram caption Escape revert ---
        Load("Before\n\n![Original caption](img.png)\n\nAfter");
        editor.Edit(1, 0);
        pump();
        var figBox = editor.GetVisualDescendants().OfType<VisualField>().Single(f => f.IsFocused);
        figBox.Text = "Temporary edited caption";
        check(editor.Markdown.Contains("![Temporary edited caption](img.png)"), "Figure caption edit applies live");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        pump();
        check(editor.Markdown == "Before\n\n![Original caption](img.png)\n\nAfter",
            "Escape reverts figure caption edit in non-Vim mode: " + editor.Markdown);

        Load("```mermaid Initial caption\nflowchart LR\n A --> B\n```\n");
        pump();
        var diagCap = editor.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "Initial caption");
        diagCap.Focus();
        pump();
        diagCap.Text = "Changed diagram caption";
        check(editor.Markdown.StartsWith("```mermaid Changed diagram caption\n"), "Diagram caption edit applies live");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        pump();
        check(editor.Markdown.StartsWith("```mermaid Initial caption\n"),
            "Escape reverts Mermaid diagram caption edit: " + editor.Markdown);

        // --- New closure checks: Merged table edge cases (2x2 split, merge-safe insert/delete, rectangular merge) ---
        Load("| H1 | H2 | H3 |\n| --- | --- | --- |\n| Box | < | R1C3 |\n| ^ | ^ | R2C3 |\n| R3C1 | R3C2 | R3C3 |");
        editor.Edit(3); // Box (2x2 merged with < and ^ ^)
        pump();
        editor.Format("splitCell");
        pump();
        check(!editor.Markdown.Contains(" < ") && !editor.Markdown.Contains(" ^ "),
            "splitCell clears entire 2x2 merged block including ^ under <: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown.Contains("| ^ | ^ | R2C3 |"), "Undo 2x2 splitCell");

        // rowAfter on 2-row merged cell inserts below the span without splitting it.
        editor.Edit(3); // Box (row 1, rowspan 2)
        pump();
        editor.Format("rowAfter");
        pump();
        check(editor.Markdown.Contains("| Box | < | R1C3 |\n| ^ | ^ | R2C3 |\n|  |  |  |\n| R3C1 | R3C2 | R3C3 |"),
            "rowAfter on vertically merged cell inserts below span: " + editor.Markdown);
        editor.Format("undo");

        // rowDelete on row owning ^ clears orphaned ^ in the next row.
        editor.Edit(3);
        pump();
        editor.Format("rowDelete");
        pump();
        check(!editor.Markdown.Contains("| ^ |"), "rowDelete clears orphaned ^ markers: " + editor.Markdown);
        editor.Format("undo");

        // columnDelete on column owning < clears orphaned < in next column.
        editor.Edit(3);
        pump();
        editor.Format("columnDelete");
        pump();
        check(!editor.Markdown.Contains("| < |"), "columnDelete clears orphaned < markers: " + editor.Markdown);
        editor.Format("undo");

        // Rectangular selection + mergeCells merges selected cells in one Undo step.
        Load("| H1 | H2 | H3 |\n| --- | --- | --- |\n| A | B | C |\n| D | E | F |");
        editor.Edit(3);
        pump();
        window.UpdateLayout();
        var mCells = editor.GetVisualDescendants().OfType<VisualField>().Take(9).ToArray();
        Point CellPt(int idx) => mCells[idx].TranslatePoint(new Point(2, 6), window)!.Value;
        window.MouseDown(CellPt(3), MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(CellPt(7), RawInputModifiers.LeftMouseButton);
        window.MouseUp(CellPt(7), MouseButton.Left, RawInputModifiers.None);
        pump();
        editor.Format("mergeCells");
        pump();
        check(editor.Markdown.Contains("| A B D E | < | C |") && editor.Markdown.Contains("| ^ | ^ | F |"),
            "mergeCells merges rectangular selection into top-left cell: " + editor.Markdown);
        editor.Format("undo");
        check(editor.Markdown.Contains("| A | B | C |\n| D | E | F |"), "Single-step undo restores mergeCells");

        window.Close();
        Console.WriteLine("Passed native Vim and Mermaid checks.");
    }
}
