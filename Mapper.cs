using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("POne")]
[assembly: System.Reflection.AssemblyProduct("POne-S3-Lite")]
[assembly: System.Reflection.AssemblyDescription("POne-S3 简化版")]

internal sealed partial class Mapper : Form, IMessageFilter
{
    readonly SoftComboBox ports = new SoftComboBox();
    readonly SoftComboBox rotationPicker = new SoftComboBox();
    readonly SoftComboBox targetPicker = new SoftComboBox();
    bool HarmonyTarget { get { return targetPicker.SelectedIndex == 2; } }
    bool AndroidTarget { get { return targetPicker.SelectedIndex == 1; } }
    bool UsesAndroidTouch { get { return AndroidTarget || HarmonyTarget; } }
    const int DefaultMappingRotation = 90;
    int mappingRotation = DefaultMappingRotation;
    int backdropCount;
    static readonly Size BaseWindowMinimum = new Size(980, 520);
    const int PreviewSideInset = 36, PreviewBottomInset = 17;
    int PreviewTopInset { get { return Math.Max(60, status.Bottom + 8); } }
    const int MainHeaderHeight = 186, ToolbarButtonHeight = 42;
    const int CanvasToolbarTop = 10, CanvasToolbarHeight = 40;
    const int PreviewOuterSide = 24, PreviewOuterBottom = 48;
    int PreviewOuterTop { get { return mainToolbarPanel.Bottom + 4; } }
    const int CanvasButtonWidth = 101, ScreenSizeRightOffset = 121,
        AddViewRightOffset = 231, AddJoystickRightOffset = 341;
    readonly Font toolbarFont = new Font("Microsoft YaHei UI", 11);
    readonly GlassHeader mainToolbarPanel = new GlassHeader();

    static GraphicsPath RoundedPath(Rectangle box, int radius)
    {
        int arc = Math.Min(radius * 2, Math.Min(box.Width, box.Height));
        var path = new GraphicsPath();
        path.AddArc(box.Left, box.Top, arc, arc, 180, 90);
        path.AddArc(box.Right - arc, box.Top, arc, arc, 270, 90);
        path.AddArc(box.Right - arc, box.Bottom - arc, arc, arc, 0, 90);
        path.AddArc(box.Left, box.Bottom - arc, arc, arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    enum ButtonTone { Neutral, Primary, Red, Icon, BareIcon, Filled, VersionLink }

    abstract class GlassButton : Button
    {
        protected void PaintBacking(PaintEventArgs e)
        {
            PaintGlassControlBacking(this, e, InvokePaintBackground, InvokePaint);
        }
    }

    sealed class SoftButton : GlassButton
    {
        public ButtonTone Tone;
        public int Radius = 9;
        ToolbarHover toolbarHover;
        bool IsCloseGlyph { get { return Image == null && Text == "×"; } }

        public void EnableToolbarHover() { if (toolbarHover == null) toolbarHover = new ToolbarHover(this); }

        public SoftButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintBacking(e);
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            if (bounds.Width < 2 || bounds.Height < 2) return;
            if (Tone == ButtonTone.VersionLink)
            {
                PaintVersionLink(e.Graphics);
                return;
            }
            if (Tone == ButtonTone.BareIcon)
            {
                PaintContent(e.Graphics, ThemedColor(0xCF2E37, 0xFF9BA7), ClientRectangle);
                return;
            }
            bool over = Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));
            bool down = over && Capture && MouseButtons == MouseButtons.Left;
            bool lifted = toolbarHover != null && Width > 12 && Height > 12;
            bool highlight = over && !lifted;
            bool inDialog = FindForm() is RoundedDialog;
            bool highContrast = SystemInformation.HighContrast;
            Color fill = highlight ? ThemedColor(0xE6EAF1, 0x3C475C) : ThemedColor(0xF1F4F8, 0x30394A);
            Color text = Ink;
            if (Tone == ButtonTone.Primary)
            {
                fill = highlight ? ThemedColor(0xE0E4EB, 0x3A4B65) : ThemedColor(0xEAEDF2, 0x303F55);
                text = Accent;
            }
            else if (Tone == ButtonTone.Filled)
            {
                fill = highlight ? ThemedColor(0x0F4FBF, 0x275FBC) : ThemedColor(0x1C5ED8, 0x1F58B4);
                text = Color.White;
            }
            else if (Tone == ButtonTone.Red)
            {
                fill = highlight ? ThemedColor(0xF4D9DD, 0x543544) : ThemedColor(0xF9E8EA, 0x402C39);
                text = ThemedColor(0xAB2935, 0xFFA0AE);
            }
            else if (Tone == ButtonTone.Icon) fill = highlight ? ThemedColor(0xEFF1F5, 0x3C4659) : SurfaceColor;
            if (inDialog && (Tone == ButtonTone.Neutral || Tone == ButtonTone.Icon))
                fill = highlight ? ThemedColor(0xE5EEFB, 0x394D65) : DialogFieldColor;
            if (down) fill = ControlPaint.Dark(fill, 0.08f);
            if (!Enabled)
            {
                fill = ThemedColor(0xF6F7FA, 0x292F3C);
                text = ThemedColor(0x8B93A0, 0x8591A5);
            }
            if (highContrast && inDialog)
            {
                fill = Enabled && Tone == ButtonTone.Filled ? SystemColors.Highlight : SystemColors.Control;
                text = !Enabled ? SystemColors.GrayText : Tone == ButtonTone.Filled ? SystemColors.HighlightText : SystemColors.ControlText;
            }
            if (!inDialog && Tone != ButtonTone.Filled && !highContrast)
                fill = Color.FromArgb(highlight ? 239 : 195, fill);

            if (lifted)
            {
                Color edge = Focused && ShowFocusCues ? Accent : Color.FromArgb(Enabled ? 161 : 93, ThemedColor(0xB1C3DA, 0x54647D));
                var face = toolbarHover.Paint(e.Graphics, fill, edge, Radius, down);
                PaintContent(e.Graphics, text, face);
                return;
            }

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int radius = Tone == ButtonTone.Icon ? 7 : Radius;
            bool shadow = Width > 12 && Height > 12 && UsesControlShadows(this);
            if (shadow)
            {
                bounds = ReserveControlShadow(bounds);
                PaintControlShadow(e.Graphics, bounds, radius, !Enabled || down ? 0.36 : 0.84);
            }
            using (var outline = RoundedPath(bounds, radius))
            using (var brush = new SolidBrush(fill))
            {
                e.Graphics.FillPath(brush, outline);
                bool focusCue = Focused && ShowFocusCues;
                if (inDialog || Tone == ButtonTone.Icon || focusCue)
                {
                    Color border = focusCue ? SecondaryInk : BorderColor;
                    if (inDialog && Enabled)
                    {
                        border = Tone == ButtonTone.Red ? ThemedColor(0xD7A4AA, 0x995663) : DialogFieldBorder;
                        if (focusCue || Tone == ButtonTone.Filled) border = Accent;
                    }
                    if (inDialog && highContrast) border = SystemColors.WindowText;
                    using (var line = new Pen(border))
                        e.Graphics.DrawPath(line, outline);
                }
            }
            PaintContent(e.Graphics, text, shadow || IsCloseGlyph ? bounds : ClientRectangle);
        }

