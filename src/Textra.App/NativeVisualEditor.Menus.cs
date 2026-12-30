using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    private static readonly DataFormat<string> HtmlWinFormat = DataFormat.CreateStringPlatformFormat("HTML Format");
    private static readonly DataFormat<string> HtmlMimeFormat = DataFormat.CreateStringPlatformFormat("text/html");

    internal event Action<string>? Open;
    internal event Action<byte[]>? ImagePasted;
    private string _language = "en";
    private static readonly string[] Templates = ["flowchart", "sequence", "state", "class", "er", "gantt", "mindmap", "timeline", "pie"];
    private static readonly string[] Blocks = ["paragraph", "heading1", "heading2", "heading3", "heading4", "heading5", "heading6",
        "bulletList", "numberedList", "codeBlock", "quote", "table", "figure", "reference", "link", "anchor", "note", "tip",
        "important", "warning", "caution", "details", "whiteboard", "variable", "shared", "conditional", "internal"];
    private static readonly Dictionary<string, string> Cells = new()
    {
        ["rowBefore"] = "rowAbove", ["rowAfter"] = "rowBelow", ["rowDelete"] = "deleteRow",
        ["rowUp"] = "moveRowUp", ["rowDown"] = "moveRowDown",
        ["columnBefore"] = "columnLeft", ["columnAfter"] = "columnRight", ["columnDelete"] = "deleteColumn",
        ["columnLeft"] = "moveLeft", ["columnRight"] = "moveRight",
        ["alignLeft"] = "alignLeft", ["alignCenter"] = "center", ["alignRight"] = "alignRight",
        ["mergeLeft"] = "mergeLeft", ["mergeUp"] = "mergeUp", ["splitCell"] = "split", ["tableDelete"] = "deleteTable"
    };

    private bool MenuCommand(Field f, string id)
    {
        switch (id)
        {
            case "link":
                if (f.Kind != "codeBlock" && _endSelection == null && f.Box is { } linkBox &&
                    (f.Model.LinkSpanAt(linkBox.CaretIndex) != null || linkBox.SelectionStart != linkBox.SelectionEnd))
                {
                    EditLink(f);
                    return true;
                }
                Command?.Invoke(id, "");
                return true;
            case "variable" or "shared" or "editShared" or "figure" or "reference" or "anchor" or "whiteboard" or "condition":
                Command?.Invoke(id, ""); return true;
            case "conditional": Command?.Invoke("condition", ""); return true;
            case "blame": Command?.Invoke("toggleBlame", ""); return true;
            case "indent" or "outdent": Indent(f, id == "outdent"); return true;
            case "quickFix": ShowProblem(); return true;
        }
        if (id == "deleteCells" && _selectedCells != null) { ReplaceRange(""); return true; }
        if (id == "mergeCells" && _selectedCells is { Count: > 1 }) { MergeSelectedCells(); return true; }
        if (Cells.ContainsKey(id) || id is "row" or "column" or "deleteCells") { TableAction(f, id); return true; }
        if (id.StartsWith("admonition:") || id is "note" or "tip" or "important" or "warning" or "caution" or "details" or "internal")
        {
            var name = id.Split(':')[^1].ToUpperInvariant();
            if (name == "DETAILS")
            {
                var detailsTitle = _language.StartsWith("es", StringComparison.OrdinalIgnoreCase) ? "Más información" : "More details";
                var detailsBody = _language.StartsWith("es", StringComparison.OrdinalIgnoreCase)
                    ? "Texto que se muestra al desplegar." : "Content shown when expanded.";
                Insert($"> [!DETAILS]- {detailsTitle}\n> {detailsBody}", false);
            }
            else
            {
                Insert($"> [!{name}]\n> {L.Native($"slash.{name.ToLowerInvariant()}.label", _language)}", false);
            }
            _current?.Box?.SelectAll();
            return true;
        }
        if (!Templates.Contains(id)) return false;
        var caption = L.Native($"tpl.{id}.caption", _language);
        var body = L.Native($"tpl.{id}.code", _language);
        Insert($"```mermaid {caption}\n{body}\n```", false);
        return true;
    }

    private void EditLink(Field field)
    {
        if (field.Kind == "codeBlock" || !_fields.Contains(field)) return;
        EnsureRealized(field);
        if (field.Box is not { } box) return;
        var existing = field.Model.LinkSpanAt(box.CaretIndex);
        int start, end;
        string initialText, initialUrl;
        string? initialTitle = null;
        if (existing is { } link)
        {
            (start, end, initialUrl, initialTitle) = link;
            initialText = field.Model.Text[start..end];
        }
        else
        {
            start = Math.Min(box.SelectionStart, box.SelectionEnd);
            end = Math.Max(box.SelectionStart, box.SelectionEnd);
            initialText = field.Model.Text[start..end];
            initialUrl = "";
        }

        var textInput = new TextBox { Name = "LinkText", Text = initialText, PlaceholderText = Label("Link text", "Texto del enlace"), Width = 280 };
        var urlInput = new TextBox { Name = "LinkUrl", Text = initialUrl, PlaceholderText = Label("URL or topic path", "URL o ruta del tema"), Width = 280 };
        AutomationProperties.SetName(textInput, Label("Link text", "Texto del enlace"));
        AutomationProperties.SetName(urlInput, Label("Link destination", "Destino del enlace"));

        var popup = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        void Apply()
        {
            var nextUrl = (urlInput.Text ?? "").Trim();
            var nextText = textInput.Text ?? "";
            if (nextText.Length == 0) nextText = nextUrl;
            popup.Hide();
            if (!_fields.Contains(field)) return;
            if (nextUrl.Length == 0)
            {
                if (existing != null)
                {
                    Remember();
                    field.Model.SetLink(start, end, null);
                    Commit(field);
                }
                Edit(_fields.IndexOf(field), start);
                return;
            }
            var replacement = field.Model.Text[..start] + nextText + field.Model.Text[end..];
            if (field.Model.SplitsToken(replacement))
            {
                Edit(_fields.IndexOf(field), start);
                return;
            }
            Remember();
            field.Model.Change(replacement, start);
            field.Model.SetLink(start, start + nextText.Length, nextUrl, initialTitle);
            if (field.Box != null) field.Box.Text = field.Model.Text;
            Commit(field);
            Edit(_fields.IndexOf(field), start + nextText.Length);
        }

        var applyBtn = new Button { Name = "LinkApply", Content = Label("Apply", "Aplicar"), Classes = { "primary" } };
        applyBtn.Click += (_, _) => Apply();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        var chooseBtn = new Button { Name = "LinkChooseTopic", Content = Label("Choose topic…", "Elegir tema…") };
        chooseBtn.Click += (_, _) =>
        {
            popup.Hide();
            Command?.Invoke("link", "");
        };
        buttons.Children.Add(chooseBtn);
        if (existing != null)
        {
            var removeBtn = new Button { Name = "LinkRemove", Content = Label("Remove", "Quitar") };
            removeBtn.Click += (_, _) =>
            {
                popup.Hide();
                if (!_fields.Contains(field)) return;
                Remember();
                field.Model.SetLink(start, end, null);
                Commit(field);
                Edit(_fields.IndexOf(field), start);
            };
            buttons.Children.Add(removeBtn);
        }
        buttons.Children.Add(applyBtn);

        void OnPopupKey(object? _, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { Apply(); e.Handled = true; }
            else if (e.Key == Key.Escape) { popup.Hide(); box.Focus(); e.Handled = true; }
        }
        textInput.AddHandler(KeyDownEvent, OnPopupKey, RoutingStrategies.Tunnel);
        urlInput.AddHandler(KeyDownEvent, OnPopupKey, RoutingStrategies.Tunnel);

        var panel = new StackPanel
        {
            Name = "InlineLinkEditor", Spacing = 6,
            Children =
            {
                new TextBlock { Text = Label("Edit link", "Editar enlace"), FontWeight = FontWeight.SemiBold },
                textInput, urlInput, buttons
            }
        };
        popup.Content = panel;
        popup.ShowAt(box);
        Dispatcher.UIThread.Post(() =>
        {
            var focusTarget = string.IsNullOrEmpty(initialText) ? textInput : urlInput;
            focusTarget.Focus();
            focusTarget.SelectAll();
        });
    }

    private static async Task<string?> TryReadClipboardHtmlAsync(IClipboard clipboard)
    {
        try
        {
            if (await clipboard.TryGetValueAsync(HtmlWinFormat) is { Length: > 0 } cfHtml) return cfHtml;
        }
        catch { /* Format unavailable on platform */ }
        try
        {
            if (await clipboard.TryGetValueAsync(HtmlMimeFormat) is { Length: > 0 } mimeHtml) return mimeHtml;
        }
        catch { /* Format unavailable on platform */ }
        return null;
    }

    internal static string? HtmlToMarkdown(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;
        int fragStart = html.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase);
        int fragEnd = html.IndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase);
        if (fragStart >= 0 && fragEnd > fragStart)
            html = html[(fragStart + "<!--StartFragment-->".Length)..fragEnd];
        // Require at least one semantic formatting/structural HTML tag; otherwise fall back to plain text / TSV paste.
        if (!Regex.IsMatch(html, @"<\s*(strong|b|em|i|code|del|s|a|h[1-6]|ul|ol|li|blockquote|pre|table|tr|td|th|p|br)\b", RegexOptions.IgnoreCase))
            return null;
        html = Regex.Replace(html, @"<(script|style|head|meta|link)\b[^>]*>[\s\S]*?</\1>", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<(meta|link)\b[^>]*/?>", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<!--[\s\S]*?-->", "");

        static string InlineConvert(string fragment)
        {
            fragment = Regex.Replace(fragment, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            fragment = Regex.Replace(fragment, @"<a\b[^>]*href\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))[^>]*>([\s\S]*?)</a>", m =>
            {
                var href = WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Trim();
                var label = InlineConvert(m.Groups[4].Value).Trim();
                if (string.IsNullOrEmpty(label)) label = href;
                if (string.IsNullOrEmpty(href)) return label;
                return $"[{label}]({href.Replace(" ", "%20")})";
            }, RegexOptions.IgnoreCase);
            fragment = Regex.Replace(fragment, @"<code\b[^>]*>([\s\S]*?)</code>", m =>
            {
                var body = WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<[^>]+>", ""));
                var fence = "`";
                while (body.Contains(fence)) fence += "`";
                var pad = body.StartsWith('`') || body.EndsWith('`') ? " " : "";
                return $"{fence}{pad}{body}{pad}{fence}";
            }, RegexOptions.IgnoreCase);
            fragment = Regex.Replace(fragment, @"<(strong|b)\b[^>]*>([\s\S]*?)</\1>", m =>
            {
                var inner = InlineConvert(m.Groups[2].Value).Trim();
                return inner.Length == 0 ? "" : $"**{inner}**";
            }, RegexOptions.IgnoreCase);
            fragment = Regex.Replace(fragment, @"<(em|i)\b[^>]*>([\s\S]*?)</\1>", m =>
            {
                var inner = InlineConvert(m.Groups[2].Value).Trim();
                return inner.Length == 0 ? "" : $"*{inner}*";
            }, RegexOptions.IgnoreCase);
            fragment = Regex.Replace(fragment, @"<(del|s|strike)\b[^>]*>([\s\S]*?)</\1>", m =>
            {
                var inner = InlineConvert(m.Groups[2].Value).Trim();
                return inner.Length == 0 ? "" : $"~~{inner}~~";
            }, RegexOptions.IgnoreCase);
            fragment = Regex.Replace(fragment, @"<[^>]+>", "");
            fragment = WebUtility.HtmlDecode(fragment).Replace('\u00A0', ' ');
            fragment = Regex.Replace(fragment, @"[ \t]+", " ");
            return fragment;
        }

        // Convert fenced pre/code blocks first.
        html = Regex.Replace(html, @"<pre\b[^>]*>\s*(?:<code\b[^>]*>)?([\s\S]*?)(?:</code>)?\s*</pre>", m =>
        {
            var code = WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<[^>]+>", "")).TrimEnd('\r', '\n');
            return $"\n\n```\n{code}\n```\n\n";
        }, RegexOptions.IgnoreCase);

        // Convert tables.
        html = Regex.Replace(html, @"<table\b[^>]*>([\s\S]*?)</table>", m =>
        {
            var rows = new List<List<string>>();
            foreach (Match tr in Regex.Matches(m.Groups[1].Value, @"<tr\b[^>]*>([\s\S]*?)</tr>", RegexOptions.IgnoreCase))
            {
                var cells = new List<string>();
                foreach (Match cell in Regex.Matches(tr.Groups[1].Value, @"<t[hd]\b[^>]*>([\s\S]*?)</t[hd]>", RegexOptions.IgnoreCase))
                    cells.Add(InlineConvert(cell.Groups[1].Value).ReplaceLineEndings(" ").Replace("|", "\\|").Trim());
                if (cells.Count > 0) rows.Add(cells);
            }
            if (rows.Count == 0) return "";
            int cols = rows.Max(r => r.Count);
            var sb = new StringBuilder("\n\n");
            for (int r = 0; r < rows.Count; r++)
            {
                while (rows[r].Count < cols) rows[r].Add("");
                sb.AppendLine(PipeRow(rows[r]));
                if (r == 0) sb.AppendLine(PipeRow(Enumerable.Repeat("---", cols)));
            }
            sb.Append('\n');
            return sb.ToString();
        }, RegexOptions.IgnoreCase);

        // Convert lists (ol / ul).
        html = Regex.Replace(html, @"<(ul|ol)\b[^>]*>([\s\S]*?)</\1>", m =>
        {
            bool ordered = m.Groups[1].Value.Equals("ol", StringComparison.OrdinalIgnoreCase);
            var items = new List<string>();
            int n = 1;
            foreach (Match li in Regex.Matches(m.Groups[2].Value, @"<li\b[^>]*>([\s\S]*?)</li>", RegexOptions.IgnoreCase))
            {
                var text = InlineConvert(li.Groups[1].Value).ReplaceLineEndings(" ").Trim();
                if (text.Length > 0) items.Add(ordered ? $"{n++}. {text}" : $"- {text}");
            }
            return items.Count == 0 ? "" : "\n\n" + string.Join("\n", items) + "\n\n";
        }, RegexOptions.IgnoreCase);

        // Convert blockquotes.
        html = Regex.Replace(html, @"<blockquote\b[^>]*>([\s\S]*?)</blockquote>", m =>
        {
            var inner = InlineConvert(m.Groups[1].Value).Trim();
            if (inner.Length == 0) return "";
            return "\n\n" + string.Join("\n", inner.ReplaceLineEndings("\n").Split('\n').Select(l => "> " + l.Trim())) + "\n\n";
        }, RegexOptions.IgnoreCase);

        // Convert headings h1..h6.
        html = Regex.Replace(html, @"<h([1-6])\b[^>]*>([\s\S]*?)</h\1>", m =>
        {
            int level = m.Groups[1].Value[0] - '0';
            var inner = InlineConvert(m.Groups[2].Value).ReplaceLineEndings(" ").Trim();
            return inner.Length == 0 ? "" : $"\n\n{new string('#', level)} {inner}\n\n";
        }, RegexOptions.IgnoreCase);

        // Convert paragraphs and divs.
        html = Regex.Replace(html, @"<(p|div)\b[^>]*>([\s\S]*?)</\1>", m =>
        {
            var inner = InlineConvert(m.Groups[2].Value).Trim();
            return inner.Length == 0 ? "" : $"\n\n{inner}\n\n";
        }, RegexOptions.IgnoreCase);

        var result = InlineConvert(html);
        result = Regex.Replace(result, @"\r\n|\r", "\n");
        result = Regex.Replace(result, @"\n{3,}", "\n\n").Trim();
        return result.Length == 0 ? null : result;
    }

    internal bool PasteHtml(string html)
    {
        if (_current is not { } field || field.Kind is "codeBlock" or "figure") return false;
        var markdown = HtmlToMarkdown(html);
        if (string.IsNullOrEmpty(markdown)) return false;
        bool block = markdown.Contains('\n') || markdown.StartsWith("# ", StringComparison.Ordinal) ||
            markdown.StartsWith("## ", StringComparison.Ordinal) || markdown.StartsWith("### ", StringComparison.Ordinal) ||
            markdown.StartsWith("- ", StringComparison.Ordinal) || markdown.StartsWith("> ", StringComparison.Ordinal) ||
            markdown.StartsWith("| ", StringComparison.Ordinal) || markdown.StartsWith("```", StringComparison.Ordinal);
        if (_endSelection != null) ClearRange();
        if (block && field.Kind == "paragraph")
        {
            EnsureRealized(field);
            var box = field.Box!;
            int left = Math.Min(box.SelectionStart, box.SelectionEnd);
            int right = Math.Max(box.SelectionStart, box.SelectionEnd);
            var before = field.Model.Serialize(0, left);
            var after = field.Model.Serialize(right);
            var prefix = field.Tail ? Separator(field.Start) : "";
            var mid = (before.Length > 0 ? before + _nl + _nl : "") + markdown.ReplaceLineEndings(_nl) +
                (after.Length > 0 ? _nl + _nl + after : "");
            Replace(field.Start, field.End, prefix + mid, _fields.IndexOf(field));
            return true;
        }
        Insert(block ? markdown : markdown.ReplaceLineEndings(" "), inline: !block);
        return true;
    }

    private async void Paste(Field field, int? afterBlock = null)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var folder = await clipboard.TryGetValueAsync(BlockFolder);
        if (folder != null && await clipboard.TryGetTextAsync() is { Length: > 0 } block)
        {
            if (field != _current || !_fields.Contains(field)) return;
            Uri.TryCreate(folder, UriKind.Absolute, out var origin);
            var slot = _slots.IndexOf(field.Slot);
            if (afterBlock != null || field.Kind != "paragraph" || field.Tail || field.Box == null)
                InsertBlock(afterBlock ?? (field.Tail ? NonTailSlotCount() : slot+1), block, origin);
            else
            {
                var left = Math.Min(field.Box.SelectionStart,field.Box.SelectionEnd);
                var right = Math.Max(field.Box.SelectionStart,field.Box.SelectionEnd);
                string gap = _nl + _nl;
                var before = field.Model.Serialize(0,left);
                var after = field.Model.Serialize(right);
                var value = (before.Length > 0 ? before + gap : "") + RebaseBlock(block,origin,_folder).ReplaceLineEndings(_nl)
                    + (after.Length > 0 ? gap + after : "");
                Replace(field.Start, field.End, value, _fields.IndexOf(field));
            }
            return;
        }
        using var bitmap = await clipboard.TryGetBitmapAsync();
        if (field != _current || !_fields.Contains(field)) return;
        if (bitmap != null)
        {
            using var png = new MemoryStream();
            bitmap.Save(png, PngBitmapEncoderOptions.Default);
            ImagePasted?.Invoke(png.ToArray());
            return;
        }
        var text = await clipboard.TryGetTextAsync();
        if (field != _current || !_fields.Contains(field)) return;
        if (_selectedCells is { Count: > 0 } cells && !string.IsNullOrEmpty(text) && text.Contains('\t'))
        {
            _current = cells[0];
            ClearRange();
            PasteTable(text);
            return;
        }
        if (field.Kind is not ("codeBlock" or "figure") &&
            (string.IsNullOrEmpty(text) || !text.Contains('\t')) &&
            await TryReadClipboardHtmlAsync(clipboard) is { Length: > 0 } html &&
            field == _current && _fields.Contains(field) && PasteHtml(html))
            return;
        if (string.IsNullOrEmpty(text)) return;
        if (_endSelection != null) { ReplaceRange(text); return; }
        if (field.Kind == "codeBlock") { field.Box!.SelectedText = text; return; }
        if (field.Kind == "figure") { field.Box!.SelectedText = text.ReplaceLineEndings(" "); return; }
        if (text.Contains('\t') && PasteTable(text)) return;
        if (text.Contains('\n') && field.Kind == "paragraph")
        {
            var box = field.Box!;
            var left = Math.Min(box.SelectionStart, box.SelectionEnd);
            var right = Math.Max(box.SelectionStart, box.SelectionEnd);
            var value = field.Model.Serialize(0, left) + text.ReplaceLineEndings(_nl) + field.Model.Serialize(right);
            Replace(field.Start, field.End, (field.Tail ? Separator(field.Start) : "") + value, _fields.IndexOf(field), left + text.Length);
        }
        else if (text.Contains('\n')) Insert(text, false);
        else field.Box!.SelectedText = text;
    }

    private static readonly string[] RowActions = ["rowBefore", "rowAfter", "rowUp", "rowDown", "rowDelete", "tableDelete"];
    private static readonly string[] ColumnActions = ["columnBefore", "columnAfter", "columnLeft", "columnRight",
        "alignLeft", "alignCenter", "alignRight", "columnDelete"];

    private MenuItem TableItem(Field field, string id) =>
        Item(L.Native("table." + Cells[id]), () => TableAction(field, id), id switch
        {
            "rowBefore" => "RowAbove", "rowAfter" => "RowBelow", "columnBefore" => "ColumnBefore", "columnAfter" => "ColumnAfter",
            "alignLeft" => "AlignLeft", "alignRight" => "AlignRight", "alignCenter" => "AlignCenter",
            "rowUp" => "ArrowUp", "rowDown" => "ArrowDown", "columnLeft" => "Left", "columnRight" => "Right",
            "rowDelete" or "columnDelete" or "tableDelete" => "Delete", "splitCell" => "Split",
            "mergeLeft" or "mergeUp" => "Merge", _ => null
        });

    private static MenuItem Item(string title, Action run, string? icon = null)
    {
        var item = new MenuItem { Header = title, Icon = icon == null ? null : Ui.Render(icon) };
        item.Click += (_, _) => run();
        return item;
    }

    private void OnEditorContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || e.Source is not Visual v || v.FindAncestorOfType<VisualField>(true) is not { } box ||
            FieldOf(box) is not { } field || !_fields.Contains(field)) return;
        _current = field;
        var menu = new ContextMenu();
        PopulateFieldMenu(menu.Items, field);
        menu.Open(box);
        e.Handled = true;
    }

    private void PopulateFieldMenu(ItemCollection items, Field field)
    {
        var box = field.Box!;
        AddFixes(items, field);
        if (box.Model.LinkSpanAt(box.CaretIndex) is { } link)
        {
            items.Add(Item(L.Native("ctx.openTarget"), () => Open?.Invoke(link.Url), "External"));
            items.Add(Item(Label("Edit link…", "Editar enlace…"), () => EditLink(field), "Link"));
            items.Add(Item(Label("Remove link", "Quitar enlace"), () =>
            {
                if (!_fields.Contains(field)) return;
                Remember();
                field.Model.SetLink(link.Start, link.End, null);
                Commit(field);
            }, "Delete"));
            items.Add(new Separator());
        }
        items.Add(Item(L.Native("ctx.cut"), box.Cut, "Cut"));
        items.Add(Item(L.Native("ctx.copy"), box.Copy, "Copy"));
        items.Add(Item(L.Native("ctx.paste"), () => Paste(field), "Paste"));
        if (field.Kind == "codeBlock") return;
        items.Add(new Separator());
        if (field.Cell is { } cell)
        {
            var cellGroup = new MenuItem { Header = Label("Cell", "Celda"), Icon = Ui.Render("Grid") };
            if (_selectedCells is { Count: > 1 })
                cellGroup.Items.Add(Item(Label("Merge selected cells", "Unir celdas seleccionadas"), MergeSelectedCells, "Merge"));
            var mergeLeftItem = TableItem(field, "mergeLeft");
            mergeLeftItem.IsEnabled = cell.Column > 0;
            cellGroup.Items.Add(mergeLeftItem);
            var mergeUpItem = TableItem(field, "mergeUp");
            mergeUpItem.IsEnabled = cell.Row > 1;
            cellGroup.Items.Add(mergeUpItem);
            var splitItem = TableItem(field, "splitCell");
            splitItem.IsEnabled = cell.RowSpan > 1 || cell.ColumnSpan > 1;
            cellGroup.Items.Add(splitItem);

            foreach (var (title, icon, actions) in new[]
            {
                (L.Native("table.row"), "TableRow", RowActions),
                (L.Native("table.column"), "TableColumn", ColumnActions)
            })
            {
                var group = new MenuItem { Header = title, Icon = Ui.Render(icon) };
                foreach (var id in actions) group.Items.Add(TableItem(field, id));
                items.Add(group);
            }
            items.Add(cellGroup);
        }
        var format = new MenuItem { Header = Label("Format", "Formato"), Icon = Ui.Render("Editor") };
        foreach (var id in new[] { "bold", "italic", "code", "link" })
        {
            var item = Item(L.Native(id == "link" ? "slash.link.label" : "tb." + id), () => Format(id));
            item.Icon = SelectionIcon(id);
            format.Items.Add(item);
        }
        items.Add(format);
        if (field.Cell == null && field.Kind != "figure")
        {
            var insert = new MenuItem { Header = Label("Insert", "Insertar"), Icon = Ui.Render("Plus") };
            foreach (var (id, icon) in new[] { ("figure", "Figure"), ("reference", "Reference"), ("table", "Grid") })
                insert.Items.Add(Item(L.Native($"slash.{id}.label"), () => Format(id), icon));
            insert.Items.Add(Item(Label("Whiteboard", "Pizarra"), () => Format("whiteboard"), "Diagram"));
            items.Add(insert);
        }
    }

    private void OnEditorPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Source is not Visual v || v.FindAncestorOfType<VisualField>(true) is not { } box) return;
        if (box.Model.At(box.CaretIndex).Token is { Marker: >= 0 } token) EditCondition(token.Marker);
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && box.Model.At(box.CaretIndex).Link is { } target)
            Open?.Invoke(target);
    }

    private void OnEditorTextInput(object? sender, TextInputEventArgs e)
    {
        if (e.Text != "/" || e.Source is not Visual v || v.FindAncestorOfType<VisualField>(true) is not { } box ||
            box.IsComposing || FieldOf(box) is not { } field) return;
        if (field.Kind is "paragraph" or "bulletList" or "numberedList" or "quote" &&
            box.SelectionStart == box.SelectionEnd && (box.CaretIndex == 0 || char.IsWhiteSpace(box.Model.Text[box.CaretIndex - 1])) &&
            VimMode is "" or "insert")
        {
            e.Handled = true;
            Slash(box);
        }
    }

    private sealed record SlashChoice(string Id, string Group, string Label, string? Description, string? Shortcut, string Icon, string SearchText);

    private List<SlashChoice> BuildSlashChoices()
    {
        string GroupOf(string id) => id switch
        {
            "paragraph" or "heading1" or "heading2" or "heading3" or "heading4" or "heading5" or "heading6"
                or "bulletList" or "numberedList" or "codeBlock" or "quote" => Label("Blocks", "Bloques"),
            "variable" or "shared" or "conditional" or "internal" => Label("Manual", "Manual"),
            "whiteboard" => Label("Diagrams", "Diagramas"),
            _ when Templates.Contains(id) => Label("Diagrams", "Diagramas"),
            _ => Label("Insert", "Insertar")
        };
        string? ShortcutOf(string id) => id switch
        {
            "heading1" => "#", "heading2" => "##", "heading3" => "###",
            "heading4" => "####", "heading5" => "#####", "heading6" => "######",
            "bulletList" => "-", "numberedList" => "1.", "quote" => ">", _ => null
        };
        string IconOf(string id) => id switch
        {
            "codeBlock" => "CodeBlock", "table" => "Grid", "figure" => "Figure", "reference" => "Reference",
            "link" => "Link", "anchor" => "Anchor", "shared" => "SharedSnippet",
            "conditional" => "Condition", "note" => "Info",
            "warning" => "Warning", "flowchart" => "Diagram", "state" => "States",
            "class" => "Classes", "er" => "Entities", "mindmap" => "MindMap",
            _ => char.ToUpperInvariant(id[0]) + id[1..]
        };
        static string? OptionalNative(string key)
        {
            var value = L.Native(key);
            return value == key ? null : value;
        }
        var list = new List<SlashChoice>(Blocks.Length + Templates.Length);
        foreach (var id in Blocks.Concat(Templates).GroupBy(GroupOf).SelectMany(group => group))
        {
            var isTemplate = Templates.Contains(id);
            if (id == "whiteboard")
            {
                var name = Label("Whiteboard", "Pizarra");
                list.Add(new(id, GroupOf(id), name, "JSON Canvas", null, "Diagram", $"{name} whiteboard pizarra canvas diagram drawing sketch dibujo"));
                continue;
            }
            var label = L.Native(isTemplate ? $"tpl.{id}.label" : $"slash.{id}.label");
            var description = isTemplate
                ? OptionalNative("diagram.description")
                : OptionalNative($"slash.{id}.description");
            var keywords = isTemplate
                ? OptionalNative($"tpl.{id}.keywords") ?? ""
                : OptionalNative($"slash.{id}.keywords") ?? "";
            list.Add(new(id, GroupOf(id), label, description, ShortcutOf(id), IconOf(id),
                $"{label} {description} {keywords} {id} {(isTemplate ? "mermaid diagram diagrama" : "")}"));
        }
        return list;
    }

    private void Slash(VisualField box)
    {
        var input = new TextBox
        {
            Name = "NativeSlash", Classes = { "bare" }, PlaceholderText = Label("Type to filter", "Escribir para filtrar"),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 0),
            VerticalContentAlignment = VerticalAlignment.Center, FontSize = 13, MinHeight = 32
        };
        AutomationProperties.SetName(input, Label("Insert block", "Insertar bloque"));
        var search = Ui.Render("Search", "");
        search.Width = search.Height = 13;
        search.Margin = new Thickness(9, 0, 5, 0);
        search.Opacity = .7;
        search.VerticalAlignment = VerticalAlignment.Center;
        var filter = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new DockPanel { Children = { search, input } }
        };
        filter.Bind(Border.BorderBrushProperty, filter.GetResourceObservable("Line"));
        var list = new ListBox { MaxHeight = 380, Padding = new Thickness(0), Classes = { "slash" } };
        ScrollViewer.SetAllowAutoHide(list, false);
        var content = new StackPanel { Width = 292, Children = { filter, list } };
        var popup = new Flyout
        {
            Content = content, Placement = PlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterClasses = { "slash" }
        };
        var choices = BuildSlashChoices();
        var visible = new List<SlashChoice>();
        var rowToChoice = new List<int>();

        void SelectNext(int delta)
        {
            if (visible.Count == 0 || list.ItemCount == 0) return;
            int idx = list.SelectedIndex;
            for (int step = 0; step < list.ItemCount; step++)
            {
                idx = (idx + delta + list.ItemCount) % list.ItemCount;
                if (idx >= 0 && idx < rowToChoice.Count && rowToChoice[idx] >= 0)
                {
                    list.SelectedIndex = idx;
                    list.ScrollIntoView(idx);
                    return;
                }
            }
        }

        void Filter()
        {
            var query = input.Text ?? "";
            var compare = System.Globalization.CultureInfo.CurrentCulture.CompareInfo;
            visible = choices.Where(c => compare.IndexOf(c.SearchText, query.Trim(),
                System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0).ToList();
            if (popup.IsOpen && (visible.Count == 0 || query.StartsWith(' ') || query.Length > 24 ||
                query.Any(c => !char.IsLetterOrDigit(c) && c != ' ')))
            {
                popup.Hide();
                box.Focus();
                box.SelectedText = "/" + query;
                return;
            }
            var items = new List<object>();
            rowToChoice.Clear();
            string lastGroup = "";
            int firstSelectable = -1;
            for (int i = 0; i < visible.Count; i++)
            {
                var c = visible[i];
                if (c.Group != lastGroup)
                {
                    lastGroup = c.Group;
                    var header = new ListBoxItem
                    {
                        IsEnabled = false,
                        Focusable = false,
                        MinHeight = 0, Padding = new Thickness(8, 8, 8, 2),
                        Content = new TextBlock { Text = c.Group.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeight.SemiBold }
                    };
                    items.Add(header);
                    rowToChoice.Add(-1);
                }
                if (firstSelectable < 0) firstSelectable = items.Count;
                var row = new DockPanel { LastChildFill = true };
                if (c.Shortcut != null)
                {
                    var kbd = new TextBlock { Text = c.Shortcut, FontSize = 11, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                    DockPanel.SetDock(kbd, Dock.Right);
                    row.Children.Add(kbd);
                }
                var ico = Ui.Render(c.Icon, "");
                ico.Name = "SlashIcon";
                ico.Width = ico.Height = 14;
                ico.Margin = new Thickness(0, 0, 10, 0);
                ico.Opacity = .7;
                ico.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(ico, Dock.Left);
                row.Children.Add(ico);
                if (!string.IsNullOrEmpty(c.Description))
                {
                    var textStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                    textStack.Children.Add(new TextBlock { Text = c.Label, FontSize = 13, FontWeight = FontWeight.Normal });
                    textStack.Children.Add(new TextBlock
                    {
                        Name = "SlashDescription",
                        Text = c.Description,
                        FontSize = 11.5,
                        Opacity = 0.7,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    row.Children.Add(textStack);
                }
                else
                {
                    row.Children.Add(new TextBlock { Text = c.Label, VerticalAlignment = VerticalAlignment.Center });
                }
                var item = new ListBoxItem { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(9, 5), Margin = new Thickness(0, 0, 3, 0) };
                if (!string.IsNullOrEmpty(c.Description))
                {
                    AutomationProperties.SetHelpText(item, c.Description);
                }
                items.Add(item);
                rowToChoice.Add(i);
            }
            list.ItemsSource = items;
            if (firstSelectable >= 0) list.SelectedIndex = firstSelectable;
        }

        void Pick()
        {
            var rowIdx = list.SelectedIndex;
            int choiceIdx = rowIdx >= 0 && rowIdx < rowToChoice.Count ? rowToChoice[rowIdx] : -1;
            popup.Hide();
            box.Focus();
            if (choiceIdx >= 0 && choiceIdx < visible.Count) Format(visible[choiceIdx].Id);
        }

        input.TextChanged += (_, _) => Filter();
        list.PointerReleased += (_, _) => Pick();
        input.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up && visible.Count > 0)
                SelectNext(e.Key == Key.Down ? 1 : -1);
            else if (e.Key is Key.Enter or Key.Tab) Pick();
            else if (e.Key == Key.Escape || e.Key == Key.Back && string.IsNullOrEmpty(input.Text))
            {
                // Match web removeSlash(): Escape closes cleanly without inserting "/" into the topic.
                popup.Hide();
                box.Focus();
            }
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Filter();
        popup.ShowAt(box);
        Dispatcher.UIThread.Post(() => input.Focus());
    }
}
