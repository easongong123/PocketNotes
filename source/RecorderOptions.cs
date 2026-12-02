using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PocketNotes.Recorder
{
    internal sealed class RecorderOptions : Form
    {
        private static readonly int[] Rates = { 15, 24, 30, 60 };
        private static readonly int[] Delays = { 0, 3, 5, 10 };
        private static readonly double[] QualityBits = { 0.05, 0.09, 0.14, 0.22 };
        private readonly ComboBox target = Choice(), rate = Choice(), quality = Choice(), delay = Choice();
        private readonly ComboBox format = Choice();
        private readonly CheckBox pointer = new CheckBox { AutoSize = true };
        private readonly Rectangle[] displays;
        private Rectangle selectedRegion;
        private bool picking;

        internal Rectangle Area { get { return target.SelectedIndex == 0 ? selectedRegion : displays[target.SelectedIndex - 1]; } }
        internal int RateIndex { get { return rate.SelectedIndex; } }
        internal int QualityIndex { get { return quality.SelectedIndex; } }
        internal int DelayIndex { get { return delay.SelectedIndex; } }
        internal int Fps { get { return Rates[RateIndex]; } }
        internal int Delay { get { return Delays[DelayIndex]; } }
        internal bool Pointer { get { return pointer.Checked; } }

        internal int Bitrate(Rectangle area)
        {
            return (int)Math.Max(800000, Math.Min(40000000, area.Width * (double)area.Height * Fps * QualityBits[QualityIndex]));
        }

        internal RecorderOptions(Rectangle? region, Notebook notebook, Appearance theme, Font font)
        {
            Text = Ui.T("随手录");
            Icon = AppIcon.Window;
            Font = font;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;

            displays = PhysicalDesktop.DisplayBounds();
            selectedRegion = region.GetValueOrDefault();
            target.Items.Add(RegionLabel());
            int activeDisplay = 0;
            Point cursor = Cursor.Position;
            for (int i = 0; i < displays.Length; i++)
            {
                Rectangle display = displays[i];
                target.Items.Add(Ui.Format("显示器 {0} · {1} × {2}", "Display {0} · {1} × {2}", i + 1, display.Width, display.Height));
                if (display.Contains(cursor)) activeDisplay = i + 1;
            }
            target.SelectedIndex = region.HasValue || displays.Length == 0 ? 0 : Math.Max(1, activeDisplay);
            FitTargetLabels();
            foreach (int value in Rates) rate.Items.Add(Ui.Format("{0} 帧/秒", "{0} fps", value));
            quality.Items.AddRange(new object[] { Ui.T("较小文件"), Ui.T("标准画质"), Ui.T("高清"), Ui.T("超清") });
            foreach (int value in Delays) delay.Items.Add(value == 0 ? Ui.T("无倒计时") : Ui.Format("{0} 秒", "{0} seconds", value));
            rate.SelectedIndex = Limit(notebook.RecorderRate, Rates.Length);
            quality.SelectedIndex = Limit(notebook.RecorderQuality, QualityBits.Length);
            delay.SelectedIndex = Limit(notebook.RecorderDelay, Delays.Length);
            pointer.Checked = notebook.RecorderCursor;
            pointer.Text = Ui.T("录制鼠标指针");

            var layout = new BufferedLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(16) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.Controls.Add(LabelFor("录制区域"), 0, 0);
            layout.Controls.Add(target, 1, 0);
            var pick = new BubbleButton(Ui.T("选择区域…"));
            pick.Click += async delegate {
                if (picking) return;
                picking = true;
                Opacity = 0;
                try
                {
                    await Task.Delay(180);
                    if (IsDisposed) return;
                    using (PhysicalDesktop.Enter())
                    using (var overlay = CaptureOverlay.Freeze(theme, font, true))
                    {
                        if (overlay.ShowDialog() != DialogResult.OK) return;
                        selectedRegion = overlay.ScreenSelection;
                    }
                    target.Items[0] = RegionLabel();
                    FitTargetLabels();
                    target.SelectedIndex = 0;
                }
                catch (Exception error)
                {
                    FeatureLog.Write("recording", error.ToString());
                    Opacity = 1;
                    MessageBox.Show(this, Ui.T("无法截图。") + Environment.NewLine + error.Message,
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally { if (!IsDisposed) { Opacity = 1; Activate(); } picking = false; }
            };
            layout.Controls.Add(pick, 2, 0);
            format.Items.AddRange(new object[] { "MP4", "GIF" });
            layout.Controls.Add(LabelFor("录制格式"), 0, 1);
            layout.Controls.Add(format, 1, 1);
            layout.Controls.Add(LabelFor("帧率"), 0, 2);
            layout.Controls.Add(rate, 1, 2);
            layout.Controls.Add(LabelFor("画质"), 0, 3);
            layout.Controls.Add(quality, 1, 3);
            layout.Controls.Add(LabelFor("倒计时"), 0, 4);
            layout.Controls.Add(delay, 1, 4);
            layout.Controls.Add(pointer, 1, 5);
            var hint = new Label { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 10, 0, 6) };
            layout.Controls.Add(hint, 0, 6);
            layout.SetColumnSpan(hint, 3);
            var buttons = new BufferedFlowPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right };
            var cancel = new BubbleButton(Ui.T("取消")) { DialogResult = DialogResult.Cancel };
            var record = new BubbleButton(Ui.T("录成 MP4"));
            record.Click += delegate {
                if (!picking) Confirm(format.SelectedIndex == 1 ? DialogResult.Retry : DialogResult.OK,
                    format.SelectedIndex == 1 ? 2 : 64);
            };
            format.SelectedIndexChanged += delegate {
                bool isGif = format.SelectedIndex == 1;
                rate.Enabled = quality.Enabled = pointer.Enabled = !isGif;
                hint.Text = Ui.T(isGif ? "GIF 每秒 8 帧，最长 45 秒。下一步设置字幕和指针。Ctrl+Shift+F10 停止。"
                    : "MP4 无声音 · F9 停止 · F10 暂停或继续");
                record.Text = Ui.T(isGif ? "录成 GIF" : "录成 MP4");
            };
            format.SelectedIndex = 0;
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(record);
            layout.Controls.Add(buttons, 0, 7);
            layout.SetColumnSpan(buttons, 3);
            Controls.Add(layout);
            CancelButton = cancel;
            AcceptButton = record;
            theme.Apply(this);
            WindowSizing.FitContent(this, layout);
        }

        private void Confirm(DialogResult choice, int minimum)
        {
            Rectangle area = Area;
            if (area.Width < minimum || area.Height < minimum)
            {
                MessageBox.Show(this, Ui.Format("请选择至少 {0} × {0} 像素的录制区域。", "Select an area of at least {0} × {0} pixels.", minimum),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!IsAreaAvailable(area, target.SelectedIndex > 0))
            {
                MessageBox.Show(this, Ui.T("显示器布局已改变，请重新选择录制区域。"), Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                target.SelectedIndex = 0;
                return;
            }
            DialogResult = choice;
        }

        internal static bool IsAreaAvailable(Rectangle area, bool exactDisplay)
        {
            using (PhysicalDesktop.Enter())
            {
                var current = PhysicalDesktop.DisplayBounds();
                if (exactDisplay) return Array.Exists(current, display => display == area);
                return PhysicalDesktop.VirtualBounds().Contains(area)
                    && Array.Exists(current, display => display.IntersectsWith(area));
            }
        }

        private string RegionLabel()
        {
            return selectedRegion.IsEmpty ? Ui.T("自定义区域") : Ui.Format("自定义区域 · {0} × {1}",
                "Custom area · {0} × {1}", selectedRegion.Width, selectedRegion.Height);
        }

        private void FitTargetLabels()
        {
            int width = 222;
            foreach (var item in target.Items)
                width = Math.Max(width, TextRenderer.MeasureText(item.ToString(), Font).Width + 42);
            target.Width = width;
            target.DropDownWidth = width;
        }

        private static int Limit(int index, int count) { return Math.Max(0, Math.Min(count - 1, index)); }
        private static ComboBox Choice() { return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 222 }; }
        private static Label LabelFor(string text)
        {
            return new Label { AutoSize = true, Text = Ui.T(text), Anchor = AnchorStyles.Left, Margin = new Padding(3, 3, 12, 3) };
        }
    }
}
