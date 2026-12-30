namespace Textra.App;

internal sealed record LeaderBinding(string Sequence, string Id);
internal sealed record LeaderOptions(string Key, bool Hints, LeaderBinding[] Bindings);
internal sealed record EditorOptions(LeaderOptions Leader, bool Vim, bool Blame, Dictionary<string, string> Shortcuts,
    int Delay, int FontSize, int TextWidth, string Density, string? Mode, bool Spelling = false, bool FullWidth = false, bool VimCursorBlink = true);
internal sealed record FindRequest(string Query, string Replacement, string Action, bool MatchCase);
internal sealed record TopicChanges(string? Owner = null, string? Status = null, IEnumerable<string>? Keywords = null,
    bool? Hidden = null, IEnumerable<string>? Conditions = null);
internal sealed record TopicHistory(int Count, string Last, string Author, string When);
