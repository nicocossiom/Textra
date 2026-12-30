using System.Text.Json;
using Textra.App;
using Xunit;

public sealed class EditorProtocolTests
{
    private readonly DocumentReplica _replica = new();

    private string? Apply(object data)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(data));
        return _replica.Apply(EditorMessage.Read(document.RootElement));
    }

    [Fact]
    public void Missing_messages_and_invalid_ranges_require_a_snapshot()
    {
        var change = new { type = "change", topic = "a", markdown = "😀abc", revision = 1, line = 0 };
        var patch = new { type = "patch", topic = "a", revision = 2, start = 2, remove = 1, insert = "!", line = 0 };
        Assert.Null(Apply(patch));
        Assert.Equal("😀abc", Apply(change));
        Assert.Null(Apply(patch with { topic = "b" }));
        Assert.Null(Apply(patch with { revision = 3 }));
        Assert.Null(Apply(patch with { remove = int.MaxValue }));
        Assert.Null(Apply(patch with { start = 1 }));
        Assert.Null(Apply(patch with { start = 0, remove = 1 }));
        Assert.Equal("😀!bc", Apply(patch));
        Assert.Null(Apply(patch));
        Assert.Equal("recovered", Apply(change with { revision = 5, markdown = "recovered" }));
    }

    [Fact]
    public void Missing_markdown_is_never_an_empty_save()
    {
        Assert.Throws<JsonException>(() => Apply(new { type = "change", topic = "a", revision = 1, line = 0 }));
    }
}
