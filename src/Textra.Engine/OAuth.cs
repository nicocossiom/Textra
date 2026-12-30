using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Textra.Engine;

/// <summary>What GitLab returns on sign-in: the access token, the refresh token and when the first one expires.</summary>
public sealed record OAuthSession(string Access, string Renewal, DateTimeOffset Expires)
{
    /// <summary>It expires within two minutes or sooner: it is renewed before use.</summary>
    public bool AboutToExpire(DateTimeOffset now) => Expires - now < TimeSpan.FromMinutes(2);
}

/// <summary>
/// GitLab sign-in with OAuth: authorization code with PKCE (S256) and redirect to http://127.0.0.1:{port}/callback,
/// where the app listens. GitLab requires the (non-confidential) application to be registered with that exact address;
/// the client id is kept per server in the settings.
/// </summary>
public static class GitLabOAuth
{
    public const string Scopes = "api read_user write_repository";

    public static string Redirect(int port) => $"http://127.0.0.1:{port}/callback";

    /// <summary>A random 43-character verifier and its S256 challenge, both in base64url without padding.</summary>
    public static (string Verifier, string Challenge) Pkce()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    public static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string AuthorizationAddress(Uri server, string client, int port, string state, string challenge) =>
        new Uri(server, "/oauth/authorize") + "?" + Query(
            ("client_id", client), ("redirect_uri", Redirect(port)), ("response_type", "code"),
            ("state", state), ("scope", Scopes), ("code_challenge", challenge), ("code_challenge_method", "S256"));

    private static string Query(params (string Key, string Value)[] pairs) =>
        string.Join("&", pairs.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));

    /// <summary>
    /// Opens the browser on GitLab's authorization page, waits for the redirect on the local port and exchanges the code
    /// for the tokens. <paramref name="open"/> receives the address to open.
    /// </summary>
    public static async Task<OAuthSession> SignIn(Uri server, string client, int port, Action<string> open, CancellationToken cancel)
    {
        var (verifier, challenge) = Pkce();
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/callback/");
        try { listener.Start(); }
        catch (HttpListenerException e) { throw new ServerError(L.F("OAuth_CannotListen", port, e.Message)); }
        open(AuthorizationAddress(server, client, port, state, challenge));
        string? code = null;
        while (code == null)
        {
            var fetch = listener.GetContextAsync();
            var ready = await Task.WhenAny(fetch, Task.Delay(Timeout.Infinite, cancel));
            if (ready != fetch) throw new OperationCanceledException(cancel);
            var ctx = await fetch;
            var q = System.Web.HttpUtility.ParseQueryString(ctx.Request.Url?.Query ?? "");
            string? error = null;
            if (q["state"] != state) error = L.T("OAuth_WrongState");
            else if (q["error"] is { } e) error = q["error_description"] ?? e;
            else if (q["code"] is not { Length: > 0 } c) error = L.T("OAuth_NoCode");
            else code = c;
            // a minimal page for the browser tab; if the response is not for this request, keep waiting
            Respond(ctx, error == null ? L.T("OAuth_PageSignedIn") : L.F("OAuth_PageNotSignedIn", error));
            if (error != null && q["state"] == state) throw new ServerError(L.F("OAuth_NotAuthorized", error));
        }
        return await Request(server, ("grant_type", "authorization_code"), ("client_id", client), ("code", code),
            ("redirect_uri", Redirect(port)), ("code_verifier", verifier));
    }

    /// <summary>A new access token from the refresh token (GitLab gives a new refresh token too).</summary>
    public static Task<OAuthSession> Renew(Uri server, string client, int port, string renewal) =>
        Request(server, ("grant_type", "refresh_token"), ("client_id", client), ("refresh_token", renewal), ("redirect_uri", Redirect(port)));

    private static void Respond(HttpListenerContext ctx, string text)
    {
        var html = $"<!doctype html><html lang=\"{L.Language}\"><meta charset=utf-8><title>Textra</title><body style=\"font:15px system-ui;margin:48px\"><p>{WebUtility.HtmlEncode(text)}</p>";
        var bytes = Encoding.UTF8.GetBytes(html);
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? Access,
        [property: JsonPropertyName("refresh_token")] string? Renewal,
        [property: JsonPropertyName("expires_in")] int? Seconds,
        [property: JsonPropertyName("created_at")] long? Created);

    private static async Task<OAuthSession> Request(Uri server, params (string, string)[] fields)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var body = new FormUrlEncodedContent(fields.Select(c => new KeyValuePair<string, string>(c.Item1, c.Item2)));
        using var r = await http.PostAsync(new Uri(server, "/oauth/token"), body);
        var text = await r.Content.ReadAsStringAsync();
        if (!r.IsSuccessStatusCode)
        {
            string? reason = null;
            try { using var j = JsonDocument.Parse(text); reason = j.RootElement.TryGetProperty("error_description", out var d) ? d.GetString() : j.RootElement.TryGetProperty("error", out var e) ? e.GetString() : null; }
            catch (JsonException) { }
            throw new ServerError(reason != null ? L.F("OAuth_RejectedWithReason", (int)r.StatusCode, reason) : L.F("OAuth_Rejected", (int)r.StatusCode));
        }
        var t = JsonSerializer.Deserialize<TokenResponse>(text);
        if (t?.Access is not { Length: > 0 } access) throw new ServerError(L.T("OAuth_NoToken"));
        var from = t.Created is { } c ? DateTimeOffset.FromUnixTimeSeconds(c) : DateTimeOffset.UtcNow;
        // with no expiry stated, GitLab's: two hours
        return new OAuthSession(access, t.Renewal ?? "", from.AddSeconds(t.Seconds ?? 7200));
    }
}

