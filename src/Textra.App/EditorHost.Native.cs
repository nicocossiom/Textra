using System.Text.Json;
using Avalonia.Controls;
using Textra.App.Theme;
using Textra.Engine;

namespace Textra.App;

internal sealed partial class EditorHost
{
    private sealed class NativeProperties
    {
        public string Status = "";
        public string Owner = "";
        public bool Hidden;
        public string[] Keywords = [];
        public string[] Conditions = [];

        public object ToPayload() => new
        {
            status = Status,
            owner = Owner,
            keywords = Keywords,
            hidden = Hidden,
            conditions = Conditions
        };
    }

    private static readonly Dictionary<string, string> ToolbarIcons = new()
    {
        ["undo"] = "M12.5,8C9.85,8 7.45,9 5.6,10.6L2,7V16H11L7.38,12.38C8.77,11.22 10.54,10.5 12.5,10.5C16.04,10.5 19.05,12.81 20.1,16L22.47,15.22C21.08,11.03 17.15,8 12.5,8Z",
        ["redo"] = "M18.4,10.6C16.55,9 14.15,8 11.5,8C6.85,8 2.92,11.03 1.54,15.22L3.9,16C4.95,12.81 7.95,10.5 11.5,10.5C13.45,10.5 15.23,11.22 16.62,12.38L13,16H22V7L18.4,10.6Z",
        ["bold"] = "M13.5,15.5H10V12.5H13.5A1.5,1.5 0 0,1 15,14A1.5,1.5 0 0,1 13.5,15.5M10,6.5H13A1.5,1.5 0 0,1 14.5,8A1.5,1.5 0 0,1 13,9.5H10M15.6,10.79C16.57,10.11 17.25,9 17.25,8C17.25,5.74 15.5,4 13.25,4H7V18H14.04C16.14,18 17.75,16.3 17.75,14.21C17.75,12.69 16.89,11.39 15.6,10.79Z",
        ["italic"] = "M10,4V7H12.21L8.79,15H6V18H14V15H11.79L15.21,7H18V4H10Z",
        ["link"] = "M10.59,13.41C11,13.8 11,14.44 10.59,14.83C10.2,15.22 9.56,15.22 9.17,14.83C7.22,12.88 7.22,9.71 9.17,7.76V7.76L12.71,4.22C14.66,2.27 17.83,2.27 19.78,4.22C21.73,6.17 21.73,9.34 19.78,11.29L18.29,12.78C18.3,11.96 18.17,11.14 17.89,10.36L18.36,9.88C19.54,8.71 19.54,6.81 18.36,5.64C17.19,4.46 15.29,4.46 14.12,5.64L10.59,9.17C9.41,10.34 9.41,12.24 10.59,13.41M13.41,9.17C13.8,8.78 14.44,8.78 14.83,9.17C16.78,11.12 16.78,14.29 14.83,16.24V16.24L11.29,19.78C9.34,21.73 6.17,21.73 4.22,19.78C2.27,17.83 2.27,14.66 4.22,12.71L5.71,11.22C5.7,12.04 5.83,12.86 6.11,13.65L5.64,14.12C4.46,15.29 4.46,17.19 5.64,18.36C6.81,19.54 8.71,19.54 9.88,18.36L13.41,14.83C14.59,13.66 14.59,11.76 13.41,10.59C13,10.2 13,9.56 13.41,9.17Z",
        ["bulletList"] = "M7,5H21V7H7V5M7,13V11H21V13H7M4,4.5A1.5,1.5 0 0,1 5.5,6A1.5,1.5 0 0,1 4,7.5A1.5,1.5 0 0,1 2.5,6A1.5,1.5 0 0,1 4,4.5M4,10.5A1.5,1.5 0 0,1 5.5,12A1.5,1.5 0 0,1 4,13.5A1.5,1.5 0 0,1 2.5,12A1.5,1.5 0 0,1 4,10.5M7,19V17H21V19H7M4,16.5A1.5,1.5 0 0,1 5.5,18A1.5,1.5 0 0,1 4,19.5A1.5,1.5 0 0,1 2.5,18A1.5,1.5 0 0,1 4,16.5Z",
        ["numberedList"] = "M7,13V11H21V13H7M7,19V17H21V19H7M7,7V5H21V7H7M3,8V5H2V4H4V8H3M2,17V16H5V20H2V19H4V18.5H3V17.5H4V17H2M4.25,10A0.75,0.75 0 0,1 5,10.75C5,10.95 4.92,11.14 4.79,11.27L3.12,13H5V14H2V13.08L4,11H2V10H4.25Z",
        ["outdent"] = "M11,13H21V11H11M11,9H21V7H11M3,3V5H21V3M3,21H21V19H3M3,12L7,16V8M11,17H21V15H11V17Z",
        ["indent"] = "M11,13H21V11H11M11,9H21V7H11M3,3V5H21V3M11,17H21V15H11M3,8V16L7,12M3,21H21V19H3V21Z",
        ["table"] = "M5,4H19A2,2 0 0,1 21,6V18A2,2 0 0,1 19,20H5A2,2 0 0,1 3,18V6A2,2 0 0,1 5,4M5,8V12H11V8H5M13,8V12H19V8H13M5,14V18H11V14H5M13,14V18H19V14H13Z",
        ["figure"] = "M13 19C13 19.7 13.13 20.37 13.35 21H5C3.9 21 3 20.11 3 19V5C3 3.9 3.9 3 5 3H19C20.11 3 21 3.9 21 5V13.35C20.37 13.13 19.7 13 19 13V5H5V19H13M13.96 12.29L11.21 15.83L9.25 13.47L6.5 17H13.35C13.75 15.88 14.47 14.91 15.4 14.21L13.96 12.29M20 18V15H18V18H15V20H18V23H20V20H23V18H20Z",
        ["reference"] = "M14 19C14.36 19.72 14.78 20.4 15.19 21H5C3.9 21 3 20.11 3 19V5C3 3.9 3.9 3 5 3H19C20.11 3 21 3.9 21 5V10.63C20.39 10.3 19.71 10.09 19 10.03V5H5V19H14M13.96 12.29L11.21 15.83L9.25 13.47L6.5 17H13.22C13.09 16.5 13 16 13 15.5C13 14.35 13.38 13.26 14 12.37L13.96 12.29M22 15.5C22 18.1 18.5 22 18.5 22S15 18.1 15 15.5C15 13.6 16.6 12 18.5 12S22 13.6 22 15.5M19.7 15.6C19.7 15 19.1 14.4 18.5 14.4S17.3 14.9 17.3 15.6C17.3 16.2 17.8 16.8 18.5 16.8S19.8 16.2 19.7 15.6Z",
        ["admonition"] = "M11,15H13V17H11V15M11,7H13V13H11V7M12,2C6.47,2 2,6.5 2,12A10,10 0 0,0 12,22A10,10 0 0,0 22,12A10,10 0 0,0 12,2M12,20A8,8 0 0,1 4,12A8,8 0 0,1 12,4A8,8 0 0,1 20,12A8,8 0 0,1 12,20Z",
        ["code"] = "M14.6,16.6L19.2,12L14.6,7.4L16,6L22,12L16,18L14.6,16.6M9.4,16.6L4.8,12L9.4,7.4L8,6L2,12L8,18L9.4,16.6Z",
        ["codeBlock"] = "M19 3H5C3.9 3 3 3.9 3 5V19C3 20.1 3.9 21 5 21H19C20.1 21 21 20.1 21 19V5C21 3.9 20.1 3 19 3M11 8H9V10C9 11.1 8.1 12 7 12C8.1 12 9 12.9 9 14V16H11V18H9C7.9 18 7 17.1 7 16V15C7 13.9 6.1 13 5 13V11C6.1 11 7 10.1 7 9V8C7 6.9 7.9 6 9 6H11V8M19 13C17.9 13 17 13.9 17 15V16C17 17.1 16.1 18 15 18H13V16H15V14C15 12.9 15.9 12 17 12C15.9 12 15 11.1 15 10V8H13V6H15C16.1 6 17 6.9 17 8V9C17 10.1 17.9 11 19 11V13Z",
        ["variable"] = "M20.41,3C21.8,5.71 22.35,8.84 22,12C21.8,15.16 20.7,18.29 18.83,21L17.3,20C18.91,17.57 19.85,14.8 20,12C20.34,9.2 19.89,6.43 18.7,4L20.41,3M5.17,3L6.7,4C5.09,6.43 4.15,9.2 4,12C3.66,14.8 4.12,17.57 5.3,20L3.61,21C2.21,18.29 1.65,15.17 2,12C2.2,8.84 3.3,5.71 5.17,3M12.08,10.68L14.4,7.45H16.93L13.15,12.45L15.35,17.37H13.09L11.71,14L9.28,17.33H6.76L10.66,12.21L8.53,7.45H10.8L12.08,10.68Z",
        ["shared"] = "M18 16.08C17.24 16.08 16.56 16.38 16.04 16.85L8.91 12.7C8.96 12.47 9 12.24 9 12S8.96 11.53 8.91 11.3L15.96 7.19C16.5 7.69 17.21 8 18 8C19.66 8 21 6.66 21 5S19.66 2 18 2 15 3.34 15 5C15 5.24 15.04 5.47 15.09 5.7L8.04 9.81C7.5 9.31 6.79 9 6 9C4.34 9 3 10.34 3 12S4.34 15 6 15C6.79 15 7.5 14.69 8.04 14.19L15.16 18.34C15.11 18.55 15.08 18.77 15.08 19C15.08 20.61 16.39 21.91 18 21.91S20.92 20.61 20.92 19C20.92 17.39 19.61 16.08 18 16.08M18 4C18.55 4 19 4.45 19 5S18.55 6 18 6 17 5.55 17 5 17.45 4 18 4M6 13C5.45 13 5 12.55 5 12S5.45 11 6 11 7 11.45 7 12 6.55 13 6 13M18 20C17.45 20 17 19.55 17 19S17.45 18 18 18 19 18.45 19 19 18.55 20 18 20Z",
        ["condition"] = "M12.36,6L12.76,8H18V14H14.64L14.24,12H7V6H12.36M14,4H5V21H7V14H12.6L13,16H20V6H14.4",
        ["internal"] = "M18.13 12L19.39 10.74C19.83 10.3 20.39 10.06 21 10V9L15 3H5C3.89 3 3 3.89 3 5V19C3 20.1 3.89 21 5 21H11V19.13L11.13 19H5V5H12V12H18.13M14 4.5L19.5 10H14V4.5M19.13 13.83L21.17 15.87L15.04 22H13V19.96L19.13 13.83M22.85 14.19L21.87 15.17L19.83 13.13L20.81 12.15C21 11.95 21.33 11.95 21.53 12.15L22.85 13.47C23.05 13.67 23.05 14 22.85 14.19Z",
        ["editShared"] = "M14,3V5H17.59L7.76,14.83L9.17,16.24L19,6.41V10H21V3M19,19H5V5H12V3H5C3.89,3 3,3.9 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V12H19V19Z",
        ["more"] = "M16,12A2,2 0 0,1 18,10A2,2 0 0,1 20,12A2,2 0 0,1 18,14A2,2 0 0,1 16,12M10,12A2,2 0 0,1 12,10A2,2 0 0,1 14,12A2,2 0 0,1 12,14A2,2 0 0,1 10,12M4,12A2,2 0 0,1 6,10A2,2 0 0,1 8,12A2,2 0 0,1 6,14A2,2 0 0,1 4,12Z",
        ["blame"] = "M10 12C12.21 12 14 10.21 14 8S12.21 4 10 4 6 5.79 6 8 7.79 12 10 12M10 6C11.11 6 12 6.9 12 8S11.11 10 10 10 8 9.11 8 8 8.9 6 10 6M9.27 20H2V17C2 14.33 7.33 13 10 13C11.04 13 12.5 13.21 13.86 13.61C13 13.95 12.2 14.42 11.5 15C11 14.94 10.5 14.9 10 14.9C7.03 14.9 3.9 16.36 3.9 17V18.1H9.22C9.2 18.15 9.17 18.2 9.14 18.25L8.85 19L9.14 19.75C9.18 19.83 9.23 19.91 9.27 20M17 18C17.56 18 18 18.44 18 19S17.56 20 17 20 16 19.56 16 19 16.44 18 17 18M17 15C14.27 15 11.94 16.66 11 19C11.94 21.34 14.27 23 17 23S22.06 21.34 23 19C22.06 16.66 19.73 15 17 15M17 21.5C15.62 21.5 14.5 20.38 14.5 19S15.62 16.5 17 16.5 19.5 17.62 19.5 19 18.38 21.5 17 21.5Z",
        ["mode"] = "M20.56 18H3.44C2.65 18 2 17.37 2 16.59V7.41C2 6.63 2.65 6 3.44 6H20.56C21.35 6 22 6.63 22 7.41V16.59C22 17.37 21.35 18 20.56 18M3.44 6.94C3.18 6.94 2.96 7.15 2.96 7.41V16.6C2.96 16.85 3.18 17.06 3.44 17.06H20.56C20.82 17.06 21.04 16.85 21.04 16.6V7.41C21.04 7.15 20.82 6.94 20.56 6.94H3.44M4.89 15.19V8.81H6.81L8.73 11.16L10.65 8.81H12.58V15.19H10.65V11.53L8.73 13.88L6.81 11.53V15.19H4.89M16.9 15.19L14 12.09H15.94V8.81H17.86V12.09H19.79L16.9 15.19",
        ["visual"] = "M12,9A3,3 0 0,1 15,12A3,3 0 0,1 12,15A3,3 0 0,1 9,12A3,3 0 0,1 12,9M12,4.5C17,4.5 21.27,7.61 23,12C21.27,16.39 17,19.5 12,19.5C7,19.5 2.73,16.39 1,12C2.73,7.61 7,4.5 12,4.5M3.18,12C4.83,15.36 8.24,17.5 12,17.5C15.76,17.5 19.17,15.36 20.82,12C19.17,8.64 15.76,6.5 12,6.5C8.24,6.5 4.83,8.64 3.18,12Z"
    };

