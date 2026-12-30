using System.Globalization;
using Textra.Engine;

const string Usage = """
    Usage:
      textra build [manual...] [--pdf-only|--html-only] [--chm] [--project <folder>]
      textra check [manual...] [--project <folder>]
      textra mcp [--project <folder>]
      textra import-hm <project.hmxz|project.hmxp> [--project <folder>] [--name <manual>] [--images <folder>...]
      textra export-hm <manual> <target.hmxz> [--project <folder>]

    Without --project, the project is the one that holds the current folder (the folder with project.yml, or one above).
    mcp starts without one too: its tools then take the project folder.
    Without manual names, every manual of the project.
    --chm also makes the CHM help (it needs hhc.exe from Microsoft HTML Help Workshop).
    import-hm makes a manual of a Help & Manual project; the project folder is created if it has no project.yml.
    --images names a folder (and its subfolders) where to look for the images the project's search path does not find.
    export-hm makes a Help & Manual project of a manual, with its images in an Images folder beside it.
    """;

// the command line speaks English, and so do the Engine's messages it prints
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
Console.OutputEncoding = System.Text.Encoding.UTF8;
try
{
    var arguments = args.ToList();
    if (arguments.Count == 0 || arguments[0] is "-h" or "--help" or "help") { Console.WriteLine(Usage); return arguments.Count == 0 ? 1 : 0; }
    var command = arguments[0];
    arguments.RemoveAt(0);

    var folder = Directory.GetCurrentDirectory();
    var i = arguments.IndexOf("--project");
    if (i >= 0)
    {
        if (i + 1 >= arguments.Count) throw new ArgumentException("--project needs a folder.");
        folder = arguments[i + 1];
        arguments.RemoveRange(i, 2);
    }
    string? manualName = null;
    var n = arguments.IndexOf("--name");
    if (n >= 0)
    {
        if (n + 1 >= arguments.Count) throw new ArgumentException("--name needs a manual name.");
        manualName = arguments[n + 1];
        arguments.RemoveRange(n, 2);
    }
    var imageFolders = new List<string>();
    for (var at = arguments.IndexOf("--images"); at >= 0; at = arguments.IndexOf("--images"))
    {
        if (at + 1 >= arguments.Count) throw new ArgumentException("--images needs a folder.");
        imageFolders.Add(arguments[at + 1]);
        arguments.RemoveRange(at, 2);
    }
    var pdfOnly = arguments.Remove("--pdf-only");
    var htmlOnly = arguments.Remove("--html-only");
    var chm = arguments.Remove("--chm");
    if (command is not ("build" or "check" or "mcp" or "import-hm" or "export-hm") || arguments.Any(a => a.StartsWith("--"))
        || command == "import-hm" && arguments.Count != 1 || command == "export-hm" && arguments.Count != 2)
    {
        Console.Error.WriteLine(Usage);
        return 1;
    }
    if (command == "mcp")
    {
        Console.InputEncoding = new System.Text.UTF8Encoding(false);
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        Mcp.Serve(folder);
        return 0;
    }
    if (command == "import-hm")
    {
        var imported = HelpAndManual.Import(arguments[0], folder, manualName, imageFolders);
        Print(imported);
        return 0;
    }
    var root = Project.Search(folder) ?? throw new FileNotFoundException($"No project.yml found in {Path.GetFullPath(folder)} or above it.");
    var project = Project.Open(root);
    if (command == "export-hm")
    {
        Print(HelpAndManual.Export(project.Load(arguments[0]), arguments[1]));
        return 0;
    }
    var names = arguments.Count > 0 ? arguments : project.ManualNames().ToList();
    var errors = 0;

    foreach (var name in names)
    {
        var m = project.Load(name);
        Console.WriteLine($"[{name}] {m.Topics.Count} topics, {m.Figures.Count} figures");
        if (command == "check")
        {
            var problems = m.Check();
            foreach (var p in problems) Console.WriteLine($"  {p.Severity,-11} {p.Topic}:{p.Line + 1}  {p.Message}");
            errors += problems.Count(p => p.Severity == Severity.Error);
        }
        else
        {
            if (!pdfOnly) Console.WriteLine($"[{name}] HTML -> {Path.GetRelativePath(root, Html.Build(m))}");
            if (!htmlOnly) Console.WriteLine($"[{name}] PDF  -> {Path.GetRelativePath(root, Typst.Build(m))}");
            if (chm)
                Console.WriteLine($"[{name}] CHM  -> {Path.GetRelativePath(root, Chm.Build(m))}");
        }
    }
    return errors > 0 ? 2 : 0;
}
catch (Exception e) when (e is not OutOfMemoryException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

static void Print(HelpAndManualReport r)
{
    Console.WriteLine($"{r.Output}: {r.Topics} topics, {r.Images} images");
    if (r.Conditions.Count > 0) Console.WriteLine("Conditions: " + string.Join(", ", r.Conditions));
    foreach (var w in r.Warnings) Console.WriteLine("  " + w);
    foreach (var (kind, count) in r.Omitted) Console.WriteLine($"  ... {count} more of {kind}");
}
