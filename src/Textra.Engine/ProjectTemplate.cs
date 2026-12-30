namespace Textra.Engine;

/// <summary>A new project with a sample manual, ready to edit, publish and take to GitLab.</summary>
public static class ProjectTemplate
{
    internal static byte[] Binary(string name)
    {
        using var s = typeof(ProjectTemplate).Assembly.GetManifestResourceStream("Textra.Engine.Resources." + name)
            ?? throw new InvalidOperationException("Missing resource " + name);
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    /// <summary>Folder name from a title: lower case, without accents and with hyphens.</summary>
    public static string Folder(string title)
    {
        var flat = new string(title.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());
        var s = System.Text.RegularExpressions.Regex.Replace(flat.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return s.Length == 0 ? "manual" : s;
    }

    private static void Write(string root, string path, string text)
    {
        var f = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, text.Replace("\r\n", "\n"));
    }

    /// <summary>The sample manual's text, in Spanish or in English.</summary>
    private sealed record Sample(
        string FirstVersion, string HelpOf, string IntroFolder, string Intro, string IntroText, string ScopeFile,
        string Scope, string ScopeText, string CalloutText, string UseFolder, string Use, string UseText, string WindowImage,
        string WindowCaption, string ElementColumn, string FunctionColumn, string MenuBar, string MenuBarUse,
        string WorkArea, string WorkAreaUse);

    private static readonly Sample Spanish = new(
        "Primera versión del documento.", "Ayuda de", "01-introduccion", "Introducción",
        "Este capítulo presenta el objeto del documento y su alcance.", "01-objeto", "Objeto",
        "Este documento describe el uso de la aplicación. Cada tema es un archivo Markdown; el árbol de temas sigue el orden de las carpetas.",
        "Los avisos se escriben como citas con una etiqueta: NOTE, TIP, IMPORTANT, WARNING o CAUTION.",
        "02-uso", "Uso de la aplicación", "La ventana principal se muestra en la [figura](../images/ventana.png).", "ventana.png",
        "Ventana principal de la aplicación.", "Elemento", "Función", "Barra de menús", "Acceso a los comandos",
        "Área de trabajo", "Edición de los datos");

    private static readonly Sample English = new(
        "First version of the document.", "Help for", "01-introduction", "Introduction",
        "This chapter presents the purpose of the document and its scope.", "01-purpose", "Purpose",
        "This document describes how to use the application. Each topic is a Markdown file; the topic tree follows the order of the folders.",
        "Callouts are written as quotes with a label: NOTE, TIP, IMPORTANT, WARNING or CAUTION.",
        "02-use", "Using the application", "The main window is shown in the [figure](../images/window.png).", "window.png",
        "Main window of the application.", "Element", "Function", "Menu bar", "Access to the commands",
        "Work area", "Editing the data");

    /// <summary>
    /// Creates the project in an empty folder. The sample manual is in the UI language. The document template is copied
    /// from <paramref name="templateFrom"/> (another project) when given; otherwise the generic one is used.
    /// </summary>
    public static Project Create(string target, string name, string manualTitle, string? templateFrom = null, string? language = null, string? documentCode = null, bool sample = false)
    {
        target = Path.GetFullPath(target);
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            throw new IOException(L.F("Template_FolderNotEmpty", target));
        Directory.CreateDirectory(target);
        var words = ManualWords.For(language ?? L.Language);
        var t = words == ManualWords.Spanish ? Spanish : English;
        var today = words.FormatDate(DateTime.Today);
        var slug = Folder(manualTitle);
        var code = string.IsNullOrWhiteSpace(documentCode) ? Folder(name).ToUpperInvariant() + "-MU" : documentCode.Trim();
        if (code.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new IOException(code);

        Write(target, "project.yml", $"name: {Yaml.Quote(name)}\n");
        Write(target, ".gitignore", "output/\n");
        Write(target, $"manuals/{slug}/manual.yml", $"""
            format: 1
            language: {words.Language}
            help_title: {Yaml.Quote(manualTitle)}
            document:
              project: {Yaml.Quote(name)}
              classification: ""
              title: {Yaml.Quote(manualTitle)}
              subtitle: {Yaml.Quote(name)}
              short_name: {Yaml.Quote(manualTitle)}
              code: {Yaml.Quote(code)}
              version: "1.0"
              app_version: "1.0"
              date: "{today}"
              history:
                - version: "1.0"
                  date: "{today}"
                  changes: {t.FirstVersion}

            """);
        var docs = $"manuals/{slug}/docs";
        if (sample) StudioGuide.Write(target, docs, words.Language == "es");
        else
        {
            Write(target, $"{docs}/index.md", $"""
                ---
                id: {(words == ManualWords.Spanish ? "portada" : "cover")}
                hide:
                  - toc
                ---

                # {manualTitle}

                {t.HelpOf} **{name}**.

                - [{t.Intro}]({t.IntroFolder}/index.md)
                - [{t.Use}]({t.UseFolder}/index.md)

                """);
            Write(target, $"{docs}/{t.IntroFolder}/index.md", $"""
                # {t.Intro}

                {t.IntroText}

                """);
            Write(target, $"{docs}/{t.IntroFolder}/{t.ScopeFile}.md", $"""
                ---
                id: {Folder(t.Scope)}
                ---

                # {t.Scope}

                {t.ScopeText}

                > [!NOTE]
                > {t.CalloutText}

                """);
            Write(target, $"{docs}/{t.UseFolder}/index.md", $"""
                # {t.Use}

                {t.UseText}

                ![{t.WindowCaption}](../images/{t.WindowImage})

                | {t.ElementColumn} | {t.FunctionColumn} |
                |---|---|
                | {t.MenuBar} | {t.MenuBarUse} |
                | {t.WorkArea} | {t.WorkAreaUse} |

                """);
            var images = Path.Combine(target, docs, "images");
            Directory.CreateDirectory(images);
            File.WriteAllBytes(Path.Combine(images, t.WindowImage), Binary("textra-logo.png"));
        }
        Directory.CreateDirectory(Path.Combine(target, "shared"));

        var template = Path.Combine(target, "template");
        if (templateFrom != null && File.Exists(Path.Combine(templateFrom, "manual.typ")))
        {
            foreach (var f in Directory.EnumerateFiles(templateFrom, "*", SearchOption.AllDirectories))
            {
                var d = Path.Combine(template, Path.GetRelativePath(templateFrom, f));
                Directory.CreateDirectory(Path.GetDirectoryName(d)!);
                File.Copy(f, d, true);
            }
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(template, "resources"));
            File.WriteAllText(Path.Combine(template, "manual.typ"), Html.Resource("template.typ"));
            File.WriteAllBytes(Path.Combine(template, "resources", "textra-logo.png"), Binary("textra-logo.png"));
        }
        return Project.Open(target);
    }
}
