using System.Collections.Concurrent;
using System.Globalization;
using System.Resources;
using Avalonia.Markup.Xaml;

namespace Textra.App;

/// <summary>
/// The app's UI language and its words. The words live in Strings/Strings.resx (English) and Strings/Strings.es.resx
/// (Spanish). The language is the one chosen in the app, kept in
/// %LocalAppData%\Textra.Desktop\language.txt ("en" or "es"); otherwise Windows' own (Spanish for Spanish,
/// English for everything else). TEXTRA_LANGUAGE overrides both (the UI tests run in Spanish).
/// </summary>
public static class L
{
    private static readonly ResourceManager Words = new("Textra.App.Strings.Strings", typeof(L).Assembly);
    private static readonly ConcurrentDictionary<(string Key, string Lang), string> NativeCache = new();
    private static readonly CultureInfo EnCulture = CultureInfo.GetCultureInfo("en");
    private static readonly CultureInfo EsCulture = CultureInfo.GetCultureInfo("es");

    /// <summary>Saved language preference.</summary>
    public static string ChoiceFile { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Textra.Desktop", "language.txt");

    /// <summary>"en" or "es".</summary>
    public static string Language { get; private set; } = "en";

    /// <summary>Reads the language choice and sets the UI culture; call once at start-up, before any window.</summary>
    public static void Init()
    {
        Language = Read();
        var culture = CultureInfo.GetCultureInfo(Language);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    private static string Read()
    {
        if (Environment.GetEnvironmentVariable("TEXTRA_LANGUAGE") is ("en" or "es") and var forced) return forced;
        try
        {
            if (File.Exists(ChoiceFile) && File.ReadAllText(ChoiceFile).Trim() is ("en" or "es") and var chosen) return chosen;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "es" ? "es" : "en";
    }

    /// <summary>Keeps the choice for the next start.</summary>
    public static void Choose(string language)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ChoiceFile)!);
        File.WriteAllText(ChoiceFile, language);
    }

    /// <summary>The word for a key in the UI language; the key itself if it is missing (a test checks none is).</summary>
    internal static string Native(string key, string? language = null)
    {
        var lang = language == null ? Language : language.StartsWith("es", StringComparison.Ordinal) ? "es" : "en";
        return NativeCache.GetOrAdd((key, lang), static pair =>
            Words.GetString("Native_" + pair.Key, pair.Lang == "es" ? EsCulture : EnCulture) ?? pair.Key);
    }

    public static string T(string key)
    {
        try { return Words.GetString(key, CultureInfo.CurrentUICulture) ?? key; }
        catch (MissingManifestResourceException) { return key; }
    }

    /// <summary>The word for a key with its {0}, {1}… filled in.</summary>
    public static string F(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
}

/// <summary>A word in XAML: <c>Text="{l:T Settings_Title}"</c> with <c>xmlns:l="using:Textra.App"</c>.</summary>
public sealed class TExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Key);
}
