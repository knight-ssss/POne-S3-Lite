using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class Mapper
{
    sealed partial class BridgeWriter
    {
        // 直接测试实际的通道发布器，测试过程无需连接串口设备。
        public BridgeWriter(Stopwatch time, bool precise = false, int firmwareVersion = 74)
        {
            clock = time;
            preciseContacts = precise;
            SupportsPointer = firmwareVersion >= 38;
            SupportsAdditionalChannels = firmwareVersion >= 39;
            SupportsViewInset = firmwareVersion >= 60;
            SupportsAndroid = firmwareVersion >= 40;
            SupportsUsbPointer = firmwareVersion >= 48;
            UsesDrawingTablet = firmwareVersion >= 50;
            FixedViewStart = firmwareVersion == 74;
            for (int i = 0; i < channels.Length; i++) channels[i] = new Channel();
        }
        public void CloseTestWriter() { updated.Dispose(); }
        public WireContact TestContact(int channel) { return channels[channel].State; }
        public WireView TakeTestView()
        {
            var view = channels[ViewChannel].View;
            mouseViewPacer.Sample(ref view);
            return view;
        }
    }

    static void CheckSixKeyViewChord()
    {
        Keys[] chord = { Keys.Space, Keys.Q, Keys.E, Keys.R, Keys.F, Keys.G };
        using (var m = new Mapper())
        using (var port = new SerialPort())
        {
            m.serial = port;
            m.writer = new BridgeWriter(m.clock, true);
            try
            {
                m.configuredScreenPixels = new Size(1920, 1080);
                m.viewPresent = m.viewLocked = m.joystickEnabled = true;
                var configured = new List<Keys>(chord) { Keys.T, Keys.Y, Keys.U, Keys.I };
                foreach (Keys key in configured)
                {
                    string id = MappingKeyName(key);
                    m.mapping[id] = new Point(1000 + (int)key * 200, 6000);
                    if (key != Keys.I) m.heldMappings.Add(id);
                }
                m.IndexBindings();
                m.SyncViewTransmission();
                m.HandleWindowsKey(Keys.W, WindowsKeys.Press);
                var wheel = m.writer.TestContact(JoystickChannel);
                if (!wheel.Active) throw new Exception("Wheel did not start.");
                for (int trial = 0; trial < 24; trial++)
                {
                    var outstanding = new HashSet<Keys>();
                    for (int phase = 0; phase < 2; phase++)
                    {
                        // 一次发送前，六个按键边沿与四次鼠标转向全部到达。
                        var positions = new List<WireView>();
                        for (int i = 0; i < chord.Length; i++)
                        {
                            var key = chord[(trial + (phase == 0 ? i : chord.Length - 1 - i)) % chord.Length];
                            m.HandleWindowsKey(key, phase == 0 ? WindowsKeys.Press : WindowsKeys.Release);
                            if (phase == 0) outstanding.Add(key); else outstanding.Remove(key);
                            if (i < 4)
                            {
                                m.PublishMouseMotion(i % 2 == 0 ? 1 : -1, i % 4 < 2 ? -1 : 1);
                                positions.Add(m.viewWire);
                            }
                            foreach (var member in chord)
                                if (m.writer.TestContact(KeyChannel(MappingKeyName(member))).Active != outstanding.Contains(member))
                                    throw new Exception("One key edge changed another key in the chord.");
                        }
                        m.UpdateView(null, EventArgs.Empty);
                        foreach (var expected in positions)
                        {
                            var sent = m.writer.TakeTestView();
                            if (!sent.Enabled || sent.TotalX != expected.TotalX || sent.TotalY != expected.TotalY ||
                                sent.Session != expected.Session) throw new Exception("Six-key chord interrupted a mouse reversal.");
                        }
                    }
                    var heldWheel = m.writer.TestContact(JoystickChannel);
                    if (!heldWheel.Active || heldWheel.Generation != wheel.Generation || m.waitingHolds.Count != 0)
                        throw new Exception("Six-key chord displaced the wheel or left a queued hold.");
                }
                // 给视角预留一个槽位，其余九个槽位由轮盘和八个长按触点占用。
                foreach (Keys key in chord) m.HandleWindowsKey(key, WindowsKeys.Press);
                m.HandleWindowsKey(Keys.T, WindowsKeys.Press);
                m.HandleWindowsKey(Keys.Y, WindowsKeys.Press);
                m.HandleWindowsKey(Keys.U, WindowsKeys.Press);
                m.HandleWindowsKey(Keys.I, WindowsKeys.Press);
                if (m.FreeSlot() >= 0 || m.waitingHolds.Count != 1 || m.waitingHolds[0].Key != "U" ||
                    m.writer.TestContact(KeyChannel("I")).Active || m.writer.TestContact(KeyChannel("U")).Active)
                    throw new Exception("Overflowing the contact slots replaced an active touch.");
                m.HandleWindowsKey(Keys.U, WindowsKeys.Release);
                m.HandleWindowsKey(Keys.I, WindowsKeys.Release);
                if (m.waitingHolds.Count != 0) throw new Exception("Released overflow hold was left queued.");
                m.HandleWindowsKey(Keys.U, WindowsKeys.Press);
                m.HandleWindowsKey(Keys.T, WindowsKeys.Release);
                m.UpdateView(null, EventArgs.Empty);
                if (!m.writer.TestContact(KeyChannel("U")).Active || m.waitingHolds.Count != 0 ||
                    m.writer.TestContact(JoystickChannel).Generation != wheel.Generation)
                    throw new Exception("Freeing a contact did not admit the pending hold.");
                foreach (Keys key in configured) m.HandleWindowsKey(key, WindowsKeys.Release);
                m.HandleWindowsKey(Keys.W, WindowsKeys.Release);
                if (m.writer.TestContact(JoystickChannel).Active || Array.Exists(m.touches, t => t != null))
                    throw new Exception("Six-key chord left a stuck contact.");
                m.StopView();
            }
            finally { m.writer.CloseTestWriter(); m.writer = null; m.serial = null; }
        }
    }


    static void Require(bool value, string reason)
    {
        if (!value) throw new Exception(reason);
    }

    static void CheckFixedMapping()
    {
        using (var m = new Mapper())
        using (var port = new SerialPort())
        {
            m.ApplyProfile("[Tap]\nM=0.15|0.2\nQ=0.3|0.4\nE=0.5|0.6\nF=0.9|0.2\nMouseLeft=0.6|0.1\n[ScreenPixels]\nSize=1920,1080\n" +
                "[Hold]\nQ\n[HoldMotion]\nQ=50\n[Joystick]\nSettings=1,7200,20000,115\n[JoystickMotion]\n" +
                "Settings=180,99,LShiftKey\nStartSpreadPercent=100\n[ViewSlide]\nLeftButton=1\nStep=0,999,0,0,300\nF=240,480,3\n[Sequences]\nM=Tap,100,123:456\n[MacroRepeat]\nM=0\n");
            Require(!m.mapping.ContainsKey("M") && m.mapping.ContainsKey("E"), "macro fell back to tap");
            foreach (int level in new[] { 1, 10, 20 })
            {
                m.ApplyMouseSpeed(level);
                int expected = level == 1 ? 1 : level == 10 ? 32 : 112;
                Require(m.mouseSpeedFactor * 32 == expected, "speed mismatch");
                int moved = 0;
                double travel = 0;
                for (int i = 0; i < 32; i++) moved += m.ScalePointerMovement(1, ref travel);
                Require(moved == expected && m.viewPointerRemainderX == 0, "pointer accumulation");
            }
            m.RefreshMouseSpeed();
            Require(m.mouseSpeedFactor == MouseSpeedFactor(CurrentMouseSpeed()), "system speed");
            string exported = string.Join("\n", m.ProfileEntries());
            Require(!exported.Contains("[Sequences]") && !exported.Contains("[MacroRepeat]") && !exported.Contains("[HoldMotion]") && !exported.Contains("[ViewSlide]") &&
                exported.Contains("Settings=180,0,") && exported.Contains("StartSpreadPercent=0") &&
                !m.mapping.ContainsKey("F") && m.mapping.ContainsKey("MouseLeft"), "legacy layout");
            m.serial = port;
            m.writer = new BridgeWriter(m.clock, true);
            try
            {
                m.viewPresent = m.viewLocked = true;
                m.SyncViewTransmission();
                var initial = m.viewWire;
                m.ReadMappedMouse(1, 0, 0, 0);
                m.UpdateView(null, EventArgs.Empty);
                m.ReadMappedMouse(2, 0, 0, 0);
                Require(m.viewWire.TotalY == initial.TotalY && m.viewWire.TotalX == initial.TotalX, "automatic movement");
                m.HandleWindowsKey(Keys.Q, WindowsKeys.Press);
                var hold = Array.Find(m.touches, t => t != null && t.Key == "Q");
                Require(hold != null && hold.Start == m.mapping["Q"] && hold.Held, "hold center");
                hold.Started = 0;
                m.AdvanceMappedContacts(10000);
                Require(hold.Current == hold.Start, "hold moved");
                m.HandleWindowsKey(Keys.Q, WindowsKeys.Release);
                var samples = new Point[11];
                for (int i = 0; i < 32; i++)
                {
                    var tap = m.StartMappedTouch("E");
                    Require(tap != null && tap.Start == m.mapping["E"] && tap.Lifetime == 13, "tap center or duration");
                    m.ReleaseContact(Array.IndexOf(m.touches, tap));
                    m.HandleWindowsKey(Keys.W, WindowsKeys.Press);
                    Require(m.joystickFrom == m.joystickCenter && m.joystickDuration == 115, "wheel start");
                    for (int j = 0; j <= 10; j++)
                    {
                        var point = m.SampleJoystickPosition(j / 10.0);
                        Require(point.X == m.joystickCenter.X && point.Y == (int)Math.Round(m.joystickFrom.Y +
                            (m.joystickTarget.Y - m.joystickFrom.Y) * (j / 10.0)), "linear travel");
                        if (i == 0) samples[j] = point;
                        else Require(samples[j] == point, "wheel path changed");
                    }
                    m.AdvanceJoystick(m.joystickTurn + 10000);
                    Require(m.touches[m.joystickSlot].Current == samples[10], "endpoint drift");
                    m.SetJoystickRunning(true);
                    Require(m.joystickDuration == JoystickTravelDuration(180, 115), "run timing");
                    m.HandleWindowsKey(Keys.S, WindowsKeys.Press);
                    m.HandleWindowsKey(Keys.W, WindowsKeys.Release);
                    m.AdvanceJoystick(m.joystickTurn + 999);
                    Require(m.touches[m.joystickSlot].Current.Y > m.joystickCenter.Y, "reverse");
                    m.SetJoystickRunning(false);
                    m.HandleWindowsKey(Keys.S, WindowsKeys.Release);
                    Require(m.joystickSlot < 0 && !m.writer.TestContact(JoystickChannel).Active, "stuck wheel");
                }
                m.HandleWindowsKey(Keys.W, WindowsKeys.Press);
                m.AdvanceJoystick(m.joystickTurn + 30);
                var turn = m.touches[m.joystickSlot].Current;
                m.HandleWindowsKey(Keys.D, WindowsKeys.Press);
                Require(m.joystickFrom == turn, "turn origin");
                for (int j = 0; j <= 10; j++)
                {
                    var point = m.SampleJoystickPosition(j / 10.0);
                    Require(Math.Abs(point.X - turn.X - (m.joystickTarget.X - turn.X) * j / 10.0) <= 0.500001 &&
                        Math.Abs(point.Y - turn.Y - (m.joystickTarget.Y - turn.Y) * j / 10.0) <= 0.500001, "diagonal");
                }
                m.HandleWindowsKey(Keys.W, WindowsKeys.Release);
                m.HandleWindowsKey(Keys.D, WindowsKeys.Release);
                m.StopView();
                var window = new MirrorViewWindow();
                for (ushort i = 1; i < 64; i++)
                {
                    var view = new WireView { Session = i, Enabled = true, StartRegionOnly = true,
                        Bounds = new Rectangle(1280, 1580, 640, 640), MirrorFrame = new Rectangle(0, 0, 4096, 4096) };
                    window.Apply(ref view, i * 1000, true);
                    Require(!view.StartRegionOnly && view.Bounds.Left + view.Bounds.Width / 2 == 1600 &&
                        view.Bounds.Top + view.Bounds.Height / 2 == 1900, "mirror origin");
                }
                Require(ValidGroup("12345678") && !ValidGroup("<html>") && !ValidGroup(""), "group format");
                Console.WriteLine("PASS straight paths, reverse, radius, hold, tap, legacy macro exclusion, speed, view and release");
            }
            finally { m.writer.CloseTestWriter(); m.writer = null; m.serial = null; }
        }
    }

    [STAThread]
    public static int RunLiteTests()
    {
        try
        {
            Application.EnableVisualStyles();
            CheckFixedMapping();
            CheckSixKeyViewChord();
            Console.WriteLine("PASS six keys with wheel and view, overflow and release");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}

static class InputStress
{
    static void CheckFirmware()
    {
        const string info = "Chip type: ESP32-S3 (QFN56) (revision v0.2)\r\nMAC: 00:01:02:03:04:05\r\n";
        const string safe = info + "Chip ID: 9\nSecure Boot: Disabled\nFlash Encryption: Disabled\n" +
            "SPI Boot Crypt Count (SPI_BOOT_CRYPT_CNT): 0x0\n";
        const string size = info + "Detected flash size: 8MB\n";
        const string done = info + "Hash of data verified.\n";
        Action<string, string, string, string, int, bool> check = (port, security, capacity, written, calls, success) =>
        {
            var replies = new[] { security, capacity, written };
            var commands = new List<string>();
            bool passed = false;
            try
            {
                var code = LiteFirmware.Flash(port, "000102030405", command =>
                {
                    commands.Add(command);
                    return replies[commands.Count - 1];
                }, message => { });
                passed = code == "000102030405";
            }
            catch (IOException) { }
            if (passed != success || commands.Count != calls ||
                commands.Any(s => s.Contains("--force") || !s.Contains("--chip esp32s3 --port COM5 ")) ||
                commands.Any(s => s.Contains("write-flash")) != (calls == 3))
                throw new Exception("Unexpected flash sequence: " + string.Join(", ", commands));
        };
        check("COM5", safe, size, done, 3, true);
        check("COM5 --force", safe, size, done, 0, false);
        check("COM5", safe.Replace("ESP32-S3", "ESP32-P4"), size, done, 1, false);
        check("COM5", safe.Replace("v0.2", "v1.0"), size, done, 1, false);
        check("COM5", safe.Replace("Boot: Disabled", "Boot: Enabled"), size, done, 1, false);
        check("COM5", safe.Replace("Encryption: Disabled", "Encryption: Enabled"), size, done, 1, false);
        check("COM5", safe.Replace("0x0", "0x3"), size, done, 1, false);
        check("COM5", info, size, done, 1, false);
        check("COM5", safe.Replace("00:01:", "01:01:"), size, done, 1, false);
        check("COM5", safe, size.Replace("8MB", "16MB"), done, 2, false);
        check("COM5", safe, size.Replace("00:01:", "11:01:"), done, 2, false);
        check("COM5", safe, size, info, 3, false);
        Console.WriteLine("PASS 12 offline checks for the firmware writer");
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 0) return Mapper.RunLiteTests();
        if (args.Length != 1 || args[0] != "--firmware") return 2;
        CheckFirmware();
        return 0;
    }
}
