using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;

internal sealed partial class Mapper
{
    bool harmonyPenActive;
    AbsolutePointerPosition harmonyCursor = new AbsolutePointerPosition(new Point(16384, 16384));

    void MoveHarmonyPen(int dx, int dy, int heldDuringMotion, int left)
    {
        // 指针和触控共用布局坐标。手指落点由普通键位的投屏与旋转逻辑换算。
        var previous = harmonyCursor.Current;
        if (heldDuringMotion != 0) writer.UpdateStylus(previous, heldDuringMotion);
        var point = harmonyCursor.Move(dx, dy, screenPixels);
        if (heldDuringMotion != left) writer.UpdateStylus(point, heldDuringMotion);
        writer.UpdateStylus(point, left);
    }

    // 在离笔写出后沿用鸿蒙左键的交接时间。与通用的 50 ms 并行，不能叠加。
    // 窗口消息可能已经排队，实际放行时也要丢弃交接期间产生的位移。
    bool WaitingForHarmonyTouch(long now)
    {
        if (writer == null || !HarmonyTarget) return false;
        long ready = writer.HarmonyReturnReadyAt;
        if (ready == long.MaxValue) return true;
        if (resumeViewAt >= 0 && ready > resumeViewAt)
        {
            pointerMotionNotBefore = unchecked(pointerMotionNotBefore + (int)(ready - resumeViewAt));
            resumeViewAt = ready;
        }
        return now < ready;
    }

    sealed partial class BridgeWriter
    {
        struct StylusSample
        {
            public Point Position;
            public byte Flags;
            public bool Pressed { get { return (Flags & 4) != 0; } }
        }

        Queue<StylusSample> stylusEdges;
        StylusSample stylus;
        bool stylusMoved, stylusExitPending;
        long nextStylusSend, stylusRefresh;

        // 触笔只负责悬停。应用中的点击和拖动使用与普通长按键相同的触屏报告。
        // 鸿蒙 6.1 上紧接离笔的第一段触控可能丢失。只在真正退出悬停时留出交接时间，
        // 按住期间和连点队列中的后续触点不重复等待。
        const int HoverToFingerMs = 128, FingerToHoverMs = 40;
        const int RepeatGapMs = 8, StationaryHoverMs = 180;
        long fingerLiftedAt = -1;
        Point liftedPosition;
        ScreenCrop fingerCrop;
        int fingerRotation;
        bool hovering, returningFromStylus;
        // 悬停已发出但离笔尚未写出时，不能提前按收起键的时间开始计时。
        long fingerReadyAt;
        public long HarmonyReturnReadyAt
        {
            get { lock (stateLock) return returningFromStylus ? fingerReadyAt : 0; }
        }
        StylusSample? deferredSample;
        ActiveTouch finger;
        ushort fingerGeneration;

        public void StartHarmonyPointer(Point position, ScreenCrop crop, int rotation)
        {
            lock (stateLock)
            {
                returningFromStylus = false;
                fingerCrop = crop;
                fingerRotation = rotation;
                UpdateStylus(position, 0);
            }
        }

        public void UpdateStylus(Point position, int buttons)
        {
            lock (stateLock)
            {
                byte flags = (byte)(1 | ((buttons & 1) << 2));
                if (stylus.Flags == flags && stylus.Position == position) return;
                if (stylusEdges == null) stylusEdges = new Queue<StylusSample>();
                var sample = new StylusSample { Flags = flags, Position = position };
                if (stylus.Flags != flags)
                {
                    if (stylusEdges.Count >= 126) throw new IOException("指针输入积压，请重新呼出指针。");
                    // 同包按松也分别排队，抬手前先送达最后一笔移动。
                    if (stylusMoved) stylusEdges.Enqueue(stylus);
                    stylusEdges.Enqueue(sample);
                    stylusMoved = false;
                }
                else stylusMoved = true;
                stylus = sample;
            }
            updated.Set();
        }

        public void StopStylus(bool resumeMapping)
        {
            lock (stateLock)
            {
                if (stylusEdges != null) stylusEdges.Clear();
                stylus.Flags = 0;
                stylusMoved = false;
                fingerLiftedAt = -1;
                deferredSample = null;
                returningFromStylus = resumeMapping;
                stylusExitPending = true;
            }
            updated.Set();
        }

