using Avalonia.Controls;
using Avalonia.Threading;
using Textra.Engine;

namespace Textra.App;

/// <summary>
/// The assistants connected through the textra plugin (their MCP servers, <see cref="McpSessions"/>), in the
/// status bar: how many, and in the tooltip who, on which project and what they did last. A click opens their settings.
/// </summary>
internal sealed partial class ProjectSidebar
{
    private DispatcherTimer? _assistantsTimer;
    private string _assistantsShown = "";

    internal void PrepareAssistants()
    {
        shell.C<Button>("StatusAi").Click += (_, _) => _ = shell.Actions.Execute("settings.ai");
        _assistantsTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => _ = ShowAssistants());
        _assistantsTimer.Start();
        _ = ShowAssistants();
    }

    private async Task ShowAssistants()
    {
        List<McpSession> sessions;
        try { sessions = await Task.Run(McpSessions.List); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        var button = shell.C<Button>("StatusAi");
        // the one of this project first; those of other projects count too
        var here = shell.Session.ActiveProject == null ? sessions : sessions.Where(s => s.Project == null || Same(s.Project, shell.Session.ActiveProject.Root)).ToList();
        var signature = string.Join("|", sessions.Select(s => $"{s.Pid}:{s.Client}:{s.LastTool}:{s.LastCall}:{s.Project}")) + "#" + shell.Session.ActiveProject?.Root;
        if (signature == _assistantsShown) { UpdateAgo(sessions); return; }
        _assistantsShown = signature;
        button.IsVisible = sessions.Count > 0;
        if (sessions.Count == 0) return;
        var names = here.Select(s => Readable(s.Client)).Distinct().ToList();
        shell.C<TextBlock>("StatusAiText").Text = here.Count == 0 ? L.F("Ai_StatusOther", sessions.Count)
            : names.Count == 1 ? names[0] : L.F("Ai_StatusMany", here.Count);
        // a recent call shows as a live dot
        shell.C<Border>("StatusAiDot").IsVisible = here.Any(s => s.LastCall is { } t && DateTimeOffset.Now - t < TimeSpan.FromSeconds(30));
        UpdateAgo(sessions);
        Avalonia.Automation.AutomationProperties.SetName(button, shell.C<TextBlock>("StatusAiText").Text);
    }

    private void UpdateAgo(List<McpSession> sessions)
    {
        if (sessions.Count == 0) return;
        var lines = sessions.Select(s =>
        {
            var who = Readable(s.Client) + (s.ClientVersion.Length > 0 ? " " + s.ClientVersion : "");
            var where = s.Project == null ? L.T("Ai_NoProject") : Path.GetFileName(s.Project.TrimEnd('\\', '/'));
            var what = s.LastTool != null && s.LastCall is { } t ? L.F("Ai_LastCall", Tool(s.LastTool), Ago(t)) : L.F("Ai_ConnectedSince", Ago(s.Started));
            return $"{who} · {where}\n    {what}";
        });
        ToolTip.SetTip(shell.C<Button>("StatusAi"), L.T("Ai_StatusTitle") + "\n" + string.Join("\n", lines));
        shell.C<Border>("StatusAiDot").IsVisible = sessions.Any(s => (s.Project == null || shell.Session.ActiveProject == null || Same(s.Project, shell.Session.ActiveProject.Root))
            && s.LastCall is { } t && DateTimeOffset.Now - t < TimeSpan.FromSeconds(30));
    }

    private static bool Same(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>The client as people know it ("claude-code" is Claude Code).</summary>
    private static string Readable(string client) => client.ToLowerInvariant() switch
    {
        "" => L.T("Ai_Assistant"),
        var c when c.Contains("claude") => "Claude Code",
        var c when c.Contains("codex") => "Codex",
        _ => client,
    };

    /// <summary>What a tool does, in words.</summary>
    private static string Tool(string tool) => tool switch
    {
        "list_manuals" or "list_topics" => L.T("Ai_ToolList"),
        "read_topic" => L.T("Ai_ToolRead"),
        "write_topic" => L.T("Ai_ToolWrite"),
        "new_topic" => L.T("Ai_ToolNew"),
        "check" => L.T("Ai_ToolCheck"),
        "build" => L.T("Ai_ToolBuild"),
        _ => tool,
    };
}
