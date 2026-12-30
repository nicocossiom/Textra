using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Textra.Engine.Tests;

/// <summary>
/// Names the app looks up by string at run time, checked against the repository's files without building the app:
/// every icon it asks for exists as an <c>Mdi.*</c> key, and every text key exists in both Strings.resx files. A
/// missing one only shows when that piece of UI opens (an empty icon, or the key instead of the text).
/// </summary>
public sealed partial class AppNamesTests
{
    private static readonly string Root = FindRoot();
    private static readonly string App = Path.Combine(Root, "src", "Textra.App");

    private static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Textra.slnx")))
                return d.FullName;
        throw new InvalidOperationException(
            "Textra.slnx not found above " + AppContext.BaseDirectory
        );
    }

    private static IEnumerable<(string File, string Text)> Sources(string pattern) =>
        Directory
            .EnumerateFiles(App, pattern, SearchOption.AllDirectories)
            .Where(f =>
                !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
            )
            .Select(f => (Path.GetRelativePath(Root, f), File.ReadAllText(f)));

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    /// <summary>The arguments of the call that opens at <paramref name="open"/> (the index of its "("), split at top-level commas.</summary>
    private static List<string> Arguments(string s, int open)
    {
        var args = new List<string>();
        var depth = 0;
        var start = open + 1;
        for (var i = open; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '"')
            {
                // a string, verbatim or not; interpolation holes are skipped with it
                var verbatim = i > 0 && s[i - 1] == '@';
                for (i++; i < s.Length && s[i] != '"'; i++)
                    if (!verbatim && s[i] == '\\')
                        i++;
                continue;
            }
            if (c == '\'')
            {
                for (i++; i < s.Length && s[i] != '\''; i++)
                    if (s[i] == '\\')
                        i++;
                continue;
            }
            if (c is '(' or '[' or '{')
                depth++;
            else if (c is ')' or ']' or '}')
            {
                if (--depth == 0)
                {
                    args.Add(s[start..i]);
                    return args;
                }
            }
            else if (c == ',' && depth == 1)
            {
                args.Add(s[start..i]);
                start = i + 1;
            }
        }
        return args;
    }

    [GeneratedRegex("\"([A-Z][A-Za-z0-9]*)\"")]
    private static partial Regex PascalLiteral();

    /// <summary>Calls whose argument at that position is an icon name (or an expression that chooses one).</summary>
    private static readonly (string Pattern, int Index)[] IconArguments =
    [
        (@"\bUi\.(Render|Icon|TextIcon|Button)\(", 0),
        (@"\bUi\.Entry\(", 1),
        (@"(?<![\w.])(CommandButton|Row|B)\(", 0),
        (@"(?<![\w.])(E|Option)\(", 1),
        (@"(?<![\w.])(O|S)\(", 3),
        (@"\ball\.Add\(new\(", 0),
    ];

    private static IEnumerable<(string Name, string Where)> UsedIcons()
    {
        foreach (var (file, text) in Sources("*.cs"))
        {
            foreach (var (pattern, index) in IconArguments)
            foreach (Match m in Regex.Matches(text, pattern))
            {
                var args = Arguments(text, m.Index + m.Length - 1);
                if (args.Count <= index)
                    continue;
                foreach (Match l in PascalLiteral().Matches(args[index]))
                    yield return (l.Groups[1].Value, $"{file}:{LineOf(text, m.Index)}");
            }
            // icon variables and the settings pages: (id, name, "Icon", keywords, page)
            foreach (
                Match m in Regex.Matches(
                    text,
                    @"\b(icon|idle)\s*=\s*([^;]+);|_sync\s*=\s*\([^,]+,\s*""(\w+)""|\(""\w+"", L\.T\(""Settings_\w+""\), ""(\w+)"""
                )
            )
            {
                var part = m.Groups[2].Success
                    ? m.Groups[2].Value
                    : $"\"{(m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value)}\"";
                foreach (Match l in PascalLiteral().Matches(part))
                    yield return (l.Groups[1].Value, $"{file}:{LineOf(text, m.Index)}");
            }
        }
        foreach (var (file, text) in Sources("*.axaml"))
        foreach (Match m in Regex.Matches(text, @"\{StaticResource Mdi\.(\w+)\}"))
            yield return (m.Groups[1].Value, $"{file}:{LineOf(text, m.Index)}");
    }

    [Fact]
    public void Every_icon_the_app_uses_exists()
    {
        var keys = Sources("*.axaml")
            .SelectMany(s =>
                Regex.Matches(s.Text, @"x:Key=""Mdi\.(\w+)""").Select(m => m.Groups[1].Value)
            )
            .ToHashSet();
        Assert.Contains("Topic", keys);
        var used = UsedIcons().ToList();
        Assert.True(
            used.Count > 100,
            $"Only {used.Count} icon uses found: the patterns of this test no longer match the code."
        );
        var missing = used.Where(u => !keys.Contains(u.Name))
            .Select(u => $"{u.Name} ({u.Where})")
            .Distinct()
            .ToList();
        Assert.True(missing.Count == 0, "Icons that do not exist:\n" + string.Join("\n", missing));
    }

    private static HashSet<string> ResourceKeys(string file) =>
        XDocument
            .Load(Path.Combine(App, "Strings", file))
            .Root!.Elements("data")
            .Select(d => (string)d.Attribute("name")!)
            .ToHashSet();

    [Fact]
    public void Every_text_key_the_app_uses_exists_in_both_languages()
    {
        var english = ResourceKeys("Strings.resx");
        var spanish = ResourceKeys("Strings.es.resx");
        var used = new List<(string Key, string Where)>();
        foreach (var (file, text) in Sources("*.cs"))
        // L.T("Key"), L.F("Key", …) and any literal that looks like a key, as in L.T(x ? "A_B" : "A_C");
        // Exclude environment variables and Avalonia template parts such as PART_TextBox.
        foreach (
            Match m in Regex.Matches(
                text,
                @"""(?!PART_)(?=[^""]*[a-z])([A-Z][A-Za-z0-9]*_[A-Za-z0-9_]*[A-Za-z0-9])"""
            )
        )
            used.Add((m.Groups[1].Value, $"{file}:{LineOf(text, m.Index)}"));
        foreach (var (file, text) in Sources("*.axaml"))
        foreach (Match m in Regex.Matches(text, @"\{l:[TF] (\w+)"))
            used.Add((m.Groups[1].Value, $"{file}:{LineOf(text, m.Index)}"));
        Assert.True(
            used.Count > 300,
            $"Only {used.Count} text keys found: the patterns of this test no longer match the code."
        );
        var missing = used.Where(u => !english.Contains(u.Key) || !spanish.Contains(u.Key))
            .Select(u =>
                $"{u.Key} ({u.Where}){(english.Contains(u.Key) ? " not in Strings.es.resx" : spanish.Contains(u.Key) ? " not in Strings.resx" : "")}"
            )
            .Distinct()
            .ToList();
        Assert.True(
            missing.Count == 0,
            "Text keys that do not exist:\n" + string.Join("\n", missing)
        );
    }
}
