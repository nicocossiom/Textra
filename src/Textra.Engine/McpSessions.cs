using System.Diagnostics;
using System.Text.Json;

namespace Textra.Engine;

/// <summary>An assistant connected to the MCP server (<c>textra mcp</c>): who it is and what it did last.</summary>
public sealed record McpSession(int Pid, string Client, string ClientVersion, string? Project, DateTimeOffset Started,
    string? LastTool = null, DateTimeOffset? LastCall = null);

/// <summary>
/// The MCP servers running on this computer. Each one is started by an assistant (Claude Code, Codex) in its own
/// process, so it says it is there with a small file in the app's data folder: the app shows them in its status bar.
/// A file whose process has ended is removed when read.
/// </summary>
public static class McpSessions
{
    /// <summary>The folder of the files: under the app's data folder (TEXTRA_DATA, as the app's).</summary>
    public static string Folder => Path.Combine(
        Environment.GetEnvironmentVariable("TEXTRA_DATA") is { Length: > 0 } d ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Textra.Desktop.Data"),
        "mcp");

    private static string FileOf(int pid) => Path.Combine(Folder, $"{pid}.json");

    /// <summary>Writes (or rewrites) this process's session; a failure only means the app does not show it.</summary>
    public static void Save(McpSession s)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var file = FileOf(s.Pid);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(s));
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static void Remove(int pid)
    {
        try { File.Delete(FileOf(pid)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The sessions whose process is still running, the most recently active first.</summary>
    public static List<McpSession> List()
    {
        var list = new List<McpSession>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var f in Directory.EnumerateFiles(Folder, "*.json"))
        {
            McpSession? s;
            try { s = JsonSerializer.Deserialize<McpSession>(File.ReadAllText(f)); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { continue; }
            if (s == null) continue;
            if (!Running(s.Pid))
            {
                Remove(s.Pid);
                continue;
            }
            list.Add(s);
        }
        return list.OrderByDescending(s => s.LastCall ?? s.Started).ToList();
    }

    private static bool Running(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }
}
