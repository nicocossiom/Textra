using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Textra.App;

internal sealed partial class NativeVisualEditor
{
    static readonly DataFormat<string> BlockFolder = DataFormat.CreateStringApplicationFormat("studio-markdown-block-folder");
    internal record BlockTransfer(string Topic, string Body, int Index, string Text, string Without, Uri? Folder);

    internal BlockTransfer? CaptureBlock(int i)
    {
        if (_preview || i < 0 || i >= NonTailSlotCount()) return null;
        var (start,end) = SlotByteRange(_slots[i]);
        if (start < 0 || end <= start || end > Markdown.Length) return null;
        var left = start;
        var right = end;
        if (i + 1 < NonTailSlotCount())
        {
            var next = SlotByteRange(_slots[i+1]).Start;
            if (next >= end && next <= Markdown.Length && Markdown.AsSpan(end,next-end).Trim().IsEmpty) right = next;
        }
        else if (i > 0)
        {
            var prev = SlotByteRange(_slots[i-1]).End;
            if (prev >= 0 && prev <= start && Markdown.AsSpan(prev,start-prev).Trim().IsEmpty) left = prev;
        }
        return new(Topic, Markdown, i, Markdown[start..end], Markdown.Remove(left,right-left), _folder);
    }

    // Only rewrite parsed inline destinations. Code, captions, titles and external URLs stay intact.
    internal static string RebaseBlock(string markdown, Uri? from, Uri? to)
    {
        if (from == null || to == null || from == to || !from.IsFile || !to.IsFile) return markdown;
        var parsed = Markdig.Markdown.Parse(markdown, Pipeline);
        foreach (var link in parsed.Descendants<LinkInline>().OrderByDescending(l => l.UrlSpan.Start))
        {
            var span = link.UrlSpan;
            if (span.Start < 0 || span.End < span.Start || span.End >= markdown.Length || span.Start < link.Span.Start) continue;
            var url = markdown[span.Start..(span.End+1)];
            if (url.StartsWith('#') || url.StartsWith('/') || Uri.TryCreate(url,UriKind.Absolute,out _) ||
                !Uri.TryCreate(from, url, out var target)) continue;
            var relative = to.MakeRelativeUri(target);
            if (!relative.IsAbsoluteUri)
                markdown = markdown[..span.Start] + relative.OriginalString + markdown[(span.End+1)..];
        }
        return markdown;
    }

    async void CopyBlock(int index, bool cut)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || CaptureBlock(index) is not { } block) return;
        try
        {
            var transfer = new DataTransfer();
            var item = DataTransferItem.CreateText(block.Text);
            item.Set(BlockFolder, block.Folder?.AbsoluteUri ?? "-");
            transfer.Add(item);
            await clipboard.SetDataAsync(transfer);
            if (cut && block.Topic == Topic && Markdown == block.Body && TryStructuralEdit(block.Without))
            {
                Edit(Math.Min(_fields.Count-1, index < _slots.Count ? _slots[index].FirstField : _fields.Count-1));
                Schedule();
            }
        }
        catch (Exception ex) { Message(ex.Message); }
    }

    internal string? InsertedBlock(int target, string text, Uri? origin)
    {
        if (_preview || target < 0 || target > NonTailSlotCount()) return null;
        var value = RebaseBlock(text,origin,_folder).ReplaceLineEndings(_nl);
        if (NonTailSlotCount() == 0) return Markdown + Separator(Markdown.Length) + value + _nl;
        var pos = target == 0 ? SlotByteRange(_slots[0]).Start : SlotByteRange(_slots[target-1]).End;
        if (pos < 0 || pos > Markdown.Length) return null;
        var gap = _nl + _nl;
        return Markdown.Insert(pos, target == 0 ? value + gap : gap + value);
    }

    internal void InsertBlock(int target, string text, Uri? origin)
    {
        if (InsertedBlock(target,text,origin) is not { } next || !TryStructuralEdit(next)) return;
        if (target < _slots.Count) Edit(_slots[target].FirstField);
        Schedule();
    }

    void BlockActions(ContextMenu menu, int slot)
    {
        var original = _slots.ElementAtOrDefault(slot);
        bool Valid() => original != null && _slots.ElementAtOrDefault(slot) == original;
        menu.Items.Add(Item(L.Native("ctx.copy"), () => { if (Valid()) CopyBlock(slot,false); }, "Copy"));
        menu.Items.Add(Item(L.Native("ctx.cut"), () => { if (Valid()) CopyBlock(slot,true); }, "Cut"));
        menu.Items.Add(Item(L.Native("ctx.paste"), () =>
        {
            if (!Valid() || _slots[slot].FirstField >= _fields.Count) return;
            _current = _fields[_slots[slot].FirstField];
            Paste(_current, slot+1);
        }, "Paste"));
    }
}
