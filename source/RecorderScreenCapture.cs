using System;
using System.Drawing;
using System.Drawing.Imaging;

namespace PocketNotes.Recorder
{
    /// <summary>Captures one screen region into a reusable 32bpp bitmap and draws the live cursor.</summary>
    internal sealed class ScreenCapture : IDisposable
    {
        private readonly Rectangle region;
        private readonly Bitmap bitmap;
        private readonly Graphics graphics;

        internal ScreenCapture(Rectangle region)
        {
            if (region.Width < 16 || region.Height < 16) throw new ArgumentException("录制区域太小。");
            this.region = region;
            bitmap = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppRgb);
            graphics = Graphics.FromImage(bitmap);
        }

        internal Bitmap Frame { get { return bitmap; } }

        internal Bitmap Capture(bool drawCursor)
        {
            graphics.CopyFromScreen(region.Location, Point.Empty, region.Size, CopyPixelOperation.SourceCopy);
            if (drawCursor) RecorderNative.DrawCursor(graphics, region);
            return bitmap;
        }

        public void Dispose()
        {
            graphics.Dispose();
            bitmap.Dispose();
        }
    }
}
