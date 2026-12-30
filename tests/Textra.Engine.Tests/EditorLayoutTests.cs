using Textra.App;
using Xunit;

namespace Textra.Engine.Tests;

public class EditorLayoutTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void PaletteStaysInsideResizedWorkspace(double scale)
    {
        foreach (int pixels in new[] { 1920, 800, 640, 384, 1366 })
        {
            double available = pixels / scale;
            foreach (double anchor in new[] { -30, 0, 250, 1400 })
            {
                var (offset, length) = EditorLayout.Place(available, 640, anchor);
                Assert.InRange(offset, 8, available - 8);
                Assert.True(offset + length <= available - 8 + 0.001);
                Assert.Equal(Math.Min(640, available - 16), length);
            }
        }
    }

    [Fact]
    public void NarrowGroupsKeepTheOverflowMenuReachable()
    {
        const int left = 114 + 12 * EditorLayout.ToolWidth;
        foreach (var visual in new[] { false, true })
        for (int width = 50; width <= 800; width++)
        {
            var layout = EditorLayout.Toolbar(width, left, visual);
            int slots = (layout.More ? 1 : 0) + (layout.Mode ? 1 : 0) + (layout.Blame ? 1 : 0) + (layout.FullWidth ? 1 : 0);
            Assert.Equal(width < left + (visual ? 93 : 62), layout.More);
            Assert.Equal(width >= 62, layout.Mode);
            Assert.Equal(width >= 93, layout.Blame);
            Assert.Equal(visual && width >= 124, layout.FullWidth);
            Assert.Equal((double)width, layout.Remaining + slots * EditorLayout.ToolWidth);
        }
    }
}
