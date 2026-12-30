using Textra.Engine;
using Xunit;

namespace Textra.Engine.Tests;

public class TilingTests
{
    private sealed class G(string n)
    {
        public string N { get; } = n;
        public override string ToString() => N;
    }

    /// <summary>The tree written on one line: "[a b]" in a row, "{a b}" in a column, with rounded weights.</summary>
    private static string View(Piece p) => p switch
    {
        Leaf<G> h => FormattableString.Invariant($"{h.Value}:{h.Weight:0.##}"),
        Split r => (r.InColumn ? "{" : "[") + string.Join(' ', r.Children.Select(View)) + (r.InColumn ? "}" : "]") + FormattableString.Invariant($":{r.Weight:0.##}"),
        _ => "?",
    };

    [Fact]
    public void Splits_in_row_and_in_column()
    {
        var (a, b, c) = (new G("a"), new G("b"), new G("c"));
        var m = new Tiling<G>(a);
        m.Split(a, b, Side.Right);
        Assert.Equal("[a:1 b:1]:1", View(m.Root));
        m.Split(b, c, Side.Bottom);
        Assert.Equal("[a:1 {b:1 c:1}:1]:1", View(m.Root));
        Assert.Equal(["a", "b", "c"], m.Leaves.Select(g => g.N));
    }

    [Fact]
    public void Splitting_in_the_same_orientation_shares_half_of_the_leaf()
    {
        var (a, b, c) = (new G("a"), new G("b"), new G("c"));
        var m = new Tiling<G>(a);
        m.Split(a, b, Side.Right);
        m.Split(a, c, Side.Left);
        Assert.Equal("[c:0.5 a:0.5 b:1]:1", View(m.Root));
    }

    [Fact]
    public void Remove_gives_the_space_to_the_neighbour_and_undoes_leftover_splits()
    {
        var (a, b, c) = (new G("a"), new G("b"), new G("c"));
        var m = new Tiling<G>(a);
        m.Split(a, b, Side.Right);
        m.Split(b, c, Side.Bottom);
        Assert.True(m.Remove(c));
        Assert.Equal("[a:1 b:1]:1", View(m.Root));
        Assert.True(m.Remove(a));
        Assert.Equal("b:1", View(m.Root));
        Assert.False(m.Remove(b));
    }

    [Fact]
    public void Removing_flattens_splits_of_the_same_orientation()
    {
        var (a, b, c, d) = (new G("a"), new G("b"), new G("c"), new G("d"));
        var m = new Tiling<G>(a);
        m.Split(a, b, Side.Right);   // [a b]
        m.Split(b, c, Side.Bottom);     // [a {b c}]
        m.Split(c, d, Side.Right);   // [a {b [c d]}]
        m.Remove(b);                     // {[c d]} -> [c d] inside [a ...] -> [a c d]
        Assert.Equal("[a:1 c:0.5 d:0.5]:1", View(m.Root));
    }

    [Fact]
    public void An_edge_takes_a_third_of_everything()
    {
        var (a, b, c) = (new G("a"), new G("b"), new G("c"));
        var m = new Tiling<G>(a);
        m.Split(a, b, Side.Right);
        m.Edge(c, Side.Bottom);
        Assert.Equal("{[a:1 b:1]:0.67 c:0.33}:1", View(m.Root));
        var d = new G("d");
        m.Edge(d, Side.Top);
        var r = (Split)m.Root;
        Assert.Equal(1.0 / 3, r.Children[0].Weight / r.Children.Sum(p => p.Weight), 3);
    }

    [Fact]
    public void Move_a_leaf_next_to_another()
    {
        var (a, b, c) = (new G("a"), new G("b"), new G("c"));
        var m = new Tiling<G>(a);
        m.Split(a, b, Side.Right);
        m.Split(b, c, Side.Right);
        m.Move(c, a, Side.Bottom);
        Assert.Equal("[{a:1 c:1}:1 b:1]:1", View(m.Root));
    }

    [Fact]
    public void Is_saved_and_reloaded_without_the_missing_leaves()
    {
        var (a, b, c) = (new G("a"), new G("b"), new G("c"));
        var m = new Tiling<G>(a);
        m.Split(a, b, Side.Right);
        m.Split(b, c, Side.Bottom);
        var saved = m.Save(g => g.N);
        var all = new Dictionary<string, G> { ["a"] = new("a"), ["b"] = new("b"), ["c"] = new("c") };
        var other = Tiling<G>.Load(saved, k => all.GetValueOrDefault(k))!;
        Assert.Equal(View(m.Root), View(other.Root));
        // without "b", the column is left with a single leaf and goes away
        var withoutB = Tiling<G>.Load(saved, k => k == "b" ? null : all[k])!;
        Assert.Equal("[a:1 c:1]:1", View(withoutB.Root));
        Assert.Null(Tiling<G>.Load(saved, _ => null));
    }
}
