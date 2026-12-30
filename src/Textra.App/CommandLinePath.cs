using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Textra.App;

/// <summary>
/// The installed app's folder on the user's PATH, so that <c>textra</c> beside it runs from any terminal and coding
/// assistants start the textra plugin's MCP server by name. The folder (the installation's <c>current</c>) stays
/// the same across updates.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class CommandLinePath
{
    private static string Folder => AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

    /// <summary>Installed (by Velopack, not a build or a copy) and with the command line beside it.</summary>
    public static bool Installed
    {
        get
        {
            var root = Path.GetDirectoryName(Folder);
            return root != null && File.Exists(Path.Combine(Folder, "textra.exe"))
                && File.Exists(Path.Combine(root, "Update.exe"));
        }
    }

    /// <summary>Whether a terminal opened now finds this <c>textra</c>.</summary>
    public static bool Registered => Read().Any(Same);

    public static void Add() => Change(folders => folders.Any(Same) ? folders : [.. folders, Folder]);

    public static void Remove() => Change(folders => [.. folders.Where(folder => !Same(folder))]);

    private static bool Same(string folder) =>
        string.Equals(Environment.ExpandEnvironmentVariables(folder).TrimEnd(Path.DirectorySeparatorChar), Folder, StringComparison.OrdinalIgnoreCase);

    private static string[] Read()
    {
        using var environment = Registry.CurrentUser.OpenSubKey("Environment");
        // read as written, so that %USERPROFILE% and the like stay as they are
        var current = environment?.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        return current.Split(';', StringSplitOptions.RemoveEmptyEntries);
    }

    private static void Change(Func<string[], string[]> change)
    {
        var folders = Read();
        var changed = change(folders);
        if (changed.SequenceEqual(folders)) return;
        using var environment = Registry.CurrentUser.CreateSubKey("Environment");
        environment.SetValue("Path", string.Join(';', changed), RegistryValueKind.ExpandString);
        // terminals and assistants started from now on see it
        _ = SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, "Environment", 0x0002, 5000, out _);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}
