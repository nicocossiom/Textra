using System.Diagnostics;
using System.Text;

namespace Textra.App;

/// <summary>
/// Claude Code and Codex on this computer, and the textra plugin in them. The plugin ships with the app (its
/// plugin folder is a marketplace for both) and is installed with each assistant's own command line.
/// </summary>
internal sealed record Assistant(string Id, string Name, string Program, string InstallPage)
{
    public const string Plugin = "textra";
    public const string Marketplace = "textra";
    public const string PluginId = Plugin + "@" + Marketplace;

    public static readonly Assistant Claude = new("claude", "Claude Code", "claude", "https://docs.claude.com/en/docs/claude-code/setup");
    public static readonly Assistant Codex = new("codex", "Codex", "codex", "https://developers.openai.com/codex/cli");
    public static readonly Assistant[] All = [Claude, Codex];

    /// <summary>The marketplace folder shipped beside the app.</summary>
    public static string PluginFolder => Path.Combine(AppContext.BaseDirectory, "plugin");

    /// <summary>The assistant's program, from the PATH or where its installer puts it; null if it is not installed.</summary>
    public string? Find() => FindProgram(Program, Id == "claude" ? [Path.Combine(Home, ".local", "bin")] : []);

    /// <summary>Whether the plugin is installed: read from the assistant's own files, which is instant.</summary>
    public bool HasPlugin()
    {
        try
        {
            if (Id == "claude")
            {
                var file = Path.Combine(ClaudeHome, "plugins", "installed_plugins.json");
                return File.Exists(file) && File.ReadAllText(file).Contains($"\"{PluginId}\"", StringComparison.Ordinal);
            }
            var config = Path.Combine(CodexHome, "config.toml");
            return File.Exists(config) && File.ReadAllText(config).Contains($"[plugins.\"{PluginId}\"]", StringComparison.Ordinal);
        }
        catch (IOException) { return false; }
    }

    /// <summary>The version of the plugin installed in the assistant, when the assistant records it (Claude Code does).</summary>
    public string? InstalledVersion()
    {
        if (Id != "claude") return null;
        try
        {
            var file = Path.Combine(ClaudeHome, "plugins", "installed_plugins.json");
            if (!File.Exists(file)) return null;
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            var plugins = json.RootElement.TryGetProperty("plugins", out var p) ? p : json.RootElement;
            if (!plugins.TryGetProperty(PluginId, out var entries)) return null;
            var entry = entries.ValueKind == System.Text.Json.JsonValueKind.Array ? entries.EnumerateArray().FirstOrDefault() : entries;
            return entry.ValueKind == System.Text.Json.JsonValueKind.Object && entry.TryGetProperty("version", out var v) ? v.GetString() : null;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>The version of the plugin that ships with this app.</summary>
    public static string? ShippedVersion()
    {
        try
        {
            var file = Path.Combine(PluginFolder, Plugin, ".claude-plugin", "plugin.json");
            if (!File.Exists(file)) return null;
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            return json.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Adds the app's marketplace (again, which refreshes it) and installs or updates the plugin in it.</summary>
    public async Task Install()
    {
        var program = Find() ?? throw new InvalidOperationException(L.F("Ai_NotInstalled", Name));
        if (Id == "claude")
        {
            // added before: removed and added again, so it points at this app and reads this version
            await Run(program, false, "plugin", "marketplace", "remove", Marketplace);
            await Run(program, true, "plugin", "marketplace", "add", PluginFolder);
            await Run(program, true, "plugin", "install", PluginId, "--scope", "user");
            if (HasPlugin()) await Run(program, false, "plugin", "update", PluginId);
        }
        else
        {
            await Run(program, false, "plugin", "marketplace", "remove", Marketplace);
            await Run(program, true, "plugin", "marketplace", "add", PluginFolder);
            await Run(program, true, "plugin", "add", PluginId);
        }
    }

    public async Task Uninstall()
    {
        var program = Find() ?? throw new InvalidOperationException(L.F("Ai_NotInstalled", Name));
        if (Id == "claude") await Run(program, true, "plugin", "uninstall", PluginId);
        else await Run(program, true, "plugin", "remove", PluginId);
        await Run(program, false, "plugin", "marketplace", "remove", Marketplace);
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string ClaudeHome => Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } d ? d : Path.Combine(Home, ".claude");

    private static string CodexHome => Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } d ? d : Path.Combine(Home, ".codex");

    /// <summary>A program on the PATH (the user's PATH as saved too: the app may have started before it changed).</summary>
    public static string? FindProgram(string name, IEnumerable<string>? more = null)
    {
        var folders = new List<string>();
        foreach (var path in new[]
        {
            Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine),
        })
            folders.AddRange((path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(f => Environment.ExpandEnvironmentVariables(f.Trim())));
        folders.AddRange(more ?? []);
        foreach (var folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var extension in OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd", ".bat" } : new[] { "" })
            {
                var file = Path.Combine(folder, name + extension);
                if (File.Exists(file)) return file;
            }
        return null;
    }

    /// <summary>Runs the assistant's command line; a failure only matters if <paramref name="required"/>.</summary>
    private static async Task Run(string program, bool required, params string[] arguments)
    {
        // .cmd and .bat (npm and pnpm installs) go through cmd
        var script = OperatingSystem.IsWindows() && !program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        var info = new ProcessStartInfo(script ? "cmd.exe" : program)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        if (script) { info.ArgumentList.Add("/d"); info.ArgumentList.Add("/c"); info.ArgumentList.Add(program); }
        foreach (var a in arguments) info.ArgumentList.Add(a);
        using var p = Process.Start(info) ?? throw new InvalidOperationException(program);
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            p.Kill(true);
            if (required) throw new InvalidOperationException($"{Path.GetFileNameWithoutExtension(program)} {string.Join(' ', arguments)}: timed out");
            return;
        }
        if (p.ExitCode != 0 && required)
            throw new InvalidOperationException($"{Path.GetFileNameWithoutExtension(program)} {string.Join(' ', arguments)}: {((await error) + (await output)).Trim()}");
    }
}
