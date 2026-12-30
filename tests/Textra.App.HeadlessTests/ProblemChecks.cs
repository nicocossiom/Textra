using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Textra.App;
using Textra.Engine;

internal static class ProblemChecks
{
    internal static void Run(Window owner, Action<bool, string> check, Action pump)
    {
        var index = new ProblemIndex([
            new(Severity.Error, "link", "one.md", 2, "Broken link"),
            new(Severity.Information, ProblemKinds.Spelling, "one.md", 3, "Unknown word"),
            new(Severity.Warning, "image", "two.md", 0, "Missing image"),
            new(Severity.Information, "note", "", 0, "Manual note")
        ]);
        check(index.Totals == new ProblemCounts(1, 1, 1, 1) &&
            ProblemCounts.For(index.Topic("one.md")) == new ProblemCounts(1, 0, 0, 1) &&
            index.Topic(null).Count == 0 && index.Topic("three.md").Count == 0, "Scoped problem counts");

        var list = new ListBox();
        int menus = 0;
        var problems = new ProblemList(list, _ => null, _ => { menus++; return new ContextMenu(); });
        var window = new Window { Content = list, Width = 260, Height = 180 };
        window.Show();
        foreach (var (count, topic, key) in new[] { (2, true, "Problems_NoneFiltered"),
            (0, true, "Problems_NoneTopic"), (0, false, "Problems_None") })
        {
            problems.Show(null, [], 0, count, topic, false);
            pump();
            check(list.ContainerFromIndex(0) is ListBoxItem row && AutomationProperties.GetName(row) == L.T(key)
                && !ProblemList.FocusProblem(list, 0), key);
        }
        problems.Show(null, index.All, 1, 4, false, false);
        pump();
        check(ProblemList.FocusProblem(list, 0) && ProblemList.FocusProblem(list, 1) &&
            ProblemList.FocusProblem(list, 1) && problems.Selected == index.All[2], "Keyboard navigation skips group headings");
        pump();
        check(list.ContainerFromIndex(list.SelectedIndex) is ListBoxItem selected &&
            AutomationProperties.GetName(selected)?.Contains("two.md") == true, "Row exposes full path");

        // Bound work by viewport and topic size instead of depending on CI clock speed.
        foreach (var size in new[] { 500, 50_000 })
        {
            var large = new ProblemIndex(Enumerable.Range(0, size).Select(i =>
                new Problem(Severity.Warning, "test", $"a-very-long-topic-name-{i / 10}.md", i, "Warning")).ToList());
            var rows = large.Topic("a-very-long-topic-name-10.md");
            check(rows.Count == 10 && rows[0].Line == 100 && ReferenceEquals(rows, large.Topic("a-very-long-topic-name-10.md")),
                "Topic lookups reuse ordered rows");
            menus = 0;
            problems.Show(null, large.All, 0, size, false, false);
            pump();
            check(list.Items.Count == size && menus is > 0 and < 100, $"Virtualization at {size} problems");
            foreach (var scale in new[] { 1.25, 1.5, 1.75, 2, 2.5, 3, 1 })
            {
                window.SetRenderScaling(scale);
                pump();
                var first = (ListBoxItem)list.ContainerFromIndex(0)!;
                var grid = (Grid)first.Content!;
                var text = grid.Children.OfType<TextBlock>().First();
                check(window.RenderScaling == scale && text.Bounds.Width > 80 &&
                    text.Bounds.Height <= grid.Bounds.Height && grid.Bounds.Width <= window.ClientSize.Width,
                    $"Narrow problem row at {scale:P0}");
            }
            Console.WriteLine($"{size} problems, {menus} row menus created");
        }
        var close = Ui.Button("Close", "Close", () => { });
        var tab = new Border { Classes = { "editor-tab" }, Child = close };
        var footer = Dialogs.Footer(Dialogs.Button("Cancel"), Dialogs.Button("Choose target"));
        window.Content = new StackPanel { Children = { tab, footer }, Width = 172 };
        pump();
        foreach (var scale in new[] { 1.25, 1.5, 1.75, 2, 2.5, 3, 1 })
        {
            window.SetRenderScaling(scale);
            footer.Children[0].Focus(NavigationMethod.Tab);
            pump();
            var bounds = close.Bounds;
            check(footer.Children[1].Bounds.Y >= footer.Children[0].Bounds.Bottom &&
                footer.Children.All(b => b.Bounds.Right <= footer.Bounds.Width + 1 / scale &&
                    b.Bounds.Bottom <= footer.Bounds.Height + 1 / scale), $"Narrow footer at {scale:P0}");
            check(close.Focus(NavigationMethod.Tab), "Tab close receives focus");
            pump();
            check(close.Opacity == 1 && close.Bounds == bounds, $"Close focus without reflow at {scale:P0}");
        }
        Console.WriteLine("Passed narrow layout and focus across render scales from 100% to 300%.");
        window.Close();
        pump();

        var choice = Dialogs.Choose(owner, "Choose", "Select", [new("First"), new("Second")]);
        pump();
        var dialog = owner.OwnedWindows.Single();
        var controls = dialog.GetVisualDescendants().ToList();
        var search = controls.OfType<TextBox>().Single();
        var options = controls.OfType<ListBox>().Single();
        var accept = controls.OfType<Button>().Single(b => b.IsDefault);
        check(!accept.IsEnabled && AutomationProperties.GetName(search) == L.T("Common_Search"), "Chooser search");
        options.SelectedIndex = 0;
        check(accept.IsEnabled, "Visible choice enables acceptance");
        search.Text = "Second";
        pump();
        check(!accept.IsEnabled && options.SelectedIndex == -1, "Hidden choice cannot be accepted");
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        pump();
        check(!dialog.IsVisible, "Escape dismisses chooser");
    }
}
