using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Mapper
{
    sealed class GlassSwitch : CheckBox
    {
        public GlassSwitch()
        {
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor | ControlStyles.Opaque, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            base.OnCheckedChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintGlassControlBacking(this, e, InvokePaintBackground, InvokePaint);
            if (Width < 36 || Height < 26) return;
            var track = new Rectangle(4, (Height - 26) / 2, Width - 8, 26);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var outline = RoundedPath(track, 13))
            using (var fill = new SolidBrush(Checked ? ThemedColor(0x176CE1, 0x367FDC) : ThemedColor(0xCDD5E2, 0x4A5569)))
            using (var border = new Pen(Focused && ShowFocusCues ? Accent : BorderColor))
            {
                e.Graphics.FillPath(fill, outline);
                e.Graphics.DrawPath(border, outline);
            }
            var knob = new Rectangle(Checked ? track.Right - 22 : track.Left + 4, track.Top + 4, 18, 18);
            e.Graphics.FillEllipse(Brushes.White, knob);
        }
    }

    sealed class GlassProgressBar : Control
    {
        const double CycleMs = 2350;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Timer animation = new Timer { Interval = 15 };

        public GlassProgressBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            TabStop = false;
            AccessibleRole = AccessibleRole.ProgressBar;
            animation.Tick += delegate { Invalidate(); };
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Disposing) animation.Enabled = Visible;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var track = Rectangle.Inflate(ClientRectangle, -1, -1);
            if (track.Width < 2 || track.Height < 2) return;
            int radius = (track.Height + 1) / 2;
            bool contrast = SystemInformation.HighContrast;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var outline = RoundedPath(track, radius))
            using (var surface = new SolidBrush(contrast ? SystemColors.Window : Palette.Field))
            using (var border = new Pen(contrast ? SystemColors.WindowText : Palette.Border))
            using (var fill = new SolidBrush(contrast ? SystemColors.Highlight : Palette.Accent))
            {
                e.Graphics.FillPath(surface, outline);
                int length = Math.Min(track.Width, Math.Max(track.Height * 2, track.Width * 3 / 10));
                double phase = (clock.Elapsed.TotalMilliseconds % CycleMs) / CycleMs;
                float offset = (float)((track.Width - length) * (1 - Math.Cos(2 * Math.PI * phase)) / 2);
                var state = e.Graphics.Save();
                e.Graphics.SetClip(outline, CombineMode.Intersect);
                e.Graphics.TranslateTransform(offset, 0);
                var segment = new Rectangle(track.Left, track.Top, length, track.Height);
                using (var indicator = RoundedPath(segment, radius)) e.Graphics.FillPath(fill, indicator);
                e.Graphics.Restore(state);
                e.Graphics.DrawPath(border, outline);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) animation.Dispose();
            base.Dispose(disposing);
        }
    }

    static readonly Lazy<Bitmap> workspaceMaterial = new Lazy<Bitmap>(delegate { return CreateWorkspaceMaterial(false); });
    static readonly Lazy<Bitmap> darkWorkspaceMaterial = new Lazy<Bitmap>(delegate { return CreateWorkspaceMaterial(true); });

    static Bitmap CreateWorkspaceMaterial(bool dark)
    {
        var bitmap = new Bitmap(384, 288, PixelFormat.Format32bppPArgb);
        var bounds = new Rectangle(Point.Empty, bitmap.Size);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            using (var baseTone = new LinearGradientBrush(bounds, Rgb(dark ? 0x252C39 : 0xEDF5FB),
                Rgb(dark ? 0x141821 : 0xD3E3F7), 36f))
                graphics.FillRectangle(baseTone, bounds);
            using (var glow = new GraphicsPath())
            {
                glow.AddEllipse(-70, -44, 345, 252);
                using (var color = new PathGradientBrush(glow))
                {
                    Color blue = Rgb(dark ? 0x435782 : 0x9FC1F2);
                    color.CenterColor = Color.FromArgb(dark ? 112 : 170, blue);
                    color.SurroundColors = new[] { Color.FromArgb(0, blue) };
                    graphics.FillPath(color, glow);
                }
                glow.Reset();
                glow.AddEllipse(137, 39, 296, 222);
                using (var color = new PathGradientBrush(glow))
                {
                    Color cyan = Rgb(dark ? 0x294858 : 0xADDAE6);
                    color.CenterColor = Color.FromArgb(dark ? 101 : 156, cyan);
                    color.SurroundColors = new[] { Color.FromArgb(0, cyan) };
                    graphics.FillPath(color, glow);
                }
            }
        }
        return bitmap;
    }

    static void PaintGlassBase(Graphics graphics, Rectangle bounds)
    {
        if (bounds.Width < 1 || bounds.Height < 1) return;
        if (SystemInformation.HighContrast)
        {
            using (var fill = new SolidBrush(SurfaceColor)) graphics.FillRectangle(fill, bounds);
            return;
        }
        var previous = graphics.InterpolationMode;
        graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
        var material = (DarkMode ? darkWorkspaceMaterial : workspaceMaterial).Value;
        using (var edges = new ImageAttributes())
        {
            edges.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(material, bounds, 0, 0, material.Width, material.Height, GraphicsUnit.Pixel, edges);
        }
        graphics.InterpolationMode = previous;
    }

    static void PaintGlassTint(Graphics graphics, Rectangle bounds, int opacity)
    {
        if (bounds.Width < 1 || bounds.Height < 1) return;
        if (SystemInformation.HighContrast) opacity = 255;
        using (var tint = new LinearGradientBrush(bounds, Color.FromArgb(opacity, ThemedColor(0xFFFFFF, 0x292F3B)),
            Color.FromArgb(opacity, ThemedColor(0xF4F8FF, 0x1D2330)), 69f))
            graphics.FillRectangle(tint, bounds);
    }

    static void PaintGlassEdge(Graphics graphics, Rectangle bounds, int radius)
    {
        if (bounds.Width < 5 || bounds.Height < 5) return;
        using (var edge = RoundedPath(Rectangle.Inflate(bounds, -1, -1), radius - 1))
        using (var brush = new LinearGradientBrush(bounds, Color.FromArgb(243, ThemedColor(0xFFFFFF, 0x526078)),
            Color.FromArgb(192, ThemedColor(0xAEC4E1, 0x354258)), 70f))
        using (var line = new Pen(brush))
            graphics.DrawPath(line, edge);
    }

    static bool UsesControlShadows(Control control)
    {
        var dialog = control.FindForm() as RoundedDialog;
        return dialog != null && dialog.ControlShadows && !SystemInformation.HighContrast;
    }

    static bool UsesDesktopGlass(Control control)
    {
        var mapper = control.FindForm() as Mapper;
        return mapper != null && mapper.nativeWindowGlass;
    }

    static void DrawGlassText(Graphics graphics, string text, Font font, Color color, Rectangle bounds,
        StringAlignment alignment = StringAlignment.Near)
    {
        if (bounds.Width < 1 || bounds.Height < 1) return;
        var previous = graphics.TextRenderingHint;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using (var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = alignment,
            LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
        using (var ink = new SolidBrush(color))
            graphics.DrawString(text, font, ink, bounds, format);
        graphics.TextRenderingHint = previous;
    }

    static Rectangle ReserveControlShadow(Rectangle face, int horizontalSpread = 2)
    {
        return Rectangle.FromLTRB(face.Left + horizontalSpread + 1, face.Top + 1, face.Right - horizontalSpread - 1, face.Bottom - 5);
    }

    static void PaintControlShadow(Graphics graphics, Rectangle face, int radius, double strength, int horizontalSpread = 2, int drop = 3)
    {
        face.Offset(0, drop);
        PaintShadowLayer(graphics, Rectangle.Inflate(face, horizontalSpread, 2), radius + 2, strength * 12);
        PaintShadowLayer(graphics, Rectangle.Inflate(face, horizontalSpread / 2, 1), radius + 1, strength * 18);
        PaintShadowLayer(graphics, face, radius, strength * 22);
    }

    static void PaintShadowLayer(Graphics graphics, Rectangle bounds, int radius, double strength)
    {
        using (var outline = RoundedPath(bounds, radius))
        using (var shade = new SolidBrush(Color.FromArgb((int)Math.Round(strength), ThemedColor(0x354E74, 0x00050D))))
            graphics.FillPath(shade, outline);
    }

    static void PaintGlassControlBacking(Control control, PaintEventArgs e, Action<Control, PaintEventArgs> paintBackground,
        Action<Control, PaintEventArgs> paint)
    {
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.None;
        bool transparent = control.BackColor == Color.Transparent;
        using (var background = new SolidBrush(transparent ? SurfaceColor : control.BackColor))
            graphics.FillRectangle(background, control.ClientRectangle);
        if (!transparent || control.Parent == null) return;

        var state = graphics.Save();
        try
        {
            graphics.TranslateTransform(-control.Left, -control.Top);
            var area = e.ClipRectangle;
            area.Offset(control.Left, control.Top);
            var parentPaint = new PaintEventArgs(graphics, area);
            paintBackground(control.Parent, parentPaint);
            paint(control.Parent, parentPaint);
        }
        finally { graphics.Restore(state); }
    }

    // 透明画板重绘时会反复请求父窗背景。缓存静态底纹，不缓存键位或导入截图。
    Bitmap windowMaterial;
    bool materialDark;

    void ReleaseWindowMaterial()
    {
        if (windowMaterial == null) return;
        windowMaterial.Dispose();
        windowMaterial = null;
    }

    void PaintWindowMaterial(Graphics graphics)
    {
        var bounds = ClientRectangle;
        if (windowMaterial != null && (windowMaterial.Size != bounds.Size || materialDark != DarkMode))
            ReleaseWindowMaterial();
        if (SystemInformation.HighContrast || bounds.Width < 1 || bounds.Height < 1 ||
            (long)bounds.Width * bounds.Height > 4096L * 2160 || (windowMoveInProgress && windowMaterial == null))
        {
            PaintGlassBase(graphics, bounds);
            return;
        }
        if (windowMaterial == null)
        {
            var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bitmap)) PaintGlassBase(g, bounds);
            windowMaterial = bitmap;
            materialDark = DarkMode;
        }
        graphics.DrawImageUnscaled(windowMaterial, Point.Empty);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.None;
        if (!nativeWindowGlass) PaintWindowMaterial(e.Graphics);
        else
        {
            // 将着色层的透明度写入窗口表面，让 DWM 合成后方内容。
            var previous = e.Graphics.CompositingMode;
            e.Graphics.CompositingMode = CompositingMode.SourceCopy;
            PaintGlassTint(e.Graphics, ClientRectangle, 224);
            e.Graphics.CompositingMode = previous;
        }
        int barTint = nativeWindowGlass ? 50 : 105;
        if (e.ClipRectangle.Top < WindowCaptionHeight)
            PaintGlassTint(e.Graphics, new Rectangle(0, 0, ClientSize.Width, WindowCaptionHeight), barTint);
        int statusTop = ClientSize.Height - WindowStatusHeight;
        if (e.ClipRectangle.Bottom > statusTop)
            PaintGlassTint(e.Graphics, new Rectangle(0, statusTop, ClientSize.Width, WindowStatusHeight), barTint);
    }

    void ShowProgressDialog(string title, string initialMessage, Func<IProgress<string>, Task> run)
    {
        Exception failure = null;
        using (var dialog = new RoundedDialog(title, Font, new Size(370, 105), showClose: false))
        {
            var message = new Label { Text = initialMessage, Left = 20, Top = 12,
                Size = new Size(324, 38), ForeColor = dialog.ForeColor, AccessibleRole = AccessibleRole.StatusBar };
            var bar = new GlassProgressBar { Left = 20, Top = 57, Width = 324, Height = 12,
                AccessibleName = title + "进度" };
            dialog.Body.Controls.AddRange(new Control[] { message, bar });
            bool finished = false;
            dialog.FormClosing += delegate(object sender, FormClosingEventArgs args) { args.Cancel = !finished; };
            dialog.Shown += async delegate
            {
                var progress = new Progress<string>(value => { if (!finished) message.Text = value; });
                try { await run(progress); }
                catch (Exception error) { failure = error; }
                finally { finished = true; dialog.Close(); }
            };
            dialog.ShowDialog(this);
        }
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal static void ShowNotice(Form owner, string title, string detail)
    {
        const int contentWidth = 380, padding = 20;
        Font font = owner == null ? SystemFonts.MessageBoxFont : owner.Font;
        int measured = TextRenderer.MeasureText(detail, font, new Size(contentWidth, 0), TextFormatFlags.WordBreak).Height;
        int contentHeight = Math.Max(45, Math.Min(182, measured + 10));
        using (var dialog = new RoundedDialog(title, font, new Size(contentWidth + 2 * padding, contentHeight + 73)))
        {
            dialog.ShowInTaskbar = owner == null;
            var bounds = new Rectangle(padding, 10, contentWidth, contentHeight);
            Control message = measured <= 172
                ? (Control)new Label { Bounds = bounds, BackColor = Color.Transparent, Text = detail, UseMnemonic = false }
                : new TextBox { Bounds = bounds, BorderStyle = BorderStyle.None, BackColor = GlassField, ForeColor = Ink,
                    ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, Text = detail, AccessibleName = title };
            var okay = new SoftButton { Text = "确定", Tone = ButtonTone.Filled, DialogResult = DialogResult.OK,
                Bounds = new Rectangle(contentWidth + padding - 86, contentHeight + 25, 86, 31) };
            dialog.Body.Controls.AddRange(new[] { message, okay });
            dialog.AcceptButton = dialog.CancelButton = okay;
            dialog.ShowDialog(owner);
        }
    }

    sealed class GlassHeader : Panel
    {
        public GlassHeader()
        {
            BackColor = Color.Transparent;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            PaintGlassTint(e.Graphics, ClientRectangle, UsesDesktopGlass(this) ? 70 : 169);
        }

        protected override void WndProc(ref Message message)
        {
            var mapper = Parent as Mapper;
            if (message.Msg == 0x0084 && mapper != null && mapper.WindowState == FormWindowState.Normal)
            {
                int x = PointToClient(ScreenPoint(message.LParam)).X;
                if (x < ResizeBorder || x >= Width - ResizeBorder)
                {
                    message.Result = new IntPtr(-1);
                    return;
                }
            }
            base.WndProc(ref message);
        }
    }
}
