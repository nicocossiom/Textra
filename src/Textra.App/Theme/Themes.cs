using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;

namespace Textra.App.Theme;

/// <summary>
/// A colour theme: the surfaces, text, accent and state colours every view takes by name through dynamic resources.
/// </summary>
/// <param name="Id">Its key in settings.</param>
/// <param name="Name">What people see.</param>
/// <param name="Dark">Whether it is dark, for the controls' own light or dark look.</param>
/// <param name="Canvas">Behind everything.</param>
/// <param name="Panel">Cards and bars.</param>
/// <param name="Raised">Hovered, pressed and nested surfaces.</param>
/// <param name="Line">Borders and dividers.</param>
/// <param name="Ink">Text.</param>
/// <param name="Muted">Secondary text and icons.</param>
/// <param name="Accent">The one accent: primary actions, the selected area.</param>
/// <param name="OnAccent">Text and icons on the accent.</param>
/// <param name="Pass">Passed, ready, connected.</param>
/// <param name="Fail">Failed, stopped, refused.</param>
/// <param name="Busy">Running, waiting, warnings.</param>
public sealed record Palette(
    string Id,
    string Name,
    bool Dark,
    string Canvas,
    string Panel,
    string Raised,
    string Line,
    string Ink,
    string Muted,
    string Accent,
    string OnAccent,
    string Pass,
    string Fail,
    string Busy
);

/// <summary>The themes, and applying one to the running app.</summary>
public static class Themes
{
    /// <summary>The red, kept for the brand marks whatever the theme.</summary>
    public static readonly Color BrandRed = Color.Parse("#DF0024");

    /// <summary>Follows the system's light or dark setting.</summary>
    public const string System = "system";

    /// <summary>Every theme, in the order they are offered.</summary>
    public static IReadOnlyList<Palette> All { get; } =
    [
        new(
            "light",
            L.T("Theme_Light"),
            false,
            "#F4F4F4",
            "#FFFFFF",
            "#EBEBEB",
            "#DEDEDE",
            "#191919",
            "#666666",
            "#000000",
            "#FFFFFF",
            "#3E7D2C",
            "#C4001F",
            "#A67C00"
        ),
        // VS Code's Dark+ colours (the "dark-plus" of 0.8.0-dev builds is unknown now, so it falls back to this)
        new(
            "dark",
            L.T("Theme_Dark"),
            true,
            "#1E1E1E",
            "#252526",
            "#2D2D2D",
            "#3C3C3C",
            "#D4D4D4",
            "#9D9D9D",
            "#FFFFFF",
            "#000000",
            "#89D185",
            "#F48771",
            "#CCA700"
        ),
        // true black, after Vesper
        new(
            "black",
            L.T("Theme_Black"),
            true,
            "#000000",
            "#000000",
            "#161616",
            "#1C1C1C",
            "#FFFFFF",
            "#8B8B8B",
            "#FFFFFF",
            "#000000",
            "#99FFE4",
            "#FF8080",
            "#FFC799"
        ),
        new(
            "solarized-light",
            "Solarized Light",
            false,
            "#FDF6E3",
            "#FFFBEF",
            "#EEE8D5",
            "#E2DBC6",
            "#073642",
            "#657B83",
            "#000000",
            "#FFFFFF",
            "#859900",
            "#DC322F",
            "#B58900"
        ),
        new(
            "solarized-dark",
            "Solarized Dark",
            true,
            "#002B36",
            "#073642",
            "#0B4150",
            "#124B5A",
            "#EEE8D5",
            "#93A1A1",
            "#FFFFFF",
            "#000000",
            "#859900",
            "#DC322F",
            "#B58900"
        ),
        new(
            "dracula",
            "Dracula",
            true,
            "#282A36",
            "#21222C",
            "#343746",
            "#44475A",
            "#F8F8F2",
            "#A4A9CC",
            "#FFFFFF",
            "#000000",
            "#50FA7B",
            "#FF5555",
            "#F1FA8C"
        ),
        new(
            "tokyo-night",
            "Tokyo Night",
            true,
            "#1A1B26",
            "#16161E",
            "#24283B",
            "#292E42",
            "#C0CAF5",
            "#7A82AB",
            "#FFFFFF",
            "#000000",
            "#9ECE6A",
            "#F7768E",
            "#E0AF68"
        ),
        new(
            "monokai",
            "Monokai",
            true,
            "#272822",
            "#1E1F1C",
            "#3E3D32",
            "#49483E",
            "#F8F8F2",
            "#A59F85",
            "#FFFFFF",
            "#000000",
            "#A6E22E",
            "#F92672",
            "#E6DB74"
        ),
    ];

