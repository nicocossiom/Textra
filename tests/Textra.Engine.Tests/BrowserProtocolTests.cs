using System.Text.Json;
using Textra.App;
using Xunit;

namespace Textra.Engine.Tests;

public class BrowserProtocolTests
{
    [Fact]
    public void ConfigurationUsesTheEditorKeysAndPreservesShortcutCase()
    {
        var options = new EditorOptions(new(" ", true, [new("w", "pane")]), true, false,
            new() { ["Ctrl+K"] = "palette" }, 650, 16, 800, "compact", null);
        var call = BrowserScript.Call("configure", options);
        using var args = JsonDocument.Parse(call["configure(".Length..^1]);
        var config = args.RootElement;
        Assert.Equal(650, config.GetProperty("delay").GetInt32());
        Assert.Equal(16, config.GetProperty("fontSize").GetInt32());
        Assert.Equal("palette", config.GetProperty("shortcuts").GetProperty("Ctrl+K").GetString());
        Assert.Equal("w", config.GetProperty("leader").GetProperty("bindings")[0].GetProperty("sequence").GetString());
        Assert.False(config.TryGetProperty("mode", out _));
    }

    [Fact]
    public void PropertyUpdatesOnlySendChangedFields()
    {
        Assert.Equal("update({\"owner\":\"\",\"hidden\":false})",
            BrowserScript.Call("update", new TopicChanges(Owner: "", Hidden: false)));
    }

    [Fact]
    public void ScriptArgumentsRoundTripArbitraryTextAndNulls()
    {
        const string text = "'); throw Error(); //\n\"\\ </script> ☕";
        var script = BrowserScript.Call("insert", text, 1.25, null);
        using var json = JsonDocument.Parse("[" + script["insert(".Length..^1] + "]");
        Assert.Equal(text, json.RootElement[0].GetString());
        Assert.Equal(1.25, json.RootElement[1].GetDouble());
        Assert.Equal(JsonValueKind.Null, json.RootElement[2].ValueKind);
        Assert.Equal(text, BrowserScript.Decode(JsonSerializer.Serialize(text)));
    }

    [Fact]
    public void PreviewEventsUseThePageDiscriminator()
    {
        Assert.Equal(new PreviewFocus(true),
            BrowserScript.Read<PreviewMessage>("""{"escape":true,"type":"previewFocus"}"""));
        Assert.Equal(new PdfState(3, 5, 125),
            BrowserScript.Read<PreviewMessage>("""{"type":"pdfState","page":3,"total":5,"percent":125}"""));
        Assert.Equal(new HelpScroll(4.5, false, false),
            BrowserScript.Read<PreviewMessage>("""{"type":"scroll","line":4.5}"""));
        Assert.Throws<JsonException>(() => BrowserScript.Read<PreviewMessage>("""{"type":"unexpected"}"""));
    }

}
