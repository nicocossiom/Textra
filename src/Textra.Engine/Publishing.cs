using System.IO.Compression;

namespace Textra.Engine;

public sealed record EditionData(string Version, string Date, string Changes);

/// <summary>Publishing an edition: changes, version, checks, outputs, tag and release on the server.</summary>
public sealed class Publishing(Project project, string manual, IServer? server)
{
    private readonly Git _git = new(project.Root);

    public static string NextVersion(string version)
    {
        var parts = version.Split('.');
        if (int.TryParse(parts[^1], out var n)) parts[^1] = (n + 1).ToString();
        return string.Join('.', parts);
    }

    /// <summary>Text proposed for the history: merge requests merged since the last edition or, with no server, the commit notes.</summary>
    public async Task<string> ProposeChanges()
    {
        var last = await _git.LastEdition(manual);
        var lines = server != null
            ? (await server.Merged(last?.Date, await _git.MainBranch())).Select(s => $"{s.Title} (!{s.Number})").ToList()
            : [];
        // GitLab takes a few seconds to list a merge just made: the commit notes do then
        if (lines.Count == 0) lines = await _git.Notes(last?.Label);
        return string.Join("\n", lines);
    }

    public async Task<List<Problem>> Check(bool requireMain = true)
    {
        var problems = project.Load(manual).Check();
        if ((await _git.Changes()).Count > 0)
            problems.Insert(0, new(Severity.Error, ProblemKinds.Git, "", 0, L.T("Publishing_UncommittedChanges")));
        if (!requireMain) return problems;
        var branch = await _git.Branch();
        var main = await _git.MainBranch();
        if (branch != main)
            problems.Insert(0, new(Severity.Error, ProblemKinds.Git, "", 0, L.F("Publishing_WrongBranch", main, branch)));
        return problems;
    }

    public void Prepare(EditionData edition)
    {
        if (string.IsNullOrWhiteSpace(edition.Version) || string.IsNullOrWhiteSpace(edition.Date) ||
            string.IsNullOrWhiteSpace(edition.Changes))
            throw new InvalidOperationException(L.T("Publishing_Required"));
        var m = project.Load(manual);
        var d = m.Config.Document;
        if (d.History.Any(h => h.Version == edition.Version) && edition.Version != d.Version)
            throw new InvalidOperationException(L.F("Publishing_VersionInHistory", edition.Version));
        d.Version = edition.Version;
        d.Date = edition.Date;
        d.History.RemoveAll(h => h.Version == edition.Version);
        d.History.Add(new() { Version = edition.Version, Date = edition.Date, Changes = edition.Changes.Trim() });

        m.SaveConfig();
    }

    public string ExportPdf() => Typst.Build(project.Load(manual));

    public string ExportHelp(bool interactiveDiagrams = false)
    {
        var m = project.Load(manual);
        var d = m.Config.Document;
        var folder = Path.Combine(project.OutputFolder, manual);
        var zip = Path.Combine(folder, $"{d.Code}-v{d.Version}-help.zip");
        var site = Path.Combine(folder, "html");
        var staging = Path.Combine(folder, ".build-" + Guid.NewGuid().ToString("N"));
        var old = staging + ".previous";
        var archive = staging + ".zip";
        try
        {
            Html.Build(m, staging, interactiveDiagrams: interactiveDiagrams);
            ZipFile.CreateFromDirectory(staging, archive);
            if (Directory.Exists(site)) Directory.Move(site, old);
            try
            {
                Directory.Move(staging, site);
                File.Move(archive, zip, true);
            }
            catch
            {
                if (Directory.Exists(site) && !Directory.Exists(staging)) Directory.Move(site, staging);
                if (Directory.Exists(old)) Directory.Move(old, site);
                throw;
            }
            if (Directory.Exists(old)) Directory.Delete(old, true);
            return zip;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            File.Delete(archive);
        }
    }

