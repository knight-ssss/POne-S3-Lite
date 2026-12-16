using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class Mapper
{
    [StructLayout(LayoutKind.Sequential)]
    struct CursorBounds
    {
        public int Left, Top, Right, Bottom;

        public CursorBounds(Point anchor)
        {
            Left = anchor.X;
            Top = anchor.Y;
            Right = Left + 1;
            Bottom = Top + 1;
        }

        public bool SameAs(CursorBounds other)
        {
            return Left == other.Left && Top == other.Top && Right == other.Right && Bottom == other.Bottom;
        }
    }

    [DllImport("user32.dll")]
    static extern bool GetClipCursor(out CursorBounds bounds);

    [DllImport("user32.dll")]
    static extern bool ClipCursor(ref CursorBounds bounds);

    bool cursorCaptured;
    Point originalCursor;
    CursorBounds originalClip, mappingClip;
    long checkCursorAt;

    void CaptureMappingCursor()
    {
        if (cursorCaptured)
        {
            KeepMappingCursorLocked();
            return;
        }
        if (!GetClipCursor(out originalClip)) throw new IOException("Windows 无法读取当前鼠标限制。");
        originalCursor = Cursor.Position;
        var display = PreviewBounds();
        var anchor = ActiveForm == this
            ? preview.PointToScreen(new Point(display.Left + display.Width / 2, display.Top + display.Height / 2))
            : originalCursor;
        mappingClip = new CursorBounds(anchor);
        try { SetMappingClip(); }
        catch
        {
            ClipCursor(ref originalClip);
            throw;
        }
        Cursor.Hide();
        cursorCaptured = true;
        checkCursorAt = clock.ElapsedMilliseconds + 80;
    }

    void SetMappingClip()
    {
        CursorBounds actual;
        if (!ClipCursor(ref mappingClip) || !GetClipCursor(out actual) || !actual.SameAs(mappingClip))
            throw new IOException("Windows 未能锁住鼠标。");
    }

    void KeepMappingCursorLocked()
    {
        CursorBounds actual;
        if (!GetClipCursor(out actual) || !actual.SameAs(mappingClip)) SetMappingClip();
    }

    void CheckMappingCursor(long now)
    {
        if (!cursorCaptured || now < checkCursorAt || WindowsKeys.GetForegroundWindow() != Handle) return;
        checkCursorAt = now + 80;
        KeepMappingCursorLocked();
    }

    void RestoreIdleCursor()
    {
        if (!viewLocked && !pointerActive && itemSelectionCount == 0) ReleaseMappingCursor();
    }

    void ReleaseMappingCursor()
    {
        if (!cursorCaptured) return;
        cursorCaptured = false;
        CursorBounds current;
        try
        {
            if (GetClipCursor(out current) && current.SameAs(mappingClip) && ClipCursor(ref originalClip))
                Cursor.Position = originalCursor;
        }
        finally { Cursor.Show(); }
    }
}
