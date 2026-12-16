using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

internal sealed partial class Mapper
{
    const Keys DefaultPointerKey = Keys.Oemtilde, DefaultViewKey = Keys.F12;
    const Keys ScrollUpHotkey = (Keys)257, ScrollDownHotkey = (Keys)258;
    const byte PointerStop = 0, PointerStart = 1, PointerInput = 2;
    const int ScrollHotkeyPauseMs = 150;
    static readonly Keys[] MouseHotkeys = { Keys.LButton, Keys.RButton, Keys.MButton, Keys.XButton1, Keys.XButton2 };
    enum PointerKeyAction { None, Open, Close }
    readonly Dictionary<string, PointerKeyAction> pointerActions = new Dictionary<string, PointerKeyAction>(StringComparer.OrdinalIgnoreCase);
    readonly List<PendingPointerAction> pendingPointerActions = new List<PendingPointerAction>();
    Keys pointerKey = DefaultPointerKey;
    Keys viewKey = DefaultViewKey;
    bool viewKeyDown;
    bool pointerActive;
    int pointerButtons, pointerWheel;
    int rawMouseHotkeyButtons, blockedMouseMessages;
    int hotkeyWheelRemainder;
    long lastHotkeyWheelAt;
    Keys hotkeyWheelDirection;
    bool hotkeyWheelTriggered;
    readonly SoftButton pointerHotkeyButton, viewHotkeyButton;

    struct PendingPointerAction
    {
        public string Key;
        public PointerKeyAction Action;
        public long ReadyAt;
    }

    sealed class OptionRadioButton : RadioButton
    {
        public OptionRadioButton()
        {
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            AutoCheck = false;
            TabStop = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor |
                ControlStyles.Opaque, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintGlassControlBacking(this, e, InvokePaintBackground, InvokePaint);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            const int markSize = 18;
            var mark = new Rectangle(3, (Height - markSize) / 2, markSize, markSize);
            if (UsesControlShadows(this))
            {
                PaintControlShadow(e.Graphics, mark, markSize / 2, Enabled ? 0.46 : 0.25);
                using (var fill = new SolidBrush(GlassField)) e.Graphics.FillEllipse(fill, mark);
            }
            using (var border = new Pen(Checked ? Accent : SecondaryInk))
                e.Graphics.DrawEllipse(border, mark);
            if (Checked)
            {
                using (var dot = new SolidBrush(Accent)) e.Graphics.FillEllipse(dot, Rectangle.Inflate(mark, -4, -4));
            }
            DrawDropdownText(e.Graphics, Text, Font, Ink, Size, 31, 2);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
        }
    }

    struct PointerFrame
    {
        public byte Command, Buttons;
        public int X, Y, Wheel;

        public byte[] Take()
        {
            int x = Math.Max(-127, Math.Min(127, X));
            int y = Math.Max(-127, Math.Min(127, Y));
            int wheel = Math.Max(-127, Math.Min(127, Wheel));
            X -= x; Y -= y; Wheel -= wheel;
            return new[] { Command, Buttons, unchecked((byte)x), unchecked((byte)y), unchecked((byte)wheel) };
        }

        public bool HasMotion { get { return X != 0 || Y != 0 || Wheel != 0; } }
    }

    sealed partial class BridgeWriter
    {
        readonly LinkedList<PointerFrame> pointerEdges = new LinkedList<PointerFrame>();
        PointerFrame pointerMotion;
        bool pointerEnabled;
        long nextPointerSend, pointerHeartbeat;
        // 仅发送线程读写。最后一帧移动仍可能占用共享 HID 端点。
        const int PointerTransferMs = 4;
        byte sentPointerButtons;
        long pointerButtonReleaseUntil;

        // 苹果鼠标和触屏共用端点。拖动结束时，连续的点击报告可能抢在鼠标抬起之前占满端点。
        // 只依据发送线程实际写出的按钮边沿留出传输窗口，不等待键盘松开，也不丢弃新位移。
        void PointerReportWritten(byte[] report, long writtenAt)
        {
            if (sentPointerButtons != 0 && report[1] == 0)
                pointerButtonReleaseUntil = writtenAt + PointerTransferMs;
            sentPointerButtons = report[1];
        }

        // 只在持有 stateLock 时读取。关闭后队列只保留一条 PointerStop。
        bool PointerReleasePending
        {
            get { return stylusExitPending || (!pointerEnabled && pointerEdges.Count != 0) || (SupportsUsbPointer && !penVisible && penDirty); }
        }

        public void SetPointer(bool enabled)
        {
            lock (stateLock)
            {
                pointerEdges.Clear();
                pointerEnabled = enabled;
                pointerMotion = new PointerFrame { Command = PointerInput };
                pointerEdges.AddLast(new PointerFrame { Command = enabled ? PointerStart : PointerStop });
                nextPointerSend = 0;
            }
            updated.Set();
        }

