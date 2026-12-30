namespace Textra.Engine;

/// <summary>Side of a split or of an edge of the tiling.</summary>
public enum Side { Left, Right, Top, Bottom }

/// <summary>A piece of the tiling: a leaf (a group of tabs) or a split in a row or a column.</summary>
public abstract class Piece
{
    /// <summary>Relative weight within its split.</summary>
    public double Weight = 1;
    public Split? Parent;
}

/// <summary>Several pieces side by side (in a row) or one above another (in a column), with their weights.</summary>
public sealed class Split(bool inColumn) : Piece
{
    /// <summary>true: the pieces go one below another.</summary>
    public bool InColumn { get; internal set; } = inColumn;
    public List<Piece> Children { get; } = [];
}

public sealed class Leaf<T>(T value) : Piece
{
    public T Value { get; } = value;
}

/// <summary>What is saved of a piece: the key of the leaf, or the orientation and the pieces of the split.</summary>
public sealed record SavedPiece(double Weight, string? Leaf = null, bool InColumn = false, List<SavedPiece>? Children = null);

/// <summary>
/// Tree of editor groups, as in development environments: splits in a row or a column with relative weights, and
/// leaves. It is always kept normalized: no splits of a single piece and no split inside another of the same orientation.
/// </summary>
public sealed class Tiling<T> where T : class
{
    public Piece Root { get; private set; }

    public Tiling(T first) => Root = new Leaf<T>(first);

    private Tiling(Piece root) => Root = root;

    /// <summary>The leaves in reading order: from left to right and from top to bottom.</summary>
    public IEnumerable<T> Leaves => LeavesOf(Root).Select(h => h.Value);

    public int Count => LeavesOf(Root).Count();

    private static IEnumerable<Leaf<T>> LeavesOf(Piece p) => p switch
    {
        Leaf<T> h => [h],
        Split r => r.Children.SelectMany(LeavesOf),
        _ => [],
    };

    public Leaf<T>? Find(T value) => LeavesOf(Root).FirstOrDefault(h => ReferenceEquals(h.Value, value));

    public bool Contains(T value) => Find(value) != null;

    private static bool InColumn(Side side) => side is Side.Top or Side.Bottom;
    private static bool InFront(Side side) => side is Side.Left or Side.Top;

    /// <summary>Puts <paramref name="newItem"/> beside <paramref name="beside"/>, splitting its place in half.</summary>
    public void Split(T beside, T newItem, Side side)
    {
        var h = Find(beside) ?? throw new ArgumentException("The leaf is not in the tiling.", nameof(beside));
        if (Contains(newItem)) throw new ArgumentException("The new leaf is already in the tiling.", nameof(newItem));
        var other = new Leaf<T>(newItem);
        if (h.Parent is { } parent && parent.InColumn == InColumn(side))
        {
            h.Weight /= 2;
            other.Weight = h.Weight;
            other.Parent = parent;
            var i = parent.Children.IndexOf(h);
            parent.Children.Insert(InFront(side) ? i : i + 1, other);
            return;
        }
        var split = new Split(InColumn(side)) { Weight = h.Weight, Parent = h.Parent };
        Substitute(h, split);
        h.Weight = other.Weight = 1;
        h.Parent = other.Parent = split;
        split.Children.AddRange(InFront(side) ? [other, h] : [h, other]);
    }

    /// <summary>Puts <paramref name="newItem"/> along a whole edge, with the given fraction of the space.</summary>
    public void Edge(T newItem, Side side, double fraction = 1.0 / 3)
    {
        if (Contains(newItem)) throw new ArgumentException("The new leaf is already in the tiling.", nameof(newItem));
        fraction = Math.Clamp(fraction, 0.05, 0.95);
        var other = new Leaf<T>(newItem);
        if (Root is Split r && r.InColumn == InColumn(side))
        {
            var sum = r.Children.Sum(p => p.Weight);
            other.Weight = sum * fraction / (1 - fraction);
            other.Parent = r;
            r.Children.Insert(InFront(side) ? 0 : r.Children.Count, other);
            return;
        }
        var outer = new Split(InColumn(side));
        var old = Root;
        old.Weight = 1 - fraction;
        other.Weight = fraction;
        old.Parent = other.Parent = outer;
        outer.Children.AddRange(InFront(side) ? [other, old] : [old, other]);
        Root = outer;
    }