    /// <summary>
    /// The accent chosen in settings: <see cref="ThemeAccent"/> (each theme's own), the id of one of
    /// <see cref="Accents"/>, or a colour of one's own as #RRGGBB. The accent only goes on the primary button, the active
    /// tab, the selection mark and the brand mark; icons are always ink.
    /// </summary>
    public static string Accent { get; set; } = ThemeAccent;
    public static bool AccentSelection { get; set; } = true;
    internal static WebTheme Web { get; private set; } = new(All[0]);
    public static string SelectionCss => Web.Selection;
    public static string SelectionStyle => AccentSelection ? $"<style>::selection{{background-color:{SelectionCss}}}</style>" : "";

    /// <summary>The theme's own accent.</summary>
    public const string ThemeAccent = "theme";

    /// <summary>The accents offered beside the theme's: their colour in light and in dark themes.</summary>
    public static readonly (string Id, string Name, string Light, string Dark)[] Accents =
    [
        ("red", L.T("Theme_AccentRed"), "#B8001C", "#D8364E"),
        ("blue", L.T("Theme_AccentBlue"), "#2563C9", "#6FA3F5"),
        ("teal", L.T("Theme_AccentTeal"), "#00796B", "#4DB6AC"),
        ("green", L.T("Theme_AccentGreen"), "#2E7D32", "#66BB6A"),
        ("orange", L.T("Theme_AccentOrange"), "#C25A00", "#F0954A"),
        ("purple", L.T("Theme_AccentPurple"), "#7B3FC4", "#B08CF0"),
        ("gray", L.T("Theme_AccentGray"), "#4C4C4C", "#B8B8B8"),
    ];

    /// <summary>The accent's colour in a light or dark theme; null for the theme's own or one that is not valid.</summary>
    public static string? AccentColour(string accent, bool dark)
    {
        if (Accents.FirstOrDefault(a => a.Id == accent) is { Id: not null } preset) return dark ? preset.Dark : preset.Light;
        return IsColour(accent) ? accent : null;
    }

    /// <summary>#RRGGBB.</summary>
    public static bool IsColour(string text) =>
        text.Length == 7 && text[0] == '#' && text.Skip(1).All(Uri.IsHexDigit);

    /// <summary>The theme for an id; for <see cref="System"/>, light or dark as the system is.</summary>
    public static Palette Resolve(string? id)
    {
        var p = id is null or System
            ? All.First(each => each.Id == (SystemIsDark() ? "dark" : "light"))
            : All.FirstOrDefault(each => each.Id == id) ?? All.First(each => each.Id == "dark");
        return WithAccent(p);
    }

    private static Palette WithAccent(Palette p) =>
        AccentColour(Accent, p.Dark) is { } colour ? p with { Accent = colour, OnAccent = OnColour(colour) } : p;

    /// <summary>Text on a colour: near black on a light one, white on a dark one.</summary>
    private static string OnColour(string colour)
    {
        var c = Color.Parse(colour);
        var light = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;
        return light > 0.6 ? "#191919" : "#FFFFFF";
    }

    /// <summary>Makes the app use a theme, at once, everywhere.</summary>
    public static void Apply(Application app, string? id)
    {
        Palette palette = Resolve(id);
        Web = new WebTheme(palette);
        app.RequestedThemeVariant = palette.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Populate(app.Resources, palette);
    }

