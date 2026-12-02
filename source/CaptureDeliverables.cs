using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private Note lastCaptured;
        private Process postCaptureProcess;

        private ToolStripMenuItem ReportMenu()
        {
            var root = new ToolStripMenuItem(Ui.T("生成图文报告"));
            root.DropDownItems.Add(Ui.T("故障报告"), null, delegate {
                CreateProjectReport("故障报告", "问题描述和影响", "复现步骤", "预期结果与实际结果");
            });
            root.DropDownItems.Add(Ui.T("图文教程"), null, delegate {
                CreateProjectReport("图文教程", "目标与准备工作", "操作步骤", "结果与注意事项");
            });
            root.DropDownItems.Add(Ui.T("需求文档"), null, delegate {
                CreateProjectReport("需求文档", "背景和目标", "需求与交互", "验收条件");
            });
            return root;
        }

        private void CreateProjectReport(string name, params string[] sections)
        {
            var selected = list.SelectedItems.Cast<Note>().Where(note => note.Kind == "图片").ToArray();
            var images = selected.Length != 0 ? selected
                : notebook.Notes.Where(note => note.FolderId == CurrentFolderId && note.Kind == "图片").ToArray();
            if (images.Length == 0) { Feedback(Ui.T("当前项目没有可导出的截图")); return; }
            try
            {
                if (images.Length * 2 + sections.Length + 1 > DocumentDraft.MaxBlocks)
                    throw new IOException(Ui.T("截图太多，请先选一部分再生成报告。"));
                var draft = new DocumentDraft { Title = Ui.T(name) + " · " + ProjectName(images[0]) };
                foreach (string section in sections)
                    draft.Blocks.Add(new DocumentBlock { Text = Ui.T(section) + Environment.NewLine });
                draft.Blocks.Add(new DocumentBlock { Text = Ui.T("附图") });
                long bytes = 0;
                foreach (var note in images)
                {
                    var photo = DocumentImage.FromNote(storage, note);
                    bytes += photo.Data.LongLength;
                    if (bytes > DocumentDraft.MaxImages) throw new IOException(Ui.T("截图太多，请先选一部分再生成报告。"));
                    draft.Blocks.Add(new DocumentBlock { Image = photo });
                    string text = storage.ReadRemark(note);
                    if (text.Length != 0) draft.Blocks.Add(new DocumentBlock { Text = text.Substring(0, Math.Min(text.Length, DocumentDraft.MaxBody)) });
                }
                OpenDocumentEditor();
                if (documentEditor != null) documentEditor.UseReport(draft);
            }
            catch (Exception error) { ReportFeatureError("report", Ui.T("无法生成报告。"), error); }
        }

        private bool ShowCaptureActions(Bitmap bitmap, CaptureTargets.Target source, Rectangle region)
        {
            Action<Note> next = null;
            bool copyOnly = false;
            using (var dialog = new IntegrationForm(Ui.T("截图后续操作"), Font, theme, 720, 190))
            {
                dialog.Notice(Ui.Format("当前项目 · {0}", "Current project · {0}", NameForProject(CurrentFolderId)));
                var copy = dialog.Button(Ui.T("仅复制"));
                copy.Click += delegate { copyOnly = true; dialog.DialogResult = DialogResult.OK; };
                AddChoice("保存到当前项目", null, dialog, action => next = action);
                AddChoice("保存并导出 ZIP", note => ExportCapturedItem(note, "zip"), dialog, action => next = action);
                AddChoice("保存并生成 Markdown", note => ExportCapturedItem(note, "md"), dialog, action => next = action);
                AddChoice("保存并运行脚本…", RunCaptureScript, dialog, action => next = action);
                dialog.AddClose();
                dialog.StartPosition = FormStartPosition.CenterScreen;
                if (dialog.ShowDialog() != DialogResult.OK) return false;
            }
            bool added = CompleteScreenshot(bitmap, source, region, !copyOnly);
            if (added && next != null) next(lastCaptured);
            return added;
        }

        private static void AddChoice(string name, Action<Note> execute, IntegrationForm dialog, Action<Action<Note>> choose)
        {
            dialog.Button(Ui.T(name)).Click += delegate { choose(execute); dialog.DialogResult = DialogResult.OK; };
        }

        private void ExportCapturedItem(Note note, string type, IWin32Window owner = null)
        {
            string name = Path.GetFileNameWithoutExtension(Storage.OriginalImageName(note));
            using (var picker = new SaveFileDialog { Filter = type.ToUpperInvariant() + " (*." + type + ")|*." + type,
                DefaultExt = type, AddExtension = true, FileName = Storage.FilePart(name) + "." + type })
            {
                if (picker.ShowDialog(owner ?? this) != DialogResult.OK) return;
                var inputs = storage.AllProtectedExportFiles(notebook);
                WriteReport(picker.FileName, type, inputs, () => {
                    if (type == "zip") storage.ExportProjectZip(picker.FileName, name, new[] { note });
                    else storage.ExportMarkdown(picker.FileName, name, new[] { note }, false);
                });
            }
        }

        private void RunCaptureScript(Note note)
        {
            if (postCaptureProcess != null && !postCaptureProcess.HasExited)
            { Feedback(Ui.T("上一个截图脚本仍在运行。")); return; }
            using (var picker = new OpenFileDialog { Title = Ui.T("选择要运行的 PowerShell 脚本"),
                Filter = "PowerShell (*.ps1)|*.ps1", CheckFileExists = true, Multiselect = false })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                if (!Path.GetExtension(picker.FileName).Equals(".ps1", StringComparison.OrdinalIgnoreCase)) return;
                var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    @"WindowsPowerShell\v1.0\powershell.exe");
                try
                {
                    if (postCaptureProcess != null) postCaptureProcess.Dispose();
                    var arguments = "-NoProfile -NonInteractive -File \"" + picker.FileName + "\" \"" + storage.ImagePath(note) + "\"";
                    var action = Process.Start(new ProcessStartInfo(executable, arguments) {
                        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(picker.FileName)
                    });
                    postCaptureProcess = action;
                    if (action == null) throw new InvalidOperationException();
                    action.Exited += delegate {
                        int exit;
                        try { exit = action.ExitCode; }
                        catch (InvalidOperationException) { return; }
                        if (!closing && !IsDisposed && IsHandleCreated)
                        {
                            try
                            {
                                BeginInvoke((MethodInvoker)delegate {
                                    if (Visible) Feedback(Ui.Format("脚本退出码 {0}", "Script exit code {0}", exit));
                                    else if (tray != null)
                                        tray.ShowBalloonTip(1800, Ui.T("随手夹"), Ui.Format("脚本退出码 {0}", "Script exit code {0}", exit), ToolTipIcon.Info);
                                });
                            }
                            catch (InvalidOperationException) { }
                        }
                    };
                    action.EnableRaisingEvents = true;
                    Feedback(Ui.T("已启动截图脚本。"));
                }
                catch (Exception error) { ReportFeatureError("capture-script", Ui.T("无法运行截图脚本。"), error); }
            }
        }
    }
}
