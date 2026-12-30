namespace Textra.App;

/// <summary>Command lookup and leader bindings for desktop panes and both editor modes.</summary>
internal sealed class CommandRouter
{
    private readonly Dictionary<string, Command> _byId = new(StringComparer.Ordinal);
    private readonly List<Command> _ordered = [];
    public IReadOnlyList<Command> All => _ordered;
    public void Register(Command command)
    {
        _byId.Add(command.Id, command);
        _ordered.Add(command);
    }
    public Command? Find(string id) => _byId.GetValueOrDefault(id);

    internal static string GestureOf(Command command, Settings settings) =>
        settings.Shortcuts.GetValueOrDefault(command.Id, Ui.PlatformGesture(command.Gesture));

    public Command? Shortcut(string gesture, Settings settings)
    {
        foreach (var command in _byId.Values)
            if (GestureOf(command, settings) == gesture) return command;
        return null;
    }

    public static readonly IReadOnlyDictionary<string, string> LeaderDefaults = new Dictionary<string, string>()
    {
        ["pane.Left"] = "wh", ["pane.Down"] = "wj", ["pane.Up"] = "wk", ["pane.Right"] = "wl", ["pane.Next"] = "ww",
        ["search.topics"] = " ", ["view.search"] = "/", ["search.commands"] = "c",
        ["view.indexToggle"] = "e", ["view.work"] = "g", ["view.problems"] = "j",
        ["edit.toggleMode"] = "m", ["settings.open"] = ",",
        ["preview.pdf"] = "pp", ["preview.web"] = "pw", ["preview.follow"] = "pf", ["view.preview"] = "pt",
        ["insert.figure"] = "if", ["insert.link"] = "il", ["insert.reference"] = "ir",
        ["topic.new"] = "tn", ["topic.rename"] = "tr", ["topic.history"] = "th",
    };

    public static string Sequence(Command command, Settings settings) =>
        settings.LeaderOverrides.GetValueOrDefault(command.Id, LeaderDefaults.GetValueOrDefault(command.Id, ""));

    public IEnumerable<Command> Bindings(string pane, string panel, Settings settings) => All.Where(o => Sequence(o, settings).Length > 0 &&
        (pane == "editor" || o.Id.StartsWith("pane.") || o.Id.StartsWith("view.") || o.Id.StartsWith("preview.") ||
         o.Id.StartsWith("settings.") || o.Id.StartsWith("search.") ||
         (pane == "sidebar" && panel == "topics" && o.Id.StartsWith("topic."))));

    public (Command? Match, bool Pending) Resolve(string prefix, string pane, string panel, Settings settings)
    {
        var pending = false;
        foreach (var command in Bindings(pane, panel, settings))
        {
            var sequence = Sequence(command, settings);
            if (sequence == prefix) return (command, false);
            if (sequence.StartsWith(prefix, StringComparison.Ordinal)) pending = true;
        }
        return (null, pending);
    }
}
