using System.Net.Http.Headers;
using System.Text.Json;
using Textra.Engine;

namespace Textra.App;

/// <summary>Desktop OAuth device authorization and the authenticated user's repository list.</summary>
internal sealed class GitHub(HttpClient http)
{
    internal static readonly GitHub Instance = new(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }));

    private async Task<JsonElement> Request(string url, string? token, CancellationToken cancel,
        params (string Key, string Value)[] form)
    {
        using var request = new HttpRequestMessage(form.Length == 0 ? HttpMethod.Get : HttpMethod.Post, url);
        request.Headers.UserAgent.ParseAdd("Textra-Desktop/1.0");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (form.Length != 0) request.Content = new FormUrlEncodedContent(form.Select(f => KeyValuePair.Create(f.Key, f.Value)));
        using var response = await http.SendAsync(request, cancel);
        if (!response.IsSuccessStatusCode) throw new ServerError(L.F("StartScreen_ConnectionFailed", "github.com"));
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancel));
        return document.RootElement.Clone();
    }

    internal async Task<OAuthSession> SignIn(string client, Action<string> showCode, CancellationToken cancel)
    {
        var device = await Request("https://github.com/login/device/code", null, cancel,
            ("client_id", client), ("scope", "repo"));
        if (!device.TryGetProperty("device_code", out var code)) throw new ServerError(L.T("StartScreen_DeviceFailed"));
        showCode(device.GetProperty("user_code").GetString()!);
        var interval = Math.Max(1, device.GetProperty("interval").GetInt32());
        var deadline = DateTimeOffset.UtcNow.AddSeconds(device.GetProperty("expires_in").GetInt32());
        while (DateTimeOffset.UtcNow.AddSeconds(interval) < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval), cancel);
            var result = await Request("https://github.com/login/oauth/access_token", null, cancel,
                ("client_id", client), ("device_code", code.GetString()!),
                ("grant_type", "urn:ietf:params:oauth:grant-type:device_code"));
            if (result.TryGetProperty("access_token", out var access))
                return new OAuthSession(access.GetString()!, "", result.TryGetProperty("expires_in", out var expiry)
                    ? DateTimeOffset.UtcNow.AddSeconds(expiry.GetInt32()) : DateTimeOffset.MaxValue);
            switch (result.GetProperty("error").GetString())
            {
                case "authorization_pending": break;
                case "slow_down": interval += 5; break;
                default: throw new ServerError(L.T("StartScreen_DeviceFailed"));
            }
        }
        throw new ServerError(L.T("StartScreen_Timeout"));
    }

    internal async Task<List<RemoteProject>> Repositories(string token, CancellationToken cancel)
    {
        var projects = new List<RemoteProject>();
        for (int page = 1; ; page++)
        {
            var entries = await Request($"https://api.github.com/user/repos?sort=updated&per_page=100&page={page}", token, cancel);
            foreach (var p in entries.EnumerateArray())
            {
                string Field(string key) => p.TryGetProperty(key, out var item) ? item.GetString() ?? "" : "";
                projects.Add(new RemoteProject(Field("name"), Field("full_name"), Field("clone_url"), Field("description"),
                    DateTimeOffset.TryParse(Field("updated_at"), out var date) ? date : null,
                    p.GetProperty("owner").GetProperty("avatar_url").GetString()));
            }
            if (entries.GetArrayLength() < 100) return projects;
        }
    }
}
