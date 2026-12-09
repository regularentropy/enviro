namespace enviro.Static;

internal static class WindowGeometry
{
    public const string Argument = "--window-bounds";

    public static bool TryParse(string[] args, out Rectangle bounds, out bool maximized)
    {
        bounds = Rectangle.Empty;
        maximized = false;

        for (var i = 0; i < args.Length - 1; i++)
        {
            if (!string.Equals(args[i], Argument, StringComparison.OrdinalIgnoreCase))
                continue;

            var parts = args[i + 1].Split(',');

            if (parts.Length != 5
                || !int.TryParse(parts[0], out var x)
                || !int.TryParse(parts[1], out var y)
                || !int.TryParse(parts[2], out var width)
                || !int.TryParse(parts[3], out var height))
                return false;

            bounds = new Rectangle(x, y, width, height);
            maximized = parts[4] == "1";
            return true;
        }

        return false;
    }

    public static Rectangle CurrentBounds(Form form, out bool maximized)
    {
        maximized = form.WindowState == FormWindowState.Maximized;
        return form.WindowState == FormWindowState.Normal ? form.Bounds : form.RestoreBounds;
    }

    // DWM invisible resize-border overhang on snapped/edge windows (~7-8 px at 100%, ~15 px at 200%).
    private const int BorderTolerance = 16;

    public static bool IsOnScreen(Rectangle bounds, IEnumerable<Rectangle> workingAreas) =>
        bounds.Width >= 200
        && bounds.Height >= 150
        && workingAreas.Any(area => Rectangle.Inflate(area, BorderTolerance, BorderTolerance).Contains(bounds));
}
