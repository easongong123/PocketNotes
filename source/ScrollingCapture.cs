using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed class VerticalStitcher : IDisposable
    {
        internal enum Outcome { Added, Same, NoOverlap, Limit }
        private const int Columns = 24;
        private readonly List<Bitmap> strips = new List<Bitmap>();
        private readonly bool horizontal;
        private int[] previous;
        private Size size;
        internal int Height { get; private set; }
        internal int Frames { get { return strips.Count; } }

        internal VerticalStitcher(bool horizontal = false) { this.horizontal = horizontal; }

        internal Outcome Add(Bitmap frame)
        {
            if (!horizontal) return AddVertical(frame);
            using (var transposed = (Bitmap)frame.Clone())
            {
                transposed.RotateFlip(RotateFlipType.Rotate90FlipX);
                return AddVertical(transposed);
            }
        }

        private Outcome AddVertical(Bitmap frame)
        {
            if (previous != null && frame.Size != size) throw new ArgumentException("Frame size changed.");
            var next = Sample(frame);
            int shift = previous == null ? frame.Height : FindShift(previous, next, frame.Height);
            if (shift == 0) return Outcome.Same;
            if (shift < 0) return Outcome.NoOverlap;
            if ((long)frame.Width * (Height + shift) > 36000000 || Height + shift > 28000) return Outcome.Limit;
            strips.Add(frame.Clone(new Rectangle(0, frame.Height - shift, frame.Width, shift), PixelFormat.Format32bppRgb));
            size = frame.Size;
            previous = next;
            Height += shift;
            return Outcome.Added;
        }

        private static int[] Sample(Bitmap frame)
        {
            using (var sample = new Bitmap(Columns, frame.Height, PixelFormat.Format32bppRgb))
            {
                int inset = Math.Min(frame.Width / 6, Math.Max(1, frame.Width / 30));
                using (var canvas = Graphics.FromImage(sample))
                {
                    canvas.InterpolationMode = InterpolationMode.Bilinear;
                    canvas.DrawImage(frame, new Rectangle(0, 0, Columns, frame.Height),
                        new Rectangle(inset, 0, Math.Max(1, frame.Width - inset * 2), frame.Height), GraphicsUnit.Pixel);
                }
                var data = sample.LockBits(new Rectangle(Point.Empty, sample.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                try
                {
                    var values = new int[Columns * frame.Height];
                    if (data.Stride == Columns * 4) Marshal.Copy(data.Scan0, values, 0, values.Length);
                    else for (int row = 0; row < frame.Height; row++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, row * data.Stride), values, row * Columns, Columns);
                    return values;
                }
                finally { sample.UnlockBits(data); }
            }
        }

        private static int Difference(int[] first, int a, int[] second, int b)
        {
            int sum = 0;
            for (int i = 0; i < Columns; i++)
            {
                int x = first[a + i], y = second[b + i];
                sum += Math.Abs((x & 255) - (y & 255)) + Math.Abs(((x >> 8) & 255) - ((y >> 8) & 255))
                    + Math.Abs(((x >> 16) & 255) - ((y >> 16) & 255));
            }
            return sum;
        }

        private static int FindShift(int[] first, int[] next, int height)
        {
            if (Score(first, next, height, 0) <= .012) return 0;
            int maxShift = height - Math.Max(38, height / 4);
            double best = Double.MaxValue;
            var scores = new double[Math.Max(0, maxShift) + 1];
            int shift = -1;
            for (int offset = 2; offset <= maxShift; offset++)
            {
                double score = scores[offset] = Score(first, next, height, offset);
                if (score >= best) continue;
                best = score;
                shift = offset;
            }
            if (shift < 0 || best > .055) return -1;
            for (int offset = 2; offset <= maxShift; offset++)
                if (Math.Abs(offset - shift) > 3 && scores[offset] <= best + .013) return -1;
            // A strong reverse match means the user scrolled back, so don't duplicate earlier content.
            if (Score(next, first, height, shift) <= best + .009) return -1;
            return shift;
        }

        private static double Score(int[] previous, int[] next, int height, int offset)
        {
            int overlap = height - offset;
            int trim = Math.Min(overlap / 6, 13);
            int step = Math.Max(1, (overlap - trim * 2) / 64);
            int count = 0;
            double sum = 0;
            for (int y = trim; y < overlap - trim; y += step)
            {
                double error = Difference(previous, (y + offset) * Columns, next, y * Columns) / (Columns * 765d);
                sum += Math.Min(.30, error);
                count++;
            }
            return count == 0 ? 1 : sum / count;
        }

        internal Bitmap Build()
        {
            if (strips.Count == 0) return null;
            var image = new Bitmap(size.Width, Height, PixelFormat.Format32bppRgb);
            try
            {
                using (var canvas = Graphics.FromImage(image))
                {
                    int y = 0;
                    foreach (var part in strips)
                    {
                        canvas.DrawImageUnscaled(part, 0, y);
                        y += part.Height;
                    }
                }
                if (horizontal) image.RotateFlip(RotateFlipType.Rotate90FlipX);
                return image;
            }
            catch { image.Dispose(); throw; }
        }

        public void Dispose()
        {
            foreach (var strip in strips) strip.Dispose();
            strips.Clear();
            previous = null;
        }
    }

    internal sealed class ScrollingCapture : Form
    {
        internal enum Output { Copy, Store, Annotate }
        private readonly Rectangle region;
        private readonly Appearance theme;
        private readonly VerticalStitcher stitcher;
        private readonly bool horizontal;
        private readonly Timer sampleTimer = new Timer { Interval = 410 };
        private readonly Label status = new Label { Dock = DockStyle.Top, Height = 30 };
        private readonly Button keep;
        private readonly Button copy;
        private readonly Button annotate;
        private readonly Label hint;
        private readonly Button resume;
        private bool keyboard;
        private bool ready;
        private bool samplingFinished;
        private bool delivering;
        private Bitmap result;
        private Func<Bitmap, Output, bool> deliver;

        internal ScrollingCapture(Rectangle region, Appearance theme, Font font, bool horizontal = false)
        {
            this.region = region;
            this.theme = theme;
            this.horizontal = horizontal;
            stitcher = new VerticalStitcher(horizontal);
            Font = font;
            Text = Ui.T(horizontal ? "横向长截图" : "滚动长截图");
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            MinimizeBox = MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            AutoScaleMode = AutoScaleMode.Dpi;
            Padding = new Padding(8);
            hint = new Label { Dock = DockStyle.Top, Height = 34, AutoEllipsis = true, Text = Ui.T(horizontal
                ? "首帧就绪后，在原窗口慢慢向右滚动。" : "首帧就绪后，在原窗口慢慢向下滚动。") };
            resume = new BubbleButton(Ui.T("继续长截图")) { Dock = DockStyle.Top, Height = hint.Height, Visible = false };
            resume.Click += delegate { ContinueSamplingWithHiddenControls(); };
            var row = new BufferedFlowPanel { Dock = DockStyle.Fill };
            keep = new BubbleButton(Ui.T("存入随手夹")) { Enabled = false };
            keep.Click += delegate { Finish(Output.Store); };
            copy = new BubbleButton(Ui.T("复制到剪贴板")) { Enabled = false };
            copy.Click += delegate { Finish(Output.Copy); };
            annotate = new BubbleButton(Ui.T("先标注")) { Enabled = false };
            annotate.Click += delegate { Finish(Output.Annotate); };
            var cancel = new BubbleButton(Ui.T("取消")) { DialogResult = DialogResult.Cancel };
            row.Controls.AddRange(new Control[] { copy, keep, annotate, cancel });
            Controls.Add(row);
            Controls.Add(status);
            Controls.Add(hint);
            Controls.Add(resume);
            CancelButton = cancel;
            AcceptButton = copy;
            theme.Apply(this);
            int width = Math.Max(320, Math.Max(TextRenderer.MeasureText(hint.Text, Font).Width,
                row.GetPreferredSize(Size.Empty).Width) + Padding.Horizontal);
            ClientSize = new Size(width, hint.Height + status.Height + row.GetPreferredSize(new Size(width, 0)).Height + Padding.Vertical);
            MinimumSize = Size;
            sampleTimer.Tick += delegate { Sample(); };
        }

        internal void Run(Func<Bitmap, Output, bool> deliver)
        {
            this.deliver = deliver;
            if (region.Width < 70 || region.Height < 80)
                throw new InvalidOperationException(Ui.T("请选一个更大的区域来拼接长图。"));
            var screen = PhysicalDesktop.WorkArea(region);
            Size size = Size;
            var spot = FindToolbarPosition(region, size, PhysicalDesktop.WorkAreas());
            if (spot.HasValue) Location = spot.Value;
            else
            {
                using (var tips = new IntegrationForm(Ui.T("滚动长截图"), Font, theme, 475, 180))
                {
                    tips.Notice(Ui.T("选区外没有空间放工具栏。开始后可从托盘的「显示随手夹」找回工具栏，再保存或取消。"));
                    tips.ConfigureSave(delegate { }, Ui.T("开始长截图"));
                    if (tips.ShowDialog() != DialogResult.OK) return;
                }
                keyboard = true;
                // The tray can always restore the toolbar, even if another app owns a shortcut.
                Native.RegisterHotKey(Handle, 1, 0x4003, (uint)Keys.Enter);
                Native.RegisterHotKey(Handle, 2, 0x4003, (uint)Keys.Back);
                Native.RegisterHotKey(Handle, 3, 0x4007, (uint)Keys.Enter);
            }
            try
            {
                FeatureLog.Write("scroll-capture", keyboard ? "Started with controls outside the desktop." : "Started with visible controls.");
                status.Text = Ui.T("等待原窗口恢复…");
                if (keyboard) ContinueSamplingWithHiddenControls();
                else sampleTimer.Start();
                ShowDialog();
            }
            finally { sampleTimer.Stop(); ReleaseKeys(); }
        }

        internal static Point? FindToolbarPosition(Rectangle region, Size size, Rectangle[] areas)
        {
            foreach (var area in areas)
            {
                var spots = new[] {
                    new Point(area.Left + 8, area.Top + 8),
                    new Point(region.Right + 8, area.Top + 8),
                    new Point(region.Left - size.Width - 8, area.Top + 8),
                    new Point(area.Left + 8, region.Top - size.Height - 8),
                    new Point(area.Left + 8, region.Bottom + 8)
                };
                foreach (var spot in spots)
                {
                    var box = new Rectangle(spot, size);
                    if (area.Contains(box) && !box.IntersectsWith(region)) return spot;
                }
            }
            return null;
        }

        internal bool ShowControls()
        {
            if (!Visible || IsDisposed || DialogResult != DialogResult.None) return false;
            if (keyboard && Opacity == 0)
            {
                sampleTimer.Stop();
                var area = PhysicalDesktop.WorkArea(region);
                Location = new Point(area.Left + Math.Max(0, (area.Width - Width) / 2),
                    area.Top + Math.Max(0, (area.Height - Height) / 2));
                hint.Hide();
                resume.Visible = !samplingFinished;
                Opacity = 1;
                FeatureLog.Write("scroll-capture", "Open request restored the controls.");
            }
            Activate();
            return true;
        }

        private void ContinueSamplingWithHiddenControls()
        {
            var desktop = PhysicalDesktop.VirtualBounds();
            resume.Hide();
            hint.Show();
            Opacity = 0;
            Location = new Point(desktop.Right + 100, desktop.Bottom + 100);
            ready = false;
            sampleTimer.Start();
        }

        private void Sample()
        {
            // Wait one additional tick for focus/menus to settle before taking the first image.
            if (!ready) { ready = true; return; }
            try
            {
                using (var frame = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppRgb))
                {
                    using (var canvas = Graphics.FromImage(frame))
                        canvas.CopyFromScreen(region.Location, Point.Empty, region.Size, CopyPixelOperation.SourceCopy);
                    var outcome = stitcher.Add(frame);
                    keep.Enabled = copy.Enabled = annotate.Enabled = stitcher.Frames > 0;
                    if (outcome == VerticalStitcher.Outcome.Limit)
                    {
                        status.Text = Ui.T("已达到长度上限，请保存长图。");
                        samplingFinished = true;
                        sampleTimer.Stop();
                    }
                    else if (outcome == VerticalStitcher.Outcome.NoOverlap)
                        status.Text = Ui.T(horizontal ? "没有可靠重叠。请向左回一点，再慢慢向右滚。"
                            : "没有可靠重叠。请向上回一点，再慢慢向下滚。");
                    else if (outcome == VerticalStitcher.Outcome.Added)
                        status.Text = horizontal
                            ? Ui.Format("已拼接 {0} 帧 · 宽度 {1} px", "{0} frames joined · {1} px wide", stitcher.Frames, stitcher.Height)
                            : Ui.Format("已拼接 {0} 帧 · 高度 {1} px", "{0} frames joined · {1} px tall", stitcher.Frames, stitcher.Height);
                }
            }
            catch (Exception error)
            {
                FeatureLog.Write("scroll-capture", error.GetType().Name);
                status.Text = Ui.T("无法取得下一帧。可以保存已拼接部分。");
                samplingFinished = true;
                sampleTimer.Stop();
            }
        }

        internal bool ConfirmQuit()
        {
            if (!ShowControls() || delivering) return false;
            return (result == null && stitcher.Frames == 0)
                || MessageBox.Show(this, Ui.T("放弃未保存的长截图并退出随手夹？"), Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private void Finish(Output output)
        {
            if (delivering || (result == null && stitcher.Frames == 0)) return;
            delivering = true;
            samplingFinished = true;
            sampleTimer.Stop();
            ShowControls();
            resume.Hide();
            try
            {
                if (result == null)
                {
                    result = stitcher.Build();
                    stitcher.Dispose();
                }
                if (deliver(result, output)) DialogResult = DialogResult.OK;
                else status.Text = Ui.T("长截图仍在，可重新复制、保存或标注。");
            }
            catch (Exception error)
            {
                FeatureLog.Write("scroll-capture-output", error.GetType().Name);
                status.Text = Ui.T("长截图处理失败，可以重试。");
            }
            finally { delivering = false; }
        }

        protected override void WndProc(ref Message message)
        {
            if (!keyboard && WindowSizing.KeepOutsideCapture(ref message, Bounds, region)) return;
            if (keyboard && message.Msg == 0x0312)
            {
                if (message.WParam.ToInt32() == 1) Finish(Output.Copy);
                if (message.WParam.ToInt32() == 2 && !delivering) DialogResult = DialogResult.Cancel;
                if (message.WParam.ToInt32() == 3) Finish(Output.Annotate);
                return;
            }
            base.WndProc(ref message);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseKeys();
                sampleTimer.Dispose();
                stitcher.Dispose();
                if (result != null) result.Dispose();
            }
            base.Dispose(disposing);
        }

        private void ReleaseKeys()
        {
            if (!keyboard) return;
            if (IsHandleCreated)
                for (int id = 1; id <= 3; id++) Native.UnregisterHotKey(Handle, id);
            keyboard = false;
        }
    }
}
