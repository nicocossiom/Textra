namespace Textra.App.Theme;

/// <summary>One projection of the desktop palette for HTML preview and editor syntax.</summary>
internal sealed class WebTheme(Palette palette)
{
    public string Selection => Themes.AccentSelection ? palette.Accent + "6B" : palette.Ink + "2E";

    // Functions, keywords, strings, literals and types share a palette across both editors.
    private readonly (string Function, string Keyword, string String, string Literal, string Type) _syntax = palette.Id switch
    {
        "dracula" => ("#9CE6FF", "#FF91D5", "#F1FA8C", "#BD93F9", "#63ED96"),
        "monokai" => ("#A6E22E", "#FF709E", "#E6DB74", "#C5A3FF", "#66D9EF"),
        "tokyo-night" => ("#82AAFF", "#C099FF", "#C3E88D", "#FF966C", "#4FD6BE"),
        "solarized-dark" => ("#77BBED", "#F396C0", "#B6CD55", "#FF9969", "#57D1C4"),
        "solarized-light" => ("#155F97", "#A82F68", "#516A03", "#A04218", "#006E69"),
        "black" => ("#FFE097", "#D5ACFF", "#A7DF92", "#FFAB80", "#65DDCF"),
        _ when palette.Dark => ("#E9D995", "#D5ACFF", "#A9D894", "#FFBA85", "#71D5E4"),
        _ => ("#135EAC", "#7636A3", "#126947", "#98430E", "#006776")
    };

    internal Palette Colors => palette;
    internal (string Function, string Keyword, string String, string Literal, string Type) Syntax => _syntax;

    private string Variables(string background) => $$"""
        --background: {{background}}; --ink: {{palette.Ink}}; --muted: {{palette.Muted}};
        --line: {{palette.Line}}; --raised: {{palette.Raised}}; --accent: {{palette.Accent}};
        --gutter: {{palette.Panel}}; --selection: {{Selection}}; --radius: 8px; --control-gap: 6px;
        --syntax-blue: {{(palette.Dark ? "#86C5FF" : "#135EAC")}};
        --syntax-function: {{_syntax.Function}};
        --syntax-purple: {{_syntax.Keyword}};
        --syntax-green: {{_syntax.String}};
        --syntax-orange: {{_syntax.Literal}};
        --syntax-teal: {{_syntax.Type}};
        color-scheme: {{(palette.Dark ? "dark" : "light")}};
        """;

    public string PageStyle() =>
        $"<style>html:root {{ {Variables(palette.Canvas)} background:var(--background);color:var(--ink) }}</style>";

}
