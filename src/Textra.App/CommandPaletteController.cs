using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// Search box for topics, figures and commands. With "&gt;" it searches only commands, with "#" only topics and with
/// "@" only figures.
/// </summary>
internal sealed class CommandPaletteController(MainWindow shell)
{
    private sealed record Result(string Icon, string Text, string Detail, string Shortcut, char Class, Func<Task> Action, string? Image = null, string? RelativePath = null)
    {
        internal string PlainText { get; } = Plain(Text);
        internal string PlainDetail { get; } = Detail.Length == 0 ? "" : Plain(Detail);
    }

    internal static string WithoutAccents(string s)
    {
        if (s.Length == 0) return "";
        var ascii = true;
        for (var i = 0; i < s.Length; i++)
            if (s[i] > 127) { ascii = false; break; }
        if (ascii) return s.ToLowerInvariant();
        var norm = s.Normalize(System.Text.NormalizationForm.FormD);
        var buf = new char[norm.Length];
        var len = 0;
        for (var i = 0; i < norm.Length; i++)
        {
            var c = norm[i];
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                buf[len++] = char.ToLowerInvariant(c);
        }
        return new string(buf, 0, len);
    }

    /// <summary>Each letter without accents and in lower case, with the same length as the original so it can be highlighted.</summary>
    private static string Plain(string s)
    {
        if (s.Length == 0) return "";
        var buf = s.Length <= 256 ? stackalloc char[s.Length] : new char[s.Length];
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c <= 127)
            {
                buf[i] = c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
                continue;
            }
            var norm = c.ToString().Normalize(System.Text.NormalizationForm.FormD);
            var chosen = char.ToLowerInvariant(c);
            for (var k = 0; k < norm.Length; k++)
            {
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(norm[k]) != System.Globalization.UnicodeCategory.NonSpacingMark)
                {
                    chosen = char.ToLowerInvariant(norm[k]);
                    break;
                }
            }
            buf[i] = chosen;
        }
        return new string(buf);
    }

    /// <summary>
    /// Fuzzy match: the search letters in order, where each one follows the previous one, starts a word or is further
    /// on in the same word as the previous one. So «mnwin» finds «Main window», but not stray letters spread over
    /// unrelated words. Scores consecutive runs and word starts; the best of the ways to match the letters.
    /// </summary>
    internal static (int Points, List<int> Letters)? Match(string text, string search)
    {
        if (search.Length == 0) return (0, []);
        var q = Plain(search).Replace(" ", "");
        if (q.Length == 0) return (0, []);
        return MatchPrepared(Plain(text), q);
    }

    private static (int Points, List<int> Letters)? MatchPrepared(string t, string q)
    {
        if (q.Length == 0) return (0, []);
        if (q.Length > t.Length) return null;
        var direct = t.IndexOf(q, StringComparison.Ordinal);
        if (direct >= 0)
        {
            var indices = new List<int>(q.Length);
            for (var i = 0; i < q.Length; i++) indices.Add(direct + i);
            return (1000 - direct + (direct == 0 || !char.IsLetterOrDigit(t[direct - 1]) ? 200 : 0), indices);
        }

        // Fast subsequence rejection before allocating DP tables (eliminates ~95% of non-matches with 0 allocations).
        var scan = 0;
        for (var j = 0; j < q.Length; j++)
        {
            scan = t.IndexOf(q[j], scan);
            if (scan < 0) return null;
            scan++;
        }

        var n = t.Length;
        var m = q.Length;
        var cols = n + 1;
        const int Uncomputed = int.MinValue;
        const int Nothing = int.MinValue / 2;
        var scores = new int[m * cols];
        var nexts = new int[m * cols];
        Array.Fill(scores, Uncomputed);

        bool WordStart(int i) => char.IsLetterOrDigit(t[i]) && (i == 0 || !char.IsLetterOrDigit(t[i - 1]));
        bool SameWord(int a, int b) { for (var k = a + 1; k <= b; k++) if (!char.IsLetterOrDigit(t[k])) return false; return true; }

        int Best(int j, int previous)
        {
            if (j == m) return 0;
            var slot = j * cols + (previous + 1);
            var cached = scores[slot];
            if (cached != Uncomputed) return cached;
            var bestPoints = Nothing;
            var bestNext = -1;
            var ch = q[j];
            for (var i = previous + 1; i < n; i++)
            {
                if (t[i] != ch) continue;
                int points;
                if (previous >= 0 && i == previous + 1) points = 8;
                else if (WordStart(i)) points = 10;
                else if (previous >= 0 && SameWord(previous, i)) points = 1;
                else continue;
                var rest = Best(j + 1, i);
                if (rest == Nothing) continue;
                if (points + rest > bestPoints) { bestPoints = points + rest; bestNext = i; }
            }
            scores[slot] = bestPoints;
            nexts[slot] = bestNext;
            return bestPoints;
        }

        var total = Best(0, -1);
        if (total == Nothing || total < m * 3) return null;
        var letters = new List<int>(m);
        for (int k = 0, previous = -1; k < m; k++)
        {
            previous = nexts[k * cols + (previous + 1)];
            letters.Add(previous);
        }
        return (total, letters);
    }

    private OverlaySurface? _palette;
    internal string PaletteState => _palette?.Card is { } p ? $"{p.Opacity}|{(p.Background as ISolidColorBrush)?.Color.ToUInt32():X8}" : "";

    internal async Task OpenPalette(string prefix)
    {
        if (_palette != null) return;
        var all = new List<Result>();
        if (shell.Session.ActiveManual != null)
        {
            foreach (var t in shell.Session.ActiveManual.Topics)
                all.Add(new(t.Children.Count > 0 ? "Section" : "Topic", t.IsStart ? L.T("Tabs_Home") : t.Title, t.Parent?.Title ?? "", "", '#', () => shell.Session.OpenTopic(t.RelativePath), RelativePath: t.RelativePath));
            foreach (var f in shell.Session.ActiveManual.Figures)
                all.Add(new("Image", L.F("Tools_FigureNumber", f.Number, f.Caption), shell.Session.ActiveManual.Topic(f.Page)?.Title ?? "", "", '@', async () =>
                {
                    await shell.Session.OpenTopic(f.Page);
                    await shell.ActiveEditor.GoToText(Path.GetFileName(f.Image));
                }, shell.Session.ActiveManual.FilePath(f.Image)));
        }
        foreach (var o in shell.Actions.Commands.Where(o => !o.Id.StartsWith("search.")))
            all.Add(new(o.Icon, o.Name, o.Group, shell.Actions.GestureOf(o), '>', o.Action));

        var box = new TextBox { Text = prefix, PlaceholderText = L.T("Palette_Placeholder"), Name = "PaletteSearch" };
        box.Classes.Add("bare");
        var list = new ListBox { Name = "PaletteList", Margin = new Thickness(6, 4, 6, 6) };
        Result? chosen = null;
        var button = shell.C<Button>("SearchButton");
        var width = Math.Max(640, button.Bounds.Width);
        var v = new OverlaySurface(shell, L.T("Palette_Title"), width, 460);

        var thumbnails = new Dictionary<string, Avalonia.Media.Imaging.Bitmap?>();
        Avalonia.Media.Imaging.Bitmap? Thumbnail(string file)
        {
            if (thumbnails.TryGetValue(file, out var b)) return b;
            try { using var f = File.OpenRead(file); b = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(f, 64); }
            catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException) { b = null; }
            return thumbnails[file] = b;
        }

        void Section(string title)
        {
            var t = new TextBlock { Text = title, Margin = new Thickness(4, 6, 0, 2) };
            t.Classes.Add("label");
            list.Items.Add(new ListBoxItem { Content = t, IsEnabled = false, Focusable = false, MinHeight = 0, Padding = new Thickness(6, 2) });
        }

        void Row(Result r, List<int> letters)
        {
            var row = new DockPanel();
            if (r.Shortcut.Length > 0)
            {
                var shortcut = new Border { Child = new TextBlock { Text = r.Shortcut, FontSize = 11 }, Padding = new Thickness(5, 1), CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center };
                shortcut.Bind(Border.BackgroundProperty, shortcut.GetResourceObservable("Raised"));
                DockPanel.SetDock(shortcut, Dock.Right);
                row.Children.Add(shortcut);
            }
            Control icon = r.Image != null && Thumbnail(r.Image) is { } map
                ? new Border { Width = 30, Height = 20, CornerRadius = new CornerRadius(3), ClipToBounds = true, Child = new Image { Source = map, Stretch = Stretch.UniformToFill } }
                : Ui.Render(r.Icon, "small muted");
            icon.Margin = new Thickness(0, 0, 10, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var marked = letters.ToHashSet();
            var chunk = new System.Text.StringBuilder();
            bool? inMark = null;
            void Flush()
            {
                if (chunk.Length == 0) return;
                var run = new Avalonia.Controls.Documents.Run(chunk.ToString());
                if (inMark == true) { run.FontWeight = FontWeight.Bold; run.Bind(Avalonia.Controls.Documents.TextElement.ForegroundProperty, text.GetResourceObservable("Ink")); }
                text.Inlines!.Add(run);
                chunk.Clear();
            }
            for (var i = 0; i < r.Text.Length; i++)
            {
                var m = marked.Contains(i);
                if (inMark != m) { Flush(); inMark = m; }
                chunk.Append(r.Text[i]);
            }
            Flush();
            if (r.Detail.Length > 0)
            {
                var detail = new Avalonia.Controls.Documents.Run("   " + r.Detail) { FontSize = 12 };
                detail.Bind(Avalonia.Controls.Documents.TextElement.ForegroundProperty, text.GetResourceObservable("Muted"));
                text.Inlines!.Add(detail);
            }
            row.Children.Add(text);
            list.Items.Add(new ListBoxItem { Content = row, Tag = r });
        }

        void Filter()
        {
            var text = box.Text ?? "";
            var className = text.Length > 0 && ">#@".Contains(text[0]) ? text[0] : ' ';
            var q = (className == ' ' ? text : text[1..]).Trim();
            list.Items.Clear();
            var groups = new (char Class, string Title, int Max)[] { ('#', L.T("Palette_Topics"), 40), ('@', L.T("Palette_Figures"), 30), ('>', L.T("Palette_Commands"), 40) };
            if (q.Length == 0 && className == ' ')
            {
                var recent = shell.TabGroups.Recent.Select(r => all.FirstOrDefault(x => x.RelativePath == r)).OfType<Result>().Take(6).ToList();
                if (recent.Count > 0)
                {
                    Section(L.T("Palette_Recent"));
                    foreach (var r in recent) Row(r, []);
                }
                groups = [('#', L.T("Palette_Topics"), 12), ('>', L.T("Palette_Commands"), 12)];
            }
            var plainQuery = q.Length == 0 ? "" : Plain(q).Replace(" ", "");
            var recentSet = shell.TabGroups.Recent.ToHashSet(StringComparer.Ordinal);
            foreach (var (c, title, maximum) in groups)
            {
                if (className != ' ' && className != c) continue;
                var found = all.Where(r => r.Class == c)
                    .Select(r => (r, m: plainQuery.Length == 0
                        ? ((int Points, List<int> Letters)?)(0, [])
                        : MatchPrepared(r.PlainText, plainQuery) ?? (r.PlainDetail.Length > 0 && MatchPrepared(r.PlainDetail, plainQuery) is { } d ? (d.Points / 4, new List<int>()) : null)))
                    .Where(x => x.m != null)
                    .OrderByDescending(x => plainQuery.Length == 0 ? 0 : x.m!.Value.Points)
                    .ThenByDescending(x => x.r.RelativePath != null && recentSet.Contains(x.r.RelativePath))
                    .Take(className == ' ' ? maximum : 80).ToList();
                if (found.Count == 0) continue;
                Section(title);
                foreach (var (r, m) in found) Row(r, m!.Value.Letters);
            }
            list.SelectedIndex = list.Items.Cast<ListBoxItem>().ToList().FindIndex(i => i.IsEnabled);
        }
        void Accept()
        {
            chosen = (list.SelectedItem as ListBoxItem)?.Tag as Result;
            v.Close();
        }
        box.TextChanged += (_, _) => Filter();
        list.Tapped += (_, _) => Accept();
        v.OnKeyDown = e =>
        {
            if (e.Key == Key.Escape) v.Close();
            else if (e.Key == Key.Enter) Accept();
            else if (e.Key is Key.Down or Key.Up && list.Items.Count > 0)
            {
                // section titles cannot be selected
                var n = list.Items.Count;
                var i = list.SelectedIndex;
                for (var step = 0; step < n; step++)
                {
                    i = (i + (e.Key == Key.Down ? 1 : n - 1)) % n;
                    if (((ListBoxItem)list.Items[i]!).IsEnabled) break;
                }
                list.SelectedIndex = i;
                list.ScrollIntoView(i);
            }
            else return;
            e.Handled = true;
        };

        var header = new DockPanel { Margin = new Thickness(12, 8, 12, 4) };
        var magnifier = Ui.Render("Search", "small muted");
        DockPanel.SetDock(magnifier, Dock.Left);
        header.Children.Add(magnifier);
        header.Children.Add(box);
        var line = new Border();
        line.Classes.Add("divider");
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(line, Dock.Top);
        var hint = new TextBlock { Text = L.T("Palette_Hint"), Margin = new Thickness(14, 6, 14, 8) };
        hint.Classes.AddRange(["muted", "small"]);
        var captionLine = new Border();
        captionLine.Classes.Add("divider");
        DockPanel.SetDock(hint, Dock.Bottom);
        DockPanel.SetDock(captionLine, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(line);
        root.Children.Add(hint);
        root.Children.Add(captionLine);
        root.Children.Add(list);
        var source = button.TranslatePoint(new Point(0, button.Bounds.Height + 4), shell) ?? new Point((shell.Bounds.Width - width) / 2, 44);
        var x = Math.Clamp(source.X - (width - button.Bounds.Width) / 2, 8, Math.Max(8, shell.Bounds.Width - width - 8));
        _palette = v;
        try
        {
            Filter();
            box.CaretIndex = box.Text?.Length ?? 0;
            await v.Show(root, box, anchor: new Point(x, source.Y));
        }
        finally
        {
            _palette = null;
            foreach (var image in thumbnails.Values) image?.Dispose();
        }
        if (chosen != null) await shell.Try(chosen.Action);
    }
}
