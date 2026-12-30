using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Markdig.Syntax;
using Mermaider;
using Mermaider.Models;

namespace Textra.Engine;

/// <summary>
/// Mermaid diagrams: code blocks "```mermaid Figure caption". Mermaider draws them, in .NET, the same in the editor,
/// the help and the PDF. The text after "mermaid" is the caption; without one, the diagram has no number.
/// </summary>
public static class Diagrams
{
    public const string CodeLanguage = "mermaid";

    // Bounded render cache: Mermaider layout + SVG flattening is deterministic per (code, flat, ui-language for errors).
    private const int MaxCacheEntries = 256;
    private static readonly ConcurrentDictionary<(string Code, bool Flat, string Language, string? Background, string? Foreground), (string? Svg, Error? Error)> Cache = new();

    public static bool IsDiagram(Block b) => b is FencedCodeBlock f && string.Equals(f.Info, CodeLanguage, StringComparison.OrdinalIgnoreCase);

    public static string Code(FencedCodeBlock f) => f.Lines.ToString();

    public static string Caption(FencedCodeBlock f) => (f.Arguments ?? "").Trim();

    /// <summary>An error of a diagram: line within the code (from 1, 0 if unknown) and a one-line message.</summary>
    public sealed record Error(int Line, string Message, string Text);

    // font of the diagrams' text: the PDF's and the help's (Segoe UI) have widths close to the ones Mermaider measures
    private const string Font = "Segoe UI";

    private static readonly RenderOptions NormalOptions = new()
    {
        Font = Font,
        // in the help the colors come from the theme variables (light or dark); in the PDF, fixed on white
        Bg = "#FFFFFF",
        Fg = "#191919",
        Line = "#666666",
        Elevation = 1,
        Limits = ResourceLimits.Default with { RenderDeadline = TimeSpan.FromSeconds(3) },
    };

    private static readonly RenderOptions FlatOptions = NormalOptions with { Elevation = 0 };

