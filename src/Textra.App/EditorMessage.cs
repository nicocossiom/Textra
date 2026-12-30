using System.Text.Json;

namespace Textra.App;

// The deserialized element owns its data across awaits, including Markdown and image payloads.
internal readonly record struct EditorMessage(string Type, JsonElement Payload)
{
    public string Text(string key) => Payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
        ? value.GetString()! : "";
    public int Number(string key) => Payload.GetProperty(key).GetInt32();

    public static EditorMessage Read(JsonElement root)
    {
        static bool String(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String;
        static bool Boolean(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False;
        bool Integer(string name) => root.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _);
        if (root.ValueKind != JsonValueKind.Object || !String(root, "type"))
            throw new JsonException("Missing editor message type.");
        var type = root.GetProperty("type").GetString()!;
        bool valid = type switch
        {
            "ready" or "focus" or "save" => true,
            "draft" => String(root, "topic") && String(root, "markdown"),
            "change" => String(root, "topic") && String(root, "markdown") && Integer("line") && Integer("revision"),
            "patch" => String(root, "topic") && Integer("revision") && Integer("line") &&
                Integer("start") && Integer("remove") && String(root, "insert"),
            "cursor" => Integer("line"),
            "mode" => String(root, "mode"),
            "scroll" => root.TryGetProperty("line", out var line) && line.ValueKind == JsonValueKind.Number &&
                line.TryGetDouble(out var n) && double.IsFinite(n) && Boolean(root, "top") && Boolean(root, "bottom"),
            "leaderHints" => String(root, "prefix") && Boolean(root, "visible"),
            "tools" => root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array,
            "toolState" => String(root, "block") && String(root, "mode"),
            "topicInfo" => String(root, "topic") && root.TryGetProperty("info", out _),
            "shortcut" => String(root, "id"),
            "command" => String(root, "name"),
            "copy" => String(root, "text"),
            "paste" => String(root, "data"),
            "open" => String(root, "target"),
            "fix" => Integer("problem") && String(root, "fix"),
            "properties" => String(root, "topic") && root.TryGetProperty("properties", out var p) &&
                p.ValueKind == JsonValueKind.Object && String(p, "status") && String(p, "owner") && Boolean(p, "hidden") &&
                p.TryGetProperty("keywords", out var words) && words.ValueKind == JsonValueKind.Array &&
                words.EnumerateArray().All(w => w.ValueKind == JsonValueKind.String),
            _ => false
        };
        return valid ? new(type, root) : throw new JsonException("Invalid editor message.");
    }
}
