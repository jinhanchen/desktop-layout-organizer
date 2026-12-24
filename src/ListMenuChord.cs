using System.Drawing;
using System.Windows.Forms;

internal sealed class ListMenuChord
{
    private Rectangle clickArea;
    private bool releasedWithRight;

    internal void Cancel()
    {
        clickArea = Rectangle.Empty;
        releasedWithRight = false;
    }

    internal bool TryGetMenu(ref Message message, Rectangle client, out Point location)
    {
        location = Point.Empty;
        // SysListView32 can consume WM_RBUTTONDOWN in its left-button drag
        // loop without sending NM_RCLICK. Either release can prove overlap.
        if (message.Msg == 0x0201) // WM_LBUTTONDOWN
        {
            var start = new Point(unchecked((int)message.LParam.ToInt64()));
            var size = SystemInformation.DragSize;
            clickArea = Rectangle.Intersect(client, new Rectangle(
                start.X - size.Width / 2, start.Y - size.Height / 2, size.Width, size.Height));
            releasedWithRight = false;
            return false;
        }
        if (clickArea.IsEmpty) return false;
        switch (message.Msg)
        {
            case 0x0200: // WM_MOUSEMOVE
            case 0x0202: // WM_LBUTTONUP
            case 0x0205: // WM_RBUTTONUP
                var point = new Point(unchecked((int)message.LParam.ToInt64()));
                int buttons = (int)message.WParam.ToInt64() & 3; // MK_LBUTTON | MK_RBUTTON
                if (!clickArea.Contains(point)) Cancel();
                else if (message.Msg == 0x0205)
                {
                    bool overlap = releasedWithRight || (buttons & 1) != 0;
                    Cancel();
                    location = point;
                    return overlap;
                }
                else if (buttons == 0) Cancel();
                else if (message.Msg == 0x0202) releasedWithRight = (buttons & 2) != 0;
                break;
            case 0x0204: // A delivered right press follows the normal NM_RCLICK route.
            case 0x0206:
            case 0x0203:
            case 0x0010: // WM_CLOSE
            case 0x007b:
            case 0x001f: // WM_CANCELMODE
            case 0x0008: // WM_KILLFOCUS
                Cancel();
                break;
        }
        return false;
    }
}
