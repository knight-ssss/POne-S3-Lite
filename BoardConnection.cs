using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Ports;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

internal sealed partial class Mapper
{
    const int DeviceChanged = 0x219, PortArrived = 0x8000, PortRemoved = 0x8004, PortDeviceType = 3;
    const int BoardRetryMs = 3200;
    readonly Timer boardMonitor = new Timer { Interval = 500 };
    readonly BackgroundWorker boardProbe = new BackgroundWorker();
    readonly ConnectionBadge deviceUsbBadge = new ConnectionBadge();
    readonly HashSet<string> manuallyDisconnectedPorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    string[] observedPorts = new string[0];
    int portGeneration;
    long nextBoardProbe;
    bool boardMonitorClosing;

    enum DeviceUsbState { Unknown = -1, Disconnected, Connected, Inactive, Checking }

    void UpdateDeviceUsbBadge(DeviceUsbState state)
    {
        deviceUsbBadge.Connected = state == DeviceUsbState.Connected;
        switch (state)
        {
            case DeviceUsbState.Connected: deviceUsbBadge.Text = "设备 USB 已连接"; break;
            case DeviceUsbState.Disconnected: deviceUsbBadge.Text = "设备 USB 未连接"; break;
            case DeviceUsbState.Inactive: deviceUsbBadge.Text = "设备 USB 无响应"; break;
            case DeviceUsbState.Checking: deviceUsbBadge.Text = "设备 USB 检测中"; break;
            default: deviceUsbBadge.Text = "设备 USB 待检测"; break;
        }
        deviceUsbBadge.Invalidate();
    }

    sealed partial class BridgeWriter
    {
        const int DeviceUsbPollMs = 275;
        readonly Action<DeviceUsbState> deviceUsbChanged;
        readonly bool hasDeviceStatus;
        // 仅候选固件查询扩展状态。普通状态应答及旧版 Hello 长度保持不变。
        static readonly byte[] HarmonyPenQuery = { 0x50, 0x31 };
        bool probeHarmonyPen, waitingForPenStatus;
        int unansweredPenQueries;
        public volatile bool SupportsHarmonyPen;
        readonly byte[] deviceUsbFrame = new byte[14];
        int deviceUsbBytes;
        byte expectedDeviceUsbReply;
        long lastDeviceUsbReply;
        DeviceUsbState deviceUsbState = DeviceUsbState.Checking;

        void PollDeviceUsb(long now)
        {
            // 只读取已缓冲的字节。发送触控和鼠标报告无需等待状态回复。
            int available = Math.Min(port.BytesToRead, 64);
            for (int i = 0; i < available; ++i)
                ReadDeviceUsbByte((byte)port.ReadByte(), now);
            if (now - lastDeviceUsbReply >= DeviceUsbPollMs * 3)
                PublishDeviceUsb(DeviceUsbState.Unknown);
            if (waitingForPenStatus)
            {
                // 同版本的其他板卡不认识扩展查询时，退回原状态轮询。
                SupportsHarmonyPen = false;
                if (++unansweredPenQueries >= 3) probeHarmonyPen = false;
            }
            waitingForPenStatus = probeHarmonyPen;
            expectedDeviceUsbReply = unchecked(controlSequence++);
            TouchWire.Write(port, hasDeviceStatus ? WireCommand.DeviceStatus : WireCommand.Status,
                expectedDeviceUsbReply, probeHarmonyPen ? HarmonyPenQuery : null, false);
        }

        void ReadDeviceUsbByte(byte value, long now)
        {
            int payloadLength = hasDeviceStatus ? 4 : 11;
            if (deviceUsbBytes < 2)
            {
                if (deviceUsbBytes == 1 && value == 0x5A) deviceUsbBytes = 2;
                else deviceUsbBytes = value == 0xA5 ? 1 : 0;
                return;
            }
            if (deviceUsbBytes == 2 && value != payloadLength)
            {
                deviceUsbBytes = value == 0xA5 ? 1 : 0;
                return;
            }
            // 缓冲区从长度字节开始，不包括同步字节。
            deviceUsbFrame[deviceUsbBytes++ - 2] = value;
            if (deviceUsbBytes != payloadLength + 5) return;
            deviceUsbBytes = 0;
            if (deviceUsbFrame[1] != expectedDeviceUsbReply || deviceUsbFrame[2] != 0x40 || deviceUsbFrame[3] != 0 ||
                BitConverter.ToUInt16(deviceUsbFrame, payloadLength + 1) !=
                TouchWire.Checksum(deviceUsbFrame, 0, payloadLength + 1)) return;
            byte state = deviceUsbFrame[hasDeviceStatus ? 4 : 5];
            if (waitingForPenStatus)
            {
                waitingForPenStatus = false;
                unansweredPenQueries = 0;
                SupportsHarmonyPen = state == 0xA1;
                if (SupportsHarmonyPen) state = (byte)DeviceUsbState.Connected;
            }
            if (state > (hasDeviceStatus ? 3 : 1)) return;
            lastDeviceUsbReply = now;
            PublishDeviceUsb((DeviceUsbState)state);
        }