    internal static void Populate(Avalonia.Controls.IResourceDictionary resources, Palette palette)
    {
        void Brush(string key, string colour) => resources[key] = new SolidColorBrush(Color.Parse(colour));
        resources["CurrentPalette"] = palette;
        Brush("Canvas", palette.Canvas);
        Brush("Panel", palette.Panel);
        Brush("Raised", palette.Raised);
        Brush("Line", palette.Line);
        Brush("Ink", palette.Ink);
        Brush("Muted", palette.Muted);
        Brush("Accent", palette.Accent);
        Brush("OnAccent", palette.OnAccent);
        // Keep the thumb visible even when the user chooses pure white as the accent.
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
            Brush("ToggleSwitchKnobFillOn" + state, palette.OnAccent);

        // Fluent uses separate glyph brushes for each check state and pointer state.
        foreach (var state in new[] { "Checked", "Indeterminate" })
            foreach (var pointer in new[] { "", "PointerOver", "Pressed" })
                Brush($"CheckBoxCheckGlyphForeground{state}{pointer}", palette.OnAccent);
        Brush("Pass", palette.Pass);
        Brush("Fail", palette.Fail);
        Brush("Busy", palette.Busy);
        resources["TextSelection"] = AccentSelection
            ? new SolidColorBrush(Color.Parse(palette.Accent), 0.42)
            : new SolidColorBrush(Color.Parse(palette.Ink), 0.18);
        resources["AccentSoft"] = new SolidColorBrush(Color.Parse(palette.Accent), 0.16);
        // selection and hover: neutral grey, not pink
        resources["Selection"] = new SolidColorBrush(Color.Parse(palette.Ink), palette.Dark ? 0.12 : 0.08);
        resources["PassSoft"] = new SolidColorBrush(Color.Parse(palette.Pass), 0.16);
        resources["FailSoft"] = new SolidColorBrush(Color.Parse(palette.Fail), 0.16);
        resources["BusySoft"] = new SolidColorBrush(Color.Parse(palette.Busy), 0.16);
        resources["Scrim"] = new SolidColorBrush(Colors.Black, palette.Dark ? 0.55 : 0.35);
        // Windows 11's caption buttons: a faint wash of the text colour on hover, fainter when pressed.
        resources["CaptionHover"] = new SolidColorBrush(palette.Dark ? Colors.White : Colors.Black, palette.Dark ? 0.0605 : 0.0373);
        resources["CaptionPressed"] = new SolidColorBrush(palette.Dark ? Colors.White : Colors.Black, palette.Dark ? 0.0419 : 0.0241);
        // Fluent's own popup colours (lists, menus, flyouts, tool tips), so they follow the theme whatever template draws them
        var panel = new SolidColorBrush(Color.Parse(palette.Panel));
        var line = new SolidColorBrush(Color.Parse(palette.Line));
        var ink = new SolidColorBrush(Color.Parse(palette.Ink));
        var muted = new SolidColorBrush(Color.Parse(palette.Muted));
        var hover = new SolidColorBrush(Color.Parse(palette.Ink), palette.Dark ? 0.08 : 0.06);
        var pressed = new SolidColorBrush(Color.Parse(palette.Ink), palette.Dark ? 0.12 : 0.1);
        var chosen = new SolidColorBrush(Color.Parse(palette.Accent), 0.2);
        var none = new SolidColorBrush(Colors.Transparent);
        var edge = new SolidColorBrush(Color.Parse(palette.Ink), palette.Dark ? 0.30 : 0.24);
        resources["PanelEdge"] = edge;
        resources["PopupEdge"] = new SolidColorBrush(Color.Parse(palette.Ink), palette.Dark ? 0.46 : 0.32);
        resources["SelectedTool"] = chosen;
        resources["SelectedToolEdge"] = new SolidColorBrush(Color.Parse(palette.Accent), 0.70);
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            resources["ButtonBackground" + state] = state switch { "PointerOver" => hover, "Pressed" => pressed, _ => panel };
            resources["ButtonBorderBrush" + state] = state switch { "PointerOver" => muted, "Pressed" => ink, "Disabled" => none, _ => edge };
            resources["ButtonForeground" + state] = state == "Disabled" ? muted : ink;
        }
        // Fluent shares the text field brushes with NumericUpDown and its spinner.
        var field = resources[palette.Dark ? "Raised" : "Panel"];
        var accent = resources["Accent"];
        foreach (var prefix in new[] { "TextControl", "ComboBox", "CalendarDatePicker" })
        {
            resources[prefix + "Background"] = field;
            resources[prefix + "BackgroundPointerOver"] = field;
            resources[prefix + "BackgroundDisabled"] = panel;
            resources[prefix + "BorderBrush"] = edge;
            resources[prefix + "BorderBrushPointerOver"] = muted;
            resources[prefix + "BorderBrushDisabled"] = line;
            resources[prefix + "Foreground"] = ink;
            resources[prefix + "ForegroundDisabled"] = muted;
        }
        foreach (var prefix in new[] { "ComboBox", "CalendarDatePicker" })
        {
            resources[prefix + "BackgroundPressed"] = field;
            resources[prefix + "BorderBrushPressed"] = accent;
        }
        foreach (var key in new[] { "TextControlBackgroundFocused", "CalendarDatePickerBackgroundFocused", "ComboBoxBackgroundUnfocused" })
            resources[key] = field;
        resources["TextControlBorderBrushFocused"] = accent;
        resources["ComboBoxBackgroundBorderBrushFocused"] = accent;
        resources["ComboBoxBackgroundBorderBrushUnfocused"] = edge;
        foreach (var key in new[] { "TextControlForegroundFocused", "TextControlForegroundPointerOver", "ComboBoxForegroundFocused",
                     "ComboBoxForegroundFocusedPressed", "CalendarDatePickerTextForeground", "CalendarDatePickerCalendarGlyphForeground",
                     "ComboBoxDropDownGlyphForeground", "ComboBoxDropDownGlyphForegroundFocused", "ComboBoxDropDownGlyphForegroundFocusedPressed" })
            resources[key] = ink;
        foreach (var key in new[] { "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundFocused",
                     "TextControlPlaceholderForegroundPointerOver", "ComboBoxPlaceHolderForeground", "CalendarDatePickerTextForegroundDisabled" })
            resources[key] = muted;

