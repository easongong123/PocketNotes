using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using PocketNotes.Recorder;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private async void StartRecorder()
        {
            if (!CanRunDesktopCommand() || paletteOpen) return;
            captureReopen = Visible && WindowState != FormWindowState.Minimized;
            if (preview != null) preview.Close();
            if (captureReopen) { RememberView(); FinishHiding(); }
            capturing = true;
            if (ball != null) ball.Hide();
            try
            {
                await Task.Delay(180);
                await RunRecorder(null);
            }
            catch (Exception error) { ReportFeatureError("recording", Ui.T("无法开始录制。"), error); }
            finally { FinishCaptureSession(false); }
        }

        private async Task RunRecorder(Rectangle? initialArea)
        {
            Rectangle area;
            int delay;
            bool gif;
            RecordingSession session = null;
            IntPtr previous = RecorderNative.GetForegroundWindow();
            using (PhysicalDesktop.Enter())
            using (var options = new RecorderOptions(initialArea, notebook, theme, Font))
            {
                var choice = options.ShowDialog();
                if (choice != DialogResult.OK && choice != DialogResult.Retry) return;
                gif = choice == DialogResult.Retry;
                area = options.Area;
                notebook.RecorderDelay = options.DelayIndex;
                delay = options.Delay;
                if (!gif)
                {
                    area.Width &= ~1;
                    area.Height &= ~1;
                    notebook.RecorderRate = options.RateIndex;
                    notebook.RecorderQuality = options.QualityIndex;
                    notebook.RecorderCursor = options.Pointer;
                    Save(true);
                    string path = PickVideoDestination();
                    if (path == null) return;
                    session = new RecordingSession(area, options.Fps, options.Bitrate(area), options.Pointer, path,
                        new RecordingRecovery(storage.DataFolder));
                }
                else Save(true);
            }
            if (gif)
            {
                await RecordGif(area, delay, previous);
                return;
            }
            using (session)
            {
                RecorderProgress progress;
                Task<RecordingResult> pending;
                using (PhysicalDesktop.Enter())
                    progress = new RecorderProgress(session, area, delay, theme, Font);
                using (progress)
                {
                    using (PhysicalDesktop.Enter())
                    {
                        RecorderNative.RestoreRecordingFocus(area, previous);
                        pending = progress.Run();
                    }
                    var result = await pending;
                    if (result != null && !result.Cancelled) ShowRecordingResult(result);
                }
            }
        }

        private static string PickVideoDestination()
        {
            using (var picker = new SaveFileDialog {
                Title = Ui.T("选择录屏保存位置"), Filter = "MP4 (*.mp4)|*.mp4", AddExtension = true,
                DefaultExt = "mp4", OverwritePrompt = false,
                FileName = "PocketNotes_" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss")
            })
            {
                while (picker.ShowDialog() == DialogResult.OK)
                {
                    string path = Path.ChangeExtension(picker.FileName, ".mp4");
                    if (!File.Exists(path) && !Directory.Exists(path)) return path;
                    MessageBox.Show(Ui.T("这个文件名已被占用，请换一个。"), Ui.T("随手录"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    string stem = Path.GetFileNameWithoutExtension(path);
                    string candidate;
                    int index = 2;
                    do { candidate = Path.Combine(Path.GetDirectoryName(path), stem + "_" + index++ + ".mp4"); }
                    while (File.Exists(candidate) || Directory.Exists(candidate));
                    picker.FileName = candidate;
                }
                return null;
            }
        }

        private void ShowRecordingResult(RecordingResult result)
        {
            string caption = Ui.T("随手录");
            string path = result.Success ? result.Path : result.PartialPath;
            string text = result.Success ? Ui.T("录屏已保存") + Environment.NewLine +
                Ui.Format("{0:0.0} 秒 · {1} 帧 · {2:0.0} MB", "{0:0.0} s · {1} frames · {2:0.0} MB",
                    result.Seconds, result.Frames, result.Bytes / 1048576.0)
                : Ui.T("录制未能完成。") + Environment.NewLine + result.Error;
            if (!String.IsNullOrEmpty(path))
            {
                if (!result.Success)
                    text += Environment.NewLine + Environment.NewLine + Ui.T(result.Finalized
                        ? "已保留可播放的录屏文件。恢复位置：" : "已保留录制中断时写入的文件。");
                text += Environment.NewLine + path + Environment.NewLine + Environment.NewLine + Ui.T("打开所在文件夹吗？");
                if (MessageBox.Show(text, caption, MessageBoxButtons.YesNo,
                    result.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning) == DialogResult.Yes)
                    try { Process.Start(new ProcessStartInfo(Path.GetDirectoryName(path)) { UseShellExecute = true }); }
                    catch (Exception error) { ReportFeatureError("recording", Ui.T("无法打开文件夹。"), error); }
            }
            else MessageBox.Show(text, caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void CheckRecordingRecovery()
        {
            var recovery = new RecordingRecovery(storage.DataFolder);
            recovery.CleanInterruptedGifFrames();
            if (recovery.Entries().Count > 0)
                tray.ShowBalloonTip(4500, Text, Ui.T("有未处理的录屏恢复记录。可从菜单打开「录屏恢复」。"), ToolTipIcon.Info);
        }

        private void ShowRecordingRecovery()
        {
            if (!CanRunDesktopCommand()) return;
            var recovery = new RecordingRecovery(storage.DataFolder);
            using (var dialog = new IntegrationForm(Ui.T("录屏恢复"), Font, theme, 680, 400))
            {
                var list = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, IntegralHeight = false };
                var path = dialog.TextField(Ui.T("录屏文件"), "");
                path.ReadOnly = true;
                dialog.Notice(Ui.T("中途退出留下的 MP4 可能不完整。可打开所在文件夹查看。清除记录会保留文件。"));
                foreach (var entry in recovery.Entries()) list.Items.Add(entry);
                dialog.Body(list);
                var open = dialog.Button(Ui.T("打开所在文件夹"));
                var forget = dialog.Button(Ui.T("清除记录"));
                Action refresh = delegate {
                    var selected = list.SelectedItem as RecordingRecovery.Entry;
                    open.Enabled = forget.Enabled = selected != null;
                    path.Text = selected == null ? "" : selected.Clip;
                    dialog.Status(list.Items.Count == 0 ? Ui.T("没有录屏恢复记录。") : "");
                };
                list.SelectedIndexChanged += delegate { refresh(); };
                open.Click += delegate {
                    var selected = list.SelectedItem as RecordingRecovery.Entry;
                    if (selected == null) return;
                    try
                    {
                        string directory = Path.GetDirectoryName(selected.Clip);
                        if (!Directory.Exists(directory)) { dialog.Status(Ui.T("目前无法打开这个文件夹。")); return; }
                        Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
                        dialog.Status(File.Exists(selected.Clip) ? "" : Ui.T("这个录屏文件已被移动、删除或尚未生成。"));
                    }
                    catch (Exception error) { dialog.Status(error.Message); }
                };
                forget.Click += delegate {
                    var selected = list.SelectedItem as RecordingRecovery.Entry;
                    if (selected == null) return;
                    if (!recovery.Forget(selected.Marker)) { dialog.Status(Ui.T("无法清除录屏恢复记录。")); return; }
                    int index = list.SelectedIndex;
                    list.Items.RemoveAt(index);
                    if (list.Items.Count > 0) list.SelectedIndex = Math.Min(index, list.Items.Count - 1);
                    refresh();
                };
                dialog.AddClose();
                if (list.Items.Count > 0) list.SelectedIndex = 0;
                refresh();
                Motion.ShowDialog(dialog, Visible ? (IWin32Window)this : null);
            }
        }
    }
}
