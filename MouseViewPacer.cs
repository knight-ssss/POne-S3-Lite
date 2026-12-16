using System;
using System.Drawing;

internal sealed partial class Mapper
{
    // 收起指针后，应用可能把第一段手势交给尚未消失的菜单。仅对跨过
    // 此边界的连续鼠标滑动续一次触。状态和鼠标队列共用 stateLock。
    struct PointerReturnStroke
    {
        // 允许 125 Hz 鼠标偶尔隔一份报告。停手后由正常滑动逻辑接管。
        const int QuietMs = 20, ContinuousMs = 80, DrainMs = 5;
        long pointerUntil, mouseUntil, checkAt, drainUntil;
        int reports;

        public void PointerMoved(long now) { pointerUntil = now + QuietMs; }

        // 关闭键的点击和视角相隔 50 ms，大于 20 ms 连续移动窗口。
        // 只锁存收起时是否在移动，不保存任何坐标或位移，下一次 Begin 即消费。
        bool movingAtCloseTap;

        public void MarkCloseTap(long now) { movingAtCloseTap = now < pointerUntil; }

        public void Begin(long now, bool returning)
        {
            bool recent = returning && (movingAtCloseTap || now < pointerUntil);
            this = default(PointerReturnStroke);
            if (recent) mouseUntil = now + QuietMs;
        }

        public void Observe(long now, bool mouse)
        {
            if (mouseUntil == 0) return;
            if (!mouse || now >= mouseUntil) { mouseUntil = 0; return; }
            mouseUntil = now + QuietMs;
            reports++;
        }

        public bool Wait(long now, bool inputAlive, ref long wakeAt)
        {
            if (mouseUntil == 0) return false;
            if (!inputAlive || now >= mouseUntil) { mouseUntil = 0; return false; }
            if (now >= drainUntil) return false;
            wakeAt = Math.Min(wakeAt, drainUntil);
            return true;
        }

        public void Written(long now)
        {
            if (drainUntil != 0) drainUntil = now + DrainMs;
        }

        public bool BeforeSample(long now, MouseViewPacer pacer, out bool startDrain)
        {
            startDrain = false;
            if (mouseUntil == 0 || reports == 0 || !pacer.HasPending) return false;
            if (drainUntil != 0)
            {
                // 前一段最后一笔已由固件平滑处理。只有收到后续位移才换会话，
                // 用原队列分摊这几毫秒内的位移，不重复首段或丢弃转向。
                pacer.SpreadBufferedMotion(reports);
                mouseUntil = 0;
                return true;
            }
            reports = 0;
            if (checkAt == 0) checkAt = now + ContinuousMs;
            else if (now >= checkAt)
            {
                drainUntil = now + DrainMs;
                startDrain = true;
            }
            return false;
        }
    }

    // 板卡掌握完整的 HID 显示区域，HDMI 镜像留边只在主程序可见。
    // 将按频率发送的累计位移转换为该区域内受限的滑动。
    sealed class MirrorViewWindow
    {
        const int UnitsPerAxisStep = 256, IdleMs = 200;
        Rectangle travel;
        ushort sourceSession, wireSession;
        uint previousX, previousY, originX, originY;
        long lastMove;
        bool active;

        public void Apply(ref WireView view, long now, bool earlyLift, bool resume = false)
        {
            if (!view.Enabled)
            {
                active = false;
                // 设备可能在消费禁用帧前就收到下一次启用。保留最后启用的编号。
                if (wireSession != 0) view.Session = wireSession;
                return;
            }
            bool mirrored = !view.MirrorFrame.IsEmpty;
            bool newSession = !active || sourceSession != view.Session;
            if (newSession) previousX = previousY = 0;
            bool moved = previousX != view.TotalX || previousY != view.TotalY;
            long dx = unchecked((int)(view.TotalX - originX)), dy = unchecked((int)(view.TotalY - originY));
            // 普通滑动的固件边界以选中的落点为中心对称。
            // 单份报告超过本次滑动范围时，板卡在边界内逐步处理剩余位移。
            bool endMirrorStroke = mirrored && moved &&
                (now - lastMove >= IdleMs || Math.Abs(dx) >= (long)travel.Width * UnitsPerAxisStep / 2 ||
                 Math.Abs(dy) >= (long)travel.Height * UnitsPerAxisStep / 2);
            if (newSession || resume || endMirrorStroke)
            {
                if (mirrored) PickStroke(view.Bounds, view.MirrorFrame, earlyLift);
                // 线上会话号独立于 UI。快速呼出再收起时，禁用帧可能已被合并，
                // 此时新逻辑会话仍须避开前一次续触实际写出的编号。
                wireSession = wireSession == 0 && !mirrored ? view.Session :
                    wireSession == ushort.MaxValue ? (ushort)1 : (ushort)(wireSession + 1);
                originX = previousX;
                originY = previousY;
                sourceSession = view.Session;
                active = true;
            }
            if (moved) lastMove = now;
            previousX = view.TotalX;
            previousY = view.TotalY;
            view.Session = wireSession;
            view.TotalX = unchecked(previousX - originX);
            view.TotalY = unchecked(previousY - originY);
            if (!mirrored) return;
            view.StartRegionOnly = false;
            view.Bounds = travel;
        }