        public void UpdatePointer(byte buttons, int x, int y, int wheel)
        {
            lock (stateLock)
            {
                if (!pointerEnabled) return;
                if (pointerMotion.Buttons != buttons)
                {
                    if (pointerEdges.Count >= 126) throw new IOException("指针输入积压，请重新呼出指针。");
                    if (pointerMotion.HasMotion) pointerEdges.AddLast(pointerMotion);
                    pointerEdges.AddLast(new PointerFrame { Command = PointerInput, Buttons = buttons });
                    pointerMotion = new PointerFrame { Command = PointerInput, Buttons = buttons };
                }
                pointerMotion.X += x;
                pointerMotion.Y += y;
                pointerMotion.Wheel += wheel;
            }
            updated.Set();
        }

        bool SendPointer(long now, bool inputAlive, ref long wakeAt)
        {
            byte[] report;
            lock (stateLock)
            {
                if (clearTouches || (!inputAlive && pointerEnabled)) return false;
                bool queued = pointerEdges.Count != 0;
                if (!queued && !pointerEnabled) return false;
                long due = queued || pointerMotion.HasMotion ? nextPointerSend : pointerHeartbeat;
                if (now < due) { wakeAt = Math.Min(wakeAt, due); return false; }
                if (queued)
                {
                    var first = pointerEdges.First;
                    var frame = first.Value;
                    report = frame.Take();
                    if (frame.HasMotion) first.Value = frame;
                    else pointerEdges.RemoveFirst();
                }
                else report = pointerMotion.Take();
                nextPointerSend = now + 1;
                pointerHeartbeat = now + 40;
            }
            TouchWire.Write(port, WireCommand.Pointer, unchecked(controlSequence++), report, true);
            PointerReportWritten(report, clock.ElapsedMilliseconds);
            return true;
        }
    }

    static bool IsBindableHotkey(Keys key)
    {
        return (int)key > 6 && key != Keys.LShiftKey && key != Keys.RShiftKey &&
            key != Keys.LControlKey && key != Keys.RControlKey && key != Keys.LMenu && key != Keys.RMenu &&
            key != Keys.LWin && key != Keys.RWin;
    }

    static bool AllowsInputHotkey(Keys key, bool view)
    {
        if (IsMouseHotkey(key)) return true;
        if (view) return IsBindableHotkey(key);
        // 指针热键允许单独使用左右 Alt、Ctrl、Shift。视角、方向及键位附加操作沿用原限制。
        return key != Keys.None && key != Keys.LWin && key != Keys.RWin;
    }

    static Keys ReadInputHotkey(string content, bool view, Keys fallback)
    {
        string section = view ? "ViewHotkey" : "Pointer";
        var match = Regex.Match(content, @"(?im)^\[" + section + @"\][ \t]*\r?\nHotkey=([^\r\n]+)");
        var key = match.Success ? ParseInputHotkey(match.Groups[1].Value.Trim()) : fallback;
        return AllowsInputHotkey(key, view) ? key : fallback;
    }

    static Keys ParseInputHotkey(string name)
    {
        for (int button = 0; button < MouseNames.Length; button++)
            if (string.Equals(name, MouseNames[button], StringComparison.OrdinalIgnoreCase)) return MouseHotkeys[button];
        int scroll = ScrollIndex(name);
        if (scroll >= 0) return scroll == 0 ? ScrollUpHotkey : ScrollDownHotkey;
        return ParseKeyboardName(name);
    }

    static bool IsMouseHotkey(Keys key)
    {
        return key == ScrollUpHotkey || key == ScrollDownHotkey || Array.IndexOf(MouseHotkeys, key) >= 0;
    }

    static string InputHotkeyName(Keys key)
    {
        if (key == ScrollUpHotkey) return ScrollNames[0];
        if (key == ScrollDownHotkey) return ScrollNames[1];
        int button = Array.IndexOf(MouseHotkeys, key);
        return button >= 0 ? MouseNames[button] : MappingKeyName(key);
    }

    void LoadInputHotkeys(string content)
    {
        ResetMouseHotkeyInput();
        pointerKey = ReadInputHotkey(content, false, DefaultPointerKey);
        Keys loadedViewKey = ReadInputHotkey(content, true, DefaultViewKey);
        if (pointerKey == loadedViewKey)
        {
            if (loadedViewKey == DefaultViewKey) pointerKey = DefaultPointerKey;
            else loadedViewKey = DefaultViewKey;
        }
        SetViewHotkey(loadedViewKey);
    }

    void SetViewHotkey(Keys key)
    {
        if (viewKey == key) return;
        viewKey = key;
        viewKeyDown = false;
    }

    void LoadPointerActions(string content, Dictionary<string, Point> imported)
    {
        pointerActions.Clear();
        var legacyHolds = ReadKeyNumbers(content, imported, "[PointerHold]", 1);
        var legacyDelays = ReadKeyNumbers(content, imported, "[PointerDelay]", MaximumItemHoldMs);
        foreach (var pair in ReadKeyNumbers(content, imported, "[PointerActions]", (int)PointerKeyAction.Close))
        {
            var code = ParseKeyboardName(pair.Key);
            if (pair.Value == 0 || DuplicateChannel(pair.Key) >= 0 || !IsBindableHotkey(code) || code == viewKey ||
                joystickEnabled && (DirectionKey(code) || code == joystickSwitchKey)) continue;
            pointerActions.Add(pair.Key, (PointerKeyAction)pair.Value);
            // 旧配置将指针触发键存放在单独的配置段内。
            if (itemSelections.ContainsKey(pair.Key) || heldMappings.Contains(pair.Key)) continue;
            int value;
            if (legacyDelays.TryGetValue(pair.Key, out value)) itemSelections.Add(pair.Key, value);
            else if (legacyHolds.TryGetValue(pair.Key, out value) && value == 1) heldMappings.Add(pair.Key);
        }
    }

