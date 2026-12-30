namespace Textra.App;

// Dimensions are logical pixels. Reserve space for More before allocating optional commands.
internal static class EditorLayout
{
    internal const int ToolWidth = 31;

    internal static (bool More, bool Mode, bool Blame, bool FullWidth, double Remaining) Toolbar(double width, double left, bool visual)
    {
        var fixedCount = visual ? 3 : 2;
        if (width >= left + fixedCount * ToolWidth) return (false, true, true, visual, width - fixedCount * ToolWidth);
        var slots = Math.Clamp((int)(width / ToolWidth), 1, fixedCount + 1);
        return (true, slots >= 2, slots >= 3, slots >= 4, Math.Max(0, width - slots * ToolWidth));
    }

    internal static (double Offset, double Length) Place(double available, double desired, double anchor)
    {
        var length = Math.Clamp(desired, 0, Math.Max(0, available - 16));
        return (Math.Clamp(anchor, 8, Math.Max(8, available - length - 8)), length);
    }
}