    private static readonly string[] BlockChoiceIds = ["paragraph", "heading1", "heading2", "heading3", "heading4", "heading5", "heading6"];
    private static readonly string[] AdmonitionChoiceIds = ["NOTE", "TIP", "IMPORTANT", "WARNING", "CAUTION", "DETAILS"];

    private readonly Panel _host = new();
    private readonly NativeVisualEditor _native = new() { IsVisible = false };
    private JsonElement _loaded;
    private readonly Dictionary<string, JsonElement> _updates = [];
    private NativeProperties? _nativeProperties;
    private TopicHistory? _nativeHistory;
    private JsonElement? _nativeBlame;
    private EditorOptions? _lastOptions;
    private bool _nativeBlameEnabled;
    internal Func<string?>? DocsFolder { get; set; }
    internal event Action? NativeChanged;
    internal NativeVisualEditor Visual => _native;
    internal bool BlameEnabled => _nativeBlameEnabled;
    public Control Control => _host;

    internal EditorHost()
    {
        _native.IsVisible = true;
        _host.Children.Add(_native);
        InitializeGutter();
        _native.ImagePasted += data => Publish(new { type = "paste", data = Convert.ToBase64String(data), format = "image/png" });
        _native.Open += target => Publish(new { type = "open", target });
        _native.Scrolled += p =>
        {
            if (_native.IsVisible && !InSource) Publish(new { type = "scroll", line = p.Line, top = p.Top, bottom = p.Bottom });
        };
        _native.Hints += (prefix, visible) => Publish(new { type = "leaderHints", prefix, visible });
        _native.Fix += (problem, fix) => Publish(new { type = "fix", problem, fix });
        _native.Command += (name, target) => Publish(new { type = "command", name, target });
        _native.Shortcut += id => Publish(new { type = "shortcut", id });
        _native.SaveRequested += () => Publish(new { type = "save" });
        _native.Draft += (topic, markdown) => Publish(new { type = "draft", topic, markdown });
        _native.Changed += (topic, markdown) => Publish(new { type = "change", topic, markdown, revision = 0, line = _line });
        _native.CursorMoved += line =>
        {
            if (!_native.IsVisible || InSource) return;
            _line = line;
            Publish(new { type = "cursor", line, mode = "visual", vim = _native.VimMode });
        };
        _native.SelectionChanged += () => NativeChanged?.Invoke();
        _native.GotFocus += (_, _) => Publish(new { type = "focus" });
    }

