using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

internal sealed partial class Mapper
{
    enum WindowTheme { Glass, Classic, Dark }
    static WindowTheme selectedWindowTheme;
    static bool DarkMode { get { return selectedWindowTheme == WindowTheme.Dark; } }

    static readonly ThemePalette LightPalette = new ThemePalette
    {
        Window = Rgb(0xF3F5F9), Surface = Color.White, Field = Rgb(0xF6F9FD), Ink = Rgb(0x1D222E),
        SecondaryInk = Rgb(0x5B6576), Border = Rgb(0xDBE1EA), Accent = Rgb(0x0066D6), Invalid = Rgb(0xB0343D)
    };
    static readonly ThemePalette DarkPalette = new ThemePalette
    {
        Window = Rgb(0x181C24), Surface = Rgb(0x202632), Field = Rgb(0x282F3D), Ink = Rgb(0xEDF1F7),
        SecondaryInk = Rgb(0xB0BDD0), Border = Rgb(0x46546A), Accent = Rgb(0x80B7FF), Invalid = Rgb(0xFF9BA7)
    };

    static ThemePalette Palette { get { return DarkMode ? DarkPalette : LightPalette; } }
    static Color WindowColor { get { return Palette.Window; } }
    static Color SurfaceColor { get { return Palette.Surface; } }
    static Color GlassField { get { return Palette.Field; } }
    static Color Ink { get { return Palette.Ink; } }
    static Color SecondaryInk { get { return Palette.SecondaryInk; } }
    static Color BorderColor { get { return Palette.Border; } }
    static Color Accent { get { return Palette.Accent; } }
    static Color InvalidInput { get { return Palette.Invalid; } }
    static Color DialogFieldColor { get { return SystemInformation.HighContrast ? SystemColors.Window : ThemedColor(0xFFFFFF, 0x2B384A); } }
    static Color DialogFieldBorder { get { return SystemInformation.HighContrast ? SystemColors.WindowText : ThemedColor(0xA7B9D0, 0x637690); } }

    static Color Rgb(int value) { return Color.FromArgb(value | unchecked((int)0xFF000000)); }
    static Color ThemedColor(int light, int dark) { return Rgb(DarkMode ? dark : light); }

    sealed class ThemePalette
    {
        public Color Window, Surface, Field, Ink, SecondaryInk, Border, Accent, Invalid;
    }

    static void ApplyControlPalette(Control control, ThemePalette previous, ThemePalette next)
    {
        foreach (Control child in control.Controls) ApplyControlPalette(child, previous, next);
        if (control.BackColor == previous.Window) control.BackColor = next.Window;
        else if (control.BackColor == previous.Surface) control.BackColor = next.Surface;
        else if (control.BackColor == previous.Field) control.BackColor = next.Field;
        if (control.ForeColor == previous.Ink) control.ForeColor = next.Ink;
        else if (control.ForeColor == previous.SecondaryInk) control.ForeColor = next.SecondaryInk;
        else if (control.ForeColor == previous.Invalid) control.ForeColor = next.Invalid;
    }

    sealed class BrandPicture : PictureBox
    {
        public BrandPicture() { SizeMode = PictureBoxSizeMode.Zoom; }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (!DarkMode || Image == null)
            {
                base.OnPaint(e);
                return;
            }
            float scale = Math.Min(Width / (float)Image.Width, Height / (float)Image.Height);
            var size = new Size((int)(Image.Width * scale), (int)(Image.Height * scale));
            var target = new Rectangle((Width - size.Width) / 2, (Height - size.Height) / 2, size.Width, size.Height);
            using (var tint = new ImageAttributes())
            {
                tint.SetColorMatrix(new ColorMatrix { Matrix00 = 0.48f, Matrix11 = 0.48f, Matrix22 = 0.38f,
                    Matrix40 = 0.60f, Matrix41 = 0.60f, Matrix42 = 0.60f });
                e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                e.Graphics.DrawImage(Image, target, 0, 0, Image.Width, Image.Height, GraphicsUnit.Pixel, tint);
            }
        }
    }
}