    void PressPointerAction(string key, PointerKeyAction action, long now, int delay)
    {
        if (delay > 0)
        {
            var pending = new PendingPointerAction { Key = key, Action = action, ReadyAt = now + delay };
            int later = pendingPointerActions.FindIndex(candidate => candidate.ReadyAt > pending.ReadyAt);
            if (later < 0) pendingPointerActions.Add(pending);
            else pendingPointerActions.Insert(later, pending);
            return;
        }
        ApplyPointerAction(action);
    }

    void ReleasePointerAction(string key, long now)
    {
        int index = pendingPointerActions.FindIndex(candidate => StringComparer.OrdinalIgnoreCase.Equals(key, candidate.Key));
        if (index < 0) return;
        if (now >= pendingPointerActions[index].ReadyAt) AdvancePointerActions(now);
        else pendingPointerActions.RemoveAt(index);
    }

    void AdvancePointerActions(long now)
    {
        while (pendingPointerActions.Count != 0 && now >= pendingPointerActions[0].ReadyAt)
        {
            var pending = pendingPointerActions[0];
            pendingPointerActions.RemoveAt(0);
            ApplyPointerAction(pending.Action);
        }
    }

    void ApplyPointerAction(PointerKeyAction action)
    {
        if (action == PointerKeyAction.Open) OpenPointerFromKey();
        else ClosePointerFromKey();
    }

    bool HotkeyInUse(Keys key)
    {
        return key == Keys.LButton || HasBinding(InputHotkeyName(key)) ||
            joystickEnabled && (DirectionKey(key) || key == joystickSwitchKey);
    }

    bool IsSpecialHotkey(Keys actual, Keys configured)
    {
        // 旧布局可能存在重复绑定。保留原映射，只有视角热键沿用原来的 Ctrl 规则。
        return actual == configured && (!HotkeyInUse(actual) || (configured == viewKey && ControlHeld()));
    }

    string HotkeyText(Keys key, bool view = true)
    {
        string text = key == Keys.Oemtilde ? "~" : key == Keys.LMenu ? "左 Alt" :
            key == Keys.RMenu ? "右 Alt" : MarkerName(InputHotkeyName(key));
        return (view && HotkeyInUse(key) ? "Ctrl+" : string.Empty) + text;
    }

    string PointerConflictHint(Keys key)
    {
        if (key == viewKey) return "此键已用于视角热键，请换一个键。";
        if (HasBinding(InputHotkeyName(key))) return "此键已有绑定，请换一个键。";
        if (key == Keys.LButton) return "鼠标左键用于点击和拖动，请换一个键。";
        if (joystickPresent && (DirectionKey(key) || key == joystickSwitchKey))
            return "此键已用于轮盘，请换一个键。";
        return string.Empty;
    }

    bool ReservedForHotkey(Keys key)
    {
        return key == pointerKey || (key == viewKey && !IsMouseHotkey(key));
    }

    void RefreshInputHotkeys()
    {
        pointerHotkeyButton.Text = "指针热键：" + HotkeyText(pointerKey, false) +
            (HotkeyInUse(pointerKey) ? "（冲突）" : string.Empty);
        viewHotkeyButton.Text = "视角热键：" + HotkeyText(viewKey);
        RefreshWindowsKeys();
    }

    void EditPointerHotkey(object sender, EventArgs e)
    {
        EditInputHotkey(false);
    }