    public void Dispose()
    {
        ResetGutter();
        ReleaseSource();
        _native.ReleaseDocument();
        _loaded = default;
        _updates.Clear();
        _nativeBlame = null;
        _nativeProperties = null;
        _nativeHistory = null;
        _lastOptions = null;
        _registers.Clear();
        _macros.Clear();
        _marks.Clear();
    }

    public void Start()
    {
        EmitNativeToolbar(_lastOptions?.Shortcuts);
        Publish(new { type = "toolState", mode = "visual", activeBlock = "paragraph", block = L.Native("slash.paragraph.label"), active = Array.Empty<string>() });
        Publish(new { type = "ready" });
    }

    private void EmitNativeToolbar(Dictionary<string, string>? shortcuts)
    {
        string ShortcutOf(string id) => shortcuts?.FirstOrDefault(pair => pair.Value == id).Key ?? "";
        string Tip(string title, string? shortcut = null)
        {
            var g = shortcut == null ? "" : shortcut.Contains('.') ? ShortcutOf(shortcut) : Ui.PlatformGesture(shortcut);
            return g.Length > 0 ? $"{title} ({g})" : title;
        }
        var blockChoices = BlockChoiceIds.Select(id => new[] { id, L.Native($"slash.{id}.label") }).ToArray();
        var admonitionChoices = AdmonitionChoiceIds.Select(id => new[] { "admonition:" + id, L.Native($"slash.{id.ToLowerInvariant()}.label") }).ToArray();
        object Entry(string id, string title, string? shortcut = null, string[][]? choices = null) => new
        {
            id,
            title = Tip(title, shortcut),
            path = ToolbarIcons.GetValueOrDefault(id, ""),
            choices = choices ?? []
        };
        var items = new[]
        {
            Entry("block", L.Native("tb.blockType"), choices: blockChoices),
            Entry("undo", L.Native("tb.undo"), "Ctrl+Z"),
            Entry("redo", L.Native("tb.redo"), OperatingSystem.IsMacOS() ? "Cmd+Shift+Z" : "Ctrl+Y"),
            Entry("bold", L.Native("tb.bold"), "Ctrl+B"),
            Entry("italic", L.Native("tb.italic"), "Ctrl+I"),
            Entry("link", L.Native("slash.link.label"), "insert.link"),
            Entry("bulletList", L.Native("slash.bulletList.label")),
            Entry("numberedList", L.Native("slash.numberedList.label")),
            Entry("outdent", L.Native("tb.outdent"), L.Native("tb.shiftTab")),
            Entry("indent", L.Native("tb.indent"), "Tab"),
            Entry("table", L.Native("tb.insertTable")),
            Entry("figure", L.Native("tb.figureFromFile"), "insert.figure"),
            Entry("reference", L.Native("slash.reference.label"), "insert.reference"),
            Entry("admonition", L.Native("tb.callout"), choices: admonitionChoices),
            Entry("code", L.Native("tb.code")),
            Entry("codeBlock", L.Native("slash.codeBlock.label")),
            Entry("variable", L.Native("slash.variable.label") + "…", "insert.variable"),
            Entry("shared", L.Native("slash.shared.label") + "…", "insert.shared"),
            Entry("condition", L.Native("slash.conditional.label") + "…", "insert.condition"),
            Entry("internal", L.Native("slash.internal.label")),
            Entry("editShared", L.T("Command_EditShared") + "…"),
            Entry("more", L.Native("tb.more")),
            Entry("blame", L.Native("tb.blame"), "edit.toggleBlame"),
            Entry("mode", L.Native("tb.viewMarkdown"), "Ctrl+E")
        };
        Publish(new
        {
            type = "tools",
            items,
            visual = ToolbarIcons["visual"],
            visualTitle = Tip(L.Native("tb.backToVisual"), "Ctrl+E")
        });
    }

