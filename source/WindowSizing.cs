using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PocketNotes
{
    [Flags]
    internal enum ResizeEdges
    {
        None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8
    }

    internal static class WindowSizing
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Frame
        {
            public int Left, Top, Right, Bottom;
        }

        internal static ResizeEdges HitTest(Rectangle bounds, Point point, int border)
        {
            if (!bounds.Contains(point)) return ResizeEdges.None;
            ResizeEdges edges = ResizeEdges.None;
            if (point.X - bounds.Left < border) edges |= ResizeEdges.Left;
            else if (bounds.Right - point.X <= border) edges |= ResizeEdges.Right;
            if (point.Y - bounds.Top < border) edges |= ResizeEdges.Top;
            else if (bounds.Bottom - point.Y <= border) edges |= ResizeEdges.Bottom;
            return edges;
        }

        internal static Cursor CursorFor(ResizeEdges edges)
        {
            switch (edges)
            {
                case ResizeEdges.Left:
                case ResizeEdges.Right: return Cursors.SizeWE;
                case ResizeEdges.Top:
                case ResizeEdges.Bottom: return Cursors.SizeNS;
                case ResizeEdges.Top | ResizeEdges.Right:
                case ResizeEdges.Bottom | ResizeEdges.Left: return Cursors.SizeNESW;
                default: return Cursors.SizeNWSE;
            }
        }

        internal static Rectangle Resize(Rectangle start, Point delta, ResizeEdges edges, Size minimum)
        {
            int left = start.Left, right = start.Right, top = start.Top, bottom = start.Bottom;
            if ((edges & ResizeEdges.Left) != 0) left = Math.Min(left + delta.X, right - minimum.Width);
            if ((edges & ResizeEdges.Right) != 0) right = Math.Max(right + delta.X, left + minimum.Width);
            if ((edges & ResizeEdges.Top) != 0) top = Math.Min(top + delta.Y, bottom - minimum.Height);
            if ((edges & ResizeEdges.Bottom) != 0) bottom = Math.Max(bottom + delta.Y, top + minimum.Height);
            return Rectangle.FromLTRB(left, top, right, bottom);
        }

        // Use the initial content size as the minimum for compact tool windows.
        internal static void FitContent(Form form, Control content)
        {
            form.AutoScroll = true;
            form.PerformLayout();
            form.ClientSize = content.GetPreferredSize(Size.Empty) + form.Padding.Size;
            Size natural = form.Size;
            Rectangle work = Screen.FromControl(form).WorkingArea;
            form.MinimumSize = new Size(Math.Min(natural.Width, work.Width), Math.Min(natural.Height, work.Height));
            form.Size = form.MinimumSize;
        }

        // Recording and stitching controls must stay out of the region being captured.
        internal static bool KeepOutsideCapture(ref Message message, Rectangle current, Rectangle region)
        {
            const int sizing = 0x0214, moving = 0x0216;
            if ((message.Msg != sizing && message.Msg != moving) || message.LParam == IntPtr.Zero) return false;
            var next = (Frame)Marshal.PtrToStructure(message.LParam, typeof(Frame));
            if (!Rectangle.FromLTRB(next.Left, next.Top, next.Right, next.Bottom).IntersectsWith(region)) return false;
            Marshal.StructureToPtr(new Frame { Left = current.Left, Top = current.Top, Right = current.Right, Bottom = current.Bottom },
                message.LParam, false);
            message.Result = new IntPtr(1);
            return true;
        }
    }
}
