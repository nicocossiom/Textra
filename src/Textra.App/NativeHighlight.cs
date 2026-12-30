using System.Collections.Concurrent;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;
using Textra.App.Theme;

namespace Textra.App;

internal static class NativeHighlight
{
    private const int MaxCachedGrammars = 6;
    private sealed record GrammarEntry(string Scope, Registry Registry, IGrammar? Grammar);

    // Prevent shell heredoc rules or cross-language references from pulling in
    // Markdown and all ~69 bundled grammars for a single code block.
    private sealed class IsolatedRegistryOptions(RegistryOptions inner, string primaryScope) : IRegistryOptions
    {
        public TextMateSharp.Internal.Types.IRawGrammar GetGrammar(string scope)
        {
            if (scope == primaryScope) return inner.GetGrammar(scope);
            if (primaryScope == "source.shell" || scope == "text.html.markdown") return null!;
            return inner.GetGrammar(scope);
        }

        public ICollection<string> GetInjections(string scope) => inner.GetInjections(scope);
        public TextMateSharp.Themes.IRawTheme GetTheme(string scope) => inner.GetTheme(scope);
        public TextMateSharp.Themes.IRawTheme GetDefaultTheme() => inner.GetDefaultTheme();
    }

    static readonly Lock Sync = new();
    static readonly Dictionary<ThemeName, RegistryOptions> SharedOptions = [];
    static readonly Dictionary<string, LinkedListNode<GrammarEntry>> GrammarMap = new(StringComparer.Ordinal);
    static readonly LinkedList<GrammarEntry> GrammarOrder = [];
    static readonly ConcurrentDictionary<string, string?> ScopeCache = new(StringComparer.Ordinal);
    static Dictionary<string, string>? CachedLanguageIds;
    static string[]? CachedEditorLanguages;
    static WebTheme? CachedThemeKey;
    static ThemePalette? CachedThemePalette;

    internal static RegistryOptions GetRegistryOptions(ThemeName theme)
    {
        lock (Sync)
        {
            if (!SharedOptions.TryGetValue(theme, out var options))
                SharedOptions[theme] = options = new RegistryOptions(theme);
            return options;
        }
    }

    static Dictionary<string, string> GetLanguageIds()
    {
        if (CachedLanguageIds != null) return CachedLanguageIds;
        var options = GetRegistryOptions(ThemeName.DarkPlus);
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var available = options.GetAvailableLanguages();
        // Prefer canonical IDs over ambiguous aliases and file extensions.
        foreach (var language in available) ids[language.Id] = language.Id;
        foreach (var language in available)
            foreach (var alias in language.Aliases ?? [])
                ids.TryAdd(alias, language.Id);
        return CachedLanguageIds = ids;
    }

    internal static IReadOnlyList<string> LanguagesForEditor()
    {
        lock (Sync)
        {
            return CachedEditorLanguages ??= GetLanguageIds().Values.Append("mermaid").Distinct().Order().ToArray();
        }
    }

    private sealed class ThemePalette(WebTheme theme)
    {
        private static IBrush Ink(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
        private readonly IBrush keyword = Ink(theme.Syntax.Keyword);
        private readonly IBrush type = Ink(theme.Syntax.Type);
        private readonly IBrush function = Ink(theme.Syntax.Function);
        private readonly IBrush literal = Ink(theme.Syntax.Literal);
        private readonly IBrush str = Ink(theme.Syntax.String);
        private readonly IBrush comment = Ink(theme.Colors.Muted);
        private readonly IBrush variable = Ink(theme.Colors.Dark ? "#AFCBE1" : "#274D70");

        public IBrush? Match(IList<string> scopes)
        {
            for (int i = scopes.Count - 1; i >= 0; i--)
            {
                var s = scopes[i];
                if (s.StartsWith("comment.")) return comment;
                if (s.StartsWith("string.")) return str;
                if (s.StartsWith("constant.")) return literal;
                if (s.StartsWith("keyword.") || s.StartsWith("storage.")) return keyword;
                if (s.StartsWith("entity.name.function") || s.StartsWith("support.function")) return function;
                if (s.StartsWith("entity.name.type") || s.StartsWith("support.type") || s.StartsWith("variable.other.object")) return type;
                if (s.StartsWith("variable.")) return variable;
            }
            return null;
        }
    }

