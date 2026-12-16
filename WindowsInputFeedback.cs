using System;
using System.Runtime.InteropServices;

internal static class WindowsInputFeedback
{
    enum FeedbackType
    {
        TouchContactVisualization = 1,
        PenBarrelVisualization = 2,
        PenTap = 3,
        PenDoubleTap = 4,
        PenPressAndHold = 5,
        PenRightTap = 6,
        TouchTap = 7,
        TouchDoubleTap = 8,
        TouchPressAndHold = 9,
        TouchRightTap = 10,
        GesturePressAndTap = 11
    }

    static readonly FeedbackType[] InputVisuals =
        (FeedbackType[])Enum.GetValues(typeof(FeedbackType));

    [DllImport("user32.dll")]
    static extern bool SetWindowFeedbackSetting(IntPtr window, FeedbackType type, uint flags, uint size, ref int enabled);

    internal static void DisableVisuals(IntPtr window)
    {
        int disabled = 0;
        try
        {
            foreach (var feedback in InputVisuals)
                SetWindowFeedbackSetting(window, feedback, 0, sizeof(int), ref disabled);
        }
        catch (EntryPointNotFoundException)
        {
            // 旧版 Windows 没有按窗口设置触摸反馈的接口。
        }
    }
}
