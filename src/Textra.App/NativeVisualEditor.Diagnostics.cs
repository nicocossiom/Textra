using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    private readonly Border _diagnosticCard = new()
    {
        Name = "DiagnosticCard", CornerRadius = new(7), BorderThickness = new(1),
        Padding = new(5), MaxWidth = 390, Cursor = Cursor.Default,
        BoxShadow = BoxShadows.Parse("0 6 18 0 #38000000")
    };
    private IDisposable? _hoverDelay, _dismissDelay;
    private (VisualField Box, int Start, int End)? _hover;
    private bool _diagnosticKeyboard;
    private VisualField? _diagnosticOwner;
    private readonly List<Button> _diagnosticButtons = [];
    private int _diagnosticSelected = -1;

    internal bool IsDiagnosticOpen => _diagnosticCard.Parent != null;

    private void HideDiagnostic(bool restoreFocus = false)
    {
        CancelDiagnosticDismissal();
        _hoverDelay?.Dispose();
        _hoverDelay = null;
        _hover = null;
        var owner = restoreFocus ? _diagnosticOwner : null;
        _diagnosticKeyboard = false;
        _diagnosticOwner = null;
        _diagnosticButtons.Clear();
        _diagnosticSelected = -1;
        if (_diagnosticCard.Parent != null)
        {
            _selectionLayer.Children.Remove(_diagnosticCard);
            _diagnosticCard.Child = null;
        }
        if (owner != null && owner.IsAttachedToVisualTree() && !owner.IsFocused)
            owner.Focus();
    }

    private bool HandleDiagnosticKey(KeyEventArgs e)
    {
        if (_diagnosticCard.Parent == null) return false;
        if (e.Key is Key.DeadCharProcessed or Key.ImeProcessed)
        {
            HideDiagnostic(restoreFocus: false);
            return false;
        }
        if (e.Key == Key.Escape)
        {
            HideDiagnostic(restoreFocus: _diagnosticKeyboard);
            e.Handled = true;
            return true;
        }
        if (_diagnosticKeyboard && _diagnosticButtons.Count > 0)
        {
            if (e.Key is Key.Down or Key.Up)
            {
                int delta = e.Key == Key.Down ? 1 : -1;
                SelectDiagnosticFix((_diagnosticSelected + delta + _diagnosticButtons.Count) % _diagnosticButtons.Count, focus: true);
                e.Handled = true;
                return true;
            }
            if (e.Key is Key.Enter or Key.Space && _diagnosticSelected >= 0 && _diagnosticSelected < _diagnosticButtons.Count)
            {
                var button = _diagnosticButtons[_diagnosticSelected];
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                e.Handled = true;
                return true;
            }
            if (e.Key == Key.Tab)
            {
                int delta = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
                SelectDiagnosticFix((_diagnosticSelected + delta + _diagnosticButtons.Count) % _diagnosticButtons.Count, focus: true);
                e.Handled = true;
                return true;
            }
        }
        HideDiagnostic(restoreFocus: _diagnosticKeyboard);
        return false;
    }

    private void SelectDiagnosticFix(int index, bool focus)
    {
        if (index < 0 || index >= _diagnosticButtons.Count) return;
        if (_diagnosticSelected >= 0 && _diagnosticSelected < _diagnosticButtons.Count)
            _diagnosticButtons[_diagnosticSelected].Classes.Remove("format-active");
        _diagnosticSelected = index;
        var button = _diagnosticButtons[index];
        button.Classes.Add("format-active");
        if (focus) button.Focus();
    }

    private void CancelDiagnosticDismissal()
    {
        _dismissDelay?.Dispose();
        _dismissDelay = null;
    }

    private void ScheduleDiagnosticDismissal()
    {
        if (_diagnosticKeyboard || !IsDiagnosticOpen || _dismissDelay != null) return;
        _dismissDelay = DispatcherTimer.RunOnce(() =>
        {
            _dismissDelay = null;
            if (!_diagnosticKeyboard && !_diagnosticCard.IsPointerOver) HideDiagnostic();
        }, TimeSpan.FromMilliseconds(250));
    }

    private void OnEditorPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_diagnosticKeyboard || _diagnosticCard.IsPointerOver) return;
        if (!_dragging && (_hasProblemDecorations || _hasMisspellings) &&
            e.Source is Visual v && v.FindAncestorOfType<VisualField>(true) is { } box &&
            FieldOf(box) is { } field && box.LayoutForNavigation is { } layout)
        {
            var hit = layout.HitTestPoint(e.GetPosition(box));
            // Caret positions round to the next character on the right half of a glyph.
            int pos = hit.CharacterHit.FirstCharacterIndex;
            if (hit.IsInside)
            {
                var (start, end, _) = field.Problems.FirstOrDefault(r => pos >= r.Start && pos < r.End);
                if (start == end)
                {
                    var spelling = field.Misspellings.FirstOrDefault(r => pos >= r.Start && pos < r.Start + r.Length);
                    start = spelling.Start;
                    end = start + spelling.Length;
                }
                if (end > start)
                {
                    if (_hover == (box, start, end))
                    {
                        CancelDiagnosticDismissal();
                        return;
                    }
                    HideDiagnostic();
                    _hover = (box, start, end);
                    _hoverDelay = DispatcherTimer.RunOnce(() =>
                    {
                        if (!ShowDiagnostic(box, field, pos, keyboard: false)) HideDiagnostic();
                    }, TimeSpan.FromMilliseconds(300));
                    return;
                }
            }
        }
        if (IsDiagnosticOpen) ScheduleDiagnosticDismissal();
        else if (_hover != null) HideDiagnostic();
    }

    private bool ShowDiagnostic(VisualField box, Field field, int pos, bool keyboard)
    {
        if (field.Box != box || box.LayoutForNavigation is not { } layout || _dragging || IsDragActive) return false;
        pos = Math.Clamp(pos, 0, field.Model.Text.Length);
        var rect = layout.HitTestTextPosition(pos);
        if (box.TranslatePoint(rect.BottomLeft, _selectionLayer) is not { } anchor) return false;
        HideBlameCard();
        // Keep the hovered range while displaying its actions. Only keyboard invocation
        // replaces an existing card or pending pointer request.
        if (keyboard) HideDiagnostic();
        var content = new StackPanel { Spacing = 1 };
        _diagnosticButtons.Clear();
        _diagnosticSelected = -1;
        VisitFixes(field, pos, (text, severity, action) =>
        {
            if (action == null)
            {
                var sev = severity ?? "info";
                var iconName = sev switch
                {
                    "error" => "Error",
                    "warning" => "Warning",
                    "spelling" => "Spelling",
                    _ => "Info"
                };
                var icon = Ui.Render(iconName, "");
                icon.Name = "DiagnosticSeverityIcon";
                icon.Tag = sev;
                icon.Width = icon.Height = 15;
                icon.VerticalAlignment = VerticalAlignment.Top;
                icon.Foreground = sev switch
                {
                    "error" => new SolidColorBrush(Color.Parse("#E5334F")),
                    "warning" => new SolidColorBrush(Color.Parse("#BF9000")),
                    _ => AccentBrush ?? ResolveThemeBrush("Accent") ?? Brushes.DodgerBlue
                };
                var message = new TextBlock { Name = "DiagnosticMessage", Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
                var header = new DockPanel { Name = "DiagnosticHeader", Margin = new Thickness(8, 5), LastChildFill = true };
                DockPanel.SetDock(icon, Dock.Left);
                icon.Margin = new Thickness(0, 2, 6, 0);
                header.Children.Add(icon);
                header.Children.Add(message);
                content.Children.Add(header);
            }
            else
            {
                int fixIndex = _diagnosticButtons.Count;
                var button = new Button
                {
                    Name = "DiagnosticFix" + fixIndex,
                    Classes = { "tool" }, FontSize = 13, MinHeight = 28, BorderThickness = new Thickness(0),
                    Padding = new Thickness(29, 4, 8, 4), Content = text,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left
                };
                if (severity == "dictionary")
                {
                    if (fixIndex > 0)
                    {
                        var divider = new Border { Height = 1, Margin = new Thickness(8, 3) };
                        divider.Bind(Border.BackgroundProperty, divider.GetResourceObservable("Line"));
                        content.Children.Add(divider);
                    }
                    button.Padding = new Thickness(8, 4);
                    button.Content = Ui.TextIcon("DictionaryAdd", text);
                }
                AutomationProperties.SetName(button, text);
                button.Click += (_, _) =>
                {
                    var restore = _diagnosticKeyboard;
                    HideDiagnostic(restoreFocus: restore);
                    if (field.Box == box) action();
                };
                _diagnosticButtons.Add(button);
                content.Children.Add(button);
            }
        });
        if (content.Children.Count == 0) return false;
        _diagnosticKeyboard = keyboard;
        _diagnosticOwner = box;
        _diagnosticCard.Background = this.FindResource("Panel") as IBrush;
        _diagnosticCard.BorderBrush = this.FindResource("Line") as IBrush;
        _diagnosticCard.MaxWidth = Math.Clamp(Viewport.Width - 16, 80, 390);
        AutomationProperties.SetName(_diagnosticCard, Label("Quick fixes", "Correcciones rápidas"));
        _diagnosticCard.Child = content;
        _selectionLayer.Children.Add(_diagnosticCard);
        _diagnosticCard.Measure(Size.Infinity);
        var size = _diagnosticCard.DesiredSize;
        double viewWidth = Viewport.Width > 0 ? Viewport.Width : Bounds.Width > 0 ? Bounds.Width : 700;
        double viewHeight = Viewport.Height > 0 ? Viewport.Height : Bounds.Height > 0 ? Bounds.Height : 500;
        Canvas.SetLeft(_diagnosticCard, Math.Max(0, Math.Min(anchor.X - 12, viewWidth - size.Width - 8)));
        Canvas.SetTop(_diagnosticCard, anchor.Y + 3 + size.Height <= Offset.Y + viewHeight
            ? anchor.Y + 3 : Math.Max(Offset.Y, anchor.Y - rect.Height - size.Height - 3));
        if (keyboard && _diagnosticButtons.Count > 0)
            SelectDiagnosticFix(0, focus: true);
        return true;
    }
}
