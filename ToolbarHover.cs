using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed partial class Mapper
{
    sealed class ToolbarHover
    {
        const double TransitionMs = 145;
        readonly Control control;
        readonly Stopwatch clock = new Stopwatch();
        System.Windows.Forms.Timer frames;
        double from, target;

        public double Progress { get; private set; }

        public ToolbarHover(Control control)
        {
            this.control = control;
            control.MouseEnter += delegate { if (control.Enabled) MoveTo(1); };
            control.MouseLeave += delegate { MoveTo(0); };
            control.MouseDown += delegate { control.Invalidate(); };
            control.MouseUp += delegate { control.Invalidate(); };
            control.EnabledChanged += delegate { if (!control.Enabled) Reset(); };
            control.VisibleChanged += delegate { if (!control.Visible) Reset(); };
            control.Disposed += delegate { if (frames != null) frames.Dispose(); };
        }

        void MoveTo(double end)
        {
            if (target == end) return;
            if (frames == null)
            {
                frames = new System.Windows.Forms.Timer { Interval = 15 };
                frames.Tick += delegate
                {
                    double fraction = Math.Min(1, clock.Elapsed.TotalMilliseconds / TransitionMs);
                    Progress = from + (target - from) * EaseDialogTransition(fraction);
                    if (fraction >= 1) frames.Stop();
                    control.Invalidate();
                };
            }
            from = Progress;
            target = end;
            clock.Restart();
            frames.Start();
        }

        void Reset()
        {
            if (frames != null) frames.Stop();
            Progress = from = target = 0;
            control.Invalidate();
        }

        public Rectangle Paint(Graphics graphics, Color fill, Color border, int radius, bool pressed, bool dropdown = false)
        {
            var bounds = control.ClientRectangle;
            double lift = pressed || !control.Enabled ? 0 : Progress;
            int sideInset = dropdown ? 5 : 2;
            var face = new Rectangle(sideInset, 3, bounds.Width - 2 * sideInset - 1, bounds.Height - 7);
            face.Offset(0, (pressed ? 1 : 0) - (int)Math.Round(lift * 2));
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            double shadow = dropdown && control.Enabled ? (pressed ? 0.28 : 0.55 + lift * 0.4) : lift;
            if (shadow > 0 && !SystemInformation.HighContrast)
                PaintControlShadow(graphics, face, radius, shadow, horizontalSpread: dropdown ? 4 : 2, drop: dropdown ? 2 : 3);
            fill = Color.FromArgb(fill.A + (int)((255 - fill.A) * lift * 0.65), fill);
            Color shine = ThemedColor(0xFFFFFF, 0x465268);
            Color top = Color.FromArgb(fill.A, (fill.R + shine.R) / 2, (fill.G + shine.G) / 2, (fill.B + shine.B) / 2);
            using (var path = RoundedPath(face, radius))
            using (var surface = new LinearGradientBrush(face, top, fill, LinearGradientMode.Vertical))
            using (var edge = new Pen(border))
            {
                graphics.FillPath(surface, path);
                graphics.DrawPath(edge, path);
            }
            return face;
        }
    }
}
