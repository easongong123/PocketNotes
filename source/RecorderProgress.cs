using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PocketNotes.Recorder
{
    internal sealed class RecorderProgress : Form
    {
        private const int StopKey = 1, PauseKey = 2, HotkeyMessage = 0x0312;
        private readonly RecordingSession session;
        private readonly Rectangle area;
        private readonly Label status = new Label { Width = 190, Height = 32, TextAlign = ContentAlignment.MiddleLeft };
        private readonly BubbleButton pause = new BubbleButton("");
        private readonly BubbleButton stop = new BubbleButton("");
        private readonly Timer countdown = new Timer { Interval = 1000 };
        private readonly ContextMenuStrip recordingMenu = new ContextMenuStrip();
        private readonly NotifyIcon tray;
        private readonly ToolStripItem trayPause, trayStop, trayStatus;
        private readonly TaskCompletionSource<RecordingResult> completed =
            new TaskCompletionSource<RecordingResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        private int seconds;
        private bool started, stopping, finished, stopKeyReady, pauseKeyReady, barHidden;
        private bool excluded;
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                const int NoActivate = 0x08000000;
                var parameters = base.CreateParams;
                parameters.ExStyle |= NoActivate;
                return parameters;
            }
        }

        internal RecorderProgress(RecordingSession session, Rectangle area, int delay, Appearance theme, Font font)
        {
            this.session = session;
            this.area = area;
            seconds = delay;
            Text = Ui.T("随手录");
            Icon = AppIcon.Window;
            Font = font;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            AutoScaleMode = AutoScaleMode.Font;
            TopMost = true;
            ShowInTaskbar = false;
            var panel = new BufferedFlowPanel { Dock = DockStyle.Fill, WrapContents = false, AutoSize = true, Padding = new Padding(7) };
            panel.Controls.Add(status);
            panel.Controls.Add(pause);
            panel.Controls.Add(stop);
            Controls.Add(panel);
            pause.Text = Ui.T("暂停录制");
            FitButton(pause, Ui.T("继续录制"));
            pause.Enabled = false;
            stop.Text = Ui.T("取消");
            FitButton(stop, Ui.T("停止并保存"));
            status.AutoEllipsis = true;
            status.Width = Math.Max(status.Width, TextRenderer.MeasureText(
                Ui.Format("{0} 秒后开始录制", "Recording starts in {0} s", 9), Font).Width + 8);
            stop.Click += delegate { StopRecording(); };
            pause.Click += delegate { TogglePause(); };
            trayStatus = recordingMenu.Items.Add(Text);
            trayStatus.Enabled = false;
            recordingMenu.Items.Add(new ToolStripSeparator());
            trayStop = recordingMenu.Items.Add(Ui.T("取消"), null, delegate { StopRecording(); });
            trayPause = recordingMenu.Items.Add(Ui.T("暂停录制"), null, delegate { TogglePause(); });
            trayPause.Enabled = false;
            theme.ApplyMenu(recordingMenu);
            tray = new NotifyIcon { Icon = AppIcon.Tray, Text = Text, ContextMenuStrip = recordingMenu };
            tray.DoubleClick += delegate { ShowTrayStatus(status.Text); };
            countdown.Tick += delegate {
                if (--seconds == 0) StartRecording();
                else ShowCountdown();
            };
            session.Updated += OnStats;
            session.Finished += OnFinished;
            theme.Apply(this);
            WindowSizing.FitContent(this, panel);
        }

        private void FitButton(Button button, string alternate)
        {
            button.AutoSize = false;
            button.Size = new Size(Math.Max(TextRenderer.MeasureText(button.Text, Font).Width,
                TextRenderer.MeasureText(alternate, Font).Width) + 22, 32);
        }

        internal Task<RecordingResult> Run()
        {
            PerformLayout();
            IntPtr handle = Handle;
            var work = PhysicalDesktop.WorkArea(area);
            Rectangle place;
            bool outside = TryPlace(work, out place);
            foreach (var other in PhysicalDesktop.WorkAreas())
            {
                if (outside) break;
                outside = TryPlace(other, out place);
            }
            if (!outside)
            {
                place = new Rectangle(work.Right - Width - 12, work.Top + 12, Width, Height);
            }
            Bounds = place;
            excluded = RecorderNative.ExcludeFromCapture(handle);
            barHidden = !outside && !excluded;
            stopKeyReady = Native.RegisterHotKey(handle, StopKey, 0x4000, (uint)Keys.F9);
            pauseKeyReady = Native.RegisterHotKey(handle, PauseKey, 0x4000, (uint)Keys.F10);
            tray.Visible = true;
            if (seconds == 0) StartRecording();
            else { ShowCountdown(); countdown.Start(); }
            if (!finished && !barHidden) Show();
            return completed.Task;
        }

        private bool TryPlace(Rectangle work, out Rectangle place)
        {
            const int gap = 12;
            int right = work.Right - Width - gap;
            var candidates = new[] {
                new Point(area.Right + gap, area.Top), new Point(area.Left - Width - gap, area.Top),
                new Point(area.Left, area.Bottom + gap), new Point(area.Left, area.Top - Height - gap),
                new Point(right, work.Top + gap), new Point(work.Left + gap, work.Top + gap),
                new Point(right, work.Bottom - Height - gap), new Point(work.Left + gap, work.Bottom - Height - gap)
            };
            foreach (Point point in candidates)
            {
                place = new Rectangle(point, Size);
                if (work.Contains(place) && !place.IntersectsWith(area)) return true;
            }
            place = Rectangle.Empty;
            return false;
        }

        private void ShowCountdown()
        {
            SetStatus(Ui.Format("{0} 秒后开始录制", "Recording starts in {0} s", seconds));
        }

        private void SetStatus(string message)
        {
            status.Text = trayStatus.Text = message;
        }

        private void ShowTrayStatus(string message)
        {
            tray.ShowBalloonTip(3000, Text, message, ToolTipIcon.Info);
        }

        private void StartRecording()
        {
            countdown.Stop();
            SetStatus(Ui.T("正在录制…"));
            stop.Text = trayStop.Text = Ui.T("停止并保存");
            pause.Enabled = trayPause.Enabled = true;
            try
            {
                session.Start();
                started = true;
                if (barHidden || !stopKeyReady || !pauseKeyReady)
                    ShowTrayStatus(Ui.T("录制控制也可在任务栏通知区域打开。"));
            }
            catch (Exception error)
            {
                FeatureLog.Write("recording", error.ToString());
                Complete(new RecordingResult { Error = error.Message });
            }
        }

        private void StopRecording()
        {
            if (finished || stopping) return;
            if (!started)
            {
                Complete(null);
                return;
            }
            stopping = true;
            SetStatus(Ui.T("正在保存录屏文件…"));
            stop.Enabled = pause.Enabled = trayStop.Enabled = trayPause.Enabled = false;
            session.Stop();
            if (barHidden) ShowTrayStatus(status.Text);
        }

        private void TogglePause()
        {
            if (!started || stopping) return;
            session.TogglePause();
            pause.Text = trayPause.Text = Ui.T(session.IsPaused ? "继续录制" : "暂停录制");
            SetStatus(Ui.T(session.IsPaused ? "录制已暂停" : "正在录制…"));
        }

        private void OnStats(object sender, RecordingStats stats)
        {
            Queue(delegate {
                if (stopping || finished || session.IsPaused) return;
                SetStatus(TimeSpan.FromSeconds(stats.Seconds).ToString(@"hh\:mm\:ss") +
                    " · " + (stats.Bytes / 1048576.0).ToString("0.0") + " MB");
            });
        }

        private void OnFinished(object sender, RecordingResult result)
        {
            Queue(delegate { Complete(result); });
        }

        private void Complete(RecordingResult result)
        {
            finished = true;
            countdown.Stop();
            tray.Visible = false;
            Hide();
            completed.TrySetResult(result);
        }

        private void Queue(MethodInvoker update)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(update); }
            catch (InvalidOperationException) { }
        }

        protected override void WndProc(ref Message message)
        {
            if (!excluded && WindowSizing.KeepOutsideCapture(ref message, Bounds, area)) return;
            if (message.Msg == 0x0021) // WM_MOUSEACTIVATE
            {
                message.Result = new IntPtr(3); // MA_NOACTIVATE
                return;
            }
            if (message.Msg == HotkeyMessage)
            {
                int key = message.WParam.ToInt32();
                if (key == StopKey) { StopRecording(); return; }
                if (key == PauseKey) { TogglePause(); return; }
            }
            base.WndProc(ref message);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (finished) return;
            e.Cancel = true;
            StopRecording();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (stopKeyReady) Native.UnregisterHotKey(Handle, StopKey);
            if (pauseKeyReady) Native.UnregisterHotKey(Handle, PauseKey);
            stopKeyReady = pauseKeyReady = false;
            base.OnHandleDestroyed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                session.Updated -= OnStats;
                session.Finished -= OnFinished;
                countdown.Dispose();
                tray.Dispose();
                recordingMenu.Dispose();
                completed.TrySetResult(null);
            }
            base.Dispose(disposing);
        }
    }
}
