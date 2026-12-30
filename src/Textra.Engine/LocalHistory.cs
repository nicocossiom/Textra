using System.Security.Cryptography;

namespace Textra.Engine;

/// <summary>Project-local undo records kept outside the working tree. Each original is durable before its first mutation.</summary>
public sealed class LocalHistory(string root, string? storage = null)
{
    private static string Key(string value) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value.ToUpperInvariant())));

    private readonly string _folder = Path.Combine(storage ?? Environment.GetEnvironmentVariable("TEXTRA_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Textra.Desktop.Data"),
        "history", Key(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)));

    private string Relative(string file)
    {
        var path = Path.GetRelativePath(root, file);
        if (Path.IsPathRooted(path) || path.Split(Path.DirectorySeparatorChar)[0] is ".." or ".git" or ".")
            throw new IOException(path);
        return path;
    }

    public record Entry(string Folder, string[] Paths, bool Pending, bool Draft)
    {
        public DateTime Time => Directory.GetLastWriteTime(Folder);
    }

    // Keep active windows and interrupted operations out of automatic cleanup.
    public void Prune()
    {
        if (!Directory.Exists(_folder)) return;
        foreach (var dir in Directory.GetDirectories(_folder).Where(d => File.Exists(Path.Combine(d, "done")))
            .OrderByDescending(Directory.GetLastWriteTimeUtc).Skip(200))
        {
            if (!Guid.TryParseExact(Path.GetFileName(dir), "N", out _)) continue;
            try { Directory.Delete(dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public IEnumerable<Entry> Entries(bool pendingOnly = false)
    {
        if (!Directory.Exists(_folder)) yield break;
        foreach (var dir in Directory.GetDirectories(_folder).OrderByDescending(Directory.GetLastWriteTimeUtc))
        {
            var name = Path.GetFileName(dir);
            var draft = name.StartsWith("draft-");
            var pending = !File.Exists(Path.Combine(dir, "done")) && !name.StartsWith("saved-");
            if (pendingOnly && !pending) continue;
            if (draft && int.TryParse(name.Split('-')[1], out var pid) && pid != Environment.ProcessId)
            {
                try { using var owner = System.Diagnostics.Process.GetProcessById(pid); if (!owner.HasExited) continue; }
                catch (ArgumentException) { }
            }
            var paths = Directory.GetFiles(dir, "*.path").Select(File.ReadAllText).ToArray();
            if (paths.Length > 0) yield return new(dir, paths, pending, draft);
        }
    }

    public void Draft(string file, string body)
    {
        var path = Relative(file);
        var dir = Path.Combine(_folder, "draft-" + Environment.ProcessId + "-" + Key(path));
        Directory.CreateDirectory(dir);
        Text.Write(Path.Combine(dir, Key(path)), body);
        Text.Write(Path.Combine(dir, Key(path) + ".path"), path);
    }

    public Entry CurrentDraft(string file)
    {
        var path = Relative(file);
        return new(Path.Combine(_folder, "draft-" + Environment.ProcessId + "-" + Key(path)), [path], true, true);
    }

    public void ArchiveDraft(string file)
    {
        var dir = Path.Combine(_folder, "draft-" + Environment.ProcessId + "-" + Key(Relative(file)));
        if (Directory.Exists(dir)) Directory.Move(dir, Path.Combine(_folder, "saved-" + Guid.NewGuid().ToString("N")));
    }

    public void ClearDraft(string file)
    {
        var path = Relative(file);
        var dir = Path.Combine(_folder, "draft-" + Environment.ProcessId + "-" + Key(path));
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    public void Dismiss(Entry entry)
    {
        if (entry.Draft)
            Directory.Move(entry.Folder, Path.Combine(_folder, "saved-" + Guid.NewGuid().ToString("N")));
        else Text.Write(Path.Combine(entry.Folder, "done"), "");
    }

    public Transaction Begin() => new(this, Path.Combine(_folder, Guid.NewGuid().ToString("N")));

    public sealed class Transaction(LocalHistory history, string folder) : IDisposable
    {
        private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);
        private bool _committed;

        public void Capture(string file)
        {
            var path = history.Relative(file);
            if (_paths.Contains(path)) return;
            Directory.CreateDirectory(folder);
            var copy = Path.Combine(folder, Key(path));
            if (File.Exists(file)) File.Copy(file, copy);
            else Text.Write(copy + ".absent", "");
            Text.Write(copy + ".path", path);
            _paths.Add(path);
        }

        public void Delete(string file) { Capture(file); File.Delete(file); }
        public void Write(string file, string text) { Capture(file); Text.Write(file, text); }
        public void Move(string from, string to) { Capture(from); Capture(to); File.Move(from, to); }

        public void Commit()
        {
            if (_paths.Count > 0) Text.Write(Path.Combine(folder, "done"), "");
            _committed = true;
        }

        public void Dispose()
        {
            if (_committed || _paths.Count == 0) return;
            history.Replay(new(folder, _paths.ToArray(), true, false), null);
            Commit();
        }
    }

    public void Restore(Entry entry)
    {
        using var undo = Begin();
        Replay(entry, undo);
        undo.Commit();
        if (entry.Pending) Dismiss(entry);
    }

    private void Replay(Entry entry, Transaction? undo)
    {
        foreach (var path in entry.Paths.Reverse())
        {
            var file = Path.GetFullPath(Path.Combine(root, path));
            if (Relative(file) != path) throw new IOException(path);
            var copy = Path.Combine(entry.Folder, Key(path));
            undo?.Capture(file);
            if (File.Exists(copy + ".absent")) { File.Delete(file); continue; }
            if (!File.Exists(copy)) throw new IOException(path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.Copy(copy, temporary); File.Move(temporary, file, true); }
            finally { File.Delete(temporary); }
        }
    }
}