        void PublishDeviceUsb(DeviceUsbState state)
        {
            if (state == deviceUsbState) return;
            deviceUsbState = state;
            deviceUsbChanged(state);
        }
    }

    sealed class BoardProbeRequest
    {
        public int Generation;
        public List<string> Candidates;
    }

    sealed class BoardProbeResult
    {
        public SerialPort Port;
        public int Version, Generation;
        public string DeviceCode;
    }

    void InitializeBoardMonitor()
    {
        boardProbe.DoWork += delegate(object sender, DoWorkEventArgs e)
        {
            e.Result = FindBoard((BoardProbeRequest)e.Argument);
        };
        boardProbe.RunWorkerCompleted += CompleteBoardProbe;
        boardMonitor.Tick += delegate { MonitorBoard(); };
        Shown += delegate
        {
            boardMonitor.Start();
            MonitorBoard();
        };
    }

    void StopBoardMonitor()
    {
        boardMonitorClosing = true;
        boardMonitor.Stop();
    }

    void ObservePorts(string[] names)
    {
        Array.Sort(names, StringComparer.OrdinalIgnoreCase);
        bool changed = names.Length != observedPorts.Length;
        for (int i = 0; !changed && i < names.Length; i++)
            changed = !string.Equals(names[i], observedPorts[i], StringComparison.OrdinalIgnoreCase);
        if (changed)
        {
            observedPorts = names;
            manuallyDisconnectedPorts.IntersectWith(names);
            ++portGeneration;
            nextBoardProbe = 0;
        }
        if (serial == null && changed) DisplayPorts();
    }

    void DisplayPorts()
    {
        string previous = ports.SelectedItem;
        ports.ClearItems();
        ports.Items.AddRange(observedPorts);
        if (previous != null && ports.Items.Contains(previous)) ports.SelectedItem = previous;
        else if (ports.Items.Count != 0) ports.SelectedIndex = ports.Items.Count - 1;
        RefreshDeviceCodeLink();
    }

    void ResumeBoardProbe(string selectedPort)
    {
        // 手动重连只解除所选串口的暂停标记，即使本次握手失败也能继续自动检测。
        manuallyDisconnectedPorts.Remove(selectedPort);
        nextBoardProbe = 0;
    }

    void MonitorBoard()
    {
        if (boardMonitorClosing || firmwareBusy) return;
        ObservePorts(SerialPort.GetPortNames());
        if (serial != null)
        {
            if (Array.IndexOf(observedPorts, serial.PortName) < 0) BoardRemoved();
            return;
        }
        long now = clock.ElapsedMilliseconds;
        if (!rawViewReady || boardProbe.IsBusy || now < nextBoardProbe) return;
        var available = new List<string>();
        string selected = ports.SelectedItem;
        if (selected != null && Array.IndexOf(observedPorts, selected) >= 0 && !manuallyDisconnectedPorts.Contains(selected))
            available.Add(selected);
        foreach (string name in observedPorts)
            if (name != selected && !manuallyDisconnectedPorts.Contains(name)) available.Add(name);
        if (available.Count == 0) return;
        nextBoardProbe = now + BoardRetryMs;
        // 同时打开完整版时，只在用户选择串口并点击连接后才访问板卡。
        if (FullClientRunning()) return;
        connect.Enabled = false;
        boardProbe.RunWorkerAsync(new BoardProbeRequest {
            Generation = portGeneration, Candidates = available
        });
    }

    static bool FullClientRunning()
    {
        System.Threading.Mutex other;
        try
        {
            if (!System.Threading.Mutex.TryOpenExisting(@"Local\POne.Main", out other)) return false;
            other.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; }
    }

    void HandlePortNotification(ref Message message)
    {
        if (!boardMonitor.Enabled || message.LParam == IntPtr.Zero) return;
        int kind = message.WParam.ToInt32();
        if (kind != PortArrived && kind != PortRemoved) return;
        int size = Marshal.ReadInt32(message.LParam);
        if (size < 14 || size > 1024 || Marshal.ReadInt32(message.LParam, 4) != PortDeviceType) return;
        string name = Marshal.PtrToStringUni(IntPtr.Add(message.LParam, 12), (size - 12) / 2).TrimEnd('\0');
        if (!Regex.IsMatch(name, @"^COM[0-9]+$", RegexOptions.IgnoreCase)) return;
        ++portGeneration;
        nextBoardProbe = 0;
        if (kind == PortRemoved)
        {
            manuallyDisconnectedPorts.Remove(name);
            if (serial != null && name.Equals(serial.PortName, StringComparison.OrdinalIgnoreCase))
            {
                var connection = serial;
                PostBridgeCallback(connection, BoardRemoved);
            }
        }
    }

