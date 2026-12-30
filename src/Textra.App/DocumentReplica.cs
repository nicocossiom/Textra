namespace Textra.App;

/// <summary>One ordered message stream per editor, independent of active group and disk saves.</summary>
internal sealed class DocumentReplica
{
    private string? _topic;
    private string _text = "";
    private int _revision;

    private bool SplitsPair(int offset) => offset < _text.Length && char.IsLowSurrogate(_text[offset]);

    public string? Apply(EditorMessage message)
    {
        var topic = message.Text("topic");
        int revision = message.Number("revision");
        if (message.Type == "change")
        {
            _topic = topic;
            _text = message.Text("markdown");
        }
        else
        {
            var start = message.Number("start");
            var remove = message.Number("remove");
            if (_topic != topic || revision != _revision + 1 || start < 0 || start > _text.Length ||
                remove < 0 || remove > _text.Length - start ||
                SplitsPair(start) || SplitsPair(start + remove)) return null;
            _text = string.Concat(_text.AsSpan(0, start), message.Text("insert").AsSpan(), _text.AsSpan(start + remove));
        }
        _revision = revision;
        return _text;
    }
}