    /// <summary>SVG of the diagram. With <paramref name="flat"/>, no CSS variables or color-mix(): for Typst.</summary>
    public static (string? Svg, Error? Error) Draw(string code, bool flat = false, string? background = null, string? foreground = null)
    {
        var key = (code, flat, L.Language, background, foreground);
        if (Cache.TryGetValue(key, out var cached)) return cached;
        (string? Svg, Error? Error) result;
        try
        {
            var options = flat ? FlatOptions : NormalOptions;
            if (background != null && foreground != null)
                options = options with { Bg = background, Fg = foreground, Line = foreground };
            var svg = MermaidRenderer.RenderSvg(code, options);
            result = (flat ? Flatten(svg) : svg, null);
        }
        catch (MermaidParseException e)
        {
            // Mermaider's detail (in English) goes in parentheses, as is
            var detail = string.Join("; ", new[] { e.Problem, e.Expected is { Length: > 0 } x ? "expected " + x : null }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var message = (e.SourceLine is { Length: > 0 } t ? L.F("Diagram_NotUnderstoodLine", t) : L.T("Diagram_NotUnderstood"))
                + (detail.Length > 0 ? $" ({detail})." : ".");
            result = (null, new Error(e.Line ?? 0, message, e.SourceLine ?? ""));
        }
        catch (Exception e) when (e is MermaidRenderException or MermaidSvgException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            result = (null, new Error(0, L.F("Diagram_CannotDraw", e.Message.Split('\n')[0]), ""));
        }
        if (Cache.Count >= MaxCacheEntries) Cache.Clear();
        Cache[key] = result;
        return result;
    }

    // ------------------------------------------------------------------ flat SVG for Typst

    private static readonly Regex Declaration = new(@"(--[\w-]+)\s*:\s*([^;]+?)\s*(?:;|$)", RegexOptions.Compiled);
    private static readonly Regex SvgBlock = new(@"\bsvg\s*\{([^}]*)\}", RegexOptions.Compiled);
    private static readonly Regex RootStyleAttr = new(@"^<svg\b[^>]*\bstyle=""([^""]*)""", RegexOptions.Compiled);
    private static readonly Regex StyleTag = new(@"<style>.*?</style>", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex FontRules = new(@"(?m)^\s*(text|\.mono)\s*\{[^}]*\}", RegexOptions.Compiled);
    private static readonly Regex VarOrMixAttr = new(@"(\s[\w:-]+="")([^""]*(?:var\(|color-mix\()[^""]*)""", RegexOptions.Compiled);
    private static readonly Regex StripRootStyle = new(@"^(<svg\b[^>]*?)\s+style=""[^""]*""", RegexOptions.Compiled);
    private static readonly Regex ColorMixWeight = new(@"^(.*?)\s+([\d.]+)%$", RegexOptions.Compiled);
    private static readonly Regex RemSize = new(@"^([\d.]+)rem$", RegexOptions.Compiled);
    private static readonly Regex RgbColor = new(@"^rgba?\(\s*([\d.]+)[\s,]+([\d.]+)[\s,]+([\d.]+)(?:[\s,/]+([\d.]+))?\s*\)$", RegexOptions.Compiled);

    /// <summary>
    /// Replaces CSS variables and color-mix() with fixed colors and removes shadows and rules that Typst's SVG does not
    /// understand. The result looks the same on a white background.
    /// </summary>
    public static string Flatten(string svg)
    {
        var vars = new Dictionary<string, string>();
        // first those of the root element (style="--bg:…"), then the derived ones of the sheet's "svg { … }" block
        var root = RootStyleAttr.Match(svg);
        if (root.Success) foreach (Match d in Declaration.Matches(root.Groups[1].Value)) vars[d.Groups[1].Value] = d.Groups[2].Value;
        var leaf = SvgBlock.Match(svg);
        if (leaf.Success) foreach (Match d in Declaration.Matches(leaf.Groups[1].Value)) vars.TryAdd(d.Groups[1].Value, d.Groups[2].Value);

        var evaluator = new Evaluator(vars);

        // the style sheet: only the font; variables and shadows out
        var result = StyleTag.Replace(svg, m =>
        {
            var rules = FontRules.Matches(m.Value).Select(r => r.Value.Trim());
            return "<style>\n  " + string.Join("\n  ", rules) + "\n</style>";
        });
        // attributes with var( or color-mix(
        result = VarOrMixAttr.Replace(result, m => m.Groups[1].Value + evaluator.Evaluate(m.Groups[2].Value) + "\"");
        // the root's style is no longer needed
        result = StripRootStyle.Replace(result, "$1");
        return result;
    }

    /// <summary>Evaluates var(--x, fallback), color-mix(in srgb, A n%, B) and rem sizes to px.</summary>
    private sealed class Evaluator(Dictionary<string, string> vars)
    {
        private int _depth;

        public string Evaluate(string expr)
        {
            if (++_depth > 40) return expr;
            try
            {
                var s = new StringBuilder();
                var i = 0;
                while (i < expr.Length)
                {
                    if (Starts(expr, i, "var(") || Starts(expr, i, "color-mix("))
                    {
                        var opens = expr.IndexOf('(', i);
                        var closing = ClosingParen(expr, opens);
                        var inside = expr[(opens + 1)..closing];
                        s.Append(Starts(expr, i, "var(") ? Variable(inside) : ColorMix(inside));
                        i = closing + 1;
                    }
                    else s.Append(expr[i++]);
                }
                return Rem(s.ToString().Trim());
            }
            finally { _depth--; }
        }

        private static bool Starts(string s, int i, string t) => string.CompareOrdinal(s, i, t, 0, t.Length) == 0;

        private static int ClosingParen(string s, int opens)
        {
            var level = 0;
            for (var j = opens; j < s.Length; j++)
            {
                if (s[j] == '(') level++;
                else if (s[j] == ')' && --level == 0) return j;
            }
            return s.Length - 1;
        }

        /// <summary>Parts separated by top-level commas.</summary>
        private static List<string> Parts(string s)
        {
            var parts = new List<string>();
            var level = 0;
            var from = 0;
            for (var j = 0; j < s.Length; j++)
            {
                if (s[j] == '(') level++;
                else if (s[j] == ')') level--;
                else if (s[j] == ',' && level == 0) { parts.Add(s[from..j].Trim()); from = j + 1; }
            }
            parts.Add(s[from..].Trim());
            return parts;
        }

        private string Variable(string inside)
        {
            var parts = Parts(inside);
            var name = parts[0];
            if (vars.TryGetValue(name, out var v)) return Evaluate(v);
            return parts.Count > 1 ? Evaluate(string.Join(", ", parts.Skip(1))) : "#000000";
        }

        private string ColorMix(string inside)
        {
            var parts = Parts(inside);
            if (parts.Count < 3) return "#000000";
            (Rgba Color, double? Weight) Read(string p)
            {
                var m = ColorMixWeight.Match(p);
                var color = Evaluate(m.Success ? m.Groups[1].Value : p);
                return (Rgba.Read(color), m.Success ? double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 100 : null);
            }
            var (a, pa) = Read(parts[1]);
            var (b, pb) = Read(parts[2]);
            var wa = pa ?? (pb is { } x ? 1 - x : 0.5);
            return Rgba.Mix(a, b, wa).Css();
        }

        private static string Rem(string value) => RemSize.Replace(value, m =>
            (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 16).ToString("0.##", CultureInfo.InvariantCulture) + "px");
    }

    private readonly record struct Rgba(double R, double G, double B, double A)
    {
        public static Rgba Read(string c)
        {
            c = c.Trim();
            if (c.Equals("transparent", StringComparison.OrdinalIgnoreCase)) return new(0, 0, 0, 0);
            if (c.StartsWith('#'))
            {
                var h = c[1..];
                if (h.Length is 3 or 4) h = string.Concat(h.Select(x => $"{x}{x}"));
                int Byte(int i) => int.Parse(h.Substring(i, 2), NumberStyles.HexNumber);
                if (h.Length >= 6) return new(Byte(0), Byte(2), Byte(4), h.Length == 8 ? Byte(6) / 255.0 : 1);
            }
            var rgb = RgbColor.Match(c);
            if (rgb.Success)
            {
                double N(int g) => double.Parse(rgb.Groups[g].Value, CultureInfo.InvariantCulture);
                return new(N(1), N(2), N(3), rgb.Groups[4].Success ? N(4) : 1);
            }
            return c.ToLowerInvariant() switch
            {
                "white" => new(255, 255, 255, 1),
                "none" => new(0, 0, 0, 0),
                _ => new(0, 0, 0, 1),
            };
        }

        /// <summary>color-mix in sRGB with premultiplied alpha, as CSS does.</summary>
        public static Rgba Mix(Rgba a, Rgba b, double wa)
        {
            var wb = 1 - wa;
            var alpha = a.A * wa + b.A * wb;
            if (alpha <= 0) return new(0, 0, 0, 0);
            double C(double x, double y) => (x * a.A * wa + y * b.A * wb) / alpha;
            return new(C(a.R, b.R), C(a.G, b.G), C(a.B, b.B), alpha);
        }

        public string Css()
        {
            int N(double x) => (int)Math.Round(Math.Clamp(x, 0, 255));
            return A >= 0.999
                ? $"#{N(R):X2}{N(G):X2}{N(B):X2}"
                : $"rgba({N(R)},{N(G)},{N(B)},{A.ToString("0.###", CultureInfo.InvariantCulture)})";
        }
    }
}
