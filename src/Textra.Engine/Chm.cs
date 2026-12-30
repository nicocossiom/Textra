using System.Diagnostics;
using System.Net;
using System.Text;

namespace Textra.Engine;

/// <summary>
/// The help as a CHM file (Microsoft HTML Help), for applications that still open one. The same pages as the HTML
/// help, without its contents and search (the CHM viewer has its own), compiled with hhc.exe from HTML Help Workshop.
/// </summary>
public static class Chm
{
    static Chm() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>hhc.exe: given by TEXTRA_HHC, where HTML Help Workshop installs it, or on the PATH; null if none.</summary>
    public static string? Compiler()
    {
        string?[] candidates =
        [
            Environment.GetEnvironmentVariable("TEXTRA_HHC"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "HTML Help Workshop",
                "hhc.exe"
            ),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "HTML Help Workshop",
                "hhc.exe"
            ),
            Path.Combine(AppContext.BaseDirectory, "hhc.exe"),
        ];
        if (candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c) && File.Exists(c)) is { } found)
            return found;
        foreach (
            var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(
                Path.PathSeparator
            )
        )
            if (folder.Length > 0 && File.Exists(Path.Combine(folder, "hhc.exe")))
                return Path.Combine(folder, "hhc.exe");
        return null;
    }

    private static string E(string s) => WebUtility.HtmlEncode(s);

    /// <summary>The file and window language of the CHM (LCID) for the manual's language.</summary>
    private static string Language(ManualWords w) =>
        w.Language == "es" ? "0xc0a Spanish (International Sort)" : "0x409 English (United States)";

    /// <summary>
    /// Writes the HTML Help project (pages, images, contents, index and .hhp) in the manual's chm-work folder and returns
    /// the .hhp file. The project files are in Windows-1252, as hhc.exe reads them; the pages in UTF-8.
    /// </summary>
    /// <summary>Before the page is drawn: the theme chosen in an earlier page, so that it does not flash.</summary>
    private static readonly string ThemeAtStart = Html.Resource("chm-theme.js");

    /// <summary>The contents button (Material Design Icons' "file tree").</summary>
    private const string SideIcon =
        "<svg viewBox=\"0 0 24 24\" aria-hidden=\"true\"><path d=\"M3,3H9V7H3V3M15,10H21V14H15V10M15,17H21V21H15V17M13,13H7V18H13V20H7L5,20V9H7V11H13V13Z\"/></svg>";

    /// <summary>A moon (to go dark) and a sun (to go light), Material Design Icons.</summary>
    internal const string ThemeIcons =
        "<svg class=\"moon\" viewBox=\"0 0 24 24\" aria-hidden=\"true\"><path d=\"M17.75,4.09L15.22,6.03L16.13,9.09L13.5,7.28L10.87,9.09L11.78,6.03L9.25,4.09L12.44,4L13.5,1L14.56,4L17.75,4.09M21.25,11L19.61,12.25L20.2,14.23L18.5,13.06L16.8,14.23L17.39,12.25L15.75,11L17.81,10.95L18.5,9L19.19,10.95L21.25,11M18.97,15.95C19.8,15.87 20.69,17.05 20.16,17.8C19.84,18.25 19.5,18.67 19.08,19.07C15.17,23 8.84,23 4.94,19.07C1.03,15.17 1.03,8.83 4.94,4.93C5.34,4.53 5.76,4.17 6.21,3.85C6.96,3.32 8.14,4.21 8.06,5.04C7.79,7.9 8.75,10.87 10.95,13.06C13.14,15.26 16.1,16.22 18.97,15.95Z\"/></svg>"
        + "<svg class=\"sun\" viewBox=\"0 0 24 24\" aria-hidden=\"true\"><path d=\"M12,8A4,4 0 0,0 8,12A4,4 0 0,0 12,16A4,4 0 0,0 16,12A4,4 0 0,0 12,8M12,18A6,6 0 0,1 6,12A6,6 0 0,1 12,6A6,6 0 0,1 18,12A6,6 0 0,1 12,18M20,8.69V4H15.31L12,0.69L8.69,4H4V8.69L0.69,12L4,15.31V20H8.69L12,23.31L15.31,20H20V15.31L23.31,12L20,8.69Z\"/></svg>";

    /// <summary>Links to web pages open outside the help; without scripts, in a window of their own.</summary>
    private static string ExternalInNewWindow(string html) =>
        System.Text.RegularExpressions.Regex.Replace(html, @"<a href=""(https?:|mailto:)", "<a target=\"_blank\" href=\"$1");

    public static string Prepare(Manual m, string chmFile, string? workFolder = null)
    {
        var work = workFolder ?? Path.Combine(m.Project.OutputFolder, m.Name, "chm-work");
        if (Directory.Exists(work))
            Directory.Delete(work, true);
        Directory.CreateDirectory(Path.Combine(work, "resources"));
        var w = ManualWords.For(m.Config.Language);
        var files = new List<string>();

        void Copy(string from, string to)
        {
            var d = Path.Combine(work, to.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(d)!);
            File.Copy(from, d, true);
            files.Add(to);
        }

        var images = Path.Combine(m.Docs, "images");
        if (Directory.Exists(images))
            foreach (var f in Directory.EnumerateFiles(images, "*", SearchOption.AllDirectories))
                Copy(f, Path.GetRelativePath(m.Docs, f).Replace('\\', '/'));
        foreach (var image in Html.SharedImages(m))
            Copy(m.FilePath(image), Paths.Output(image));
        File.WriteAllText(Path.Combine(work, "resources", "chm.css"), Html.Resource("chm.css"));
        File.WriteAllText(Path.Combine(work, "resources", "chm.js"), Html.Resource("chm.js"));
        files.Add("resources/chm.css");
        files.Add("resources/chm.js");
        File.WriteAllBytes(Path.Combine(work, "resources", "textra-logo.png"), ProjectTemplate.Binary("textra-logo.png"));
        files.Add("resources/textra-logo.png");

        for (var i = 0; i < m.Pages.Count; i++)
        {
            var p = m.Pages[i];
            var root = string.Concat(
                Enumerable.Repeat("../", p.Topic.HtmlPage.Count(c => c == '/'))
            );
            string Step(int j, string text, bool next) =>
                j >= 0 && j < m.Pages.Count
                    ? $"<a class=\"{(next ? "next" : "previous")}\" href=\"{E(Paths.Relative(p.Topic.HtmlPage, m.Pages[j].Topic.HtmlPage))}\">"
                        + (next ? "" : Html.ArrowLeft) + $"<span><small>{text}</small>{E(m.Pages[j].Topic.Title)}</span>" + (next ? Html.ArrowRight : "") + "</a>"
                    : "";
            var nav = new StringBuilder();
            Html.Index(nav, m, m.Roots, p);
            var html = $"""
                <!DOCTYPE html>
                <html lang="{w.Language}">
                <head>
                <meta http-equiv="X-UA-Compatible" content="IE=edge">
                <meta charset="utf-8">
                <title>{E(p.Topic.Title)}</title>
                <link rel="stylesheet" href="{root}resources/chm.css">
                <script>{ThemeAtStart}</script>
                </head>
                <body>
                <div id="top"><a id="side-toggle" href="#" title="{w.Contents}">{SideIcon}</a><img class="mark" src="{root}resources/textra-logo.png" alt="Textra"><span class="title">{E(m.Config.HelpTitle)}</span>{(m.Config.Document.Classification is { Length: > 0 } c ? $"<span class=\"classification\">{E(c)}</span>" : "")}<a id="theme" href="#" title="{w.Theme}">{ThemeIcons}</a></div>
                <div id="side">{nav}</div>
                <div id="main"><div id="page">
                {Html.Crumbs(m, p)}
                {ExternalInNewWindow(Html.Body(m, p, site: true))}
                <div class="steps">{Step(i - 1, w.Previous, false)}{Step(i + 1, w.Next, true)}</div>
                </div></div>
                <script src="{root}resources/chm.js"></script>
                </body>
                </html>

                """;
            var file = Path.Combine(
                work,
                p.Topic.HtmlPage.Replace('/', Path.DirectorySeparatorChar)
            );
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, html, new UTF8Encoding(false));
            files.Add(p.Topic.HtmlPage);
        }

        var ansi = Encoding.GetEncoding(
            1252,
            new EncoderReplacementFallback("?"),
            DecoderFallback.ReplacementFallback
        );
        // a name of the contents or the index, in Windows-1252; what it does not have, as a numeric entity
        string Name(string s)
        {
            var b = new StringBuilder();
            foreach (var r in s.EnumerateRunes())
            {
                var c = r.ToString();
                b.Append(
                    c switch
                    {
                        "&" => "&amp;",
                        "<" => "&lt;",
                        ">" => "&gt;",
                        "\"" => "&quot;",
                        _ => ansi.GetString(ansi.GetBytes(c)) == c ? c : $"&#{r.Value};",
                    }
                );
            }
            return b.ToString();
        }
        const string Head =
            "<!DOCTYPE HTML PUBLIC \"-//IETF//DTD HTML//EN\">\n<HTML>\n<HEAD>\n<meta name=\"GENERATOR\" content=\"Textra\">\n</HEAD>\n<BODY>\n";

        var toc = new StringBuilder(
            Head
                + "<OBJECT type=\"text/site properties\">\n<param name=\"Window Styles\" value=\"0x800025\">\n</OBJECT>\n"
        );
        // the published topics of a level; those of a topic that is not published go up to its place
        IEnumerable<Topic> Published(IEnumerable<Topic> topics) =>
            topics.SelectMany(t =>
                m.Page(t.RelativePath) != null ? [t]
                : t.Data.Hidden ? Published(t.Children)
                : []
            );
        void Contents(IEnumerable<Topic> topics, int depth)
        {
            var list = Published(topics).ToList();
            if (list.Count == 0)
                return;
            toc.Append(new string(' ', depth * 2)).Append("<UL>\n");
            foreach (var t in list)
            {
                toc.Append(new string(' ', depth * 2 + 2))
                    .Append(
                        $"<LI><OBJECT type=\"text/sitemap\">\n<param name=\"Name\" value=\"{Name(t.Title)}\">\n<param name=\"Local\" value=\"{E(t.HtmlPage)}\">\n</OBJECT>\n"
                    );
                Contents(t.Children, depth + 1);
            }
            toc.Append(new string(' ', depth * 2)).Append("</UL>\n");
        }
        Contents(m.Roots, 0);
        toc.Append("</BODY>\n</HTML>\n");
        File.WriteAllBytes(Path.Combine(work, "toc.hhc"), ansi.GetBytes(toc.ToString()));

        var index = new StringBuilder(Head + "<UL>\n");
        foreach (
            var g in m
                .Pages.SelectMany(p =>
                    p.Topic.Data.Keywords.Select(k => (Keyword: k.Trim(), p.Topic))
                )
                .Where(x => x.Keyword.Length > 0)
                .GroupBy(x => x.Keyword, StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
        )
        {
            index.Append(
                $"  <LI><OBJECT type=\"text/sitemap\">\n<param name=\"Name\" value=\"{Name(g.Key)}\">\n"
            );
            foreach (var (_, topic) in g)
                index.Append(
                    $"<param name=\"Name\" value=\"{Name(topic.Title)}\">\n<param name=\"Local\" value=\"{E(topic.HtmlPage)}\">\n"
                );
            index.Append("</OBJECT>\n");
        }
        index.Append("</UL>\n</BODY>\n</HTML>\n");
        File.WriteAllBytes(Path.Combine(work, "index.hhk"), ansi.GetBytes(index.ToString()));

        var title = (m.Config.HelpTitle.Length > 0 ? m.Config.HelpTitle : m.Name)
            .Replace("\"", "'")
            .Replace("\n", " ");
        var start = m.Pages.Count > 0 ? m.Pages[0].Topic.HtmlPage.Replace('/', '\\') : "";
        var hhp = new StringBuilder();
        hhp.Append("[OPTIONS]\n")
            .Append("Compatibility=1.1 or later\n")
            .Append($"Compiled file={chmFile}\n")
            .Append("Contents file=toc.hhc\n")
            .Append("Index file=index.hhk\n")
            .Append($"Default topic={start}\n")
            .Append("Default Window=main\n")
            .Append("Display compile progress=No\n")
            .Append("Full-text search=Yes\n")
            .Append("Binary Index=Yes\n")
            .Append($"Language={Language(w)}\n")
            .Append($"Title={title}\n\n")
            .Append("[WINDOWS]\n")
            .Append(
                $"main=\"{title}\",\"toc.hhc\",\"index.hhk\",\"{start}\",\"{start}\",,,,,0x63520,260,0x10384e,[60,40,1160,820],,,,,,,0\n\n"
            )
            .Append("[FILES]\n");
        foreach (var f in files.Distinct(StringComparer.OrdinalIgnoreCase))
            hhp.Append(f.Replace('/', '\\')).Append('\n');
        var project = Path.Combine(work, "project.hhp");
        File.WriteAllBytes(project, ansi.GetBytes(hhp.ToString().Replace("\n", "\r\n")));
        return project;
    }

    /// <summary>Generates the CHM: output/&lt;manual&gt;/&lt;code&gt;-v&lt;version&gt;.chm, or <paramref name="target"/>.</summary>
    public static string Build(Manual m, string? target = null)
    {
        var compiler = Compiler() ?? throw new InvalidOperationException(L.T("Chm_NoCompiler"));
        var chm = Path.GetFullPath(
            target
                ?? Path.Combine(
                    m.Project.OutputFolder,
                    m.Name,
                    $"{m.Config.Document.Code}-v{m.Config.Document.Version}.chm"
                )
        );
        Directory.CreateDirectory(Path.GetDirectoryName(chm)!);
        if (File.Exists(chm))
            File.Delete(chm);
        // hhc.exe crashes when its files are deep in the disk (around 150 characters): it compiles in a short folder
        var work = Path.Combine(Path.GetTempPath(), "chm-" + Guid.NewGuid().ToString("N")[..8]);
        var compiled = Path.Combine(work, "help.chm");
        try
        {
            Compile(compiler, Prepare(m, compiled, work), compiled);
            File.Move(compiled, chm);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return chm;
    }

    private static void Compile(string compiler, string project, string chm)
    {
        var info = new ProcessStartInfo(compiler)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(project)!,
        };
        info.ArgumentList.Add(project);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        // hhc.exe ends with 1 when it compiled and 0 when it did not
        if (process.ExitCode != 1 || !File.Exists(chm))
            throw new InvalidOperationException(
                L.T("Chm_CannotGenerate") + "\n" + output.Result + error
            );
    }
}
