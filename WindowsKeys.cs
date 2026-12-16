using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal sealed partial class WindowsKeys : IDisposable
{
    public const int WindowMessage = 0x813B;
    public const int Capture = 1, Press = 2, Release = 3, ViewHotkey = 4;
    const int LowLevelKeyboard = 13, LowLevelMouse = 14, QuitMessage = 0x12, Extended = 1, Injected = 0x10, KeyUp = 0x80;
    const byte Passed = 5, ForegroundView = 6, WindowPress = 7;
    static readonly long InputTimeout = Stopwatch.Frequency / 2;
    static readonly Keys[] CapturableMouseButtons = { Keys.MButton, Keys.XButton1, Keys.XButton2 };
    readonly IntPtr owner;
    readonly HookCallback callback, mouseCallback;
    readonly Thread thread;
    readonly ManualResetEvent ready = new ManualResetEvent(false);
    readonly byte[] routes = new byte[257];
    readonly byte[] injectedRoutes = new byte[257];
    // 路由只决定拦截还是放行，不能代替按键边沿。只登记映射器确实接收的按下。
    const byte Accepted = 1, Released = 2;
    readonly byte[] mappingEdges = new byte[257];
    readonly int[] lastKeyboardDown = new int[257];
    IntPtr hook, mouseHook, reader;
    uint threadId;
    int heldControlKeys, desktopMouseButtons, capturedMouseButtons;
    long lastInputAlive;
    int physicalMouseButtons, forwardedMouseButtons;

    static bool Mapped(byte route) { return route == Press || route == WindowPress; }

    public void AcceptMapping(Keys key)
    {
        int index = (int)key;
        if (index <= 0 || index >= mappingEdges.Length) return;
        lock (routes)
        {
            // 按下消息仍在窗口队列中时，最后一路抬起可能已经先到达钩子。
            if (mappingEdges[index] != Released) Volatile.Write(ref mappingEdges[index], Accepted);
        }
    }

    public bool AcceptedDown(Keys key)
    {
        int index = (int)key;
        return index > 0 && index < mappingEdges.Length && Volatile.Read(ref mappingEdges[index]) == Accepted;
    }

    // 即使窗口收不到 PostMessage，钩子已经观察到的最后一路抬起仍可在下一帧消费。
    public bool ReleaseObserved(Keys key)
    {
        int index = (int)key;
        return index > (int)Keys.XButton2 && index < mappingEdges.Length &&
            Volatile.Read(ref mappingEdges[index]) == Released;
    }

    // 原始抬起可能比窗口通知晚到。不能拿上一次的抬起释放新按下或仍按住的转发来源。
    public bool ConfirmRawKeyUp(Keys key, int messageTime)
    {
        int index = (int)key;
        if (index <= (int)Keys.XButton2 || index >= routes.Length) return false;
        lock (routes)
        {
            bool mapped = Mapped(routes[index]);
            if (mapped)
            {
                if (unchecked(messageTime - lastKeyboardDown[index]) <= 0) return false;
                Volatile.Write(ref routes[index], (byte)0);
            }
            // 原始抬起可能先于排队中的按下到达，保留这次抬起，等窗口消费。
            if (Mapped(injectedRoutes[index]) || (!mapped && mappingEdges[index] == 0)) return false;
            Volatile.Write(ref mappingEdges[index], Released);
            return true;
        }
    }

    public void ForgetMapping(Keys key)
    {
        int index = (int)key;
        if (index > 0 && index < mappingEdges.Length) Volatile.Write(ref mappingEdges[index], (byte)0);
    }

    public void ResetMappings()
    {
        lock (routes) Array.Clear(mappingEdges, 0, mappingEdges.Length);
    }

    // 放行只是交给 Windows，并不等于松开。仅主窗口确实映射过的放行键才参与恢复。
    // 与抬起互斥，窗口迟到的按下通知不能重新登记已经抬起的来源。
    public void AcceptWindowPress(Keys key)
    {
        int index = (int)key;
        if (index <= 0 || index >= routes.Length) return;
        lock (routes)
        {
            if (routes[index] == Passed) Volatile.Write(ref routes[index], WindowPress);
            if (injectedRoutes[index] == Passed) Volatile.Write(ref injectedRoutes[index], WindowPress);
        }
    }

    // Filter 在两个来源都松开后才通知窗口释放。恢复时使用同一规则，
    // 否则已进入映射的转发按键会在收起指针时被误判为松开。
    public bool MappingDown(Keys key, bool acceptedMouse)
    {
        int index = (int)key;
        if (index > 0 && index <= (int)Keys.XButton2)
        {
            int mask = 1 << index;
            // 转发鼠标消息必须有原始输入或已有持续动作佐证，不能凭空触发新键位。
            return (Volatile.Read(ref physicalMouseButtons) & mask) != 0 ||
                (acceptedMouse && (Volatile.Read(ref forwardedMouseButtons) & mask) != 0);
        }
        return index > 0 && index < routes.Length &&
            (Mapped(Volatile.Read(ref routes[index])) || Mapped(Volatile.Read(ref injectedRoutes[index])));
    }

    Routing routing = new Routing(false, Keys.None, false);

    sealed class Routing
    {
        public readonly bool Exclusive, RequiresControl;
        public readonly Keys ViewKey;

        public Routing(bool exclusive, Keys viewKey, bool requiresControl)
        {
            Exclusive = exclusive;
            ViewKey = viewKey;
            RequiresControl = requiresControl;
        }
    }

    public WindowsKeys(IntPtr owner)
    {
        this.owner = owner;
        callback = Filter;
        mouseCallback = FilterMouse;
        thread = new Thread(Run) { IsBackground = true, Name = "POne input hooks" };
        thread.Start();
        ready.WaitOne();
    }

    public bool Installed { get { return hook != IntPtr.Zero; } }
    public bool MouseInstalled { get { return mouseHook != IntPtr.Zero; } }

    public void SetReader(IntPtr window) { Interlocked.Exchange(ref reader, window); }

    public bool ControlHeld { get { return Volatile.Read(ref heldControlKeys) != 0; } }

    public void SignalInputAlive() { Interlocked.Exchange(ref lastInputAlive, Stopwatch.GetTimestamp()); }

    public void SetRouting(bool exclusive, Keys viewKey, bool requiresControl)
    {
        SignalInputAlive();
        Volatile.Write(ref routing, new Routing(exclusive, viewKey, requiresControl));
    }

    void Run()
    {
        try
        {
            NativeMessage unused;
            PeekMessage(out unused, IntPtr.Zero, 0, 0, 0);
            threadId = GetCurrentThreadId();
            for (int key = 1; key < 255; key++)
                if (KeyDown((Keys)key)) routes[key] = Passed;
            heldControlKeys = (KeyDown(Keys.LControlKey) ? 1 : 0) | (KeyDown(Keys.RControlKey) ? 2 : 0);
            foreach (Keys button in CapturableMouseButtons)
                if (KeyDown(button)) desktopMouseButtons |= 1 << (int)button;
            physicalMouseButtons = desktopMouseButtons;
            if (KeyDown(Keys.LButton)) physicalMouseButtons |= 1 << (int)Keys.LButton;
            if (KeyDown(Keys.RButton)) physicalMouseButtons |= 1 << (int)Keys.RButton;
            IntPtr module = GetModuleHandle(null);
            hook = SetWindowsHookEx(LowLevelKeyboard, callback, module, 0);
            mouseHook = SetWindowsHookEx(LowLevelMouse, mouseCallback, module, 0);
        }
        finally { ready.Set(); }
        if (!Installed && !MouseInstalled) return;
        try
        {
            NativeMessage message;
            while (GetMessage(out message, IntPtr.Zero, 0, 0) > 0)
                DispatchMessage(ref message);
        }
        finally
        {
            if (MouseInstalled) UnhookWindowsHookEx(mouseHook);
            if (Installed) UnhookWindowsHookEx(hook);
        }
    }

    bool Exclusive(Routing current)
    {
        return current.Exclusive && Stopwatch.GetTimestamp() - Interlocked.Read(ref lastInputAlive) < InputTimeout;
    }

    IntPtr Filter(int code, IntPtr message, IntPtr data)
    {
        if (code != 0) return CallNextHookEx(hook, code, message, data);
        int flags = Marshal.ReadInt32(data, 8);
        var current = Volatile.Read(ref routing);
        bool exclusive = Exclusive(current);
        var key = Mapper.DecodeKey((Keys)Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4), (flags & Extended) != 0);
        int index = (int)key;
        if (index <= 0 || index >= routes.Length) return CallNextHookEx(hook, code, message, data);
        bool pressed = (flags & KeyUp) == 0;
        bool injected = (flags & Injected) != 0;
        int control = key == Keys.LControlKey ? 1 : key == Keys.RControlKey ? 2 : 0;
        if (injected) control <<= 2;
        if (control != 0)
            Volatile.Write(ref heldControlKeys, pressed ? heldControlKeys | control : heldControlKeys & ~control);

        var keyRoutes = injected ? injectedRoutes : routes;
        int action;
        if (pressed && !injected)
        {
            lock (routes)
            {
                lastKeyboardDown[index] = Marshal.ReadInt32(data, 12);
                action = keyRoutes[index];
            }
        }
        else action = keyRoutes[index];
        if (injected && (key == Keys.Packet || key == Keys.ProcessKey))
            return exclusive ? new IntPtr(1) : CallNextHookEx(hook, code, message, data);
        if (pressed && action == 0)
        {
            IntPtr captureWindow = Interlocked.CompareExchange(ref reader, IntPtr.Zero, IntPtr.Zero);
            bool readWindowsKey = !injected && (key == Keys.LWin || key == Keys.RWin) &&
                captureWindow != IntPtr.Zero && GetForegroundWindow() == captureWindow;
            if (readWindowsKey) action = Capture;
            else if (key == current.ViewKey && (!current.RequiresControl || ControlHeld))
                action = GetForegroundWindow() == owner ? ForegroundView : ViewHotkey;
            else action = exclusive ? Press : Passed;
            Volatile.Write(ref keyRoutes[index], (byte)action);
            if (action != Passed && action != ForegroundView &&
                !PostMessage(owner, WindowMessage, (IntPtr)key, (IntPtr)action)) action = Passed;
            if (action == Passed) Volatile.Write(ref keyRoutes[index], Passed);
        }
        if (!pressed)
        {
            // 窗口接收过的键可能在切换前台后才松开，最后一路抬起也必须通知映射器。
            bool release;
            lock (routes)
            {
                action = keyRoutes[index];
                var otherRoutes = injected ? routes : injectedRoutes;
                release = !Mapped(otherRoutes[index]) && (Mapped((byte)action) || mappingEdges[index] == Accepted);
                // 先撤销边沿，再清路由。窗口忙时也不允许后到的恢复任务补按已松开的键。
                if (release) Volatile.Write(ref mappingEdges[index], Released);
                Volatile.Write(ref keyRoutes[index], (byte)0);
            }
            if (release) PostMessage(owner, WindowMessage, (IntPtr)key, (IntPtr)Release);
        }
        // 放行过的按下仍让系统收到对应的抬起。
        if (action == WindowPress) action = Passed;
        bool consumed = action == ForegroundView ? GetForegroundWindow() != owner :
            (action != 0 && action != Passed) || (pressed && exclusive);
        return consumed ? new IntPtr(1) : CallNextHookEx(hook, code, message, data);
    }

    IntPtr FilterMouse(int code, IntPtr message, IntPtr data)
    {
        if (code != 0) return CallNextHookEx(mouseHook, code, message, data);
        int kind = message.ToInt32();
        bool exclusive = Exclusive(Volatile.Read(ref routing));
        // 鼠标左右键可以透传，映射器仍通过 WM_INPUT 收到所有鼠标按键。
        int button;
        switch (kind)
        {
            case 0x200: // 位移由 WM_INPUT 统一处理。
            case 0x20A: case 0x20E: // 垂直滚轮、水平滚轮。
                return exclusive ? new IntPtr(1) : CallNextHookEx(mouseHook, code, message, data);
            case 0x201: case 0x202: button = (int)Keys.LButton; break;
            case 0x204: case 0x205: button = (int)Keys.RButton; break;
            case 0x207: case 0x208: button = (int)Keys.MButton; break;
            case 0x20B: case 0x20C:
                int side = (Marshal.ReadInt32(data, 8) >> 16) & 0xFFFF;
                if (side != 1 && side != 2) return CallNextHookEx(mouseHook, code, message, data);
                button = (int)Keys.XButton1 + side - 1;
                break;
            default: return CallNextHookEx(mouseHook, code, message, data);
        }

        // 即使锁定状态切换，也按同一个状态处理本次点击的按下和抬起。
        int bit = 1 << button;
        bool pressed = kind == 0x201 || kind == 0x204 || kind == 0x207 || kind == 0x20B;
        if ((Marshal.ReadInt32(data, 12) & 1) == 0)
            Volatile.Write(ref physicalMouseButtons, pressed ? physicalMouseButtons | bit : physicalMouseButtons & ~bit);
        else
            Volatile.Write(ref forwardedMouseButtons, pressed ? forwardedMouseButtons | bit : forwardedMouseButtons & ~bit);
        if (button == (int)Keys.LButton || button == (int)Keys.RButton)
            return CallNextHookEx(mouseHook, code, message, data);
        bool captured = (capturedMouseButtons & bit) != 0 || exclusive && (desktopMouseButtons & bit) == 0;
        if (pressed)
        {
            if (captured) capturedMouseButtons |= bit;
            else desktopMouseButtons |= bit;
        }
        else
        {
            capturedMouseButtons &= ~bit;
            desktopMouseButtons &= ~bit;
        }
        return captured ? new IntPtr(1) : CallNextHookEx(mouseHook, code, message, data);
    }

    public void Dispose()
    {
        if ((Installed || MouseInstalled) && thread.IsAlive) PostThreadMessage(threadId, QuitMessage, IntPtr.Zero, IntPtr.Zero);
        thread.Join(500);
        ready.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NativeMessage
    {
        public IntPtr Window;
        public uint Message;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    delegate IntPtr HookCallback(int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr SetWindowsHookEx(int type, HookCallback callback, IntPtr module, uint thread);
    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool PeekMessage(out NativeMessage message, IntPtr window, uint low, uint high, uint remove);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetMessage(out NativeMessage message, IntPtr window, uint low, uint high);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr DispatchMessage(ref NativeMessage message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool PostThreadMessage(uint thread, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
    public static bool KeyDown(Keys key) { return (GetAsyncKeyState((int)key) & 0x8000) != 0; }

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string module);
    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();
}
