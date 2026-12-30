using System.Reflection;
using System.Text.Json;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace Textra.App;

/// <summary>
/// Updates from the releases of the editor's project on GitLab: only the editor/v* tags, so that the manuals'
/// editions (manual/vX) never count as versions of the app. The package index (releases.win.json) is the newest
/// version's; each package is in the project's generic package registry, at editor/&lt;version&gt;/&lt;file&gt;,
/// which is where tools/package.ps1 -Publish puts them.
/// </summary>
public sealed class GitLabSource(Uri project, string token) : IUpdateSource
{
    public const string Prefix = "editor/v";
    private readonly HttpClient _http = Client(token);
    private string Api => $"{project.Scheme}://{project.Authority}/api/v4/projects/{Uri.EscapeDataString(project.AbsolutePath.Trim('/'))}";

    /// <summary>The editor's project, from the attribute the .csproj sets; null if there is none.</summary>
    public static Uri? EditorProject() =>
        typeof(GitLabSource).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdatesGitLab")?.Value is { Length: > 0 } v
            ? new Uri(v) : null;

    private static HttpClient Client(string token)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        if (token.StartsWith("glpat-", StringComparison.Ordinal)) http.DefaultRequestHeaders.Add("PRIVATE-TOKEN", token);
        else http.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return http;
    }

    /// <summary>Released versions of the app, newest first.</summary>
    public async Task<List<string>> Versions()
    {
        using var j = JsonDocument.Parse(await _http.GetStringAsync($"{Api}/releases?per_page=100"));
        return [.. j.RootElement.EnumerateArray()
            .Select(r => r.GetProperty("tag_name").GetString() ?? "")
            .Where(t => t.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(t => t[Prefix.Length..])
            .Where(v => Version.TryParse(v, out _))
            .OrderByDescending(Version.Parse)];
    }

    private string Package(string version, string file) => $"{Api}/packages/generic/editor/{version}/{Uri.EscapeDataString(file)}";

    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        var versions = await Versions();
        if (versions.Count == 0) return new VelopackAssetFeed();
        var index = VelopackAssetFeed.FromJson(await _http.GetStringAsync(Package(versions[0], $"releases.{channel}.json")));
        // only packages of released versions: vpk's index lists everything that was in the folder when packaging
        index.Assets = [.. index.Assets.Where(a => versions.Contains(a.Version.ToString()))];
        return index;
    }

    public async Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default)
    {
        using var r = await _http.GetAsync(Package(releaseEntry.Version.ToString(), releaseEntry.FileName), HttpCompletionOption.ResponseHeadersRead, cancelToken);
        r.EnsureSuccessStatusCode();
        var total = r.Content.Headers.ContentLength ?? releaseEntry.Size;
        await using var source = await r.Content.ReadAsStreamAsync(cancelToken);
        await using var target = File.Create(localFile);
        var buffer = new byte[81920];
        long done = 0;
        int n;
        while ((n = await source.ReadAsync(buffer, cancelToken)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, n), cancelToken);
            done += n;
            if (total > 0) progress((int)(done * 100 / total));
        }
        progress(100);
    }
}
