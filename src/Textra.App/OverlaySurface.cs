using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace Textra.App;

internal sealed class OverlaySurface(Window owner, string title, double width, double? height = null)
{
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Window? _window;
    private Popup? _popup;
    private StartScreen? _start;
    internal Action<KeyEventArgs>? OnKeyDown { get; set; }
    internal Action<KeyEventArgs>? OnKeyUp { get; set; }

    private void RouteKeys(InputElement target)
    {
        target.AddHandler(InputElement.KeyDownEvent, (_, e) => OnKeyDown?.Invoke(e), RoutingStrategies.Tunnel);
        target.KeyUp += (_, e) => OnKeyUp?.Invoke(e);
    }

    internal bool Visible { get; private set; }
    internal Border Card { get; } = new()
    {
        Focusable = true, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(10),
        BorderThickness = new Thickness(1), ClipToBounds = true
    };

    internal void Close()
    {
        if (!Visible) return;
        if (_start != null)
        {
            Visible = false;
            _start.FinishPrompt();
            _closed.TrySetResult();
        }
        else if (_window != null) _window.Close();
        else _popup?.Close();
    }

    internal Task Show(Control content, Control? focus = null, bool modal = false, Point? anchor = null)
    {
        Visible = true;
        Card.Bind(Border.BackgroundProperty, Card.GetResourceObservable("Panel"));
        Avalonia.Automation.AutomationProperties.SetName(Card, title);
        KeyboardNavigation.SetTabNavigation(Card, KeyboardNavigationMode.Cycle);
        Card.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        // Project wizards reuse their fields and validation on the start screen.
        if (modal && owner is MainWindow main && main.C<ContentControl>("StartHost").Content is StartScreen { Running: true } start)
        {
            _start = start;
            content.Margin = default;
            Card.Name = "Prompt";
            Card.HorizontalAlignment = HorizontalAlignment.Stretch;
            Card.BorderThickness = new Thickness(0);
            Card.Child = content;
            RouteKeys(Card);
            start.Prompt(title, Card, focus ?? Card, Close);
            return _closed.Task;
        }
        if (modal || owner is not MainWindow shell || !shell.IsVisible)
            return ShowDialog(content, focus);

        // A shortcut can originate from a detached editor. Bring the surface's host forward.
        if (shell.TabGroups.FloatingWindow is { IsActive: true }) shell.Activate();
        return ShowPopup(shell, content, focus, anchor);
    }

    private Task ShowDialog(Control content, Control? focus)
    {
        Card.Name = "Prompt";
        Card.Child = content;
        var window = _window = Dialogs.Window(title, Card, width, height);
        Card.HorizontalAlignment = HorizontalAlignment.Stretch;
        Card.VerticalAlignment = VerticalAlignment.Stretch;
        Card.CornerRadius = new CornerRadius(0);
        Card.BorderThickness = new Thickness(0);
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("Panel"));
        RouteKeys(window);
        window.Opened += (_, _) =>
        {
            (focus ?? Card).Focus();
        };
        window.Closed += (_, _) =>
        {
            Visible = false;
            _closed.TrySetResult();
        };
        return window.ShowDialog(owner);
    }

    private Task ShowPopup(MainWindow shell, Control content, Control? focus, Point? anchor)
    {
        shell.ActiveSurface?.Close();
        var previous = shell.FocusManager?.GetFocusedElement();
        RouteKeys(Card);
        Card.Classes.Add("floating-card");
        Card.Child = content;
        var popup = _popup = BrowserPopup.Create(shell, Card, interactive: true);
        shell.ActiveSurface = this;

        void WorkspaceFocused(object? sender, RoutedEventArgs e)
        {
            if (e.Source is Control control && TopLevel.GetTopLevel(control) == shell)
                Close();
        }
        void Fit(Size size)
        {
            var x = EditorLayout.Place(size.Width, width, anchor?.X ?? (size.Width - width) / 2);
            var desiredHeight = height ?? size.Height;
            var y = EditorLayout.Place(size.Height, desiredHeight, anchor?.Y ?? (size.Height - desiredHeight) / 2);
            Card.Width = x.Length;
            Card.Height = y.Length;
            popup.HorizontalOffset = x.Offset - Card.Margin.Left;
            popup.VerticalOffset = y.Offset - Card.Margin.Top;
        }
        void Resize(object? sender, SizeChangedEventArgs e) => Fit(e.NewSize);
        Fit(shell.ClientSize);
        shell.SizeChanged += Resize;
        popup.Opened += (_, _) =>
        {
            (focus ?? Card).Focus();
            shell.AddHandler(InputElement.GotFocusEvent, WorkspaceFocused, RoutingStrategies.Bubble, handledEventsToo: true);
        };
        popup.Closed += (_, _) =>
        {
            Visible = false;
            shell.SizeChanged -= Resize;
            shell.RemoveHandler(InputElement.GotFocusEvent, WorkspaceFocused);
            if (shell.ActiveSurface == this)
            {
                shell.ActiveSurface = null;
                if (shell.IsActive && (shell.FocusManager?.GetFocusedElement() == null || Card.IsKeyboardFocusWithin))
                    previous?.Focus();
            }
            _closed.TrySetResult();
        };
        popup.Open();
        return _closed.Task;
    }
}