        void MoveHarmonyFinger(Point position)
        {
            if (finger == null)
            {
                fingerGeneration = unchecked((ushort)(fingerGeneration + 1));
                if (fingerGeneration == 0) fingerGeneration = 1;
                finger = new ActiveTouch { Held = true, Generation = fingerGeneration,
                    ChannelId = AndroidPointerTapChannel, WireOrigin = position };
            }
            finger.Current = position;
            Publish(finger.ChannelId, ToWire(finger, finger.Generation, fingerRotation, false, fingerCrop), finger);
        }

        void LiftHarmonyFinger()
        {
            Publish(finger.ChannelId, ToWire(null, finger.Generation, fingerRotation), null);
            finger = null;
        }

        bool SendStylus(long now, bool inputAlive, ref long wakeAt)
        {
            StylusSample sample;
            bool leavingHover = false;
            lock (stateLock)
            {
                if (clearTouches) return false;
                if (stylusExitPending)
                {
                    sample = default(StylusSample);
                    stylusExitPending = false;
                }
                else
                {
                    if (stylus.Flags == 0) return false;
                    if (!inputAlive || !SupportsHarmonyPen)
                    {
                        fingerLiftedAt = -1;
                        deferredSample = null;
                        stylusEdges.Clear();
                        stylus.Flags = 1;
                        stylusMoved = true;
                        if (finger == null) return false;
                        LiftHarmonyFinger();
                        return true;
                    }
                    bool queued = stylusEdges.Count != 0;
                    long due = deferredSample.HasValue || queued || stylusMoved ? nextStylusSend : stylusRefresh;
                    if (fingerLiftedAt >= 0)
                    {
                        // 原地连点或接着拖动时直接落指。移开鼠标则按原时序恢复悬停。
                        int delay = queued ? RepeatGapMs :
                            stylus.Position == liftedPosition ? StationaryHoverMs : FingerToHoverMs;
                        due = fingerLiftedAt + delay;
                    }
                    if (now < due) { wakeAt = Math.Min(wakeAt, due); return false; }
                    fingerLiftedAt = -1;
                    if (deferredSample.HasValue)
                    {
                        sample = deferredSample.Value;
                        deferredSample = null;
                    }
                    else
                    {
                        if (queued) sample = stylusEdges.Dequeue();
                        else { sample = stylus; stylusMoved = false; }
                    }
                }
                nextStylusSend = now + 2;
                stylusRefresh = now + 80;
                if (sample.Pressed)
                {
                    if (!hovering)
                    {
                        MoveHarmonyFinger(sample.Position);
                        return true;
                    }
                    // 先单独发出离开感应范围的报告。保留原按下坐标，等待期间继续收集移动和松开。
                    deferredSample = sample;
                    sample = default(StylusSample);
                }
                else if (finger != null)
                {
                    // 从实际写出按下帧开始计时。明确收起、解锁和切换目标时不等待。
                    long started = System.Threading.Interlocked.Read(ref finger.Started);
                    if (sample.Flags != 0 && (started < 0 || now - started < PointerTapMs))
                    {
                        deferredSample = sample;
                        nextStylusSend = started < 0 ? now + 1 : started + PointerTapMs;
                        wakeAt = Math.Min(wakeAt, nextStylusSend);
                        return false;
                    }
                    LiftHarmonyFinger();
                    if (sample.Flags != 0)
                    {
                        fingerLiftedAt = now;
                        liftedPosition = sample.Position;
                    }
                    return true;
                }
                // 连点之间的悬停样本不重新唤醒笔，避免下一次落点又得等待离开感应范围。
                else if (!hovering && sample.Flags != 0 && stylusEdges.Count != 0 && stylusEdges.Peek().Pressed)
                    return true;
                leavingHover = hovering && sample.Flags == 0;
                hovering = sample.Flags != 0;
                if (hovering) fingerReadyAt = long.MaxValue;
            }
            var p = sample.Position;
            byte[] data = { sample.Flags, (byte)p.X, (byte)(p.X >> 8), (byte)p.Y, (byte)(p.Y >> 8) };
            TouchWire.Write(port, WireCommand.HarmonyPen, unchecked(controlSequence++), data, true);
            if (leavingHover)
            {
                lock (stateLock)
                {
                    fingerReadyAt = clock.ElapsedMilliseconds + HoverToFingerMs;
                    if (deferredSample.HasValue) nextStylusSend = fingerReadyAt;
                }
            }
            return true;
        }
    }
}