    void EditInputHotkey(bool view)
    {
        using (var dialog = new RoundedDialog(view ? "视角热键" : "指针热键", Font, new Size(388, 181)))
        {
            Keys original = view ? viewKey : pointerKey;
            var selected = original;
            var hint = new Label { Text = HotkeyText(selected, view), ForeColor = SecondaryInk,
                Location = new Point(148, 19), Size = new Size(210, 32) };
            var reason = new Label { Text = view ? string.Empty : PointerConflictHint(selected),
                ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : SecondaryInk,
                Location = new Point(20, 53), Size = new Size(342, 27), TextAlign = ContentAlignment.MiddleLeft };
            var okay = new SoftButton { Text = "确定", DialogResult = DialogResult.OK, Left = 178, Top = 88, Width = 85,
                Enabled = reason.Text.Length == 0 };
            Action<Keys> select = delegate(Keys key)
            {
                reason.Text = string.Empty;
                if (!AllowsInputHotkey(key, view) || view && (key == pointerKey ||
                    key != original && !IsMouseHotkey(key) && (HasBinding(InputHotkeyName(key)) ||
                        joystickPresent && (DirectionKey(key) || key == joystickSwitchKey))))
                {
                    selected = original;
                    okay.Enabled = view;
                    hint.Text = !view && (key == Keys.LWin || key == Keys.RWin)
                        ? "Win 键不能用作指针热键。" : "此键不可用，请选择其他按键。";
                    return;
                }
                hint.Text = HotkeyText(key, view);
                if (!view) reason.Text = PointerConflictHint(key);
                okay.Enabled = reason.Text.Length == 0;
                if (okay.Enabled) selected = key;
            };
            var reader = new KeyReader(dialog, delegate(string name) { select(ParseInputHotkey(name)); }, true, preferRightAlt: !view);
            AddButton(dialog.Body, "读取热键", 20, 14, 112, delegate
            {
                reader.Arm();
                if (!view) okay.Enabled = false;
                reason.Text = string.Empty;
                hint.Text = "按键盘或鼠标键，也可滚动。";
            });
            AddButton(dialog.Body, "恢复默认", 20, 88, 96, delegate
            {
                select(view ? DefaultViewKey : DefaultPointerKey);
            });
            var cancel = new SoftButton { Text = "取消", DialogResult = DialogResult.Cancel, Left = 274, Top = 88, Width = 85 };
            dialog.Body.Controls.AddRange(new Control[] { hint, reason, okay, cancel });
            dialog.AcceptButton = okay;
            dialog.CancelButton = cancel;
            StyleDialog(dialog, okay);
            Application.AddMessageFilter(reader);
            DialogResult result;
            try { result = dialog.ShowDialog(this); }
            finally { Application.RemoveMessageFilter(reader); }
            if (result != DialogResult.OK || selected == original) return;
            ResetMouseHotkeyInput();
            if (view) SetViewHotkey(selected);
            else pointerKey = selected;
            RefreshInputHotkeys();
            QueueProfileSave();
        }
    }

    void TogglePointer()
    {
        if (pointerActive) ClosePointerFromKey();
        else OpenPointerFromKey();
    }

    void ToggleView()
    {
        if (viewLocked) StopView();
        else StartView();
    }

    bool ReadViewKey(Keys key, bool pressed, bool enabled)
    {
        if (key != viewKey) return false;
        bool firstPress = pressed && !viewKeyDown;
        viewKeyDown = pressed;
        if (!pressed || !enabled || !IsSpecialHotkey(key, viewKey)) return false;
        if (firstPress) ToggleView();
        return true;
    }

    bool HandleKeyboardHotkey(Keys key, bool pressed, bool repeat)
    {
        bool hotkey = IsSpecialHotkey(key, pointerKey);
        try
        {
            if (pressed)
            {
                if (hotkey && !repeat) MappingKeyDown(key);
            }
            else if (key == pointerKey) MappingKeyUp(key);
        }
        catch (Exception error) { ReleaseAll(); status.Text = error.Message; }
        return hotkey;
    }

    bool MouseHotkeyEnabled(Keys key, bool foreground = true)
    {
        if (!foreground && !viewLocked) return IsSpecialHotkey(key, viewKey);
        if (!IsSpecialHotkey(key, pointerKey) && !IsSpecialHotkey(key, viewKey)) return false;
        if (viewLocked || pointerActive) return true;
        var location = preview.PointToClient(Cursor.Position);
        var canvas = PreviewBounds();
        if (!canvas.Contains(location)) return false;
        if (key != Keys.LButton) return true;
        return !IsResizing && HitCanvas(location, canvas).Empty &&
            !(editMarker.Visible && editMarker.Bounds.Contains(location)) &&
            !(deleteMarker.Visible && deleteMarker.Bounds.Contains(location));
    }

    void RunMouseHotkey(Keys key)
    {
        if (key == pointerKey) TogglePointer();
        else ToggleView();
    }

    bool IsNewWheelHotkeyPulse(Keys key, int delta, long now)
    {
        if (hotkeyWheelDirection != key || now - lastHotkeyWheelAt >= ScrollHotkeyPauseMs)
        {
            hotkeyWheelDirection = key;
            hotkeyWheelRemainder = 0;
            hotkeyWheelTriggered = false;
        }
        lastHotkeyWheelAt = now;
        if (hotkeyWheelTriggered || ScrollNotches(ref hotkeyWheelRemainder, delta) == 0) return false;
        hotkeyWheelTriggered = true;
        return true;
    }

    int ReadMouseHotkeys(int flags, int wheelDelta, bool foreground)
    {
        for (int button = 0; button < MouseHotkeys.Length; button++)
        {
            int press = 1 << (2 * button);
            int release = press << 1;
            if ((flags & (press | release)) == 0) continue;
            int held = 1 << button;
            if ((rawMouseHotkeyButtons & held) == 0 && (flags & press) != 0 && MouseHotkeyEnabled(MouseHotkeys[button], foreground))
            {
                rawMouseHotkeyButtons |= held;
                RunMouseHotkey(MouseHotkeys[button]);
            }
            if ((rawMouseHotkeyButtons & held) == 0) continue;
            if ((flags & release) != 0) rawMouseHotkeyButtons &= ~held;
            flags &= ~(press | release);
        }

        if ((flags & RawScrollFlag) == 0 || wheelDelta == 0) return flags;
        Keys direction = wheelDelta > 0 ? ScrollUpHotkey : ScrollDownHotkey;
        if (!MouseHotkeyEnabled(direction, foreground))
        {
            if (direction != hotkeyWheelDirection) hotkeyWheelDirection = Keys.None;
            return flags;
        }
        if (IsNewWheelHotkeyPulse(direction, wheelDelta, clock.ElapsedMilliseconds)) RunMouseHotkey(direction);
        return flags & ~RawScrollFlag;
    }

