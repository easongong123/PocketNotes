using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private bool paletteOpen;

        private sealed class PaletteItem
        {
            internal string Label;
            internal Action Run;
            public override string ToString() { return Label; }
        }

        private sealed class PaletteWindow : Form
        {
            internal Func<Keys, bool> HandleKey;

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                if (MicaSupported && !SystemInformation.HighContrast)
                {
                    int backdrop = 3; // DWMSBT_TRANSIENTWINDOW (Desktop Acrylic).
                    NativeBackdrop.SetWindow(Handle, 38, ref backdrop, sizeof(int));
                }
            }

            protected override bool ProcessCmdKey(ref Message message, Keys keyData)
            {
                return (HandleKey != null && HandleKey(keyData)) || base.ProcessCmdKey(ref message, keyData);
            }
        }

        private void OpenCommandPalette()
        {
            if (paletteOpen || capturing || closing || !CanRunDesktopCommand()) return;
            paletteOpen = true;
            PaletteItem chosen = null;
            try
            {
                using (var palette = new PaletteWindow {
                    Text = Ui.T("命令面板"), Font = Font, AutoScaleMode = AutoScaleMode.Dpi,
                    FormBorderStyle = FormBorderStyle.SizableToolWindow, ShowInTaskbar = false, TopMost = true,
                    StartPosition = FormStartPosition.Manual, ClientSize = new Size(620, 295), Padding = new Padding(12),
                    MinimumSize = new Size(375, 200),
                    KeyPreview = true, Icon = AppIcon.Window
                })
                {
                    var searchBox = new TextBox { AccessibleName = Ui.T("搜索或输入命令") };
                    var frame = new RoundedField(searchBox) { Dock = DockStyle.Top };
                    var listBox = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false,
                        AccessibleName = Ui.T("搜索结果") };
                    var hint = new Label { Dock = DockStyle.Bottom, AutoEllipsis = true, Height = 26,
                        Padding = new Padding(0, 6, 0, 0), Text = Ui.T("↑ ↓ 选择 · Enter 打开 · > 命令 · Esc 关闭") };
                    palette.Controls.Add(listBox);
                    palette.Controls.Add(hint);
                    palette.Controls.Add(frame);
                    var area = Screen.FromPoint(Cursor.Position).WorkingArea;
                    palette.Location = new Point(area.Left + (area.Width - palette.Width) / 2, area.Top + (area.Height - palette.Height) / 2);
                    Action refresh = delegate {
                        string term = searchBox.Text.Trim();
                        var prior = listBox.SelectedItem as PaletteItem;
                        var items = term.StartsWith(">", StringComparison.Ordinal)
                            ? FindCommands(term.Substring(1).Trim()) : FindPaletteNotes(term);
                        listBox.BeginUpdate();
                        try
                        {
                            listBox.Items.Clear();
                            listBox.Items.AddRange(items.Take(100).ToArray());
                            if (listBox.Items.Count > 0)
                            {
                                int index = prior == null ? -1 : listBox.FindStringExact(prior.Label);
                                listBox.SelectedIndex = Math.Max(0, index);
                            }
                        }
                        finally { listBox.EndUpdate(); }
                    };
                    Action choose = delegate {
                        chosen = listBox.SelectedItem as PaletteItem;
                        if (chosen != null) palette.DialogResult = DialogResult.OK;
                    };
                    searchBox.TextChanged += delegate { refresh(); };
                    listBox.DoubleClick += delegate { choose(); };
                    palette.HandleKey = delegate(Keys key) {
                        if (key == Keys.Escape) palette.DialogResult = DialogResult.Cancel;
                        else if (key == Keys.Enter) choose();
                        else if (listBox.Items.Count != 0 && (key == Keys.Up || key == Keys.Down))
                            listBox.SelectedIndex = Math.Max(0, Math.Min(listBox.Items.Count - 1,
                                listBox.SelectedIndex + (key == Keys.Up ? -1 : 1)));
                        else return false;
                        return true;
                    };
                    theme.Apply(palette);
                    hint.ForeColor = theme.Muted;
                    palette.ActiveControl = searchBox;
                    refresh();
                    ImageTextChanged += refresh;
                    try { palette.ShowDialog(); }
                    finally { ImageTextChanged -= refresh; }
                }
            }
            finally { paletteOpen = false; }
            if (chosen != null) chosen.Run();
        }

        private IEnumerable<PaletteItem> FindPaletteNotes(string query)
        {
            foreach (var note in notebook.Notes.OrderByDescending(item => item.Created))
            {
                if (query.Length != 0 && !MatchesSearch(note, query)) continue;
                var folder = notebook.Folders.Find(item => item.Id == note.FolderId);
                string summary = ImageTextMatch(note, query) ?? (note.Kind == "图片" ? Storage.OriginalImageName(note) : note.Text);
                summary = (summary ?? "").Replace('\r', ' ').Replace('\n', ' ');
                if (summary.Length > 140) summary = summary.Substring(0, 140) + "…";
                yield return new PaletteItem { Label = (folder == null ? Ui.T("收件箱") : folder.Name) + " · " + summary,
                    Run = delegate {
                        var current = notebook.Notes.Find(item => item.Id == note.Id);
                        if (current == null) return;
                        ShowWindow();
                        if (CurrentFolderId != current.FolderId) RefreshFolders(current.FolderId);
                        ClearSearch();
                        RefreshList(current);
                        if (current.Kind == "图片") OpenImageWithTextHit(current, query);
                        else OpenNote(current);
                    } };
            }
        }

        private IEnumerable<PaletteItem> FindCommands(string query)
        {
            return new[] {
                PaletteCommand("截图", "Capture", StartCapture, false),
                PaletteCommand("延时截图 3 秒", "Capture after 3 seconds", () => StartCaptureAfter(3), false),
                PaletteCommand("截图历史", "Screenshot history", ShowCaptureHistory),
                PaletteCommand("取色收藏", "Saved colors", OpenColorCollection),
                PaletteCommand("对比两张所选截图", "Compare two selected screenshots", CompareSelection),
                PaletteCommand("导出 ZIP", "Export ZIP", () => ExportProject("zip")),
                PaletteCommand("导出 PDF", "Export PDF", () => ExportProject("pdf")),
                PaletteCommand("导出 Markdown", "Export Markdown", () => ExportProject("md")),
                PaletteCommand("切换暗色主题", "Switch to dark theme", () => ChangeTheme(Appearance.FromId("mono"))),
                PaletteCommand("切换亮色主题", "Switch to light theme", () => ChangeTheme(Appearance.FromId(Appearance.DefaultId))),
                PaletteCommand("打开回收站", "Open Trash", OpenTrash),
                PaletteCommand("清空回收站", "Empty Trash", EmptyTrash),
                PaletteCommand("AI 解析设置", "AI settings", ConfigureVision),
                PaletteCommand("立即同步", "Sync now", () => StartWebDavSync(true))
            }.Where(item => Contains(item.Label, query));
        }

        private PaletteItem PaletteCommand(string chinese, string english, Action action, bool openWindow = true)
        {
            return new PaletteItem { Label = Ui.Format(chinese, english), Run = delegate {
                if (openWindow) ShowWindow();
                action();
            } };
        }

        private void EmptyTrash()
        {
            if (notebook.Trash.Count == 0) { Feedback(Ui.T("回收站为空。")); return; }
            if (MessageBox.Show(this, Ui.T("彻底删除回收站中的全部项目？此操作无法撤销。"), Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            int success = 0;
            foreach (var item in notebook.Trash.ToArray())
                if (PurgeTrash(item, true)) success++;
            Feedback(Ui.Format("已彻底删除 {0} 项。", "Permanently deleted {0} items.", success));
        }
    }
}
