using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Ports;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

internal sealed partial class Mapper
{
    bool firmwareBusy;

    void FlashLiteFirmware(object sender, EventArgs e)
    {
        if (firmwareBusy) return;
        string port = serial == null ? ports.SelectedItem : serial.PortName;
        if (!LiteFirmware.ValidPort(port))
        {
            status.Text = "请先选择板卡串口。";
            return;
        }
        int generation = portGeneration;
        string expectedCode = boardDeviceCode;
        string current = serial == null ? "未连接" : firmwareVersionLink.Text;
        firmwareBusy = true;
        bool written = false;
        try
        {
            if (!ConfirmAction("一键烧录", port + " · " + current + " → 简化版 v74\r\n" +
                "仅限 ESP32-S3 rev0.x、8 MB 公版板卡。\r\n" +
                "授权板请勿刷入。此操作会覆盖原固件和全部分区数据，无法撤销。\r\n" +
                "请先备份，烧录时请勿拔线。", "确认刷入")) return;
            ShowProgressDialog("烧录简化版固件", "正在准备 " + port + "…", async progress =>
            {
                for (int n = 0; boardProbe.IsBusy && n < 100; n++) await Task.Delay(50);
                if (boardProbe.IsBusy) throw new IOException("板卡串口正在检测，请稍后重试。");
                if (generation != portGeneration) throw new IOException("串口已变更，请重新选择板卡。");
                var stop = DetachBridge(true);
                if (stop != null) await Task.Run(stop);
                string code = await Task.Run(() => LiteFirmware.Install(port, expectedCode,
                    () => System.Threading.Volatile.Read(ref portGeneration) == generation, progress.Report));
                written = true;
                progress.Report("写入校验通过，正在等待板卡重启…");
                await Task.Delay(1500);
                if (generation != portGeneration) throw new IOException("串口已变更。");
                SerialPort link = null;
                try
                {
                    link = OpenBridge(port);
                    int version = ReadBoardVersion(link);
                    if (version != LiteFirmware.Version || ReadBoardDeviceCode(link, version) != code)
                        throw new IOException("未确认板卡版本或设备码。");
                    link.ReadTimeout = link.WriteTimeout = 160;
                    manuallyDisconnectedPorts.Remove(port);
                    StartBridge(link, version, false, code);
                    link = null;
                }
                finally
                {
                    if (link != null)
                    {
                        if (serial == link) CloseBridge();
                        else link.Dispose();
                    }
                }
            });
            ShowNotice(this, "烧录完成", port + " 已重新连接，简化版固件 v74 已通过校验。");
        }
        catch (Exception error)
        {
            ShowNotice(this, written ? "已写入，待重新连接" : "烧录未完成",
                written ? "固件已写入并通过校验。请重新插拔板卡，连接后核对固件版本是否为 v74。" : error.Message);
        }
        finally
        {
            firmwareBusy = false;
            nextBoardProbe = clock.ElapsedMilliseconds + 1500;
        }
    }
}

// Espressif esptool 5.3.0 (GPL-2.0-or-later), https://github.com/espressif/esptool/tree/v5.3.0
internal static class LiteFirmware
{
    internal const int Version = 74;

    internal static bool ValidPort(string port)
    {
        return port != null && Regex.IsMatch(port, @"\ACOM[1-9][0-9]{0,4}\z");
    }

    static Stream Resource(string name)
    {
        var stream = typeof(LiteFirmware).Assembly.GetManifestResourceStream("Lite." + name);
        if (stream == null) throw new InvalidDataException("程序缺少烧录资源，请重新获取简化版。");
        return stream;
    }