    bool FilterMouseHotkeyMessage(Message message)
    {
        if (message.Msg < 0x201 || message.Msg > 0x20D) return false;
        bool pressed, repeated;
        string name = ReadEditorInput(message, out pressed, out repeated);
        if (name == null) return false;
        Keys key = ParseInputHotkey(name);
        int button = Array.IndexOf(MouseHotkeys, key);
        if (button < 0) return MouseHotkeyEnabled(key);
        int bit = 1 << button;
        bool blocked = (blockedMouseMessages & bit) != 0;
        if (!pressed)
        {
            blockedMouseMessages &= ~bit;
            return blocked;
        }
        if (!blocked && (rawMouseHotkeyButtons & bit) == 0 && !MouseHotkeyEnabled(key)) return false;
        blockedMouseMessages |= bit;
        return true;
    }

    void ResetMouseHotkeyInput()
    {
        rawMouseHotkeyButtons = blockedMouseMessages = 0;
        hotkeyWheelDirection = Keys.None;
    }

    // 只保存连续操作的意图和进度。指针期间按下/松开的边沿直接更新这份状态，
    // 收起时不合成按键消息，避免重放点击、开关、或滚轮。
    sealed class PointerPause
    {
        public long ClosedAt;
        public bool RunHeld;
        public readonly HashSet<Keys> Directions = new HashSet<Keys>();
        public readonly List<WaitingHold> Holds = new List<WaitingHold>();
        public bool HasPending
        {
            get { return Directions.Count != 0 || RunHeld || Holds.Count != 0; }
        }

        public bool HasMouseAction(string key)
        {
            return Holds.Exists(h => StringComparer.OrdinalIgnoreCase.Equals(PhysicalKeyName(h.Key), key));
        }

        public void Release(string key)
        {
            Holds.RemoveAll(h => StringComparer.OrdinalIgnoreCase.Equals(PhysicalKeyName(h.Key), key));
        }
    }

    PointerPause pointerPause;

    void RememberPointerHold(string key)
    {
        var saved = pointerPause;
        if (saved == null) return;
        List<string> ids;
        if (!bindingsByKey.TryGetValue(key, out ids)) return;
        foreach (string id in ids)
            if ((heldMappings.Contains(id) || itemSelections.ContainsKey(id)) && !saved.Holds.Exists(h => h.Key == id))
                saved.Holds.Add(new WaitingHold { Key = id, ItemHoldMs = SampleItemHoldMs(id) });
    }

    void SuspendPointerMappings()
    {
        long now = clock.ElapsedMilliseconds;
        if (viewLocked)
        {
            var saved = pointerPause = new PointerPause();
            saved.Directions.UnionWith(activeDirections);
            foreach (var touch in touches)
            {
                if (touch == null || !touch.Held || touch.ScrollPulse || touch.Key == null) continue;
                saved.Holds.Add(new WaitingHold { Key = touch.Key, Saved = touch.PauseHold(now) });
            }
            saved.Holds.AddRange(waitingHolds);
            if (restoring != null)
            {
                // 再次呼出立即撤销旧排期，尚未恢复的持续动作仍可在下次收起时重新核实。
                saved.Directions.UnionWith(restoring.Directions);
                saved.RunHeld = restoring.RunHeld;
                saved.Holds.AddRange(restoring.Holds);
                CancelPointerRestore();
            }
        }

        // Clear 同时取消已下发的定时点击和未发送通道。保留真实按键跟踪、光标锁与速度。
        writer.ClearTouches();
        Array.Clear(touches, 0, touches.Length);
        itemSelectionCount = 0;
        bool hadDirections = activeDirections.Count != 0;
        activeDirections.Clear();
        pendingPointerActions.Clear();
        ResetMappingScroll();
        waitingHolds.Clear();
        duplicateTaps.Clear();
        if (joystickHoldToRun && joystickRunning && pointerPause != null)
        {
            pointerPause.RunHeld = true;
            joystickRunning = false;
        }
        if (hadDirections || joystickSlot >= 0)
        {
            joystickSlot = -1;
            InvalidateJoystickPreview();
        }
    }

    void RestoreWaitingHold(WaitingHold hold)
    {
        var touch = hold.Saved;
        if (touch == null)
        {
            StartMappedTouch(hold.Key, itemHoldMs: hold.ItemHoldMs);
            return;
        }
        if (ContactSlot(touch.ChannelId) >= 0) return;
        int slot = FreeSlot();
        if (slot < 0) { waitingHolds.Add(hold); return; }
        if (touch.ItemHoldMs >= 0) itemSelectionCount++;
        touches[slot] = touch;
        PublishContact(slot);
    }