    /// <summary>Removes a leaf; its place goes to its neighbor. The last leaf is not removed.</summary>
    public bool Remove(T value)
    {
        if (Find(value) is not { } h || h.Parent is not { } parent) return false;
        var i = parent.Children.IndexOf(h);
        parent.Children.RemoveAt(i);
        var neighbor = parent.Children[Math.Min(i, parent.Children.Count - 1)];
        neighbor.Weight += h.Weight;
        h.Parent = null;
        Normalize(parent);
        return true;
    }

    /// <summary>Moves a leaf next to another (when a whole group is dropped on the edge of another).</summary>
    public void Move(T value, T beside, Side side)
    {
        if (ReferenceEquals(value, beside) || !Remove(value)) return;
        Split(beside, value, side);
    }

    private void Substitute(Piece old, Piece replacement)
    {
        if (old.Parent is { } parent) parent.Children[parent.Children.IndexOf(old)] = replacement;
        else Root = replacement;
        replacement.Parent = old.Parent;
    }

    private void Normalize(Split r)
    {
        if (r.Children.Count == 1)
        {
            var unique = r.Children[0];
            unique.Weight = r.Weight;
            Substitute(r, unique);
            if (unique is Split u) Flatten(u);
            if (unique.Parent is { } p) Flatten(p);
            return;
        }
        Flatten(r);
    }

    /// <summary>A split inside another with the same orientation is undone: its pieces go to the outer one.</summary>
    private static void Flatten(Split r)
    {
        for (var i = 0; i < r.Children.Count; i++)
        {
            if (r.Children[i] is not Split inside || inside.InColumn != r.InColumn) continue;
            var sum = inside.Children.Sum(p => p.Weight);
            r.Children.RemoveAt(i);
            foreach (var p in inside.Children)
            {
                p.Weight = p.Weight / sum * inside.Weight;
                p.Parent = r;
            }
            r.Children.InsertRange(i, inside.Children);
            i += inside.Children.Count - 1;
        }
    }

    public SavedPiece Save(Func<T, string> key) => Save(Root, key);

    private static SavedPiece Save(Piece p, Func<T, string> key) => p switch
    {
        Leaf<T> h => new(p.Weight, key(h.Value)),
        Split r => new(p.Weight, null, r.InColumn, r.Children.Select(x => Save(x, key)).ToList()),
        _ => throw new InvalidOperationException(),
    };

    /// <summary>
    /// Rebuilds a saved tiling. Leaves whose key gives no value are dropped; with none left, null.
    /// </summary>
    public static Tiling<T>? Load(SavedPiece saved, Func<string, T?> value)
    {
        var seen = new HashSet<T>(ReferenceEqualityComparer.Instance);
        // read already normalized: no empty or single-piece splits, flattening those with the same orientation
        Piece? Read(SavedPiece g)
        {
            var weight = double.IsFinite(g.Weight) && g.Weight > 0 ? g.Weight : 1;
            if (g.Leaf != null)
                return value(g.Leaf) is { } v && seen.Add(v) ? new Leaf<T>(v) { Weight = weight } : null;
            var r = new Split(g.InColumn) { Weight = weight };
            foreach (var child in g.Children ?? [])
            {
                if (Read(child) is not { } p) continue;
                if (p is Split inside && inside.InColumn == r.InColumn)
                {
                    var sum = inside.Children.Sum(x => x.Weight);
                    foreach (var x in inside.Children) { x.Weight = x.Weight / sum * inside.Weight; x.Parent = r; r.Children.Add(x); }
                }
                else { p.Parent = r; r.Children.Add(p); }
            }
            if (r.Children.Count == 0) return null;
            if (r.Children.Count > 1) return r;
            var unique = r.Children[0];
            unique.Weight = weight;
            unique.Parent = null;
            return unique;
        }
        return Read(saved) is { } root ? new Tiling<T>(root) : null;
    }
}
