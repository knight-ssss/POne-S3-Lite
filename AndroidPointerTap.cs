using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;

internal sealed partial class Mapper
{
    // 虚拟键最大为 254，各键位映射都不会占用这个通道。
    const ushort AndroidPointerTapChannel = KeyboardBase + 255;
    const ushort PointerTapMs = 36;
    readonly Queue<AndroidPointerPress> androidPointerPresses = new Queue<AndroidPointerPress>();
    AndroidPointerPress androidPhysicalPress, androidActivePress;
    AbsolutePointerPosition androidCursor = new AbsolutePointerPosition(new Point(16384, 16384));
    bool androidUsbPointerActive;

    sealed class AndroidPointerPress
    {
        public Point Start, End;
        public bool Released, Finishing;
        public ActiveTouch Contact;
    }

    sealed partial class BridgeWriter
    {
        const int PenRefreshMs = 140;
        Point penPosition, lastSentPenPosition;
        bool penVisible, penBarrel, penDirty;
        long nextPenSend, penRefreshAt;

        public void SetPenHover(bool visible, Point position, bool barrel)
        {
            lock (stateLock)
            {
                if (penVisible == visible && (!visible || (penPosition == position && penBarrel == barrel))) return;
                penVisible = visible;
                penPosition = position;
                penBarrel = barrel;
                penDirty = true;
            }
            updated.Set();
        }

        public void EndAndroidPointer()
        {
            lock (stateLock)
            {
                // 窗口可能已经回收了按压对象，发送队列仍有结束帧待重试。
                // 按通道当前代次释放，不能把旧拖动的结束帧带到关闭键或视角之后。
                var contact = channels[AndroidPointerTapChannel].State;
                if (contact.Active)
                    Publish(AndroidPointerTapChannel, new WireContact { Generation = contact.Generation }, null);
                SetPenHover(false, Point.Empty, false);
            }
        }

        public void RefreshPenHover()
        {
            lock (stateLock) penRefreshAt = 0;
            updated.Set();
        }

        bool SendPenHover(long now, bool inputAlive, ref long wakeAt)
        {
            if (SendStylus(now, inputAlive, ref wakeAt)) return true;
            byte[] report;
            lock (stateLock)
            {
                if (clearTouches || !SupportsUsbPointer || (penVisible && !inputAlive) || (!penVisible && !penDirty)) return false;
                long due = penDirty ? nextPenSend : Math.Max(nextPenSend, penRefreshAt);
                // 抬笔是模式切换，不能等下一次悬停报告的限速窗口。
                if (penVisible && now < due)
                {
                    wakeAt = Math.Min(wakeAt, due);
                    return false;
                }
                byte flags = penVisible ? (byte)(penBarrel ? 3 : 1) : (byte)0;
                Point position = penPosition;
                // 已发布的固件会丢弃相同的悬停报告。刷新时变动一个 HID 坐标单位。
                if (penVisible && !penDirty && position == lastSentPenPosition)
                    position.X += position.X < 32767 ? 1 : -1;
                report = new[] { flags, (byte)position.X, (byte)(position.X >> 8),
                    (byte)position.Y, (byte)(position.Y >> 8) };
                lastSentPenPosition = position;
                penDirty = false;
                nextPenSend = now + 2;
                penRefreshAt = now + PenRefreshMs;
            }
            TouchWire.Write(port, WireCommand.Pen, unchecked(controlSequence++), report, true);
            return true;
        }
    }

    static Point AndroidHoverPosition(Point displayPoint, Size viewport)
    {
        // Android 在窗口方向上显示绘图板坐标，两个轴使用相同缩放比例。
        int longest = Math.Max(viewport.Width, viewport.Height);
        return new Point((int)Math.Round(displayPoint.X * (double)viewport.Width / longest),
            (int)Math.Round(displayPoint.Y * (double)viewport.Height / longest));
    }

    Point AndroidTabletHoverPosition(Point displayPoint)
    {
        // 即使触控由 HDMI 屏幕接收，绘图板仍关联内置屏幕。
        return AndroidHoverPosition(displayPoint, configuredScreenPixels);
    }