        // Fluent also paints the month and year grids with the calendar border brush.
        resources["CalendarViewBackground"] = resources["Raised"];
        resources["CalendarViewBorderBrush"] = resources["Panel"];
        resources["CalendarViewForeground"] = ink;
        resources["CalendarViewCalendarItemForeground"] = ink;
        resources["CalendarViewOutOfScopeBackground"] = none;
        resources["CalendarViewOutOfScopeForeground"] = muted;
        resources["CalendarViewTodayForeground"] = resources["OnAccent"];
        resources["CalendarViewHoverBorderBrush"] = muted;
        resources["CalendarViewPressedBorderBrush"] = accent;
        foreach (var state in new[] { "", "Hover", "Pressed" })
            resources[$"CalendarViewSelected{state}BorderBrush"] = accent;
        foreach (var key in new[] { "ComboBoxDropDownBackground", "MenuFlyoutPresenterBackground", "FlyoutPresenterBackground" }) resources[key] = panel;
        foreach (var key in new[] { "ComboBoxDropDownBorderBrush", "MenuFlyoutPresenterBorderBrush", "ToolTipBorderBrush" }) resources[key] = line;
        resources["ToolTipBackground"] = new SolidColorBrush(Color.Parse(palette.Raised));
        foreach (var key in new[] { "ComboBoxItemBackground", "MenuFlyoutItemBackground" }) resources[key] = none;
        foreach (var key in new[] { "ComboBoxItemBackgroundPointerOver", "MenuFlyoutItemBackgroundPointerOver" }) resources[key] = hover;
        foreach (var key in new[] { "ComboBoxItemBackgroundPressed", "MenuFlyoutItemBackgroundPressed", "ComboBoxItemBackgroundSelectedPressed" }) resources[key] = pressed;
        resources["ComboBoxItemBackgroundSelected"] = chosen;
        resources["ComboBoxItemBackgroundSelectedPointerOver"] = new SolidColorBrush(Color.Parse(palette.Accent), 0.28);
        foreach (var key in new[] { "ComboBoxItemBorderBrushPointerOver", "ComboBoxItemBorderBrushPressed", "ComboBoxItemBorderBrushSelected",
                     "ComboBoxItemBorderBrushSelectedPointerOver", "ComboBoxItemBorderBrushSelectedPressed" }) resources[key] = none;
        foreach (var key in new[] { "ComboBoxItemForeground", "ComboBoxItemForegroundPointerOver", "ComboBoxItemForegroundPressed", "ComboBoxItemForegroundSelected",
                     "ComboBoxItemForegroundSelectedPointerOver", "ComboBoxItemForegroundSelectedPressed", "MenuFlyoutItemForeground",
                     "MenuFlyoutItemForegroundPointerOver", "MenuFlyoutItemForegroundPressed", "ToolTipForeground" }) resources[key] = ink;
        foreach (var key in new[] { "MenuFlyoutItemKeyboardAcceleratorTextForeground", "MenuFlyoutItemKeyboardAcceleratorTextForegroundPointerOver",
                     "MenuFlyoutItemKeyboardAcceleratorTextForegroundPressed" }) resources[key] = muted;
        resources["SystemAccentColor"] = Color.Parse(palette.Accent);
        resources["SystemAccentColorLight1"] = Color.Parse(palette.Accent);
        resources["SystemAccentColorDark1"] = Color.Parse(palette.Accent);
    }

    private static bool SystemIsDark() => Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark;
}