    internal static string? ResolveScope(string fence) => ScopeCache.GetOrAdd(fence, static raw =>
    {
        var name = raw.Trim().ToLowerInvariant();
        if (name.StartsWith("language-", StringComparison.Ordinal))
            name = name["language-".Length..];
        else if (name.StartsWith("lang-", StringComparison.Ordinal))
            name = name["lang-".Length..];

        // Common Markdown spellings missing from the bundled grammar metadata.
        var key = name switch
        {
            "python2" or "python3" or "py2" or "py3" => "python",
            "c-sharp" or "cshar" => "csharp",
            "f-sharp" => "fsharp",
            "node" or "nodejs" or "node.js" => "javascript",
            "shell" or "console" or "shell-session" => "shellscript",
            "pwsh" => "powershell",
            "golang" => "go",
            "nuspec" or "csproj" or "fsproj" or "vbproj" or "msbuild" or "props" or "targets" or "xaml" or "axaml" or "nuget.config" => "xml",
            "appsettings.json" => "jsonc",
            "objc" => "objective-c",
            "vbnet" or "vb.net" => "vb",
            "dotnetcli" or "dotnet" => "shellscript",
            _ => name
        };
        lock (Sync)
        {
            var options = GetRegistryOptions(ThemeName.DarkPlus);
            var ids = GetLanguageIds();
            return ids.TryGetValue(key, out var id)
                ? options.GetScopeByLanguageId(id)
                : options.GetScopeByExtension("." + key.TrimStart('.'));
        }
    });

    internal readonly record struct Token(int Start, int Length, IBrush Ink);

    internal static List<Token> Tokenize(string code, string? language, WebTheme palette)
    {
        if (string.IsNullOrWhiteSpace(language) || language.Length > 40 || code.Length > 32000) return [];
        var scope = ResolveScope(language);
        if (scope == null) return [];
        lock (Sync)
        {
            GrammarEntry entry;
            if (GrammarMap.TryGetValue(scope, out var existing))
            {
                GrammarOrder.Remove(existing);
                GrammarOrder.AddFirst(existing);
                entry = existing.Value;
            }
            else
            {
                var options = GetRegistryOptions(ThemeName.DarkPlus);
                var registry = new Registry(new IsolatedRegistryOptions(options, scope));
                var loaded = registry.LoadGrammar(scope);
                entry = new GrammarEntry(scope, registry, loaded);
                var node = new LinkedListNode<GrammarEntry>(entry);
                GrammarOrder.AddFirst(node);
                GrammarMap[scope] = node;
                while (GrammarMap.Count > MaxCachedGrammars && GrammarOrder.Last is { } oldest)
                {
                    GrammarOrder.RemoveLast();
                    GrammarMap.Remove(oldest.Value.Scope);
                }
            }
            var grammar = entry.Grammar;
            if (grammar == null) return [];
            if (!ReferenceEquals(CachedThemeKey, palette) || CachedThemePalette == null)
            {
                CachedThemeKey = palette;
                CachedThemePalette = new ThemePalette(palette);
            }
            var theme = CachedThemePalette;
            IStateStack? state = null;
            List<Token> tokens = [];
            int offset = 0;
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            foreach (var raw in code.Split('\n'))
            {
                if (raw.Length > 2048 || elapsed.ElapsedMilliseconds > 500 || tokens.Count > 4096) break;
                var line = raw.TrimEnd('\r');
                var result = grammar.TokenizeLine(line, state, TimeSpan.FromMilliseconds(50));
                state = result.RuleStack;
                foreach (var token in result.Tokens)
                {
                    var end = Math.Min(line.Length, token.EndIndex);
                    if (end > token.StartIndex && theme.Match(token.Scopes) is { } brush)
                        tokens.Add(new(offset + token.StartIndex, end - token.StartIndex, brush));
                }
                offset += raw.Length + 1;
            }
            return tokens;
        }
    }
}
