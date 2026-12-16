using System;
using System.Runtime.InteropServices;
using System.Threading;

internal sealed partial class Mapper
{
    sealed class DialogFrames : IDisposable
    {
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15 };

        public DialogFrames(Action frame)
        {
            // WM_TIMER 在模态消息循环中运行，排在待处理的输入和绘制消息之后。
            timer.Tick += delegate { frame(); };
        }

        public void Start() { timer.Start(); }
        public void Stop() { timer.Stop(); }
        public void Dispose() { timer.Dispose(); }

        public static void Present()
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            DwmFlush();
            if ((System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000 <
                System.Diagnostics.Stopwatch.Frequency * 4)
                Thread.Sleep(4);
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmFlush();
    }
}
