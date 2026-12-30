using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Textra.App;

/// <summary>
/// How work is done with the editor, in four steps: the outline appears in the first-time guide, in "How it works"
/// and, with the current step highlighted, in the Work panel.
/// </summary>
public static class Workflow
{
    public static (string Title, string Text)[] Steps =>
    [
        (L.T("Workflow_BranchTitle"), L.T("Workflow_BranchText")),
        (L.T("Workflow_CommitsTitle"), L.T("Workflow_CommitsText")),
        (L.T("Workflow_MergeRequestTitle"), L.T("Workflow_MergeRequestText")),
        (L.T("Workflow_MergeTitle"), L.T("Workflow_MergeText")),
    ];

    /// <summary>A branch that leaves main, gets three commits and goes back into main with the merge.</summary>
    public static Control Branches()
    {
        var canvas = new Canvas { Width = 480, Height = 92, HorizontalAlignment = HorizontalAlignment.Center };
        void Stroke(string data, string color, double thickness)
        {
            var p = new Avalonia.Controls.Shapes.Path { Data = StreamGeometry.Parse(data), StrokeThickness = thickness, StrokeLineCap = PenLineCap.Round };
            p.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, p.GetResourceObservable(color));
            canvas.Children.Add(p);
        }
        void Point(double x, double y, string color)
        {
            var e = new Avalonia.Controls.Shapes.Ellipse { Width = 12, Height = 12, StrokeThickness = 2 };
            e.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, e.GetResourceObservable("Panel"));
            e.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, e.GetResourceObservable(color));
            Canvas.SetLeft(e, x - 6);
            Canvas.SetTop(e, y - 6);
            canvas.Children.Add(e);
        }
        void Label(string text, double x, double y)
        {
            var t = new TextBlock { Text = text, FontSize = 11 };
            t.Classes.Add("muted");
            Canvas.SetLeft(t, x);
            Canvas.SetTop(t, y);
            canvas.Children.Add(t);
        }
        Stroke("M 10,66 L 470,66", "Muted", 2);
        Stroke("M 60,66 C 90,66 90,26 120,26 L 340,26 C 370,26 370,66 400,66", "Ink", 2);
        Point(60, 66, "Muted");
        foreach (var x in new[] { 170.0, 230, 290 }) Point(x, 26, "Ink");
        Point(400, 66, "Ink");
        Label("main", 12, 72);
        Label(L.T("Workflow_LabelBranch"), 124, 4);
        Label(L.T("Workflow_LabelCommits"), 205, 36);
        Label(L.T("Workflow_LabelMerge"), 384, 72);
        return canvas;
    }

    /// <summary>The four steps in a row, joined by a line; <paramref name="current"/> (0 to 3) is highlighted.</summary>
    public static Control Outline(int current = -1, bool compact = false)
    {
        var grid = new Grid { Name = "WorkflowDiagram" };
        var steps = Steps;
        for (var i = 0; i < steps.Length; i++) grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        var diameter = compact ? 22.0 : 28.0;
        for (var i = 0; i < steps.Length; i++)
        {
            var cell = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto") };
            // the line joining the steps, behind the circle: half on each side except at the ends
            var lines = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Height = diameter };
            foreach (var side in new[] { 0, 1 })
            {
                if ((side == 0 && i == 0) || (side == 1 && i == steps.Length - 1)) continue;
                var line = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Center };
                line.Bind(Border.BackgroundProperty, line.GetResourceObservable("Line"));
                Grid.SetColumn(line, side);
                lines.Children.Add(line);
            }
            cell.Children.Add(lines);
            var isCurrent = i == current;
            var done = current >= 0 && i < current;
            var circle = new Border
            {
                Width = diameter, Height = diameter, CornerRadius = new CornerRadius(diameter / 2), BorderThickness = new Thickness(isCurrent ? 0 : 1.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = new TextBlock
                {
                    Text = done ? "✓" : (i + 1).ToString(), FontSize = compact ? 11 : 13, FontWeight = FontWeight.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            // the current step, filled in the text colour; the others, only the outline
            circle.Bind(Border.BackgroundProperty, circle.GetResourceObservable(isCurrent ? "Ink" : "Panel"));
            circle.Bind(Border.BorderBrushProperty, circle.GetResourceObservable(done ? "Muted" : "Line"));
            circle.Child.Bind(TextBlock.ForegroundProperty, circle.Child.GetResourceObservable(isCurrent ? "Panel" : "Muted"));
            cell.Children.Add(circle);
            var title = new TextBlock
            {
                Text = steps[i].Title, FontSize = compact ? 11 : 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 6, 2, 0), FontWeight = isCurrent ? FontWeight.SemiBold : FontWeight.Normal,
            };
            if (!isCurrent) title.Classes.Add("muted");
            Grid.SetRow(title, 1);
            cell.Children.Add(title);
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
            Avalonia.Automation.AutomationProperties.SetName(cell, L.F(isCurrent ? "Workflow_StepCurrent" : "Workflow_Step", i + 1, steps[i].Title));
        }
        return grid;
    }

    /// <summary>The guide: the outline and, below it, what is done in each step.</summary>
    public static Task Display(Window owner, bool firstTime)
    {
        var root = new StackPanel { Margin = new Thickness(28, 24), Spacing = 16 };
        var heading = L.T(firstTime ? "Workflow_BeforeYouStart" : "Workflow_HowItWorks");
        root.Children.Add(new TextBlock { Text = heading, FontSize = 20, FontWeight = FontWeight.SemiBold });
        root.Children.Add(Dialogs.Text(L.T("Workflow_Intro"), "muted"));
        root.Children.Add(Outline());
        root.Children.Add(Branches());
        var list = new StackPanel { Spacing = 10 };
        var steps = Steps;
        for (var i = 0; i < steps.Length; i++)
        {
            var row = new DockPanel();
            var number = new TextBlock { Text = $"{i + 1}.", Width = 22, FontWeight = FontWeight.SemiBold };
            DockPanel.SetDock(number, Dock.Left);
            row.Children.Add(number);
            var texts = new StackPanel { Spacing = 2 };
            texts.Children.Add(new TextBlock { Text = steps[i].Title, FontWeight = FontWeight.SemiBold });
            texts.Children.Add(Dialogs.Text(steps[i].Text, "muted"));
            row.Children.Add(texts);
            list.Children.Add(row);
        }
        root.Children.Add(list);
        root.Children.Add(Dialogs.Text(L.T("Workflow_GitLabWords"), "muted small"));
        root.Children.Add(Dialogs.Text(L.T("Workflow_WorkPanel"), "muted small"));
        Window? v = null;
        var understood = Dialogs.Button(L.T("Workflow_GotIt"), () => v!.Close(), primary: true);
        understood.Name = "GuideGotIt";
        root.Children.Add(Dialogs.Footer(understood));
        v = Dialogs.Window(heading, root, 560);
        return v.ShowDialog(owner);
    }
}
