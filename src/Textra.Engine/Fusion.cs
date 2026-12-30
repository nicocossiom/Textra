using System.Diagnostics;
using System.Text;

namespace Textra.Engine;

/// <summary>A piece of a three-way merge: text on which all agree, or a clash with the three versions.</summary>
public sealed record Chunk(string Shared, string? Base = null, string? Mine = null, string? Server = null)
{
    public bool IsConflict => Mine != null;
}

public enum Choice { Mine, Server, Both, Custom }

/// <summary>Three-way merge of a text file with git merge-file.</summary>
public static class Fusion
{
    private const string MineMarker = "<<<<<<< ";
    private const string BaseMarker = "||||||| ";
    private const string SeparatorMarker = "=======";
    private const string ServerMarker = ">>>>>>> ";

    public static async Task<List<Chunk>> Chunks(string base_, string mine, string server)
    {
        var folder = Path.Combine(Path.GetTempPath(), "textra-merge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string F(string name, string text)
            {
                var f = Path.Combine(folder, name);
                File.WriteAllText(f, Normal(text));
                return f;
            }
            var (fm, fb, fs) = (F("mine", mine), F("base", base_), F("server", server));
            var info = new ProcessStartInfo("git")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var a in new[] { "merge-file", "-p", "--diff3", "-L", "mine", "-L", "base", "-L", "server", fm, fb, fs }) info.ArgumentList.Add(a);
            using var p = Process.Start(info) ?? throw new GitError(L.T("Git_CannotRun"));
            var output = await p.StandardOutput.ReadToEndAsync();
            var error = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            // the exit code is the number of clashes; negative is a failure
            if (p.ExitCode < 0 || p.ExitCode > 127) throw new GitError("git merge-file: " + error);
            return Analyze(output);
        }
        finally { Directory.Delete(folder, true); }
    }

    private static string Normal(string s) => s.Replace("\r\n", "\n");

    /// <summary>Splits the output of merge-file with diff3 markers into chunks.</summary>
    public static List<Chunk> Analyze(string merged)
    {
        var chunks = new List<Chunk>();
        var shared = new StringBuilder();
        StringBuilder? mine = null, base_ = null, server = null, current = null;
        var text = Normal(merged);
        var lines = text.Split('\n');
        var ends = text.EndsWith('\n');
        if (ends) lines = lines[..^1];
        for (var i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            if (mine == null && l.StartsWith(MineMarker))
            {
                if (shared.Length > 0) chunks.Add(new(shared.ToString()));
                shared.Clear();
                mine = new(); base_ = new(); server = new();
                current = mine;
                continue;
            }
            if (mine != null && l.StartsWith(BaseMarker)) { current = base_; continue; }
            if (mine != null && l == SeparatorMarker) { current = server; continue; }
            if (mine != null && l.StartsWith(ServerMarker))
            {
                chunks.Add(new("", base_!.ToString(), mine.ToString(), server!.ToString()));
                mine = base_ = server = current = null;
                continue;
            }
            (current ?? shared).Append(l);
            if (i < lines.Length - 1 || ends) (current ?? shared).Append('\n');
        }
        if (shared.Length > 0) chunks.Add(new(shared.ToString()));
        return chunks;
    }

    /// <summary>
    /// The final text for what was chosen in each clash (in order); with <see cref="Choice.Custom"/>, the text of
    /// <paramref name="custom"/> at the same position.
    /// </summary>
    public static string Join(IReadOnlyList<Chunk> chunks, IReadOnlyList<Choice> choices, IReadOnlyList<string?>? custom = null)
    {
        var s = new StringBuilder();
        var n = 0;
        foreach (var t in chunks)
        {
            if (!t.IsConflict) { s.Append(t.Shared); continue; }
            var i = n++;
            s.Append(choices[i] switch
            {
                Choice.Mine => t.Mine,
                Choice.Server => t.Server,
                Choice.Custom => WithBreak(Normal(custom?[i] ?? "")),
                _ => t.Mine + t.Server,
            });
        }
        return s.ToString();
    }

    // a clash is whole lines: what is written by hand ends in a line break, unless it is empty
    private static string WithBreak(string s) => s.Length == 0 || s.EndsWith('\n') ? s : s + "\n";

    /// <summary>Context of a clash: the last paragraph before and the first after, from the common text around it.</summary>
    public static (string Before, string After) Context(IReadOnlyList<Chunk> chunks, int conflict)
    {
        var n = -1;
        for (var k = 0; k < chunks.Count; k++)
        {
            if (!chunks[k].IsConflict || ++n != conflict) continue;
            static string[] Paragraphs(string s) => s.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var before = k > 0 && !chunks[k - 1].IsConflict ? Paragraphs(chunks[k - 1].Shared).LastOrDefault() ?? "" : "";
            var after = k + 1 < chunks.Count && !chunks[k + 1].IsConflict ? Paragraphs(chunks[k + 1].Shared).FirstOrDefault() ?? "" : "";
            return (before, after);
        }
        return ("", "");
    }
}
