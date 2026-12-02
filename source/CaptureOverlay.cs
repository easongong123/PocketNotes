using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed class CaptureOverlay : Form
    {
        private const int TipWidth = 350, TipHeight = 38, ButtonWidth = 38, ButtonHeight = 34;
        private readonly Bitmap desktop;
        private readonly CaptureTargets targets;
        private readonly Appearance theme;
        private readonly FlowLayoutPanel toolbar;
        private readonly Button keep;
        private readonly Size actionSize;
        private readonly ToolTip actionTips = new ToolTip();
        private Point origin;
        private Rectangle selection;
        private Rectangle tipBounds;
        private bool pressed, dragging, locked, pickingColor;
        private Color sampledColor;
        private string copiedColor = "";
        private int wheelDelta;
        private bool ruler;
        private Point rulerPoint;
        private readonly List<string> capturedColors = new List<string>();
        private const int HandleRadius = 4, HitRadius = 7;
        [Flags] private enum Edge { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }
        private static readonly Edge[] Handles = {
            Edge.Left | Edge.Top, Edge.Right | Edge.Top, Edge.Left | Edge.Bottom, Edge.Right | Edge.Bottom,
            Edge.Top, Edge.Bottom, Edge.Left, Edge.Right
        };
        private Edge resizing;
        private Point resizeStart;
        private Rectangle resizeBounds;
        private CaptureTargets.Target directSource;

        private CaptureOverlay(Bitmap desktop, Rectangle bounds, Appearance theme, Font font,
            CaptureTargets targets, bool regionOnly)
        {
            this.desktop = desktop;
            this.targets = targets;
            this.theme = theme;
            Font = font;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            Bounds = bounds;
            Cursor = Cursors.Cross;
            DoubleBuffered = true;
            SetStyle(ControlStyles.Opaque, true);
            Text = Ui.T("随手夹区域截图");

            toolbar = new BufferedFlowPanel {
                BackColor = theme.Surface, Cursor = Cursors.Default,
                Padding = new Padding(6, 5, 6, 4), Visible = false, WrapContents = true
            };
            var cancel = AddAction("放弃截图", Glyph.Close, delegate { DialogResult = DialogResult.Cancel; });
            if (!regionOnly)
            {
                AddAction("标注截图", Glyph.Edit, delegate { Confirm(true); });
                AddAction("滚动长截图", Glyph.Scroll, delegate { WantsScrolling = true; Confirm(false); });
                AddAction("横向长截图", Glyph.ScrollHorizontal, delegate { WantsScrolling = WantsHorizontalScrolling = true; Confirm(false); });
                AddAction("置顶贴图", Glyph.Pin, Pin);
                AddAction("截图后续操作", Glyph.More, delegate { WantsAfterCapture = true; Confirm(false); });
                AddAction("屏幕翻译", Glyph.Text, delegate { WantsTranslation = true; Confirm(false); });
                AddAction("区域录屏", Glyph.Video, delegate { WantsRecording = true; Confirm(false); });
                AddAction("识别二维码", Glyph.Qr, delegate { WantsQr = true; Confirm(false); });
                AddAction("存入随手夹", Glyph.Folder, delegate { WantsStore = true; Confirm(false); });
            }
            keep = AddAction(regionOnly ? "确认录制区域" : "复制到剪贴板", Glyph.Confirm, delegate { Confirm(false); });
            actionSize = keep.Size;
            Controls.Add(toolbar);
            CancelButton = cancel;
            AcceptButton = keep;
            keep.Enabled = false;
        }

        internal bool WantsAnnotation { get; private set; }
        internal bool WantsStore { get; private set; }
        internal bool WantsScrolling { get; private set; }
        internal bool WantsHorizontalScrolling { get; private set; }
        internal bool WantsPin { get; private set; }
        internal bool WantsAfterCapture { get; private set; }
        internal bool WantsTranslation { get; private set; }
        internal bool WantsRecording { get; private set; }
        internal bool WantsQr { get; private set; }
        internal Rectangle ScreenSelection { get { return RectangleToScreen(selection); } }
        internal CaptureTargets.Target Source { get; private set; }
        internal IList<string> CollectedColors { get { return capturedColors; } }

        private Button AddAction(string caption, Glyph glyph, Action action)
        {
            var button = new BubbleButton(Ui.T(caption)) { Font = Font };
            button.UseGlyph(glyph, false);
            button.ApplyTheme(theme);
            var size = new Size(Math.Max(ButtonWidth, button.Width), Math.Max(ButtonHeight, Font.Height + 10));
            // The toolbar is measured from these sizes. Hover and font inheritance must not change them.
            button.MinimumSize = button.MaximumSize = button.Size = size;
            button.Margin = new Padding(0, 0, 1, 1);
            button.Click += delegate { action(); };
            actionTips.SetToolTip(button, button.AccessibleName);
            toolbar.Controls.Add(button);
            return button;
        }

        public static CaptureOverlay Freeze(Appearance theme, Font font, bool regionOnly = false)
        {
            var area = PhysicalDesktop.VirtualBounds();
            var targets = CaptureTargets.Read(area);
            var pixels = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
            try
            {
                using (var graphics = Graphics.FromImage(pixels))
                    graphics.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
                return new CaptureOverlay(pixels, area, theme, font, targets, regionOnly);
            }
            catch
            {
                pixels.Dispose();
                throw;
            }
        }

        public Bitmap Crop() { return desktop.Clone(selection, PixelFormat.Format32bppRgb); }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Preview(PointToClient(Cursor.Position));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var clip = e.ClipRectangle;
            if (clip.Width <= 0 || clip.Height <= 0) return;
            e.Graphics.DrawImage(desktop, clip, clip, GraphicsUnit.Pixel);
            using (var shade = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
                e.Graphics.FillRectangle(shade, clip);
            if (selection.IntersectsWith(clip))
            {
                var bright = Rectangle.Intersect(clip, selection);
                e.Graphics.DrawImage(desktop, bright, bright, GraphicsUnit.Pixel);
                using (var pen = new Pen(locked ? theme.Accent : Color.White))
                    e.Graphics.DrawRectangle(pen, selection.X, selection.Y, selection.Width - 1, selection.Height - 1);
            }
            if (locked)
                using (var fill = new SolidBrush(theme.Accent))
                using (var outline = new Pen(Appearance.ContrastInk(theme.Accent)))
                    foreach (var edge in Handles)
                    {
                        Point point = HandlePoint(edge);
                        var handle = new Rectangle(point.X - HandleRadius, point.Y - HandleRadius, HandleRadius * 2, HandleRadius * 2);
                        e.Graphics.FillRectangle(fill, handle);
                        e.Graphics.DrawRectangle(outline, handle);
                    }
            if (ruler) DrawRuler(e.Graphics);
            if (!tipBounds.IntersectsWith(clip)) return;
            BubblePaint.Draw(e.Graphics, tipBounds, 18, theme.Ball, theme.OnBall);
            string label = pickingColor ? (copiedColor.Length != 0 ? copiedColor : CaptureColor.Format(sampledColor, 0)
                + " · 1 HEX  2 RGB  3 HSL  · " + Ui.T("4 收藏"))
                : ruler ? (Left + rulerPoint.X) + ", " + (Top + rulerPoint.Y) + " px"
                : locked ? selection.Width + " × " + selection.Height + Ui.T("  ·  滚轮缩放  ·  C 取色")
                : dragging ? selection.Width + " × " + selection.Height
                : Ui.T("单击选窗口 · 拖动选区域 · C 取色");
            Rectangle textBounds = tipBounds;
            if (pickingColor)
            {
                using (var fill = new SolidBrush(sampledColor))
                    e.Graphics.FillRectangle(fill, tipBounds.Left + 12, tipBounds.Top + 10, 18, 18);
                textBounds = Rectangle.FromLTRB(tipBounds.Left + 37, tipBounds.Top, tipBounds.Right - 8, tipBounds.Bottom);
            }
            TextRenderer.DrawText(e.Graphics, label, Font, textBounds, theme.OnBall,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsClipping);
        }

        private void Preview(Point point)
        {
            if (pressed && !dragging)
            {
                var size = SystemInformation.DragSize;
                dragging = !new Rectangle(origin.X - size.Width / 2, origin.Y - size.Height / 2,
                    size.Width, size.Height).Contains(point);
            }
            var display = PhysicalDesktop.MonitorBounds(PointToScreen(point));
            display.Offset(-Left, -Top);
            var tip = new Rectangle(display.X + 16, display.Y + 16, TipWidth, TipHeight);
            var next = selection;
            if (dragging) next = RegionBetween(Snap(origin), Snap(point), desktop.Size);
            else if (!pressed) next = targets.At(point, display);
            UpdatePreview(next, tip);
        }

        private Point Snap(Point point)
        {
            return (ModifierKeys & Keys.Alt) != 0 ? point : targets.Snap(point, 6);
        }

        internal static Rectangle RegionBetween(Point first, Point last, Size limit)
        {
            var rect = Rectangle.FromLTRB(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y),
                Math.Max(first.X, last.X), Math.Max(first.Y, last.Y));
            var clipped = Rectangle.Intersect(new Rectangle(Point.Empty, limit), rect);
            return clipped.Width > 0 && clipped.Height > 0 ? clipped : Rectangle.Empty;
        }

        private void UpdatePreview(Rectangle bounds, Rectangle tip)
        {
            if (bounds == selection && tip == tipBounds) return;
            InvalidateArea(selection);
            InvalidateArea(bounds);
            InvalidateArea(tipBounds);
            InvalidateArea(tip);
            selection = bounds;
            tipBounds = tip;
        }

        private void InvalidateArea(Rectangle bounds)
        {
            if (!bounds.IsEmpty) Invalidate(Rectangle.Inflate(bounds, HandleRadius + 2, HandleRadius + 2));
        }

        private void ShowActions(Point point)
        {
            locked = true;
            PlaceActions(point);
            toolbar.Show();
            keep.Enabled = true;
            keep.Focus();
            InvalidateArea(selection);
            InvalidateArea(tipBounds);
        }

        private void PlaceActions(Point point)
        {
            var screen = PhysicalDesktop.MonitorBounds(PointToScreen(point));
            screen.Offset(-Left, -Top);
            LayoutActions(screen);
        }

        private void LayoutActions(Rectangle screen)
        {
            const int gap = 8;
            int count = toolbar.Controls.Count;
            var button = toolbar.Controls[0];
            int width = screen.Width - 2 * gap - toolbar.Padding.Horizontal;
            var size = actionSize;
            Size measured = MeasureActions(count, width, size, button.Margin);
            if (measured.Height > screen.Height - 2 * gap || measured.Width > screen.Width - 2 * gap)
            {
                size = new Size(ButtonWidth, ButtonHeight);
                measured = MeasureActions(count, width, size, button.Margin);
            }
            toolbar.SuspendLayout();
            try
            {
                if (button.Size != size)
                    foreach (Control control in toolbar.Controls)
                    {
                        control.MinimumSize = Size.Empty;
                        control.MaximumSize = size;
                        control.MinimumSize = control.Size = size;
                    }
                toolbar.Size = measured;
            }
            finally { toolbar.ResumeLayout(true); }
            int x = Math.Max(screen.Left + gap, Math.Min(selection.Right - toolbar.Width, screen.Right - toolbar.Width - gap));
            int y = Math.Min(selection.Bottom, screen.Bottom) + gap;
            if (y + toolbar.Height > screen.Bottom - gap)
            {
                y = selection.Top - toolbar.Height - gap;
                if (y < screen.Top + gap) y = Math.Min(selection.Bottom, screen.Bottom) - toolbar.Height - gap - HandleRadius;
            }
            toolbar.Location = new Point(x, Math.Max(screen.Top + gap, y));
        }

        private Size MeasureActions(int count, int width, Size size, Padding margin)
        {
            int columnWidth = size.Width + margin.Horizontal;
            int columns = Math.Max(1, Math.Min(count, width / columnWidth));
            int rows = (count + columns - 1) / columns;
            return new Size(columns * columnWidth + toolbar.Padding.Horizontal,
                rows * (size.Height + margin.Vertical) + toolbar.Padding.Vertical);
        }

        private void Confirm(bool annotate)
        {
            if (!locked) return;
            Source = directSource != null && directSource.Bounds == selection ? directSource : targets.WindowFor(selection);
            WantsAnnotation = annotate;
            DialogResult = DialogResult.OK;
        }

        private void Pin()
        {
            if (!locked) return;
            WantsPin = true;
            Confirm(false);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; return; }
            if (e.Button != MouseButtons.Left) return;
            if (locked)
            {
                resizing = HitHandle(e.Location);
                if (resizing == Edge.None) return;
                resizeStart = e.Location;
                resizeBounds = selection;
                Capture = true;
                return;
            }
            origin = e.Location;
            Preview(e.Location);
            pressed = true;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (ruler)
            {
                InvalidateRuler();
                rulerPoint = e.Location;
                InvalidateRuler();
            }
            if (pickingColor) Sample(e.Location);
            if (!locked) Preview(e.Location);
            else if (resizing != Edge.None) MoveHandle(e.Location);
            else Cursor = HandleCursor(HitHandle(e.Location));
        }

        private void DrawRuler(Graphics canvas)
        {
            using (var edge = new Pen(Color.FromArgb(220, 19, 24, 36), 3))
            using (var line = new Pen(Color.FromArgb(245, 110, 228, 255)))
            {
                foreach (var pen in new[] { edge, line })
                {
                    canvas.DrawLine(pen, 0, rulerPoint.Y, desktop.Width, rulerPoint.Y);
                    canvas.DrawLine(pen, rulerPoint.X, 0, rulerPoint.X, desktop.Height);
                }
                for (int x = ((rulerPoint.X % 50) + 50) % 50; x < desktop.Width; x += 50)
                    canvas.DrawLine(line, x, rulerPoint.Y - 6, x, rulerPoint.Y + 6);
                for (int y = ((rulerPoint.Y % 50) + 50) % 50; y < desktop.Height; y += 50)
                    canvas.DrawLine(line, rulerPoint.X - 6, y, rulerPoint.X + 6, y);
            }
        }

        private void InvalidateRuler()
        {
            Invalidate(new Rectangle(0, rulerPoint.Y - 8, desktop.Width, 17));
            Invalidate(new Rectangle(rulerPoint.X - 8, 0, 17, desktop.Height));
            InvalidateArea(tipBounds);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!locked || resizing != Edge.None) { base.OnMouseWheel(e); return; }
            wheelDelta += e.Delta;
            int steps = wheelDelta / 120;
            wheelDelta %= 120;
            if (steps == 0) return;
            int change = steps * 2;
            var modifiers = ModifierKeys;
            Adjust(ResizeByWheel(selection, desktop.Size,
                (modifiers & Keys.Control) == 0 ? change : 0, (modifiers & Keys.Shift) == 0 ? change : 0));
        }

        internal static Rectangle ResizeByWheel(Rectangle current, Size desktop, int dx, int dy)
        {
            int width = FloatingBall.Clamp(current.Width + dx, 1, desktop.Width);
            int height = FloatingBall.Clamp(current.Height + dy, 1, desktop.Height);
            return new Rectangle(FloatingBall.Clamp(current.Left + (current.Width - width) / 2, 0, desktop.Width - width),
                FloatingBall.Clamp(current.Top + (current.Height - height) / 2, 0, desktop.Height - height), width, height);
        }

        private void Sample(Point point)
        {
            if (!new Rectangle(Point.Empty, desktop.Size).Contains(point)) return;
            sampledColor = desktop.GetPixel(point.X, point.Y);
            copiedColor = "";
            InvalidateArea(tipBounds);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (resizing != Edge.None)
            {
                MoveHandle(e.Location);
                resizing = Edge.None;
                Capture = false;
                return;
            }
            if (!pressed) return;
            Preview(e.Location);
            if (!dragging) directSource = targets.WindowAt(origin);
            pressed = dragging = false;
            Capture = false;
            if (!selection.IsEmpty) ShowActions(e.Location);
            else Preview(e.Location);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) resizing = Edge.None;
            if (Capture || !pressed) return;
            pressed = dragging = false;
            Preview(PointToClient(Cursor.Position));
            InvalidateArea(tipBounds);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                return true;
            }
            if (keyData == Keys.C)
            {
                pickingColor = !pickingColor;
                if (pickingColor) Sample(PointToClient(Cursor.Position));
                InvalidateArea(tipBounds);
                return true;
            }
            if (keyData == Keys.R)
            {
                InvalidateRuler();
                ruler = !ruler;
                rulerPoint = PointToClient(Cursor.Position);
                InvalidateRuler();
                return true;
            }
            if (pickingColor && (keyData == Keys.D4 || keyData == Keys.NumPad4))
            {
                var hex = CaptureColor.Format(sampledColor, 0);
                if (!capturedColors.Contains(hex)) capturedColors.Add(hex);
                copiedColor = Ui.T("已收藏颜色") + " · " + hex;
                InvalidateArea(tipBounds);
                return true;
            }
            if (pickingColor && (keyData == Keys.D1 || keyData == Keys.D2 || keyData == Keys.D3
                || keyData == Keys.NumPad1 || keyData == Keys.NumPad2 || keyData == Keys.NumPad3))
            {
                int format = keyData >= Keys.NumPad1 ? keyData - Keys.NumPad1 : keyData - Keys.D1;
                string result = CaptureColor.Format(sampledColor, format);
                try { Clipboard.SetText(result); copiedColor = Ui.T("已复制") + "   " + result; }
                catch (System.Runtime.InteropServices.ExternalException) { copiedColor = Ui.T("剪贴板正忙，请再试一次"); }
                InvalidateArea(tipBounds);
                return true;
            }
            if (keyData == Keys.P && locked) { Pin(); return true; }
            if (locked && resizing == Edge.None)
            {
                int dx = keyData == Keys.Left ? -1 : keyData == Keys.Right ? 1 : 0;
                int dy = keyData == Keys.Up ? -1 : keyData == Keys.Down ? 1 : 0;
                if (dx != 0 || dy != 0)
                {
                    var next = selection;
                    next.X = FloatingBall.Clamp(next.X + dx, 0, desktop.Width - next.Width);
                    next.Y = FloatingBall.Clamp(next.Y + dy, 0, desktop.Height - next.Height);
                    Adjust(next);
                    return true;
                }
            }
            return base.ProcessCmdKey(ref message, keyData);
        }

        private Point HandlePoint(Edge edge)
        {
            int x = (edge & Edge.Left) != 0 ? selection.Left : (edge & Edge.Right) != 0
                ? selection.Right - 1 : selection.Left + selection.Width / 2;
            int y = (edge & Edge.Top) != 0 ? selection.Top : (edge & Edge.Bottom) != 0
                ? selection.Bottom - 1 : selection.Top + selection.Height / 2;
            return new Point(x, y);
        }

        private Edge HitHandle(Point point)
        {
            Edge found = Edge.None;
            int best = HitRadius * HitRadius + 1;
            foreach (var edge in Handles)
            {
                Point handle = HandlePoint(edge);
                int dx = handle.X - point.X, dy = handle.Y - point.Y;
                if (Math.Abs(dx) > HitRadius || Math.Abs(dy) > HitRadius) continue;
                int distance = dx * dx + dy * dy;
                if (distance >= best) continue;
                found = edge;
                best = distance;
            }
            return found;
        }

        private static Cursor HandleCursor(Edge edge)
        {
            switch (edge)
            {
                case Edge.Left: case Edge.Right: return Cursors.SizeWE;
                case Edge.Top: case Edge.Bottom: return Cursors.SizeNS;
                case Edge.Left | Edge.Top: case Edge.Right | Edge.Bottom: return Cursors.SizeNWSE;
                case Edge.Right | Edge.Top: case Edge.Left | Edge.Bottom: return Cursors.SizeNESW;
                default: return Cursors.Cross;
            }
        }

        private void MoveHandle(Point point)
        {
            int dx = point.X - resizeStart.X, dy = point.Y - resizeStart.Y;
            int left = resizeBounds.Left, top = resizeBounds.Top, right = resizeBounds.Right, bottom = resizeBounds.Bottom;
            if ((resizing & Edge.Left) != 0) left = FloatingBall.Clamp(Snap(new Point(left + dx, point.Y)).X, 0, right - 1);
            if ((resizing & Edge.Right) != 0) right = FloatingBall.Clamp(Snap(new Point(right + dx, point.Y)).X, left + 1, desktop.Width);
            if ((resizing & Edge.Top) != 0) top = FloatingBall.Clamp(Snap(new Point(point.X, top + dy)).Y, 0, bottom - 1);
            if ((resizing & Edge.Bottom) != 0) bottom = FloatingBall.Clamp(Snap(new Point(point.X, bottom + dy)).Y, top + 1, desktop.Height);
            Adjust(Rectangle.FromLTRB(left, top, right, bottom));
        }

        private void Adjust(Rectangle next)
        {
            if (next == selection) return;
            UpdatePreview(next, tipBounds);
            PlaceActions(new Point(selection.Right - 1, selection.Bottom - 1));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                actionTips.Dispose();
                desktop.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