    void SendAndroidHover(Point displayPoint)
    {
        // 绘图板指针使用 Android 显示坐标，旧触控笔则与触控共用坐标轴。
        Point hover = writer.UsesDrawingTablet
            ? AndroidTabletHoverPosition(displayPoint)
            : AndroidPointerTouchPosition(displayPoint);
        writer.SetPenHover(true, hover, (pointerButtons & 2) != 0);
    }

    Point AndroidPointerTouchPosition(Point displayPoint)
    {
        return screenCrop.ToWirePoint(displayPoint, mappingRotation);
    }

    bool StartAndroidPointerTap()
    {
        androidUsbPointerActive = AndroidTarget && writer.SupportsUsbPointer;
        if (androidUsbPointerActive) SendAndroidHover(androidCursor.Current);
        return androidUsbPointerActive;
    }

    void StopAndroidPointerTap()
    {
        if (!androidUsbPointerActive) return;
        androidUsbPointerActive = false;
        if (writer != null) writer.EndAndroidPointer();
        androidPhysicalPress = androidActivePress = null;
        androidPointerPresses.Clear();
    }

    void RouteAndroidPointerTap(bool pressed, bool released, int x, int y)
    {
        var before = androidCursor.Current;
        Point displayPoint = androidCursor.Move(x, y, screenPixels);
        Point point = AndroidPointerTouchPosition(displayPoint);
        if (androidPhysicalPress != null && before != displayPoint)
        {
            androidPhysicalPress.End = point;
            if (androidPhysicalPress == androidActivePress) PublishAndroidPointerContact(androidActivePress);
        }
        if (pressed && androidPhysicalPress == null)
        {
            androidPhysicalPress = new AndroidPointerPress { Start = point, End = point };
            androidPointerPresses.Enqueue(androidPhysicalPress);
        }
        if (released && androidPhysicalPress != null)
        {
            androidPhysicalPress.Released = true;
            androidPhysicalPress = null;
        }
        SendAndroidHover(displayPoint);
        AdvanceAndroidPointerTap(clock.ElapsedMilliseconds);
    }

    void AdvanceAndroidPointerTap(long now)
    {
        if (!androidUsbPointerActive) return;
        if (androidActivePress == null)
        {
            if (androidPointerPresses.Count == 0) return;
            var press = androidActivePress = androidPointerPresses.Dequeue();
            ushort generation = unchecked((ushort)(contactGeneration[AndroidPointerTapChannel] + 1));
            if (generation == 0) generation = 1;
            contactGeneration[AndroidPointerTapChannel] = generation;
            press.Contact = new ActiveTouch { Generation = generation };
            ushort lease = press.Released && press.Start == press.End ? PointerTapMs : (ushort)0;
            PublishAndroidPointerContact(press, lease);
            if (lease != 0)
            {
                // 保留状态，直到写入线程发送完毕且板卡完成此次脉冲。
                press.Contact.Lifetime = lease;
            }
            return;
        }

        var active = androidActivePress;
        if (!active.Released) return;
        long started = Interlocked.Read(ref active.Contact.Started);
        if (started < 0) return;
        if (active.Contact.Lifetime > 0)
        {
            if (now - started < active.Contact.Lifetime + 5) return;
        }
        else if (!active.Finishing)
        {
            if (now - started < 17) return;
            active.Finishing = true;
            PublishAndroidPointerContact(active);
            return;
        }
        else
        {
            long finished = Interlocked.Read(ref active.Contact.FinishedAt);
            if (finished < 0 || now - finished < 8) return;
        }
        androidActivePress = null;
        writer.RefreshPenHover();
    }

    void PublishAndroidPointerContact(AndroidPointerPress press, ushort lease = 0)
    {
        writer.Publish(AndroidPointerTapChannel, new WireContact
        {
            Active = true, Precise = true, Lease = lease, Finish = press.Finishing,
            Generation = press.Contact.Generation, X = (ushort)press.End.X, Y = (ushort)press.End.Y,
            StartX = (ushort)press.Start.X, StartY = (ushort)press.Start.Y
        }, press.Contact);
    }
}
