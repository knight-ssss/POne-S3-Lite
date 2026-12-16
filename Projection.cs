using System;
using System.Drawing;

internal sealed partial class Mapper
{
    // 保持设备画面的宽高比例，将其放入 HDMI 画面。
    static Rectangle MirrorContent(Size device, Size output)
    {
        if (Math.Min(device.Width, device.Height) < 2 || Math.Min(output.Width, output.Height) < 2)
            return Rectangle.Empty;
        int w = (int)Math.Max(2L, Math.Min(output.Width, (long)output.Height * device.Width / device.Height));
        int h = (int)Math.Max(2L, Math.Min(output.Height, (long)output.Width * device.Height / device.Width));
        return new Rectangle((output.Width - w) / 2, (output.Height - h) / 2, w, h);
    }

    struct ScreenCrop
    {
        // 保存被裁去部分的比例，使默认变换保持原坐标。
        readonly double trimX, trimY, offsetX, offsetY;
        public double ScaleX { get { return 1 - trimX; } }
        public double ScaleY { get { return 1 - trimY; } }

        ScreenCrop(Rectangle content, Size output)
        {
            // HID 坐标覆盖第一个到最后一个像素的中心。
            trimX = (output.Width - content.Width) / (double)(output.Width - 1);
            trimY = (output.Height - content.Height) / (double)(output.Height - 1);
            offsetX = 32767.0 * content.Left / (output.Width - 1);
            offsetY = 32767.0 * content.Top / (output.Height - 1);
        }

        public static ScreenCrop ForMirror(Size device, Size output)
        {
            var content = MirrorContent(device, output);
            return content.IsEmpty ? default(ScreenCrop) : new ScreenCrop(content, output);
        }

        public Point ToPhysical(Point point)
        {
            return new Point((int)Math.Round(offsetX + point.X * ScaleX),
                (int)Math.Round(offsetY + point.Y * ScaleY));
        }

        public Point ToWirePoint(Point point, int angle) { return RotateMapping(ToPhysical(point), angle); }
    }
}