    // 键盘钩子和原始鼠标消息先后抵达。以收起时钩子记录的实体状态修正已处理的消息，
    // 不对被拦截的键使用 Windows 的逻辑按键状态。无接管钩子时沿用输入边沿。
    bool StillPressed(Keys key)
    {
        bool mouse = IsMouseHotkey(key);
        if (keyboardHook != null && (mouse ? keyboardHook.MouseInstalled : keyboardHook.Installed))
            return keyboardHook.MappingDown(key, mouse) ||
                (!mouse && down.Contains(key) && keyboardHook.AcceptedDown(key));
        return mouse || down.Contains(key);
    }

    void ReconcilePointerHolds()
    {
        var saved = pointerPause;
        if (saved == null || !viewLocked) return;
        // 此时只补入已经到达钩子、窗口还未处理的按下。未见松开而快照暂缺的
        // 候选保留至到期，再核对一次。等待中的抬起会直接从队列删除。
        if (joystickEnabled && joystickHoldToRun)
            saved.RunHeld = saved.RunHeld || joystickRunning || StillPressed(joystickSwitchKey);
        if (joystickEnabled)
        {
            for (int i = 0; i < directionBindings.Length; i++)
            {
                Keys key = directionBindings[i];
                if (!StillPressed(key)) continue;
                saved.Directions.Add(DefaultDirections[i]);
                AcceptMappingKey(key);
            }
        }
        if (keyboardHook == null) return;
        foreach (string name in bindingsByKey.Keys)
        {
            Keys key = ParseInputHotkey(name);
            if (key == Keys.None || key == viewKey || key == pointerKey || ScrollIndex(name) >= 0 ||
                pointerActions.ContainsKey(name)) continue;
            bool mouse = IsMouseHotkey(key);
            if (!(mouse ? keyboardHook.MouseInstalled : keyboardHook.Installed)) continue;
            if (!keyboardHook.MappingDown(key, mouse && saved.HasMouseAction(name))) continue;
            // 避免把尚未分发的按下消息再执行一次。普通点击仍由原始消息处理。
            if (mouse || !down.Contains(key))
            {
                RememberPointerHold(name);
                if (!mouse && saved.Holds.Exists(h => PhysicalKeyName(h.Key) == name)) AcceptMappingKey(key);
            }
        }
    }

    const int PointerRestoreDelayMs = 50;
    PointerPause restoring;
    long restoreAt;
    int restoreInterval;
    ActiveTouch previousRestore;

    void SchedulePointerRestore(ActiveTouch previous, long now)
    {
        previousRestore = previous;
        restoreInterval = 15;
        restoreAt = now + restoreInterval;
    }

    void CancelPointerRestore()
    {
        if (restoring == null) return;
        restoring = null;
        previousRestore = null;
        if (frameTimer != null) frameTimer.Change(4, 4);
    }

    void ResumePointerMappings()
    {
        var saved = pointerPause;
        pointerPause = null;
        if (saved == null || !viewLocked || pointerActive || writer == null || !MappingInputAvailable()) return;
        if (!saved.HasPending) return;
        restoring = saved;
        restoreAt = saved.ClosedAt + PointerRestoreDelayMs;
        if (frameTimer != null) frameTimer.Change(1, 1);
    }

    bool RestoreWheel(PointerPause saved)
    {
        // 新按下的方向照常生效。到期只合入收起时已在队列中且仍按住的方向。
        bool change = false;
        if (saved.RunHeld && joystickEnabled && joystickHoldToRun && StillPressed(joystickSwitchKey))
            SetJoystickRunning(true);
        saved.RunHeld = false;
        if (joystickEnabled)
            for (int i = 0; i < directionBindings.Length; i++)
            {
                Keys direction = DefaultDirections[i];
                if (!saved.Directions.Contains(direction) || activeDirections.Contains(direction) ||
                    !StillPressed(directionBindings[i])) continue;
                PublishDirectionKey(direction, true);
                change = true;
            }
        saved.Directions.Clear();
        if (change) UpdateJoystickDirection();
        return change;
    }

    void AdvancePointerRestore(long now)
    {
        ResumePointerView(now);
        var saved = restoring;
        if (saved == null) return;
        if (!saved.HasPending || !viewLocked || pointerActive || writer == null || !MappingInputAvailable())
        {
            CancelPointerRestore();
            return;
        }
        if (now < restoreAt || WaitingForHarmonyTouch(now)) return;
        // 苹果拖动刚结束时首个触点可能尚待鼠标按钮抬起，不能因此压缩后续间隔。
        if (previousRestore != null)
        {
            long started = System.Threading.Interlocked.Read(ref previousRestore.Started);
            if (started >= 0 && now < started + restoreInterval) return;
        }
        // 每次至多恢复一项。线程迟到时也不能把多个动作挤在同一个发送批次。
        while (saved.HasPending)
        {
            ActiveTouch restored = null;
            if (saved.Directions.Count != 0 || saved.RunHeld)
            {
                bool newWheel = joystickSlot < 0;
                bool changed = RestoreWheel(saved);
                if (restoring != saved || !viewLocked) return;
                if (!changed) continue;
                if (newWheel && joystickSlot >= 0) restored = touches[joystickSlot];
            }
            else if (saved.Holds.Count != 0)
            {
                var hold = saved.Holds[0];
                saved.Holds.RemoveAt(0);
                if (!StillPressed(ParseInputHotkey(PhysicalKeyName(hold.Key)))) continue;
                RestoreWaitingHold(hold);
                int slot = ContactSlot(KeyChannel(hold.Key));
                if (slot >= 0) restored = touches[slot];
            }
            if (saved.HasPending) { SchedulePointerRestore(restored, now); return; }
        }
        CancelPointerRestore();
    }

