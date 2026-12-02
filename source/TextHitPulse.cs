using System;
using System.Drawing;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed class TextHitPulse : IDisposable
    {
        private readonly Timer timer = new Timer { Interval = 190 };
        private readonly Action invalidate;
        private RectangleF region;
        private int phase = 3;

        internal TextHitPulse(Action invalidate)
        {
            this.invalidate = invalidate;
            timer.Tick += delegate {
                if (++phase == 3) timer.Stop();
                invalidate();
            };
        }

        internal RectangleF Region { get { return region; } }

        internal bool Show(RectangleF next, bool replay = false)
        {
            if (next == region && !replay) return false;
            region = next;
            timer.Stop();
            phase = !next.IsEmpty && Motion.Enabled ? 0 : 3;
            if (phase == 0) timer.Start();
            invalidate();
            return true;
        }

        internal static RectangleF OnImage(RectangleF region, RectangleF image)
        {
            return new RectangleF(image.X + region.X * image.Width, image.Y + region.Y * image.Height,
                region.Width * image.Width, region.Height * image.Height);
        }

        internal void Paint(Graphics canvas, RectangleF image)
        {
            if (region.IsEmpty) return;
            var position = OnImage(region, image);
            position.Inflate(3, 3);
            bool bright = phase == 0 || phase == 2;
            Color edge = SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(255, 215, 42);
            Color contrast = SystemInformation.HighContrast ? SystemColors.HighlightText : Color.FromArgb(185, 41, 25, 1);
            using (var fill = new SolidBrush(Color.FromArgb(bright ? 110 : 26, edge)))
            using (var outer = new Pen(contrast, bright ? 4 : 3))
            using (var inner = new Pen(edge, bright ? 2.5f : 1.5f))
            {
                canvas.FillRectangle(fill, position);
                canvas.DrawRectangle(outer, position.X, position.Y, position.Width, position.Height);
                canvas.DrawRectangle(inner, position.X, position.Y, position.Width, position.Height);
            }
        }

        public void Dispose() { timer.Dispose(); }
    }
}