        void PickStroke(Rectangle region, Rectangle frame, bool earlyLift)
        {
            if (frame.Width < 2 || frame.Height < 2)
            {
                travel = frame;
                return;
            }
            int x = region.Left + region.Width / 2;
            int y = region.Top + region.Height / 2;
            x = Math.Max(frame.Left + 1, Math.Min(frame.Right - 1, x));
            y = Math.Max(frame.Top + 1, Math.Min(frame.Bottom - 1, y));
            double inset = earlyLift ? .10 : 0;
            int rx = TravelRadius(x - frame.Left, frame.Right - x, frame.Width, inset);
            int ry = TravelRadius(y - frame.Top, frame.Bottom - y, frame.Height, inset);
            travel = Rectangle.FromLTRB(x - rx, y - ry, x + rx, y + ry);
        }

        static int TravelRadius(int before, int after, int extent, double inset)
        {
            int room = Math.Min(before, after);
            int margin = Math.Max(1, (int)Math.Round(extent * inset));
            return Math.Max(1, room - Math.Min(margin, room / 2));
        }
    }

    // 所有访问均在持有 BridgeWriter.stateLock 时进行。
    sealed class MouseViewPacer
    {
        const int MaxQueuedReports = 4;
        readonly Point[] pending = new Point[MaxQueuedReports];
        int head, count;
        uint originX, originY;

        public bool HasPending { get { return count != 0; } }

        public void Reset(uint x = 0, uint y = 0)
        {
            head = count = 0;
            originX = x;
            originY = y;
        }

        public void Observe(WireView previous, WireView target, bool mouse, bool sameSession)
        {
            if (!sameSession)
            {
                Reset(target.TotalX, target.TotalY);
                return;
            }
            int dx = unchecked((int)(target.TotalX - previous.TotalX));
            int dy = unchecked((int)(target.TotalY - previous.TotalY));
            if (dx == 0 && dy == 0) return;
            if (!mouse)
            {
                // 自动移动只平移一次起点，无需消耗鼠标报告。
                originX = unchecked(originX + (uint)dx);
                originY = unchecked(originY + (uint)dy);
                return;
            }
            var delta = new Point(dx, dy);
            if (count != 0)
            {
                int tail = (head + count - 1) % pending.Length;
                Point last = pending[tail];
                // 轴上的零位移不会改变方向。同向位移由下一份到期报告一起发送。
                if (SameDirection(last.X, dx) && SameDirection(last.Y, dy))
                {
                    pending[tail] = Combine(last, delta);
                    return;
                }
            }
            if (count == pending.Length)
            {
                // 积压时合并最早的两段，腾出位置保留最近的转向。
                int second = (head + 1) % pending.Length;
                Point combined = Combine(pending[head], pending[second]);
                pending[second] = combined;
                head = second;
                count--;
                if (combined.IsEmpty)
                {
                    head = (head + 1) % pending.Length;
                    count--;
                }
            }
            pending[(head + count) % pending.Length] = delta;
            count++;
        }

        static bool SameDirection(int first, int second)
        {
            return first == 0 || second == 0 || (first < 0) == (second < 0);
        }

        static Point Combine(Point first, Point second)
        {
            return new Point(unchecked(first.X + second.X), unchecked(first.Y + second.Y));
        }

        // 收起指针期间同向位移已经合并。利用队列剩余槽位分摊较大的位移，
        // 保留反向顺序和整数余量；仍由发送器按原来的 1 kHz 上限逐笔采样。
        public void SpreadBufferedMotion(int reports)
        {
            while (count < Math.Min(reports, pending.Length))
            {
                int index = -1;
                long largest = 1;
                for (int i = 0; i < count; i++)
                {
                    Point delta = pending[(head + i) % pending.Length];
                    long extent = Math.Max(Math.Abs((long)delta.X), Math.Abs((long)delta.Y));
                    if (extent <= largest) continue;
                    largest = extent;
                    index = i;
                }
                if (index < 0) break;
                for (int i = count; i > index + 1; i--)
                    pending[(head + i) % pending.Length] = pending[(head + i - 1) % pending.Length];
                int slot = (head + index) % pending.Length;
                Point whole = pending[slot], first = new Point(whole.X / 2, whole.Y / 2);
                pending[slot] = first;
                pending[(slot + 1) % pending.Length] = new Point(whole.X - first.X, whole.Y - first.Y);
                count++;
            }
        }

        public bool Sample(ref WireView frame)
        {
            if (count != 0)
            {
                Point delta = pending[head];
                head = (head + 1) % pending.Length;
                count--;
                originX = unchecked(originX + (uint)delta.X);
                originY = unchecked(originY + (uint)delta.Y);
            }
            frame.TotalX = originX;
            frame.TotalY = originY;
            return HasPending;
        }
    }
}
