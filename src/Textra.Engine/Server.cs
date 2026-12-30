using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Textra.Engine;

public sealed record MergeRequest(int Number, string Title, string Author, string Branch, string Target, string Url, DateTimeOffset? MergedAt = null);
public sealed record Note(string Author, string Text, DateTimeOffset Date);
public sealed record Thread(string Id, string? FilePath, int? Line, bool Resolved, List<Note> Notes);
/// <summary>A GitLab person; <see cref="Role"/> is their role in the project, if known.</summary>
public sealed record Profile(string Name, string User, string Avatar, string Url, string Role = "", string Email = "")
{
    /// <summary>Name of the GitLab role for an access level, as GitLab shows it in the UI language.</summary>
    public static string RoleName(int level) => level switch
    {
        >= 50 => L.T("Role_Owner"),
        >= 40 => L.T("Role_Maintainer"),
        >= 30 => L.T("Role_Developer"),
        >= 20 => L.T("Role_Reporter"),
        >= 10 => L.T("Role_Guest"),
        _ => "",
    };
}
public sealed record Attachment(string Name, string FilePath);

/// <summary>A GitLab project the account has access to, to clone it.</summary>
public sealed record RemoteProject(string Name, string RelativePath, string Repository, string Description, DateTimeOffset? Activity, string? Avatar = null);

/// <summary>What the app needs from the server; Git operations do not go through here.</summary>
public interface IServer
{
    Task<string> User();
    Task<Profile> Profile();
    Task<List<Profile>> Members();
    Task<MergeRequest> CreateMergeRequest(string branch, string target, string title, string description);
    Task<List<MergeRequest>> Pending();
    Task<List<MergeRequest>> Merged(DateTimeOffset? from, string target);
    Task<List<string>> Files(int number);
    Task<List<Thread>> Threads(int number);
    /// <summary>Comments; with a file and a line (from 1) the comment is anchored if the server allows it.</summary>
    Task Comment(int number, string text, string? file = null, int? line = null);
    Task Respond(int number, string thread, string text);
    Task Approve(int number);
    /// <summary>Names of those who approved the merge request.</summary>
    Task<List<string>> Approvals(int number);
    Task Merge(int number);
    Task<string> PublishEdition(string label, string name, string description, string package, string version, IReadOnlyList<Attachment> attachments);
    /// <summary>The account's projects (those it is a member of), from the most recent to the oldest.</summary>
    Task<List<RemoteProject>> MyProjects();
}

public sealed class ServerError(string message) : Exception(message);

/// <summary>GitLab, API REST v4, with the account's token (personal or OAuth).</summary>
public sealed class GitLab : IServer
{
    /// <summary>
    /// One client for every server and token: its connections stay open between calls, so each request after the
    /// first skips the TLS handshake. The token goes with each request.
    /// </summary>
    // PRIVATE-TOKEN is a custom header and would otherwise follow redirects to another host.
    private static readonly HttpClient Shared = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly HttpClient _http;
    private readonly string _token;
    private readonly string _api;
    private readonly string _project;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public GitLab(string host, string project, string token, HttpMessageHandler? transport = null)
    {
        _http = transport == null ? Shared : new HttpClient(transport);
        _token = token;
        _api = $"https://{host}/api/v4";
        _project = $"{_api}/projects/{Uri.EscapeDataString(project)}";
        Host = host;
        Project = project;
    }

    public string Host { get; }
    public string Project { get; }

    public static string TokenPage(string host, string name) =>
        $"https://{host}/-/user_settings/personal_access_tokens?name={Uri.EscapeDataString(name)}" +
        "&description=Sync+projects+and+manage+merge+requests+in+Textra&scopes=api";

    /// <summary>A personal access token (glpat-…) goes in its own header; an OAuth one, as Bearer.</summary>
    private void Authorize(HttpRequestMessage request)
    {
        if (_token.StartsWith("glpat-", StringComparison.Ordinal)) request.Headers.Add("PRIVATE-TOKEN", _token);
        else request.Headers.Authorization = new("Bearer", _token);
    }

