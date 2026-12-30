namespace Textra.Engine;

/// <summary>What a label on a commit is: the checked-out branch, another local branch, a branch of the server or a tag.</summary>
public enum GitRefKind { Head, Local, Remote, Tag }

/// <summary>A label on a commit: a branch (local or the server's) or a tag (an edition is a tag &lt;manual&gt;/v&lt;version&gt;).</summary>
public sealed record GitRef(string Name, GitRefKind Kind);

/// <summary>A commit of the graph, with its parents (the first one is the branch it continues) and its labels.</summary>
public sealed record GraphCommit(string Id, IReadOnlyList<string> Parents, string Author, DateTimeOffset Date, string Note, IReadOnlyList<GitRef> Refs)
{
    public Version Version => new(Id, Author, Date, Note);
    public bool IsMerge => Parents.Count > 1;
}

/// <summary>
/// A line of a graph row: <see cref="Top"/> goes from the top edge (at lane <see cref="From"/>) to the middle (at lane
/// <see cref="To"/>); otherwise from the middle to the bottom edge. <see cref="Color"/> is an index into a palette.
/// </summary>
public sealed record GraphLine(int From, int To, int Color, bool Top);

/// <summary>A row of the graph: the commit, its lane and colour, and the lines that cross the row.</summary>
public sealed record GraphRow(GraphCommit Commit, int Lane, int Color, IReadOnlyList<GraphLine> Lines)
{
    /// <summary>How many lanes the row uses (the width it needs).</summary>
    public int Width => Math.Max(Lane, Lines.Count == 0 ? 0 : Lines.Max(l => Math.Max(l.From, l.To))) + 1;
}

/// <summary>
/// Lays out commits (newest first, each after its children) in lanes, as git log --graph does: a commit continues the
/// lane of the child that has it as first parent; a merge's other parents take a lane of their own, with a colour of
/// their own, until they join again.
/// </summary>
public static class GitGraph
{
    public static List<GraphRow> Lay(IReadOnlyList<GraphCommit> commits)
    {
        var lanes = new List<string?>();
        var colors = new List<int>();
        var next = 0;
        var rows = new List<GraphRow>();
        foreach (var c in commits)
        {
            var lane = lanes.IndexOf(c.Id);
            if (lane < 0)
            {
                // a commit no child here points to (a branch's tip): the first free lane, with a new colour
                lane = lanes.IndexOf(null);
                if (lane < 0) { lane = lanes.Count; lanes.Add(null); colors.Add(0); }
                colors[lane] = next++;
            }
            var color = colors[lane];
            var lines = new List<GraphLine>();
            // above the node: lanes that wait for this commit come to it; the others go straight down
            for (var j = 0; j < lanes.Count; j++)
                if (lanes[j] == c.Id) lines.Add(new(j, lane, colors[j], true));
                else if (lanes[j] != null) lines.Add(new(j, j, colors[j], true));
            for (var j = 0; j < lanes.Count; j++)
                if (lanes[j] == c.Id) lanes[j] = null;
            // below the node: the first parent continues the lane; the others join a lane that waits for them or take a new one
            var fresh = new HashSet<int>();
            for (var p = 0; p < c.Parents.Count; p++)
            {
                var parent = c.Parents[p];
                var at = lanes.IndexOf(parent);
                if (at >= 0)
                {
                    // the first parent waits in a lane further right: it comes over to this one, which keeps its colour
                    // (main stays on the left in its colour); the other lane joins it
                    if (p == 0 && at > lane && lanes[lane] == null)
                    {
                        lanes[at] = null;
                        lanes[lane] = parent;
                        fresh.Add(lane);
                        lines.Add(new(lane, lane, color, false));
                        lines.Add(new(at, lane, colors[at], false));
                        continue;
                    }
                    lines.Add(new(lane, at, p == 0 ? color : colors[at], false));
                    continue;
                }
                if (p == 0 && lanes[lane] == null) at = lane;
                else
                {
                    at = lanes.IndexOf(null);
                    if (at < 0)
                    {
                        at = lanes.Count;
                        lanes.Add(null);
                        colors.Add(0);
                    }
                    colors[at] = next++;
                }
                lanes[at] = parent;
                fresh.Add(at);
                lines.Add(new(lane, at, colors[at], false));
            }
            // the lanes that go on past this row
            for (var j = 0; j < lanes.Count; j++)
                if (lanes[j] != null && j != lane && !fresh.Contains(j)) lines.Add(new(j, j, colors[j], false));
            while (lanes.Count > 0 && lanes[^1] == null) { lanes.RemoveAt(lanes.Count - 1); colors.RemoveAt(colors.Count - 1); }
            rows.Add(new(c, lane, color, lines));
        }
        return rows;
    }

    /// <summary>What git log's %D wrote: "HEAD -> main, origin/main, tag: manual/v1.2".</summary>
    public static List<GitRef> ReadRefs(string decoration)
    {
        var refs = new List<GitRef>();
        foreach (var part in decoration.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("HEAD -> ", StringComparison.Ordinal)) refs.Add(new(part[8..], GitRefKind.Head));
            else if (part.StartsWith("tag: ", StringComparison.Ordinal)) refs.Add(new(part[5..], GitRefKind.Tag));
            else if (part == "HEAD" || part.EndsWith("/HEAD", StringComparison.Ordinal)) continue;
            else if (part.StartsWith("origin/", StringComparison.Ordinal)) refs.Add(new(part, GitRefKind.Remote));
            else refs.Add(new(part, GitRefKind.Local));
        }
        return refs;
    }
}