/// <summary>Desktop credential stores. Keep existing Windows target names for compatibility.</summary>
public static class Credentials
{
    /// <summary>The tests use another prefix so as not to touch the user's real session.</summary>
    public static string Prefix { get; set; } = "Textra.Desktop";

    public static string Target(string host) => $"{Prefix}/gitlab/{host}";

    private static T Native<T>(Func<T> operation, T fallback)
    {
        try { return operation(); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return fallback;
        }
    }

    public static bool Save(string target, string secret) => Native(() =>
        OperatingSystem.IsMacOS() ? MacVault.Store(target, secret) :
        OperatingSystem.IsLinux() ? LinuxVault.Store(target, secret) : SaveWindows(target, secret), false);

    private static bool SaveWindows(string target, string secret)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var bytes = Encoding.UTF8.GetBytes(secret);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var c = new CREDENTIAL
            {
                Type = 1, // CRED_TYPE_GENERIC
                TargetName = target,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = 2, // CRED_PERSIST_LOCAL_MACHINE: only this user on this computer
                UserName = "oauth2",
            };
            return CredWrite(ref c, 0);
        }
        finally { Marshal.FreeHGlobal(blob); }
    }

    public static string? Read(string target) => Native(() =>
        OperatingSystem.IsMacOS() ? MacVault.Read(target) :
        OperatingSystem.IsLinux() ? LinuxVault.Read(target) : ReadWindows(target), null);

    private static string? ReadWindows(string target)
    {
        if (!OperatingSystem.IsWindows() || !CredRead(target, 1, 0, out var p)) return null;
        try
        {
            var c = Marshal.PtrToStructure<CREDENTIAL>(p);
            if (c.CredentialBlobSize == 0) return "";
            var bytes = new byte[c.CredentialBlobSize];
            Marshal.Copy(c.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally { CredFree(p); }
    }

    public static bool Delete(string target) => Native(() =>
        OperatingSystem.IsMacOS() ? MacVault.Forget(target) :
        OperatingSystem.IsLinux() ? LinuxVault.Forget(target) :
        OperatingSystem.IsWindows() && (CredDelete(target, 1, 0) || Marshal.GetLastWin32Error() == 1168), false);

    public static bool SaveSession(string host, OAuthSession s) => Save(Target(host), JsonSerializer.Serialize(s));

    public static OAuthSession? ReadSession(string host)
    {
        try { return Read(Target(host)) is { Length: > 0 } t ? JsonSerializer.Deserialize<OAuthSession>(t) : null; }
        catch (JsonException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref CREDENTIAL credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
