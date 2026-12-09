namespace enviro.Static;

/// <summary>
/// Reads the optional <c>--window-bounds</c> argument an elevation restart passes along, and checks
/// the rectangle against the screens the caller supplies (the screen list stays with the caller).
/// </summary>
internal static class WindowGeometry
{
    /// <summary>The command-line argument the elevated restart uses to pass the current window bounds.</summary>
    public const string Argument = "--window-bounds";

    /// <summary>
    /// Reads the optional <c>--window-bounds x,y,width,height,maximized</c> argument.
    /// </summary>
    /// <param name="args">The command line, as <see cref="Environment.GetCommandLineArgs"/> returns it.</param>
    /// <param name="bounds">The parsed rectangle, or <see cref="Rectangle.Empty"/> when there is none.</param>
    /// <param name="maximized">Whether the sender asked for a maximized window.</param>
    /// <returns>Whether a well-formed argument was found.</returns>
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

    /// <summary>
    /// The window's current bounds — <see cref="Form.RestoreBounds"/> while maximized, the normal
    /// <see cref="Form.Bounds"/> otherwise — together with whether it is maximized. One read for
    /// the two places that hand the geometry on: the elevation restart's command line and the
    /// persisted view state.
    /// </summary>
    /// <param name="form">The window whose geometry is read.</param>
    /// <param name="maximized">Whether the window is currently maximized.</param>
    /// <returns>The bounds the window should be recreated with.</returns>
    public static Rectangle CurrentBounds(Form form, out bool maximized)
    {
        maximized = form.WindowState == FormWindowState.Maximized;
        return form.WindowState == FormWindowState.Normal ? form.Bounds : form.RestoreBounds;
    }

    /// <summary>
    /// Invisible DWM resize-border overhang on snapped and screen-edge windows (typically 7-8 px
    /// per side at 100% DPI, ~15 px at 200% DPI).
    /// </summary>
    private const int BorderTolerance = 16;

    /// <summary>
    /// Whether the passed bounds are plausible and fit inside one of the given working areas
    /// (allowing for invisible DWM border overhang on snapped and screen-edge windows).
    /// </summary>
    /// <param name="bounds">The rectangle to check.</param>
    /// <param name="workingAreas">The screens' working areas, e.g. <c>Screen.AllScreens.Select(s =&gt; s.WorkingArea)</c>.</param>
    /// <returns>True when the bounds are big enough and lie within one screen's working area (with DWM border tolerance).</returns>
    public static bool IsOnScreen(Rectangle bounds, IEnumerable<Rectangle> workingAreas) =>
        bounds.Width >= 200
        && bounds.Height >= 150
        && workingAreas.Any(area => Rectangle.Inflate(area, BorderTolerance, BorderTolerance).Contains(bounds));
}
