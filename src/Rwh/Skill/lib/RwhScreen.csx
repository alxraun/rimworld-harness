static class RwhScreen
{
    static (int X, int Y) CellToPixel(IntVec3 cell)
    {
        var ui = cell.ToVector3Shifted().MapToUIPosition();
        float scale = Prefs.UIScale;
        return ((int)(ui.x * scale), (int)(ui.y * scale));
    }

    public static void Jump(IntVec3 cell) => Find.CameraDriver.JumpToCurrentMapLoc(cell);

    public static async Task<string> Shot(IntVec3? cell = null, IntVec2? size = null, string fileName = null)
    {
        if (cell == null) return await Rwh.Screen.Screenshot(fileName);
        var (cx, cy) = CellToPixel(cell.Value);
        var (width, height) = Rwh.Screen.Resolution;
        int w = size?.x ?? 3 * CellPixels(), h = size?.z ?? 3 * CellPixels();
        int x = Math.Clamp(cx - w / 2, 0, Math.Max(0, width - w)), y = Math.Clamp(cy - h / 2, 0, Math.Max(0, height - h));
        return await Rwh.Screen.Screenshot(x, y, Math.Min(w, width - x), Math.Min(h, height - y), fileName);
    }

    static int CellPixels()
    {
        var a = CellToPixel(IntVec3.Zero); var b = CellToPixel(new IntVec3(1, 0, 0));
        return Math.Max(1, Math.Abs(b.X - a.X));
    }
}
