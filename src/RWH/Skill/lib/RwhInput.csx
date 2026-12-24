// parents: @.frostline/graph/m-rwh-lib.xml
// RwhInput: map cells instead of screen pixels. Load: #load ".agents/skills/rwh/lib/RwhInput.csx"

/// <summary>Clicks and hovers by map cell. Kernel Rwh.Mouse stays the pixel-space form.</summary>
static class RwhInput
{
    // Cell center in full-frame physical pixels: top-left origin, UI scale applied, as the kernel expects.
    static (int X, int Y) CellToPixel(IntVec3 cell)
    {
        var ui = cell.ToVector3Shifted().MapToUIPosition();
        float scale = Prefs.UIScale;
        return ((int)(ui.x * scale), (int)(ui.y * scale));
    }

    /// <summary>Clicks the cell center. Returns after the game processed the event.</summary>
    public static Task Click(IntVec3 cell, MouseButton button = MouseButton.Left)
    {
        var (x, y) = CellToPixel(cell);
        return Rwh.Mouse.Click(x, y, button);
    }

    /// <summary>Drags from one cell center to another over several frames.</summary>
    public static async Task Drag(IntVec3 from, IntVec3 to)
    {
        var a = CellToPixel(from); var b = CellToPixel(to);
        await Rwh.Mouse.Drag(a.X, a.Y, b.X, b.Y);
    }

    /// <summary>Hovers the cell center: for hold-modifier-and-hover mechanics.</summary>
    public static Task Hover(IntVec3 cell)
    {
        var (x, y) = CellToPixel(cell);
        return Rwh.Mouse.Move(x, y);
    }
}
