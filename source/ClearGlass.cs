using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PocketNotes
{
    internal enum Glyph
    {
        None, Folder, Trash, Clipboard, Capture, More, Copy, Edit, Move, Text,
        Undo, Minimize, Maximize, Close, Resize, Confirm, Scroll, Lock, Pin, ScrollHorizontal, Video, Qr
    }

    internal static class ClearGlassPaint
    {
        internal static readonly Color Key = Color.FromArgb(3, 1, 13);

        public static bool Active(Control control)
        {
            var main = control.FindForm() as MainWindow;
            return main != null && main.PaintGlass;
        }

        // A color-keyed window only exposes fully clear or fully opaque pixels.
        // Resolve edge coverage against the theme tint, leaving untouched pixels clear.
        public static Bitmap RenderWithMatte(Size size, Color matte, Action<Graphics> draw, float dpiX = 0, float dpiY = 0)
        {
            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            try
            {
                if (dpiX > 0 && dpiY > 0) bitmap.SetResolution(dpiX, dpiY);
                using (var graphics = Graphics.FromImage(bitmap)) draw(graphics);
                var data = bitmap.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.ReadWrite, bitmap.PixelFormat);
                try
                {
                    var pixels = new int[size.Width];
                    for (int y = 0; y < size.Height; y++)
                    {
                        var row = IntPtr.Add(data.Scan0, y * data.Stride);
                        Marshal.Copy(row, pixels, 0, pixels.Length);
                        for (int x = 0; x < pixels.Length; x++)
                        {
                            uint pixel = (uint)pixels[x];
                            int alpha = (int)(pixel >> 24);
                            if (alpha == 255) continue;
                            if (alpha < 12) { pixels[x] = 0; continue; }
                            int remaining = 255 - alpha;
                            int red = (int)((pixel >> 16) & 255) + (matte.R * remaining + 127) / 255;
                            int green = (int)((pixel >> 8) & 255) + (matte.G * remaining + 127) / 255;
                            int blue = (int)(pixel & 255) + (matte.B * remaining + 127) / 255;
                            pixels[x] = unchecked((int)0xff000000) | (red << 16) | (green << 8) | blue;
                        }
                        Marshal.Copy(pixels, 0, row, pixels.Length);
                    }
                }
                finally { bitmap.UnlockBits(data); }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        public static void DrawSoftText(Graphics graphics, string text, Font font, Rectangle bounds, Color ink, Color matte)
        {
            using (var image = RenderWithMatte(bounds.Size, matte, canvas => {
                canvas.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (var brush = new SolidBrush(ink))
                using (var format = new StringFormat(StringFormat.GenericDefault) {
                    LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter,
                    FormatFlags = StringFormatFlags.NoWrap
                })
                    canvas.DrawString(text, font, brush, new Rectangle(Point.Empty, bounds.Size), format);
            }, graphics.DpiX, graphics.DpiY)) graphics.DrawImageUnscaled(image, bounds.Location);
        }
    }

    internal sealed class GlassLabel : Label
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            var main = FindForm() as MainWindow;
            if (main != null && main.PaintGlass && Width > 0 && Height > 0)
            {
                var textBounds = new Rectangle(Padding.Left, Padding.Top, Math.Max(1, Width - Padding.Horizontal),
                    Math.Max(1, Height - Padding.Vertical));
                var matte = main.GlassMatte;
                if (Parent is BubblePanel) matte = main.GlassSurface;
                using (var rendered = ClearGlassPaint.RenderWithMatte(ClientSize, matte, delegate(Graphics canvas) {
                    canvas.SetClip(textBounds);
                    canvas.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    using (var brush = new SolidBrush(ForeColor))
                    using (var format = new StringFormat(StringFormat.GenericDefault) {
                        Alignment = StringAlignment.Near,
                        LineAlignment = TextAlign == ContentAlignment.MiddleLeft ? StringAlignment.Center : StringAlignment.Near,
                        Trimming = AutoEllipsis ? StringTrimming.EllipsisCharacter : StringTrimming.None,
                        FormatFlags = AutoEllipsis || AutoSize ? StringFormatFlags.NoWrap : 0
                    })
                        canvas.DrawString(Text, Font, brush, textBounds, format);
                })) e.Graphics.DrawImageUnscaled(rendered, Point.Empty);
                return;
            }
            base.OnPaint(e);
        }
    }

    internal static class IconGlyph
    {
        public static void Draw(Graphics graphics, Glyph glyph, Rectangle bounds, Color color)
        {
            if (glyph == Glyph.None) return;
            var state = graphics.Save();
            graphics.TranslateTransform(bounds.X, bounds.Y);
            graphics.ScaleTransform(bounds.Width / 20f, bounds.Height / 20f);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(color, 1.55f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var brush = new SolidBrush(color))
            {
                switch (glyph)
                {
                    case Glyph.Folder:
                        graphics.DrawPolygon(pen, new[] { new Point(2, 6), new Point(7, 6), new Point(9, 8),
                            new Point(18, 8), new Point(18, 16), new Point(2, 16) });
                        graphics.DrawLine(pen, 10, 12, 15, 12);
                        graphics.DrawLine(pen, 12.5f, 10, 12.5f, 14);
                        break;
                    case Glyph.Trash:
                        graphics.DrawLines(pen, new[] { new Point(5, 7), new Point(6, 17), new Point(14, 17), new Point(15, 7) });
                        graphics.DrawLine(pen, 3, 5, 17, 5);
                        graphics.DrawLine(pen, 8, 3, 12, 3);
                        graphics.DrawLine(pen, 9, 8, 9, 14);
                        graphics.DrawLine(pen, 12, 8, 12, 14);
                        break;
                    case Glyph.Clipboard:
                        graphics.DrawLines(pen, new[] { new Point(7, 5), new Point(4, 5), new Point(4, 17),
                            new Point(16, 17), new Point(16, 5), new Point(13, 5) });
                        graphics.DrawRectangle(pen, 7, 3, 6, 4);
                        graphics.DrawLine(pen, 7, 11, 13, 11);
                        graphics.DrawLine(pen, 7, 14, 13, 14);
                        break;
                    case Glyph.Capture:
                        graphics.DrawLines(pen, new[] { new Point(3, 7), new Point(3, 3), new Point(7, 3) });
                        graphics.DrawLines(pen, new[] { new Point(13, 3), new Point(17, 3), new Point(17, 7) });
                        graphics.DrawLines(pen, new[] { new Point(17, 13), new Point(17, 17), new Point(13, 17) });
                        graphics.DrawLines(pen, new[] { new Point(7, 17), new Point(3, 17), new Point(3, 13) });
                        graphics.DrawEllipse(pen, 7, 7, 6, 6);
                        break;
                    case Glyph.More:
                        for (int x = 4; x <= 14; x += 5) graphics.FillEllipse(brush, x, 9, 2, 2);
                        break;
                    case Glyph.Copy:
                        graphics.DrawRectangle(pen, 7, 7, 10, 10);
                        graphics.DrawLines(pen, new[] { new Point(3, 13), new Point(3, 3), new Point(13, 3) });
                        break;
                    case Glyph.Edit:
                        graphics.DrawPolygon(pen, new[] { new Point(4, 12), new Point(13, 3), new Point(17, 7),
                            new Point(8, 16), new Point(3, 17) });
                        graphics.DrawLine(pen, 11, 5, 15, 9);
                        break;
                    case Glyph.Move:
                        graphics.DrawLine(pen, 3, 10, 16, 10);
                        graphics.DrawLines(pen, new[] { new Point(11, 5), new Point(16, 10), new Point(11, 15) });
                        break;
                    case Glyph.Text:
                        graphics.DrawLine(pen, 4, 5, 16, 5);
                        graphics.DrawLine(pen, 10, 5, 10, 16);
                        graphics.DrawLine(pen, 7, 16, 13, 16);
                        break;
                    case Glyph.Undo:
                        graphics.DrawLines(pen, new[] { new Point(8, 4), new Point(3, 9), new Point(8, 14) });
                        graphics.DrawArc(pen, 6, 9, 11, 9, 270, 120);
                        graphics.DrawLine(pen, 3, 9, 11.5f, 9);
                        break;
                    case Glyph.Minimize:
                        graphics.DrawLine(pen, 5, 11, 15, 11);
                        break;
                    case Glyph.Maximize:
                        graphics.DrawRectangle(pen, 5, 5, 10, 10);
                        break;
                    case Glyph.Close:
                        graphics.DrawLine(pen, 6, 6, 14, 14);
                        graphics.DrawLine(pen, 14, 6, 6, 14);
                        break;
                    case Glyph.Confirm:
                        graphics.DrawLines(pen, new[] { new Point(4, 10), new Point(8, 14), new Point(16, 6) });
                        break;
                    case Glyph.Resize:
                        graphics.DrawLine(pen, 7, 15, 15, 7);
                        graphics.DrawLine(pen, 11, 15, 15, 11);
                        break;
                    case Glyph.Lock:
                        graphics.DrawRectangle(pen, 4, 9, 12, 9);
                        graphics.DrawArc(pen, 6, 2, 8, 10, 180, 180);
                        graphics.DrawLine(pen, 10, 12, 10, 15);
                        break;
                    case Glyph.Pin:
                        graphics.DrawPolygon(pen, new[] { new Point(8, 3), new Point(14, 5), new Point(12, 8),
                            new Point(13, 12), new Point(5, 10), new Point(8, 7) });
                        graphics.DrawLine(pen, 8, 11, 6, 17);
                        break;
                    case Glyph.Video:
                        graphics.DrawRectangle(pen, 3, 6, 12, 12);
                        graphics.DrawLines(pen, new[] { new Point(15, 10), new Point(21, 7), new Point(21, 17), new Point(15, 14) });
                        break;
                    case Glyph.Qr:
                        graphics.DrawRectangle(pen, 3, 3, 6, 6);
                        graphics.DrawRectangle(pen, 15, 3, 6, 6);
                        graphics.DrawRectangle(pen, 3, 15, 6, 6);
                        graphics.DrawLines(pen, new[] { new Point(15, 15), new Point(15, 21), new Point(21, 21) });
                        graphics.DrawLine(pen, 20, 14, 20, 16);
                        break;
                    case Glyph.ScrollHorizontal:
                        graphics.DrawLine(pen, 4, 10, 16, 10);
                        graphics.DrawLines(pen, new[] { new Point(7, 7), new Point(4, 10), new Point(7, 13) });
                        graphics.DrawLines(pen, new[] { new Point(13, 7), new Point(16, 10), new Point(13, 13) });
                        break;
                    case Glyph.Scroll:
                        graphics.DrawRectangle(pen, 4, 2, 12, 16);
                        graphics.DrawLine(pen, 10, 5, 10, 14);
                        graphics.DrawLines(pen, new[] { new Point(7, 11), new Point(10, 14), new Point(13, 11) });
                        break;
                }
            }
            graphics.Restore(state);
        }
    }
}
