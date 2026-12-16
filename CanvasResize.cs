using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed partial class Mapper
{
    // 只扩展边缘命中，不改变实际尺寸。小键位总要留出可移动的中心。
    const int EdgeSlop = 5;
    struct CanvasHit
    {
        public int Index;
        public bool Wheel, RunRing, View;
        public PointF Edge;
        public bool Empty { get { return Index < 0 && !Wheel && !View; } }
    }

    const int WheelGapPixels = 5;

    static PointF CircleEdge(Point at, Point center, double radius)
    {
        double x = at.X - center.X, y = at.Y - center.Y;
        double distance = Math.Sqrt(x * x + y * y);
        if (distance == 0 || distance < radius - Math.Min(EdgeSlop, radius / 3) ||
            distance > radius + EdgeSlop) return PointF.Empty;
        return new PointF((float)(x / distance), (float)(y / distance));
    }

    static int EdgeSide(int offset, int length)
    {
        int inside = Math.Min(EdgeSlop, length / 4);
        if (offset <= inside) return -1;
        if (offset >= length - inside) return 1;
        return 0;
    }

    PointF KeyEdge(string key, Point at, Rectangle area)
    {
        var center = MarkerPosition(mapping[key], area);
        var bounds = MarkerBounds(key, center, area);
        if (at.X < bounds.Left - EdgeSlop || at.X > bounds.Right + EdgeSlop ||
            at.Y < bounds.Top - EdgeSlop || at.Y > bounds.Bottom + EdgeSlop || at == center)
            return PointF.Empty;
        if (!markerRectangles.ContainsKey(key)) return CircleEdge(at, center, bounds.Width / 2.0);
        return new PointF(EdgeSide(at.X - bounds.Left, bounds.Width), EdgeSide(at.Y - bounds.Top, bounds.Height));
    }

    // 悬停、按下和左键热键共用命中顺序。外沿不能抢走其他键位的内部或视角眼睛。
    CanvasHit HitCanvas(Point at, Rectangle area)
    {
        var hit = new CanvasHit { Index = -1 };
        if (mapping == null || !preview.ClientRectangle.Contains(at)) return hit;
        hit.Index = MarkerAt(at, area);
        if (viewPresent &&
            ViewEyeBounds(area, ViewPreviewRegion(area)).Contains(at))
            return new CanvasHit { Index = -1, View = true };
        if (hit.Index >= 0)
        {
            hit.Edge = KeyEdge(displayedKeys[hit.Index], at, area);
            return hit;
        }
        if (joystickPresent && area.Contains(at))
        {
            var center = MarkerPosition(ActiveJoystickCenter, area);
            double scale = LayoutPreviewScale(area);
            double walk = joystickRadius * scale, run = joystickRunRadius * scale;
            double x = at.X - center.X, y = at.Y - center.Y;
            double distance = Math.Sqrt(x * x + y * y);
            // 命中带相交时只选最近的一圈。旧布局两圈重合时，可从线内侧或外侧分开。
            hit.RunRing = run == walk ? distance > walk : Math.Abs(distance - run) < Math.Abs(distance - walk);
            hit.Edge = CircleEdge(at, center, hit.RunRing ? run : walk);
            hit.Wheel = !hit.Edge.IsEmpty || InJoystick(at, area);
            if (hit.Wheel) return hit;
        }
        for (int i = displayedKeys.Count - 1; i >= 0; --i)
        {
            hit.Edge = KeyEdge(displayedKeys[i], at, area);
            if (hit.Edge.IsEmpty) continue;
            hit.Index = i;
            return hit;
        }
        hit.View = InViewCircle(at, area);
        return hit;
    }

    static Cursor EdgeCursor(PointF edge)
    {
        if (edge.IsEmpty) return Cursors.Default;
        // 与最近的水平、垂直或对角方向对齐。
        const double slope = 0.41421356237; // tan(22.5°)
        if (Math.Abs(edge.Y) <= Math.Abs(edge.X) * slope) return Cursors.SizeWE;
        if (Math.Abs(edge.X) <= Math.Abs(edge.Y) * slope) return Cursors.SizeNS;
        return edge.X * edge.Y > 0 ? Cursors.SizeNWSE : Cursors.SizeNESW;
    }

    PointF resizeEdge;
    string resizingKey;
    bool resizingJoystick, resizeFromRun;
    Point resizeStart;
    int resizeStartSize;
    Size resizeStartExtent;
    bool IsResizing { get { return !resizeEdge.IsEmpty; } }

    void BeginMarkerResize(Point at, PointF edge, string key, bool wheel, bool runRing = false)
    {
        HideMarkerEditor();
        resizeStart = at;
        resizeEdge = edge;
        resizingKey = key;
        resizingJoystick = wheel;
        resizeFromRun = runRing;
        if (wheel) resizeStartSize = runRing ? joystickRunRadius : joystickRadius;
        else
        {
            resizeStartSize = MarkerSizeFor(key);
            resizeStartExtent = MarkerExtent(key);
        }
        preview.Cursor = EdgeCursor(edge);
        preview.Capture = true;
    }

    void MoveMarkerResize(Point at)
    {
        // 沿按下时的外法线缩放，固定中心。越过中心不会翻转，贴边按下也不会跳变。
        var area = PreviewBounds();
        double scale = LayoutPreviewScale(area);
        double dx = (at.X - resizeStart.X) * (double)resizeEdge.X / scale;
        double dy = (at.Y - resizeStart.Y) * (double)resizeEdge.Y / scale;
        if (resizingJoystick) ResizeJoystick((int)Math.Round(resizeStartSize + dx + dy), area);
        else if (markerRectangles.ContainsKey(resizingKey))
        {
            var extent = new Size(ClampMarkerSize(resizeStartExtent.Width + (int)Math.Round(2 * dx)),
                ClampMarkerSize(resizeStartExtent.Height + (int)Math.Round(2 * dy)));
            if (extent == markerRectangles[resizingKey]) return;
            var before = KeyBounds(resizingKey, area);
            markerRectangles[resizingKey] = extent;
            QueueProfileSave();
            InvalidateCanvasChange(before, KeyBounds(resizingKey, area));
        }
        else SetMarkerSize(resizingKey, resizeStartSize + (int)Math.Round(2 * (dx + dy)));
    }

    int MinimumWheelGap(double scale)
    {
        // 布局存储单位随目标分辨率缩放，向上取整，避免间距被舍入成 4 像素。
        return (int)Math.Ceiling(WheelGapPixels / scale);
    }

    void ResizeJoystick(int radius, Rectangle area)
    {
        int current = resizeFromRun ? joystickRunRadius : joystickRadius;
        if (radius == current) return;
        int gap = MinimumWheelGap(Math.Min(LayoutPreviewScale(area), LayoutPixels(1)));
        int min = resizeFromRun ? joystickRadius + gap : 1;
        int max = resizeFromRun ? 4096 : joystickRunRadius - gap;
        if (min > max) return; // 旧配置没有可用空间时，不挤动另一圈。
        radius = Math.Max(min, Math.Min(max, radius));
        if (radius == current) return;
        var before = WheelBounds(area);
        if (resizeFromRun) joystickRunRadius = radius;
        else joystickRadius = radius;
        QueueProfileSave();
        InvalidateCanvasChange(before, WheelBounds(area));
    }

    Rectangle WheelBounds(Rectangle area)
    {
        var center = MarkerPosition(ActiveJoystickCenter, area);
        int r = Math.Max(24, (int)Math.Ceiling(Math.Max(joystickRadius, joystickRunRadius) * LayoutPreviewScale(area)));
        return new Rectangle(center.X - r, center.Y - r, r * 2 + 1, r * 2 + 1);
    }

    Rectangle KeyBounds(string key, Rectangle area)
    {
        return MarkerBounds(key, MarkerPosition(mapping[key], area), area);
    }

    void InvalidateCanvasChange(Rectangle before, Rectangle after)
    {
        preview.InvalidateDrag(before, after);
    }

    void FinishMarkerResize()
    {
        if (!IsResizing) return;
        var key = resizingKey;
        bool wheel = resizingJoystick;
        resizeEdge = PointF.Empty;
        resizingKey = null;
        resizingJoystick = false;
        preview.Capture = false;
        preview.Cursor = Cursors.Default;
        if (!wheel && key == null) return;
        if (wheel && joystickSlot >= 0) UpdateJoystickDirection();
        PublishTouchCompatibility();
        activityStatus.Text = wheel ? string.Format("轮盘半径 · 走路 {0:0.##} 像素 · 奔跑 {1:0.##} 像素",
            LayoutPixels(joystickRadius), LayoutPixels(joystickRunRadius))
            : MarkerSizeText(key);
    }
}