    static void Extract(string resource, string path, string digest, bool gzip)
    {
        using (var input = Resource(resource))
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        using (var sha = SHA256.Create())
        {
            if (gzip)
            {
                using (var reader = new GZipStream(input, CompressionMode.Decompress)) reader.CopyTo(file);
                if (file.Length != 8388608) throw new InvalidDataException("固件大小不匹配。");
            }
            else input.CopyTo(file);
            file.Position = 0;
            if (BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "") != digest)
                throw new InvalidDataException("内置文件校验失败，已停止烧录。");
        }
    }

    internal static string Install(string port, string expectedCode, Func<bool> unchanged, Action<string> report)
    {
        if (!ValidPort(port)) throw new IOException("板卡串口无效。");
        string dir = Path.Combine(Path.GetTempPath(), "POne-Lite-" + Guid.NewGuid().ToString("N"));
        string binary = Path.Combine(dir, "lite.bin"), tool = Path.Combine(dir, "esptool.exe");
        Directory.CreateDirectory(dir);
        try
        {
            report("正在校验内置固件和烧录工具…");
            using (var hashes = new StreamReader(Resource("Hashes")))
            {
                Extract("Firmware.gz", binary, hashes.ReadLine(), true);
                Extract("Esptool.exe", tool, hashes.ReadLine(), false);
            }
            return Flash(port, expectedCode, args =>
            {
                if (!unchanged() || Array.IndexOf(SerialPort.GetPortNames(), port) < 0)
                    throw new IOException("串口已变更，请重新选择板卡。");
                return RunTool(tool, args);
            }, report);
        }
        finally
        {
            foreach (string path in new[] { binary, tool, dir })
            {
                try { if (path == dir) Directory.Delete(path); else File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    static string RunTool(string tool, string args)
    {
        var start = new ProcessStartInfo(tool, args) {
            WorkingDirectory = Path.GetDirectoryName(tool), UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.EnvironmentVariables["NO_COLOR"] = "1";
        start.EnvironmentVariables["PYTHONUTF8"] = "1";
        using (var process = Process.Start(start))
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            string text = output.Result + "\n" + errors.Result;
            if (process.ExitCode == 0) return text;
            if (Regex.IsMatch(text, "could not open port|access is denied|permissionerror|busy", RegexOptions.IgnoreCase))
                throw new IOException("无法打开串口，请关闭占用该串口的程序后重试。");
            if (Regex.IsMatch(text, "wrong --chip|secure download|secure boot|flash encryption", RegexOptions.IgnoreCase))
                throw new IOException("芯片或保护状态与公版固件不符，已停止烧录。");
            if (args.Contains("write-flash"))
                throw new IOException("写入或校验失败。请保持供电，检查数据线后重新烧录。");
            throw new IOException("未能识别开发板，请检查串口和数据线，必要时按住 BOOT 并轻按复位后重试。");
        }
    }

    static string DeviceCode(string text)
    {
        if (!Regex.IsMatch(text, @"(?m)^Chip type:\s+ESP32-S3(?: \(QFN56\))? \(revision v0\.\d+\)\s*$"))
            throw new IOException("只支持 ESP32-S3 rev0.x 公版开发板。");
        var match = Regex.Match(text, @"(?im)^MAC:\s+((?:[0-9a-f]{2}:){5}[0-9a-f]{2})\s*$");
        string code = match.Groups[1].Value.Replace(":", "").ToUpperInvariant();
        if (!match.Success || code == "000000000000" || code == "FFFFFFFFFFFF")
            throw new IOException("无法核对板卡设备码。");
        return code;
    }

    internal static string Flash(string port, string expectedCode, Func<string, string> run, Action<string> report)
    {
        if (!ValidPort(port)) throw new IOException("板卡串口无效。");
        string target = "--chip esp32s3 --port " + port + " --connect-attempts 3 ";
        report("正在检查芯片和保护状态…");
        string security = run(target + "--no-stub get-security-info");
        string code = DeviceCode(security);
        if (expectedCode != null && code != expectedCode) throw new IOException("板卡设备码已变更，已停止烧录。");
        if (!Regex.IsMatch(security, @"(?m)^Chip ID:\s+9\s*$") ||
            !Regex.IsMatch(security, @"(?m)^Secure Boot:\s+Disabled\s*$") ||
            !Regex.IsMatch(security, @"(?m)^Flash Encryption:\s+Disabled\s*$") ||
            !Regex.IsMatch(security, @"(?m)^SPI Boot Crypt Count \(SPI_BOOT_CRYPT_CNT\):\s+0x0+\s*$"))
            throw new IOException("板卡可能已受保护，不能烧录公版固件。");
        report("正在核对板卡设备码和闪存容量…");
        string identity = run(target + "--no-stub flash-id");
        if (DeviceCode(identity) != code) throw new IOException("板卡设备码已变更，已停止烧录。");
        if (!Regex.IsMatch(identity, @"(?im)^Detected flash size:\s+8\s*MB\s*$"))
            throw new IOException("此固件仅适用于 8 MB 闪存，已停止烧录。");
        report("正在写入并校验简化版 v74，请勿拔线…");
        string result = run(target + "--baud 460800 --after hard-reset write-flash --flash-size keep --no-progress 0x0 lite.bin");
        if (DeviceCode(result) != code || !result.Contains("Hash of data verified."))
            throw new IOException("未能确认写入校验结果，请检查板卡和数据线。");
        return code;
    }
}