    void BoardRemoved()
    {
        CloseBridge();
        DisplayPorts();
        activityStatus.Text = "板卡已拔出，正在等待重新连接。";
    }

    static Dictionary<string, string> UsbSerialDevices()
    {
        var ports = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var query = new ObjectQuery("SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE PNPClass = 'Ports' AND Present = TRUE");
        var options = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), Rewindable = false, ReturnImmediately = true };
        using (var search = new ManagementObjectSearcher(new ManagementScope(), query, options))
        using (var devices = search.Get())
        {
            foreach (ManagementObject device in devices)
            {
                using (device)
                {
                    var id = device["PNPDeviceID"] as string ?? string.Empty;
                    if (!id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) &&
                        !id.StartsWith("FTDIBUS\\", StringComparison.OrdinalIgnoreCase)) continue;
                    var match = Regex.Match(device["Name"] as string ?? string.Empty, @"\((COM[0-9]+)\)\s*$", RegexOptions.IgnoreCase);
                    if (match.Success) ports[match.Groups[1].Value] = id;
                }
            }
        }
        return ports;
    }

    static BoardProbeResult FindBoard(BoardProbeRequest request)
    {
        var usbPorts = UsbSerialDevices();
        var result = new BoardProbeResult { Generation = request.Generation };
        foreach (string name in request.Candidates)
        {
            if (!usbPorts.ContainsKey(name)) continue;
            SerialPort candidate = null;
            try
            {
                candidate = OpenBridge(name);
                candidate.ReadTimeout = 280;
                candidate.WriteTimeout = 160;
                int version = ReadBoardVersion(candidate);
                if (version == 0) continue;
                result.Version = version;
                result.DeviceCode = ReadBoardDeviceCode(candidate, version);
                result.Port = candidate;
                candidate = null;
                return result;
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            catch (InvalidOperationException) { }
            finally { if (candidate != null) candidate.Dispose(); }
        }
        return result;
    }

    void CompleteBoardProbe(object sender, RunWorkerCompletedEventArgs e)
    {
        if (e.Error != null)
        {
            if (!boardMonitorClosing && serial == null)
            {
                connect.Enabled = true;
                status.Text = "自动检测板卡失败，可手动选择串口连接。";
            }
            return;
        }
        var result = (BoardProbeResult)e.Result;
        if (boardMonitorClosing || IsDisposed)
        {
            if (result != null && result.Port != null) result.Port.Dispose();
            return;
        }
        connect.Enabled = true;
        ObservePorts(SerialPort.GetPortNames());
        if (firmwareBusy || serial != null || result.Generation != portGeneration)
        {
            if (result.Port != null) result.Port.Dispose();
            return;
        }
        if (result.Port == null) return;
        if (Array.IndexOf(observedPorts, result.Port.PortName) < 0 || manuallyDisconnectedPorts.Contains(result.Port.PortName))
        {
            result.Port.Dispose();
            return;
        }
        ports.SelectedItem = result.Port.PortName;
        try { StartBridge(result.Port, result.Version, true, result.DeviceCode); }
        catch (Exception error) { CloseBridge(); status.Text = error.Message; }
    }

    readonly SoftButton firmwareVersionLink, deviceCodeLink;
    string boardDeviceCode;

    static string ReadBoardDeviceCode(SerialPort connection, int version)
    {
        if (version < 36) return null;
        try
        {
            byte[] reply = TouchWire.Ask(connection, WireCommand.DeviceCode, 1);
            if (reply.Length != 7 || reply[0] != 0) return null;
            string code = BitConverter.ToString(reply, 1, 6).Replace("-", "");
            return code == "000000000000" || code == "FFFFFFFFFFFF" ? null : code;
        }
        catch (TimeoutException) { return null; }
        catch (IOException) { return null; }
    }

    readonly SoftButton programVersionLink;
    string FooterDeviceCode { get { return serial == null ? null : boardDeviceCode; } }

    void RefreshDeviceCodeLink()
    {
        string code = FooterDeviceCode;
        deviceCodeLink.Text = code == null ? "设备码 —" : "设备码 " + code;
        deviceCodeLink.Enabled = code != null;
        deviceCodeLink.AccessibleName = code == null ? "设备码未读取" : deviceCodeLink.Text + "，点击复制";
    }

    void CopyBoardDeviceCode(object sender, EventArgs e)
    {
        string code = FooterDeviceCode;
        if (code == null) return;
        try
        {
            Clipboard.SetText(code);
            status.Text = "已复制板卡设备码。";
        }
        catch (ExternalException) { status.Text = "暂时无法复制设备码。"; }
    }

}
