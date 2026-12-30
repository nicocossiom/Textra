using System.Text.Json;

namespace Textra.App;

internal interface IEditorHost : IImageRefreshTarget
{
    Avalonia.Controls.Control Control { get; }
    event Action<EditorMessage>? Message;
    void Start();
    Task Configure(EditorOptions options);
    Task Load(JsonElement topic);
    Task Numbering(JsonElement topic);
    Task<string?> ReadMarkdown(string? topic);
    Task Focus();
    Task ToggleMode();
    Task Command(string name);
    Task Tool(string id);
    Task<string> Find(FindRequest request);
    Task UpdateDetails(string topic, TopicChanges changes);
    Task SetProperties(TopicChanges changes);
    Task ShowHistory();
    Task EditConditions();
    Task SetHistory(TopicHistory history);
    Task SetBlame(JsonElement? blame);
    Task Insert(string markdown, bool inline);
    Task WrapCondition(string condition);
    Task ReplaceCondition(int index, string? condition);
    Task AddElse(int index);
    Task GoToLine(int line, bool near = false);
    Task GoToText(string text);
    Task ScrollTo(PreviewScroll.Offset position);
    Task<PreviewScroll.Offset?> Position();
}

internal sealed partial class EditorHost : IEditorHost, IDisposable
{
    public event Action<EditorMessage>? Message;
    public Task RefreshImage(string file)
    {
        _native.RefreshImage(file);
        return Task.CompletedTask;
    }
    public Task Command(string name) => Tool(name);
    public Task<string> Find(FindRequest request) => Task.FromResult(InSource ? SourceFind(request) : _native.Find(request));
    public Task UpdateDetails(string topic, TopicChanges changes) => UpdateNativeDetails(topic, changes);
    public Task SetProperties(TopicChanges changes) => SetNativeProperties(changes);
    public Task ShowHistory()
    {
        Publish(new { type = "command", name = "topicHistory", target = "" });
        return Task.CompletedTask;
    }
    public Task EditConditions()
    {
        Publish(new { type = "command", name = "topicConditions", target = "" });
        return Task.CompletedTask;
    }
    public Task SetHistory(TopicHistory history)
    {
        _nativeHistory = history;
        EmitTopicInfo();
        return Task.CompletedTask;
    }
    public Task SetBlame(JsonElement? blame)
    {
        _nativeBlame = blame;
        _native.Blame(blame);
        UpdateSourceStatus();
        return Task.CompletedTask;
    }
    public Task WrapCondition(string condition)
    {
        if (InSource) WrapConditionSource(condition);
        else _native.WrapCondition(condition);
        return Task.CompletedTask;
    }
    public Task ReplaceCondition(int index, string? condition)
    {
        if (InSource) ReplaceConditionSource(index, condition);
        else _native.ReplaceCondition(index, condition);
        return Task.CompletedTask;
    }
    public Task AddElse(int index)
    {
        if (InSource) AddElseSource(index);
        else _native.AddElse(index);
        return Task.CompletedTask;
    }
    public Task ScrollTo(PreviewScroll.Offset p)
    {
        if (InSource) _source!.ScrollToLine(Math.Clamp((int)p.Line + 1, 1, _source.Document.LineCount));
        else _native.Scroll(p);
        return Task.CompletedTask;
    }

    public Task<PreviewScroll.Offset?> Position() =>
        Task.FromResult<PreviewScroll.Offset?>(InSource ? SourcePosition() : _native.Position());

    public Task<string?> ReadMarkdown(string? topic) => Task.FromResult(InSource
        ? _sourceTopic == topic ? _source!.Text : null
        : _native.Topic == topic ? _native.Markdown : null);
}
