using System.Drawing.Imaging;

namespace enviro.Static;

internal static class ThemeArtwork
{
    public static Bitmap Tint(Image source)
    {
        var ink = ThemePalette.Artwork;
        var tinted = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);

        using var graphics = Graphics.FromImage(tinted);
        using var attributes = new ImageAttributes();

        // Every visible pixel takes the ink colour; only the source's alpha survives. The
        // translation row carries the colour (0..1), which is why it is the last row.
        attributes.SetColorMatrix(new ColorMatrix(
        [
            new float[] { 0, 0, 0, 0, 0 },
            new float[] { 0, 0, 0, 0, 0 },
            new float[] { 0, 0, 0, 0, 0 },
            new float[] { 0, 0, 0, 1, 0 },
            new float[] { ink.R / 255f, ink.G / 255f, ink.B / 255f, 0, 1 },
        ]));

        graphics.DrawImage(
            source,
            new Rectangle(0, 0, source.Width, source.Height),
            0,
            0,
            source.Width,
            source.Height,
            GraphicsUnit.Pixel,
            attributes);

        return tinted;
    }

    public static void ApplyLogo(PictureBox target, Form owner)
    {
        // The logo ships as black ink; recolour it for the active palette so it does not vanish on
        // a dark window. PictureBox.Dispose does not dispose its Image, so the form owns it.
        target.Image = Tint(Properties.Resources.pen_square_svgrepo_com);
        owner.FormClosed += (_, _) => target.Image?.Dispose();
    }
}
