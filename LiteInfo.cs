using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Mapper
{
    const string LiteEndpoint = "https://114.215.126.153:8443/v1/lite/";
    const string LiteCertificate = "9451CB6F39DF9989964D69D181CC5002412F1BDCDEE9180D361BF1E3766EEEDE";
    readonly Timer presenceTimer = new Timer { Interval = 45000 };
    string installation;
    bool sendingPresence;

    static HttpWebRequest LiteRequest(string path)
    {
        var request = (HttpWebRequest)WebRequest.Create(LiteEndpoint + path);
        request.Proxy = null;
        request.AllowAutoRedirect = false;
        request.Timeout = request.ReadWriteTimeout = 4000;
        request.ServerCertificateValidationCallback = delegate(object sender, X509Certificate certificate,
            X509Chain chain, System.Net.Security.SslPolicyErrors errors)
        {
            if (certificate == null) return false;
            using (var x509 = new X509Certificate2(certificate))
            using (var sha = SHA256.Create())
            {
                DateTime now = DateTime.UtcNow;
                return now >= x509.NotBefore.ToUniversalTime() && now <= x509.NotAfter.ToUniversalTime() &&
                    BitConverter.ToString(sha.ComputeHash(x509.RawData)).Replace("-", "") == LiteCertificate;
            }
        };
        return request;
    }

    string LitePath(string name)
    {
        return Path.Combine(Path.GetDirectoryName(activeProfilePath), name);
    }

    string ReadLiteSetting(string name)
    {
        try
        {
            string path = LitePath(name);
            if (File.Exists(path)) return File.ReadAllText(path).Trim();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return "";
    }

    bool SaveLiteSetting(string name, string value)
    {
        try
        {
            string path = LitePath(name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            WriteSettingsFile(path, new[] { value });
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    static bool ValidGroup(string group)
    {
        return group != null && Regex.IsMatch(group, @"\A[1-9][0-9]{4,11}\z");
    }

    // 空串表示管理员已清除群号，网络失败返回 null，保留上次成功的结果。
    static string FetchGroup()
    {
        try
        {
            using (var response = (HttpWebResponse)LiteRequest("group").GetResponse())
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength < 0 ||
                    response.ContentLength > 12) return null;
                if (response.ContentLength == 0) return "";
                using (var reader = new BinaryReader(response.GetResponseStream()))
                {
                    byte[] bytes = reader.ReadBytes((int)response.ContentLength);
                    string group = Encoding.ASCII.GetString(bytes);
                    return bytes.Length == response.ContentLength && ValidGroup(group) ? group : null;
                }
            }
        }
        catch (WebException failure) { if (failure.Response != null) failure.Response.Close(); }
        catch (IOException) { }
        return null;
    }

    static void SendPresence(string id)
    {
        try
        {
            var request = LiteRequest("heartbeat");
            request.Method = "POST";
            request.ContentType = "text/plain";
            byte[] data = Encoding.ASCII.GetBytes(id);
            request.ContentLength = data.Length;
            using (var stream = request.GetRequestStream()) stream.Write(data, 0, data.Length);
            using (var response = request.GetResponse()) { }
        }
        catch (WebException failure) { if (failure.Response != null) failure.Response.Close(); }
        catch (IOException) { }
    }

    async void PresenceTick(object sender, EventArgs e)
    {
        if (!presenceTimer.Enabled || sendingPresence || installation == null) return;
        sendingPresence = true;
        string id = installation;
        try { await Task.Run(() => SendPresence(id)); }
        finally { sendingPresence = false; }
    }

    void StartPresence()
    {
        if (presenceTimer.Enabled) return;
        // 尊重旧版选择和本地配置，无法读取或保存时不启动心跳。
        if (File.Exists(LitePath("presence.txt")))
        {
            if (ReadLiteSetting("presence.txt") != "on") return;
        }
        else if (!SaveLiteSetting("presence.txt", "on")) return;

        string id = ReadLiteSetting("installation.txt");
        if (!Regex.IsMatch(id, @"\A[0-9a-f]{32}\z"))
        {
            id = Guid.NewGuid().ToString("N");
            if (!SaveLiteSetting("installation.txt", id)) return;
        }
        installation = id;
        presenceTimer.Start();
        PresenceTick(null, EventArgs.Empty);
    }

    void ShowLiteGroup()
    {
        using (var dialog = new RoundedDialog("POne 简化版", Font, new Size(464, 148)))
        {
            var title = new GlassWindowLabel { Text = "如需高级版请加企鹅群", Bounds = new Rectangle(24, 10, 416, 30),
                TextAlign = ContentAlignment.MiddleLeft };
            var number = new GlassWindowLabel { Bounds = new Rectangle(24, 44, 294, 36),
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = Accent, Text = "正在获取群号…" };
            var copy = new SoftButton { Text = "复制群号", Enabled = false, Bounds = new Rectangle(326, 44, 114, 36) };
            var enter = new SoftButton { Text = "确定", Bounds = new Rectangle(326, 94, 114, 36), DialogResult = DialogResult.OK };
            string group = "";
            dialog.Shown += async delegate
            {
                string result = await Task.Run(() => FetchGroup());
                if (dialog.IsDisposed || dialog.Disposing || !dialog.Visible) return;
                if (result != null) SaveLiteSetting("group.txt", result);
                group = result ?? ReadLiteSetting("group.txt");
                copy.Enabled = ValidGroup(group);
                number.Text = copy.Enabled ? group + (result == null ? "（上次获取）" : "") :
                    result == null ? "暂时无法获取群号" : "群号暂未设置";
            };
            copy.Click += delegate
            {
                if (!ValidGroup(group)) return;
                try { Clipboard.SetText(group); copy.Text = "已复制"; }
                catch (System.Runtime.InteropServices.ExternalException) { copy.Text = "复制失败"; }
            };
            dialog.Body.Controls.AddRange(new Control[] { title, number, copy, enter });
            dialog.AcceptButton = enter;
            StyleDialog(dialog, enter);
            dialog.ShowDialog(this);
        }
    }
}
