using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// Windows' spell checker (the same one the browser uses), with the language dictionaries installed on the system.
/// Each thread creates its own: COM objects are not shared between threads.
/// </summary>
public sealed class WindowsSpellChecker : ISpellCheck
{
    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        IEnumString SupportedLanguages { get; }
        [return: MarshalAs(UnmanagedType.Bool)] bool IsSupported([MarshalAs(UnmanagedType.LPWStr)] string language);
        ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string language);
    }

    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        string LanguageTag { [return: MarshalAs(UnmanagedType.LPWStr)] get; }
        IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
        IEnumString Suggest([MarshalAs(UnmanagedType.LPWStr)] string word);
    }

    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        [PreserveSig] int Next(out ISpellingError? error);
    }

    [ComImport, Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellingError
    {
        uint StartIndex { get; }
        uint Length { get; }
        int CorrectiveAction { get; }
        string Replacement { [return: MarshalAs(UnmanagedType.LPWStr)] get; }
    }

    [ComImport, Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC")]
    private class SpellCheckerFactory;

    [ThreadStatic] private static Dictionary<string, ISpellChecker?>? _perThread;
    private readonly string _language;

    public WindowsSpellChecker(string language = "es-ES") => _language = language;

    private ISpellChecker? SpellChecker()
    {
        if (!OperatingSystem.IsWindows()) return null;
        _perThread ??= [];
        if (_perThread.TryGetValue(_language, out var c)) return c;
        try
        {
            var factory = (ISpellCheckerFactory)new SpellCheckerFactory();
            c = factory.IsSupported(_language) ? factory.CreateSpellChecker(_language) : null;
        }
        catch (COMException) { c = null; }
        return _perThread[_language] = c;
    }

    /// <summary>Whether the system has the language's dictionary.</summary>
    public bool Available => SpellChecker() != null;

    // Bounded caches so long sessions across large manuals never retain tens of thousands of full paragraphs or suggestions.
    private const int MaxCheckedEntries = 8_000;
    private const int MaxSuggestedEntries = 4_000;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), (int, int)[]> Checked = new();

    public IEnumerable<(int Start, int Length)> Errors(string text)
    {
        if (!OperatingSystem.IsWindows() || text.Length == 0) return [];
        if (Checked.TryGetValue((_language, text), out var known)) return known;
        var c = SpellChecker();
        if (c == null) return [];
        var list = new List<(int, int)>();
        IEnumSpellingError? errors = null;
        try
        {
            errors = c.Check(text);
            while (errors.Next(out var e) == 0 && e != null)
            {
                try { list.Add(((int)e.StartIndex, (int)e.Length)); }
                finally { Marshal.FinalReleaseComObject(e); }
            }
        }
        finally
        {
            if (errors != null) Marshal.FinalReleaseComObject(errors);
        }
        if (Checked.Count >= MaxCheckedEntries) Checked.Clear();
        return Checked[(_language, text)] = list.Count == 0 ? [] : [.. list];
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), string[]> Suggested = new();

    public IReadOnlyList<string> Suggestions(string word)
    {
        if (!OperatingSystem.IsWindows()) return [];
        if (Suggested.TryGetValue((_language, word), out var cached)) return cached;
        var result = Fetch(word);
        if (Suggested.Count >= MaxSuggestedEntries) Suggested.Clear();
        return Suggested[(_language, word)] = result.Count == 0 ? [] : [.. result];
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private List<string> Fetch(string word)
    {
        var c = SpellChecker();
        if (c == null) return [];
        var list = new List<string>();
        IEnumString? e = null;
        try
        {
            e = c.Suggest(word);
            var one = new string[1];
            while (list.Count < 5 && e.Next(1, one, IntPtr.Zero) == 0) list.Add(one[0]);
        }
        finally
        {
            if (e != null) Marshal.FinalReleaseComObject(e);
        }
        return list;
    }
}
