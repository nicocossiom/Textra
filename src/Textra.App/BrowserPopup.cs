using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;

namespace Textra.App;

// A native popup can cover a windowed WebView2. In-tree adorners cannot.
internal static class BrowserPopup
{
    internal static Popup Create(Window owner, Control card, bool interactive = false,
        PopupAnchor anchor = PopupAnchor.TopLeft, PopupGravity gravity = PopupGravity.BottomRight)
    {
        var root = (Panel)owner.Content!;
        var popup = new Popup
        {
            PlacementTarget = root,
            Placement = PlacementMode.AnchorAndGravity,
            PlacementAnchor = anchor,
            PlacementGravity = gravity,
            ShouldUseOverlayLayer = false,
            TakesFocusFromNativeControl = interactive,
            IsLightDismissEnabled = interactive,
            IsHitTestVisible = interactive,
            Child = card
        };
        // Preserve the last child of the detached editor's DockPanel.
        root.Children.Insert(0, popup);
        void Dismiss(object? sender, EventArgs e) => popup.Close();
        owner.Deactivated += Dismiss;
        owner.Closed += Dismiss;
        popup.Closed += (_, _) =>
        {
            owner.Deactivated -= Dismiss;
            owner.Closed -= Dismiss;
            root.Children.Remove(popup);
        };
        return popup;
    }
}
