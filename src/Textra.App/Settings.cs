using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Textra.Engine;

namespace Textra.App;

/// <summary>User preferences and desktop sign-in sessions.</summary>
public sealed class Settings : Tessera.Editor.IBoardPreferences
{
    public string? Project { get; set; }
    public string? Manual { get; set; }
    /// <summary>The colour theme's id (<see cref="Textra.App.Theme.Themes"/>).</summary>
    public string Theme { get; set; } = "system";
    public string AppIcon { get; set; } = OperatingSystem.IsWindows() ? "dove" : "follow";
    /// <summary>Accent colour: "theme" (the theme's own), one of the accents offered, or #RRGGBB.</summary>
    public string Accent { get; set; } = "theme";
    public string BoardAppearance { get; set; } = "auto";
    public string? BoardLightBackground { get; set; }
    public string? BoardDarkBackground { get; set; }
    public bool BoardMinimap { get; set; } = true;
    public bool BoardGrid { get; set; } = true;
    public bool AccentSelection { get; set; } = true;
    public Dictionary<string, string> CustomAccents { get; set; } = [];
    public string? Token { get; set; }
    /// <summary>The user signed out: the GITLAB_TOKEN variable is not used until they sign in again.</summary>
    public bool NoSession { get; set; }
    /// <summary>The "Before you start" guide has been seen (it shows the first time the app opens).</summary>
    public bool GuideSeen { get; set; }
    /// <summary>
    /// Where updates come from, if not the default (the editor's project on GitLab): another GitLab project's address, or
    /// a folder or address with the packages tools/package.ps1 makes.
    /// </summary>
    public string? Updates { get; set; }
    public DateTime? LastCheck { get; set; }
    /// <summary>"compact" (the default) or "normal".</summary>
    public string Density { get; set; } = "compact";
    /// <summary>Dark preview: "follow" (as the app), "light" (light) or "dark" (dark).</summary>
    public string DarkPreview { get; set; } = "follow";
    public bool Vim { get; set; }
    public bool VimCursorBlink { get; set; } = true;
    public string LeaderKey { get; set; } = " ";
    public Dictionary<string, string> LeaderOverrides { get; set; } = [];
    public bool LeaderHints { get; set; } = true;
    public bool GitGutter { get; set; }
    /// <summary>Who changed the block with the cursor last, faint at its end (inline blame).</summary>
    public bool InlineBlame { get; set; } = true;
    public bool SourceMode { get; set; }
    public bool Spelling { get; set; } = true;
    public int Font { get; set; } = 14;
    public int Width { get; set; } = 760;
    public bool FullWidth { get; set; }
    public int Delay { get; set; } = 400;
    /// <summary>0: errors only; 1: errors and warnings; 2: everything.</summary>
    public int Diagnostics { get; set; } = 2;
    public double SideWidth { get; set; } = 270;
    public double PreviewRatio { get; set; } = 0.8;
    public double ProblemsHeight { get; set; } = 170;
    public bool ShowSide { get; set; } = true;
    public string? ExportTemplate { get; set; }
    public string? ExportManual { get; set; }
    public string[]? ExportConditions { get; set; }
    public string? ExportFolder { get; set; }
    public bool ExportInteractiveDiagrams { get; set; }
    public int ExportFormats { get; set; } = 3;
    public int ExportScope { get; set; }
    public bool OpenExport { get; set; } = true;
    public bool ShowPreview { get; set; }
    public bool? PdfPreviewSelected { get; set; }