        void PaintVersionLink(Graphics graphics)
        {
            bool focus = Focused && ShowFocusCues;
            bool over = Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));
            var text = focus || over ? Accent : SecondaryInk;
            if (!Enabled) text = ThemedColor(0x657285, 0x9AA8BA);
            var area = new Rectangle(1, 0, Width - VersionDotSpace - 1, Height);
            if (SystemInformation.HighContrast)
                TextRenderer.DrawText(graphics, Text, Font, area, Enabled ? SystemColors.WindowText : SystemColors.GrayText,
                    TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            else DrawGlassText(graphics, Text, Font, text, area, StringAlignment.Near);
            if (focus) ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(ClientRectangle, -1, -4));
        }

        void PaintContent(Graphics graphics, Color text, Rectangle area)
        {
            if (IsCloseGlyph)
            {
                float x = area.Left + area.Width / 2f, y = area.Top + area.Height / 2f;
                float arm = Math.Min(area.Width, area.Height) / 8f;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(text, Math.Max(1f, arm * 0.31f)))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    graphics.DrawLine(pen, x - arm, y - arm, x + arm, y + arm);
                    graphics.DrawLine(pen, x - arm, y + arm, x + arm, y - arm);
                }
            }
            else if (Image == null)
            {
                if (UsesDesktopGlass(this)) DrawGlassText(graphics, Text, Font, text, area, StringAlignment.Center);
                else TextRenderer.DrawText(graphics, Text, Font, area, text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
            else
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                int iconSize = Math.Max(1, Math.Min(19, Math.Min(area.Width, area.Height) - 4));
                graphics.DrawImage(Image, new Rectangle(area.X + (area.Width - iconSize) / 2,
                    area.Y + (area.Height - iconSize) / 2, iconSize, iconSize));
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Invalidate(); }
    }

    static double EaseDialogTransition(double progress)
    {
        return progress * progress * (3 - 2 * progress);
    }

    class RoundedDialog : Form
    {
        const int CaptionHeight = 45, CornerRadius = 17, FrameInset = 3, BottomInset = CornerRadius;
        const int FadeInMs = 230, FadeOutMs = 135;
        public readonly Panel Body;
        public readonly bool ControlShadows;
        readonly Font titleFont;
        readonly int radius, captionHeight;
        readonly DialogFrames appearance;
        readonly System.Diagnostics.Stopwatch fadeClock = new System.Diagnostics.Stopwatch();
        FrostedBackdrop backdrop, glassBackdrop;
        RoundedDialog previousDialog;
        double appearanceProgress, uncoveredFraction = 1;
        GlassShadow shadow;
        Size shadowSize;
        Bitmap surface;
        FrostedBackdrop surfaceBackdrop;
        Point surfaceOffset;
        WindowTheme surfaceTheme;
        bool surfaceHighContrast, surfaceNested;

        public RoundedDialog(string title, Font font, Size bodySize, bool spacious = false, bool showClose = true)
        {
            ControlShadows = spacious;
            captionHeight = spacious ? 62 : CaptionHeight;
            radius = spacious ? 24 : CornerRadius;
            Text = title;
            Font = font;
            BackColor = SurfaceColor;
            ForeColor = Ink;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            ResizeRedraw = true;
            appearance = new DialogFrames(AdvanceAppearance);
            SetBodySize(bodySize);
            Body = new Panel { BackColor = Color.Transparent,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            Body.SetBounds(FrameInset, captionHeight, ClientSize.Width - 2 * FrameInset, bodySize.Height);
            titleFont = spacious ? new Font(font.FontFamily, font.SizeInPoints + 4, FontStyle.Bold) : new Font(font, FontStyle.Bold);
            int titleLeft = spacious ? 31 : 18;
            var titleLabel = new Label { Text = title, ForeColor = Ink, Font = titleFont, BackColor = Color.Transparent,
                TextAlign = ContentAlignment.MiddleLeft, Location = new Point(titleLeft, FrameInset),
                Size = new Size(ClientSize.Width - titleLeft - (spacious ? 74 : 54), captionHeight - FrameInset),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            titleLabel.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                ReleaseCapture();
                SendMessage(Handle, 0x00A1, new IntPtr(2), IntPtr.Zero);
            };
            var close = new SoftButton { Text = "×", AccessibleName = "关闭弹窗", TabStop = false,
                Location = spacious ? new Point(ClientSize.Width - 62, 12) : new Point(ClientSize.Width - 44, 8),
                Size = spacious ? new Size(42, 40) : new Size(30, 28), Radius = spacious ? 12 : 9,
                Anchor = AnchorStyles.Top | AnchorStyles.Right, DialogResult = DialogResult.Cancel };
            Controls.AddRange(new Control[] { Body, titleLabel, close });
            close.Visible = showClose;
        }

        public void SetBodySize(Size size)
        {
            ClientSize = new Size(size.Width, size.Height + captionHeight + BottomInset);
        }

        void PrepareAppearance(IWin32Window owner)
        {
            var parent = owner as Form;
            previousDialog = parent as RoundedDialog;
            if (previousDialog == null)
                glassBackdrop = backdrop = FrostedBackdrop.Cover(parent, deferFade: true);
            else
                glassBackdrop = previousDialog.glassBackdrop;
            // 即使上一个弹窗被拖动，也让各层弹窗以同一工作区为基准显示。
            var workspace = glassBackdrop == null ? parent : glassBackdrop.Parent as Form;
            Rectangle workArea = (workspace == null ? Screen.FromPoint(Cursor.Position) : Screen.FromControl(workspace)).WorkingArea;
            Rectangle reference = workspace != null && workspace.Visible ? workspace.Bounds : workArea;
            Point position = new Point(reference.Left + (reference.Width - Width) / 2,
                reference.Top + (reference.Height - Height) / 2);
            ApplyAppearanceOpacity(0);
            Location = new Point(
                Math.Max(workArea.Left, Math.Min(position.X, workArea.Right - Width)),
                Math.Max(workArea.Top, Math.Min(position.Y, workArea.Bottom - Height)));
        }

        void AdvanceAppearance()
        {
            if (!fadeClock.IsRunning)
            {
                if (backdrop != null) backdrop.BeginFadeIn();
                fadeClock.Restart();
            }
            double progress = Math.Min(1.0, fadeClock.Elapsed.TotalMilliseconds / FadeInMs);
            ApplyAppearanceOpacity(EaseDialogTransition(progress));
            if (progress >= 1) appearance.Stop();
        }

        public new DialogResult ShowDialog(IWin32Window owner)
        {
            try
            {
                PrepareAppearance(owner);
                return base.ShowDialog(owner);
            }
            finally
            {
                RemoveBackdrop(true);
            }
        }

        void RemoveBackdrop(bool animate = false)
        {
            if (previousDialog != null)
            {
                previousDialog.SetChildPresence(0);
                previousDialog = null;
            }
            var cover = backdrop;
            backdrop = null;
            glassBackdrop = null;
            if (cover == null) return;
            if (animate) cover.Reveal();
            else cover.Dispose();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            if (Visible)
            {
                // 等待挂起的重绘完成后，由界面计时器的第一次回调同时启动两段渐变。
                PrepareShadow();
                fadeClock.Reset();
                appearance.Start();
            }
            else
            {
                appearance.Stop();
                if (shadow != null) shadow.Hide();
                RemoveBackdrop(true);
            }
            base.OnVisibleChanged(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (!e.Cancel && (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.None))
            {
                FadeOut();
                RemoveBackdrop(true);
            }
        }

        void FadeOut()
        {
            appearance.Stop();
            if (!Visible || appearanceProgress == 0) return;
            // 保留弹窗和遮罩，直到淡出的最后一帧。
            double initial = appearanceProgress;
            fadeClock.Restart();
            while (fadeClock.ElapsedMilliseconds < FadeOutMs)
            {
                double progress = Math.Min(1.0, fadeClock.Elapsed.TotalMilliseconds / FadeOutMs);
                ApplyAppearanceOpacity(initial * (1.0 - EaseDialogTransition(progress)));
                DialogFrames.Present();
            }
            ApplyAppearanceOpacity(0);
        }

        void ApplyAppearanceOpacity(double progress)
        {
            appearanceProgress = progress;
            if (previousDialog != null) previousDialog.SetChildPresence(progress);
            RefreshOpacity();
        }

        public void SetChildPresence(double progress)
        {
            // 窗口和阴影淡出期间保留原模态窗口的所有者及编辑中的内容。
            uncoveredFraction = 1 - Math.Min(1, progress * 2);
            if (!IsDisposed && !Disposing && IsHandleCreated) RefreshOpacity();
        }

        void RefreshOpacity()
        {
            double front = previousDialog == null ? appearanceProgress : Math.Max(0, (appearanceProgress - 0.25) / 0.75);
            Opacity = front * uncoveredFraction;
            UpdateShadow();
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (glassBackdrop != null) Invalidate(true);
            UpdateShadow();
        }

        void PrepareShadow()
        {
            if (!IsHandleCreated || SystemInformation.HighContrast || Width < 5 || Height < 5 || shadowSize == Size) return;
            if (shadow != null) shadow.Dispose();
            shadowSize = Size;
            shadow = GlassShadow.Create(Handle, shadowSize, radius, color: ThemedColor(0x3D4B62, 0x02060C));
        }

        void UpdateShadow()
        {
            if (!Visible || WindowState == FormWindowState.Minimized || Opacity <= 0)
            {
                if (shadow != null) shadow.Hide();
                return;
            }
            PrepareShadow();
            if (shadow != null) shadow.ShowAt(Location, Opacity);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (shadow != null) { shadow.Dispose(); shadow = null; }
            shadowSize = Size.Empty;
            base.OnHandleDestroyed(e);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (Width >= 4 && Height >= 4)
                using (var shape = RoundedPath(ClientRectangle, radius)) Region = new Region(shape);
            UpdateShadow();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (ClientSize.Width < 4 || ClientSize.Height < 4) return;
            bool contrast = SystemInformation.HighContrast;
            bool nested = previousDialog != null;
            Point offset = glassBackdrop == null ? Point.Empty : glassBackdrop.PointToClient(Location);
            // 透明标签和输入框分别绘制同一背景的对应部分。
            if (surface == null || surface.Size != ClientSize || surfaceBackdrop != glassBackdrop ||
                offset != surfaceOffset || surfaceTheme != selectedWindowTheme || surfaceHighContrast != contrast || surfaceNested != nested)
            {
                if (surface != null) surface.Dispose();
                surface = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(surface))
                {
                    PaintGlassBase(g, ClientRectangle);
                    if (glassBackdrop != null && !contrast) glassBackdrop.DrawThrough(g, new Rectangle(Location, ClientSize));
                    int tint = nested ? 182 : glassBackdrop == null ? 160 : 88;
                    PaintGlassTint(g, ClientRectangle, tint);
                    if (nested && !contrast)
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        PaintGlassEdge(g, ClientRectangle, radius);
                    }
                }
                surfaceBackdrop = glassBackdrop;
                surfaceOffset = offset;
                surfaceTheme = selectedWindowTheme;
                surfaceHighContrast = contrast;
                surfaceNested = nested;
            }
            e.Graphics.DrawImageUnscaled(surface, Point.Empty);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                RemoveBackdrop();
                appearance.Stop();
                if (shadow != null) { shadow.Dispose(); shadow = null; }
                if (surface != null) { surface.Dispose(); surface = null; }
                surfaceBackdrop = null;
            }
            base.Dispose(disposing);
            if (disposing)
            {
                appearance.Dispose();
                if (titleFont != null) titleFont.Dispose();
            }
        }

        [DllImport("user32.dll")]
        static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr parameter, IntPtr data);
    }

    sealed class FrostedBackdrop : Control
    {
        const int BlurInMs = 190, BlurOutMs = 140;
        const int ExtendedStyle = -20, Layered = 0x80000, Alpha = 2;
        readonly Bitmap snapshot;
        readonly Rectangle snapshotClient;
        readonly Bitmap blur;
        readonly ImageAttributes blurEffects = new ImageAttributes();
        readonly ColorMatrix blend = new ColorMatrix();
        readonly DialogFrames transition;
        readonly System.Diagnostics.Stopwatch transitionTime = new System.Diagnostics.Stopwatch();
        readonly Mapper mapper;
        double opacity, fromOpacity, toOpacity;
        int duration;
        bool layered;

        FrostedBackdrop(Form owner, Bitmap snapshot, Rectangle snapshotClient, Bitmap blur)
        {
            this.snapshot = snapshot;
            this.snapshotClient = snapshotClient;
            this.blur = blur;
            mapper = owner as Mapper;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Bounds = owner.ClientRectangle;
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            TabStop = false;
            AccessibleRole = AccessibleRole.Pane;
            AccessibleName = "弹窗背景";
            blurEffects.SetWrapMode(WrapMode.TileFlipXY);
            transition = new DialogFrames(AdvanceTransition);
            if (mapper != null) mapper.ChangeBackdrop(1);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var options = base.CreateParams;
                options.ExStyle |= Layered;
                return options;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            layered = SetLayeredWindowAttributes(Handle, 0, NativeAlpha(), Alpha);
            if (!layered) SetWindowLong(Handle, ExtendedStyle, GetWindowLong(Handle, ExtendedStyle) & ~Layered);
        }

        byte NativeAlpha() { return (byte)Math.Max(1, Math.Round(255 * opacity)); }

        public void DrawThrough(Graphics graphics, Rectangle dialogScreen)
        {
            if (IsDisposed || Parent == null || ClientSize.Width < 1 || ClientSize.Height < 1) return;
            var ownerScreen = new Rectangle(PointToScreen(Point.Empty), ClientSize);
            var visible = Rectangle.Intersect(ownerScreen, dialogScreen);
            if (visible.IsEmpty) return;
            var source = new RectangleF((visible.X - ownerScreen.X) * blur.Width / (float)ownerScreen.Width,
                (visible.Y - ownerScreen.Y) * blur.Height / (float)ownerScreen.Height,
                visible.Width * blur.Width / (float)ownerScreen.Width, visible.Height * blur.Height / (float)ownerScreen.Height);
            var destination = new RectangleF(visible.X - dialogScreen.X, visible.Y - dialogScreen.Y, visible.Width, visible.Height);
            graphics.DrawImage(blur, destination, source, GraphicsUnit.Pixel);
        }

        public static FrostedBackdrop Cover(Form owner, bool deferFade = false)
        {
            if (owner == null || !owner.Visible || owner.ClientSize.Width < 2 || owner.ClientSize.Height < 2) return null;
            foreach (Control child in owner.Controls)
            {
                var previous = child as FrostedBackdrop;
                if (previous == null || previous.toOpacity != 0 || previous.IsDisposed) continue;
                previous.transition.Stop();
                previous.toOpacity = 1;
                if (!deferFade) previous.BeginFadeIn();
                previous.BringToFront();
                return previous;
            }
            Bitmap snapshot = null;
            Bitmap blur = null;
            Rectangle client = Rectangle.Empty;
            bool captured = false;
            try
            {
                var screenClient = new Rectangle(owner.PointToScreen(Point.Empty), owner.ClientSize);
                bool onScreen = GetForegroundWindow() == owner.Handle && SystemInformation.VirtualScreen.Contains(screenClient);
                snapshot = new Bitmap(onScreen ? owner.ClientSize.Width : owner.Width,
                    onScreen ? owner.ClientSize.Height : owner.Height, PixelFormat.Format32bppRgb);
                if (onScreen)
                {
                    using (var graphics = Graphics.FromImage(snapshot))
                        graphics.CopyFromScreen(screenClient.Location, Point.Empty, screenClient.Size);
                    client = new Rectangle(Point.Empty, snapshot.Size);
                }
                else
                {
                    owner.DrawToBitmap(snapshot, new Rectangle(Point.Empty, snapshot.Size));
                    client = new Rectangle(screenClient.Location - (Size)owner.Location, owner.ClientSize);
                }
                using (var downsample = new Bitmap(Math.Max(1, client.Width / 18), Math.Max(1, client.Height / 18), PixelFormat.Format32bppRgb))
                {
                    using (var graphics = Graphics.FromImage(downsample))
                    using (var edge = new ImageAttributes())
                    {
                        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        edge.SetWrapMode(WrapMode.TileFlipXY);
                        graphics.DrawImage(snapshot, new Rectangle(Point.Empty, downsample.Size),
                            client.X, client.Y, client.Width, client.Height, GraphicsUnit.Pixel, edge);
                    }
                    blur = new Bitmap(client.Width, client.Height, PixelFormat.Format32bppRgb);
                    using (var graphics = Graphics.FromImage(blur))
                    using (var edge = new ImageAttributes())
                    using (var tint = new SolidBrush(Color.FromArgb(154, WindowColor)))
                    {
                        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        edge.SetWrapMode(WrapMode.TileFlipXY);
                        var bounds = new Rectangle(Point.Empty, blur.Size);
                        graphics.DrawImage(downsample, bounds, 0, 0, downsample.Width, downsample.Height, GraphicsUnit.Pixel, edge);
                        graphics.FillRectangle(tint, bounds);
                    }
                }
                captured = true;
            }
            catch (ExternalException) { return null; }
            catch (ArgumentException) { return null; }
            finally
            {
                if (!captured)
                {
                    if (snapshot != null) snapshot.Dispose();
                    if (blur != null) blur.Dispose();
                }
            }
            var cover = new FrostedBackdrop(owner, snapshot, client, blur);
            owner.Controls.Add(cover);
            cover.BringToFront();
            cover.Update();
            cover.toOpacity = 1;
            if (!deferFade) cover.BeginFadeIn();
            return cover;
        }

        public void BeginFadeIn() { FadeTo(1, BlurInMs); }

        public void Reveal()
        {
            if (IsDisposed || toOpacity == 0) return;
            if (opacity > 0) FadeTo(0, BlurOutMs);
            else Dispose();
        }

        void FadeTo(double destination, int milliseconds)
        {
            fromOpacity = opacity;
            toOpacity = destination;
            duration = milliseconds;
            transitionTime.Restart();
            transition.Start();
        }

        void AdvanceTransition()
        {
            double progress = Math.Min(1.0, transitionTime.Elapsed.TotalMilliseconds / duration);
            double eased = EaseDialogTransition(progress);
            opacity = fromOpacity + (toOpacity - fromOpacity) * eased;
            if (progress >= 1)
            {
                transition.Stop();
                if (toOpacity == 0) { Dispose(); return; }
            }
            if (layered) SetLayeredWindowAttributes(Handle, 0, NativeAlpha(), Alpha);
            else Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (layered)
            {
                if (blur.Size == ClientSize) e.Graphics.DrawImageUnscaled(blur, Point.Empty);
                else e.Graphics.DrawImage(blur, ClientRectangle);
                return;
            }
            if (opacity < 1)
            {
                if (snapshotClient.Size == ClientSize)
                    e.Graphics.DrawImageUnscaled(snapshot, -snapshotClient.X, -snapshotClient.Y);
                else e.Graphics.DrawImage(snapshot, ClientRectangle, snapshotClient, GraphicsUnit.Pixel);
            }
            if (opacity == 0) return;
            blend.Matrix33 = (float)opacity;
            blurEffects.SetColorMatrix(blend);
            e.Graphics.DrawImage(blur, ClientRectangle, 0, 0, blur.Width, blur.Height, GraphicsUnit.Pixel, blurEffects);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                if (mapper != null) mapper.ChangeBackdrop(-1);
                transition.Dispose();
                blurEffects.Dispose();
                snapshot.Dispose();
                blur.Dispose();
            }
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")]
        static extern bool SetLayeredWindowAttributes(IntPtr window, uint color, byte alpha, uint flags);
    }

    sealed class NativeFileFade : NativeWindow, IDisposable
    {
        const int FadeInMs = 240, FadeOutMs = 135;
        const byte InitialAlpha = 12;
        const int CbtHook = 5, Activating = 5;
        const int ExtendedStyle = -20, Layered = 0x80000, Alpha = 2;
        const int WindowPositionChanging = 0x46, Closing = 0x10, HideWindow = 0x80, OwnerWindow = 4;
        readonly IntPtr owner;
        readonly RoundedDialog previousDialog;
        readonly Timer start = new Timer { Interval = 15 };
        readonly DialogFrames timer;
        readonly System.Diagnostics.Stopwatch animation = new System.Diagnostics.Stopwatch();
        readonly HookProcedure activate;
        readonly IntPtr activationHook;
        bool layered, fadingOut;
        byte currentAlpha = 255;

        [StructLayout(LayoutKind.Sequential)]
        struct WindowPosition { public IntPtr Window, InsertAfter; public int X, Y, Width, Height, Flags; }

        public NativeFileFade(Form owner)
        {
            this.owner = owner.Handle;
            previousDialog = owner as RoundedDialog;
            timer = new DialogFrames(Animate);
            activate = BeforeActivation;
            activationHook = SetWindowsHookEx(CbtHook, activate, IntPtr.Zero, GetCurrentThreadId());
            start.Tick += StartAnimation;
            start.Start();
        }

        IntPtr BeforeActivation(int code, IntPtr window, IntPtr data)
        {
            IntPtr result = CallNextHookEx(activationHook, code, window, data);
            if (result == IntPtr.Zero && code == Activating && Handle == IntPtr.Zero) BeginFade(window);
            return result;
        }

        bool BeginFade(IntPtr window)
        {
            if (window == IntPtr.Zero || GetWindow(window, OwnerWindow) != owner) return false;
            AssignHandle(window);
            if (!StartLayering(InitialAlpha))
            {
                if (previousDialog != null) previousDialog.SetChildPresence(1);
                start.Stop();
                return false;
            }
            return true;
        }

        void StartAnimation(object sender, EventArgs e)
        {
            if (Handle == IntPtr.Zero && !BeginFade(GetActiveWindow())) return;
            // 等待原生模态消息循环开始正常派发计时器消息后再启动。
            start.Stop();
            animation.Restart();
            timer.Start();
        }

        void Animate()
        {
            if (Handle == IntPtr.Zero) { timer.Stop(); return; }
            double progress = Math.Min(1.0, animation.Elapsed.TotalMilliseconds / FadeInMs);
            SetAlpha((byte)(InitialAlpha + (255 - InitialAlpha) * EaseDialogTransition(progress)));
            if (progress >= 1)
            {
                timer.Stop();
                EndLayering();
            }
        }

        bool StartLayering(byte opacity)
        {
            int style = GetWindowLong(Handle, ExtendedStyle);
            if (!layered && (style & Layered) != 0) return false;
            SetWindowLong(Handle, ExtendedStyle, style | Layered);
            layered = true;
            if (SetAlpha(opacity)) return true;
            EndLayering();
            return false;
        }

        bool SetAlpha(byte opacity)
        {
            if (!SetLayeredWindowAttributes(Handle, 0, opacity, Alpha)) return false;
            currentAlpha = opacity;
            if (previousDialog != null) previousDialog.SetChildPresence(opacity / 255.0);
            return true;
        }

        void EndLayering()
        {
            if (!layered) return;
            layered = false;
            if (Handle == IntPtr.Zero) return;
            int style = GetWindowLong(Handle, ExtendedStyle);
            SetWindowLong(Handle, ExtendedStyle, style & ~Layered);
        }

        protected override void WndProc(ref Message message)
        {
            bool hiding = message.Msg == WindowPositionChanging && message.LParam != IntPtr.Zero &&
                (((WindowPosition)Marshal.PtrToStructure(message.LParam, typeof(WindowPosition))).Flags & HideWindow) != 0;
            if (!fadingOut && (message.Msg == Closing || hiding))
            {
                fadingOut = true;
                start.Stop();
                timer.Stop();
                byte initial = layered ? currentAlpha : (byte)255;
                if (StartLayering(initial))
                {
                    animation.Restart();
                    while (animation.ElapsedMilliseconds < FadeOutMs)
                    {
                        double progress = Math.Min(1.0, animation.Elapsed.TotalMilliseconds / FadeOutMs);
                        SetAlpha((byte)Math.Max(1, initial * (1.0 - EaseDialogTransition(progress))));
                        DialogFrames.Present();
                    }
                }
            }
            base.WndProc(ref message);
            if (fadingOut && Handle != IntPtr.Zero && (message.Msg == Closing || hiding)) EndLayering();
        }

        public void Dispose()
        {
            if (activationHook != IntPtr.Zero) UnhookWindowsHookEx(activationHook);
            start.Dispose();
            timer.Dispose();
            EndLayering();
            if (Handle != IntPtr.Zero) ReleaseHandle();
            if (previousDialog != null) previousDialog.SetChildPresence(0);
        }

        delegate IntPtr HookProcedure(int code, IntPtr parameter, IntPtr data);

        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
        static extern IntPtr SetWindowsHookEx(int kind, HookProcedure procedure, IntPtr module, uint thread);
        [DllImport("user32.dll")]
        static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr parameter, IntPtr data);
        [DllImport("user32.dll")]
        static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")]
        static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")]
        static extern bool SetLayeredWindowAttributes(IntPtr window, uint color, byte alpha, uint flags);
    }

    static void PaintField(Graphics graphics, Rectangle face, Color border, Color background)
    {
        if (face.Width < 2 || face.Height < 2) return;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = RoundedPath(face, 8))
        using (var fill = new SolidBrush(background))
        using (var line = new Pen(border))
        {
            graphics.FillPath(fill, path);
            graphics.DrawPath(line, path);
        }
    }

    sealed class NumericField : UserControl
    {
        readonly TextBox input = new TextBox { BorderStyle = BorderStyle.None, ImeMode = ImeMode.Disable };
        readonly ToolTip errorTip = new ToolTip();
        readonly int minimum, maximum;
        string accepted;

        public NumericField(int? value, int minimum, int maximum)
        {
            this.minimum = minimum;
            this.maximum = maximum;
            Value = value.GetValueOrDefault();
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            TabStop = false;
            Height = 28;
            input.BackColor = GlassField;
            input.ForeColor = Ink;
            input.Text = accepted = value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
            input.MaxLength = 12;
            input.KeyPress += delegate(object sender, KeyPressEventArgs e)
            {
                e.Handled = !char.IsControl(e.KeyChar) && (e.KeyChar < '0' || e.KeyChar > '9');
            };
            input.TextChanged += UpdateValue;
            input.GotFocus += delegate { Invalidate(); };
            input.LostFocus += delegate { Invalidate(); };
            Controls.Add(input);
        }

        public int Value { get; private set; }

        public void SetValue(int number) { input.Text = number.ToString(CultureInfo.InvariantCulture); }

        public Rectangle FieldFace
        {
            get
            {
                var face = new Rectangle(0, 0, Width - 1, Height - 1);
                return Width > 12 && Height > 12 && UsesControlShadows(this) ? ReserveControlShadow(face) : face;
            }
        }

        bool TryValue(out int number)
        {
            return int.TryParse(input.Text, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
                number >= minimum && number <= maximum;
        }

        void UpdateValue(object sender, EventArgs e)
        {
            if (input.Text.Any(c => c < '0' || c > '9'))
            {
                int position = Math.Min(input.SelectionStart, accepted.Length);
                input.Text = accepted;
                input.SelectionStart = position;
                return;
            }
            accepted = input.Text;
            int number;
            if (TryValue(out number))
            {
                errorTip.Hide(this);
                Value = number;
            }
            Invalidate();
        }

        public bool ValidateInput()
        {
            int number;
            if (TryValue(out number)) return true;
            input.Focus();
            input.SelectAll();
            errorTip.Show(string.Format(CultureInfo.InvariantCulture, "请输入 {0} 到 {1} 之间的数字。", minimum, maximum),
                this, 4, Height, 3500);
            return false;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            var face = FieldFace;
            bool inDialog = FindForm() is RoundedDialog;
            input.BackColor = inDialog ? DialogFieldColor : GlassField;
            input.ForeColor = inDialog && SystemInformation.HighContrast ? SystemColors.WindowText : Ink;
            input.SetBounds(face.Left + 9, face.Top + Math.Max(2, (face.Height + 1 - input.PreferredHeight) / 2),
                Math.Max(1, face.Width + 1 - 18), input.PreferredHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int number;
            bool validOrBlank = input.TextLength == 0 || TryValue(out number);
            var face = FieldFace;
            if (face.Left > 0)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                PaintControlShadow(e.Graphics, face, 8, 0.72);
            }
            bool inDialog = FindForm() is RoundedDialog;
            Color edge = inDialog ? DialogFieldBorder : BorderColor;
            PaintField(e.Graphics, face, validOrBlank ? input.Focused ? Accent : edge : InvalidInput, input.BackColor);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible && !Disposing) errorTip.Hide(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) errorTip.Dispose();
            base.Dispose(disposing);
        }
    }

    sealed partial class SoftComboBox : GlassButton
    {
        const int MenuSideInset = 9, MenuEndMargin = 9, MenuItemSpacing = 4, MenuRadius = 15;
        readonly ContextMenuStrip menu = new ContextMenuStrip
        {
            BackColor = SurfaceColor, ShowImageMargin = false, ShowCheckMargin = false, DropShadowEnabled = false,
            Renderer = new DropdownRenderer()
        };
        public readonly List<string> Items = new List<string>();
        int selectedIndex = -1;
        ToolbarHover toolbarHover;
        GlassShadow menuShadow;

        public void EnableToolbarHover() { if (toolbarHover == null) toolbarHover = new ToolbarHover(this); }

        public SoftComboBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor |
                ControlStyles.Opaque, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Height = 29;
            BackColor = Color.Transparent;
            ForeColor = Ink;
            Cursor = Cursors.Hand;
            menu.SizeChanged += delegate
            {
                if (menu.Width < 3 || menu.Height < 3) return;
                using (var shape = RoundedPath(menu.ClientRectangle, MenuRadius)) menu.Region = new Region(shape);
            };
            menu.Opened += delegate
            {
                if (!SystemInformation.HighContrast)
                    menuShadow = GlassShadow.Create(menu.Handle, menu.Size, MenuRadius, 0.58, ThemedColor(0x3D4B62, 0x02060C));
                ShowMenuShadow();
                Invalidate();
            };
            menu.LocationChanged += delegate { ShowMenuShadow(); };
            menu.Closed += delegate { ClearMenuShadow(); Invalidate(); };
        }

        void ShowMenuShadow()
        {
            if (menuShadow != null && menu.Visible) menuShadow.ShowAt(menu.Location, 1);
        }

        void ClearMenuShadow()
        {
            if (menuShadow != null) menuShadow.Dispose();
            menuShadow = null;
        }

        public event EventHandler SelectedIndexChanged;

        public int SelectedIndex
        {
            get { return selectedIndex; }
            set
            {
                if (value == selectedIndex) return;
                if (value < -1 || value >= Items.Count) throw new ArgumentOutOfRangeException("value");
                selectedIndex = value;
                Text = value < 0 ? string.Empty : Items[value];
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        public string SelectedItem
        {
            get { return SelectedIndex < 0 ? null : Items[SelectedIndex]; }
            set { SelectedIndex = Items.IndexOf(value); }
        }

        public void ClearItems()
        {
            SelectedIndex = -1;
            Items.Clear();
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (menu.Visible) menu.Close();
            else ShowMenu();
        }

        void ShowMenu()
        {
            if (Items.Count == 0 || !Enabled) return;
            while (menu.Items.Count != 0)
            {
                var old = menu.Items[0];
                menu.Items.RemoveAt(0);
                old.Dispose();
            }
            menu.Font = Font;
            menu.BackColor = SurfaceColor;
            int width = Math.Max(Width, 160);
            foreach (var choice in Items)
                width = Math.Max(width, TextRenderer.MeasureText(choice, Font).Width + 2 * MenuSideInset + 62);
            // WinForms 默认只按文字宽度计算下拉框大小，需要额外预留对勾的宽度。
            menu.MinimumSize = new Size(width, 0);
            for (int i = 0; i < Items.Count; i++)
            {
                int index = i;
                var item = new ToolStripMenuItem(Items[i])
                {
                    Checked = i == SelectedIndex, AutoSize = false,
                    Size = new Size(width - 2 * MenuSideInset, Math.Max(39, Font.Height + 18)),
                    Margin = new Padding(MenuSideInset, i == 0 ? MenuEndMargin : 0,
                        MenuSideInset, i == Items.Count - 1 ? MenuEndMargin : MenuItemSpacing)
                };
                item.Click += delegate { SelectedIndex = index; };
                menu.Items.Add(item);
            }
            menu.Show(this, new Point(Width - width, Height + 7));
            if (SelectedIndex >= 0) menu.Items[SelectedIndex].Select();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            var key = keyData & Keys.KeyCode;
            return key == Keys.Up || key == Keys.Down || key == Keys.Home || key == Keys.End || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F4 || (e.Alt && e.KeyCode == Keys.Down))
            {
                ShowMenu();
                e.Handled = true;
                return;
            }
            if (Items.Count > 0)
            {
                int next = SelectedIndex;
                switch (e.KeyCode)
                {
                    case Keys.Up: next = Math.Max(0, SelectedIndex - 1); break;
                    case Keys.Down: next = Math.Min(Items.Count - 1, SelectedIndex + 1); break;
                    case Keys.Home: next = 0; break;
                    case Keys.End: next = Items.Count - 1; break;
                }
                if (next != SelectedIndex) { SelectedIndex = next; e.Handled = true; }
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintBacking(e);
            var face = ClientRectangle;
            bool inDialog = FindForm() is RoundedDialog;
            Color edge = Focused && Enabled ? Accent : inDialog ? DialogFieldBorder : BorderColor;
            Color text = inDialog && SystemInformation.HighContrast
                ? Enabled ? SystemColors.WindowText : SystemColors.GrayText : Enabled ? Ink : SecondaryInk;
            bool lifted = toolbarHover != null && Width > 12 && Height > 12;
            if (lifted)
                face = toolbarHover.Paint(e.Graphics, Color.FromArgb(218, GlassField), edge, 11,
                    Enabled && Capture && MouseButtons == MouseButtons.Left, dropdown: true);
            else
            {
                var outline = new Rectangle(0, 0, Width - 1, Height - 1);
                if (Width > 16 && Height > 16 && !SystemInformation.HighContrast)
                {
                    outline = ReserveControlShadow(outline, 4);
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    PaintControlShadow(e.Graphics, outline, 8, Enabled ? 0.72 : 0.36, 4);
                    face = new Rectangle(outline.X, outline.Y, outline.Width + 1, outline.Height + 1);
                }
                PaintField(e.Graphics, outline, edge, inDialog ? DialogFieldColor : GlassField);
            }
            DrawDropdownText(e.Graphics, Text, Font, text, face, lifted ? 8 : 11, lifted ? 21 : 27,
                UsesDesktopGlass(this));
            var center = new Point(face.Right - (lifted ? 12 : 14), face.Top + face.Height / 2);
            int tip = menu.Visible ? -2 : 2;
            using (var line = new Pen(inDialog ? text : Enabled ? SecondaryInk : BorderColor, 1.5f))
            {
                line.StartCap = line.EndCap = LineCap.Round;
                line.LineJoin = LineJoin.Round;
                e.Graphics.DrawLines(line, new[] { new Point(center.X - 4, center.Y - tip),
                    new Point(center.X, center.Y + tip), new Point(center.X + 4, center.Y - tip) });
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ClearMenuShadow();
                menu.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    static void DrawDropdownText(Graphics graphics, string text, Font font, Color color, Size size, int left, int right)
    {
        DrawDropdownText(graphics, text, font, color, new Rectangle(Point.Empty, size), left, right);
    }

    static void DrawDropdownText(Graphics graphics, string text, Font font, Color color, Rectangle area, int left, int right,
        bool useAlpha = false)
    {
        var bounds = new Rectangle(area.Left + left, area.Top + 1,
            Math.Max(0, area.Width - left - right), Math.Max(0, area.Height - 2));
        if (useAlpha) DrawGlassText(graphics, text, font, color, bounds);
        else TextRenderer.DrawText(graphics, text, font, bounds, color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }

    sealed class DropdownRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            PaintGlassBase(e.Graphics, e.ToolStrip.ClientRectangle);
            PaintGlassTint(e.Graphics, e.ToolStrip.ClientRectangle, 222);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            PaintGlassEdge(e.Graphics, e.ToolStrip.ClientRectangle, 15);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var item = (ToolStripMenuItem)e.Item;
            PaintChoice(e.Graphics, item.Size, item.Selected, item.Checked);
        }

        public static void PaintChoice(Graphics graphics, Size size, bool selected, bool active)
        {
            if (!selected && !active) return;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var face = RoundedPath(new Rectangle(0, 0, size.Width - 1, size.Height - 1), 10))
            using (var fill = new SolidBrush(active ? ThemedColor(0xE0EDFF, 0x344C69) : ThemedColor(0xEDF2F9, 0x343E50)))
                graphics.FillPath(fill, face);
            if (!active) return;
            int x = size.Width - 21, y = size.Height / 2;
            using (var indicator = new SolidBrush(ThemedColor(0xD3E5FE, 0x456282)))
                graphics.FillEllipse(indicator, x - 11, y - 11, 22, 22);
            using (var check = new Pen(Accent, 1.9f))
            {
                check.StartCap = check.EndCap = LineCap.Round;
                check.LineJoin = LineJoin.Round;
                graphics.DrawLines(check, new[] { new Point(x - 4, y), new Point(x - 1, y + 3), new Point(x + 5, y - 3) });
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var item = (ToolStripMenuItem)e.Item;
            DrawDropdownText(e.Graphics, e.Text, e.TextFont, item.Checked ? Accent : Ink, item.Size, 14, 46);
        }
    }

    sealed class ConnectionBadge : Label
    {
        public bool Connected;

        protected override void OnPaint(PaintEventArgs e)
        {
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var green = ThemedColor(0x17744A, 0x86DEB1);
            using (var path = RoundedPath(bounds, 14))
            using (var fill = new SolidBrush(Connected ? ThemedColor(0xE7F7EE, 0x244538) : ThemedColor(0xF0F2F6, 0x303947)))
            using (var dot = new SolidBrush(Connected ? green : SecondaryInk))
            {
                e.Graphics.FillPath(fill, path);
                e.Graphics.FillEllipse(dot, 13, (Height - 7) / 2, 7, 7);
            }
            DrawGlassText(e.Graphics, Text, Font, Connected ? green : SecondaryInk, new Rectangle(28, 0, Width - 35, Height));
        }
    }

    static Bitmap LoadIcon(string resource)
    {
        using (var stream = typeof(Mapper).Assembly.GetManifestResourceStream(resource))
        {
            if (stream == null) return null;
            using (var image = Image.FromStream(stream))
                return new Bitmap(image);
        }
    }

    sealed class PreviewPanel : Panel
    {
        Bitmap screenshot;
        Bitmap scaledScreenshot;
        Size mirrorDevice, mirrorOutput;

        public PreviewPanel() { DoubleBuffered = true; }

        // 多次移动可能先于同一条 WM_PAINT 到达。只擦除上一帧的位置，绘制最新位置。
        Rectangle pendingDragTarget;
        long pendingDragSince;
        // 只限制积压等待，不降低系统正常绘制的频率。
        static readonly long DragPaintBudget = System.Diagnostics.Stopwatch.Frequency / 200;

        public void InvalidateDrag(Rectangle before, Rectangle after)
        {
            var client = ClientRectangle;
            var target = Rectangle.Intersect(client, Rectangle.Inflate(after, 4, 4));
            if (pendingDragTarget.IsEmpty)
            {
                var old = Rectangle.Intersect(client, Rectangle.Inflate(before, 4, 4));
                if (old.IsEmpty && target.IsEmpty) return;
                pendingDragSince = System.Diagnostics.Stopwatch.GetTimestamp();
                pendingDragTarget = target;
                Invalidate(old.IsEmpty ? target : old);
            }
            else
            {
                pendingDragTarget = target;
                // 连续输入时绘制消息可能一直排在后面。只在积压时主动刷新这个控件。
                if (System.Diagnostics.Stopwatch.GetTimestamp() - pendingDragSince >= DragPaintBudget)
                    Update();
            }
        }

        protected override void WndProc(ref Message message)
        {
            const int WmPaint = 0x000F;
            if (message.Msg == WmPaint && !pendingDragTarget.IsEmpty)
            {
                var target = pendingDragTarget;
                pendingDragTarget = Rectangle.Empty;
                Invalidate(target);
            }
            base.WndProc(ref message);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture && !pendingDragTarget.IsEmpty) Update();
            base.OnMouseCaptureChanged(e);
        }

        public bool HasScreenshot { get { return screenshot != null; } }
        public Size ScreenshotSize { get { return screenshot == null ? Size.Empty : screenshot.Size; } }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            WindowsInputFeedback.DisableVisuals(Handle);
        }

        public void SetScreenshot(Bitmap image)
        {
            if (screenshot != null) screenshot.Dispose();
            screenshot = image;
            if (scaledScreenshot != null) scaledScreenshot.Dispose();
            scaledScreenshot = null;
            Invalidate();
        }

        public void SetMirrorPreview(Size device, Size output)
        {
            if (mirrorDevice == device && mirrorOutput == output) return;
            mirrorDevice = device;
            mirrorOutput = output;
            if (scaledScreenshot != null) scaledScreenshot.Dispose();
            scaledScreenshot = null;
            Invalidate();
        }

        public void DrawScreenshot(Graphics graphics, Rectangle area)
        {
            if (screenshot == null) return;
            if (scaledScreenshot == null || scaledScreenshot.Size != area.Size)
            {
                if (scaledScreenshot != null) scaledScreenshot.Dispose();
                scaledScreenshot = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
                using (var painter = Graphics.FromImage(scaledScreenshot))
                using (var attributes = new ImageAttributes())
                {
                    painter.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    painter.CompositingMode = CompositingMode.SourceCopy;
                    attributes.SetWrapMode(WrapMode.TileFlipXY);
                    var src = new Rectangle(Point.Empty, screenshot.Size);
                    if (!mirrorOutput.IsEmpty && screenshot.Width >= 2 && screenshot.Height >= 2)
                    {
                        double aspect = screenshot.Width / (double)screenshot.Height;
                        double outputAspect = mirrorOutput.Width / (double)mirrorOutput.Height;
                        double deviceAspect = mirrorDevice.Width / (double)mirrorDevice.Height;
                        // 完整 HDMI 采集帧包含留边，设备原图截图没有这些留边。
                        if (Math.Abs(Math.Log(aspect / outputAspect)) < Math.Abs(Math.Log(aspect / deviceAspect)))
                            src = MirrorContent(mirrorDevice, screenshot.Size);
                    }
                    painter.DrawImage(screenshot, new Rectangle(Point.Empty, area.Size),
                        src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, attributes);
                }
            }
            graphics.DrawImage(scaledScreenshot, area, 0, 0, area.Width, area.Height, GraphicsUnit.Pixel);
        }

        public Color ScreenshotColorAt(Point point, Rectangle area)
        {
            if (scaledScreenshot == null || scaledScreenshot.Size != area.Size || !area.Contains(point)) return SurfaceColor;
            return scaledScreenshot.GetPixel(point.X - area.Left, point.Y - area.Top);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) SetScreenshot(null);
            base.Dispose(disposing);
        }
    }

    sealed class KeyReader : IMessageFilter
    {
        static KeyReader armedReader;
        readonly Form editor;
        readonly Action<string> onRead;
        readonly bool captureScroll;
        readonly bool preferRightAlt;
        int controlTime;
        bool waiting;
        string captured;

        public KeyReader(Form editor, Action<string> onRead, bool captureScroll = false, bool preferRightAlt = false)
        {
            this.editor = editor;
            this.onRead = onRead;
            this.captureScroll = captureScroll;
            this.preferRightAlt = preferRightAlt;
            editor.Disposed += delegate { Disarm(); };
        }

        public void Arm()
        {
            waiting = true;
            captured = null;
            armedReader = this;
            if (keyboardCapture != null) keyboardCapture.SetReader(editor.Handle);
        }

        void Disarm()
        {
            waiting = false;
            if (armedReader != this) return;
            armedReader = null;
            if (keyboardCapture != null) keyboardCapture.SetReader(IntPtr.Zero);
        }

        public static void CaptureWindowsKey(Keys key)
        {
            var reader = armedReader;
            if (reader == null || !reader.waiting || !reader.editor.Visible ||
                WindowsKeys.GetForegroundWindow() != reader.editor.Handle) return;
            reader.Disarm();
            reader.onRead(MappingKeyName(key));
        }

        public bool PreFilterMessage(ref Message message)
        {
            if ((!waiting && captured == null) || !editor.Visible) return false;
            if (ActiveForm != editor)
            {
                var target = Control.FromChildHandle(message.HWnd);
                if (target == null || target.FindForm() != editor) return false;
            }
            bool pressed, repeated;
            var name = ReadEditorInput(message, out pressed, out repeated);
            if (name == null) return false;
            bool scroll = ScrollIndex(name) >= 0;
            if (scroll && !captureScroll) return false;
            if (captured != null)
            {
                // AltGr 在部分输入布局中会先送出同一时间戳的左 Ctrl。
                if (preferRightAlt && captured == "LControlKey" && pressed && !repeated &&
                    name == "RMenu" && GetMessageTime() == controlTime)
                {
                    captured = name;
                    onRead(name);
                    return true;
                }
                if (name != captured) return false;
                if (!pressed) captured = null;
                return true;
            }
            if (pressed && !repeated)
            {
                Disarm();
                captured = scroll ? null : name;
                if (preferRightAlt && name == "LControlKey") controlTime = GetMessageTime();
                onRead(name);
            }
            return true;
        }
    }

    const int DefaultItemHoldMs = 200, MaximumItemHoldMs = 2000;
    readonly Dictionary<string, int> itemSelections = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    sealed class ActiveTouch
    {
        public string Key;
        public Point Start;
        public Point Current;
        public long Started = -1;
        public long FinishedAt = -1;
        public bool SwipeComplete;
        public ushort ChannelId;
        public ushort Generation;
        public Point WireOrigin;
        public int Lifetime;
        public int ItemHoldMs = -1;
        public double ItemX, ItemY;
        public bool Held;
        public bool ScrollPulse;

        // 已经发给串口线程的对象可能还在写入，恢复时使用独立的新触点。
        public ActiveTouch PauseHold(long now)
        {
            var saved = (ActiveTouch)MemberwiseClone();
            long started = System.Threading.Interlocked.Read(ref Started);
            if (saved.ItemHoldMs >= 0 && started >= 0)
                saved.ItemHoldMs = (int)Math.Max(0, ItemHoldMs - Math.Max(0, now - started));
            saved.Started = saved.FinishedAt = -1;
            saved.Generation = 0;
            return saved;
        }
    }

    enum WireCommand : byte
    {
        Hello = 1, Attach = 2, Detach = 3, Clear = 4, Status = 8, Contact = 14, View = 15,
        Pointer = 20, DeviceStatus = 22, Pen = 23, DeviceCode = 24, HarmonyPen = 25
    }

    struct WireContact : IEquatable<WireContact>
    {
        public bool Active;
        public bool Direction;
        public bool Finish;
        public bool Precise;
        public ushort Generation, X, Y, Lease, StartX, StartY;

        public bool Equals(WireContact other)
        {
            return Active == other.Active && Direction == other.Direction && Finish == other.Finish && Precise == other.Precise &&
                Generation == other.Generation &&
                X == other.X && Y == other.Y && Lease == other.Lease &&
                StartX == other.StartX && StartY == other.StartY;
        }
    }

    struct WireView
    {
        // 主程序在固件的 0～4096 坐标空间内使用的限制。
        public Rectangle MirrorFrame;
        public ushort Session;
        public bool Enabled, SeparateTap, StartRegionOnly, AdaptiveMotion, DirectTouch;
        public Point? FourthPoint;
        public uint TotalX, TotalY;
        public Rectangle Bounds;
    }

    static class TouchWire
    {
        const byte SyncFirst = 0xA5, SyncSecond = 0x5A, ReplyType = 0x40, NoReply = 0x80;
        const int MaxBody = 19;
        public const int ViewPayloadSize = 23, PacketOverhead = 7;

        public static ushort Checksum(byte[] data, int start, int length)
        {
            int crc = 0xFFFF;
            for (int i = start; i < start + length; i++)
            {
                crc ^= data[i] << 8;
                for (int bit = 0; bit < 8; bit++)
                    crc = ((crc << 1) ^ ((crc & 0x8000) != 0 ? 0x1021 : 0)) & 0xFFFF;
            }
            return (ushort)crc;
        }

        static void Word(byte[] data, int offset, ushort word)
        {
            data[offset] = (byte)word;
            data[offset + 1] = (byte)(word >> 8);
        }

        public static byte[] Packet(WireCommand command, byte seq, byte[] data, bool silent, byte[] buffer = null)
        {
            int length = data == null ? 0 : data.Length;
            var packet = buffer ?? new byte[length + PacketOverhead];
            if (packet.Length != length + PacketOverhead) throw new ArgumentException("Incorrect packet buffer size.", "buffer");
            packet[0] = SyncFirst;
            packet[1] = SyncSecond;
            packet[2] = (byte)(length + 2);
            packet[3] = seq;
            packet[4] = (byte)((byte)command | (silent ? NoReply : 0));
            if (length > 0) Buffer.BlockCopy(data, 0, packet, 5, length);
            Word(packet, packet.Length - 2, Checksum(packet, 2, length + 3));
            return packet;
        }

        public const int ContactPayloadSize = 14;
        public static byte[] EncodeContact(int id, WireContact point, byte[] data)
        {
            Word(data, 0, (ushort)id);
            Word(data, 2, point.Generation);
            Word(data, 4, point.X);
            Word(data, 6, point.Y);
            Word(data, 8, (ushort)((point.Active ? 0x8000 | point.Lease : 0) |
                (point.Direction ? 0x4000 : 0) | (point.Finish ? 0x2000 : 0) | (point.Precise ? 0x1000 : 0)));
            Word(data, 10, point.StartX);
            Word(data, 12, point.StartY);
            return data;
        }

        static void Dword(byte[] data, int offset, uint value)
        {
            Word(data, offset, (ushort)value);
            Word(data, offset + 2, (ushort)(value >> 16));
        }

        public static byte[] EncodeView(WireView view, byte[] data)
        {
            Word(data, 0, view.Session);
            data[2] = (byte)((view.Enabled ? 1 : 0) | (view.SeparateTap ? 2 : 0) |
                (view.FourthPoint.HasValue ? 4 : 0) | (view.StartRegionOnly ? 16 : 0) |
                (view.AdaptiveMotion ? 32 : 0) | (view.DirectTouch ? 64 : 0));
            Dword(data, 3, view.TotalX);
            Dword(data, 7, view.TotalY);
            Word(data, 11, (ushort)view.Bounds.Left);
            Word(data, 13, (ushort)view.Bounds.Top);
            Word(data, 15, (ushort)view.Bounds.Right);
            Word(data, 17, (ushort)view.Bounds.Bottom);
            var auxiliary = view.FourthPoint.GetValueOrDefault();
            Word(data, 19, (ushort)auxiliary.X);
            Word(data, 21, (ushort)auxiliary.Y);
            return data;
        }

        public static void Write(SerialPort port, WireCommand command, byte seq, byte[] data, bool silent)
        {
            var packet = Packet(command, seq, data, silent);
            port.Write(packet, 0, packet.Length);
        }

        // 读取当前请求对应的一条带校验和的响应。
        public static byte[] Ask(SerialPort port, WireCommand command, byte seq)
        {
            Write(port, command, seq, null, false);
            int prefix = 0;
            int inspected = 0;
            while (inspected++ < 256)
            {
                var value = port.ReadByte();
                if (prefix == 0)
                {
                    if (value == SyncFirst) prefix = 1;
                    continue;
                }
                if (value != SyncSecond)
                {
                    prefix = value == SyncFirst ? 1 : 0;
                    continue;
                }

                int length = port.ReadByte();
                if (length < 3 || length > MaxBody)
                {
                    prefix = 0;
                    continue;
                }
                var received = new byte[length + 3];
                received[0] = (byte)length;
                int offset = 1;
                while (offset < received.Length)
                    offset += port.Read(received, offset, received.Length - offset);
                int transmittedCrc = received[length + 1] | received[length + 2] << 8;
                if (transmittedCrc == Checksum(received, 0, length + 1) && received[1] == seq && received[2] == ReplyType)
                {
                    var response = new byte[length - 2];
                    Buffer.BlockCopy(received, 3, response, 0, response.Length);
                    return response;
                }
                prefix = 0;
            }
            throw new IOException("板卡回复不同步。");
        }
    }

    sealed partial class BridgeWriter
    {
        const int RefreshMs = 40, AttachMs = 200, TapRetryMs = 2, InputStallMs = 250;
        // 板端仍按 1 毫秒处理多点触控。仅限制主程序的视角移动，按键与抬起可随时发出。
        const int ViewReportsPerSecond = 900;
        static readonly long ViewSendIntervalTicks =
            (System.Diagnostics.Stopwatch.Frequency + ViewReportsPerSecond - 1) / ViewReportsPerSecond;
        const int ViewChannel = ChannelCount;

        sealed class Channel
        {
            public WireContact State;
            public WireView View;
            public ActiveTouch Touch;
            public long Due = long.MaxValue;
            public int CopiesRemaining;
            public bool NewTap, NewRelease, ViewUrgent;
            public byte Sequence;
        }

        readonly SerialPort port;
        readonly bool preciseContacts;
        readonly Action<Exception> failed;
        readonly System.Threading.Thread thread;
        readonly System.Threading.AutoResetEvent updated = new System.Threading.AutoResetEvent(false);
        readonly object stateLock = new object();
        readonly System.Diagnostics.Stopwatch clock;
        readonly Channel[] channels = new Channel[ChannelCount + 1];
        // 这些缓冲区由唯一的串口写入线程使用。
        readonly byte[] viewPayload = new byte[TouchWire.ViewPayloadSize];
        readonly byte[] viewPacket = new byte[TouchWire.ViewPayloadSize + TouchWire.PacketOverhead];
        readonly byte[] contactPayload = new byte[TouchWire.ContactPayloadSize];
        readonly byte[] contactPacket = new byte[TouchWire.ContactPayloadSize + TouchWire.PacketOverhead];
        const int MaxInputBatch = 8;
        readonly byte[] inputBatch = new byte[MaxInputBatch * (TouchWire.ViewPayloadSize + TouchWire.PacketOverhead)];
        readonly ActiveTouch[] sentTouches = new ActiveTouch[MaxInputBatch];
        readonly bool[] finishedTouches = new bool[MaxInputBatch];
        readonly MouseViewPacer mouseViewPacer = new MouseViewPacer();
        readonly MirrorViewWindow mirrorViewWindow = new MirrorViewWindow();
        PointerReturnStroke returnStroke;
        bool startReturnDrain;
        volatile bool stopping;
        bool clearTouches;
        long lastInputAlive, nextViewSendTicks;
        int nextChannel;
        bool sentViewLast;
        byte controlSequence;

        public bool SupportsPreciseContacts { get { return preciseContacts; } }
        public readonly bool SupportsPointer;
        public readonly bool SupportsAdditionalChannels;
        public readonly bool SupportsAndroid;
        public readonly bool SupportsScrollMappings;
        public readonly bool SupportsUsbPointer;
        public readonly bool UsesDrawingTablet;
        public readonly bool SupportsViewInset;
        public readonly bool FixedViewStart;

        public BridgeWriter(SerialPort port, System.Diagnostics.Stopwatch clock, Action<Exception> failed,
            Action<DeviceUsbState> deviceUsbChanged, int firmwareVersion)
        {
            this.port = port;
            this.clock = clock;
            this.failed = failed;
            this.deviceUsbChanged = deviceUsbChanged;
            hasDeviceStatus = firmwareVersion >= 46;
            FixedViewStart = firmwareVersion == 74;
            probeHarmonyPen = FixedViewStart || (firmwareVersion >= 69 && firmwareVersion <= 71);
            preciseContacts = firmwareVersion >= 37;
            SupportsPointer = firmwareVersion >= 38;
            SupportsAdditionalChannels = firmwareVersion >= 39;
            SupportsAndroid = firmwareVersion >= 40;
            SupportsScrollMappings = firmwareVersion >= 42;
            SupportsUsbPointer = firmwareVersion >= 48;
            UsesDrawingTablet = firmwareVersion >= 50;
            SupportsViewInset = firmwareVersion >= 60;
            for (int i = 0; i < channels.Length; i++) channels[i] = new Channel();
            lastInputAlive = clock.ElapsedMilliseconds;
            lastDeviceUsbReply = lastInputAlive;
            thread = new System.Threading.Thread(Run) { IsBackground = true, Name = "HID touch channel sender" };
            thread.Start();
        }

        public void Publish(int id, WireContact state, ActiveTouch touch)
        {
            bool wake;
            lock (stateLock)
            {
                var channel = channels[id];
                if (channel.State.Equals(state)) return;
                var due = clock.ElapsedMilliseconds;
                wake = due < channel.Due;
                channel.NewRelease = channel.State.Active && !state.Active;
                channel.State = state;
                channel.Touch = touch;
                channel.NewTap = state.Active && state.Lease != 0;
                channel.CopiesRemaining = state.Active && state.Lease == 0 && !state.Finish ? 0 : 3;
                channel.Due = due;
            }
            if (wake) updated.Set();
        }

        public void PointerMoved()
        {
            lock (stateLock) returnStroke.PointerMoved(clock.ElapsedMilliseconds);
        }

        public void MarkAndroidCloseTap()
        {
            lock (stateLock) returnStroke.MarkCloseTap(clock.ElapsedMilliseconds);
        }

        public void PublishView(WireView view, bool mouseMovement = false, bool returningFromPointer = false)
        {
            view.DirectTouch &= SupportsAndroid;
            bool wake;
            lock (stateLock)
            {
                var channel = channels[ViewChannel];
                bool sameSession = view.Enabled && channel.View.Enabled && view.Session == channel.View.Session;
                long now = clock.ElapsedMilliseconds;
                mouseViewPacer.Observe(channel.View, view, mouseMovement, sameSession);
                if (!sameSession)
                {
                    nextViewSendTicks = 0;
                    returnStroke.Begin(now, returningFromPointer && view.Enabled);
                }
                bool moved = view.TotalX != channel.View.TotalX || view.TotalY != channel.View.TotalY;
                if (sameSession && moved)
                    returnStroke.Observe(now, mouseMovement);
                long due = !sameSession || moved ? now : Math.Min(channel.Due, now + 1);
                // 收起指针时，空会话跟随第一笔位移发送，避免空帧先占用视角发送时隙。
                // 无位移仍按正常周期刷新，任意位移或模式变化都立即唤醒发送线程。
                if (returningFromPointer && !sameSession && view.Enabled && view.TotalX == 0 && view.TotalY == 0)
                    due = now + RefreshMs;
                wake = due < channel.Due;
                channel.ViewUrgent |= view.Enabled != channel.View.Enabled || (view.Enabled &&
                    (view.Session != channel.View.Session || moved));
                channel.View = view;
                channel.CopiesRemaining = view.Enabled ? 0 : 3;
                channel.Due = due;
            }
            if (wake) updated.Set();
        }

        public void SignalInputAlive()
        {
            long now = clock.ElapsedMilliseconds;
            long previous = System.Threading.Interlocked.Exchange(ref lastInputAlive, now);
            if (now - previous >= InputStallMs) updated.Set();
        }

        public void ClearTouches()
        {
            lock (stateLock)
            {
                foreach (var channel in channels)
                {
                    channel.State = default(WireContact);
                    channel.View = default(WireView);
                    channel.Touch = null;
                    channel.Due = long.MaxValue;
                    channel.CopiesRemaining = 0;
                    channel.NewTap = channel.NewRelease = channel.ViewUrgent = false;
                }
                returningFromStylus = false;
                clearTouches = true;
                returnStroke = default(PointerReturnStroke);
                mouseViewPacer.Reset();
                nextViewSendTicks = 0;
            }
            updated.Set();
        }

        bool SendClear()
        {
            lock (stateLock)
            {
                if (!clearTouches) return false;
                clearTouches = false;
            }
            TouchWire.Write(port, WireCommand.Clear, unchecked(controlSequence++), null, true);
            return true;
        }

        public void Shutdown(bool waitForPort)
        {
            stopping = true;
            updated.Set();
            if (thread.Join(waitForPort ? 3000 : 500)) updated.Dispose();
            else if (waitForPort) throw new IOException("板卡串口仍在关闭，请稍候再试。");
        }

        static int SelectChannel(Channel[] channels, int nextChannel, bool sentViewLast, long now,
            bool inputAlive, ref long wakeAt, bool viewOnTime = true)
        {
            var view = channels[ViewChannel];
            bool viewAllowed = !view.View.Enabled || (inputAlive && viewOnTime);
            bool viewDue = viewAllowed && view.Due <= now;
            if (viewDue && view.ViewUrgent && !sentViewLast) return ViewChannel;
            if (viewAllowed) wakeAt = Math.Min(wakeAt, view.Due);

            // 即使较慢的串口写入跨过下次视角更新时限，到期的键位动作也会在视角更新后获得一次发送机会。
            int tap = -1, ordinary = -1;
            for (int i = 0; i < ChannelCount; i++)
            {
                int candidate = (nextChannel + i) % ChannelCount;
                var channel = channels[candidate];
                if (!inputAlive && channel.State.Active) continue;
                if (channel.Due > now)
                {
                    wakeAt = Math.Min(wakeAt, channel.Due);
                    continue;
                }
                if (channel.NewRelease) return candidate;
                if (tap < 0 && channel.NewTap) tap = candidate;
                if (ordinary < 0) ordinary = candidate;
            }
            if (tap >= 0) return tap;
            if (ordinary >= 0) return ordinary;
            return viewDue ? ViewChannel : -1;
        }

        bool SendNext(long now, bool inputAlive, ref long wakeAt, ref long wakeViewAt)
        {
            int count;
            int length = PrepareInputBatch(now, clock.ElapsedTicks, inputAlive, ref wakeAt, ref wakeViewAt, out count);
            if (length == 0) return false;
            port.Write(inputBatch, 0, length);
            long writtenAt = clock.ElapsedMilliseconds;
            if (startReturnDrain)
            {
                lock (stateLock) returnStroke.Written(writtenAt);
                startReturnDrain = false;
            }
            for (int i = 0; i < count; i++)
            {
                var touch = sentTouches[i];
                if (touch == null) continue;
                System.Threading.Interlocked.CompareExchange(ref touch.Started, writtenAt, -1);
                if (finishedTouches[i]) System.Threading.Interlocked.CompareExchange(ref touch.FinishedAt, writtenAt, -1);
                sentTouches[i] = null;
            }
            return true;
        }

        int PrepareInputBatch(long now, long nowTicks, bool inputAlive, ref long wakeAt, ref long wakeViewAt, out int count)
        {
            int length = 0;
            count = 0;
            lock (stateLock)
            {
                // 与通道选择共用锁。释放指针必须先于新触点，不能只在发送循环开头检查。
                if (clearTouches || PointerReleasePending) return 0;
                // 关闭键仍按原顺序入队。等待真实离笔后再发送首触，计时从写出开始。
                if (returningFromStylus && now < fingerReadyAt)
                {
                    wakeAt = Math.Min(wakeAt, fingerReadyAt);
                    return 0;
                }
                if (!pointerEnabled && now < pointerButtonReleaseUntil)
                {
                    wakeAt = Math.Min(wakeAt, pointerButtonReleaseUntil);
                    return 0;
                }
                var view = channels[ViewChannel];
                // 收起键的点击和第一笔视角位移相互独立，只有指针抬起必须先写出。
                bool draining = returnStroke.Wait(now, inputAlive, ref wakeAt);
                // 只处理已经到期的工作，首个输入直接发出，无需等待凑齐一批。
                for (; count < MaxInputBatch; count++)
                {
                    bool viewThrottled = inputAlive && view.View.Enabled && view.Due <= now && nowTicks < nextViewSendTicks;
                    if (viewThrottled) wakeViewAt = Math.Min(wakeViewAt, nextViewSendTicks);
                    int id = SelectChannel(channels, nextChannel, sentViewLast, now, inputAlive, ref wakeAt, !viewThrottled && !draining);
                    if (id < 0) break;
                    byte[] packet = PrepareInputPacket(id, now, out sentTouches[count], out finishedTouches[count]);
                    if (id == ViewChannel && view.View.Enabled) nextViewSendTicks = nowTicks + ViewSendIntervalTicks;
                    Buffer.BlockCopy(packet, 0, inputBatch, length, packet.Length);
                    length += packet.Length;
                }
            }
            return length;
        }

        // 在持有 stateLock 时调用。发送时各帧保留独立的序号和校验和。
        byte[] PrepareInputPacket(int id, long now, out ActiveTouch touch, out bool finished)
        {
            var channel = channels[id];
            byte sequence = unchecked(channel.Sequence++);
            var state = channel.State;
            var view = channel.View;
            touch = channel.Touch;
            sentViewLast = id == ViewChannel;
            bool refresh = sentViewLast ? view.Enabled : state.Active && state.Lease == 0 && !state.Finish;
            int retryDelay = state.Active && state.Lease != 0 ? TapRetryMs : RefreshMs;
            channel.Due = refresh || --channel.CopiesRemaining > 0 ? now + retryDelay : long.MaxValue;
            channel.NewTap = channel.NewRelease = channel.ViewUrgent = false;
            if (sentViewLast)
            {
                bool resume = returnStroke.BeforeSample(now, mouseViewPacer, out startReturnDrain);
                if (mouseViewPacer.Sample(ref view))
                {
                    channel.ViewUrgent = true;
                    channel.Due = now;
                }
                // 同一批最多一份启用中的视角帧，由 nextViewSendTicks 限制。
                mirrorViewWindow.Apply(ref view, now, SupportsViewInset, resume);
            }
            else nextChannel = (id + 1) % ChannelCount;
            finished = state.Finish;
            return sentViewLast ? TouchWire.Packet(WireCommand.View, sequence, TouchWire.EncodeView(view, viewPayload), true, viewPacket) :
                TouchWire.Packet(WireCommand.Contact, sequence, TouchWire.EncodeContact(id, state, contactPayload), true, contactPacket);
        }

        void WaitForOutput(long deadline, long viewDeadline, bool inputAlive, HighResolutionTimer timer,
            System.Threading.WaitHandle[] signals)
        {
            long frequency = System.Diagnostics.Stopwatch.Frequency;
            long ticks = Math.Min(deadline * frequency / 1000, viewDeadline) - clock.ElapsedTicks;
            if (ticks <= 0) return;
            if (inputAlive && ticks <= 2 * ViewSendIntervalTicks && timer != null)
            {
                if (timer.Arm((ticks * 10000000 + frequency - 1) / frequency))
                {
                    System.Threading.WaitHandle.WaitAny(signals);
                    return;
                }
            }
            updated.WaitOne((int)((ticks * 1000 + frequency - 1) / frequency));
        }

        void Run()
        {
            long attachAt = 0, pollDeviceAt = 0;
            HighResolutionTimer timer = null;
            try
            {
                timer = HighResolutionTimer.TryCreate();
                var signals = timer == null ? null : new System.Threading.WaitHandle[] { updated, timer };
                while (!stopping)
                {
                    long now = clock.ElapsedMilliseconds;
                    if (now >= attachAt)
                    {
                        TouchWire.Write(port, WireCommand.Attach, unchecked(controlSequence++), null, true);
                        attachAt = now + AttachMs;
                    }
                    if (now >= pollDeviceAt)
                    {
                        PollDeviceUsb(now);
                        pollDeviceAt = now + DeviceUsbPollMs;
                    }
                    long wakeAt = Math.Min(attachAt, pollDeviceAt);
                    long wakeViewAt = long.MaxValue;
                    bool inputAlive = now - System.Threading.Interlocked.Read(ref lastInputAlive) < InputStallMs;
                    if (!SendClear() && !SendNext(now, inputAlive, ref wakeAt, ref wakeViewAt) &&
                        !SendPenHover(now, inputAlive, ref wakeAt) && !SendPointer(now, inputAlive, ref wakeAt))
                        WaitForOutput(wakeAt, wakeViewAt, inputAlive, timer, signals);
                }
            }
            catch (Exception error)
            {
                if (!stopping) failed(error);
            }
            finally
            {
                if (timer != null) timer.Dispose();
                try
                {
                    TouchWire.Write(port, WireCommand.Detach, unchecked(controlSequence++), null, true);
                    System.Threading.Thread.Sleep(8);
                }
                catch (IOException) {}
                catch (InvalidOperationException) {}
                catch (TimeoutException) {}
                catch (UnauthorizedAccessException) {}
                port.Dispose();
            }
        }
    }

    readonly HashSet<string> heldMappings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    const int ContactCapacity = 10;
    const ushort JoystickChannel = 1, KeyboardBase = 2, MouseBase = 258, NumPadEnterChannel = 263;
    const Keys NumPadEnterKey = (Keys)256;
    static readonly string[] MouseNames = { "MouseLeft", "MouseRight", "MouseMiddle", "MouseXButton1", "MouseXButton2" };
    static readonly string[] ScrollNames = { "MouseWheelUp", "MouseWheelDown" };
    const int ScrollDeltaPerNotch = 120, RawScrollFlag = 0x0400;
    readonly int[] pendingScrollNotches = new int[ScrollNames.Length];
    int mappingScrollRemainder;
    const int DuplicateTapDelayMs = 30;
    readonly List<DuplicateTapSchedule> duplicateTaps = new List<DuplicateTapSchedule>();

    sealed class DuplicateTapSchedule
    {
        public readonly string Key;
        public readonly Queue<string> Pending = new Queue<string>();
        public ActiveTouch LastTap;
        public int GapMs;

        public DuplicateTapSchedule(string key) { Key = key; }
    }
    readonly ActiveTouch[] touches = new ActiveTouch[ContactCapacity];
    readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    System.Threading.Timer frameTimer;
    readonly MethodInvoker dispatchFrame;
    int frameCallbackQueued;
    bool fineClock;

    [System.Runtime.InteropServices.DllImport("winmm.dll")]
    static extern uint timeBeginPeriod(uint period);

    [System.Runtime.InteropServices.DllImport("winmm.dll")]
    static extern uint timeEndPeriod(uint period);
    const int ViewSlot = 0;
    readonly HashSet<Keys> activeDirections = new HashSet<Keys>();
    struct WaitingHold
    {
        public string Key;
        public int ItemHoldMs;
        public ActiveTouch Saved;
    }
    readonly List<WaitingHold> waitingHolds = new List<WaitingHold>();
    bool viewLocked;
    int itemSelectionCount;
    bool rawViewReady;
    long lockedKeyPresses, lockedMousePackets;
    WireView viewWire;
    static readonly Rectangle FullView = Rectangle.FromLTRB(0, 0, 32767, 32767);
    static readonly Point DefaultViewCenter = new Point(24248, 10649);
    const int ViewDiameter = 400;
    Point viewCenter = DefaultViewCenter;
    bool viewDragging;
    Point viewDragOrigin, viewDragOffset;
    bool viewDragMoved;
    int viewGain = 100;
    Size viewReferenceSize;
    bool separateTap;
    bool fourthPointNear = true;
    const int RawInputMessage = 0x00FF, SettingChangeMessage = 0x001A;
    WindowsKeys keyboardHook;
    static WindowsKeys keyboardCapture;
    const uint ReadRawInput = 0x10000003;
    const uint RawInputSink = 0x00000100;
    static readonly uint RawHeaderSize = (uint)(8 + IntPtr.Size * 2);

    [StructLayout(LayoutKind.Sequential)]
    struct RawDevice { public ushort Page, Usage; public uint Flags; public IntPtr Window; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    static extern uint GetRawInputData(IntPtr input, uint command, IntPtr data, ref uint size, uint headerSize);

    IntPtr rawBuffer = Marshal.AllocHGlobal(128);
    bool joystickEnabled;
    Point joystickCenter = new Point(5898, 24903);
    int joystickRadius = 115;
    int joystickRunRadius = 172;
    Keys joystickSwitchKey;
    bool joystickHoldToRun;
    bool joystickRunning;
    // 与圆键共用布局短边。保存和拖动手柄用布局单位，生成触点时才换算到设备像素。
    int JoystickLayoutRadius { get { return joystickRunning ? joystickRunRadius : joystickRadius; } }
    double ActiveJoystickRadius { get { return LayoutPixels(JoystickLayoutRadius); } }
    int joystickSlot = -1;
    Point ActiveJoystickCenter
    {
        get { return joystickSlot >= 0 && touches[joystickSlot] != null ? touches[joystickSlot].Start : joystickCenter; }
    }
    Rectangle lastWheelPreviewBounds;
    Point joystickFrom, joystickTarget;
    Point joystickDirection;
    double joystickStrokeRadius;
    Size joystickScreenInset;
    const int JoystickBaseDurationMs = 115;
    int joystickDuration = JoystickBaseDurationMs;
    long joystickTurn;
    bool joystickDragging;
    Point joystickDragOffset;
    int selectedIndex = -1;
    // 设置设备尺寸前，空白操作板使用预览宽高比。
    static readonly Size PreviewScreenPixels = new Size(2752, 2064);
    Size configuredScreenPixels;
    Size projectionPixels;
    ScreenCrop screenCrop;
    int layoutBaseShortSide;
    bool HasScreenSize { get { return !configuredScreenPixels.IsEmpty; } }
    bool AndroidMirror { get { return UsesAndroidTouch && HasScreenSize && !projectionPixels.IsEmpty; } }
    Size screenPixels { get { return HasScreenSize ? configuredScreenPixels : PreviewScreenPixels; } }
    // 结果通知与实时映射状态分开，按键和轮盘反馈不覆盖操作板上方的提示。
    readonly GlassWindowLabel activityStatus = new GlassWindowLabel
    {
        TextAlign = ContentAlignment.MiddleLeft, AccessibleRole = AccessibleRole.StatusBar,
        AccessibleName = "操作状态"
    };
    readonly GlassWindowLabel status = new GlassWindowLabel
    {
        TextAlign = ContentAlignment.MiddleCenter, AccessibleRole = AccessibleRole.StatusBar
    };
    readonly ToolTip statusTip = new ToolTip();
    readonly Timer noticeTimer = new Timer { Interval = 4000 };
    readonly GlassWindowLabel screenSizeLabel = new GlassWindowLabel();
    readonly ConnectionBadge connectionBadge = new ConnectionBadge();
    const int DefaultMarkerSize = 30, MinimumMarkerSize = 8, MaximumMarkerSize = 1024;
    const int NewMarkerSize = 60;
    readonly Dictionary<int, Font> keyLabelFonts = new Dictionary<int, Font>();
    readonly PreviewPanel preview = new PreviewPanel();
    readonly SoftButton editMarker = new SoftButton();
    readonly SoftButton deleteMarker = new SoftButton();
    readonly Bitmap editIcon = LoadIcon("Mapper.Edit.png");
    readonly Bitmap deleteIcon = LoadIcon("Mapper.Delete.png");
    readonly Bitmap eyeIcon = LoadIcon("Mapper.Eye.png");
    readonly Bitmap brandLogo = LoadIcon("Mapper.POne.png");
    readonly Icon brandIcon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
    string hoveredKey;
    bool hoveredJoystick;
    bool HasHoveredMarker { get { return hoveredKey != null || hoveredJoystick || hoveredView; } }
    readonly Timer hideMarkerTimer = new Timer { Interval = 500 };
    Dictionary<string, int> markerSizes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, Size> markerRectangles = new Dictionary<string, Size>(StringComparer.OrdinalIgnoreCase);
    readonly List<string> displayedKeys = new List<string>();
    string draggedKey;
    Point dragOrigin, markerDragOffset;
    bool moved;
    readonly SoftButton connect;
    readonly Button import;
    readonly Button clearScreenshot;
    readonly SoftButton clearMappingsButton;
    readonly HashSet<Keys> down = new HashSet<Keys>();
    Dictionary<string, Point> mapping;
    readonly System.Windows.Forms.Timer profileTimer = new System.Windows.Forms.Timer { Interval = 350 };
    string activeProfilePath;
    bool profileDirty, loadingProfile;
    SerialPort serial;
    BridgeWriter writer;
    readonly ushort[] contactGeneration = new ushort[ChannelCount];


    [STAThread]
    static int Main(string[] args)
    {
        using (var instance = new System.Threading.Mutex(false, @"Local\POne-S3-Lite.Main"))
        {
            try { if (!instance.WaitOne(0)) return 0; }
            catch (System.Threading.AbandonedMutexException) { }
            try { return RunLauncher(args); }
            finally { instance.ReleaseMutex(); }
        }
    }

    static int RunLauncher(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        string stored = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "POne-S3-Lite", "active-profile.ini");
        selectedWindowTheme = ReadWindowTheme(stored);
        using (var mapper = new Mapper())
        {
            int profileFlag = Array.IndexOf(args, "--profile");
            string requested = profileFlag >= 0 && profileFlag + 1 < args.Length ? args[profileFlag + 1] : null;
            try { mapper.StartProfileStorage(stored, requested); }
            catch (Exception error)
            {
                mapper.status.Text = "无法恢复键位：" + error.Message;
            }
            int screenshotFlag = Array.IndexOf(args, "--screenshot");
            if (screenshotFlag >= 0 && screenshotFlag + 1 < args.Length)
                mapper.Shown += delegate { mapper.LoadScreenshot(args[screenshotFlag + 1]); };
            Application.AddMessageFilter(mapper);
            try { Application.Run(mapper); }
            finally { Application.RemoveMessageFilter(mapper); }
        }
        return 0;
    }

    Mapper()
    {
        dispatchFrame = DispatchFrame;
        Text = "POne";
        if (brandIcon != null) Icon = brandIcon;
        FormBorderStyle = FormBorderStyle.None;
        ClientSize = new Size(800, 640);
        MinimumSize = BaseWindowMinimum;
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        KeyPreview = true;
        Font = new Font("Microsoft YaHei UI", 10);
        BackColor = WindowColor;
        ForeColor = Ink;

        DoubleBuffered = true;
        ResizeRedraw = true;
        AddWindowCaption();
        var header = mainToolbarPanel;
        const int headerRowTop = 17, badgeHeight = 30, headerInset = 26;
        int headerDivider = 72;
        header.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        header.SetBounds(0, WindowCaptionHeight, ClientSize.Width, MainHeaderHeight);
        header.Paint += delegate(object sender, PaintEventArgs paint)
        {
            using (var pen = new Pen(BorderColor))
            {
                paint.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
                paint.Graphics.DrawLine(pen, headerInset, headerDivider, header.Width - headerInset, headerDivider);
            }
        };
        if (brandLogo != null)
        {
            header.Controls.Add(new BrandPicture { Image = brandLogo,
                AccessibleName = "POne", Location = new Point(26, 21), Size = new Size(136, 35) });
        }
        else header.Controls.Add(new Label { Text = Text, Location = new Point(26, 17), Size = new Size(136, 42), UseCompatibleTextRendering = true,
            TextAlign = ContentAlignment.MiddleLeft, Font = new Font(Font.FontFamily, 20, FontStyle.Bold) });
        connectionBadge.Font = toolbarFont;
        connectionBadge.Size = new Size(144, badgeHeight);
        connectionBadge.Text = "板卡未连接";
        header.Controls.Add(connectionBadge);
        deviceUsbBadge.Font = toolbarFont;
        deviceUsbBadge.Size = new Size(166, badgeHeight);
        header.Controls.Add(deviceUsbBadge);
        UpdateDeviceUsbBadge(DeviceUsbState.Unknown);
        targetPicker.Size = new Size(91, ToolbarButtonHeight);
        targetPicker.Font = toolbarFont;
        var targetLabel = AddPickerLabel(header, "目标设备", targetPicker);
        targetPicker.AccessibleName = "目标设备";
        targetPicker.EnableToolbarHover();
        targetPicker.Items.AddRange(new[] { "苹果", "安卓", "鸿蒙" });
        targetPicker.SelectedIndex = 0;
        targetPicker.SelectedIndexChanged += delegate
        {
            if (loadingProfile) return;
            ReleaseAll();
            if (writer != null) writer.ClearTouches();
            UpdateScreenSizeLabel();
            PublishTouchCompatibility();
            activityStatus.Text = "目标设备已切换为" + targetPicker.Text +
                (UsingLegacyAndroidTouch ? "，使用旧固件触控模式。" : "。") + "按 " + HotkeyText(viewKey) + " 启用映射。";
            QueueProfileSave();
        };
        header.Controls.Add(targetPicker);
        rotationPicker.Font = toolbarFont;
        rotationPicker.Items.AddRange(new[] { "0°", "顺时针 90°", "180°", "逆时针 90°（270°）" });
        rotationPicker.Size = new Size(161, ToolbarButtonHeight);
        var rotationLabel = AddPickerLabel(header, "映射旋转", rotationPicker);
        rotationPicker.AccessibleName = "映射旋转";
        rotationPicker.EnableToolbarHover();
        rotationPicker.SelectedIndex = DefaultMappingRotation / 90;
        rotationPicker.SelectedIndexChanged += delegate
        {
            ReleaseAll();
            mappingRotation = rotationPicker.SelectedIndex * 90;
            preview.Invalidate();
            PublishTouchCompatibility();
            activityStatus.Text = "映射旋转：" + rotationPicker.Text;
            QueueProfileSave();
        };
        header.Controls.Add(rotationPicker);
        var portLabel = new GlassWindowLabel { Text = "板卡", Font = toolbarFont, ForeColor = SecondaryInk,
            TextAlign = ContentAlignment.MiddleLeft, Size = new Size(40, ToolbarButtonHeight) };
        header.Controls.Add(portLabel);
        ports.Size = new Size(118, ToolbarButtonHeight);
        ports.Font = toolbarFont;
        ports.AccessibleName = "板卡串口";
        ports.EnableToolbarHover();
        header.Controls.Add(ports);
        connect = AddButton(header, "连接板卡", 0, 0, 112, Toggle);
        var flash = AddButton(header, "一键烧录", 0, 0, 104, FlashLiteFirmware);
        pointerHotkeyButton = AddButton(header, "指针热键", 0, 0, 170, EditPointerHotkey);
        viewHotkeyButton = AddButton(header, "视角热键", 0, 0, 170, delegate { EditInputHotkey(true); });
        RefreshMouseSpeed();
        connect.Tone = ButtonTone.Primary;
        var addMapping = AddButton(header, "＋  添加键位", 0, 0, 117, AddMapping);
        addMapping.Tone = ButtonTone.Primary;
        addMapping.AccessibleName = "添加键位";
        import = AddButton(header, "导入键位", 0, 0, 100, Import);
        var saveMapping = AddButton(header, "保存键位", 0, 0, 100, SaveMapping);
        clearMappingsButton = AddButton(header, "清除所有按键", 0, 0, 124, ConfirmClearMappings);
        clearMappingsButton.Tone = ButtonTone.Red;
        var importScreenshot = AddButton(header, "导入截图", 0, 0, 101, ImportScreenshot);
        clearScreenshot = AddButton(header, "清除截图", 0, 0, 99, delegate
        {
            preview.SetScreenshot(null);
            clearScreenshot.Enabled = false;
            status.Text = "已清除截图。";
        });
        clearScreenshot.Enabled = false;
        Controls.Add(header);

        preview.SetBounds(PreviewOuterSide, PreviewOuterTop, ClientSize.Width - 2 * PreviewOuterSide,
            ClientSize.Height - PreviewOuterTop - PreviewOuterBottom);
        preview.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        preview.BackColor = Color.Transparent;
        preview.Controls.Add(new GlassWindowLabel { Text = "操作板",
            Bounds = new Rectangle(18, CanvasToolbarTop, 75, CanvasToolbarHeight), TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font(Font.FontFamily, 13, FontStyle.Bold) });
        screenSizeLabel.SetBounds(97, CanvasToolbarTop, 168, CanvasToolbarHeight);
        screenSizeLabel.Font = toolbarFont;
        screenSizeLabel.ForeColor = SecondaryInk;
        screenSizeLabel.TextAlign = ContentAlignment.MiddleLeft;
        preview.Controls.Add(screenSizeLabel);
        status.ForeColor = Ink;
        status.Font = toolbarFont;
        preview.Controls.Add(status);
        status.FontChanged += delegate { LayoutCanvasStatus(); };
        noticeTimer.Tick += delegate { noticeTimer.Stop(); status.Text = string.Empty; };
        status.TextChanged += delegate
        {
            noticeTimer.Stop();
            UpdateStatusTip();
        };
        LayoutCanvasStatus();
        AddBoardButton("屏幕尺寸", ScreenSizeRightOffset, EditScreen);
        UpdateScreenSizeLabel();
        addJoystickButton = AddBoardButton("添加轮盘", AddJoystickRightOffset, delegate { AddJoystick(); });
        addViewButton = AddBoardButton("添加视角", AddViewRightOffset, delegate
        {
            if (!RequireScreenSize()) return;
            viewPresent = true;
            UpdateCanvasTools("已添加视角。");
        });
        RefreshCanvasToolButtons();
        preview.Cursor = Cursors.Default;
        preview.Paint += PaintPreview;
        preview.MouseDown += BeginDrag;
        preview.MouseMove += MoveDrag;
        preview.MouseUp += EndDrag;
        preview.MouseUp += delegate(object sender, MouseEventArgs e) { ReleaseHeld("Mouse" + e.Button); };
        preview.MouseLeave += delegate { UpdateMarkerEditor(preview.PointToClient(Cursor.Position)); };
        preview.MouseCaptureChanged += delegate
        {
            if (!preview.Capture && IsResizing) FinishMarkerResize();
            if (!preview.Capture && joystickDragging) FinishJoystickDrag();
            if (!preview.Capture && draggedKey != null) FinishDrag();
            if (!preview.Capture && viewDragging) FinishViewDrag();
        };
        preview.Resize += delegate
        {
            LayoutCanvasStatus();
            HideMarkerEditor();
            preview.Invalidate();
        };

        editMarker.Image = editIcon;
        editMarker.Text = editIcon == null ? "✎" : string.Empty;
        editMarker.Tone = ButtonTone.Icon;
        editMarker.BackColor = Color.Transparent;
        editMarker.Size = new Size(23, 23);
        editMarker.TabStop = false;
        editMarker.Visible = false;
        editMarker.MouseEnter += delegate { hideMarkerTimer.Stop(); };
        editMarker.MouseLeave += delegate
        {
            if (HasHoveredMarker) UpdateMarkerEditor(preview.PointToClient(Cursor.Position));
        };
        editMarker.Click += delegate
        {
            var key = hoveredKey;
            bool wheel = hoveredJoystick;
            HideMarkerEditor();
            if (wheel) EditJoystick(editMarker, EventArgs.Empty);
            else if (key != null) ShowMappingEditor(key);
        };

        deleteMarker.Image = deleteIcon;
        deleteMarker.Text = deleteIcon == null ? "×" : string.Empty;
        deleteMarker.Tone = ButtonTone.BareIcon;
        deleteMarker.BackColor = Color.Transparent;
        deleteMarker.Size = editMarker.Size;
        deleteMarker.TabStop = false;
        deleteMarker.Visible = false;
        deleteMarker.MouseEnter += delegate { hideMarkerTimer.Stop(); };
        deleteMarker.MouseLeave += delegate
        {
            if (HasHoveredMarker) UpdateMarkerEditor(preview.PointToClient(Cursor.Position));
        };
        deleteMarker.Click += delegate
        {
            var key = hoveredKey;
            bool wheel = hoveredJoystick, view = hoveredView;
            HideMarkerEditor();
            if (wheel || view)
            {
                string name = wheel ? "轮盘" : "视角";
                if (!ConfirmAction("删除" + name, "删除后可从操作板上方重新添加。", "删除")) return;
                if (wheel)
                {
                    joystickEnabled = joystickPresent = false;
                    ResetJoystickPreview();
                }
                else viewPresent = false;
                UpdateCanvasTools("已删除" + name + "。");
                return;
            }
            if (key == null) return;
            var detail = "删除键位「" + MarkerName(key) + "」？";
            if (ConfirmAction("删除键位", detail, "删除")) RemoveMapping(key);
        };

        preview.Controls.Add(editMarker);
        preview.Controls.Add(deleteMarker);
        Controls.Add(preview);
        activityStatus.ForeColor = SecondaryInk;
        Controls.Add(activityStatus);
        programVersionLink = AddVersionLink(POneVersion.DisplayName, delegate { ShowLiteGroup(); });
        programVersionLink.AccessibleName = POneVersion.DisplayName + "，查看群号";
        firmwareVersionLink = AddVersionLink("固件版本", null);
        deviceCodeLink = AddVersionLink("设备码 —", CopyBoardDeviceCode);
        ports.SelectedIndexChanged += delegate { RefreshDeviceCodeLink(); };
        RefreshDeviceCodeLink();
        firmwareVersionLink.Enabled = false;
        ClientSizeChanged += delegate { LayoutVersionFooter(); };
        LayoutVersionFooter();

        Deactivate += delegate
        {
            HideMarkerEditor();
            if (viewLocked && MappingInputAvailable()) return;
            bool wasControllingAndroidPointer = UsesAndroidTouch && pointerActive;
            ResetMouseHotkeyInput();
            ReleaseAll();
            if (wasControllingAndroidPointer)
                activityStatus.Text = HotkeyInUse(pointerKey) ? "指针热键冲突，请重新设置。" :
                    "POne 已离开前台。切回窗口后，按 " + HotkeyText(pointerKey, false) + " 重新呼出指针。";
        };
        hideMarkerTimer.Tick += delegate { HideMarkerEditor(); };
        profileTimer.Tick += delegate { SaveActiveProfile(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e)
        {
            if (!SaveActiveProfile() && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            else
            {
                StopBoardMonitor();
                CloseBridge();
            }
        };
        presenceTimer.Tick += PresenceTick;
        Shown += delegate
        {
            UpdateCanvasWindowMinimum();
            ShowLiteGroup();
            StartPresence();
        };
        // 先关闭启动提示，再开始检测板卡和采集卡。
        InitializeBoardMonitor();
        boardMonitor.Tick += delegate { RefreshMouseSpeed(); };
        InitializeCaptureCardMonitor();
        LocationChanged += delegate { if (!windowMoveInProgress) UpdateCanvasWindowMinimum(); };
        ObservePorts(SerialPort.GetPortNames());
        SetMap(new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase));

        Control[][] settings = { new Control[] { rotationLabel, rotationPicker }, new Control[] { targetLabel, targetPicker },
            new Control[] { deviceUsbBadge }, new Control[] { connectionBadge } };
        Control[][] connectionTools = { new Control[] { portLabel, ports }, new Control[] { connect }, new Control[] { flash },
            new Control[] { pointerHotkeyButton }, new Control[] { viewHotkeyButton } };
        Control[][] editingTools = { new Control[] { addMapping }, new Control[] { import },
            new Control[] { saveMapping }, new Control[] { clearMappingsButton }, new Control[] { importScreenshot },
            new Control[] { clearScreenshot } };
        var tools = settings.Concat(connectionTools).Concat(editingTools).SelectMany(group => group).ToArray();
        var minimumWidths = tools.Select(control => control.Width).ToArray();
        int lastHeaderWidth = -1;
        Action placePreview = delegate
        {
            preview.SetBounds(PreviewOuterSide, PreviewOuterTop, Math.Max(1, ClientSize.Width - 2 * PreviewOuterSide),
                Math.Max(1, ClientSize.Height - PreviewOuterTop - PreviewOuterBottom));
        };
        Action reflow = delegate
        {
            lastHeaderWidth = header.Width;
            int right = header.Width - headerInset;
            const int settingsGap = 10;
            int settingsWidth = settings.Sum(group => ToolbarGroupWidth(group)) + (settings.Length - 1) * settingsGap;
            int logoRight = 178;
            bool sharedRow = settingsWidth <= right - logoRight;
            header.SuspendLayout();
            try
            {
                headerDivider = Math.Max(72, LayoutToolbarRows(settings, sharedRow ? logoRight : headerInset, right,
                    sharedRow ? headerRowTop : 64, settingsGap, alignRight: true) + 13);
                int editingTop = LayoutToolbarRows(connectionTools, headerInset, right, headerDivider + 8, 9) + 8;
                int height = LayoutToolbarRows(editingTools, headerInset, right, editingTop, 7) + 14;
                header.Height = height;
                placePreview();
            }
            finally { header.ResumeLayout(false); }
            header.Invalidate();
        };
        Action measure = delegate
        {
            for (int i = 0; i < tools.Length; i++)
                SizeToolbarControl(tools[i], minimumWidths[i]);
            reflow();
        };
        foreach (var control in tools)
        {
            control.FontChanged += delegate { measure(); };
            control.TextChanged += delegate { measure(); };
        }
        header.SizeChanged += delegate { if (header.Width != lastHeaderWidth) reflow(); };
        ClientSizeChanged += delegate
        {
            header.Width = ClientSize.Width;
            placePreview();
        };
        measure();
    }

    static int ToolbarGroupWidth(Control[] group)
    {
        return group.Sum(control => control.Width) + (group.Length - 1) * 6;
    }

    static int LayoutToolbarRows(Control[][] groups, int left, int right, int top, int gap, bool alignRight = false)
    {
        for (int start = 0; start < groups.Length;)
        {
            int end = start + 1;
            int rowWidth = ToolbarGroupWidth(groups[start]);
            int height = groups[start].Max(control => control.Height);
            while (end < groups.Length)
            {
                int width = ToolbarGroupWidth(groups[end]);
                if (rowWidth + gap + width > right - left) break;
                rowWidth += gap + width;
                height = Math.Max(height, groups[end].Max(control => control.Height));
                end++;
            }
            int x = alignRight ? Math.Max(left, right - rowWidth) : left;
            for (; start < end; start++)
            {
                foreach (var control in groups[start])
                {
                    control.Location = new Point(x, top + (height - control.Height) / 2);
                    x += control.Width + 6;
                }
                x += gap - 6;
            }
            top += height;
            if (start < groups.Length) top += 8;
        }
        return top;
    }

    static void SizeToolbarControl(Control control, int minimumWidth)
    {
        var picker = control as SoftComboBox;
        int padding = picker != null ? 46 : control is ConnectionBadge ? 40 : control is SoftButton ? 32 : 4;
        int textWidth = TextRenderer.MeasureText(control.Text, control.Font).Width;
        if (picker != null)
            foreach (string choice in picker.Items)
                textWidth = Math.Max(textWidth, TextRenderer.MeasureText(choice, picker.Font).Width);
        int minimumHeight = control is ConnectionBadge ? 30 : ToolbarButtonHeight;
        control.Size = new Size(Math.Max(minimumWidth, textWidth + padding),
            Math.Max(minimumHeight, control.Font.Height + (control is ConnectionBadge ? 9 : 17)));
    }

    SoftButton AddButton(Control parent, string label, int x, int y, int width, EventHandler action)
    {
        var button = new SoftButton { Text = label, TabStop = parent.FindForm() is RoundedDialog };
        bool canvasToolbar = parent == preview;
        bool mainToolbar = parent == mainToolbarPanel;
        if (mainToolbar || canvasToolbar)
        {
            button.Font = toolbarFont;
            button.Radius = 11;
            button.EnableToolbarHover();
        }
        button.SetBounds(x, y, width, mainToolbar ? ToolbarButtonHeight : canvasToolbar ? CanvasToolbarHeight : 32);
        button.Click += action;
        parent.Controls.Add(button);
        return button;
    }

    SoftButton AddBoardButton(string label, int rightOffset, EventHandler action)
    {
        var button = AddButton(preview, label, preview.Width - rightOffset, CanvasToolbarTop, CanvasButtonWidth, action);
        button.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        return button;
    }

    Label AddPickerLabel(Control parent, string text, SoftComboBox picker)
    {
        var label = new GlassWindowLabel { Text = text, Font = picker.Font, ForeColor = SecondaryInk,
            TextAlign = ContentAlignment.MiddleRight };
        label.Width = TextRenderer.MeasureText(label.Text, label.Font).Width + 4;
        parent.Controls.Add(label);
        return label;
    }

    void UpdateScreenSizeLabel()
    {
        int shortSide = ShortSide(screenPixels);
        // 无法容纳标准视角区域的参考尺寸可能来自占位分辨率。
        // 绘制标记和计算触控范围前，重设共用的布局基准。
        if (HasScreenSize && layoutBaseShortSide > 0 && layoutBaseShortSide <= ViewDiameter + 1 &&
            shortSide > ViewDiameter + 1)
            layoutBaseShortSide = shortSide;
        screenCrop = AndroidMirror ? ScreenCrop.ForMirror(configuredScreenPixels, projectionPixels) : default(ScreenCrop);
        preview.SetMirrorPreview(configuredScreenPixels, projectionPixels);
        screenSizeLabel.Text = HasScreenSize
            ? string.Format("{0} × {1} 像素", screenPixels.Width, screenPixels.Height)
            : "未设置屏幕尺寸";
        viewCenter = ClampViewCenter(viewCenter);
        UpdateCanvasWindowMinimum();
    }

    void UpdateConnectionBadge()
    {
        connectionBadge.Connected = serial != null;
        connectionBadge.Text = serial == null ? "板卡未连接" : serial.PortName + " 已连接";
        connect.Tone = serial == null ? ButtonTone.Primary : ButtonTone.Neutral;
        connect.Invalidate();
        connectionBadge.Invalidate();
    }

    static void StyleDialog(RoundedDialog dialog, SoftButton primary)
    {
        dialog.ForeColor = Ink;
        dialog.ShowInTaskbar = false;
        primary.Tone = ButtonTone.Filled;
        foreach (Control control in dialog.Body.Controls)
        {
            var button = control as SoftButton;
            if (button != null) button.Height = Math.Max(button.Height, 32);
        }
        dialog.FormClosing += delegate(object sender, FormClosingEventArgs e)
        {
            if (dialog.DialogResult != DialogResult.OK || ValidateNumberFields(dialog)) return;
            dialog.DialogResult = DialogResult.None;
            e.Cancel = true;
        };
    }

    static bool ValidateNumberFields(RoundedDialog dialog)
    {
        foreach (Control control in dialog.Body.Controls)
        {
            var input = control as NumericField;
            if (input != null && input.Visible && input.Enabled && !input.ValidateInput()) return false;
        }
        return true;
    }

    void Toggle(object sender, EventArgs e)
    {
        if (serial != null)
        {
            manuallyDisconnectedPorts.UnionWith(SerialPort.GetPortNames());
            CloseBridge();
            activityStatus.Text = "板卡已手动断开。重新插入或点击连接板卡可恢复。";
            return;
        }
        if (boardProbe.IsBusy) return;
        string selectedPort = ports.SelectedItem;
        if (selectedPort == null) { status.Text = "请选择板卡串口。"; return; }
        if (!rawViewReady) { status.Text = "Windows 原始键鼠输入注册失败。"; return; }
        ResumeBoardProbe(selectedPort);
        try
        {
            serial = OpenBridge(selectedPort);
            int version = ReadBoardVersion(serial);
            serial.ReadTimeout = 160;
            serial.WriteTimeout = 160;
            StartBridge(serial, version, false, ReadBoardDeviceCode(serial, version));
        }
        catch (Exception error)
        {
            CloseBridge();
            status.Text = error.Message;
        }
    }

    void ShowConnectionStatus(string portName, bool automatic)
    {
        activityStatus.Text = (automatic ? "已自动连接 " : "已连接 ") + portName +
            (UsingLegacyAndroidTouch ? "（旧固件触控模式）。" : "。") +
            (HasScreenSize ? "按 " + HotkeyText(viewKey) + " 锁定映射。" : "请先设置目标设备的屏幕尺寸。");
    }

    void StartBridge(SerialPort connection, int firmwareVersion, bool automatic, string deviceCode)
    {
        if (firmwareVersion < 36)
            throw new IOException(connection.PortName + " 未收到受支持的 POne 固件回复。请检查串口和板卡连接。");
        serial = connection;
        UpdateDeviceUsbBadge(DeviceUsbState.Checking);
        writer = new BridgeWriter(connection, clock, delegate(Exception error)
        {
            PostBridgeCallback(connection, delegate
            {
                CloseBridge();
                nextBoardProbe = clock.ElapsedMilliseconds + 1000;
                status.Text = "板卡连接中断。" + error.Message;
            });
        }, delegate(DeviceUsbState state)
        {
            PostBridgeCallback(connection, delegate { UpdateDeviceUsbBadge(state); });
        }, firmwareVersion);
        PublishTouchCompatibility();
        connect.Text = "断开板卡";
        UpdateConnectionBadge();
        ports.Enabled = false;
        if (!automatic) ActiveControl = null;
        RefreshWindowsKeys();
        StartFrameScheduler();
        ShowConnectionStatus(connection.PortName, automatic);
        firmwareVersionLink.Text = "固件 v" + firmwareVersion;
        boardDeviceCode = deviceCode;
        RefreshDeviceCodeLink();
    }

    static SerialPort OpenBridge(string name)
    {
        var port = new SerialPort(name, 921600) { ReadTimeout = 1300, WriteTimeout = 350 };
        try
        {
            port.Open();
            port.DiscardInBuffer();
            return port;
        }
        catch { port.Dispose(); throw; }
    }

    const int BoardHelloAttempts = 4;

    static int ReadBoardVersion(SerialPort port)
    {
        // 打开串口后，板卡可能还在启动。把原有等待时间拆给多轮握手，成功即返回。
        int timeout = port.ReadTimeout;
        try
        {
            port.ReadTimeout = Math.Max(1, timeout / BoardHelloAttempts);
            return ProbeBoardVersion(seq => TouchWire.Ask(port, WireCommand.Hello, seq));
        }
        finally { port.ReadTimeout = timeout; }
    }

    static int ProbeBoardVersion(Func<byte, byte[]> hello)
    {
        for (int attempt = 0; attempt < BoardHelloAttempts; attempt++)
        {
            try
            {
                // 序号 1 留给设备码查询，迟到的旧应答不得冒充新的请求。
                byte[] info = hello((byte)(attempt == 0 ? 0 : attempt + 1));
                if (IsSupportedBoard(info)) return info[1];
            }
            catch (TimeoutException) { }
            catch (IOException) { }
        }
        return 0;
    }

    static bool IsSupportedBoard(byte[] info)
    {
        return info.Length == 5 && info[0] == 0 && info[1] >= 36 && info[2] == ContactCapacity &&
            BitConverter.ToUInt16(info, 3) == 1000;
    }

    void CloseBridge()
    {
        var shutdown = DetachBridge();
        if (shutdown != null) shutdown();
    }

    Action DetachBridge(bool waitForPort = false)
    {
        ResetMouseHotkeyInput();
        ReleaseAll();
        ResetJoystickPreview();
        StopFrameScheduler();
        var connection = serial;
        serial = null;
        firmwareVersionLink.Text = "固件版本";
        boardDeviceCode = null;
        RefreshDeviceCodeLink();
        RefreshWindowsKeys();
        joystickRunning = false;
        preview.Invalidate();
        var previous = writer;
        writer = null;
        connect.Text = "连接板卡";
        UpdateConnectionBadge();
        UpdateDeviceUsbBadge(DeviceUsbState.Unknown);
        ports.Enabled = true;
        viewKeyDown = false;
        if (previous != null) return () => previous.Shutdown(waitForPort);
        if (connection != null) return connection.Dispose;
        return null;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        EnableNativeWindowSizing();
        RefreshWindowGlass();
        WindowsInputFeedback.DisableVisuals(Handle);
        var mouse = new RawDevice { Page = 1, Usage = 2, Flags = RawInputSink, Window = Handle };
        var keyboard = new RawDevice { Page = 1, Usage = 6, Flags = RawInputSink, Window = Handle };
        rawViewReady = RegisterRawInputDevices(new[] { mouse, keyboard }, 2, (uint)Marshal.SizeOf(typeof(RawDevice)));
        keyboardCapture = keyboardHook = new WindowsKeys(Handle);
        RefreshWindowsKeys();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        windowMoveInProgress = false;
        ReleaseMappingCursor();
        if (keyboardHook != null)
        {
            if (keyboardCapture == keyboardHook) keyboardCapture = null;
            keyboardHook.Dispose();
            keyboardHook = null;
        }
        base.OnHandleDestroyed(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        RefreshWindowsKeys();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ReleaseWindowMaterial();
            noticeTimer.Dispose();
            statusTip.Dispose();
            presenceTimer.Dispose();
        }
        if (disposing && rawBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(rawBuffer); rawBuffer = IntPtr.Zero; }
        base.Dispose(disposing);
        if (disposing)
        {
            StopBoardMonitor();
            boardMonitor.Dispose();
            boardProbe.Dispose();
            captureProbe.Dispose();
            profileTimer.Dispose();
            hideMarkerTimer.Dispose();
            ResetJoystickPreview();
            toolbarFont.Dispose();
            foreach (var font in keyLabelFonts.Values) font.Dispose();
            if (editIcon != null) editIcon.Dispose();
            if (deleteIcon != null) deleteIcon.Dispose();
            if (eyeIcon != null) eyeIcon.Dispose();
            if (brandLogo != null) brandLogo.Dispose();
            if (brandIcon != null) brandIcon.Dispose();
        }
    }

    bool MappingInputAvailable()
    {
        return serial != null && Enabled && backdropCount == 0;
    }

    void ChangeBackdrop(int delta)
    {
        backdropCount += delta;
        if (delta > 0 && viewLocked) StopView();
        RefreshWindowsKeys();
    }

    void RefreshWindowsKeys()
    {
        if (keyboardHook == null) return;
        bool available = MappingInputAvailable();
        Keys keyboardViewKey = available && !IsMouseHotkey(viewKey) ? viewKey : Keys.None;
        keyboardHook.SetRouting(available && viewLocked, keyboardViewKey,
            keyboardViewKey != Keys.None && HotkeyInUse(keyboardViewKey));
    }

    void HandleWindowsKey(Keys key, int action)
    {
        try
        {
            if (action == WindowsKeys.Capture) KeyReader.CaptureWindowsKey(key);
            else if (action == WindowsKeys.Release) MappingKeyUp(key);
            else if (MappingInputAvailable())
            {
                if (action == WindowsKeys.ViewHotkey && key == viewKey) ToggleView();
                else if (action == WindowsKeys.Press && viewLocked) MappingKeyDown(key);
            }
        }
        catch (Exception error) { ReleaseAll(); status.Text = error.Message; }
    }

    protected override void WndProc(ref Message message)
    {
        if (HandleWindowFrame(ref message)) return;
        if (message.Msg == EnterSizeMove) SetWindowMoveInProgress(true);
        if (message.Msg == WindowsKeys.WindowMessage)
        {
            HandleWindowsKey((Keys)message.WParam.ToInt32(), message.LParam.ToInt32());
            return;
        }
        if (message.Msg == DeviceChanged)
        {
            HandlePortNotification(ref message);
            long change = message.WParam.ToInt64();
            if (change == DeviceNodesChanged || change == PortArrived || change == PortRemoved) ScheduleCaptureScan();
        }
        if (message.Msg == RawInputMessage && serial != null)
        {
            try
            {
                bool foreground = message.WParam == IntPtr.Zero && ActiveForm == this;
                bool enabled = MappingInputAvailable();
                if (enabled && (foreground || viewLocked))
                {
                    DrainReleasedMappings();
                    writer.SignalInputAlive();
                }
                ReadInput(message.LParam, foreground, enabled);
            }
            catch (Exception error) { ReleaseAll(); status.Text = error.Message; }
        }
        base.WndProc(ref message);
        if (message.Msg == ExitSizeMove) SetWindowMoveInProgress(false);
        if (message.Msg == SettingChangeMessage) RefreshMouseSpeed();
        if (message.Msg == SettingChangeMessage || message.Msg == 0x031A || message.Msg == 0x031E) RefreshWindowGlass();
    }

    void ReadInput(IntPtr handle, bool foreground, bool enabled)
    {
        uint size = 128;
        var received = GetRawInputData(handle, ReadRawInput, rawBuffer, ref size, RawHeaderSize);
        if (received < RawHeaderSize || received > 128) return;
        int data = (int)RawHeaderSize;
        switch (Marshal.ReadInt32(rawBuffer))
        {
            case 0:
                if (!enabled || received < RawHeaderSize + 20) return;
                if (viewLocked) lockedMousePackets++;
                int wheelDelta = Marshal.ReadInt16(rawBuffer, data + 6);
                int buttons = (ushort)Marshal.ReadInt16(rawBuffer, data + 4);
                bool wasPointer = pointerActive;
                if (buttons != 0) buttons = ReadMouseHotkeys(buttons, wheelDelta, foreground);
                // 键盘关闭消息可能抢在原始鼠标消息前。旧指针帧只处理抬起，不能转为新视角。
                if (!pointerActive && (wasPointer || pointerClosedAt.HasValue && BeforePointerClose(GetMessageTime())))
                {
                    ReadMappedMouse(buttons & 0x2AA, 0, 0, 0);
                    break;
                }
                if (pointerActive && (foreground || viewLocked)) { ReadPointerMouse(data, buttons, wheelDelta); break; }
                if (!foreground && !viewLocked) break;
                bool relative = (Marshal.ReadInt16(rawBuffer, data) & 1) == 0;
                ReadTimedMappedMouse(buttons, wheelDelta, relative ? Marshal.ReadInt32(rawBuffer, data + 12) : 0,
                    relative ? Marshal.ReadInt32(rawBuffer, data + 16) : 0, GetMessageTime());
                break;
            case 1:
                if (received < RawHeaderSize + 16) return;
                int scan = Marshal.ReadInt16(rawBuffer, data);
                int flags = Marshal.ReadInt16(rawBuffer, data + 2);
                int virtualKey = Marshal.ReadInt16(rawBuffer, data + 6);
                if (scan == 255 || virtualKey <= 0 || virtualKey >= 255 ||
                    (virtualKey == (int)Keys.ShiftKey && (flags & 2) != 0)) return;
                Keys code = DecodeKey((Keys)virtualKey, scan, (flags & 2) != 0);
                bool hooked = keyboardHook != null && keyboardHook.Installed;
                bool pressed = (flags & 1) == 0;
                if (hooked && (viewLocked || code == Keys.LWin || code == Keys.RWin || code == viewKey))
                {
                    // 前台消息独自建立的按下也可能只收到原始抬起。另一来源仍按住时不抢先释放。
                    if (!pressed && viewLocked && keyboardHook.ConfirmRawKeyUp(code, GetMessageTime()) &&
                        down.Contains(code)) MappingKeyUp(code);
                    return;
                }
                if ((!hooked && ReadViewKey(code, pressed, enabled)) || !enabled || (!foreground && !viewLocked)) break;
                if (pressed)
                {
                    if (!IsSpecialHotkey(code, pointerKey)) MappingKeyDown(code);
                }
                else MappingKeyUp(code);
                break;
        }
    }

    void ReadTimedMappedMouse(int buttons, int wheelDelta, int dx, int dy, int eventTime)
    {
        if (BeforePointerMotion(eventTime) && itemSelectionCount == 0) dx = dy = 0;
        ReadMappedMouse(buttons, wheelDelta, dx, dy);
    }

    void ReadMappedMouse(int buttons, int wheelDelta, int dx, int dy)
    {
        if (resumeViewAt >= 0) ResumePointerView(clock.ElapsedMilliseconds);
        if (viewLocked && (dx != 0 || dy != 0))
        {
            if (itemSelectionCount != 0) MoveItemSelection(dx, dy);
            else if (viewWire.Enabled) PublishMouseMotion(dx, dy);
        }
        if (buttons == 0) return;
        for (int button = 0; button < MouseNames.Length; button++)
        {
            if (viewLocked && (buttons & (1 << (button * 2))) != 0)
            {
                if (restoring != null) restoring.Release(MouseNames[button]);
                SendTap(MouseNames[button]);
            }
            if ((buttons & (2 << (button * 2))) != 0) ReleaseHeld(MouseNames[button]);
        }
        if (viewLocked && (buttons & RawScrollFlag) != 0) ReadMappingScroll(wheelDelta);
    }

    internal static Keys DecodeKey(Keys key, int scan, bool extended)
    {
        if (key == Keys.ShiftKey) return scan == 0x36 ? Keys.RShiftKey : Keys.LShiftKey;
        if (key == Keys.ControlKey) return extended ? Keys.RControlKey : Keys.LControlKey;
        if (key == Keys.Menu) return extended ? Keys.RMenu : Keys.LMenu;
        if (key == Keys.Return && extended) return NumPadEnterKey;
        if (extended || scan == 0) return key;
        switch (key)
        {
            case Keys.Insert: return Keys.NumPad0;
            case Keys.End: return Keys.NumPad1;
            case Keys.Down: return Keys.NumPad2;
            case Keys.PageDown: return Keys.NumPad3;
            case Keys.Left: return Keys.NumPad4;
            case Keys.Clear: return Keys.NumPad5;
            case Keys.Right: return Keys.NumPad6;
            case Keys.Home: return Keys.NumPad7;
            case Keys.Up: return Keys.NumPad8;
            case Keys.PageUp: return Keys.NumPad9;
            case Keys.Delete: return Keys.Decimal;
            default: return key;
        }
    }

    static string MappingKeyName(Keys key)
    {
        if (key == NumPadEnterKey) return "NumPadEnter";
        if (key == Keys.Return) return "Enter";
        return Enum.IsDefined(typeof(Keys), key) ? key.ToString() : "VK" + ((int)key).ToString("X2");
    }

    static int ScrollIndex(string name)
    {
        return Array.FindIndex(ScrollNames, option => string.Equals(option, name, StringComparison.OrdinalIgnoreCase));
    }

    static int ScrollNotches(ref int remainder, int delta)
    {
        int accumulated = remainder + delta;
        remainder = accumulated % ScrollDeltaPerNotch;
        return accumulated / ScrollDeltaPerNotch;
    }

    void ReadMappingScroll(int delta)
    {
        int steps = ScrollNotches(ref mappingScrollRemainder, delta);
        if (steps == 0) return;
        int direction = steps > 0 ? 0 : 1;
        if (!HasBinding(ScrollNames[direction])) return;
        if (!writer.SupportsScrollMappings)
        {
            status.Text = "滚轮映射需要通用固件 v42 或更新版本。";
            return;
        }
        pendingScrollNotches[direction] = (int)Math.Min(int.MaxValue, (long)pendingScrollNotches[direction] + Math.Abs(steps));
        AdvanceMappingScroll();
    }

    void AdvanceMappingScroll()
    {
        if (!viewLocked || pointerActive) return;
        for (int direction = 0; direction < ScrollNames.Length; direction++)
        {
            if (pendingScrollNotches[direction] == 0) continue;
            string key = ScrollNames[direction];
            List<string> ids;
            if (!bindingsByKey.TryGetValue(key, out ids)) { pendingScrollNotches[direction] = 0; continue; }
            if (FreeSlot() < 0 || ids.Exists(id => ContactSlot(KeyChannel(id)) >= 0) ||
                duplicateTaps.Exists(schedule => schedule.Key == key)) continue;
            --pendingScrollNotches[direction];
            SendTap(key);
        }
    }

    void ResetMappingScroll()
    {
        mappingScrollRemainder = 0;
        Array.Clear(pendingScrollNotches, 0, pendingScrollNotches.Length);
    }

    static string ReadEditorInput(Message message, out bool pressed, out bool repeated)
    {
        repeated = false;
        switch (message.Msg)
        {
            case 0x100: case 0x101: case 0x104: case 0x105:
                pressed = message.Msg == 0x100 || message.Msg == 0x104;
                var info = message.LParam.ToInt64();
                int virtualKey = message.WParam.ToInt32();
                int scan = (int)(info >> 16) & 255;
                repeated = pressed && (info & (1L << 30)) != 0;
                if (virtualKey <= 0 || virtualKey >= 255 || scan == 255) return null;
                return MappingKeyName(DecodeKey((Keys)virtualKey, scan, (info & (1L << 24)) != 0));
            case 0x201: case 0x202: case 0x203:
                pressed = message.Msg != 0x202;
                return MouseNames[0];
            case 0x204: case 0x205: case 0x206:
                pressed = message.Msg != 0x205;
                return MouseNames[1];
            case 0x207: case 0x208: case 0x209:
                pressed = message.Msg != 0x208;
                return MouseNames[2];
            case 0x20A:
                int delta = unchecked((short)(message.WParam.ToInt64() >> 16));
                pressed = delta != 0;
                return delta == 0 ? null : ScrollNames[delta > 0 ? 0 : 1];
            case 0x20B: case 0x20C: case 0x20D:
                pressed = message.Msg != 0x20C;
                int sideButton = (message.WParam.ToInt32() >> 16) & 0xFFFF;
                return sideButton == 1 || sideButton == 2 ? MouseNames[sideButton + 2] : null;
            default:
                pressed = false;
                return null;
        }
    }

    static ushort KeyChannel(string key)
    {
        int duplicate = DuplicateChannel(key);
        if (duplicate >= 0) return (ushort)duplicate;
        int mouse = Array.FindIndex(MouseNames, delegate(string name) { return name.Equals(key, StringComparison.OrdinalIgnoreCase); });
        if (mouse >= 0) return (ushort)(MouseBase + mouse);
        int scroll = ScrollIndex(key);
        if (scroll >= 0) return (ushort)(ScrollChannelBase + scroll);
        Keys code = ParseKeyboardName(key);
        if (code == NumPadEnterKey) return NumPadEnterChannel;
        if (code != Keys.None) return (ushort)(KeyboardBase + (int)code);
        throw new ArgumentException("无法分配该键位的通道。", "key");
    }

    static Keys ParseKeyboardName(string name)
    {
        switch (name.ToUpperInvariant())
        {
            case "LEFTSHIFT": case "LSHIFT": return Keys.LShiftKey;
            case "RIGHTSHIFT": case "RSHIFT": return Keys.RShiftKey;
            case "LEFTCTRL": case "LCTRL": case "LEFTCONTROL": return Keys.LControlKey;
            case "RIGHTCTRL": case "RCTRL": case "RIGHTCONTROL": return Keys.RControlKey;
            case "LEFTALT": case "LALT": return Keys.LMenu;
            case "RIGHTALT": case "RALT": return Keys.RMenu;
            case "NUMPADENTER": return NumPadEnterKey;
        }
        int raw;
        if (name.Length == 4 && name.StartsWith("VK", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(name.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out raw))
            return raw > 0 && raw < 255 ? (Keys)raw : Keys.None;
        Keys key;
        if (!Enum.TryParse(name, true, out key) || (int)key <= 0 || (int)key >= 255) return Keys.None;
        if (key == Keys.ShiftKey) return Keys.LShiftKey;
        if (key == Keys.ControlKey) return Keys.LControlKey;
        if (key == Keys.Menu) return Keys.LMenu;
        return key;
    }

    // 只消费明确的抬起，不用超时或 GetAsyncKeyState 推断被拦截的按键已松开。
    // 按键集合很小，移除时重新查找，避免在每个输入包上创建临时列表。
    void DrainReleasedMappings()
    {
        if (keyboardHook == null || !viewLocked) return;
        while (down.Count != 0)
        {
            Keys released = Keys.None;
            foreach (Keys key in down)
                if (keyboardHook.ReleaseObserved(key) && !keyboardHook.MappingDown(key, false))
                {
                    released = key;
                    break;
                }
            if (released == Keys.None) return;
            MappingKeyUp(released);
        }
    }

    bool AcceptMappingKey(Keys key)
    {
        if (!down.Add(key)) return false;
        if (keyboardHook != null) keyboardHook.AcceptMapping(key);
        return true;
    }

    void MappingKeyUp(Keys key)
    {
        if (keyboardHook != null) keyboardHook.ForgetMapping(key);
        if (!down.Remove(key)) return;
        string name = MappingKeyName(key);
        ReleasePointerAction(name, clock.ElapsedMilliseconds);
        Keys direction;
        if (TryWheelDirection(key, out direction))
        {
            if (pointerPause != null) pointerPause.Directions.Remove(direction);
            if (restoring != null) restoring.Directions.Remove(direction);
            if (activeDirections.Contains(direction))
            {
                PublishDirectionKey(direction, false);
                UpdateJoystickDirection();
            }
        }
        if (joystickHoldToRun && key == joystickSwitchKey)
        {
            if (pointerPause != null) pointerPause.RunHeld = false;
            if (restoring != null) restoring.RunHeld = false;
            SetJoystickRunning(false);
        }
        ReleaseHeld(name);
    }

    static bool ControlHeld()
    {
        return WindowsKeys.KeyDown(Keys.ControlKey) || keyboardCapture != null && keyboardCapture.ControlHeld;
    }

    void MappingKeyDown(Keys key)
    {
        if (viewLocked) lockedKeyPresses++;
        string name = MappingKeyName(key);
        PointerKeyAction pointerAction;
        bool pointerControl = IsSpecialHotkey(key, pointerKey);
        Keys direction;
        bool wheel = TryWheelDirection(key, out direction) && joystickEnabled;
        bool switchRadius = joystickEnabled && key == joystickSwitchKey && key != Keys.None;
        if (!pointerControl && !wheel && !switchRadius && !HasBinding(name)) return;
        // 抬起通知丢失后再次按下，先结束旧动作，避免被 down 去重吞掉。
        if (keyboardHook != null && down.Contains(key) && keyboardHook.ReleaseObserved(key))
            MappingKeyUp(key);
        if (!AcceptMappingKey(key)) return;
        if (pointerControl) TogglePointer();
        else if ((viewLocked || pointerActive) && pointerActions.TryGetValue(name, out pointerAction))
        {
            int delay = SampleItemHoldMs(name);
            // 先清旧映射或停止指针，再发布这一次独立按键。关闭键先取槽，余下按住键随后恢复。
            bool closingPointer = pointerAction == PointerKeyAction.Close && delay <= 0 && pointerActive;
            bool harmonyClose = closingPointer && harmonyPenActive;
            bool androidClose = closingPointer && androidUsbPointerActive;
            if (closingPointer) StopPointer();
            else if (delay <= 0 && pointerAction == PointerKeyAction.Open) OpenPointerFromKey();
            if (viewLocked)
            {
                var touch = StartMappedTouch(name, itemHoldMs: delay, harmonyClose: harmonyClose);
                if (androidClose && touch != null && !touch.Held) writer.MarkAndroidCloseTap();
            }
            if (closingPointer) ResumePointerMappings();
            if (delay > 0) PressPointerAction(name, pointerAction, clock.ElapsedMilliseconds, delay);
        }
        else if (!viewLocked) return;
        else if (pointerActive)
        {
            if (wheel && pointerPause != null) pointerPause.Directions.Add(direction);
            else if (!switchRadius) RememberPointerHold(name);
        }
        else if (wheel)
        {
            PublishDirectionKey(direction, true);
            UpdateJoystickDirection();
        }
        else if (switchRadius) SetJoystickRunning(joystickHoldToRun || !joystickRunning);
        else SendTap(name);
    }

    void HandleWindowMappingKey(Keys key, bool pressed)
    {
        // 另一来源仍接管该键时，窗口中重复的抬起不能结束它。
        if (!pressed && keyboardHook != null && keyboardHook.MappingDown(key, false)) return;
        HandleWindowsKey(key, pressed ? WindowsKeys.Press : WindowsKeys.Release);
        if (pressed && down.Contains(key) && keyboardHook != null)
            keyboardHook.AcceptWindowPress(key);
    }

    bool IMessageFilter.PreFilterMessage(ref Message message)
    {
        bool pressed = message.Msg == 0x100 || message.Msg == 0x104;
        bool mouse = message.Msg >= 0x200 && message.Msg <= 0x20E;
        if (!mouse && !pressed && message.Msg != 0x101 && message.Msg != 0x105) return false;
        if (serial == null || backdropCount != 0 || ActiveForm != this) return false;
        if (mouse) return FilterMouseHotkeyMessage(message) || cursorCaptured;
        int virtualKey = message.WParam.ToInt32();
        if (virtualKey <= 0 || virtualKey >= 255) return false;
        long flags = message.LParam.ToInt64();
        var key = DecodeKey((Keys)virtualKey, (int)(flags >> 16) & 255, (flags & (1L << 24)) != 0);
        bool repeat = (flags & (1L << 30)) != 0;
        if (IsSpecialHotkey(key, viewKey))
        {
            // 主窗口在前台时交给 WinForms 处理视角热键，在其他窗口中由钩子处理。
            if (pressed && !repeat && MappingInputAvailable() && keyboardHook != null && keyboardHook.Installed)
                ToggleView();
            return true;
        }
        if (viewLocked && MappingInputAvailable())
        {
            // 钩子会拦截它转发的事件。到达 WinForms 的键盘事件仍可在这里映射。
            if (key != Keys.Packet && key != Keys.ProcessKey && (!pressed || !repeat))
                HandleWindowMappingKey(key, pressed);
            return true;
        }
        if (HandleKeyboardHotkey(key, pressed, repeat)) return true;
        string name = MappingKeyName(key);
        return (viewLocked || pointerActive) && pointerActions.ContainsKey(name) || viewLocked && !pointerActive &&
            (joystickEnabled && (key == joystickSwitchKey || DirectionKey(key)) || HasBinding(name));
    }

    void PublishDirectionKey(Keys key, bool active)
    {
        ushort channel = (ushort)(KeyboardBase + (int)key);
        if (active)
        {
            activeDirections.Add(key);
            ushort next = unchecked((ushort)(contactGeneration[channel] + 1));
            contactGeneration[channel] = next == 0 ? (ushort)1 : next;
        }
        else activeDirections.Remove(key);
        if (writer != null)
            writer.Publish(channel, new WireContact { Direction = true, Active = active,
                Generation = contactGeneration[channel] }, null);
    }

    void PostBridgeCallback(SerialPort connection, Action action)
    {
        try
        {
            BeginInvoke(new MethodInvoker(delegate { if (serial == connection) action(); }));
        }
        catch (InvalidOperationException) {}
    }

    static int TouchAxis(int value) { return (int)Math.Round(value * 4096.0 / 32767); }

    static Point RotateMapping(Point point, int angle)
    {
        switch (angle)
        {
            case 90: return new Point(32767 - point.Y, point.X);
            case 180: return new Point(32767 - point.X, 32767 - point.Y);
            case 270: return new Point(point.Y, 32767 - point.X);
            default: return point;
        }
    }

    static WireContact ToWire(ActiveTouch touch, ushort generation, int angle, bool precise = false, ScreenCrop crop = default(ScreenCrop))
    {
        if (touch == null) return new WireContact { Generation = generation };
        var point = crop.ToWirePoint(touch.Current, angle);
        var origin = crop.ToWirePoint(touch.WireOrigin, angle);
        return new WireContact { Active = true, Generation = generation, Precise = precise,
            X = (ushort)(precise ? point.X : TouchAxis(point.X)), Y = (ushort)(precise ? point.Y : TouchAxis(point.Y)),
            StartX = (ushort)(precise ? origin.X : TouchAxis(origin.X)), StartY = (ushort)(precise ? origin.Y : TouchAxis(origin.Y)),
            Finish = touch.SwipeComplete,
            Lease = (ushort)(!touch.Held ? touch.Lifetime : 0) };
    }

    void PublishContact(int slot)
    {
        var touch = touches[slot];
        ushort channel = touch.ChannelId;
        if (touch.Generation == 0)
        {
            var next = unchecked((ushort)(contactGeneration[channel] + 1));
            touch.Generation = contactGeneration[channel] = next == 0 ? (ushort)1 : next;
            touch.WireOrigin = touch.Current;
        }
        bool precise = writer.SupportsPreciseContacts && touch.Held && channel == JoystickChannel;
        writer.Publish(channel, ToWire(touch, touch.Generation, mappingRotation, precise, screenCrop), touch);
    }

    void ReleaseContact(int slot)
    {
        var touch = ForgetTouch(slot);
        if (writer != null && touch != null && touch.Held)
            writer.Publish(touch.ChannelId, ToWire(null, touch.Generation, mappingRotation), null);
    }

    ActiveTouch ForgetTouch(int slot)
    {
        var touch = touches[slot];
        touches[slot] = null;
        if (touch != null && touch.ItemHoldMs >= 0)
        {
            itemSelectionCount--;
            RestoreIdleCursor();
        }
        return touch;
    }

    int FreeSlot()
    {
        for (int slot = 1; slot < touches.Length; slot++)
            if (touches[slot] == null) return slot;
        return !viewLocked && touches[ViewSlot] == null ? ViewSlot : -1;
    }

    bool UsingLegacyAndroidTouch { get { return UsesAndroidTouch && writer != null && !writer.SupportsAndroid; } }

    // 只让短通知自动消失，错误详情仍可悬停查看。
    void ShowCanvasNotice(string text)
    {
        status.Text = text;
        noticeTimer.Stop();
        noticeTimer.Start();
    }

    void ShowLockNotice()
    {
        ShowCanvasNotice("已开始映射");
        activityStatus.Text = "鼠标左右键已放行。按 " + HotkeyText(viewKey) + " 解锁。";
    }

    void StartView()
    {
        if (!HasScreenSize) { status.Text = "请先设置屏幕尺寸，再启用映射。"; return; }
        if (touches[ViewSlot] != null) { status.Text = "请先松开占用视角通道的触点。"; return; }
        try
        {
            if (!rawViewReady) throw new IOException("Windows 未能注册原始鼠标输入。");
            if (keyboardHook == null || !keyboardHook.Installed) throw new IOException("Windows 键盘接管未启动，请重启 POne。");
            if (!keyboardHook.MouseInstalled) throw new IOException("Windows 鼠标接管未启动，请重启 POne。");
            viewLocked = true;
            HideMarkerEditor();
            preview.Invalidate();
            CaptureMappingCursor();
            StopPointer(false);
            RefreshMouseSpeed();
            SyncViewTransmission();
            lockedKeyPresses = lockedMousePackets = 0;
            ShowLockNotice();
        }
        catch (Exception error) { ReleaseAll(); status.Text = error.Message; }
    }

    void SyncViewTransmission(bool returningFromPointer = false)
    {
        RefreshWindowsKeys();
        bool sendView = viewPresent && viewLocked && !pointerActive && resumeViewAt < 0;
        if (viewWire.Enabled == sendView) return;
        viewPointerRemainderX = viewPointerRemainderY = 0;
        if (sendView)
        {
            var startRegion = ViewRegion();
            ushort session = unchecked((ushort)(viewWire.Session + 1));
            viewWire = new WireView { Session = session == 0 ? (ushort)1 : session,
                Enabled = true, StartRegionOnly = true, AdaptiveMotion = true,
                Bounds = ToViewBounds(startRegion, mappingRotation, screenCrop) };
            // 旧固件自行抽取落点，改用以设置中心为原点的普通滑动。
            if (!writer.FixedViewStart || (AndroidMirror && (screenCrop.ScaleX < 1 || screenCrop.ScaleY < 1)))
                viewWire.MirrorFrame = ToViewBounds(FullView, mappingRotation, screenCrop);
        }
        else
        {
            viewWire.Enabled = false;
            viewWire.TotalX = viewWire.TotalY = 0;
        }
        PublishTouchCompatibility(returningFromPointer);
    }

    void RestoreCursor()
    {
        if (viewLocked)
        {
            viewLocked = false;
            SyncViewTransmission();
            preview.Invalidate();
        }
        RestoreIdleCursor();
    }

    void StopView()
    {
        if (!viewLocked) return;
        try
        {
            ReleaseAll();
            if (writer != null) writer.ClearTouches();
            ShowCanvasNotice("映射已暂停。");
            activityStatus.Text = string.Format("本次收到键盘按下 {0} 次，鼠标输入 {1} 包。", lockedKeyPresses, lockedMousePackets);
        }
        catch (Exception error) { ReleaseAll(); status.Text = error.Message; }
    }

    void ReleaseAll()
    {
        activityStatus.Text = string.Empty;
        pointerPause = null;
        down.Clear();
        if (keyboardHook != null) keyboardHook.ResetMappings();
        ResetMappingScroll();
        waitingHolds.Clear();
        duplicateTaps.Clear();
        pendingPointerActions.Clear();
        StopPointer(false);
        try
        {
            foreach (var key in new List<Keys>(activeDirections)) PublishDirectionKey(key, false);
            for (int slot = 0; slot < touches.Length; slot++)
                if (touches[slot] != null) ReleaseContact(slot);
        }
        catch (Exception error) { status.Text = error.Message; }
        if (joystickSlot >= 0)
        {
            joystickSlot = -1;
            InvalidateJoystickPreview();
        }
        if (joystickHoldToRun && joystickRunning)
        {
            joystickRunning = false;
            preview.Invalidate();
        }
        itemSelectionCount = 0;
        RestoreCursor();
    }

    void ReleaseHeld(string key)
    {
        if (pointerPause != null) pointerPause.Release(key);
        if (restoring != null) restoring.Release(key);
        if (serial == null) return;
        waitingHolds.RemoveAll(hold => string.Equals(PhysicalKeyName(hold.Key), key, StringComparison.OrdinalIgnoreCase));
        try
        {
            for (int slot = 0; slot < touches.Length; slot++)
            {
                var touch = touches[slot];
                if (touch == null || !touch.Held || touch.Key == null ||
                    !StringComparer.OrdinalIgnoreCase.Equals(PhysicalKeyName(touch.Key), key)) continue;
                if (touch.ItemHoldMs >= 0 && ItemSelectionReady(System.Threading.Interlocked.Read(ref touch.Started),
                    clock.ElapsedMilliseconds, touch.ItemHoldMs))
                {
                    touch.SwipeComplete = true;
                    PublishContact(slot);
                    ForgetTouch(slot);
                    activityStatus.Text = pointerActive ? "已结束滑选，指针仍可使用。" : viewLocked ? "视角已锁定。" : "已结束滑选。";
                }
                else ReleaseContact(slot);
            }
        }
        catch (Exception error) { ReleaseAll(); status.Text = error.Message; }
    }

    static Point JoystickEndpoint(Point center, double radius, Size screen, int dx, int dy)
    {
        var length = Math.Max(1.0, Math.Sqrt(dx * dx + dy * dy));
        return OffsetScreenPoint(center, screen, dx * radius / length, dy * radius / length);
    }

    static Point OffsetScreenPoint(Point center, Size screen, double dx, double dy)
    {
        int x = center.X + (int)Math.Round(dx * 32767 / (screen.Width - 1));
        int y = center.Y + (int)Math.Round(dy * 32767 / (screen.Height - 1));
        return new Point(Math.Max(0, Math.Min(32767, x)), Math.Max(0, Math.Min(32767, y)));
    }

    static int JoystickAxisInset(int pixels, int extent, int wireMaximum)
    {
        double steps = Math.Ceiling(pixels * (double)wireMaximum / (extent - 1));
        return Math.Min(16383, (int)Math.Ceiling(steps * 32767 / wireMaximum));
    }

    static Point WithinJoystickInset(Point point, Size inset)
    {
        return new Point(Math.Max(inset.Width, Math.Min(32767 - inset.Width, point.X)),
            Math.Max(inset.Height, Math.Min(32767 - inset.Height, point.Y)));
    }

    Point SampleJoystickPosition(double progress)
    {
        if (progress <= 0) return joystickFrom;
        if (progress >= 1) return joystickTarget;
        return new Point((int)Math.Round(joystickFrom.X + (joystickTarget.X - joystickFrom.X) * progress),
            (int)Math.Round(joystickFrom.Y + (joystickTarget.Y - joystickFrom.Y) * progress));
    }

    static int JoystickTravelDuration(int activeRadius, int walkingRadius)
    {
        double ratio = (double)activeRadius / walkingRadius;
        // 以行走时长为基准，缩短较大半径增加的额外时间。
        double basis = JoystickBaseDurationMs * (ratio > 1 ? 1 + (ratio - 1) * 0.4 : ratio);
        return Math.Max(1, (int)Math.Round(basis));
    }

    void UpdateJoystickDirection()
    {
        if (serial == null) return;
        try
        {
            if (activeDirections.Count == 0)
            {
                if (joystickSlot < 0) return;
                ReleaseContact(joystickSlot);
                joystickSlot = -1;
                InvalidateJoystickPreview();
                return;
            }
            if (joystickSlot < 0)
            {
                joystickSlot = FreeSlot();
                if (joystickSlot < 0) { status.Text = "没有空闲触点可用于轮盘。"; return; }
                // 每次触控只按 20 像素基准取一次留边，方向和半径变化时继续沿用。
                const int margin = 20;
                int wireMaximum = writer.SupportsPreciseContacts ? 32767 : 4096;
                joystickScreenInset = new Size(JoystickAxisInset(margin, screenPixels.Width, wireMaximum),
                    JoystickAxisInset(margin, screenPixels.Height, wireMaximum));
                var start = WithinJoystickInset(joystickCenter, joystickScreenInset);
                touches[joystickSlot] = new ActiveTouch { ChannelId = JoystickChannel, Start = start,
                    Current = start, Held = true };
                PublishContact(joystickSlot);
                joystickStrokeRadius = 0;
            }
            int dx = (activeDirections.Contains(Keys.D) ? 1 : 0) - (activeDirections.Contains(Keys.A) ? 1 : 0);
            int dy = (activeDirections.Contains(Keys.S) ? 1 : 0) - (activeDirections.Contains(Keys.W) ? 1 : 0);
            var direction = new Point(dx, dy);
            double radius = ActiveJoystickRadius;
            if (joystickDirection == direction && joystickStrokeRadius == radius) return;
            joystickDirection = direction;
            joystickStrokeRadius = radius;
            var touch = touches[joystickSlot];
            long now = clock.ElapsedMilliseconds;
            joystickFrom = touch.Current;
            joystickTarget = direction.IsEmpty ? ActiveJoystickCenter :
                WithinJoystickInset(JoystickEndpoint(ActiveJoystickCenter, radius, screenPixels, dx, dy), joystickScreenInset);
            joystickTurn = now;
            joystickDuration = JoystickTravelDuration(JoystickLayoutRadius, joystickRadius);
            InvalidateJoystickPreview();
        }
        catch (Exception error) { ReleaseAll(); status.Text = error.Message; }
    }

    void SetJoystickRunning(bool running)
    {
        if (joystickRunning == running) return;
        joystickRunning = running;
        if (joystickSlot >= 0) UpdateJoystickDirection();
        preview.Invalidate();
        activityStatus.Text = string.Format("轮盘 · {0} · {1:0.##} 像素", joystickRunning ? "奔跑" : "走路", ActiveJoystickRadius);
    }

    void AdvanceJoystick(long now)
    {
        if (joystickSlot < 0) return;
        var touch = touches[joystickSlot];
        var next = SampleJoystickPosition((now - joystickTurn) / (double)joystickDuration);
        if (touch.Current != next)
        {
            touch.Current = next;
            PublishContact(joystickSlot);
        }
    }

    void ResetJoystickPreview()
    {
        lastWheelPreviewBounds = Rectangle.Empty;
    }

    void InvalidateJoystickPreview()
    {
        if (!joystickPresent || WindowState == FormWindowState.Minimized) return;
        // 仅在方向、半径或按下状态改变时重绘，不跟随触点逐帧刷新。
        var current = WheelBounds(PreviewBounds());
        var dirty = lastWheelPreviewBounds.IsEmpty ? current : Rectangle.Union(lastWheelPreviewBounds, current);
        lastWheelPreviewBounds = current;
        preview.Invalidate(Rectangle.Inflate(dirty, 16, 16));
    }

    bool JoystickSwitchAllowed(Keys key, Keys[] directions, Dictionary<string, Point> mapped)
    {
        if ((int)key <= 6 || key == viewKey || key == pointerKey || Array.IndexOf(directions, key) >= 0) return false;
        string name = MappingKeyName(key);
        foreach (string id in mapped.Keys)
            if (StringComparer.OrdinalIgnoreCase.Equals(PhysicalKeyName(id), name)) return false;
        return true;
    }

    int JoystickFieldPixels(int storedRadius)
    {
        return Math.Max(1, (int)Math.Round(LayoutPixels(storedRadius)));
    }

    int EditedJoystickRadius(int pixels, int storedRadius)
    {
        // 确认其他设置时不能将只读显示时的像素舍入写回原始半径。
        if (pixels == JoystickFieldPixels(storedRadius)) return storedRadius;
        return Math.Max(1, Math.Min(4096, (int)Math.Round(pixels / LayoutPixels(1))));
    }

    bool WheelGapValid(int walkPixels, int runPixels)
    {
        int walk = EditedJoystickRadius(walkPixels, joystickRadius);
        int run = EditedJoystickRadius(runPixels, joystickRunRadius);
        return (walk == joystickRadius && run == joystickRunRadius) ||
            run - walk >= MinimumWheelGap(LayoutPixels(1));
    }

    void EditJoystick(object sender, EventArgs e)
    {
        using (var dialog = new RoundedDialog("轮盘", Font, new Size(548, 306), spacious: true))
        {
            Func<string, int, int, int, int, int, NumericField> addField =
                delegate(string caption, int left, int top, int value, int max, int min)
                {
                    var field = new NumericField(value, min, max)
                        { Bounds = new Rectangle(left + 132, top, 106, 36), AccessibleName = caption };
                    dialog.Body.Controls.Add(field);
                    var face = field.FieldFace;
                    dialog.Body.Controls.Add(new Label { Text = caption,
                        Bounds = new Rectangle(left, top + face.Top, 124, face.Height + 1), TextAlign = ContentAlignment.MiddleLeft });
                    return field;
                };
            int maxRadius = JoystickFieldPixels(4096);
            var walk = addField("走路半径（像素）", 28, 18, JoystickFieldPixels(joystickRadius), maxRadius, 1);
            var run = addField("奔跑半径（像素）", 282, 18, JoystickFieldPixels(joystickRunRadius), maxRadius, 1);
            var mode = new SoftComboBox { Bounds = new Rectangle(414, 64, 106, 36), AccessibleName = "奔跑方式" };
            mode.Items.AddRange(new[] { "点击切换", "按住奔跑" });
            mode.SelectedIndex = joystickHoldToRun ? 1 : 0;
            var listen = new SoftButton { Text = "读取奔跑键", Bounds = new Rectangle(28, 116, 130, 38) };
            var clear = new SoftButton { Text = "清除", Bounds = new Rectangle(443, 116, 77, 38) };
            var switchKey = joystickSwitchKey;
            var directions = (Keys[])directionBindings.Clone();
            var directionButtons = new SoftButton[directions.Length];
            int readingDirection = -1;
            var hint = new Label { Text = switchKey == Keys.None ? "未绑定" : MappingKeyName(switchKey),
                Bounds = new Rectangle(172, 116, 249, 38), TextAlign = ContentAlignment.MiddleLeft, ForeColor = SecondaryInk };
            var reader = new KeyReader(dialog, delegate(string name)
            {
                var candidate = ParseKeyboardName(name);
                if (readingDirection >= 0)
                {
                    int existing = Array.IndexOf(directions, candidate);
                    if (!DirectionKeyAllowed(candidate, switchKey) || (existing >= 0 && existing != readingDirection))
                    {
                        hint.Text = "请选未占用的方向键。";
                        return;
                    }
                    directions[readingDirection] = candidate;
                    directionButtons[readingDirection].Text = MarkerName(name);
                    hint.Text = switchKey == Keys.None ? "未绑定" : MappingKeyName(switchKey);
                    return;
                }
                if (!JoystickSwitchAllowed(candidate, directions, mapping))
                {
                    hint.Text = "请选未占用的键盘键。";
                    return;
                }
                switchKey = candidate;
                hint.Text = MappingKeyName(candidate);
            });
            listen.Click += delegate { readingDirection = -1; reader.Arm(); hint.Text = "请按一个键盘键。"; };
            clear.Click += delegate { switchKey = Keys.None; hint.Text = "未绑定"; };
            string[] directionLabels = { "上", "下", "左", "右" };
            for (int i = 0; i < directions.Length; i++)
            {
                int direction = i;
                int left = 28 + i * 127;
                dialog.Body.Controls.Add(new Label { Text = directionLabels[i],
                    Bounds = new Rectangle(left, 168, 111, 24), TextAlign = ContentAlignment.MiddleCenter });
                directionButtons[i] = AddButton(dialog.Body, MarkerName(MappingKeyName(directions[i])), left, 195, 111, delegate
                {
                    readingDirection = direction;
                    hint.Text = "请按下要绑定的" + directionLabels[direction] + "方向键。";
                    reader.Arm();
                });
                directionButtons[i].AccessibleName = "绑定" + directionLabels[i] + "方向";
                directionButtons[i].Tone = ButtonTone.Icon;
                directionButtons[i].Height = 40;
                directionButtons[i].TabStop = true;
            }
            var okay = new SoftButton { Text = "确定", DialogResult = DialogResult.OK, Bounds = new Rectangle(292, 251, 108, 42) };
            var cancel = new SoftButton { Text = "取消", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(412, 251, 108, 42) };
            dialog.Body.Controls.AddRange(new Control[]
            {
                new Label { Text = mode.AccessibleName, Bounds = new Rectangle(282, 64, 124, 31),
                    TextAlign = ContentAlignment.MiddleLeft }, mode,
                listen, hint, clear,
                okay, cancel
            });
            dialog.AcceptButton = okay;
            dialog.CancelButton = cancel;
            StyleDialog(dialog, okay);
            dialog.FormClosing += delegate(object owner, FormClosingEventArgs args)
            {
                if (args.Cancel || dialog.DialogResult != DialogResult.OK ||
                    WheelGapValid(walk.Value, run.Value)) return;
                hint.Text = "奔跑半径需比走路大至少 " + WheelGapPixels + " 像素。";
                dialog.DialogResult = DialogResult.None;
                args.Cancel = true;
            };
            Application.AddMessageFilter(reader);
            DialogResult result;
            try { result = dialog.ShowDialog(this); }
            finally { Application.RemoveMessageFilter(reader); }
            if (result != DialogResult.OK) return;
            ResetJoystickPreview();
            directionBindings = directions;
            joystickRadius = EditedJoystickRadius(walk.Value, joystickRadius);
            joystickRunRadius = EditedJoystickRadius(run.Value, joystickRunRadius);
            joystickSwitchKey = switchKey;
            joystickHoldToRun = mode.SelectedIndex == 1;
            joystickRunning = false;
            RefreshInputHotkeys();
            PublishTouchCompatibility();
            preview.Invalidate();
            activityStatus.Text = "轮盘设置已更新。";
            QueueProfileSave();
        }
    }

    void LoadJoystick(string content, Dictionary<string, Point> mapped)
    {
        ResetJoystickPreview();
        var value = Regex.Match(content, @"(?im)^\[Joystick\][ \t]*\r?\nSettings=([01]),(\d{1,5}),(\d{1,5}),(\d{1,4})[ \t]*\r?$");
        joystickEnabled = false;
        joystickCenter = new Point(5898, 24903);
        joystickRadius = 115;
        joystickRunRadius = 172;
        joystickSwitchKey = Keys.None;
        joystickHoldToRun = false;
        joystickRunning = false;
        if (value.Success)
        {
            int x = int.Parse(value.Groups[2].Value), y = int.Parse(value.Groups[3].Value);
            int radius = int.Parse(value.Groups[4].Value);
            if (x <= 32767 && y <= 32767 && radius >= 1 && radius <= 4096)
            {
                joystickCenter = new Point(x, y);
                joystickRadius = radius;
                joystickRunRadius = Math.Min(4096, (int)Math.Round(radius * 1.5));
                joystickEnabled = value.Groups[1].Value == "1";
            }
        }
        string section = Regex.Match(content, @"(?im)^\[JoystickMotion\][ \t]*\r?\n([^\[]*)").Groups[1].Value;
        var motion = Regex.Match(section, @"(?im)^Settings=(\d{1,4}),(\d{1,3}),([A-Z0-9]*)[ \t]*\r?$");
        if (!motion.Success) return;
        int run = int.Parse(motion.Groups[1].Value);
        if (run >= 1 && run <= 4096) joystickRunRadius = run;
        var key = ParseKeyboardName(motion.Groups[3].Value);
        if (JoystickSwitchAllowed(key, directionBindings, mapped)) joystickSwitchKey = key;
        joystickHoldToRun = Regex.IsMatch(section, @"(?im)^RunMode=Hold[ \t]*\r?$");
    }

    void PaintJoystick(Graphics graphics, Rectangle area)
    {
        GraphicsState state = null;
        try
        {
            state = graphics.Save();
            graphics.SetClip(area, CombineMode.Intersect);
            PaintJoystickContents(graphics, area);
        }
        catch (OutOfMemoryException) { }
        catch (ExternalException) { }
        finally { if (state != null) graphics.Restore(state); }
    }

    void PaintJoystickContents(Graphics graphics, Rectangle area)
    {
        var center = MarkerPosition(ActiveJoystickCenter, area);
        var radii = JoystickRadii(area);
        float rx = radii.Width, ry = radii.Height;
        Color rimColor = !joystickEnabled ? SecondaryInk : joystickRunning ? ThemedColor(0x0E7B55, 0x73DDB6) : Accent;
        float run = JoystickRunPreviewRadius(area);
        using (var fill = new SolidBrush(Color.FromArgb(33, rimColor)))
            graphics.FillEllipse(fill, center.X - rx, center.Y - ry, 2 * rx, 2 * ry);
        // 两条边界始终对应同一半径，奔跑时仍能找到走路圈。
        float walk = (float)(joystickRadius * LayoutPreviewScale(area));
        if (Math.Abs(walk - run) > 0.5f)
            using (var rim = new Pen(Color.FromArgb(190, rimColor), 1.4f))
                graphics.DrawEllipse(rim, center.X - walk, center.Y - walk, 2 * walk, 2 * walk);
        Color guide = SystemInformation.HighContrast ? SystemColors.WindowText :
            Color.FromArgb(joystickRunning ? 210 : 155, rimColor);
        using (var ring = new Pen(guide, 1.5f) { DashPattern = new[] { 4f, 3.25f }, DashCap = DashCap.Round })
            graphics.DrawEllipse(ring, center.X - run, center.Y - run, 2 * run, 2 * run);
        int size = Math.Max(13, Math.Min(22, (int)Math.Round(Math.Min(rx, ry) * 0.60)));
        int dx = Math.Max(12, (int)Math.Round(rx * 0.62)), dy = Math.Max(12, (int)Math.Round(ry * 0.62));
        PaintWheelDirection(graphics, Keys.W, center.X, center.Y - dy, size);
        PaintWheelDirection(graphics, Keys.S, center.X, center.Y + dy, size);
        PaintWheelDirection(graphics, Keys.A, center.X - dx, center.Y, size);
        PaintWheelDirection(graphics, Keys.D, center.X + dx, center.Y, size);
    }

    void PaintWheelDirection(Graphics graphics, Keys key, int x, int y, int size)
    {
        var bounds = new Rectangle(x - size / 2, y - size / 2, size, size);
        bool pressed = activeDirections.Contains(key);
        using (var outline = RoundedPath(bounds, 5))
        using (var fill = new SolidBrush(pressed ? Accent : Color.FromArgb(joystickEnabled ? 211 : 132, SurfaceColor)))
            graphics.FillPath(fill, outline);
        string label = MarkerName(MappingKeyName(directionBindings[Array.IndexOf(DefaultDirections, key)]));
        PaintKeyLabel(graphics, label, bounds, pressed ? ThemedColor(0xFFFFFF, 0x141A24) : joystickEnabled ? Ink : SecondaryInk,
            Math.Max(10, size * 2 / 3));
    }

    float JoystickRunPreviewRadius(Rectangle area)
    {
        return (float)(joystickRunRadius * LayoutPreviewScale(area));
    }

    SizeF JoystickRadii(Rectangle area)
    {
        float radius = (float)(JoystickLayoutRadius * LayoutPreviewScale(area));
        return new SizeF(radius, radius);
    }

    bool InJoystick(Point location, Rectangle area)
    {
        if (!joystickPresent || !area.Contains(location)) return false;
        var center = MarkerPosition(ActiveJoystickCenter, area);
        var radii = JoystickRadii(area);
        double dx = (location.X - center.X) / Math.Max(20, radii.Width);
        double dy = (location.Y - center.Y) / Math.Max(20, radii.Height);
        return dx * dx + dy * dy <= 1;
    }

    void StartFrameScheduler()
    {
        if (frameTimer != null) return;
        fineClock = timeBeginPeriod(1) == 0;
        frameTimer = new System.Threading.Timer(QueueFrame, null, 0, 4);
    }

    void StopFrameScheduler()
    {
        var timer = frameTimer;
        frameTimer = null;
        if (timer != null) timer.Dispose();
        if (fineClock) { timeEndPeriod(1); fineClock = false; }
    }

    void QueueFrame(object unused)
    {
        if (System.Threading.Interlocked.Exchange(ref frameCallbackQueued, 1) != 0) return;
        try
        {
            BeginInvoke(dispatchFrame);
        }
        catch (InvalidOperationException)
        {
            System.Threading.Interlocked.Exchange(ref frameCallbackQueued, 0);
        }
    }

    void DispatchFrame()
    {
        try { UpdateView(this, EventArgs.Empty); }
        finally { System.Threading.Interlocked.Exchange(ref frameCallbackQueued, 0); }
    }

    static Point ViewDelta(int dx, int dy, Size screen, int gain, int angle, ScreenCrop crop)
    {
        double remainderX = 0, remainderY = 0;
        return ViewDelta(dx, dy, screen, gain, angle, crop, ref remainderX, ref remainderY);
    }

    static Point ViewDelta(int dx, int dy, Size screen, double gain, int angle, ScreenCrop crop,
        ref double remainderX, ref double remainderY)
    {
        double scale = 4096.0 * 256 * (gain / 100.0);
        int x = ViewAxisDelta(dx, scale * crop.ScaleX, screen.Width, ref remainderX);
        int y = ViewAxisDelta(dy, scale * crop.ScaleY, screen.Height, ref remainderY);
        switch (angle)
        {
            case 90: return new Point(-y, x);
            case 180: return new Point(-x, -y);
            case 270: return new Point(y, -x);
            default: return new Point(x, y);
        }
    }

    static int ViewAxisDelta(int movement, double scale, int extent, ref double remainder)
    {
        double total = movement * scale / (extent - 1) + remainder;
        double rounded = Math.Round(total);
        int delta = (int)Math.Max(-int.MaxValue, Math.Min(int.MaxValue, rounded));
        remainder = rounded == delta ? total - delta : 0;
        return delta;
    }

    static Size ViewMotionSize(Size current, Size reference)
    {
        if (reference.IsEmpty) return current;
        bool axisChanged = current.Width > current.Height && reference.Width < reference.Height ||
            current.Width < current.Height && reference.Width > reference.Height;
        return axisChanged ? new Size(reference.Height, reference.Width) : reference;
    }

    static Rectangle ToViewBounds(Rectangle bounds, int angle, ScreenCrop crop)
    {
        var a = crop.ToWirePoint(bounds.Location, angle);
        var b = crop.ToWirePoint(new Point(bounds.Right, bounds.Bottom), angle);
        int left = Math.Min(4095, TouchAxis(Math.Min(a.X, b.X)));
        int top = Math.Min(4095, TouchAxis(Math.Min(a.Y, b.Y)));
        int right = Math.Max(left + 1, TouchAxis(Math.Max(a.X, b.X)));
        int bottom = Math.Max(top + 1, TouchAxis(Math.Max(a.Y, b.Y)));
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    double ScreenDistance(Point a, Point b)
    {
        double dx = (a.X - b.X) * (screenPixels.Width - 1) / 32767.0;
        double dy = (a.Y - b.Y) * (screenPixels.Height - 1) / 32767.0;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    Point FindFourthPoint()
    {
        double scaleX = 32767.0 / (screenPixels.Width - 1), scaleY = 32767.0 / (screenPixels.Height - 1);
        int edgeX = (int)Math.Min(8191, 24 * scaleX), edgeY = (int)Math.Min(8191, 24 * scaleY);
        double viewRadius = ViewRadiusPixels();
        double wheelRadius = LayoutPixels(Math.Max(joystickRadius, joystickRunRadius));
        var best = viewCenter;
        double bestClearance = double.NegativeInfinity;
        foreach (int margin in new[] { 48, 112 })
        {
            for (int direction = 0; direction < 8; direction++)
            {
                double angle = direction * Math.PI / 4;
                int x = viewCenter.X + (int)Math.Round((viewRadius + margin) * Math.Cos(angle) * scaleX);
                int y = viewCenter.Y + (int)Math.Round((viewRadius + margin) * Math.Sin(angle) * scaleY);
                var point = new Point(Math.Max(edgeX, Math.Min(32767 - edgeX, x)),
                    Math.Max(edgeY, Math.Min(32767 - edgeY, y)));
                double clearance = double.PositiveInfinity;
                foreach (var entry in mapping)
                    clearance = Math.Min(clearance, MarkerClearance(entry.Key, point, entry.Value));
                if (joystickEnabled) clearance = Math.Min(clearance, ScreenDistance(point, joystickCenter) - wheelRadius);
                double viewGap = ScreenDistance(point, viewCenter) - viewRadius;
                if (viewGap < 32) clearance = Math.Min(clearance, viewGap - 32);
                if (clearance <= bestClearance) continue;
                best = point;
                bestClearance = clearance;
            }
            if (bestClearance >= 32) break;
        }
        return best;
    }

    void PublishTouchCompatibility(bool returningFromPointer = false)
    {
        viewWire.DirectTouch = UsesAndroidTouch && (writer == null || writer.SupportsAndroid);
        viewWire.SeparateTap = !UsesAndroidTouch && viewWire.Enabled && separateTap;
        viewWire.FourthPoint = null;
        // 即使没有视角区域，也可能有三个映射触点。
        if (!UsesAndroidTouch && fourthPointNear && mapping != null &&
            (viewPresent || joystickEnabled || mapping.Count != 0))
        {
            var point = screenCrop.ToWirePoint(FindFourthPoint(), mappingRotation);
            viewWire.FourthPoint = new Point(TouchAxis(point.X), TouchAxis(point.Y));
        }
        if (writer != null) writer.PublishView(viewWire, returningFromPointer: returningFromPointer);
    }

    void PublishMouseMotion(int dx, int dy)
    {
        var size = ViewMotionSize(screenPixels, viewReferenceSize);
        if (mouseSpeedFactor == 1.0)
        {
            PublishViewDelta(ViewDelta(dx, dy, size, viewGain, mappingRotation, screenCrop));
            return;
        }
        var delta = ViewDelta(dx, dy, size, viewGain * mouseSpeedFactor, mappingRotation, screenCrop,
            ref viewPointerRemainderX, ref viewPointerRemainderY);
        if (!delta.IsEmpty) PublishViewDelta(delta);
    }

    void PublishViewDelta(Point delta)
    {
        viewWire.TotalX = unchecked(viewWire.TotalX + (uint)delta.X);
        viewWire.TotalY = unchecked(viewWire.TotalY + (uint)delta.Y);
        writer.PublishView(viewWire, mouseMovement: true);
    }

    static bool ItemSelectionReady(long started, long now, int holdMs)
    {
        return started >= 0 && now - started >= holdMs;
    }

    int SampleItemHoldMs(string key)
    {
        int configured;
        if (!itemSelections.TryGetValue(key, out configured)) return -1;
        return configured;
    }

    static double ItemAxis(double current, int mouseDelta, int screenExtent)
    {
        return Math.Max(0, Math.Min(32767, current + mouseDelta * 32767.0 / (screenExtent - 1)));
    }

    void MoveItemSelection(int dx, int dy)
    {
        long now = clock.ElapsedMilliseconds;
        for (int slot = 0; slot < touches.Length; slot++)
        {
            var touch = touches[slot];
            if (touch == null || touch.ItemHoldMs < 0 ||
                !ItemSelectionReady(System.Threading.Interlocked.Read(ref touch.Started), now, touch.ItemHoldMs)) continue;
            touch.ItemX = ItemAxis(touch.ItemX, dx, screenPixels.Width);
            touch.ItemY = ItemAxis(touch.ItemY, dy, screenPixels.Height);
            var point = new Point((int)Math.Round(touch.ItemX), (int)Math.Round(touch.ItemY));
            if (point == touch.Current) continue;
            touch.Current = point;
            PublishContact(slot);
        }
    }

    void AdvanceMappedContacts(long now)
    {
        for (int slot = 0; slot < touches.Length; slot++)
        {
            if (slot == joystickSlot) continue;
            var touch = touches[slot];
            if (touch == null || touch.Held) continue;
            long started = System.Threading.Interlocked.Read(ref touch.Started);
            if (started < 0) continue;
            long elapsed = now - started;
            // 即使固件把并行触点下的短按延长至 17 毫秒，也分别处理每一格滚轮输入。
            if (elapsed >= (touch.ScrollPulse ? Math.Max(17, touch.Lifetime) + 3 : touch.Lifetime)) touches[slot] = null;
        }
    }

    void UpdateView(object sender, EventArgs e)
    {
        if (serial == null) return;
        try
        {
            var now = clock.ElapsedMilliseconds;
            if (keyboardHook != null) keyboardHook.SignalInputAlive();
            CheckMappingCursor(now);
            DrainReleasedMappings();
            writer.SignalInputAlive();
            AdvancePointerRestore(now);
            AdvanceJoystick(now);
            AdvanceAndroidPointerTap(now);
            AdvanceMappedContacts(now);
            if (viewLocked && !pointerActive)
            {
                if (joystickSlot < 0 && activeDirections.Count > 0 && FreeSlot() >= 0)
                    UpdateJoystickDirection();
                while (waitingHolds.Count > 0 && FreeSlot() >= 0)
                {
                    var hold = waitingHolds[0];
                    waitingHolds.RemoveAt(0);
                    RestoreWaitingHold(hold);
                }
            }
            AdvanceDuplicateTaps(now);
            AdvanceMappingScroll();
            AdvancePointerActions(now);
        }
        catch (Exception error) { ReleaseAll(); status.Text = error.Message; }
    }

    static IEnumerable<string> ReadHeld(string text, Dictionary<string, Point> imported)
    {
        bool inSection = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("[", StringComparison.Ordinal))
                inSection = line.Equals("[Hold]", StringComparison.OrdinalIgnoreCase);
            else if (inSection && imported.ContainsKey(line) && ScrollIndex(PhysicalKeyName(line)) < 0) yield return line;
        }
    }

    static Dictionary<string, int> ReadKeyNumbers(string text, Dictionary<string, Point> imported, string section, int maximum)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool inSection = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("[", StringComparison.Ordinal))
                inSection = line.Equals(section, StringComparison.OrdinalIgnoreCase);
            if (!inSection) continue;
            int separator = line.IndexOf('='), value;
            if (separator <= 0 || !int.TryParse(line.Substring(separator + 1), NumberStyles.None,
                CultureInfo.InvariantCulture, out value) || value > maximum) continue;
            var key = line.Substring(0, separator).Trim();
            if (imported.ContainsKey(key)) result[key] = value;
        }
        return result;
    }

    void SendTap(string key)
    {
        if (!viewLocked || pointerActive) return;
        List<string> ids;
        if (!bindingsByKey.TryGetValue(key, out ids)) return;
        if (ids.Count == 1 || writer == null || !writer.SupportsAdditionalChannels)
        {
            foreach (string id in ids) StartMappedTouch(id);
            return;
        }

        var schedule = duplicateTaps.Find(entry => StringComparer.OrdinalIgnoreCase.Equals(entry.Key, key));
        foreach (string id in ids)
        {
            if (heldMappings.Contains(id) || itemSelections.ContainsKey(id))
            {
                StartMappedTouch(id);
                continue;
            }
            if (schedule == null)
            {
                schedule = new DuplicateTapSchedule(key);
                duplicateTaps.Add(schedule);
            }
            schedule.Pending.Enqueue(id);
        }
        if (schedule != null) TryAdvanceDuplicateTaps(schedule, clock.ElapsedMilliseconds);
    }

    bool TryAdvanceDuplicateTaps(DuplicateTapSchedule schedule, long now)
    {
        // 按上次实际发送到板卡的触点时间安排下一次按下。
        // 固件仍根据实际激活的触点应用第四触点规则。
        if (schedule.LastTap != null)
        {
            long started = System.Threading.Interlocked.Read(ref schedule.LastTap.Started);
            if (started < 0 || now - started < schedule.GapMs) return false;
        }
        if (schedule.Pending.Count == 0) return true;
        string id = schedule.Pending.Peek();
        if (FreeSlot() < 0 || ContactSlot(KeyChannel(id)) >= 0) return false;
        schedule.LastTap = StartMappedTouch(id);
        schedule.Pending.Dequeue();
        schedule.GapMs = DuplicateTapDelayMs;
        return schedule.LastTap == null && schedule.Pending.Count == 0;
    }

    void AdvanceDuplicateTaps(long now)
    {
        for (int i = 0; i < duplicateTaps.Count;)
        {
            if (TryAdvanceDuplicateTaps(duplicateTaps[i], now)) duplicateTaps.RemoveAt(i);
            else i++;
        }
    }

    int ContactSlot(ushort channel)
    {
        return Array.FindIndex(touches, touch => touch != null && touch.ChannelId == channel);
    }

    ActiveTouch StartMappedTouch(string key, int? itemHoldMs = null, bool harmonyClose = false)
    {
        Point point;
        if (serial == null || !mapping.TryGetValue(key, out point)) return null;
        bool scroll = ScrollIndex(PhysicalKeyName(key)) >= 0;
        ushort channel = KeyChannel(key);
        if (scroll && !writer.SupportsScrollMappings)
        {
            status.Text = "滚轮映射需要通用固件 v42 或更新版本。";
            return null;
        }
        if (channel >= AdditionalChannelBase && !writer.SupportsAdditionalChannels)
        {
            status.Text = "重复键位需要 v39 或更新固件。";
            return null;
        }
        int slot = ContactSlot(channel);
        if (slot >= 0 && touches[slot].Held) return null;
        if (slot < 0) slot = FreeSlot();
        int itemHold = itemHoldMs ?? SampleItemHoldMs(key);
        bool itemSelect = itemHold >= 0;
        if (slot < 0)
        {
            if (heldMappings.Contains(key) || itemSelect)
            {
                if (!waitingHolds.Exists(hold => hold.Key == key))
                    waitingHolds.Add(new WaitingHold { Key = key, ItemHoldMs = itemHold });
            }
            else status.Text = "触点已占满。";
            return null;
        }
        bool holdKey = heldMappings.Contains(key);
        var touch = new ActiveTouch { Key = key, ChannelId = channel, Start = point, Current = point,
            Held = itemSelect || holdKey, ItemHoldMs = itemHold,
            Lifetime = harmonyClose && !holdKey && !itemSelect ? PointerTapMs : 13,
            ScrollPulse = scroll };
        touches[slot] = touch;
        if (itemSelect)
        {
            itemSelectionCount++;
            touch.ItemX = point.X;
            touch.ItemY = point.Y;
            HideMarkerEditor();
            if (!cursorCaptured) CaptureMappingCursor();
        }
        PublishContact(slot);
        if (itemSelect) activityStatus.Text = "按住键位滑选道具，松开选定。";
        else if (!viewLocked)
        {
            int activeCount = Array.FindAll(touches, delegate(ActiveTouch contact) { return contact != null; }).Length;
            activityStatus.Text = string.Format("{0} · 通道 {1} · 当前 {2} 点", key, channel, activeCount);
        }
        return touch;
    }

    static string ReadIniText(string path)
    {
        var data = File.ReadAllBytes(path);
        try { return new UTF8Encoding(false, true).GetString(data).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(936).GetString(data); }
    }

    static bool TryReadLegacyPoint(string content, string name, out Point point)
    {
        var match = Regex.Match(content, @"(?m)^[ \t]*" + Regex.Escape(name) + @"[ \t]*=[ \t]*([0-9.]+)\|([0-9.]+)(?:\||[ \t]*\r?$)");
        double x, y;
        if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out x)
            && double.TryParse(match.Groups[2].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out y)
            && x >= 0 && x <= 1 && y >= 0 && y <= 1)
        {
            point = new Point((int)Math.Round(x * 32767), (int)Math.Round(y * 32767));
            return true;
        }
        point = Point.Empty;
        return false;
    }

    static Rectangle ReadSssViewArea(string content)
    {
        int left = 32767, top = 32767, right = 0, bottom = 0;
        for (int index = 1; index <= 4; index++)
        {
            Point point;
            if (!TryReadLegacyPoint(content, "边框" + index, out point)) return Rectangle.Empty;
            left = Math.Min(left, point.X);
            right = Math.Max(right, point.X);
            top = Math.Min(top, point.Y);
            bottom = Math.Max(bottom, point.Y);
        }
        return left < right && top < bottom ? Rectangle.FromLTRB(left, top, right, bottom) : Rectangle.Empty;
    }

    static Point BoundsCenter(Rectangle box)
    {
        return new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
    }

    double ViewRadiusPixels()
    {
        double radius = LayoutPixels(ViewDiameter / 2.0);
        double shortSide = ShortSide(screenPixels) - 1;
        // 旧配置的键位缩放基准可能导致视角区域占满屏幕。
        return radius < shortSide / 2 ? radius : Math.Min(ViewDiameter / 2.0, shortSide / 4);
    }

    Point ViewRadius()
    {
        double radius = ViewRadiusPixels() * 32767;
        return new Point((int)Math.Min(16383, Math.Round(radius / (screenPixels.Width - 1))),
            (int)Math.Min(16383, Math.Round(radius / (screenPixels.Height - 1))));
    }

    Point ClampViewCenter(Point requested)
    {
        var radius = ViewRadius();
        return new Point(Math.Max(radius.X, Math.Min(32767 - radius.X, requested.X)),
            Math.Max(radius.Y, Math.Min(32767 - radius.Y, requested.Y)));
    }

    Rectangle ViewRegion()
    {
        var radius = ViewRadius();
        return Rectangle.FromLTRB(viewCenter.X - radius.X, viewCenter.Y - radius.Y,
            viewCenter.X + radius.X, viewCenter.Y + radius.Y);
    }

    Rectangle ViewPreviewRegion(Rectangle area)
    {
        var box = ViewRegion();
        var first = MarkerPosition(box.Location, area);
        var last = MarkerPosition(new Point(box.Right, box.Bottom), area);
        return Rectangle.FromLTRB(first.X, first.Y, last.X, last.Y);
    }

    void LoadViewSettings(string content)
    {
        var section = Regex.Match(content, @"(?im)^\[ViewArea\][ \t]*\r?\n((?:[^\[\r\n][^\r\n]*(?:\r?\n|$))*)").Groups[1].Value;
        var near = Regex.Match(section, @"(?im)^FourthPointNear=([01])[ \t]*\r?$");
        separateTap = Regex.IsMatch(section, @"(?im)^SeparateTap=1[ \t]*\r?$");
        fourthPointNear = near.Success ? near.Groups[1].Value == "1" : !separateTap;
        if (fourthPointNear) separateTap = false;
        var legacyBounds = ReadSssViewArea(content);
        var bounds = Regex.Match(section, @"(?im)^Bounds=(\d{1,5}),(\d{1,5}),(\d{1,5}),(\d{1,5})[ \t]*\r?$");
        if (bounds.Success)
        {
            int left = int.Parse(bounds.Groups[1].Value), top = int.Parse(bounds.Groups[2].Value);
            int right = int.Parse(bounds.Groups[3].Value), bottom = int.Parse(bounds.Groups[4].Value);
            if (left < right && top < bottom && right <= 32767 && bottom <= 32767)
                legacyBounds = Rectangle.FromLTRB(left, top, right, bottom);
        }
        var requested = legacyBounds.IsEmpty || legacyBounds == FullView ? DefaultViewCenter : BoundsCenter(legacyBounds);
        var center = Regex.Match(section, @"(?im)^Center=(\d{1,5}),(\d{1,5})[ \t]*\r?$");
        if (center.Success) requested = new Point(int.Parse(center.Groups[1].Value), int.Parse(center.Groups[2].Value));
        viewCenter = ClampViewCenter(requested);
        var gain = Regex.Match(section, @"(?im)^Gain=(\d{1,3})[ \t]*\r?$");
        viewGain = gain.Success ? Math.Max(5, Math.Min(400, int.Parse(gain.Groups[1].Value))) : 100;
        var reference = Regex.Match(section, @"(?im)^ReferenceSize=(\d{1,5}),(\d{1,5})[ \t]*\r?$");
        viewReferenceSize = ParsePixelSize(reference, Size.Empty);
    }

    static int ScreenCoordinate(int hid, int extent)
    {
        return (int)Math.Round(hid * (extent - 1.0) / 32767);
    }

    DialogResult ShowFileDialog(FileDialog dialog)
    {
        var cover = FrostedBackdrop.Cover(this);
        try
        {
            using (new NativeFileFade(this)) return dialog.ShowDialog(this);
        }
        finally { if (cover != null) cover.Reveal(); }
    }

    void Import(object sender, EventArgs e)
    {
        using (var dialog = new OpenFileDialog { Title = "导入键位", Filter = "键位文件 (*.ini)|*.ini" })
        {
            if (ShowFileDialog(dialog) != DialogResult.OK) return;
            try
            {
                ImportProfile(dialog.FileName);
            }
            catch (Exception error) { status.Text = error.Message; }
        }
    }

    void ImportProfile(string path)
    {
        // 先读取并校验，只有可用的布局才会替换当前映射。
        var content = ReadIniText(path);
        var imported = ReadProfileKeys(content);
        string previous = string.Join("\r\n", ProfileEntries());
        loadingProfile = true;
        try
        {
            // 停止旧布局的动作和延迟恢复，再让发送线程优先清空板端触点，保留串口。
            ReleaseAll();
            if (writer != null) writer.ClearTouches();
            try { ApplyLayout(content, imported); }
            catch
            {
                ApplyProfile(previous);
                throw;
            }
        }
        finally { loadingProfile = false; }

        QueueProfileSave();
        ShowCanvasNotice(string.Format("已导入 {0} 个键位。", mapping.Count));
        if (serial != null)
            activityStatus.Text = HasScreenSize ? "按 " + HotkeyText(viewKey) + " 锁定映射。" : "请先设置目标设备的屏幕尺寸。";
    }

    void ImportScreenshot(object sender, EventArgs e)
    {
        using (var dialog = new OpenFileDialog
        {
            Title = "导入游戏截图",
            Filter = "图片 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
        })
        {
            if (ShowFileDialog(dialog) == DialogResult.OK) LoadScreenshot(dialog.FileName);
        }
    }

    void LoadScreenshot(string path)
    {
        try
        {
            using (var file = File.OpenRead(path))
            using (var image = Image.FromStream(file, true, true))
                preview.SetScreenshot(new Bitmap(image));
            clearScreenshot.Enabled = true;
            ShowCanvasNotice("已导入截图：" + Path.GetFileName(path));
        }
        catch (Exception error) { status.Text = "无法导入截图：" + error.Message; }
    }

    void StartProfileStorage(string stored, string requested)
    {
        activeProfilePath = stored;
        ApplyWindowTheme(ReadWindowTheme(stored));
        if (requested == null)
        {
            if (File.Exists(stored)) LoadProfile(stored);
            return;
        }
        LoadProfile(requested);
        if (!string.Equals(Path.GetFullPath(requested), Path.GetFullPath(stored), StringComparison.OrdinalIgnoreCase))
        {
            profileDirty = true;
            if (!SaveActiveProfile()) throw new IOException(status.Text);
        }
    }

    void QueueProfileSave()
    {
        if (activeProfilePath == null || loadingProfile) return;
        profileDirty = true;
        profileTimer.Stop();
        profileTimer.Start();
    }

    bool SaveActiveProfile()
    {
        profileTimer.Stop();
        if (activeProfilePath == null || !profileDirty) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(activeProfilePath));
            WriteSettingsFile(activeProfilePath, ProfileEntries());
            profileDirty = false;
            return true;
        }
        catch (Exception error)
        {
            status.Text = "键位自动保存失败：" + error.Message;
            return false;
        }
    }

    static void WriteSettingsFile(string path, IEnumerable<string> lines)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temporary, lines, new UTF8Encoding(true));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) {}
            catch (UnauthorizedAccessException) {}
        }
    }

    void LoadProfile(string path)
    {
        var content = ReadIniText(path);
        loadingProfile = true;
        try { ApplyProfile(content); }
        finally { loadingProfile = false; }
    }

    static Dictionary<string, Point> ReadProfileKeys(string content)
    {
        var imported = Parse(content);
        if (imported.Count == 0 && !Regex.IsMatch(content, @"\A\s*\[Tap\]\s*\[ScreenPixels\]", RegexOptions.IgnoreCase))
            throw new FormatException("没有找到可用的点按键位。");
        // 旧布局在 Tap 中也保存宏的图标位置，不能把这些图标恢复成普通点按。
        bool inMacros = false;
        foreach (string raw in content.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("[", StringComparison.Ordinal))
                inMacros = line.Equals("[Sequences]", StringComparison.OrdinalIgnoreCase);
            if (!inMacros) continue;
            int split = line.IndexOf('=');
            if (split > 0) imported.Remove(line.Substring(0, split).Trim());
        }
        return imported;
    }

    void ApplyProfile(string content)
    {
        ApplyLayout(content, ReadProfileKeys(content));
    }

    void ApplyLayout(string content, Dictionary<string, Point> imported)
    {
        heldMappings.Clear();
        foreach (var key in ReadHeld(content, imported)) heldMappings.Add(key);
        itemSelections.Clear();
        foreach (var entry in ReadKeyNumbers(content, imported, "[ItemSelect]", MaximumItemHoldMs))
        {
            if (ScrollIndex(PhysicalKeyName(entry.Key)) >= 0) continue;
            itemSelections.Add(entry.Key, entry.Value);
            heldMappings.Remove(entry.Key);
        }
        markerSizes = ReadMarkerSizes(content, imported);
        markerRectangles = ReadMarkerRectangles(content, imported);
        var screenSection = ReadScreenSection(content);
        configuredScreenPixels = Regex.IsMatch(screenSection, @"(?im)^Size=[ \t]*\r?$")
            ? Size.Empty : ReadScreen(content, configuredScreenPixels);
        projectionPixels = Size.Empty;
        if (HasScreenSize)
        {
            // 旧版本将所选定位方式写在分辨率字段的名称里。
            foreach (Match match in Regex.Matches(screenSection,
                @"(?im)^(?:Mirror|CenteredRegion|FullScreen|CenterCrop)Projection=(\d{1,5}),(\d{1,5})[ \t]*\r?$"))
            {
                projectionPixels = ParsePixelSize(match, Size.Empty);
                if (!projectionPixels.IsEmpty) break;
            }
        }
        var layoutBase = Regex.Match(screenSection, @"(?im)^LayoutBaseShortSide=(\d{1,5})[ \t]*\r?$");
        // 旧版仍能按安卓直连读取鸿蒙布局，独立字段仅改变指针协议。
        int target = !ReadAndroidTarget(content) ? 0 :
            Regex.IsMatch(screenSection, @"(?im)^PointerMode=HarmonyOS[ \t]*\r?$") ? 2 : 1;
        if (pointerActive && (HarmonyTarget || target == 2))
        {
            ReleaseAll();
            if (writer != null) writer.ClearTouches();
        }
        targetPicker.SelectedIndex = target;
        int shortSide;
        layoutBaseShortSide = layoutBase.Success && int.TryParse(layoutBase.Groups[1].Value, out shortSide) &&
            shortSide >= 2 && shortSide <= 32767 ? shortSide : HasScreenSize ? ShortSide(screenPixels) : 0;
        UpdateScreenSizeLabel();
        rotationPicker.SelectedIndex = ReadRotation(content) / 90;
        LoadInputHotkeys(content);
        LoadDirectionBindings(content, imported);
        LoadJoystick(content, imported);
        LoadViewSettings(content);
        Point wheel;
        bool hasLegacyWheel = TryReadLegacyPoint(content, "轮盘", out wheel);
        joystickPresent = ReadCanvasTool(content, "Joystick", joystickEnabled || hasLegacyWheel);
        viewPresent = ReadCanvasTool(content, "View", imported.Count != 0);
        LoadPointerActions(content, imported);
        // 最早的配置把下滑动作保存为独立标记，不能将它还原成普通点按。
        var obsolete = Regex.Match(content, @"(?im)^\[ViewSlide\][ \t]*\r?\n([^\[]*)");
        foreach (Match item in Regex.Matches(obsolete.Groups[1].Value,
            @"(?m)^([^=\r\n]+)=[0-9]+,[0-9]+,[0-9]+[ \t]*\r?$"))
        {
            string key = item.Groups[1].Value.Trim();
            if (key.Equals("Step", StringComparison.OrdinalIgnoreCase) ||
                pointerActions.ContainsKey(key) || !imported.Remove(key)) continue;
            markerSizes.Remove(key);
            markerRectangles.Remove(key);
            heldMappings.Remove(key);
            itemSelections.Remove(key);
        }
        if (hasLegacyWheel)
        {
            joystickEnabled = joystickPresent;
            joystickCenter = wheel;
        }
        joystickEnabled = joystickPresent = joystickEnabled && joystickPresent;
        RefreshCanvasToolButtons();
        SetMap(imported);
    }

    int MarkerSizeFor(string key)
    {
        int size;
        return markerSizes.TryGetValue(key, out size) ? size : DefaultMarkerSize;
    }

    Size MarkerExtent(string key)
    {
        Size extent;
        if (markerRectangles.TryGetValue(key, out extent)) return extent;
        int diameter = MarkerSizeFor(key);
        return new Size(diameter, diameter);
    }

    static int ShortSide(Size size) { return Math.Min(size.Width, size.Height); }

    int LayoutShortSide { get { return layoutBaseShortSide == 0 ? ShortSide(screenPixels) : layoutBaseShortSide; } }

    double LayoutPixels(double size)
    {
        return size * (ShortSide(screenPixels) - 1) / (LayoutShortSide - 1);
    }

    double LayoutPreviewScale(Rectangle area)
    {
        return Math.Max(1, ShortSide(area.Size)) / (LayoutShortSide - 1.0);
    }

    Rectangle LayoutBounds(Point center, Size size, Rectangle area)
    {
        double scale = LayoutPreviewScale(area);
        int width = Math.Max(1, (int)Math.Round(size.Width * scale));
        int height = Math.Max(1, (int)Math.Round(size.Height * scale));
        return new Rectangle(center.X - width / 2, center.Y - height / 2, width, height);
    }

    static int ClampMarkerSize(int value)
    {
        return Math.Max(MinimumMarkerSize, Math.Min(MaximumMarkerSize, value));
    }

    void SetMarkerSize(string key, int diameter)
    {
        diameter = ClampMarkerSize(diameter);
        if (diameter == MarkerSizeFor(key)) return;
        var area = PreviewBounds();
        var before = KeyBounds(key, area);
        if (diameter == DefaultMarkerSize) markerSizes.Remove(key);
        else markerSizes[key] = diameter;
        QueueProfileSave();
        InvalidateCanvasChange(before, KeyBounds(key, area));
    }

    double MarkerClearance(string key, Point point, Point center)
    {
        Size extent;
        if (!markerRectangles.TryGetValue(key, out extent))
            return ScreenDistance(point, center) - LayoutPixels(MarkerSizeFor(key) / 2.0);
        double dx = Math.Abs(point.X - center.X) * (screenPixels.Width - 1) / 32767.0 - LayoutPixels(extent.Width / 2.0);
        double dy = Math.Abs(point.Y - center.Y) * (screenPixels.Height - 1) / 32767.0 - LayoutPixels(extent.Height / 2.0);
        if (dx <= 0 && dy <= 0) return Math.Max(dx, dy);
        dx = Math.Max(0, dx);
        dy = Math.Max(0, dy);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    static Dictionary<string, int> ReadMarkerSizes(string text, Dictionary<string, Point> imported)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool inSection = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("[", StringComparison.Ordinal))
                inSection = line.Equals("[KeySizes]", StringComparison.OrdinalIgnoreCase);
            if (!inSection) continue;
            int split = line.IndexOf('='), diameter;
            if (split <= 0 || !int.TryParse(line.Substring(split + 1), NumberStyles.None, CultureInfo.InvariantCulture, out diameter) ||
                diameter < MinimumMarkerSize || diameter > MaximumMarkerSize) continue;
            var key = line.Substring(0, split).Trim();
            if (imported.ContainsKey(key)) result[key] = diameter;
        }
        return result;
    }

    static Dictionary<string, Size> ReadMarkerRectangles(string text, Dictionary<string, Point> imported)
    {
        var result = new Dictionary<string, Size>(StringComparer.OrdinalIgnoreCase);
        bool inSection = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("[", StringComparison.Ordinal))
                inSection = line.Equals("[KeyRectangles]", StringComparison.OrdinalIgnoreCase);
            if (!inSection) continue;
            var fields = line.Split('=', ',');
            int width, height;
            if (fields.Length != 3 || !imported.ContainsKey(fields[0].Trim()) ||
                !int.TryParse(fields[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out width) ||
                !int.TryParse(fields[2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out height) ||
                width != ClampMarkerSize(width) || height != ClampMarkerSize(height)) continue;
            result[fields[0].Trim()] = new Size(width, height);
        }
        return result;
    }

    static string ReadScreenSection(string content)
    {
        return Regex.Match(content, @"(?im)^\[ScreenPixels\][ \t]*\r?\n([^\[]*)").Groups[1].Value;
    }

    static int ReadRotation(string content)
    {
        var match = Regex.Match(ReadScreenSection(content), @"(?im)^Rotation=(0|90|180|270)[ \t]*\r?$");
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : DefaultMappingRotation;
    }

    static Size ReadScreen(string text, Size fallback)
    {
        var match = Regex.Match(ReadScreenSection(text), @"(?im)^Size=(\d{1,5}),(\d{1,5})[ \t]*\r?$");
        return ParsePixelSize(match, fallback);
    }

    static Size ParsePixelSize(Match match, Size fallback)
    {
        if (!match.Success) return fallback;
        var x = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var y = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        return x >= 2 && y >= 2 && x <= 32767 && y <= 32767 ? new Size(x, y) : fallback;
    }

    static bool ReadAndroidTarget(string content)
    {
        return Regex.IsMatch(content, @"(?im)^\[ScreenPixels\][ \t]*\r?\n(?:[^\[\r\n][^\r\n]*\r?\n)*?Platform=Android[ \t]*\r?$");
    }

    void EditScreen(object sender, EventArgs e)
    {
        ShowScreenSizeDialog();
    }

    bool RequireScreenSize()
    {
        return HasScreenSize || ShowScreenSizeDialog();
    }

    bool ShowScreenSizeDialog(bool pasteDetectedReport = false)
    {
        // 独立指针也会限制 Windows 光标。进入模态窗口后映射输入被暂停，
        // 届时关闭指针的按键已无法释放光标，因此在显示前交还桌面输入。
        if (!viewLocked && (pointerActive || cursorCaptured))
        {
            ReleaseAll();
            activityStatus.Text = "鼠标已交还电脑。";
        }
        const int width = 596;
        using (var dialog = new RoundedDialog("屏幕尺寸", Font, new Size(width, 214), spacious: true))
        {
            const int deviceTop = 12, switchTop = 60, captureTop = 106, rowHeight = 36;
            var deviceX = new NumericField(HasScreenSize ? (int?)configuredScreenPixels.Width : null, 2, 32767)
                { Bounds = new Rectangle(325, deviceTop, 100, rowHeight), AccessibleName = "设备分辨率宽度（像素）" };
            var deviceY = new NumericField(HasScreenSize ? (int?)configuredScreenPixels.Height : null, 2, 32767)
                { Bounds = new Rectangle(463, deviceTop, 100, rowHeight), AccessibleName = "设备分辨率高度（像素）" };
            dialog.Body.Controls.AddRange(new Control[] {
                new Label { Text = "设备分辨率（宽 × 高，像素）", Bounds = new Rectangle(28, deviceTop, 285, rowHeight),
                    TextAlign = ContentAlignment.MiddleLeft },
                deviceX, new Label { Text = "×", Bounds = new Rectangle(425, deviceTop, 38, rowHeight),
                    TextAlign = ContentAlignment.MiddleCenter }, deviceY
            });
            const string projectionLabel = "启用采集卡映射";
            var projectionSwitch = new GlassSwitch { AccessibleName = projectionLabel,
                Bounds = new Rectangle(500, switchTop, 62, rowHeight),
                Checked = pasteDetectedReport || !projectionPixels.IsEmpty };
            Size projection = projectionPixels;
            if (projection.IsEmpty && !pasteDetectedReport) projection = preview.ScreenshotSize;
            var castX = new NumericField(projection.IsEmpty ? (int?)null : projection.Width, 2, 32767)
                { Bounds = new Rectangle(325, captureTop, 100, rowHeight), AccessibleName = "采集卡分辨率宽度（像素）" };
            var castY = new NumericField(projection.IsEmpty ? (int?)null : projection.Height, 2, 32767)
                { Bounds = new Rectangle(463, captureTop, 100, rowHeight), AccessibleName = "采集卡分辨率高度（像素）" };
            var castLabel = new Label { Text = "采集卡分辨率", Bounds = new Rectangle(28, captureTop, 101, rowHeight),
                TextAlign = ContentAlignment.MiddleLeft };
            var castSeparator = new Label { Text = "×", Bounds = new Rectangle(425, captureTop, 38, rowHeight),
                TextAlign = ContentAlignment.MiddleCenter };
            var reportHint = new Label { Left = 28, Width = 535, Height = 26, ForeColor = SecondaryInk,
                TextAlign = ContentAlignment.MiddleLeft };
            var pasteReport = new SoftButton { Text = "粘贴检测结果", Left = 28, Width = 142, Height = 39, Radius = 11 };
            var okay = new SoftButton { Text = "确定", Left = 329, Width = 110, Height = 39, Radius = 11 };
            var cancel = new SoftButton { Text = "取消", DialogResult = DialogResult.Cancel, Left = 453, Width = 110, Height = 39, Radius = 11 };
            Action refresh = delegate
            {
                bool capture = projectionSwitch.Checked;
                pasteReport.Visible = castLabel.Visible = castSeparator.Visible = castX.Visible = castY.Visible = capture;
                int contentBottom = capture ? castX.Bottom : projectionSwitch.Bottom;
                bool hasReportHint = capture && reportHint.Text.Length != 0;
                reportHint.Visible = hasReportHint;
                if (hasReportHint)
                {
                    reportHint.Top = contentBottom + 2;
                    contentBottom = reportHint.Bottom;
                }
                pasteReport.Top = okay.Top = cancel.Top = contentBottom + 13;
                dialog.SetBodySize(new Size(width, okay.Bottom + 15));
            };
            Action paste = delegate
            {
                string text;
                try { text = Clipboard.GetText(); }
                catch (ExternalException)
                {
                    reportHint.Text = "暂时无法读取剪贴板，请重试。";
                    refresh();
                    return;
                }
                Size device, output;
                int externalCount;
                if (text.Length > 16384 || !TryReadResolutionReport(text, out device, out output, out externalCount))
                {
                    reportHint.Text = "请将 POne屏幕检测 App 的完整结果复制到电脑剪贴板。";
                }
                else
                {
                    deviceX.SetValue(device.Width);
                    deviceY.SetValue(device.Height);
                    if (!output.IsEmpty)
                    {
                        castX.SetValue(output.Width);
                        castY.SetValue(output.Height);
                        projectionSwitch.Checked = true;
                    }
                    reportHint.Text = !output.IsEmpty ? "" : externalCount > 1
                        ? "检测结果有多个外接屏，请填写采集卡分辨率。"
                        : "检测结果未提供外接屏分辨率。";
                }
                refresh();
            };
            projectionSwitch.CheckedChanged += delegate { refresh(); };
            pasteReport.Click += delegate { paste(); };
            okay.DialogResult = DialogResult.OK;
            dialog.Body.Controls.AddRange(new Control[] {
                new Label { Text = projectionLabel, Bounds = new Rectangle(28, switchTop, 290, rowHeight),
                    TextAlign = ContentAlignment.MiddleLeft },
                projectionSwitch, castLabel, castX, castSeparator, castY, pasteReport, reportHint, okay, cancel
            });
            if (pasteDetectedReport) paste();
            else refresh();
            dialog.AcceptButton = okay;
            dialog.CancelButton = cancel;
            StyleDialog(dialog, okay);
            if (dialog.ShowDialog(this) != DialogResult.OK) return false;
            Size previous = HasScreenSize ? screenPixels : Size.Empty;
            configuredScreenPixels = new Size(deviceX.Value, deviceY.Value);
            projectionPixels = projectionSwitch.Checked ? new Size(castX.Value, castY.Value) : Size.Empty;
            if (layoutBaseShortSide == 0)
                layoutBaseShortSide = ShortSide(previous.IsEmpty ? screenPixels : previous);
            UpdateScreenSizeLabel();
            PublishTouchCompatibility();
            preview.Invalidate();
            activityStatus.Text = projectionPixels.IsEmpty
                ? string.Format("设备分辨率 {0} × {1} 像素。", configuredScreenPixels.Width, configuredScreenPixels.Height)
                : string.Format("设备分辨率 {0} × {1}，采集卡分辨率 {2} × {3}，已自动计算镜像留边。", configuredScreenPixels.Width,
                    configuredScreenPixels.Height, projectionPixels.Width, projectionPixels.Height);
            QueueProfileSave();
            return true;
        }
    }

    Rectangle PreviewBounds()
    {
        var client = preview.ClientSize;
        int usableHeight = Math.Max(2, client.Height - PreviewTopInset - PreviewBottomInset);
        var size = FitCanvas(screenPixels, client.Width - PreviewSideInset, usableHeight);
        return new Rectangle((client.Width - size.Width) / 2,
            PreviewTopInset + (usableHeight - size.Height) / 2, size.Width, size.Height);
    }

    static Size FitCanvas(Size screen, int availableWidth, int availableHeight)
    {
        double scale = Math.Min(Math.Max(2, availableWidth) / (double)screen.Width,
            Math.Max(2, availableHeight) / (double)screen.Height);
        return new Size(Math.Max(2, (int)Math.Round(screen.Width * scale)), Math.Max(2, (int)Math.Round(screen.Height * scale)));
    }

    void UpdateCanvasWindowMinimum()
    {
        if (!IsHandleCreated || preview.Width <= 0 || preview.Height <= 0) return;
        Size working = Screen.FromControl(this).WorkingArea.Size;
        Size windowFrame = SizeFromClientSize(Size.Empty);
        int horizontal = windowFrame.Width + 2 * PreviewOuterSide + PreviewSideInset;
        int vertical = windowFrame.Height + PreviewOuterTop + PreviewOuterBottom + PreviewTopInset + PreviewBottomInset;
        var canvas = FitCanvas(screenPixels, working.Width - horizontal, working.Height - vertical);
        var minimum = new Size(Math.Min(working.Width, Math.Max(BaseWindowMinimum.Width, canvas.Width + horizontal)),
            Math.Min(working.Height, Math.Max(BaseWindowMinimum.Height, canvas.Height + vertical)));
        if (MinimumSize != minimum) MinimumSize = minimum;
    }

    static Point MarkerPosition(Point position, Rectangle area)
    {
        return new Point(area.Left + ScreenCoordinate(position.X, Math.Max(1, area.Width)),
            area.Top + ScreenCoordinate(position.Y, Math.Max(1, area.Height)));
    }

    static Point HidPosition(Point position, Rectangle area)
    {
        int spanX = Math.Max(0, area.Width - 1), spanY = Math.Max(0, area.Height - 1);
        int x = Math.Max(0, Math.Min(spanX, position.X - area.Left));
        int y = Math.Max(0, Math.Min(spanY, position.Y - area.Top));
        return new Point((int)Math.Round(x * 32767.0 / Math.Max(1, spanX)),
            (int)Math.Round(y * 32767.0 / Math.Max(1, spanY)));
    }

    void PaintPreview(object sender, PaintEventArgs e)
    {
        if (preview.Width < 38 || preview.Height < 78 || e.ClipRectangle.Bottom <= 53) return;
        var area = PreviewBounds();
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (preview.HasScreenshot) preview.DrawScreenshot(g, area);
        else
        {
            PaintGlassTint(g, area, nativeWindowGlass ? 209 : 239);
            using (var grid = new Pen(Color.FromArgb(113, ThemedColor(0xB7CCE4, 0x516178))))
            {
                var clip = Rectangle.Inflate(e.ClipRectangle, 2, 2);
                int left = Math.Max(area.Left, clip.Left), top = Math.Max(area.Top, clip.Top);
                int right = Math.Min(area.Right - 1, clip.Right), bottom = Math.Min(area.Bottom - 1, clip.Bottom);
                int x0 = area.Left + 28 * Math.Max(1, (left - area.Left + 27) / 28);
                int y0 = area.Top + 28 * Math.Max(1, (top - area.Top + 27) / 28);
                for (int x = x0; x <= right; x += 28)
                    g.DrawLine(grid, x, top, x, bottom);
                for (int y = y0; y <= bottom; y += 28)
                    g.DrawLine(grid, left, y, right, y);
            }
        }
        using (var perimeter = new Pen(BorderColor))
            g.DrawRectangle(perimeter, Rectangle.Inflate(area, 1, 1));
        var circle = viewPresent ? ViewPreviewRegion(area) : Rectangle.Empty;
        bool paintView = circle.Width > 0 && circle.Height > 0 &&
            e.ClipRectangle.IntersectsWith(Rectangle.Inflate(circle, 3, 3));
        if (paintView) PaintTouchCircle(g, circle);
        if (joystickPresent && e.ClipRectangle.IntersectsWith(Rectangle.Inflate(WheelBounds(area), 3, 3)))
            PaintJoystick(g, area);
        int selected = selectedIndex;
        for (int i = 0; i < displayedKeys.Count; i++)
            if (i != selected) PaintMarker(g, displayedKeys[i], area);
        if (selected >= 0 && selected < displayedKeys.Count)
            PaintMarker(g, displayedKeys[selected], area);
        if (paintView)
        {
            var icon = ViewEyeBounds(area, circle);
            if (eyeIcon == null) PaintKeyLabel(g, "视角", icon, Ink, 10);
            else g.DrawImage(eyeIcon, icon);
        }
    }

    Rectangle ViewEyeBounds(Rectangle area, Rectangle circle)
    {
        var center = MarkerPosition(viewCenter, area);
        int size = Math.Max(1, Math.Min(19, Math.Min(circle.Width, circle.Height)));
        return new Rectangle(center.X - size / 2, center.Y - size / 2, size, size);
    }

    static void PaintTouchCircle(Graphics graphics, Rectangle bounds)
    {
        using (var fill = new SolidBrush(Color.FromArgb(33, Accent)))
        using (var border = new Pen(Color.FromArgb(190, Accent), 1.4f))
        {
            graphics.FillEllipse(fill, bounds);
            graphics.DrawEllipse(border, bounds);
        }
    }

    void PaintMarker(Graphics graphics, string key, Rectangle area)
    {
        var position = MarkerPosition(mapping[key], area);
        var bounds = MarkerBounds(key, position, area);
        if (!graphics.IsVisible(Rectangle.Inflate(bounds, 3, 3))) return;
        if (markerRectangles.ContainsKey(key))
        {
            using (var fill = new SolidBrush(Color.FromArgb(33, Accent)))
                graphics.FillRectangle(fill, bounds);
            using (var border = new Pen(Color.FromArgb(190, Accent), 1.4f))
                graphics.DrawRectangle(border, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
        }
        else PaintTouchCircle(graphics, bounds);
        int size = Math.Max(7, Math.Min(20, (int)Math.Round(Math.Min(bounds.Width, bounds.Height) * 0.38)));
        var textBounds = Rectangle.Inflate(bounds, -Math.Min(4, bounds.Width / 10), 0);
        Color background = preview.ScreenshotColorAt(position, area);
        int brightness = (299 * background.R + 587 * background.G + 114 * background.B) / 1000;
        Color color = brightness < 128 ? Color.White : Color.FromArgb(27, 58, 105);
        PaintKeyLabel(graphics, MarkerName(key), textBounds, color, size);
    }

    Font KeyLabelFont(int size)
    {
        Font font;
        if (!keyLabelFonts.TryGetValue(size, out font))
        {
            font = new Font("Microsoft YaHei UI", size, FontStyle.Regular, GraphicsUnit.Pixel);
            keyLabelFonts.Add(size, font);
        }
        return font;
    }

    void PaintKeyLabel(Graphics graphics, string name, Rectangle bounds, Color color, int size)
    {
        const TextFormatFlags alignment = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsClipping;
        var font = KeyLabelFont(size);
        int width = TextRenderer.MeasureText(name, font, Size.Empty,
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
        if (width > bounds.Width) font = KeyLabelFont(Math.Max(7, size * bounds.Width / width));
        if (nativeWindowGlass) DrawGlassText(graphics, name, font, color, bounds, StringAlignment.Center);
        else TextRenderer.DrawText(graphics, name, font, bounds, color, alignment);
    }

    static string MarkerName(string key)
    {
        key = PhysicalKeyName(key);
        switch (key)
        {
            case "MouseLeft": return "鼠左";
            case "MouseRight": return "鼠右";
            case "MouseMiddle": return "鼠中";
            case "MouseXButton1": return "侧1";
            case "MouseXButton2": return "侧2";
            case "MouseWheelUp": return "滚轮↑";
            case "MouseWheelDown": return "滚轮↓";
            case "Space": return "空格";
            case "Enter": return "回车";
            case "NumPadEnter": return "小回";
            case "LShiftKey": return "左⇧";
            case "RShiftKey": return "右⇧";
            case "LControlKey": return "LCtrl";
            case "RControlKey": return "RCtrl";
        }
        if (key.Length == 7 && key.StartsWith("NumPad", StringComparison.Ordinal))
            return "小" + key[6];
        return key.Length == 2 && key[0] == 'D' && char.IsDigit(key[1]) ? key.Substring(1) : key;
    }

    Rectangle MarkerBounds(string key, Point center, Rectangle area)
    {
        return LayoutBounds(center, MarkerExtent(key), area);
    }

    int MarkerAt(Point location, Rectangle area)
    {
        int nearest = -1;
        long best = long.MaxValue;
        for (int i = 0; i < displayedKeys.Count; i++)
        {
            string key = displayedKeys[i];
            var marker = MarkerPosition(mapping[key], area);
            long dx = marker.X - location.X, dy = marker.Y - location.Y;
            long distance = dx * dx + dy * dy;
            bool inside;
            var bounds = MarkerBounds(key, marker, area);
            if (markerRectangles.ContainsKey(key)) inside = bounds.Contains(location);
            else
            {
                int diameter = bounds.Width;
                inside = 4 * distance <= (long)diameter * diameter;
            }
            if (!inside) continue;
            if (distance < best || (distance == best && i == selectedIndex))
            {
                nearest = i;
                best = distance;
            }
        }
        return nearest;
    }

    void UpdateMarkerEditor(Point location)
    {
        if (IsResizing) return;
        if (viewLocked || itemSelectionCount != 0 || draggedKey != null || joystickDragging || viewDragging)
        {
            HideMarkerEditor();
            return;
        }
        // 鼠标从标记移向图标时，让按钮保持在鼠标指针下方。
        if (HasHoveredMarker && ((editMarker.Visible && editMarker.Bounds.Contains(location)) ||
            (deleteMarker.Visible && deleteMarker.Bounds.Contains(location))))
        {
            preview.Cursor = Cursors.Default;
            hideMarkerTimer.Stop();
            return;
        }

        var area = PreviewBounds();
        var hit = HitCanvas(location, area);
        preview.Cursor = EdgeCursor(hit.Edge);
        int index = hit.Index;
        bool wheel = hit.Wheel, view = hit.View;
        if (hit.Empty)
        {
            if (HasHoveredMarker && !hideMarkerTimer.Enabled) hideMarkerTimer.Start();
            return;
        }
        hideMarkerTimer.Stop();
        string key = index < 0 ? null : displayedKeys[index];
        if (wheel == hoveredJoystick && view == hoveredView && key == hoveredKey) return;
        hoveredKey = key;
        hoveredJoystick = wheel;
        hoveredView = view;
        PositionMarkerTools(area);
        string label = wheel ? "轮盘" : view ? "视角" : MarkerName(key);
        editMarker.AccessibleName = "编辑 " + label;
        deleteMarker.AccessibleName = "删除 " + label;
        deleteMarker.Show();
        editMarker.Visible = !view;
        editMarker.BringToFront();
        deleteMarker.BringToFront();
    }

    void PositionMarkerTools(Rectangle area)
    {
        var center = MarkerPosition(hoveredJoystick ? ActiveJoystickCenter : hoveredView ? viewCenter : mapping[hoveredKey], area);
        var bounds = hoveredView ? ViewPreviewRegion(area).Size : hoveredJoystick ? Size.Empty : MarkerBounds(hoveredKey, center, area).Size;
        var radii = hoveredJoystick ? JoystickRadii(area) : new SizeF(bounds.Width / 2f, bounds.Height / 2f);
        double corner = hoveredKey != null && markerRectangles.ContainsKey(hoveredKey) ? 1 : 1 / Math.Sqrt(2);
        int dx = (int)Math.Round(radii.Width * corner), dy = (int)Math.Round(radii.Height * corner);
        if (hoveredJoystick)
        {
            // 半径相近时把操作按钮放到两圈外，留出两条可拖动的边。
            double walk = joystickRadius * LayoutPreviewScale(area);
            double run = JoystickRunPreviewRadius(area);
            double radius = Math.Abs(run - walk) < 2 * (editMarker.Width + EdgeSlop)
                ? Math.Max(walk, run) : walk;
            dx = dy = Math.Max((int)Math.Round(radius * corner), 15);
        }
        int xMax = Math.Max(0, preview.Width - editMarker.Width);
        // 两个操作按钮让出右侧的缩放热区，靠近画板边界时仍留在可见区域。
        int gap = hoveredView ? -4 : EdgeSlop + 1;
        int y = Math.Min(center.Y + dy + gap, Math.Max(0, preview.Height - editMarker.Height));
        editMarker.Location = new Point(Math.Max(0, Math.Min(center.X + dx + gap, xMax)), y);
        int deleteTop = Math.Min(center.Y - dy - deleteMarker.Height - gap, Math.Max(0, preview.Height - deleteMarker.Height));
        deleteMarker.Location = new Point(editMarker.Left, Math.Max(0, deleteTop));
    }

    string MarkerSizeText(string key)
    {
        Size extent;
        return markerRectangles.TryGetValue(key, out extent)
            ? string.Format("{0} · {1:0.##} × {2:0.##} 像素", MarkerName(key), LayoutPixels(extent.Width), LayoutPixels(extent.Height))
            : string.Format("{0} · 直径 {1:0.##} 像素", MarkerName(key), LayoutPixels(MarkerSizeFor(key)));
    }

    void HideMarkerEditor()
    {
        hideMarkerTimer.Stop();
        hoveredKey = null;
        hoveredJoystick = false;
        hoveredView = false;
        FinishMarkerResize();
        preview.Cursor = Cursors.Default;
        editMarker.Hide();
        deleteMarker.Hide();
    }

    bool InViewCircle(Point location, Rectangle area)
    {
        if (!viewPresent || !area.Contains(location)) return false;
        var center = MarkerPosition(viewCenter, area);
        var circle = ViewPreviewRegion(area);
        if (circle.Width == 0 || circle.Height == 0) return false;
        double x = 2.0 * (location.X - center.X) / circle.Width;
        double y = 2.0 * (location.Y - center.Y) / circle.Height;
        return x * x + y * y <= 1;
    }

    void BeginViewDrag(Point location)
    {
        var center = MarkerPosition(viewCenter, PreviewBounds());
        viewDragOrigin = location;
        viewDragOffset = new Point(center.X - location.X, center.Y - location.Y);
        viewDragMoved = false;
        viewDragging = true;
        HideMarkerEditor();
        preview.Capture = true;
    }

    void MoveViewDrag(Point location)
    {
        if (!viewDragMoved && Math.Abs(location.X - viewDragOrigin.X) + Math.Abs(location.Y - viewDragOrigin.Y) < 4) return;
        location.Offset(viewDragOffset);
        var area = PreviewBounds();
        var next = ClampViewCenter(HidPosition(location, area));
        if (next == viewCenter) return;
        var before = ViewPreviewRegion(area);
        viewDragMoved = true;
        viewCenter = next;
        QueueProfileSave();
        InvalidateCanvasChange(before, ViewPreviewRegion(area));
    }

    void FinishViewDrag()
    {
        viewDragging = false;
        preview.Capture = false;
        if (viewDragMoved)
        {
            PublishTouchCompatibility();
            activityStatus.Text = string.Format("已移动直径 {0:0.##} 像素的视角起滑区域。", 2 * ViewRadiusPixels());
        }
    }

    void BeginDrag(object sender, MouseEventArgs e)
    {
        if (IsResizing) return;
        if (mapping == null || viewLocked || itemSelectionCount != 0) return;
        if (e.Button != MouseButtons.Left) { SendTap("Mouse" + e.Button); return; }
        var area = PreviewBounds();
        var hit = HitCanvas(e.Location, area);
        int nearest = hit.Index;
        if (!hit.Edge.IsEmpty)
        {
            BeginMarkerResize(e.Location, hit.Edge, hit.Wheel ? null : displayedKeys[nearest], hit.Wheel, hit.RunRing);
            return;
        }
        var wheel = MarkerPosition(joystickCenter, area);
        if (joystickSlot < 0 && hit.Wheel)
        {
            ResetJoystickPreview();
            joystickDragging = true;
            joystickDragOffset = new Point(wheel.X - e.X, wheel.Y - e.Y);
            HideMarkerEditor();
            preview.Capture = true;
            return;
        }
        if (hit.View)
        {
            BeginViewDrag(e.Location);
            return;
        }
        if (nearest < 0) { SendTap("MouseLeft"); return; }
        if (selectedIndex >= 0 && selectedIndex != nearest)
            preview.Invalidate(Rectangle.Inflate(KeyBounds(displayedKeys[selectedIndex], area), 4, 4));
        selectedIndex = nearest;
        draggedKey = displayedKeys[nearest];
        preview.Invalidate(Rectangle.Inflate(KeyBounds(draggedKey, area), 4, 4));
        var marker = MarkerPosition(mapping[draggedKey], area);
        markerDragOffset = new Point(marker.X - e.X, marker.Y - e.Y);
        HideMarkerEditor();
        dragOrigin = e.Location;
        moved = false;
        preview.Capture = true;
    }

    void MoveDrag(object sender, MouseEventArgs e)
    {
        if (IsResizing) { MoveMarkerResize(e.Location); return; }
        if (viewDragging)
        {
            MoveViewDrag(e.Location);
            return;
        }
        if (joystickDragging)
        {
            MoveJoystickDrag(e.Location);
            return;
        }
        if (draggedKey == null)
        {
            UpdateMarkerEditor(e.Location);
            return;
        }
        if (!moved && e.Location == dragOrigin) return;
        var position = e.Location;
        position.Offset(markerDragOffset);
        var area = PreviewBounds();
        var next = HidPosition(position, area);
        if (MarkerPosition(mapping[draggedKey], area) == MarkerPosition(next, area)) return;
        var before = KeyBounds(draggedKey, area);
        moved = true;
        mapping[draggedKey] = next;
        InvalidateCanvasChange(before, KeyBounds(draggedKey, area));
    }

    void MoveJoystickDrag(Point position)
    {
        position.Offset(joystickDragOffset);
        var area = PreviewBounds();
        var next = HidPosition(position, area);
        if (MarkerPosition(joystickCenter, area) == MarkerPosition(next, area)) return;
        var before = WheelBounds(area);
        joystickCenter = next;
        QueueProfileSave();
        InvalidateCanvasChange(before, WheelBounds(area));
    }

    void EndDrag(object sender, MouseEventArgs e)
    {
        if (IsResizing)
        {
            if (e.Button != MouseButtons.Left) return;
            MoveMarkerResize(e.Location);
            FinishMarkerResize();
            UpdateMarkerEditor(e.Location);
            return;
        }
        if (e.Button == MouseButtons.Left && viewDragging)
        {
            MoveViewDrag(e.Location);
            FinishViewDrag();
            return;
        }
        if (e.Button == MouseButtons.Left && joystickDragging)
        {
            MoveJoystickDrag(e.Location);
            FinishJoystickDrag();
            return;
        }
        if (e.Button != MouseButtons.Left || draggedKey == null) return;
        MoveDrag(sender, e);
        FinishDrag();
        UpdateMarkerEditor(e.Location);
    }

    void FinishJoystickDrag()
    {
        joystickDragging = false;
        preview.Capture = false;
        PublishTouchCompatibility();
        activityStatus.Text = "已调整轮盘中心。";
    }

    void FinishDrag()
    {
        var key = draggedKey;
        draggedKey = null;
        preview.Capture = false;
        if (!moved) return;
        // 拖动只改坐标，不重新建立按键索引或整板重绘。
        PublishTouchCompatibility();
        QueueProfileSave();
        activityStatus.Text = "已调整 " + key + "。";
    }

    void AddMapping(object sender, EventArgs e)
    {
        if (RequireScreenSize()) ShowMappingEditor(null);
    }

    void ShowMappingEditor(string originalKey)
    {
        const int holdAction = 1, itemAction = 2;
        const int editorWidth = 620, inset = 28, secondColumn = 331, primaryField = 138, secondField = 442;
        const int rowHeight = 44, rowStep = 56, readRow = 12, actionRow = readRow + rowStep, shapeDetailRow = actionRow + rowStep;
        const int detailField = 172, footerHeight = 46;
        bool editing = originalKey != null;
        string binding = editing ? PhysicalKeyName(originalKey) : null;
        Point position = editing ? mapping[originalKey] : NewBindingPosition();
        int itemHold = 0;
        bool savedItemSelection = editing && itemSelections.TryGetValue(originalKey, out itemHold);
        PointerKeyAction pointerAction = PointerKeyAction.None;
        if (editing) pointerActions.TryGetValue(originalKey, out pointerAction);
        Size initialRectangle = Size.Empty;
        bool wasRectangle = editing && markerRectangles.TryGetValue(originalKey, out initialRectangle);
        if (!wasRectangle)
        {
            int diameter = editing ? MarkerSizeFor(originalKey) : NewMarkerSize;
            initialRectangle = new Size(ClampMarkerSize(diameter * 3 / 2), diameter);
        }
        using (var editorFont = new Font(Font.FontFamily, 12))
        using (var editor = new RoundedDialog(editing ? "编辑键位 · " + MarkerName(originalKey) : "添加键位", editorFont,
            new Size(editorWidth, 300), spacious: true))
        {
            var readKey = new SoftButton { Text = "读取按键", Bounds = new Rectangle(inset, readRow, 144, rowHeight), Radius = 12 };
            var hint = new Label { Text = editing ? MarkerName(originalKey) : "请先读取按键。",
                Bounds = new Rectangle(188, readRow, 398, rowHeight), TextAlign = ContentAlignment.MiddleLeft, ForeColor = SecondaryInk };
            var actionLabel = new Label { Text = "动作", Bounds = new Rectangle(inset, actionRow, 94, rowHeight), TextAlign = ContentAlignment.MiddleLeft };
            var action = new SoftComboBox { Bounds = new Rectangle(primaryField, actionRow, 154, rowHeight), AccessibleName = "动作" };
            action.Items.AddRange(new[] { "点击", "长按", "长按滑动" });
            action.SelectedIndex = savedItemSelection ? itemAction :
                editing && heldMappings.Contains(originalKey) ? holdAction : 0;
            var shapeLabel = new Label { Text = "形状", Bounds = new Rectangle(secondColumn, actionRow, 100, rowHeight), TextAlign = ContentAlignment.MiddleLeft };
            var shape = new SoftComboBox { Bounds = new Rectangle(secondField, actionRow, 144, rowHeight), AccessibleName = "形状" };
            shape.Items.AddRange(new[] { "圆形", "矩形" });
            shape.SelectedIndex = wasRectangle ? 1 : 0;
            var widthLabel = new Label { Text = "基准宽度（像素）", Bounds = new Rectangle(inset, shapeDetailRow, 107, rowHeight), TextAlign = ContentAlignment.MiddleLeft };
            var heightLabel = new Label { Text = "基准高度（像素）", Bounds = new Rectangle(secondColumn, shapeDetailRow, 107, rowHeight), TextAlign = ContentAlignment.MiddleLeft };
            var rectangleWidth = new NumericField(initialRectangle.Width, MinimumMarkerSize, MaximumMarkerSize)
                { Bounds = new Rectangle(primaryField, shapeDetailRow, 154, rowHeight), AccessibleName = "矩形宽度（像素）" };
            var rectangleHeight = new NumericField(initialRectangle.Height, MinimumMarkerSize, MaximumMarkerSize)
                { Bounds = new Rectangle(secondField, shapeDetailRow, 144, rowHeight), AccessibleName = "矩形高度（像素）" };
            var pointerLabel = new Label { Text = "指针", Left = inset, Size = new Size(94, rowHeight), TextAlign = ContentAlignment.MiddleLeft };
            var openPointer = new OptionRadioButton { Text = "呼出指针", Left = primaryField, Size = new Size(154, rowHeight) };
            var closePointer = new OptionRadioButton { Text = "关闭指针", Left = 306, Size = new Size(154, rowHeight) };
            var itemDelay = new NumericField(savedItemSelection ? itemHold : DefaultItemHoldMs, 0, MaximumItemHoldMs)
                { Left = detailField, Size = new Size(120, rowHeight) };
            var itemDelayLabel = new Label { Text = "长按等待 (ms)", Left = inset, Size = new Size(137, rowHeight), TextAlign = ContentAlignment.MiddleLeft };
            var positionHint = new Label { Text = "保存后可在操作板上拖动键位。", Left = inset, Width = 558, Height = 29,
                ForeColor = SecondaryInk, TextAlign = ContentAlignment.MiddleLeft };
            var apply = new SoftButton { Text = editing ? "确定" : "添加", Left = 306, Width = 134, Height = footerHeight, Radius = 12 };
            var cancel = new SoftButton { Text = "取消", Left = 452, Width = 134, Height = footerHeight, Radius = 12, DialogResult = DialogResult.Cancel };
            Action refreshFields = delegate
            {
                bool scroll = ScrollIndex(binding) >= 0;
                bool item = action.SelectedIndex == itemAction;
                bool rectangle = shape.SelectedIndex == 1;
                int pointerRow = shapeDetailRow + (rectangle ? rowStep : 0);
                int detailRow = pointerRow + rowStep;
                widthLabel.Visible = heightLabel.Visible = rectangleWidth.Visible = rectangleHeight.Visible = rectangle;
                pointerLabel.Top = openPointer.Top = closePointer.Top = pointerRow;
                itemDelay.Top = itemDelayLabel.Top = detailRow;
                openPointer.Checked = pointerAction == PointerKeyAction.Open;
                closePointer.Checked = pointerAction == PointerKeyAction.Close;
                action.Enabled = openPointer.Enabled = closePointer.Enabled = !scroll;
                itemDelay.Visible = itemDelayLabel.Visible = item;
                positionHint.Top = item ? itemDelay.Bottom + 3 : detailRow;
                apply.Top = cancel.Top = positionHint.Bottom + 18;
                editor.SetBodySize(new Size(editorWidth, apply.Bottom + 15));
                if (editor.Visible)
                {
                    var workArea = Screen.FromControl(editor).WorkingArea;
                    editor.Top = Math.Max(workArea.Top, Math.Min(editor.Top, workArea.Bottom - editor.Height));
                }
            };
            var reader = new KeyReader(editor, delegate(string name)
            {
                binding = name;
                bool scroll = ScrollIndex(name) >= 0;
                if (scroll)
                {
                    pointerAction = PointerKeyAction.None;
                    action.SelectedIndex = 0;
                }
                hint.Text = "当前按键 · " + MarkerName(name) + (scroll ? " · 每格点按一次" : string.Empty);
                refreshFields();
            }, captureScroll: true);
            readKey.Click += delegate
            {
                reader.Arm();
                hint.Text = "请按键盘键、鼠标按键，或滚动滚轮。";
            };
            openPointer.Click += delegate
            {
                pointerAction = pointerAction == PointerKeyAction.Open ? PointerKeyAction.None : PointerKeyAction.Open;
                refreshFields();
            };
            closePointer.Click += delegate
            {
                pointerAction = pointerAction == PointerKeyAction.Close ? PointerKeyAction.None : PointerKeyAction.Close;
                refreshFields();
            };
            action.SelectedIndexChanged += delegate { refreshFields(); };
            shape.SelectedIndexChanged += delegate { refreshFields(); };
            editor.Body.Controls.AddRange(new Control[]
            {
                readKey, hint, actionLabel, action, shapeLabel, shape,
                widthLabel, rectangleWidth, heightLabel, rectangleHeight,
                pointerLabel, openPointer, closePointer, positionHint,
                itemDelayLabel, itemDelay, apply, cancel
            });
            refreshFields();
            editor.AcceptButton = apply;
            editor.CancelButton = cancel;
            apply.Click += delegate
            {
                if (!ValidateNumberFields(editor)) return;
                if (binding == null)
                {
                    hint.Text = "请先读取按键。";
                    readKey.Focus();
                    return;
                }
                var code = ParseInputHotkey(binding);
                bool pointer = pointerAction != PointerKeyAction.None;
                if (pointer && (!IsBindableHotkey(code) || (joystickEnabled && DirectionKey(code))))
                {
                    hint.Text = "请选择未占用的键盘键。";
                    return;
                }
                bool samePhysicalKey = editing && StringComparer.OrdinalIgnoreCase.Equals(PhysicalKeyName(originalKey), binding);
                if (!samePhysicalKey && (ReservedForHotkey(code) ||
                    (joystickEnabled && (DirectionKey(code) || (joystickSwitchKey != Keys.None && code == joystickSwitchKey)))))
                {
                    hint.Text = "此键已用于热键或轮盘，请读取其他按键。";
                    return;
                }
                if (HasBindingConflict(binding, originalKey, pointer))
                {
                    hint.Text = "指针操作需要独立按键。";
                    return;
                }
                string id = samePhysicalKey && !(pointer && DuplicateChannel(originalKey) >= 0)
                    ? originalKey : AllocateBindingId(binding);
                if (id == null)
                {
                    hint.Text = "重复键位通道已用完。";
                    return;
                }
                bool renamed = editing && !StringComparer.OrdinalIgnoreCase.Equals(originalKey, id);
                if (renamed)
                {
                    mapping.Remove(originalKey);
                    int savedSize;
                    if (markerSizes.TryGetValue(originalKey, out savedSize))
                    {
                        markerSizes.Remove(originalKey);
                        markerSizes[id] = savedSize;
                    }
                    itemSelections.Remove(originalKey);
                    markerRectangles.Remove(originalKey);
                    heldMappings.Remove(originalKey);
                    pointerActions.Remove(originalKey);
                }
                mapping[id] = position;
                if (!editing) markerSizes[id] = NewMarkerSize;
                if (shape.SelectedIndex == 1) markerRectangles[id] = new Size(rectangleWidth.Value, rectangleHeight.Value);
                else markerRectangles.Remove(id);
                if (pointer) pointerActions[id] = pointerAction;
                else pointerActions.Remove(id);
                if (action.SelectedIndex == itemAction) itemSelections[id] = itemDelay.Value;
                else itemSelections.Remove(id);
                bool hold = action.SelectedIndex == holdAction;
                if (hold) heldMappings.Add(id);
                else heldMappings.Remove(id);
                SetMap(mapping, id);
                QueueProfileSave();
                status.Text = pointer ? "已绑定 " + MarkerName(binding) + " · " +
                    (pointerAction == PointerKeyAction.Open ? "呼出指针" : "关闭指针")
                    : editing ? "已更新键位。" : "已添加键位，可在操作板上拖动。";
                editor.DialogResult = DialogResult.OK;
            };
            StyleDialog(editor, apply);
            apply.Tone = ButtonTone.Filled;
            Application.AddMessageFilter(reader);
            try { editor.ShowDialog(this); }
            finally { Application.RemoveMessageFilter(reader); }
        }
    }


    bool ConfirmAction(string title, string detail, string command)
    {
        int detailHeight = Math.Max(47, TextRenderer.MeasureText(detail, Font, new Size(310, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height);
        int buttonTop = 23 + detailHeight;
        using (var dialog = new RoundedDialog(title, Font, new Size(350, buttonTop + 50)))
        {
            var replace = new SoftButton { Text = command, DialogResult = DialogResult.Yes,
                Tone = ButtonTone.Red,
                Left = 151, Top = buttonTop, Size = new Size(83, 30) };
            var cancel = new SoftButton { Text = "取消", DialogResult = DialogResult.Cancel,
                Left = 247, Top = buttonTop, Size = new Size(83, 30) };
            dialog.Body.Controls.AddRange(new Control[] {
                new Label { Text = detail, Left = 20, Top = 12, Size = new Size(310, detailHeight),
                    ForeColor = dialog.ForeColor },
                replace, cancel
            });
            dialog.CancelButton = cancel;
            dialog.ActiveControl = cancel;
            return dialog.ShowDialog(this) == DialogResult.Yes;
        }
    }

    void RemoveMapping(string key)
    {
        if (!mapping.Remove(key)) return;
        RemoveMappingSettings(key);
        SetMap(mapping);
        QueueProfileSave();
        status.Text = "已删除键位 · " + MarkerName(key);
    }

    void ConfirmClearMappings(object sender, EventArgs e)
    {
        if (mapping.Count == 0) return;
        if (ConfirmAction("清除所有按键", "清除当前配置的所有键位？", "清除"))
            ClearMappings();
    }

    void ClearMappings()
    {
        int count = mapping.Count;
        ReleaseAll();
        if (writer != null) writer.ClearTouches();
        foreach (string key in mapping.Keys) RemoveMappingSettings(key);
        mapping.Clear();
        SetMap(mapping);
        QueueProfileSave();
        status.Text = string.Format("已清除 {0} 个键位。", count);
    }

    void RemoveMappingSettings(string key)
    {
        markerSizes.Remove(key);
        markerRectangles.Remove(key);
        heldMappings.Remove(key);
        itemSelections.Remove(key);
        pointerActions.Remove(key);
    }

    List<string> ProfileEntries()
    {
        var entries = new List<string> { "[Tap]" };
        foreach (var entry in mapping)
            entries.Add(string.Format(CultureInfo.InvariantCulture, "{0}={1:0.########}|{2:0.########}",
                entry.Key, entry.Value.X / 32767.0, entry.Value.Y / 32767.0));
        entries.Add("[ScreenPixels]");
        entries.Add(HasScreenSize
            ? string.Format(CultureInfo.InvariantCulture, "Size={0},{1}", configuredScreenPixels.Width, configuredScreenPixels.Height)
            : "Size=");
        if (!projectionPixels.IsEmpty)
            entries.Add(string.Format(CultureInfo.InvariantCulture, "MirrorProjection={0},{1}", projectionPixels.Width, projectionPixels.Height));
        if (HasScreenSize)
            entries.Add("LayoutBaseShortSide=" + LayoutShortSide.ToString(CultureInfo.InvariantCulture));
        entries.Add(string.Format(CultureInfo.InvariantCulture, "Rotation={0}", mappingRotation));
        if (UsesAndroidTouch) entries.Add("Platform=Android");
        if (HarmonyTarget) entries.Add("PointerMode=HarmonyOS");
        entries.Add("[KeySizes]");
        foreach (var entry in markerSizes)
            entries.Add(string.Format(CultureInfo.InvariantCulture, "{0}={1}", entry.Key, entry.Value));
        if (markerRectangles.Count != 0)
        {
            entries.Add("[KeyRectangles]");
            foreach (var entry in markerRectangles)
                entries.Add(string.Format(CultureInfo.InvariantCulture, "{0}={1},{2}", entry.Key, entry.Value.Width, entry.Value.Height));
        }
        entries.Add("[ViewArea]");
        var viewBounds = ViewRegion();
        entries.Add(string.Format(CultureInfo.InvariantCulture, "Bounds={0},{1},{2},{3}",
            viewBounds.Left, viewBounds.Top, viewBounds.Right, viewBounds.Bottom));
        entries.Add(string.Format(CultureInfo.InvariantCulture, "Center={0},{1}", viewCenter.X, viewCenter.Y));
        entries.Add(string.Format(CultureInfo.InvariantCulture, "Gain={0}", viewGain));
        if (!viewReferenceSize.IsEmpty)
            entries.Add(string.Format(CultureInfo.InvariantCulture, "ReferenceSize={0},{1}", viewReferenceSize.Width, viewReferenceSize.Height));
        if (separateTap) entries.Add("SeparateTap=1");
        entries.Add(fourthPointNear ? "FourthPointNear=1" : "FourthPointNear=0");
        entries.Add("[CanvasTools]");
        entries.Add(joystickPresent ? "Joystick=1" : "Joystick=0");
        entries.Add(viewPresent ? "View=1" : "View=0");
        entries.Add("[JoystickKeys]");
        entries.Add("Directions=" + string.Join(",", Array.ConvertAll(directionBindings, MappingKeyName)));
        entries.Add("[Joystick]");
        entries.Add(string.Format(CultureInfo.InvariantCulture, "Settings={0},{1},{2},{3}",
            joystickEnabled ? 1 : 0, joystickCenter.X, joystickCenter.Y, joystickRadius));
        entries.Add("[JoystickMotion]");
        entries.Add(string.Format(CultureInfo.InvariantCulture, "Settings={0},{1},{2}",
            joystickRunRadius, 0, joystickSwitchKey == Keys.None ? string.Empty : MappingKeyName(joystickSwitchKey)));
        if (joystickHoldToRun) entries.Add("RunMode=Hold");
        // 保留旧布局的零值，避免其他客户端按默认值启用轮盘偏移。
        entries.Add("StartSpreadPercent=0");
        entries.Add("[Hold]");
        foreach (var key in heldMappings) entries.Add(key);
        if (itemSelections.Count > 0)
        {
            entries.Add("[ItemSelect]");
            foreach (var entry in itemSelections)
                entries.Add(string.Format(CultureInfo.InvariantCulture, "{0}={1}", entry.Key, entry.Value));
        }
        entries.Add("[Pointer]");
        entries.Add("Hotkey=" + InputHotkeyName(pointerKey));
        if (viewKey != DefaultViewKey)
        {
            entries.Add("[ViewHotkey]");
            entries.Add("Hotkey=" + InputHotkeyName(viewKey));
        }
        if (pointerActions.Count != 0)
        {
            entries.Add("[PointerActions]");
            foreach (var entry in pointerActions)
                entries.Add(entry.Key + "=" + ((int)entry.Value).ToString(CultureInfo.InvariantCulture));
        }
        return entries;
    }

    void SaveMapping(object sender, EventArgs e)
    {
        using (var dialog = new SaveFileDialog { Title = "保存键位", Filter = "键位文件 (*.ini)|*.ini", FileName = "键位.ini" })
        {
            if (ShowFileDialog(dialog) != DialogResult.OK) return;
            try
            {
                File.WriteAllLines(dialog.FileName, ProfileEntries(), new UTF8Encoding(true));
                ShowCanvasNotice("已保存 " + Path.GetFileName(dialog.FileName));
            }
            catch (Exception error) { status.Text = error.Message; }
        }
    }

    void SetMap(Dictionary<string, Point> points, string selected = null)
    {
        HideMarkerEditor();
        waitingHolds.Clear();
        duplicateTaps.Clear();
        mapping = points;
        clearMappingsButton.Enabled = points.Count != 0;
        IndexBindings();
        RefreshWindowsKeys();
        RefreshInputHotkeys();
        displayedKeys.Clear();
        displayedKeys.AddRange(points.Keys);
        displayedKeys.Sort(StringComparer.OrdinalIgnoreCase);
        selectedIndex = selected == null ? -1 : displayedKeys.FindIndex(
            delegate(string label) { return string.Equals(label, selected, StringComparison.OrdinalIgnoreCase); });
        PublishTouchCompatibility();
        preview.Invalidate();
    }

    static Dictionary<string, Point> Parse(string content)
    {
        var points = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
        var assignedChannels = new HashSet<int>();
        foreach (var line in content.Split('\n'))
        {
            if (Regex.IsMatch(line.Trim(), @"^\[(ClickRange|ClickRangePixels|ScreenPixels|Swipe|ItemSelect|Hold|HoldMotion|RoundRange|KeySizes|KeyRectangles|Joystick|JoystickMotion|JoystickKeys|ViewArea|ViewSlide|CanvasTools|Pointer|PointerActions|PointerHold|PointerDelay|Sequences|MacroTrigger|MacroRepeat)\]$", RegexOptions.IgnoreCase)) break;
            var item = Regex.Match(line, @"^\s*(?:1\|)?([^=|]+)=([0-9.]+)\|([0-9.]+)(?:\||\s*$)");
            if (!item.Success) continue;
            string id = item.Groups[1].Value.Trim();
            int duplicate = DuplicateChannel(id);
            if (duplicate < 0 && id.Contains("#")) continue;
            var key = Regex.Replace(PhysicalKeyName(id), "键$", "");
            switch (key)
            {
                case "左": case "左鼠标": key = "MouseLeft"; break;
                case "右": case "右鼠标": key = "MouseRight"; break;
                case "中": case "中鼠标": key = "MouseMiddle"; break;
                case "滚轮上滑": case "滚轮↑": key = "MouseWheelUp"; break;
                case "滚轮下滑": case "滚轮↓": key = "MouseWheelDown"; break;
                case "空格": key = "Space"; break;
            }
            if (key.Equals("Esc", StringComparison.OrdinalIgnoreCase)) key = "Escape";
            if (Regex.IsMatch(key, @"^[0-9]$")) key = "D" + key;
            int mouse = Array.FindIndex(MouseNames, delegate(string name) { return name.Equals(key, StringComparison.OrdinalIgnoreCase); });
            int scroll = ScrollIndex(key);
            if (mouse >= 0) key = MouseNames[mouse];
            else if (scroll >= 0) key = ScrollNames[scroll];
            else
            {
                var code = ParseKeyboardName(key);
                if (code == Keys.None) continue;
                key = MappingKeyName(code);
            }
            double x, y;
            if (!double.TryParse(item.Groups[2].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out x)
                || !double.TryParse(item.Groups[3].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out y)
                || x > 1 || y > 1) continue;
            if (duplicate >= 0)
            {
                if (!assignedChannels.Add(duplicate)) continue;
                key += "#" + duplicate.ToString(CultureInfo.InvariantCulture);
            }
            points[key] = new Point((int)Math.Round(x * 32767), (int)Math.Round(y * 32767));
        }
        return points;
    }
}
