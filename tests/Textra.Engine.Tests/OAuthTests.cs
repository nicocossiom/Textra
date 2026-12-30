using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

public class OAuthTests
{
    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    /// <summary>The browser: follows the redirect from the authorization page back to the app.</summary>
    private static void Navigate(string url) => _ = Task.Run(async () => { using var h = new HttpClient(); await h.GetAsync(url); });

    [Fact]
    public void PkceS256()
    {
        var (verifier, challenge) = GitLabOAuth.Pkce();
        Assert.Equal(43, verifier.Length);
        Assert.Equal(GitLabOAuth.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))), challenge);
        Assert.DoesNotContain('=', challenge);
        var url = GitLabOAuth.AuthorizationAddress(new Uri("https://gitlab.com"), "id", 51789, "e", challenge);
        Assert.StartsWith("https://gitlab.com/oauth/authorize?client_id=id&redirect_uri=http%3A%2F%2F127.0.0.1%3A51789%2Fcallback", url);
        Assert.Contains("scope=api%20read_user%20write_repository", url);
    }

    [Fact]
    public async Task SignInAndRefresh()
    {
        using var gitlab = new FakeGitLabOAuth();
        var port = FreePort();
        var s = await GitLabOAuth.SignIn(gitlab.Address, "cliente", port, Navigate, new CancellationTokenSource(10000).Token);
        Assert.Equal("acceso-1", s.Access);
        Assert.Equal("renovar-1", s.Renewal);
        Assert.False(s.AboutToExpire(DateTimeOffset.UtcNow));
        Assert.Equal($"http://127.0.0.1:{port}/callback", gitlab.Requests[0]["redirect_uri"]);
        var renewed = await GitLabOAuth.Renew(gitlab.Address, "cliente", port, s.Renewal);
        Assert.Equal("acceso-2", renewed.Access);
        await Assert.ThrowsAsync<ServerError>(() => GitLabOAuth.Renew(gitlab.Address, "cliente", port, "renovar-1"));
    }

    [Fact]
    public async Task CancelsWithoutResponse()
    {
        using var gitlab = new FakeGitLabOAuth();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            GitLabOAuth.SignIn(gitlab.Address, "cliente", FreePort(), _ => { }, new CancellationTokenSource(300).Token));
    }

    [Fact]
    public void DesktopCredentials()
    {
        var host = $"prueba-{Guid.NewGuid():N}.invalid";
        Credentials.Prefix = "Textra.Desktop.Tests";
        try
        {
            Assert.Null(Credentials.ReadSession(host));
            var s = new OAuthSession("a", "r", DateTimeOffset.UtcNow.AddMinutes(1));
            // Headless builds may have no unlocked desktop credential store.
            if (!Credentials.SaveSession(host, s)) return;
            Assert.Null(Credentials.ReadSession("other-" + host));
            Assert.Equal(s, Credentials.ReadSession(host));
            var replacement = s with { Access = "replacement" };
            Assert.True(Credentials.SaveSession(host, replacement));
            Assert.Equal(replacement, Credentials.ReadSession(host));
            Assert.True(Credentials.ReadSession(host)!.AboutToExpire(DateTimeOffset.UtcNow));
        }
        finally { Credentials.Delete(Credentials.Target(host)); }
        Assert.Null(Credentials.ReadSession(host));
    }
}