    void ClosePointerFromKey()
    {
        if (!pointerActive) return;
        StopPointer();
        ResumePointerMappings();
        activityStatus.Text = viewLocked ? "指针已收起，视角仍处于锁定状态。" : "鼠标已交还电脑。";
    }

    // 安卓和鸿蒙各自保留绝对位置。用双精度累计，避免慢移每一小步都舍入到单精度。
    struct AbsolutePointerPosition
    {
        double x, y;

        public AbsolutePointerPosition(Point point) { x = point.X; y = point.Y; }
        public Point Current { get { return new Point((int)Math.Round(x), (int)Math.Round(y)); } }

        public Point Move(int dx, int dy, Size screen)
        {
            x = Math.Max(0, Math.Min(32767, x + dx * 32767.0 / Math.Max(1, screen.Width - 1)));
            y = Math.Max(0, Math.Min(32767, y + dy * 32767.0 / Math.Max(1, screen.Height - 1)));
            return Current;
        }
    }

    void StartPointerOutput()
    {
        if (HarmonyTarget && HasScreenSize && writer.SupportsHarmonyPen)
        {
            harmonyPenActive = true;
            writer.StartHarmonyPointer(harmonyCursor.Current, screenCrop, mappingRotation);
            return;
        }
        if (StartAndroidPointerTap()) return;
        // 鸿蒙使用原生相对鼠标。固件启动帧已唤醒鼠标，不叠加旧安卓唤醒位移。
        writer.SetPointer(true);
        if (AndroidTarget) writer.UpdatePointer(0, 5, 3, 0);
    }

    void OpenPointerFromKey()
    {
        if (writer == null || !writer.SupportsPointer)
        {
            status.Text = "请连接支持系统指针的 v38 或更新固件。";
            return;
        }
        if (AndroidTarget && writer.SupportsUsbPointer && !HasScreenSize)
        {
            status.Text = "请先设置屏幕尺寸，再呼出" + targetPicker.Text + "指针。";
            return;
        }
        if (pointerActive) return;
        SuspendPointerMappings();
        CancelPointerViewDelay();
        RefreshMouseSpeed();
        ResetPointerMovement();
        pointerActive = true;
        bool wasSending = viewWire.Enabled;
        SyncViewTransmission();
        if (!wasSending) PublishTouchCompatibility();
        HideMarkerEditor();
        if (!cursorCaptured) CaptureMappingCursor();
        StartPointerOutput();
        string closeInstruction = HotkeyInUse(pointerKey) ? null : "按 " + HotkeyText(pointerKey, false);
        foreach (var binding in pointerActions)
        {
            if (binding.Value != PointerKeyAction.Close) continue;
            closeInstruction = (itemSelections.ContainsKey(binding.Key)
                ? "按住 " : "按 ") + MarkerName(binding.Key);
            break;
        }
        activityStatus.Text = "正在控制 " + (UsesAndroidTouch ? targetPicker.Text : "iPad") + " 指针。" +
            (closeInstruction == null ? "指针热键冲突，请重新设置。" : closeInstruction + " 收起指针。");
    }

    int? pointerClosedAt, pointerMotionNotBefore;
    long resumeViewAt = -1;

    void CancelPointerViewDelay()
    {
        pointerClosedAt = pointerMotionNotBefore = null;
        resumeViewAt = -1;
    }

    // 按键与视角共用收起时刻，定时器和首条鼠标消息都能在到期时开启新会话。
    void ResumePointerView(long now)
    {
        if (resumeViewAt < 0 || now < resumeViewAt || WaitingForHarmonyTouch(now)) return;
        if (!viewLocked || !viewPresent || pointerActive || writer == null || serial == null)
        {
            CancelPointerViewDelay();
            return;
        }
        // 到期时输入可能暂不可用。保留恢复请求，由下一次定时器或鼠标消息重试。
        // 只恢复视角，不补发被挡住的移动或左键动作。
        if (!MappingInputAvailable()) return;
        resumeViewAt = -1;
        SyncViewTransmission(returningFromPointer: true);
    }

    // 窗口积压时，处理消息的时刻可能已过等待期，仍按原始消息的时间判断。
    bool BeforePointerMotion(int eventTime)
    {
        if (resumeViewAt >= 0 && WaitingForHarmonyTouch(clock.ElapsedMilliseconds)) return true;
        return pointerMotionNotBefore.HasValue && unchecked(eventTime - pointerMotionNotBefore.Value) < 0;
    }

