using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;

internal sealed class CaptureCard
{
    public readonly string Path, Name;

    CaptureCard(string path, string name)
    {
        Path = path;
        Name = name;
    }

    static readonly Guid VideoInputCategory = new Guid("860BB310-5D01-11D0-BD3B-00A0C911CE86");

    // Windows 将采集卡和摄像头归到同一视频输入类别。
    static bool IsCaptureCard(string path, string name)
    {
        if (path.IndexOf("usb#vid_048d&pid_8001&", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return Regex.IsMatch(name, @"HDMI|\bCapture\b|Cam Link|Live Gamer|Magewell|DeckLink|采集", RegexOptions.IgnoreCase) &&
               !Regex.IsMatch(name, @"virtual|webcam|screen capture|虚拟", RegexOptions.IgnoreCase);
    }

    public static List<CaptureCard> Scan()
    {
        object enumerator = null;
        IEnumMoniker devices = null;
        var cards = new List<CaptureCard>();
        try
        {
            enumerator = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("62BE5D10-60EB-11D0-BD3B-00A0C911CE86")));
            var category = VideoInputCategory;
            int hr = ((ICreateDevEnum)enumerator).CreateClassEnumerator(ref category, out devices, 0);
            Marshal.ThrowExceptionForHR(hr);
            if (hr != 0) return cards;
            var item = new IMoniker[1];
            while (devices.Next(1, item, IntPtr.Zero) == 0)
            {
                try
                {
                    string path, name;
                    if (!TryReadIdentity(item[0], out path, out name) || !IsCaptureCard(path, name)) continue;
                    cards.Add(new CaptureCard(path, name));
                }
                catch (COMException) { }
                finally { Release(item[0]); item[0] = null; }
            }
            return cards;
        }
        finally
        {
            Release(devices);
            Release(enumerator);
        }
    }

    static bool TryReadIdentity(IMoniker moniker, out string path, out string name)
    {
        path = name = null;
        object storage = null;
        try
        {
            Guid id = typeof(IPropertyBag).GUID;
            moniker.BindToStorage(null, null, ref id, out storage);
            var bag = (IPropertyBag)storage;
            object friendlyName, devicePath;
            if (bag.Read("FriendlyName", out friendlyName, IntPtr.Zero) != 0 ||
                bag.Read("DevicePath", out devicePath, IntPtr.Zero) != 0) return false;
            path = devicePath as string;
            name = friendlyName as string;
            return !string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(name);
        }
        finally { Release(storage); }
    }

    static void Release(object value)
    {
        if (value != null) Marshal.ReleaseComObject(value);
    }

    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICreateDevEnum
    {
        [PreserveSig] int CreateClassEnumerator(ref Guid category, out IEnumMoniker enumerator, int flags);
    }

    [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyBag
    {
        [PreserveSig] int Read([MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.Struct)] out object value, IntPtr errorLog);
    }
}
