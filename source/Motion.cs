using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PocketNotes
{
    internal static class Motion
    {
        internal const int Duration = 200;
        internal static bool Enabled { get { return SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast; } }

        internal static double Ease(double value)
        {
            double progress = Math.Max(0, Math.Min(1, value));
            return progress * progress * (3 - 2 * progress);
        }

        internal static Rectangle FitImage(Size image, Rectangle slot)
        {
            double ratio = Math.Min(slot.Width / (double)image.Width, slot.Height / (double)image.Height);
            int width = Math.Max(1, (int)Math.Round(image.Width * ratio));
            int height = Math.Max(1, (int)Math.Round(image.Height * ratio));
            return new Rectangle(slot.X + (slot.Width - width) / 2, slot.Y + (slot.Height - height) / 2, width, height);
        }

        internal static void PaintThumbnail(Graphics canvas, Image image, Rectangle bounds, double hover, Color matte,
            bool resizing = false)
        {
            var state = canvas.Save();
            try
            {
                var target = ThumbnailTarget(bounds, hover);
                canvas.SmoothingMode = SmoothingMode.AntiAlias;
                canvas.InterpolationMode = resizing ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
                if (hover > 0)
                    for (int i = 3; i > 0; i--)
                    {
                        var shadow = Rectangle.Round(target);
                        shadow.Offset(0, 2);
                        shadow.Inflate(i, i);
                        BubblePaint.Draw(canvas, shadow, 3 + i, Appearance.Mix(matte, Color.Black, hover * (.15 - i * .035)), Color.Empty);
                    }
                canvas.DrawImage(image, target);
            }
            finally { canvas.Restore(state); }
        }

        internal static RectangleF ThumbnailTarget(Rectangle bounds, double hover)
        {
            float growX = (float)(bounds.Width * .01 * hover);
            float growY = (float)(bounds.Height * .01 * hover);
            return RectangleF.Inflate(bounds, growX, growY);
        }

        internal static DialogResult ShowDialog(Form dialog, IWin32Window owner = null)
        {
            using (PreparePopup(dialog))
                return owner == null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        }

        internal static IDisposable PreparePopup(Form popup)
        {
            return Enabled ? new PopupAnimation(popup) : null;
        }

        private sealed class PopupAnimation : IDisposable
        {
            private readonly Form popup;
            private readonly Timer timer = new Timer { Interval = 15 };
            private readonly Stopwatch clock = new Stopwatch();
            private readonly double opacity;
            private bool disposed;

            internal PopupAnimation(Form popup)
            {
                this.popup = popup;
                opacity = popup.Opacity;
                popup.Opacity = 0;
                popup.Shown += Start;
                popup.FormClosed += Close;
                popup.Disposed += DisposedPopup;
                timer.Tick += Tick;
            }

            private void Start(object sender, EventArgs args)
            {
                clock.Restart();
                timer.Start();
            }

            private void Tick(object sender, EventArgs args)
            {
                double time = clock.Elapsed.TotalMilliseconds / Duration;
                if (time >= 1) Dispose();
                else popup.Opacity = opacity * Ease(time);
            }

            private void Close(object sender, FormClosedEventArgs args) { Dispose(); }
            private void DisposedPopup(object sender, EventArgs args) { Dispose(); }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                timer.Dispose();
                popup.Shown -= Start;
                popup.FormClosed -= Close;
                popup.Disposed -= DisposedPopup;
                if (popup.IsDisposed || popup.Disposing) return;
                popup.Opacity = opacity;
            }
        }
    }

    internal sealed class MotionValue : IDisposable
    {
        private readonly Timer timer = new Timer { Interval = 15 };
        private readonly Stopwatch clock = new Stopwatch();
        private readonly Action changed;
        private double from, target;
        internal double Value { get; private set; }

        internal MotionValue(Action changed)
        {
            this.changed = changed;
            timer.Tick += delegate {
                double time = clock.Elapsed.TotalMilliseconds / Motion.Duration;
                Value = from + (target - from) * Motion.Ease(time);
                if (time >= 1) timer.Stop();
                changed();
            };
        }

        internal void To(double value)
        {
            if (target == value) return;
            target = value;
            if (Motion.Enabled) { from = Value; clock.Restart(); timer.Start(); }
            else { timer.Stop(); Value = value; changed(); }
        }

        internal void Reset() { timer.Stop(); Value = target = 0; }
        public void Dispose() { timer.Dispose(); }
    }
}
