using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PocketNotes.Recorder;

namespace PocketNotes
{
    internal sealed class RegionRecorder : Form
    {
        private const int FrameInterval = 125, MaximumSeconds = 45, StopHotkey = 0x492;
        private const long MaximumFrameBytes = 192L * 1024 * 1024;
        private readonly Rectangle area;
        private readonly string destination;
        private readonly RecordingRecovery recovery;
        private readonly int delay;
        private readonly IntPtr previousWindow;
        private readonly NotifyIcon tray;
        private readonly TaskCompletionSource<bool> completion =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TextBox caption = new TextBox { MaxLength = 80, Width = 210 };
        private readonly CheckBox pointer = new CheckBox { AutoSize = true, Checked = true };
        private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(420, 0) };
        private readonly BubbleButton action = new BubbleButton("");
        private readonly BubbleButton cancel = new BubbleButton("");
        private readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer { Interval = 200 };
        private readonly Stopwatch elapsed = new Stopwatch();
        private volatile bool stop;
        private bool running, discard, hotkey;
        private CancellationTokenSource encoding;
        private TaskCompletionSource<bool> cancelPrompt;

        internal RegionRecorder(Rectangle area, string destination, Appearance theme, Font font, RecordingRecovery recovery,
            int delay = 3, IntPtr previousWindow = default(IntPtr))
        {
            this.area = area;
            this.destination = destination;
            this.recovery = recovery;
            this.delay = delay;
            this.previousWindow = previousWindow;
            Font = font;
            Text = Ui.T("区域录屏");
            Icon = AppIcon.Window;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            ShowInTaskbar = false;
            MaximizeBox = MinimizeBox = false;
            tray = new NotifyIcon { Icon = AppIcon.RecordingTray };
            tray.MouseClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left && running) Stop();
            };

            var layout = new BufferedFlowPanel {
                Padding = new Padding(12),
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false, AutoSize = true, Dock = DockStyle.Fill
            };
            status.Text = Ui.T("GIF 最长 45 秒，每秒 8 帧。");
            pointer.Text = Ui.T("突出显示鼠标位置");
            caption.AccessibleName = Ui.T("录屏字幕（可留空）");
            layout.Controls.Add(new Label { AutoSize = true, Text = caption.AccessibleName });
            layout.Controls.Add(caption);
            layout.Controls.Add(pointer);
            layout.Controls.Add(status);
            layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(420, 0),
                Text = Ui.T("录制时可单击通知区域的 GIF 图标，或按 Ctrl+Shift+F10 停止并保存。") });
            var actions = new BufferedFlowPanel { AutoSize = true, WrapContents = false };
            actions.Controls.Add(action);
            actions.Controls.Add(cancel);
            layout.Controls.Add(actions);
            Controls.Add(layout);
            action.Text = Ui.T("开始录屏");
            cancel.Text = Ui.T("取消");
            action.ApplyTheme(theme);
            cancel.ApplyTheme(theme);
            action.Click += delegate { if (running) Stop(); else StartRecording(); };
            cancel.Click += delegate { Close(); };
            CancelButton = cancel;
            cancel.DialogResult = DialogResult.None;
            clock.Tick += delegate {
                TrayStatus(Ui.Format("GIF {0:00} 秒 · 点击停止", "GIF {0:00} s · Click to stop", Math.Min(MaximumSeconds, elapsed.Elapsed.TotalSeconds)));
            };
            Shown += delegate { theme.Apply(this); };
            WindowSizing.FitContent(this, layout);
        }

        internal Task<bool> Run()
        {
            Show();
            return completion.Task;
        }

        private void TrayStatus(string message)
        {
            tray.Text = message.Length <= 63 ? message : message.Substring(0, 63);
        }

        private async void StartRecording()
        {
            string id = Guid.NewGuid().ToString("N");
            string staging = null, completed = null, marker = null;
            FileStream stagingLease = null;
            string text = caption.Text.Trim();
            bool showPointer = pointer.Checked;
            bool saved = false, sizeLimitReached = false, finish = false;
            discard = stop = false;
            running = true;
            action.Text = Ui.T("停止并保存");
            cancel.Text = Ui.T("取消");
            caption.Enabled = pointer.Enabled = false;
            try
            {
                staging = recovery.CreateGifStaging(id, out stagingLease);
                hotkey = Native.RegisterHotKey(Handle, StopHotkey, 0x4006, (uint)Keys.F10);
                TrayStatus(Ui.T("GIF · 点击停止并保存"));
                tray.Visible = true;
                // Hide the window completely so neither its pixels nor its hit area can enter the recording.
                Hide();
                using (PhysicalDesktop.Enter()) RecorderNative.RestoreRecordingFocus(area, previousWindow, preferTarget: true);
                for (int seconds = delay; seconds > 0 && !stop; seconds--)
                {
                    TrayStatus(Ui.Format("GIF {0} 秒后开始 · 点击取消", "GIF starts in {0} s · Click to cancel", seconds));
                    await Task.Delay(1000);
                }
                if (delay == 0) await Task.Delay(250);
                TrayStatus(Ui.T("GIF · 点击停止并保存"));
                elapsed.Restart();
                clock.Start();
                Size size = FrameSize(area.Size);
                var frames = stop ? new List<RecordingFrame>() :
                    await Task.Run(() => ReadFrames(staging, area, size, text, showPointer, () => stop, out sizeLimitReached));
                ReleaseCaptureControls();
                action.Enabled = false;
                if (!discard && frames.Count != 0)
                {
                    string fileName = "PocketNotes_" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss") + "_" + id + ".gif";
                    status.Text = Ui.T(sizeLimitReached ? "录制达到容量上限，正在生成已录制的片段…" : "正在生成录屏文件…");
                    cancel.Text = Ui.T("取消生成");
                    Show();
                    using (encoding = new CancellationTokenSource())
                    {
                        var token = encoding.Token;
                        try
                        {
                            var job = Task.Run(() => EncodeWithRecovery(fileName, size, frames, token, out marker));
                            await Task.WhenAny(job);
                            // MessageBox pumps UI messages, so wait for an open discard prompt before saving.
                            if (cancelPrompt != null) await cancelPrompt.Task;
                            completed = await job;
                            token.ThrowIfCancellationRequested();
                        }
                        finally { encoding = null; }
                    }
                    cancel.Enabled = false;
                    saved = await SaveCompleted(completed, sizeLimitReached, marker != null);
                    if (saved && sizeLimitReached)
                        MessageBox.Show(this, Ui.T("录制达到容量上限。已保存自动停止前的片段。"),
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                finish = true;
            }
            catch (OperationCanceledException)
            {
                DeleteRecordingFile(completed);
                recovery.Forget(marker);
                finish = true;
            }
            catch (Exception error)
            {
                FeatureLog.Write("recording", error.ToString());
                status.Text = completed == null ? Ui.T("无法生成录屏文件。") + " " + error.Message :
                    RecoveryMessage(completed, sizeLimitReached, marker != null);
                action.Text = Ui.T("开始录屏");
                cancel.Text = Ui.T("关闭");
                caption.Enabled = pointer.Enabled = action.Enabled = cancel.Enabled = true;
                if (!Visible) Show();
            }
            finally
            {
                ReleaseCaptureControls();
                if (saved)
                {
                    DeleteRecordingFile(completed);
                    recovery.Forget(marker);
                }
                if (stagingLease != null) stagingLease.Dispose();
                recovery.CleanGifStaging(staging);
                running = false;
            }
            if (finish)
            {
                completion.TrySetResult(saved);
                Close();
            }
        }

        private void ReleaseCaptureControls()
        {
            clock.Stop();
            tray.Visible = false;
            if (hotkey && IsHandleCreated) Native.UnregisterHotKey(Handle, StopHotkey);
            hotkey = false;
        }

        private string EncodeWithRecovery(string fileName, Size size, IList<RecordingFrame> frames,
            CancellationToken cancellation, out string marker)
        {
            marker = null;
            try { return EncodeInFolder(recovery.PrepareRoot(), fileName, size, frames, cancellation, out marker); }
            catch (IOException error) { FeatureLog.Write("recording", error.Message); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("recording", error.Message); }
            cancellation.ThrowIfCancellationRequested();
            return EncodeInFolder(Path.GetDirectoryName(destination), fileName, size, frames, cancellation, out marker);
        }

        private string EncodeInFolder(string folder, string fileName, Size size, IList<RecordingFrame> frames,
            CancellationToken cancellation, out string marker)
        {
            string clip = Path.Combine(folder, fileName);
            marker = recovery.Track(clip);
            try
            {
                RecordingFile.SaveGif(clip, size, frames, cancellation);
                return clip;
            }
            catch
            {
                recovery.Forget(marker);
                marker = null;
                throw;
            }
        }

        internal static void CopyCompleted(string completed, string path)
        {
            if (String.Equals(Path.GetFullPath(completed), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                throw new IOException(Ui.T("请选择恢复文件以外的保存位置。"));
            AtomicFile.Write(path, temporary => File.Copy(completed, temporary));
        }

        private async Task<bool> SaveCompleted(string completed, bool sizeLimitReached, bool hasRecoveryEntry)
        {
            string path = destination;
            while (true)
            {
                status.Text = Ui.T("正在保存录屏文件…");
                try
                {
                    string selected = path;
                    await Task.Run(() => CopyCompleted(completed, selected));
                }
                catch (Exception error)
                {
                    FeatureLog.Write("recording", error.ToString());
                    var choice = MessageBox.Show(this, Ui.T("无法保存到所选位置。") + Environment.NewLine + error.Message +
                        Environment.NewLine + Environment.NewLine + RecoveryMessage(completed, sizeLimitReached, hasRecoveryEntry) +
                        Environment.NewLine + Environment.NewLine + Ui.T("要换个位置保存吗？"),
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (choice != DialogResult.Yes) return false;
                    path = PickNewDestination(path);
                    if (path == null) return false;
                    continue;
                }
                return true;
            }
        }

        private string PickNewDestination(string previous)
        {
            const string extension = ".gif";
            using (var picker = new SaveFileDialog {
                Title = Ui.T("选择新的录屏保存位置"),
                Filter = "GIF (*.gif)|*.gif",
                DefaultExt = extension.Substring(1), AddExtension = true, FileName = Path.GetFileName(previous)
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return null;
                string path = picker.FileName;
                if (!String.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
                {
                    path = Path.ChangeExtension(path, extension);
                    if (File.Exists(path) && MessageBox.Show(this, Ui.T("文件已存在。覆盖吗？"), Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return null;
                }
                return path;
            }
        }

        private static string RecoveryMessage(string completed, bool sizeLimitReached, bool hasRecoveryEntry)
        {
            string message = Ui.T("已保留可播放的录屏文件。恢复位置：") + Environment.NewLine + completed;
            if (hasRecoveryEntry)
                message += Environment.NewLine + Ui.T("可在「截图工具 → 录屏恢复」中找回这段录屏。");
            return sizeLimitReached ? Ui.T("录制达到容量上限，已自动停止。") + Environment.NewLine + message : message;
        }

        private static void DeleteRecordingFile(string path)
        {
            if (path == null) return;
            try { File.Delete(path); }
            catch (IOException error) { FeatureLog.Write("recording", error.Message); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("recording", error.Message); }
        }

        private void Stop() { stop = true; action.Enabled = false; }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == StopHotkey && running)
            {
                Stop();
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (running)
            {
                e.Cancel = true;
                if (encoding != null) ConfirmCancelEncoding();
                else if (cancel.Enabled) { discard = true; Stop(); }
            }
            base.OnFormClosing(e);
        }

        private void ConfirmCancelEncoding()
        {
            if (cancelPrompt != null || encoding.IsCancellationRequested) return;
            var prompt = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancelPrompt = prompt;
            try
            {
                if (MessageBox.Show(this, Ui.T("要取消生成并放弃这段录屏吗？"), Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                {
                    encoding.Cancel();
                    cancel.Enabled = false;
                    status.Text = Ui.T("正在取消生成…");
                }
            }
            finally
            {
                cancelPrompt = null;
                prompt.SetResult(true);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                ReleaseCaptureControls();
                clock.Dispose();
                tray.Dispose();
                completion.TrySetResult(false);
            }
            base.Dispose(disposing);
        }

        internal static Size FrameSize(Size area)
        {
            double scale = Math.Min(1, Math.Min(960d / area.Width, 720d / area.Height));
            return new Size(Math.Max(2, (int)(area.Width * scale) & ~1), Math.Max(2, (int)(area.Height * scale) & ~1));
        }

        internal static List<RecordingFrame> ReadFrames(string directory, Rectangle area, Size size, string caption,
            bool showPointer, Func<bool> stopRequested)
        {
            bool sizeLimitReached;
            return ReadFrames(directory, area, size, caption, showPointer, stopRequested, out sizeLimitReached);
        }

        internal static List<RecordingFrame> ReadFrames(string directory, Rectangle area, Size size, string caption,
            bool showPointer, Func<bool> stopRequested, out bool sizeLimitReached, long maximumBytes = MaximumFrameBytes)
        {
            var frames = new List<RecordingFrame>();
            sizeLimitReached = false;
            using (PhysicalDesktop.Enter())
            using (var desktop = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb))
            using (var output = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb))
            using (var capture = Graphics.FromImage(desktop))
            using (var canvas = Graphics.FromImage(output))
            using (var captionFont = new Font("Segoe UI", Math.Max(12, Math.Min(24, size.Height / 19)), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var pointerPen = new Pen(Color.FromArgb(240, 255, 205, 53), 3))
            using (var captionBackground = new SolidBrush(Color.FromArgb(210, 20, 26, 35)))
            {
                canvas.InterpolationMode = InterpolationMode.HighQualityBilinear;
                canvas.SmoothingMode = SmoothingMode.AntiAlias;
                var slot = new Rectangle(Point.Empty, size);
                var imageArea = Motion.FitImage(area.Size, slot);
                var clock = Stopwatch.StartNew();
                long previous = 0;
                long totalBytes = 0;
                while (!stopRequested() && clock.ElapsedMilliseconds < MaximumSeconds * 1000)
                {
                    long capturedAt = clock.ElapsedMilliseconds;
                    capture.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
                    if (imageArea != slot) canvas.Clear(Color.Black);
                    canvas.DrawImage(desktop, imageArea);
                    Point p = Cursor.Position;
                    if (showPointer && area.Contains(p))
                    {
                        float x = imageArea.Left + (p.X - area.Left) * imageArea.Width / (float)area.Width;
                        float y = imageArea.Top + (p.Y - area.Top) * imageArea.Height / (float)area.Height;
                        canvas.DrawEllipse(pointerPen, x - 8, y - 8, 16, 16);
                    }
                    if (caption.Length != 0 && size.Height >= 40 && size.Width >= 50)
                    {
                        var box = new RectangleF(0, size.Height - captionFont.Height - 12, size.Width, captionFont.Height + 12);
                        canvas.FillRectangle(captionBackground, box);
                        using (var format = new StringFormat {
                            Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
                            Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap
                        }) canvas.DrawString(caption, captionFont, Brushes.White, box, format);
                    }
                    if (frames.Count != 0)
                        frames[frames.Count - 1].Milliseconds = (int)Math.Max(1, capturedAt - previous);
                    previous = capturedAt;
                    string path = Path.Combine(directory, frames.Count.ToString("D4") + ".png");
                    output.Save(path, ImageFormat.Png);
                    totalBytes += new FileInfo(path).Length;
                    frames.Add(new RecordingFrame { Path = path, Milliseconds = FrameInterval });
                    if (totalBytes >= maximumBytes)
                    {
                        sizeLimitReached = true;
                        break;
                    }
                    int pause = (int)(capturedAt + FrameInterval - clock.ElapsedMilliseconds);
                    if (pause > 0) Thread.Sleep(pause);
                }
            }
            return frames;
        }
    }

    internal sealed partial class MainWindow
    {
        private async Task RecordGif(Rectangle area, int delay, IntPtr previous)
        {
            using (var picker = new SaveFileDialog {
                Title = Ui.T("区域录屏"),
                Filter = "GIF (*.gif)|*.gif", AddExtension = true,
                DefaultExt = "gif", FileName = "PocketNotes_" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss")
            })
            {
                if (picker.ShowDialog() != DialogResult.OK) return;
                const string extension = ".gif";
                string path = picker.FileName;
                if (!String.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
                {
                    path = Path.ChangeExtension(path, extension);
                    if (File.Exists(path) && MessageBox.Show(Ui.T("文件已存在。覆盖吗？"), Ui.T("区域录屏"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                }
                using (var recorder = new RegionRecorder(area, path, theme, Font, new RecordingRecovery(storage.DataFolder), delay, previous))
                    if (await recorder.Run())
                        tray.ShowBalloonTip(1800, Ui.T("随手夹"), Ui.T("录屏已保存"), ToolTipIcon.Info);
            }
        }
    }
}
