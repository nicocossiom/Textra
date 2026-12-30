using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using Textra.Engine;

namespace Textra.Engine.Tests;

/// <summary>
/// A fake GitLab with the two OAuth endpoints: /oauth/authorize redirects back to the app with a code (as if the person
/// had authorized it) and /oauth/token checks the PKCE verifier and hands out tokens.
/// </summary>
public sealed class FakeGitLabOAuth : IDisposable
{
    private readonly HttpListener _listener = new();
    private string? _challenge;
    public Uri Address { get; }
    public List<Dictionary<string, string>> Requests { get; } = [];
    public int Issued { get; private set; }
    /// <summary>Seconds the tokens it hands out are valid for.</summary>
    public int Expiry { get; set; } = 7200;

    public FakeGitLabOAuth()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        Address = new Uri($"http://127.0.0.1:{port}/");
        _listener.Prefixes.Add(Address.ToString());
        _listener.Start();
        _ = Task.Run(Serve);
    }

    private async Task Serve()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
            var r = ctx.Request;
            if (r.Url!.AbsolutePath == "/oauth/authorize")
            {
                var q = HttpUtility.ParseQueryString(r.Url.Query);
                _challenge = q["code_challenge"];
                var ok = q["response_type"] == "code" && q["code_challenge_method"] == "S256" && q["scope"] == GitLabOAuth.Scopes;
                ctx.Response.Redirect($"{q["redirect_uri"]}?{(ok ? "code=code-1" : "error=invalid_request")}&state={Uri.EscapeDataString(q["state"]!)}");
                ctx.Response.Close();
                continue;
            }
            var body = HttpUtility.ParseQueryString(await new StreamReader(r.InputStream).ReadToEndAsync());
            var fields = body.AllKeys.ToDictionary(k => k!, k => body[k]!);
            Requests.Add(fields);
            var valid = fields["grant_type"] switch
            {
                "authorization_code" => fields["code"] == "code-1" && _challenge == GitLabOAuth.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(fields["code_verifier"]))),
                "refresh_token" => fields["refresh_token"] == $"renovar-{Issued}",
                _ => false,
            };
            string json;
            if (valid)
            {
                Issued++;
                ctx.Response.StatusCode = 200;
                json = $"{{\"access_token\":\"acceso-{Issued}\",\"refresh_token\":\"renovar-{Issued}\",\"expires_in\":{Expiry},\"created_at\":{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}}}";
            }
            else
            {
                ctx.Response.StatusCode = 400;
                json = "{\"error\":\"invalid_grant\",\"error_description\":\"Código no válido\"}";
            }
            var bytes = Encoding.UTF8.GetBytes(json);
            ctx.Response.ContentType = "application/json";
            ctx.Response.OutputStream.Write(bytes);
            ctx.Response.Close();
        }
    }

    public void Dispose() => _listener.Close();
}
