using System.Globalization;
using System.Resources;

namespace Textra.Engine;

/// <summary>
/// The Engine's messages in the UI language (CultureInfo.CurrentUICulture, which the app sets): problem messages, fix
/// names, errors. The words live in Strings/Strings.resx (English) and Strings/Strings.es.resx (Spanish). The text of
/// the help and the PDF follows the manual's language instead: see <see cref="ManualWords"/>.
/// </summary>
internal static class L
{
    private static readonly ResourceManager Words = new("Textra.Engine.Strings.Strings", typeof(L).Assembly);

    /// <summary>"es" or "en": the UI language.</summary>
    public static string Language => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es" ? "es" : "en";

    /// <summary>The word for a key in the UI language; the key itself if it is missing.</summary>
    public static string T(string key)
    {
        try { return Words.GetString(key, CultureInfo.CurrentUICulture) ?? key; }
        catch (MissingManifestResourceException) { return key; }
    }

    /// <summary>The word for a key with its {0}, {1}… filled in.</summary>
    public static string F(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
}
