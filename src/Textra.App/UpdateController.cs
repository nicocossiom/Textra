using Avalonia.Controls;
using Velopack;

namespace Textra.App;

/// <summary>
/// Updating the installed app. The source is the editor's project on GitLab (its editor/v* releases, with the usual
/// token) unless the settings or TEXTRA_UPDATES give another: a GitLab project's address, or a folder or
/// address with the packages tools/package.ps1 makes.
/// </summary>
internal sealed class UpdateController(MainWindow shell)
{
    private UpdateManager? _manager;
    private UpdateInfo? _newRelease;

    /// <summary>The update manager, or the reason there is none.</summary>
    private async Task<(UpdateManager? Manager, string Reason)> Manager()
    {
        var source = UpdateSource();
        UpdateManager manager;
        if (source == null) return (null, L.T("Update_NoSource"));
        if (AsGitLabProject(source) is { } project)
        {
            if (await shell.CurrentSettings.ReadToken(project.Host) is not { } token) return (null, L.T("Update_NoSession"));
            manager = new UpdateManager(new GitLabSource(project, token));
        }
        else manager = new UpdateManager(source);
        return manager.IsInstalled ? (manager, "") : (null, L.T("Update_OnlyInstalled"));
    }

    /// <summary>The default source: the editor's project on GitLab, as the .csproj gives it.</summary>
    internal static string? DefaultUpdateSource => GitLabSource.EditorProject()?.ToString().TrimEnd('/');

    private string? UpdateSource() =>
        Environment.GetEnvironmentVariable("TEXTRA_UPDATES") is { Length: > 0 } v ? v.Trim()
        : shell.CurrentSettings.Updates is { Length: > 0 } s ? s.Trim() : DefaultUpdateSource;

    /// <summary>An https address is a GitLab project's; a folder (or any other address) holds the packages.</summary>
    private static Uri? AsGitLabProject(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.AbsolutePath.Trim('/').Contains('/') ? u : null;

    /// <summary>Whether a source answers, and what it has: for the settings' "Check" button.</summary>
    internal async Task<(bool Ok, string Text)> TestUpdateSource(string source)
    {
        try
        {
            if (AsGitLabProject(source) is { } project)
            {
                if (await shell.CurrentSettings.ReadToken(project.Host) is not { } token) return (false, L.T("Update_NoSession"));
                var versions = await new GitLabSource(project, token).Versions();
                return versions.Count == 0 ? (false, L.T("Update_SourceNoVersions")) : (true, L.F("Update_SourceVersions", versions.Count, versions[0]));
            }
            if (Directory.Exists(source))
                return Directory.GetFiles(source, "releases.*.json").Length > 0 ? (true, L.T("Update_SourceFolderOk")) : (false, L.T("Update_SourceFolderEmpty"));
            if (Uri.TryCreate(source, UriKind.Absolute, out var address) && address.Scheme is "http" or "https")
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                using var r = await http.GetAsync(new Uri(address.ToString().TrimEnd('/') + "/releases.win.json"));
                return r.IsSuccessStatusCode ? (true, L.T("Update_SourceFolderOk")) : (false, L.F("Update_SourceResponded", (int)r.StatusCode));
            }
            return (false, L.T("Update_SourceNotFound"));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return (false, L.F("Update_CheckFailed", e.Message.Split('\n')[0]));
        }
    }

    internal async Task CheckForUpdates()
    {
        var (manager, reason) = await Manager();
        if (manager == null)
        {
            shell.Report(reason);
            return;
        }
        UpdateInfo? release;
        try
        {
            using (shell.Automation?.Busy("checking for updates"))
                release = await manager.CheckForUpdatesAsync();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            shell.Report(L.F("Update_CheckFailed", e.Message));
            return;
        }
        shell.CurrentSettings.LastCheck = DateTime.Now;
        shell.CurrentSettings.Save();
        if (release == null)
        {
            shell.Report(L.F("Update_UpToDate", manager.CurrentVersion));
            return;
        }
        if (await Dialogs.Confirm(shell, L.T("Update_Title"), L.F("Update_Confirm", release.TargetFullRelease.Version, manager.CurrentVersion), L.T("Update_Title")))
            await Update(manager, release);
    }

    /// <summary>At start-up, at most once a day, and silently if there is no new version or it cannot be checked.</summary>
    internal async Task CheckOnLaunch()
    {
        // in the tests the notice would cover the window, except in the test that checks it
        if (shell.Automation != null && Environment.GetEnvironmentVariable("TEXTRA_CHECK_UPDATES") != "1") return;
        if (shell.CurrentSettings.LastCheck is { } last && DateTime.Now - last < TimeSpan.FromDays(1)) return;
        try
        {
            var (manager, _) = await Manager();
            if (manager == null) return;
            UpdateInfo? release;
            using (shell.Automation?.Busy("checking for updates"))
                release = await manager.CheckForUpdatesAsync();
            shell.CurrentSettings.LastCheck = DateTime.Now;
            shell.CurrentSettings.Save();
            if (release == null) return;
            (_manager, _newRelease) = (manager, release);
            shell.C<TextBlock>("VersionWarningText").Text = L.F("Update_Available", release.TargetFullRelease.Version);
            shell.C<Border>("VersionWarning").IsVisible = true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { }
    }

    internal void PrepareVersionNotice()
    {
        shell.C<Button>("WarningLater").Click += (_, _) => shell.C<Border>("VersionWarning").IsVisible = false;
        shell.C<Button>("UpdateWarning").Click += async (_, _) =>
        {
            shell.C<Border>("VersionWarning").IsVisible = false;
            if (_manager != null && _newRelease != null) await shell.Try(() => Update(_manager, _newRelease));
        };
    }

    private async Task Update(UpdateManager manager, UpdateInfo release)
    {
        shell.Report(L.F("Update_Downloading", release.TargetFullRelease.Version));
        using (shell.Automation?.Busy("downloading the update"))
            await manager.DownloadUpdatesAsync(release);
        await shell.Session.Flush(requireEditor: true);
        await shell.TabGroups.FlushInactive();
        shell.SaveLayout();
        manager.ApplyUpdatesAndRestart(release);
    }
}
