using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Textra.App;

/// <summary>Common pieces: icons by name, icon buttons, menus and keys.</summary>
public static class Ui
{
    internal static KeyModifiers Primary => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    // Keep Control for tab switching. Command+Tab belongs to macOS.
    internal static string PlatformGesture(string gesture) =>
        OperatingSystem.IsMacOS() && gesture is not ("Ctrl+Tab" or "Ctrl+Shift+Tab")
            ? gesture.Replace("Ctrl+", "Cmd+") : gesture;

    public static Geometry Icon(string name) =>
        Application.Current!.TryGetResource("Mdi." + name, null, out var g) && g is Geometry geometry
            ? geometry
            : throw new InvalidOperationException("No icon named " + name);

    public static Image Logo(double height)
    {
        var logo = new Image { Width = height, Height = height };
        logo.Bind(Image.SourceProperty, logo.GetResourceObservable("TextraLogo"));
        RenderOptions.SetBitmapInterpolationMode(logo, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        return logo;
    }

    public static PathIcon Render(string name, string classNames = "small")
    {
        var p = new PathIcon { Data = Icon(name) };
        if (classNames.Length > 0) p.Classes.AddRange(classNames.Split(' '));
        return p;
    }

    public static StackPanel TextIcon(string icon, string text, string classNames = "small") => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { Render(icon, classNames), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } },
    };

    /// <summary>
    /// A folded section: a quiet header (a chevron that turns, the title and a rule to the edge) and, when open, its content
    /// below with no box around it.
    /// </summary>
    public static StackPanel Disclosure(string name, string header, Control content, bool expanded = false)
    {
        var chevron = Render("Right");
        chevron.RenderTransformOrigin = RelativePoint.Center;
        chevron.Transitions = [new Avalonia.Animation.TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(120) }];
        var title = new TextBlock { Text = header, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var toggle = new Button
        {
            Name = name, Classes = { "tool" }, Padding = new Thickness(4, 3, 8, 3),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { chevron, title } },
        };
        Avalonia.Automation.AutomationProperties.SetName(toggle, header);
        var rule = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        rule.Bind(Border.BackgroundProperty, rule.GetResourceObservable("Line"));
        var head = new DockPanel { Children = { toggle, rule } };
        DockPanel.SetDock(toggle, Dock.Left);
        var body = new ContentControl { Content = content, Margin = new Thickness(26, 10, 0, 0) };
        void Show(bool open)
        {
            body.IsVisible = open;
            chevron.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse(open ? "rotate(90deg)" : "rotate(0deg)");
            Avalonia.Automation.AutomationProperties.SetHelpText(toggle, open ? "expanded" : "collapsed");
        }
        Show(expanded);
        toggle.Click += (_, _) => Show(!body.IsVisible);
        return new StackPanel { Margin = new Thickness(-4, 12, 0, 0), Children = { head, body } };
    }

    public static Button Button(string icon, string help, Action action, string classNames = "tool icon mini")
    {
        var b = new Button { Content = Render(icon, "") };
        b.Classes.AddRange(classNames.Split(' '));
        ToolTip.SetTip(b, help);
        Avalonia.Automation.AutomationProperties.SetName(b, help);
        b.Click += (_, _) => action();
        return b;
    }

    public static MenuItem Entry(string text, string? icon, Action action, string? gesture = null, bool active = true)
    {
        var m = new MenuItem { Header = text, IsEnabled = active };
        if (icon != null) m.Icon = Render(icon);
        if (!string.IsNullOrEmpty(gesture))
        {
            try { m.InputGesture = KeyGesture.Parse(gesture.Replace("Cmd+", "Meta+").Replace(",", "OemComma")); }
            catch (ArgumentException) { }
        }
        m.Click += (_, _) => action();
        return m;
    }

    public static ContextMenu Menu(params Control[] entries)
    {
        var m = new ContextMenu();
        foreach (var e in entries) m.Items.Add(e);
        return m;
    }

    /// <summary>Formats a shortcut such as "Ctrl+Shift+P".</summary>
    public static string Gesture(KeyEventArgs e)
    {
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return "";
        var pressedKey = e.Key switch
        {
            >= Key.D0 and <= Key.D9 => ((int)e.Key - (int)Key.D0).ToString(),
            Key.OemComma => ",", Key.OemPeriod => ".", Key.Return => "Enter", Key.Escape => "Escape",
            Key.Left => "Left", Key.Right => "Right", Key.Up => "Up", Key.Down => "Down", Key.PageDown => "PageDown", Key.PageUp => "PageUp",
            _ => e.Key.ToString(),
        };
        var m = e.KeyModifiers;
        return (m.HasFlag(KeyModifiers.Meta) ? "Cmd+" : "") + (m.HasFlag(KeyModifiers.Control) ? "Ctrl+" : "") + (m.HasFlag(KeyModifiers.Alt) ? "Alt+" : "")
            + (m.HasFlag(KeyModifiers.Shift) ? "Shift+" : "") + pressedKey;
    }
}
