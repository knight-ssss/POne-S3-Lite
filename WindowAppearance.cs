using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed partial class Mapper
{
    const int WindowCaptionHeight = 44, WindowStatusHeight = 38, ResizeBorder = 7;
    const int WindowStyle = -16, ThickFrame = 0x00040000;
    const int EnterSizeMove = 0x0231, ExitSizeMove = 0x0232;
    bool nativeWindowGlass, windowMoveInProgress;
    SoftComboBox windowTheme;

    sealed class GlassWindowLabel : Label
    {
        public GlassWindowLabel()
        {
            BackColor = Color.Transparent;
            UseMnemonic = false;
            AutoEllipsis = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool right = TextAlign == ContentAlignment.MiddleRight;
            bool center = TextAlign == ContentAlignment.MiddleCenter;
            if (SystemInformation.HighContrast)
            {
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, SystemColors.WindowText,
                    TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                    TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | (center ? TextFormatFlags.HorizontalCenter : right ? TextFormatFlags.Right : TextFormatFlags.Left));
                return;
            }
            var alignment = center ? StringAlignment.Center : right ? StringAlignment.Far : StringAlignment.Near;
            DrawGlassText(e.Graphics, Text, Font, ForeColor, ClientRectangle, alignment);
        }
    }

    const int VersionDotSpace = 12;

    SoftButton AddVersionLink(string title, EventHandler click)
    {
        var link = new SoftButton { Text = title, Tone = ButtonTone.VersionLink, UseMnemonic = false };
        link.Click += click;
        link.MouseEnter += delegate { link.Invalidate(); };
        link.MouseLeave += delegate { link.Invalidate(); };
        link.FontChanged += delegate { LayoutVersionFooter(); };
        link.TextChanged += delegate { LayoutVersionFooter(); };
        Controls.Add(link);
        return link;
    }

    static int VersionLinkWidth(SoftButton link)
    {
        return TextRenderer.MeasureText(link.Text, link.Font, Size.Empty,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + VersionDotSpace + 5;
    }

    void LayoutVersionFooter()
    {
        if (programVersionLink == null || firmwareVersionLink == null || deviceCodeLink == null) return;
        const int inset = 26, gap = 16;
        int top = ClientSize.Height - WindowStatusHeight;
        int programWidth = VersionLinkWidth(programVersionLink), firmwareWidth = VersionLinkWidth(firmwareVersionLink);
        int programX = ClientSize.Width - inset - programWidth;
        int firmwareX = programX - gap - firmwareWidth;
        int codeWidth = VersionLinkWidth(deviceCodeLink), codeX = firmwareX - gap - codeWidth;
        programVersionLink.SetBounds(programX, top, programWidth, WindowStatusHeight);
        firmwareVersionLink.SetBounds(firmwareX, top, firmwareWidth, WindowStatusHeight);
        deviceCodeLink.SetBounds(codeX, top, codeWidth, WindowStatusHeight);
        activityStatus.SetBounds(inset, top, Math.Max(0, codeX - gap - inset), WindowStatusHeight);
    }

    void LayoutCanvasStatus()
    {
        // 两侧对称留出工具的空间。只按窗口宽度和字号换行，提示更新不移动画板。
        int width = preview.ClientSize.Width;
        int margin = Math.Max(screenSizeLabel.Right + 32, AddJoystickRightOffset);
        int height = status.Font.Height + 6;
        if (width - margin * 2 >= Math.Max(420, status.Font.Height * 22) && height <= CanvasToolbarHeight)
            status.SetBounds(margin, CanvasToolbarTop, width - 2 * margin, CanvasToolbarHeight);
        else
            status.SetBounds(PreviewSideInset / 2, CanvasToolbarTop + CanvasToolbarHeight,
                Math.Max(0, width - PreviewSideInset), height);
        UpdateStatusTip();
    }

    void UpdateStatusTip()
    {
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        bool clipped = status.Text.IndexOf('\n') >= 0 ||
            TextRenderer.MeasureText(status.Text, status.Font, Size.Empty, flags).Width > status.Width;
        if (clipped || !string.IsNullOrEmpty(statusTip.GetToolTip(status)))
            statusTip.SetToolTip(status, clipped ? status.Text : null);
    }

    void AddWindowCaption()
    {
        AddCaptionButton("−", "最小化", 145, ButtonTone.Neutral, delegate { WindowState = FormWindowState.Minimized; });
        var maximize = AddCaptionButton("□", "最大化", 99, ButtonTone.Neutral, delegate
        {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        });
        AddCaptionButton("×", "关闭", 53, ButtonTone.Red, delegate { Close(); });
        EventHandler update = delegate
        {
            bool maximized = WindowState == FormWindowState.Maximized;
            maximize.Text = maximized ? "❐" : "□";
            maximize.AccessibleName = maximized ? "还原" : "最大化";
        };
        Resize += update;
        update(this, EventArgs.Empty);

        var themeLabel = new GlassWindowLabel { Text = "主题", ForeColor = SecondaryInk,
            Font = toolbarFont, TextAlign = ContentAlignment.MiddleRight, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        windowTheme = new SoftComboBox { Font = toolbarFont, AccessibleName = "主题",
            Bounds = new Rectangle(ClientSize.Width - 304, 4, 146, 36), Anchor = AnchorStyles.Top | AnchorStyles.Right };
        windowTheme.Items.AddRange(new[] { "磨砂玻璃", "经典浅色", "黑夜模式" });
        windowTheme.SelectedIndex = (int)selectedWindowTheme;
        windowTheme.SelectedIndexChanged += delegate
        {
            if (windowTheme.SelectedIndex < 0 || selectedWindowTheme == (WindowTheme)windowTheme.SelectedIndex) return;
            ApplyWindowTheme((WindowTheme)windowTheme.SelectedIndex);
            SaveWindowTheme();
        };
        Action sizeThemeControls = delegate
        {
            const int actionsWidth = 158, gap = 6;
            SizeToolbarControl(windowTheme, 146);
            SizeToolbarControl(themeLabel, 40);
            int height = Math.Max(36, Math.Min(WindowCaptionHeight - 4, windowTheme.Font.Height + 10));
            int top = (WindowCaptionHeight - height) / 2;
            windowTheme.SetBounds(ClientSize.Width - actionsWidth - windowTheme.Width, top, windowTheme.Width, height);
            themeLabel.SetBounds(windowTheme.Left - gap - themeLabel.Width, top, themeLabel.Width, height);
        };
        windowTheme.FontChanged += delegate { sizeThemeControls(); };
        themeLabel.FontChanged += delegate { sizeThemeControls(); };
        sizeThemeControls();
        Controls.Add(themeLabel);
        Controls.Add(windowTheme);
    }

    static string WindowThemePath(string profile) { return Path.Combine(Path.GetDirectoryName(profile), "window-theme.txt"); }

    static WindowTheme ReadWindowTheme(string profile)
    {
        try
        {
            string path = WindowThemePath(profile);
            if (File.Exists(path))
            {
                string stored = File.ReadAllText(path).Trim();
                if (stored == "dark") return WindowTheme.Dark;
                if (stored == "classic") return WindowTheme.Classic;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return WindowTheme.Glass;
    }

    void ApplyWindowTheme(WindowTheme theme)
    {
        ThemePalette previous = Palette;
        selectedWindowTheme = theme;
        if (previous != Palette) ApplyControlPalette(this, previous, Palette);
        windowTheme.SelectedIndex = (int)theme;
        RefreshWindowGlass();
    }

    void SaveWindowTheme()
    {
        if (activeProfilePath == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(activeProfilePath));
            File.WriteAllText(WindowThemePath(activeProfilePath), DarkMode ? "dark" :
                selectedWindowTheme == WindowTheme.Classic ? "classic" : "glass");
        }
        catch (IOException) { status.Text = "主题设置无法保存。"; }
        catch (UnauthorizedAccessException) { status.Text = "主题设置目录无法写入。"; }
    }

    SoftButton AddCaptionButton(string glyph, string name, int rightOffset, ButtonTone tone, EventHandler click)
    {
        var button = new SoftButton { Text = glyph, AccessibleName = name, Tone = tone, Font = toolbarFont, TabStop = false,
            Bounds = new Rectangle(ClientSize.Width - rightOffset, 8, 40, 29), Anchor = AnchorStyles.Top | AnchorStyles.Right };
        button.Click += click;
        Controls.Add(button);
        return button;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (var separator = new Pen(Color.FromArgb(110, BorderColor)))
        {
            if (e.ClipRectangle.Top < WindowCaptionHeight)
            {
                DrawGlassText(e.Graphics, Text, toolbarFont, Ink, new Rectangle(26, 0, 140, WindowCaptionHeight));
                e.Graphics.DrawLine(separator, 26, WindowCaptionHeight - 1, ClientSize.Width - 26, WindowCaptionHeight - 1);
            }
            int statusTop = ClientSize.Height - WindowStatusHeight;
            if (e.ClipRectangle.Bottom > statusTop)
                e.Graphics.DrawLine(separator, 26, statusTop, ClientSize.Width - 26, statusTop);
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int SystemMenu = 0x00080000, MinimizeBoxStyle = 0x00020000, MaximizeBoxStyle = 0x00010000;
            var parameters = base.CreateParams;
            parameters.Style |= SystemMenu | MinimizeBoxStyle | MaximizeBoxStyle;
            return parameters;
        }
    }

    void EnableNativeWindowSizing()
    {
        const uint ResizeFrameOnly = 0x0037;
        // 由 Windows 处理窗口缩放手势时，WinForms 仍按无边框窗口计算客户区尺寸。
        SetWindowStyle(Handle, WindowStyle, GetWindowStyle(Handle, WindowStyle) | ThickFrame);
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, ResizeFrameOnly);
    }

    bool HandleWindowFrame(ref Message message)
    {
        const int GetMinMaxInfo = 0x0024, CalcClientSize = 0x0083, HitTest = 0x0084, StyleChanging = 0x007C;
        const int PaintWindowFrame = 0x0085, ActivateWindowFrame = 0x0086;
        if (message.Msg == PaintWindowFrame && WindowState != FormWindowState.Minimized)
        {
            message.Result = IntPtr.Zero;
            return true;
        }
        if (message.Msg == ActivateWindowFrame && WindowState != FormWindowState.Minimized)
        {
            // 保留系统的窗口激活和尺寸调整，由自绘窗口负责绘制边框。
            message.LParam = new IntPtr(-1);
            base.WndProc(ref message);
            return true;
        }
        if (message.Msg == GetMinMaxInfo && message.LParam != IntPtr.Zero)
        {
            base.WndProc(ref message);
            var screen = Screen.FromHandle(message.HWnd);
            var work = screen.WorkingArea;
            var limits = (WindowMinMaxInfo)Marshal.PtrToStructure(message.LParam, typeof(WindowMinMaxInfo));
            limits.MaxPosition = new Point(work.Left - screen.Bounds.Left, work.Top - screen.Bounds.Top);
            limits.MaxSize = new Point(work.Width, work.Height);
            Marshal.StructureToPtr(limits, message.LParam, false);
            return true;
        }
        if (message.Msg == StyleChanging && message.WParam.ToInt32() == WindowStyle && message.LParam != IntPtr.Zero)
        {
            int nextStyle = Marshal.ReadInt32(message.LParam, sizeof(int));
            Marshal.WriteInt32(message.LParam, sizeof(int), nextStyle | ThickFrame);
            return false;
        }
        if (message.Msg == CalcClientSize)
        {
            if (IsZoomed(message.HWnd) && message.LParam != IntPtr.Zero)
            {
                var bounds = (WindowRect)Marshal.PtrToStructure(message.LParam, typeof(WindowRect));
                var proposed = Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
                var visible = Rectangle.Intersect(proposed, Screen.FromRectangle(proposed).WorkingArea);
                bounds = new WindowRect { Left = visible.Left, Top = visible.Top, Right = visible.Right, Bottom = visible.Bottom };
                Marshal.StructureToPtr(bounds, message.LParam, false);
            }
            message.Result = IntPtr.Zero;
            return true;
        }
        if (message.Msg != HitTest) return false;

        var point = PointToClient(ScreenPoint(message.LParam));
        int hit = point.Y < WindowCaptionHeight ? 2 : 1;
        if (WindowState == FormWindowState.Normal)
        {
            bool left = point.X < ResizeBorder, right = point.X >= ClientSize.Width - ResizeBorder;
            if (point.Y < ResizeBorder) hit = left ? 13 : right ? 14 : 12;
            else if (point.Y >= ClientSize.Height - ResizeBorder) hit = left ? 16 : right ? 17 : 15;
            else if (left) hit = 10;
            else if (right) hit = 11;
        }
        message.Result = new IntPtr(hit);
        return true;
    }

    static Point ScreenPoint(IntPtr position)
    {
        long packed = position.ToInt64();
        return new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
    }

    void RefreshWindowGlass()
    {
        if (!IsHandleCreated) return;
        nativeWindowGlass = DesktopGlass.Apply(Handle, selectedWindowTheme == WindowTheme.Glass);
        if (nativeWindowGlass || SystemInformation.HighContrast) ReleaseWindowMaterial();
        Invalidate(true);
    }

    void SetWindowMoveInProgress(bool moving)
    {
        if (windowMoveInProgress == moving) return;
        windowMoveInProgress = moving;
        if (!moving) UpdateCanvasWindowMinimum();
    }

    static class DesktopGlass
    {
        const int SystemBackdrop = 38, DesktopAcrylic = 3, NoBackdrop = 1;
        const int AccentPolicyAttribute = 19, BlurBehind = 3;

        public static bool Apply(IntPtr window, bool requested)
        {
            bool transparent = requested && !SystemInformation.HighContrast && !Equals(0, Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1));
            if (Environment.OSVersion.Version.Build >= 22621)
            {
                int material = transparent ? DesktopAcrylic : NoBackdrop;
                var margins = transparent ? new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 } : new Margins();
                bool configured = DwmSetWindowAttribute(window, SystemBackdrop, ref material, sizeof(int)) == 0 &&
                    DwmExtendFrameIntoClientArea(window, ref margins) == 0;
                if (configured && transparent) return true;
            }
            if (Environment.OSVersion.Version.Build < 17134) return false;
            if (!transparent)
            {
                SetLegacyAccent(window, 0);
                return false;
            }
            // 旧版 Windows 在静止和拖动时统一使用轻量模糊，避免松手后材质变实。
            return SetLegacyAccent(window, BlurBehind);
        }

        static bool SetLegacyAccent(IntPtr window, int state)
        {
            var policy = new AccentPolicy { State = state, Flags = 2, Color = 0x90F9F3EC };
            int size = Marshal.SizeOf(typeof(AccentPolicy));
            IntPtr data = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, data, false);
                var attribute = new CompositionAttribute { Id = AccentPolicyAttribute, Data = data, Size = new IntPtr(size) };
                return SetWindowCompositionAttribute(window, ref attribute);
            }
            catch (EntryPointNotFoundException) { return false; }
            finally { Marshal.FreeHGlobal(data); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Margins { public int Left, Right, Top, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct AccentPolicy { public int State, Flags; public uint Color; public int Animation; }

        [StructLayout(LayoutKind.Sequential)]
        struct CompositionAttribute { public int Id; public IntPtr Data, Size; }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        [DllImport("dwmapi.dll")]
        static extern int DwmExtendFrameIntoClientArea(IntPtr window, ref Margins margins);

        [DllImport("user32.dll")]
        static extern bool SetWindowCompositionAttribute(IntPtr window, ref CompositionAttribute value);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WindowRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct WindowMinMaxInfo { public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }

    [DllImport("user32.dll")]
    static extern bool IsZoomed(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowStyle(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    static extern int SetWindowStyle(IntPtr window, int index, int value);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