    private int _line;
    private void Publish(object payload) => Message?.Invoke(EditorMessage.Read(JsonSerializer.SerializeToElement(payload)));

    private Dictionary<string, object> WithMarkdown(JsonElement loaded, string text)
    {
        var data = loaded.EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value);
        foreach (var (key, value) in _updates) data[key] = value;
        data["markdown"] = text;
        return data;
    }

    private void ReadNativeProperties(JsonElement topic)
    {
        JsonElement props;
        if (_updates.TryGetValue("properties", out var updated) && updated.ValueKind == JsonValueKind.Object)
            props = updated;
        else if (!topic.TryGetProperty("properties", out props) || props.ValueKind != JsonValueKind.Object)
        {
            _nativeProperties = null;
            return;
        }
        static string[] ReadArray(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().Select(e => e.GetString() ?? "").ToArray()
                : [];
        _nativeProperties = new NativeProperties
        {
            Status = props.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "",
            Owner = props.TryGetProperty("owner", out var o) ? o.GetString() ?? "" : "",
            Hidden = props.TryGetProperty("hidden", out var h) && h.GetBoolean(),
            Keywords = ReadArray(props, "keywords"),
            Conditions = ReadArray(props, "conditions")
        };
    }

    private void ApplyChanges(TopicChanges changes)
    {
        if (_nativeProperties == null) return;
        if (changes.Status != null) _nativeProperties.Status = changes.Status;
        if (changes.Owner != null) _nativeProperties.Owner = changes.Owner;
        if (changes.Hidden != null) _nativeProperties.Hidden = changes.Hidden.Value;
        if (changes.Keywords != null) _nativeProperties.Keywords = changes.Keywords.ToArray();
        if (changes.Conditions != null) _nativeProperties.Conditions = changes.Conditions.ToArray();
        _updates["properties"] = JsonSerializer.SerializeToElement(_nativeProperties.ToPayload());
    }

    private Task UpdateNativeDetails(string topic, TopicChanges changes)
    {
        if (_nativeProperties == null || _loaded.ValueKind != JsonValueKind.Object ||
            _loaded.GetProperty("topic").GetString() != topic) return Task.CompletedTask;
        _native.Flush();
        ApplyChanges(changes);
        Publish(new { type = "properties", topic, properties = _nativeProperties.ToPayload() });
        EmitTopicInfo();
        return Task.CompletedTask;
    }

    private Task SetNativeProperties(TopicChanges changes)
    {
        if (_nativeProperties == null) return Task.CompletedTask;
        ApplyChanges(changes);
        EmitTopicInfo();
        return Task.CompletedTask;
    }

    private void EmitTopicInfo()
    {
        if (_loaded.ValueKind != JsonValueKind.Object) return;
        var topic = _loaded.GetProperty("topic").GetString() ?? "";
        if (_nativeProperties is not { } props)
        {
            Publish(new { type = "topicInfo", topic, info = (object?)null });
            return;
        }
        bool es = L.Language == "es";
        var people = _loaded.TryGetProperty("people", out var pArr) && pArr.ValueKind == JsonValueKind.Array
            ? pArr.EnumerateArray().Select(e => e.GetString() ?? "").ToArray()
            : [];
        bool excluded = false;
        string manualName = "";
        if (_loaded.TryGetProperty("conditions", out var cond) && cond.ValueKind == JsonValueKind.Object)
        {
            if (cond.TryGetProperty("manual", out var m)) manualName = m.GetString() ?? "";
            if (props.Conditions.Length > 0 && cond.TryGetProperty("active", out var act) && act.ValueKind == JsonValueKind.Array)
            {
                var active = new HashSet<string>(act.EnumerateArray().Select(e => e.GetString() ?? ""), StringComparer.OrdinalIgnoreCase);
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (cond.TryGetProperty("values", out var vals) && vals.ValueKind == JsonValueKind.Object)
                    foreach (var kv in vals.EnumerateObject()) values[kv.Name] = kv.Value.ToString();
                var ctx = new ConditionContext(active, values);
                excluded = !new ConditionMarker(ConditionMarkerKind.If, props.Conditions).Holds(ctx);
            }
        }
        var editions = string.Join(", ", props.Conditions);
        var editionsTitle = props.Conditions.Length == 0
            ? (es ? "Se publica en todos los manuales. Pulsar para limitarlo a algunas condiciones."
                  : "Published in all manuals. Click to limit to some conditions.")
            : excluded
                ? (es ? $"Solo se publica en los manuales con la condición {editions}: no en {manualName}. Pulsar para cambiarlo."
                      : $"Only published in manuals with condition {editions}: not in {manualName}. Click to change.")
                : (es ? $"Solo se publica en los manuales con la condición {editions}. Pulsar para cambiarlo."
                      : $"Only published in manuals with condition {editions}. Click to change.");
        var historyText = _nativeHistory == null ? ""
            : _nativeHistory.Count > 0 ? _nativeHistory.When
            : (es ? "Sin versiones" : "No versions");
        var historyTitle = _nativeHistory is { Count: > 0 } h
            ? (es ? $"Última versión guardada: «{h.Last}», de {h.Author}, {h.When}. Pulse para ver el historial del tema."
                  : $"Last saved version: \"{h.Last}\", by {h.Author}, {h.When}. Click to view topic history.")
            : (es ? "El tema aún no se ha guardado en ninguna versión."
                  : "This topic has not been saved in any version yet.");
        var statuses = es
            ? new[]
            {
                new { value = "", name = "Sin estado" },
                new { value = "draft", name = "Borrador" },
                new { value = "review", name = "En revisión" },
                new { value = "approved", name = "Aprobado" }
            }
            : new[]
            {
                new { value = "", name = "No status" },
                new { value = "draft", name = "Draft" },
                new { value = "review", name = "In review" },
                new { value = "approved", name = "Approved" }
            };
        Publish(new
        {
            type = "topicInfo",
            topic,
            info = new
            {
                status = props.Status,
                owner = props.Owner,
                hidden = props.Hidden,
                keywords = props.Keywords,
                conditions = props.Conditions,
                people,
                statuses,
                excluded,
                statusTitle = es ? "Estado del tema" : "Topic status",
                ownerLabel = es ? "Responsable" : "Owner",
                ownerTitle = es ? "Persona responsable del tema" : "Person responsible for the topic",
                keywordsLabel = es ? "Palabras clave" : "Keywords",
                keywordsTitle = es ? "Palabras clave para la búsqueda en la ayuda" : "Keywords for help search",
                visibility = props.Hidden
                    ? (es ? "El tema no aparece en la ayuda ni en el PDF. Pulsar para publicarlo." : "Hidden from help and PDF. Click to publish.")
                    : (es ? "El tema se publica. Pulsar para ocultarlo de la ayuda y del PDF." : "Published. Click to hide from help and PDF."),
                editions,
                editionsTitle,
                history = historyText,
                historyTitle
            }
        });
    }

    internal double NativeLoadMs { get; private set; }
    public Task Load(JsonElement topic)
    {
        if (InSource) FlushSource();
        ResetGutter();
        _loaded = topic;
        _updates.Clear();
        _line = 0;
        _nativeHistory = null;
        _nativeBlame = null;
        NativeLoadMs = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (InSource || _startSource)
        {
            _native.ReleaseDocument();
            SetSource(topic.GetProperty("topic").GetString()!, topic.GetProperty("markdown").GetString()!, 0, true);
        }
        else
        {
            ReleaseSource();
            _native.LoadTopic(topic, DocsFolder?.Invoke());
        }
        _startSource = false;
        ReadNativeProperties(topic);
        EmitTopicInfo();
        NativeChanged?.Invoke();
        RefreshGutter();
        NativeLoadMs = clock.Elapsed.TotalMilliseconds;
        return Task.CompletedTask;
    }

    public Task Numbering(JsonElement topic)
    {
        foreach (var property in topic.EnumerateObject()) _updates[property.Name] = property.Value;
        if (!InSource) _native.Metadata(topic);
        SourceMetadata(topic);
        return Task.CompletedTask;
    }

    private bool _startSource;
    private Dictionary<string, string>? _toolbarShortcuts;

    public Task Configure(EditorOptions options)
    {
        _lastOptions = options with { Mode = null };
        _nativeBlameEnabled = options.Blame;
        _native.Configure(options);
        if (options.Mode == "source") _startSource = true;
        ConfigureSource();
        if (_toolbarShortcuts == null || _toolbarShortcuts.Count != options.Shortcuts.Count ||
            options.Shortcuts.Any(pair => !_toolbarShortcuts.TryGetValue(pair.Key, out var value) || value != pair.Value))
        {
            _toolbarShortcuts = new Dictionary<string, string>(options.Shortcuts);
            EmitNativeToolbar(options.Shortcuts);
        }
        NativeChanged?.Invoke();
        return Task.CompletedTask;
    }

    public Task ToggleMode()
    {
        SwitchSource();
        return Task.CompletedTask;
    }

    public Task Focus()
    {
        if (InSource) { _source!.TextArea.Focus(); return Task.CompletedTask; }
        _native.FocusBlock();
        return Task.CompletedTask;
    }

    public Task Tool(string id)
    {
        if (id == "mode") return ToggleMode();
        if (InSource) { SourceTool(id); return Task.CompletedTask; }
        _native.Format(id);
        return Task.CompletedTask;
    }

    public Task Insert(string markdown, bool inline)
    {
        if (InSource) { InsertSource(markdown, inline); return Task.CompletedTask; }
        _native.Insert(markdown, inline);
        return Task.CompletedTask;
    }

    public Task GoToLine(int line, bool near = false)
    {
        if (InSource) { SourceLine(line); return Task.CompletedTask; }
        _native.NavigateLine(line, near);
        return Task.CompletedTask;
    }

    public Task GoToText(string text)
    {
        if (InSource) { SourceFind(new(text, "", "next", false)); return Task.CompletedTask; }
        _native.NavigateText(text);
        return Task.CompletedTask;
    }
}
