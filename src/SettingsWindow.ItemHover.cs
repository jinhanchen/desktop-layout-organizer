using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed partial class SettingsWindow
{
    private sealed partial class LaunchListView
    {
        private readonly ItemHover hoverFade;
        private ListViewItem hovered;
        private Rectangle hoverBounds;
        private Point pointerOnScreen;
        private bool pointerInside;

        private void InvalidateHover()
        {
            if (!IsDisposed && IsHandleCreated && Visible && !hoverBounds.IsEmpty) Invalidate(hoverBounds);
        }

        // Query the same native hit target that receives the click. Empty grid space stays neutral.
        internal void RefreshHover()
        {
            ListViewItem row = null;
            if (pointerInside && Visible && IsHandleCreated)
            {
                var point = PointToClient(pointerOnScreen);
                if (ClientRectangle.Contains(point)) row = GetItemAt(point.X, point.Y);
            }
            var bounds = row == null ? Rectangle.Empty : HighlightBounds(row);
            if (row == hovered && bounds == hoverBounds) return;
            InvalidateHover();
            // Scrolling can copy the previous decoration along with the native item.
            if (hovered != null && hovered.ListView == this && IsHandleCreated)
                Invalidate(HighlightBounds(hovered));
            if (row != hovered) hoverFade.Change(row != null);
            hovered = row;
            hoverBounds = bounds;
            InvalidateHover();
        }

        private Rectangle HighlightBounds(ListViewItem row)
        {
            if (View == View.Details)
            {
                var line = row.Bounds;
                return new Rectangle(1, line.Top, Math.Max(0, ClientSize.Width - 2), line.Height);
            }
            var icon = row.GetBounds(ItemBoundsPortion.Icon);
            // Native labels retain their full wrapping width and can expand on focus.
            // Anchor the decoration to the cell pitch so it stays still as labels change.
            const int getItemSpacing = 0x1033;
            int pitch = unchecked((int)SendListMessage(Handle, getItemSpacing, IntPtr.Zero, IntPtr.Zero).ToInt64());
            int columnWidth = pitch & 0xffff;
            int rowHeight = (pitch >> 16) & 0xffff;
            int inset = Math.Max(1, Font.Height / 7);
            int contentHeight = icon.Height + 2 * Font.Height + 3 * inset;
            int side = Math.Min(contentHeight, Math.Min(columnWidth, rowHeight) - 2 * inset);
            if (side <= 0) return Rectangle.Empty;
            return new Rectangle(icon.Left + (icon.Width - side) / 2, icon.Top, side, side);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            pointerOnScreen = PointToScreen(e.Location);
            pointerInside = e.Button == MouseButtons.None;
            RefreshHover();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            pointerInside = false;
            RefreshHover();
            base.OnMouseLeave(e);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (pointerInside) RefreshHover();
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (pointerInside) RefreshHover();
        }

        protected override void OnSelectedIndexChanged(EventArgs e)
        {
            base.OnSelectedIndexChanged(e);
            if (pointerInside) RefreshHover();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible && hoverFade != null) ClearHover();
        }

        internal void ClearHover()
        {
            pointerInside = false;
            RefreshHover();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            pointerInside = false;
            hovered = null;
            hoverBounds = Rectangle.Empty;
            if (hoverFade != null) hoverFade.Change(false);
            base.OnHandleDestroyed(e);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NotifyHeader
        {
            public IntPtr Window, Id;
            public int Code;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CustomDraw
        {
            public NotifyHeader Header;
            public int Stage;
            public IntPtr Dc;
        }

        private void PaintHoverNotification(ref Message message)
        {
            base.WndProc(ref message);
            if (!pointerInside) return;
            var draw = (CustomDraw)Marshal.PtrToStructure(message.LParam, typeof(CustomDraw));
            const int prePaint = 1, postPaint = 2, notifyPostPaint = 0x10;
            if (draw.Stage == prePaint)
                message.Result = new IntPtr(message.Result.ToInt64() | notifyPostPaint);
            else if (draw.Stage == postPaint && draw.Dc != IntPtr.Zero)
            {
                RefreshHover();
                if (hovered != null && !hoverBounds.IsEmpty)
                    using (var g = Graphics.FromHdc(draw.Dc))
                        ItemHover.Paint(g, hoverBounds, SurfaceScale(this, g), hoverFade.Strength, false, hovered.Selected);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && hoverFade != null) hoverFade.Dispose();
            base.Dispose(disposing);
        }
    }
}
