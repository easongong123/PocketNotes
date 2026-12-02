using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace PocketNotes
{
    internal static class CaptureColor
    {
        internal static string Format(Color color, int format)
        {
            if (format == 0) return String.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B);
            if (format == 1) return String.Format(CultureInfo.InvariantCulture, "rgb({0}, {1}, {2})", color.R, color.G, color.B);
            return String.Format(CultureInfo.InvariantCulture, "hsl({0}, {1}%, {2}%)",
                (int)Math.Round(color.GetHue()) % 360, Math.Round(color.GetSaturation() * 100), Math.Round(color.GetBrightness() * 100));
        }
    }

    internal sealed partial class MainWindow
    {
        private readonly List<PinnedCapture> pinnedCaptures = new List<PinnedCapture>();

        private ToolStripMenuItem DelayedCaptureMenu()
        {
            var menu = new ToolStripMenuItem(Ui.T("延时截图"));
            foreach (int seconds in new[] { 3, 5, 10 })
            {
                int delay = seconds;
                menu.DropDownItems.Add(Ui.Format("{0} 秒", "{0} seconds", delay), null, delegate { StartCaptureAfter(delay); });
            }
            menu.DropDownItems.Add(Ui.T("取消延时截图"), null, delegate { CancelCaptureDelay(); });
            menu.DropDownOpening += delegate { menu.DropDownItems[3].Enabled = delayedCapture != null; };
            return menu;
        }

        private ToolStripMenuItem PinMenu()
        {
            var menu = new ToolStripMenuItem(Ui.T("贴图管理"));
            menu.DropDownItems.Add(Ui.T("恢复贴图鼠标操作"), null, delegate {
                foreach (var pin in pinnedCaptures) pin.SetClickThrough(false);
            });
            menu.DropDownItems.Add(Ui.T("关闭全部贴图"), null, delegate {
                foreach (var pin in pinnedCaptures.ToArray()) pin.Close();
            });
            menu.DropDownOpening += delegate {
                foreach (ToolStripItem item in menu.DropDownItems) item.Enabled = pinnedCaptures.Count != 0;
            };
            return menu;
        }

        private Timer delayedCapture;
        private bool captureReopen;
        private bool quitAfterCapture;

        private void StartCapture()
        {
            if (delayedCapture != null) CancelCaptureDelay();
            else if (activeScrollingCapture != null) activeScrollingCapture.ShowControls();
            else StartCaptureAfter(0);
        }

        private void CancelCaptureDelay()
        {
            if (delayedCapture == null) return;
            delayedCapture.Dispose();
            delayedCapture = null;
            FinishCaptureSession(false);
        }

        private void FinishCaptureSession(bool added)
        {
            capturing = false;
            BufferedGraphicsManager.Current.Invalidate();
            if (quitAfterCapture)
            {
                quitAfterCapture = false;
                Quit();
                if (closing) return;
            }
            UpdateFloatingBallVisibility(notebook.ShowFloatingBall);
            if (!captureReopen) return;
            if (added) hasRememberedScroll = false;
            ShowWindow();
            if (added) page.RevealComposer();
        }

        private void PinImage(Note note)
        {
            try
            {
                using (var image = storage.LoadImage(note))
                using (PhysicalDesktop.Enter())
                    PinImage(image, Cursor.Position);
            }
            catch (Exception error) { ReportFeatureError("pin", Ui.T("无法打开图片。\n"), error); }
        }

        private void PinImage(Bitmap image, Point position)
        {
            var pin = new PinnedCapture(image, position, theme);
            pinnedCaptures.Add(pin);
            pin.FormClosed += delegate { pinnedCaptures.Remove(pin); };
            try { pin.Show(); }
            catch { pinnedCaptures.Remove(pin); pin.Dispose(); throw; }
        }
    }

    internal sealed class PinnedCapture : Form
    {
        private readonly Bitmap image;
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private Point dragStart;
        private Rectangle startBounds;
        private ResizeEdges dragEdges;
        private bool drag;
        private const int ExtendedStyle = -20, Transparent = 0x20;

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetStyle(IntPtr window, int index);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetStyle(IntPtr window, int index, int value);

        internal PinnedCapture(Bitmap source, Point position, Appearance theme)
        {
            image = new Bitmap(source);
            Text = Ui.T("置顶贴图");
            AccessibleName = Text;
            TopMost = true;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = theme.Canvas;
            Cursor = Cursors.SizeAll;
            Opacity = .93;
            var area = PhysicalDesktop.WorkArea(new Rectangle(position, new Size(1, 1)));
            Size size = FitSize(Math.Min(1, Math.Min(area.Width * .6 / image.Width, area.Height * .6 / image.Height)));
            MinimumSize = new Size(Math.Min(56, size.Width), Math.Min(44, size.Height));
            Bounds = MainWindow.FitToWorkArea(new Rectangle(position, size), area);
            menu.Items.Add(Ui.T("滚轮缩放 · Shift + 滚轮调透明度")).Enabled = false;
            menu.Items.Add(Ui.T("鼠标穿透"), null, delegate { SetClickThrough(true); });
            menu.Items.Add(Ui.T("关闭"), null, delegate { Close(); });
            theme.ApplyMenu(menu);
            ContextMenuStrip = menu;
        }

        internal void SetClickThrough(bool enabled)
        {
            if (!IsHandleCreated) return;
            int old = GetStyle(Handle, ExtendedStyle);
            SetStyle(Handle, ExtendedStyle, enabled ? old | Transparent : old & ~Transparent);
        }

        private Size FitSize(double scale) { return new Size(Math.Max(1, (int)Math.Round(image.Width * scale)), Math.Max(1, (int)Math.Round(image.Height * scale))); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            e.Graphics.DrawImage(image, Motion.FitImage(image.Size, ClientRectangle));
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if ((ModifierKeys & Keys.Shift) != 0)
            {
                Opacity = Math.Max(.25, Math.Min(.99, Opacity + .06 * e.Delta / 120.0));
                return;
            }
            var area = PhysicalDesktop.WorkArea(Bounds);
            double next = Math.Min(Math.Pow(1.15, e.Delta / 120.0), Math.Min(area.Width / (double)Width, area.Height / (double)Height));
            var size = new Size(Math.Max(MinimumSize.Width, (int)Math.Round(Width * next)),
                Math.Max(MinimumSize.Height, (int)Math.Round(Height * next)));
            double x = e.X / (double)Width, y = e.Y / (double)Height;
            var location = new Point(Left + e.X - (int)Math.Round(x * size.Width), Top + e.Y - (int)Math.Round(y * size.Height));
            Bounds = MainWindow.FitToWorkArea(new Rectangle(location, size), area);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            drag = true;
            dragStart = Cursor.Position;
            startBounds = Bounds;
            dragEdges = ResizeHit(PointToScreen(e.Location));
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!drag)
            {
                var edges = ResizeHit(PointToScreen(e.Location));
                Cursor = edges == ResizeEdges.None ? Cursors.SizeAll : WindowSizing.CursorFor(edges);
                return;
            }
            var pointer = Cursor.Position;
            var delta = new Point(pointer.X - dragStart.X, pointer.Y - dragStart.Y);
            if (dragEdges == ResizeEdges.None)
                Location = startBounds.Location + new Size(delta);
            else
                Bounds = WindowSizing.Resize(startBounds, delta, dragEdges, MinimumSize);
        }

        private ResizeEdges ResizeHit(Point pointer)
        {
            int border = Math.Min(Math.Max(3, DeviceDpi * 6 / 96), Math.Min(Width, Height) / 3);
            return WindowSizing.HitTest(Bounds, pointer, border);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            drag = false;
            Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) drag = false;
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref message, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { ContextMenuStrip = null; menu.Dispose(); image.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