    /// <summary>Server and project path from the URL of the remote (HTTPS or SSH).</summary>
    public static (string Host, string Project)? AnalyzeRemote(string url)
    {
        var m = Regex.Match(url.Trim(), @"^(?:https?://(?:[^@/]+@)?|ssh://git@|git@)([^/:]+)(?::\d+/|[:/])(.+?)(?:\.git)?/?$");
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    private async Task<JsonElement> Request(HttpMethod method, string url, object? body = null, HttpContent? content = null)
    {
        using var httpRequest = new HttpRequestMessage(method, url);
        httpRequest.Content = content ?? (body == null ? null : JsonContent.Create(body, options: Json));
        Authorize(httpRequest);
        using var response = await _http.SendAsync(httpRequest).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var reason = (int)response.StatusCode switch
            {
                401 => L.T("Server_InvalidToken"),
                403 => L.T("Server_Forbidden"),
                404 => L.T("Server_NotFound"),
                _ => L.F("Server_Responded", (int)response.StatusCode),
            };
            // the body of a 401 only repeats "401 Unauthorized"; the others' usually say why
            throw new ServerError((int)response.StatusCode == 401 ? reason : $"{reason} {(text.Length > 300 ? text[..300] : text)}");
        }
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<List<JsonElement>> ListAll(string url)
    {
        var all = new List<JsonElement>();
        for (var page = 1; page <= 20; page++)
        {
            var r = await Request(HttpMethod.Get, $"{url}{(url.Contains('?') ? '&' : '?')}per_page=100&page={page}").ConfigureAwait(false);
            all.AddRange(r.EnumerateArray());
            if (r.GetArrayLength() < 100) break;
        }
        return all;
    }

    private static string S(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static MergeRequest Read(JsonElement e) => new(
        e.GetProperty("iid").GetInt32(), S(e, "title"), S(e.GetProperty("author"), "name"), S(e, "source_branch"), S(e, "target_branch"), S(e, "web_url"),
        S(e, "merged_at") is { Length: > 0 } f ? DateTimeOffset.Parse(f) : null);

    /// <summary>
    /// A new project in the user's namespace, always private. Returns the full path, the repository address for git and
    /// the web page.
    /// </summary>
    public async Task<(string RelativePath, string Repository, string Web)> CreateProject(string name, string path)
    {
        var p = await Request(HttpMethod.Post, $"{_api}/projects", new { Name = name, Path = path, Visibility = "private", InitializeWithReadme = false });
        if (S(p, "visibility") != "private") throw new ServerError(L.T("Server_ProjectNotPrivate"));
        return (S(p, "path_with_namespace"), S(p, "http_url_to_repo"), S(p, "web_url"));
    }

    /// <summary>
    /// Deletes a project. GitLab.com leaves it pending deletion under another name: it is looked up by its id and deleted
    /// for good with the new path.
    /// </summary>
    public async Task DeleteProject(string path)
    {
        var id = (await Request(HttpMethod.Get, $"{_api}/projects/{Uri.EscapeDataString(path)}")).GetProperty("id").GetInt32();
        await Request(HttpMethod.Delete, $"{_api}/projects/{id}");
        try
        {
            var p = await Request(HttpMethod.Get, $"{_api}/projects/{id}");
            await Request(HttpMethod.Delete, $"{_api}/projects/{id}?permanently_remove=true&full_path={Uri.EscapeDataString(S(p, "path_with_namespace"))}");
        }
        catch (ServerError) { }
    }

    public async Task<string> Visibility() => S(await Request(HttpMethod.Get, _project), "visibility");

    public async Task<List<RemoteProject>> MyProjects() =>
        (await ListAll($"{_api}/projects?membership=true&simple=true&archived=false&order_by=last_activity_at"))
        .Select(p => new RemoteProject(S(p, "name"), S(p, "path_with_namespace"), S(p, "http_url_to_repo"), S(p, "description"),
            S(p, "last_activity_at") is { Length: > 0 } f ? DateTimeOffset.Parse(f, System.Globalization.CultureInfo.InvariantCulture) : null, S(p, "avatar_url")))
        .ToList();

    public async Task<string> User() => S(await Request(HttpMethod.Get, $"{_api}/user"), "username");

    public async Task<Profile> Profile()
    {
        var u = await Request(HttpMethod.Get, $"{_api}/user");
        // the address commits are signed with, if the person chose one, else their own
        var email = new[] { S(u, "commit_email"), S(u, "email"), S(u, "public_email") }.FirstOrDefault(e => e.Contains('@')) ?? "";
        return new(S(u, "name"), S(u, "username"), S(u, "avatar_url"), S(u, "web_url"), Email: email);
    }

    public async Task<List<Profile>> Members() => (await ListAll($"{_project}/members/all"))
        .Select(m => new Profile(S(m, "name"), S(m, "username"), S(m, "avatar_url"), S(m, "web_url"),
            Textra.Engine.Profile.RoleName(m.TryGetProperty("access_level", out var level) && level.ValueKind == System.Text.Json.JsonValueKind.Number ? level.GetInt32() : 0)))
        .Where(p => p.Name.Length > 0).DistinctBy(p => p.User).ToList();

    public async Task<MergeRequest> CreateMergeRequest(string branch, string target, string title, string description)
    {
        var open = await ListAll($"{_project}/merge_requests?state=opened&source_branch={Uri.EscapeDataString(branch)}");
        if (open.Count > 0) return Read(open[0]);
        return Read(await Request(HttpMethod.Post, $"{_project}/merge_requests",
            new { SourceBranch = branch, TargetBranch = target, Title = title, Description = description, RemoveSourceBranch = true }));
    }

    public async Task<List<MergeRequest>> Pending() => (await ListAll($"{_project}/merge_requests?state=opened")).Select(Read).ToList();

    public async Task<List<MergeRequest>> Merged(DateTimeOffset? from, string target)
    {
        var url = $"{_project}/merge_requests?state=merged&target_branch={Uri.EscapeDataString(target)}";
        if (from != null) url += "&updated_after=" + Uri.EscapeDataString(from.Value.UtcDateTime.ToString("o"));
        return (await ListAll(url)).Select(Read).Where(s => from == null || s.MergedAt > from).OrderBy(s => s.MergedAt).ToList();
    }

    public async Task<List<string>> Files(int number) =>
        (await ListAll($"{_project}/merge_requests/{number}/diffs")).Select(d => S(d, "new_path")).ToList();

    public async Task<List<Thread>> Threads(int number)
    {
        var threads = new List<Thread>();
        foreach (var d in await ListAll($"{_project}/merge_requests/{number}/discussions"))
        {
            var notes = d.GetProperty("notes").EnumerateArray().Where(n => !n.GetProperty("system").GetBoolean()).ToList();
            if (notes.Count == 0) continue;
            string? file = null;
            int? line = null;
            if (notes[0].TryGetProperty("position", out var p) && p.ValueKind == JsonValueKind.Object)
            {
                file = S(p, "new_path");
                if (p.TryGetProperty("new_line", out var l) && l.ValueKind == JsonValueKind.Number) line = l.GetInt32();
            }
            threads.Add(new(S(d, "id"), file, line,
                notes[0].TryGetProperty("resolved", out var r) && r.ValueKind == JsonValueKind.True,
                notes.Select(n => new Note(S(n.GetProperty("author"), "name"), S(n, "body"), DateTimeOffset.Parse(S(n, "created_at")))).ToList()));
        }
        return threads;
    }

    /// <summary>The old line that matches a new line according to a diff; old is null if the line was added.</summary>
    public static (bool InDiff, int? Old) Location(string diff, int line)
    {
        int old = 0, current = 0;
        foreach (var l in diff.Split('\n'))
        {
            if (Regex.Match(l, @"^@@ -(\d+)(?:,\d+)? \+(\d+)") is { Success: true } m)
            {
                old = int.Parse(m.Groups[1].Value);
                current = int.Parse(m.Groups[2].Value);
                continue;
            }
            if (current == 0 || l.Length == 0) continue;
            if (l[0] == '+') { if (current == line) return (true, null); current++; }
            else if (l[0] == '-') old++;
            else if (l[0] == ' ') { if (current == line) return (true, old); old++; current++; }
        }
        return (false, null);
    }

    public async Task Comment(int number, string text, string? file = null, int? line = null)
    {
        var url = $"{_project}/merge_requests/{number}/discussions";
        if (file == null || line == null)
        {
            await Request(HttpMethod.Post, url, new { Body = text });
            return;
        }
        var diff = (await ListAll($"{_project}/merge_requests/{number}/diffs")).FirstOrDefault(d => S(d, "new_path") == file);
        if (diff.ValueKind == JsonValueKind.Object && Location(S(diff, "diff"), line.Value) is { InDiff: true } p)
        {
            var refs = (await Request(HttpMethod.Get, $"{_project}/merge_requests/{number}")).GetProperty("diff_refs");
            await Request(HttpMethod.Post, url, new
            {
                Body = text,
                Position = new
                {
                    PositionType = "text", BaseSha = S(refs, "base_sha"), StartSha = S(refs, "start_sha"), HeadSha = S(refs, "head_sha"),
                    NewPath = file, OldPath = S(diff, "old_path"), NewLine = line, OldLine = p.Old,
                },
            });
        }
        else // GitLab only anchors on lines visible in the diff: the place goes in the text
            await Request(HttpMethod.Post, url, new { Body = $"`{file}:{line}`\n\n{text}" });
    }

    public Task Respond(int number, string thread, string text) =>
        Request(HttpMethod.Post, $"{_project}/merge_requests/{number}/discussions/{thread}/notes", new { Body = text });

    public Task Approve(int number) => Request(HttpMethod.Post, $"{_project}/merge_requests/{number}/approve");

    public async Task<List<string>> Approvals(int number)
    {
        var r = await Request(HttpMethod.Get, $"{_project}/merge_requests/{number}/approvals");
        return r.TryGetProperty("approved_by", out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Select(x => S(x.GetProperty("user"), "name")).ToList()
            : [];
    }

    public Task Merge(int number) => Request(HttpMethod.Put, $"{_project}/merge_requests/{number}/merge", new { ShouldRemoveSourceBranch = true });

    private async Task<HttpResponseMessage> Probe(string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        Authorize(request);
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound)
        {
            response.Dispose();
            throw new ServerError(L.F("Server_Responded", (int)response.StatusCode));
        }
        return response;
    }

    public async Task<string> PublishEdition(string label, string name, string description, string package, string version, IReadOnlyList<Attachment> attachments)
    {
        using var release = await Probe($"{_project}/releases/{Uri.EscapeDataString(label)}");
        if (release.IsSuccessStatusCode)
        {
            using var json = JsonDocument.Parse(await release.Content.ReadAsStringAsync());
            var existing = json.RootElement;
            if (S(existing, "tag_name") != label || !existing.TryGetProperty("assets", out var assets) ||
                !assets.TryGetProperty("links", out var published) ||
                attachments.Any(a => !published.EnumerateArray().Any(l => S(l, "url") == PackageUrl(a))))
                throw new ServerError(L.F("Publishing_TagConflict", label));
            return existing.TryGetProperty("_links", out var page) ? S(page, "self") : "";
        }

        string PackageUrl(Attachment a) =>
            $"{_project}/packages/generic/{Uri.EscapeDataString(package)}/{Uri.EscapeDataString(version)}/{Uri.EscapeDataString(a.Name)}";

        var links = new List<object>();
        foreach (var a in attachments)
        {
            var url = PackageUrl(a);
            using var remote = await Probe(url);
            await using var f = File.OpenRead(a.FilePath);
            if (remote.IsSuccessStatusCode)
            {
                await using var stream = await remote.Content.ReadAsStreamAsync();
                var hash = await System.Security.Cryptography.SHA256.HashDataAsync(stream);
                var localHash = await System.Security.Cryptography.SHA256.HashDataAsync(f);
                if (!hash.SequenceEqual(localHash))
                    throw new ServerError(L.F("Publishing_FileConflict", a.Name));
            }
            else await Request(HttpMethod.Put, url, content: new StreamContent(f));
            links.Add(new { Name = a.Name, Url = url, LinkType = "package" });
        }
        var r = await Request(HttpMethod.Post, $"{_project}/releases",
            new { TagName = label, Name = name, Description = description, Assets = new { Links = links } });
        return r.TryGetProperty("_links", out var l) ? S(l, "self") : "";
    }
}
