using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

internal sealed partial class Mapper
{
    const int DeviceNodesChanged = 7;
    readonly BackgroundWorker captureProbe = new BackgroundWorker();
    readonly Dictionary<string, CaptureCard> captureCards =
        new Dictionary<string, CaptureCard>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> promptedCaptureCards = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    long nextCaptureScan = long.MaxValue;
    bool capturePromptOpen;

    void InitializeCaptureCardMonitor()
    {
        captureProbe.DoWork += delegate(object sender, DoWorkEventArgs e) { e.Result = CaptureCard.Scan(); };
        captureProbe.RunWorkerCompleted += delegate(object sender, RunWorkerCompletedEventArgs e)
        {
            if (IsDisposed || boardMonitorClosing || e.Error != null) return;
            captureCards.Clear();
            foreach (CaptureCard card in (List<CaptureCard>)e.Result)
                captureCards[card.Path] = card;
            promptedCaptureCards.IntersectWith(captureCards.Keys);
        };
        Shown += delegate { ScheduleCaptureScan(); };
        boardMonitor.Tick += delegate { CheckCaptureCards(); };
    }

    void ScheduleCaptureScan()
    {
        nextCaptureScan = clock.ElapsedMilliseconds + 500;
    }

    void CheckCaptureCards()
    {
        if (boardMonitorClosing || captureProbe.IsBusy) return;
        if (nextCaptureScan != long.MaxValue)
        {
            if (clock.ElapsedMilliseconds >= nextCaptureScan)
            {
                nextCaptureScan = long.MaxValue;
                captureProbe.RunWorkerAsync();
            }
            return;
        }
        if (capturePromptOpen || ActiveForm != this || !Enabled || viewLocked || pointerActive) return;

        CaptureCard pending = null;
        foreach (CaptureCard card in captureCards.Values)
        {
            if (promptedCaptureCards.Contains(card.Path)) continue;
            pending = card;
            break;
        }
        if (pending == null) return;

        promptedCaptureCards.Add(pending.Path);
        capturePromptOpen = true;
        try
        {
            if (ConfirmCaptureCard(pending) && captureCards.ContainsKey(pending.Path))
                ShowScreenSizeDialog(pasteDetectedReport: true);
        }
        finally { capturePromptOpen = false; }
    }

    bool ConfirmCaptureCard(CaptureCard card)
    {
        using (var dialog = new RoundedDialog("检测到采集卡", Font, new Size(475, 161), spacious: true))
        {
            var paste = new SoftButton { Text = "粘贴检测结果", DialogResult = DialogResult.Yes,
                Bounds = new Rectangle(181, 103, 142, 39), Radius = 11 };
            var later = new SoftButton { Text = "稍后", DialogResult = DialogResult.Cancel,
                Bounds = new Rectangle(337, 103, 110, 39), Radius = 11 };
            dialog.Body.Controls.AddRange(new Control[] {
                new Label { Text = card.Name, Bounds = new Rectangle(28, 12, 419, 27),
                    AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft },
                new Label { Text = "请在安卓设备上打开 POne屏幕检测 App，将检测结果复制到电脑剪贴板。",
                    Bounds = new Rectangle(28, 45, 419, 45), ForeColor = SecondaryInk },
                paste, later
            });
            dialog.CancelButton = later;
            dialog.ActiveControl = later;
            StyleDialog(dialog, paste);
            return dialog.ShowDialog(this) == DialogResult.Yes;
        }
    }
}
