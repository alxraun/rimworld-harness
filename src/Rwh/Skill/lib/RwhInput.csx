static class RwhInput
{
    static (int X, int Y) CellToPixel(IntVec3 cell)
    {
        var ui = cell.ToVector3Shifted().MapToUIPosition();
        float scale = Prefs.UIScale;
        return ((int)(ui.x * scale), (int)(ui.y * scale));
    }

    public static Task Click(IntVec3 cell, MouseButton button = MouseButton.Left)
    {
        var (x, y) = CellToPixel(cell);
        return Rwh.Mouse.Click(x, y, button);
    }

    public static async Task Drag(IntVec3 from, IntVec3 to)
    {
        var a = CellToPixel(from); var b = CellToPixel(to);
        await Rwh.Mouse.Drag(a.X, a.Y, b.X, b.Y);
    }

    public static Task Hover(IntVec3 cell)
    {
        var (x, y) = CellToPixel(cell);
        return Rwh.Mouse.Move(x, y);
    }
}