    // With no new edition, release the checked-out commit without modifying the branch.
    public async Task<(List<Attachment> Files, string Url)> Publish(EditionData? edition, Action<string>? progress = null,
        string? expectedHead = null)
    {
        var errors = (await Check(requireMain: edition != null)).Where(p => p.Severity == Severity.Error).ToList();
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors.Select(e => e.Message)));
        var head = await _git.Head();
        if (edition == null && (head == null || head != expectedHead))
            throw new InvalidOperationException(L.T("Publishing_RevisionChanged"));

        var m = project.Load(manual);
        var document = m.Config.Document;
        var version = edition?.Version ?? document.Version;
        var label = $"{manual}/v{version}";
        var tagged = await _git.TagCommit(label);
        var last = document.History.LastOrDefault(h => h.Version == version);
        var prepared = edition == null || (document.Version == version && document.Date == edition.Date &&
            last?.Changes == edition.Changes.Trim() && last.Date == edition.Date);
        if (tagged != null && (tagged != head || !prepared))
            throw new InvalidOperationException(L.F("Publishing_TagConflict", label));

        var file = Path.Combine(m.Folder, "manual.yml");
        var previous = File.ReadAllBytes(file);
        byte[]? preparedBytes = null;
        string pdf, zip;
        try
        {
            if (!prepared)
            {
                Prepare(edition!);
                preparedBytes = File.ReadAllBytes(file);
            }
            progress?.Invoke(L.T("Publishing_GeneratingPdf"));
            pdf = await Task.Run(ExportPdf);
            progress?.Invoke(L.T("Publishing_GeneratingHtml"));
            zip = await Task.Run(() => ExportHelp());
            if (head != await _git.Head() || !File.ReadAllBytes(file).SequenceEqual(preparedBytes ?? previous))
                throw new InvalidOperationException(L.T("Publishing_RevisionChanged"));
        }
        catch
        {
            if (preparedBytes != null && File.ReadAllBytes(file).SequenceEqual(preparedBytes))
                File.WriteAllBytes(file, previous);
            throw;
        }

        var d = Manual.ReadConfig(project, manual).Document;
        var notes = edition?.Changes ?? last?.Changes ?? "";
        if (edition != null)
        {
            progress?.Invoke(L.T("Publishing_SavingVersionAndTag"));
            await _git.CommitEdition(file, L.F("Publishing_CommitNote", version, manual));
            head = await _git.Head();
        }
        if (head == null || head != await _git.Head() || (await _git.Changes()).Count != 0 ||
            (tagged != null && tagged != head))
            throw new InvalidOperationException(L.T("Publishing_RevisionChanged"));
        var title = $"{d.Title} {d.Subtitle} {version}";
        if (tagged == null) await _git.Tag(label, title, head);
        var attachments = new List<Attachment> { new(Path.GetFileName(pdf), pdf), new(Path.GetFileName(zip), zip) };
        if (await _git.RemoteUrl() != null) await _git.PushTag(label);
        if (server == null) return (attachments, "");

        // Keep the exact bytes on failure. Regenerated PDFs and ZIPs can have different timestamps.
        var cache = Path.Combine(project.OutputFolder, manual, ".release-" + head);
        if (!Directory.Exists(cache))
        {
            var temp = cache + "." + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(temp);
            foreach (var a in attachments) File.Copy(a.FilePath, Path.Combine(temp, a.Name));
            Directory.Move(temp, cache);
        }
        var pending = attachments.Select(a => new Attachment(a.Name, Path.Combine(cache, a.Name))).ToList();
        progress?.Invoke(L.T("Publishing_PublishingRelease"));
        var url = await server.PublishEdition(label, title, notes, manual, version, pending);
        foreach (var a in attachments) File.Copy(Path.Combine(cache, a.Name), a.FilePath, true);
        Directory.Delete(cache, true);
        return (attachments, url);
    }
}