    [DllImport("user32.dll")]
    static extern int GetMessageTime();

    bool BeforePointerClose(int eventTime)
    {
        if (!pointerClosedAt.HasValue) return false;
        // 消息时钟按 32 位回绕。相同时间戳可能是收起后的首笔，保留它。
        if (unchecked(eventTime - pointerClosedAt.Value) < 0) return true;
        pointerClosedAt = null;
        return false;
    }

    void StopPointer(bool resumeView = true)
    {
        if (!resumeView)
        {
            pointerPause = null;
            CancelPointerViewDelay();
            CancelPointerRestore();
        }
        if (!pointerActive) return;
        if (resumeView)
        {
            pointerClosedAt = viewLocked ? (int?)Environment.TickCount : null;
            long closed = clock.ElapsedMilliseconds;
            if (pointerPause != null) pointerPause.ClosedAt = closed;
            if (viewLocked && viewPresent)
            {
                resumeViewAt = closed + PointerRestoreDelayMs;
                pointerMotionNotBefore = unchecked(pointerClosedAt.Value + PointerRestoreDelayMs);
            }
            ReconcilePointerHolds();
        }
        ResetPointerMovement();
        pointerActive = false;
        pendingPointerActions.Clear();
        bool usingUsbTouchPointer = androidUsbPointerActive;
        StopAndroidPointerTap();
        pointerButtons = pointerWheel = 0;
        if (harmonyPenActive)
        {
            harmonyPenActive = false;
            if (writer != null) writer.StopStylus(resumeView);
        }
        else if (writer != null && !usingUsbTouchPointer) writer.SetPointer(false);
        if (resumeView)
        {
            SyncViewTransmission();
            // 收起指针时，只在没有其他映射时清空板端触点。
            if (writer != null && !viewLocked && !viewWire.Enabled && !touches.Any(t => t != null)
                && waitingHolds.Count == 0 && duplicateTaps.Count == 0)
                writer.ClearTouches();
        }
        RestoreIdleCursor();
    }

    void ReadPointerMouse(int data, int flags, int wheelDelta)
    {
        int x = 0, y = 0;
        if ((Marshal.ReadInt16(rawBuffer, data) & 1) == 0)
        {
            x = Marshal.ReadInt32(rawBuffer, data + 12);
            y = Marshal.ReadInt32(rawBuffer, data + 16);
        }
        if (itemSelectionCount != 0 && (x != 0 || y != 0))
        {
            MoveItemSelection(x, y);
            x = y = 0;
        }
        // 三端只换算一次原始相对位移。低档下本次移动不足一个单位时仍要处理按键沿。
        x = ScalePointerMovement(x, ref pointerTravelX);
        y = ScalePointerMovement(y, ref pointerTravelY);
        if (flags == 0 && x == 0 && y == 0) return;
        SendPointerMouse(x, y, flags, wheelDelta);
    }

    void SendPointerMouse(int x, int y, int flags, int wheelDelta)
    {
        int heldDuringMotion = pointerButtons;
        for (int i = 0; i < MouseNames.Length; i++)
        {
            if ((flags & (1 << (2 * i))) != 0)
            {
                heldDuringMotion |= 1 << i;
                pointerButtons |= 1 << i;
                RememberPointerHold(MouseNames[i]);
            }
            if ((flags & (2 << (2 * i))) != 0)
            {
                pointerButtons &= ~(1 << i);
                ReleaseHeld(MouseNames[i]);
            }
        }
        int wheel = !HarmonyTarget && (flags & RawScrollFlag) != 0 ? ScrollNotches(ref pointerWheel, wheelDelta) : 0;
        if (viewLocked && (x != 0 || y != 0)) writer.PointerMoved();
        if (androidUsbPointerActive)
        {
            RouteAndroidPointerTap((flags & 1) != 0, (flags & 2) != 0, x, y);
            return;
        }
        if (HarmonyTarget)
        {
            // 鸿蒙指针仅处理移动和左键。保留实体键状态，供收起后恢复映射。
            int left = pointerButtons & 1;
            int heldLeft = heldDuringMotion & 1;
            if (harmonyPenActive)
            {
                MoveHarmonyPen(x, y, heldLeft, left);
                return;
            }
            // 同包按下和松开也要形成两次按钮变化，最后一段拖动必须在抬起前送出。
            writer.UpdatePointer((byte)heldLeft, x, y, 0);
            if (heldLeft != left) writer.UpdatePointer((byte)left, 0, 0, 0);
            return;
        }
        // 苹果最后一段拖动与松开同包时，仍将移动放在抬起之前。
        if (!AndroidTarget && heldDuringMotion != pointerButtons)
        {
            writer.UpdatePointer((byte)heldDuringMotion, x, y, wheel);
            writer.UpdatePointer((byte)pointerButtons, 0, 0, 0);
            return;
        }
        writer.UpdatePointer((byte)pointerButtons, x, y, wheel);
    }
}