    /// <summary>The preview follows the editor (and the editor the preview); off, each stays where it is left.</summary>
    public bool PreviewFollows { get; set; } = true;
    public Dictionary<string, bool> ProblemFilters { get; set; } = [];
    public int ProblemGrouping { get; set; }
    public bool CurrentTopicOnly { get; set; }
    public bool ShowProblems { get; set; } = true;
    /// <summary>The sections of the Git panel that are folded, by name.</summary>
    public List<string> FoldedGitSections { get; set; } = [];
    /// <summary>The Git panel's changes as a tree by manual and folder; false: a flat list.</summary>
    public bool ChangesAsTree { get; set; } = true;
    // Sample copies are editable, but their temporary paths do not belong in project history.
    internal static bool IsSampleCopy(string root) =>
        Path.GetFileName(root).StartsWith("Textra-", StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.GetDirectoryName(root), Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
        && File.Exists(Path.Combine(root, "shared", "practice.md"));

    public List<string> RecentItems { get; set; } = [];
    public Dictionary<string, string> Shortcuts { get; set; } = [];
    /// <summary>Editor groups and their tabs, per project and manual ("root|manual").</summary>
    public Dictionary<string, SavedGroups> Groups { get; set; } = [];
    /// <summary>The id of the application registered on each GitLab server, to sign in with OAuth.</summary>
    public Dictionary<string, string> OAuthClients { get; set; } = [];
    /// <summary>Local port of GitLab's redirect (http://127.0.0.1:port/callback, the one registered in the application).</summary>
    public int OAuthPort { get; set; } = 51789;
    /// <summary>
    /// OAuth sessions encrypted with the Windows account, only when Credential Manager is not available (restricted
    /// Windows sessions).
    /// </summary>
    public Dictionary<string, string> EncryptedSessions { get; set; } = [];
    // Ignore stale credentials if a locked store prevented replacement or deletion.
    public HashSet<string> IgnoredCredentials { get; set; } = [];

    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static string Folder => Environment.GetEnvironmentVariable("TEXTRA_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Textra.Desktop.Data");

    public static Settings Read()
    {
        // with separate data (the tests), separate credentials too
        if (Environment.GetEnvironmentVariable("TEXTRA_DATA") is { Length: > 0 }) Credentials.Prefix = "Textra.Desktop.Tests";
        try
        {
            if (!File.Exists(FilePath)) return new();
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new();
            // Older profiles saved the automatically opened Web tab as visible.
            if (settings.PdfPreviewSelected == null) settings.ShowPreview = false;
            settings.RecentItems.RemoveAll(IsSampleCopy);
            return settings;
        }
        catch (Exception e) when (e is IOException or JsonException) { return new(); }
    }

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, WriteOptions));
    }

    // Never serialize this fallback when a desktop keyring is unavailable.
    private readonly Dictionary<string, OAuthSession> _temporarySessions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The GitLab token, in order: the GITLAB_TOKEN variable, the OAuth session (renewed if about to expire) or the
    /// personal access token saved in the app. Only these: the app talks to GitLab's API itself and needs no other tool.
    /// </summary>
    public async Task<string?> ReadToken(string host)
    {
        // GitHub credentials must never be used with the GitLab API.
        if (NoSession || host.TrimEnd('.').Equals("github.com", StringComparison.OrdinalIgnoreCase)) return null;
        if (host.Equals(Environment.GetEnvironmentVariable("GITLAB_HOST") ?? "gitlab.com", StringComparison.OrdinalIgnoreCase)
            && Environment.GetEnvironmentVariable("GITLAB_TOKEN") is { Length: > 0 } environment) return environment;
        if (await ReadOAuthSession(host) is { } oauth) return oauth;
        if (OperatingSystem.IsWindows() && Token != null && host.Equals(AccountHost, StringComparison.OrdinalIgnoreCase))
        {
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Token), null, DataProtectionScope.CurrentUser)); }
            catch (CryptographicException) { }
        }
        return null;
    }

    /// <summary>Tests only: a local fake GitLab (TEXTRA_OAUTH_SERVER) instead of https://server.</summary>
    public static Uri? TestOAuthServer =>
        Environment.GetEnvironmentVariable("TEXTRA_OAUTH_SERVER") is { Length: > 0 } s ? new Uri(s) : null;

    private static Uri OAuthAddress(string host) => TestOAuthServer ?? new Uri("https://" + host);

    private static readonly SemaphoreSlim _renewing = new(1, 1);

    private async Task<string?> ReadOAuthSession(string host)
    {
        if (ReadSession(host) is not { } s) return null;
        if (!s.AboutToExpire(DateTimeOffset.UtcNow)) return s.Access;
        if (s.Renewal.Length == 0 || OAuthClient(host) is not { } client) return null;
        await _renewing.WaitAsync();
        try
        {
            // another call may have renewed it while this one waited
            if (ReadSession(host) is { } other && !other.AboutToExpire(DateTimeOffset.UtcNow)) return other.Access;
            var renewed = await GitLabOAuth.Renew(OAuthAddress(host), client, OAuthPort, s.Renewal);
            SaveSession(host, renewed);
            return renewed.Access;
        }
        catch (Exception e) when (e is ServerError or HttpRequestException or TaskCanceledException)
        {
            // renewal refused (revoked or expired): it is deleted so as not to retry; the other methods remain
            if (e is ServerError) DeleteSession(host);
            return null;
        }
        finally { _renewing.Release(); }
    }

    /// <summary>Signs in with OAuth in the browser and keeps the session in the desktop credential store.</summary>
    public async Task SignInWithOAuth(string host, Action<string> open, CancellationToken cancel)
    {
        if (OAuthClient(host) is not { } client)
            throw new ServerError(L.F("Settings_MissingOAuthClient", host));
        var s = await GitLabOAuth.SignIn(OAuthAddress(host), client, OAuthPort, open, cancel);
        RememberRepositorySession(host, s);
    }

    public bool HasOAuthSession(string host) => ReadSession(host) != null;

    /// <summary>
    /// The id of the app's OAuth application on a server: the one written in the settings or, failing that, the one
    /// built into the app (AssemblyMetadata GitLabOAuth.&lt;host&gt; in the .csproj), so that signing in is only a click.
    /// </summary>
    public string? OAuthClient(string host) =>
        OAuthClients.TryGetValue(host, out var c) && c.Trim().Length > 0 ? c.Trim() : BuiltInOAuthClient(host);

    public static string? BuiltInOAuthClient(string host) =>
        System.Reflection.CustomAttributeExtensions.GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(typeof(Settings).Assembly)
            .FirstOrDefault(a => a.Key.Equals(host == "github.com" ? "GitHubOAuth" : "GitLabOAuth." + host, StringComparison.OrdinalIgnoreCase))?.Value is { Length: > 0 } v ? v : null;

    internal bool UsesBrowserLogin(string host) => ReadSession(host) is { Renewal.Length: > 0 };

    public string SessionLocation(string host) =>
        _temporarySessions.ContainsKey(host) ? "memory" :
        ReadSession(host) == null ? "" :
        OperatingSystem.IsWindows() && EncryptedSessions.ContainsKey(host) ? "encrypted" : "credentials";

    private OAuthSession? ReadSession(string host)
    {
        if (_temporarySessions.TryGetValue(host, out var session)) return session;
        if (!OperatingSystem.IsWindows() || !EncryptedSessions.TryGetValue(host, out var encrypted))
            return IgnoredCredentials.Contains(host) ? null : Credentials.ReadSession(host);
        try { return JsonSerializer.Deserialize<OAuthSession>(Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(encrypted), null, DataProtectionScope.CurrentUser))); }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException) { return null; }
    }

    private void SaveSession(string host, OAuthSession s)
    {
        _temporarySessions.Remove(host);
        EncryptedSessions.Remove(host);
        if (Credentials.SaveSession(host, s)) IgnoredCredentials.Remove(host);
        else
        {
            IgnoredCredentials.Add(host);
            _temporarySessions[host] = s;
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    EncryptedSessions[host] = Convert.ToBase64String(ProtectedData.Protect(
                        JsonSerializer.SerializeToUtf8Bytes(s), null, DataProtectionScope.CurrentUser));
                    _temporarySessions.Remove(host);
                }
                catch (CryptographicException) { /* Session stays in memory. */ }
            }
        }
        Save();
    }

    private void DeleteSession(string host)
    {
        _temporarySessions.Remove(host);
        bool deleted = Credentials.Delete(Credentials.Target(host));
        bool changed = deleted ? IgnoredCredentials.Remove(host) : IgnoredCredentials.Add(host);
        if (EncryptedSessions.Remove(host) || changed) Save();
    }

    /// <summary>Signs out: deletes the OAuth session and the saved token.</summary>
    public void SignOut(string host)
    {
        DeleteSession(host);
        Token = null;
        NoSession = true;
        Save();
    }

    /// <summary>The GitLab.com account even if the project has no remote: for the profile and the status bar.</summary>
    public async Task<IServer?> Account() => await ReadToken(AccountHost) is { } token ? Connection(AccountHost, "", token) : null;

    internal Task<string?> GitCredential(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            ? Task.FromResult(ReadSession("github.com") is { } s && !s.AboutToExpire(DateTimeOffset.UtcNow) ? s.Access : null)
            : ReadToken(host);

    internal void RememberRepositorySession(string host, OAuthSession session)
    {
        if (host != "github.com")
        {
            AccountHost = host;
            NoSession = false;
            Token = null;
        }
        SaveSession(host, session);
    }

    internal void ForgetRepositorySession(string host)
    {
        DeleteSession(host);
        if (host != "github.com" && host == AccountHost) { NoSession = true; Token = null; }
        Save();
    }

    /// <summary>The last GitLab account selected in Textra.</summary>
    public string AccountHost { get; set; } = "gitlab.com";

    /// <summary>The project's server, or null if there is no GitLab remote or token.</summary>
    public async Task<IServer?> Server(Git git) => await Server(await git.RemoteUrl());

    /// <summary>The server of a remote's address, or null if it is not GitLab's or there is no token.</summary>
    public async Task<IServer?> Server(string? remoteUrl)
    {
        if (remoteUrl == null || GitLab.AnalyzeRemote(remoteUrl) is not { } r) return null;
        return await ReadToken(r.Host) is { } token ? Connection(r.Host, r.Project, token) : null;
    }

    private readonly Dictionary<(string, string, string), GitLab> _connections = [];

    /// <summary>The same connection while the token does not change (a renewed OAuth token makes a new one).</summary>
    private GitLab Connection(string host, string project, string token)
    {
        lock (_connections)
        {
            if (_connections.Count > 32) _connections.Clear();
            var key = (host, project, token);
            return _connections.TryGetValue(key, out var c) ? c : _connections[key] = new GitLab(host, project, token);
        }
    }
}
