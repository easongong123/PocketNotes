using System;
using System.Drawing;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed class WorkspaceSplit : SplitContainer
    {
        private Appearance theme = Appearance.All[0];
        private readonly Timer dragTimer = new Timer { Interval = 16 };
        private bool dragging, adjusting, hovered;
        private int dragStart, startDistance, targetDistance;

        internal event Action<bool> AdjustingChanged;
        internal event Action DividerDragCompleted;

        internal WorkspaceSplit()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            SplitterWidth = 11;
            dragTimer.Tick += delegate {
                dragTimer.Stop();
                ApplyPendingDistance();
            };
        }

        internal void ApplyTheme(Appearance value)
        {
            theme = value;
            Invalidate(SplitterRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var gutter = SplitterRectangle;
            if (!gutter.IntersectsWith(e.ClipRectangle)) return;
            // Keep the full hit area opaque so the color-keyed window receives mouse input.
            using (var fill = new SolidBrush(theme.Background))
                e.Graphics.FillRectangle(fill, gutter);
            Color line = dragging || hovered || (Focused && ShowFocusCues)
                ? theme.Focus : Appearance.Mix(theme.Background, theme.Ink, .20);
            int x = gutter.Left + gutter.Width / 2;
            int inset = Math.Min(6, gutter.Height / 2);
            using (var pen = new Pen(line))
                e.Graphics.DrawLine(pen, x, gutter.Top + inset, x, gutter.Bottom - inset - 1);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !SplitterRectangle.Contains(e.Location))
            {
                base.OnMouseDown(e);
                return;
            }
            Focus();
            dragging = true;
            dragStart = e.X;
            startDistance = targetDistance = SplitterDistance;
            Capture = true;
            Invalidate(SplitterRectangle);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
            {
                QueueDistance(e.X);
                return;
            }
            SetHovered(SplitterRectangle.Contains(e.Location));
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging || e.Button != MouseButtons.Left)
            {
                base.OnMouseUp(e);
                return;
            }
            QueueDistance(e.X);
            FinishDrag(true);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            SetHovered(false);
            base.OnMouseLeave(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (dragging && !Capture)
                FinishDrag(true);
            base.OnMouseCaptureChanged(e);
        }

        private void QueueDistance(int x)
        {
            int max = ClientSize.Width - SplitterWidth - Panel2MinSize;
            if (max < Panel1MinSize) return;
            targetDistance = Math.Max(Panel1MinSize, Math.Min(max, startDistance + x - dragStart));
            if (targetDistance != SplitterDistance && !dragTimer.Enabled) dragTimer.Start();
        }

        private void ApplyPendingDistance()
        {
            if (!dragging || IsDisposed || Disposing || !Visible) return;
            int max = ClientSize.Width - SplitterWidth - Panel2MinSize;
            if (max < Panel1MinSize) return;
            int next = Math.Max(Panel1MinSize, Math.Min(max, targetDistance));
            if (next == SplitterDistance) return;
            if (!adjusting)
            {
                adjusting = true;
                if (AdjustingChanged != null) AdjustingChanged(true);
            }
            var old = SplitterRectangle;
            SplitterDistance = next;
            Invalidate(Rectangle.Union(old, SplitterRectangle), true);
        }

        internal void FinishDrag(bool apply)
        {
            if (!dragging) return;
            try
            {
                if (apply) ApplyPendingDistance();
            }
            finally
            {
                dragging = false;
                dragTimer.Stop();
                Capture = false;
                Invalidate(SplitterRectangle);
                if (adjusting)
                {
                    adjusting = false;
                    if (AdjustingChanged != null) AdjustingChanged(false);
                }
            }
            if (apply && SplitterDistance != startDistance && DividerDragCompleted != null) DividerDragCompleted();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                FinishDrag(false);
                dragTimer.Dispose();
            }
            base.Dispose(disposing);
        }

        private void SetHovered(bool value)
        {
            if (hovered == value) return;
            hovered = value;
            Invalidate(SplitterRectangle);
        }
    }
}
