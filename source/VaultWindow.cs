using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed class VaultWindow : Form
    {
        private sealed class Row
        {
            internal VaultEntry Entry;
            public override string ToString()
            {
                var note = Entry.Note;
                string text = note.Kind == "图片" && String.IsNullOrWhiteSpace(note.Text)
                    ? Storage.OriginalImageName(note) : (note.Text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (text.Length > 56) text = text.Substring(0, 56) + "…";
                return Ui.T(note.Kind) + " · " + text;
            }
        }

        private readonly VaultSession session;
        private readonly Func<int> availableToMove;
        private readonly ListBox list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
        private readonly TextBox text = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
        private readonly PictureBox picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Visible = false };
        private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(12, 6, 12, 0) };
        private readonly Button add, restore, copy, delete, password, locked;
        private bool busy;

        internal VaultWindow(VaultSession session, Func<int> availableToMove, Font font, Appearance theme,
            Func<Task<string>> move, Func<VaultEntry, Task<string>> returnToLibrary, Func<IWin32Window, bool> changePassword)
        {
            this.session = session;
            this.availableToMove = availableToMove;
            Text = Ui.T("私密夹");
            Icon = AppIcon.Window;
            Font = font;
            ClientSize = new Size(760, 515);
            MinimumSize = new Size(570, 350);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            list.AccessibleName = Ui.T("私密内容");
            text.AccessibleName = Ui.T("私密内容预览");
            picture.AccessibleName = Ui.T("图片预览");

            var layout = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(12, 8, 12, 0) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 63));
            layout.Controls.Add(list, 0, 0);
            var content = new Panel { Dock = DockStyle.Fill, Margin = new Padding(9, 3, 3, 3) };
            var preview = new Panel { Dock = DockStyle.Fill };
            preview.Controls.Add(text);
            preview.Controls.Add(picture);
            content.Controls.Add(preview);
            layout.Controls.Add(content, 1, 0);
            var controls = new BufferedFlowPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(9, 4, 9, 9) };
            add = Button("移入所选", () => Run(move));
            restore = Button("放回当前文件夹", () => {
                var entry = Selection;
                if (entry != null) Run(() => returnToLibrary(entry));
            });
            copy = Button("复制", CopySelection);
            delete = Button("删除", RemoveSelection);
            password = Button("修改密码", () => { if (changePassword(this)) status.Text = Ui.T("密码已更新。"); });
            locked = Button("锁定", Close);
            controls.Controls.AddRange(new Control[] { add, restore, copy, delete, password, locked });
            Controls.Add(layout);
            Controls.Add(status);
            Controls.Add(controls);
            list.SelectedIndexChanged += delegate { DisplaySelection(); };
            status.Text = Ui.T("移入后会从普通列表移除。以前导出、同步或复制的副本仍可能存在。");
            theme.Apply(this);
            picture.BackColor = theme.Canvas;
            status.ForeColor = theme.Muted;
            RefreshEntries();
        }

        private static Button Button(string label, Action action)
        {
            var button = new BubbleButton(Ui.T(label));
            button.Click += delegate { action(); };
            return button;
        }

        private VaultEntry Selection
        {
            get { var row = list.SelectedItem as Row; return row == null ? null : row.Entry; }
        }

        private void RefreshEntries()
        {
            var selected = Selection;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                list.Items.AddRange(session.Entries.Reverse().Select(entry => (object)new Row { Entry = entry }).ToArray());
                if (list.Items.Count != 0)
                {
                    var index = list.Items.Cast<Row>().ToList().FindIndex(row => row.Entry == selected);
                    list.SelectedIndex = Math.Max(0, index);
                }
            }
            finally { list.EndUpdate(); }
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            int available = availableToMove();
            add.Text = Ui.Format("移入所选 {0} 项", "Move {0} selected items", available);
            add.Enabled = !busy && available != 0;
            restore.Enabled = delete.Enabled = !busy && Selection != null;
            copy.Enabled = !busy && Selection != null && (Selection.Note.Kind != "图片" || picture.Image != null);
            password.Enabled = locked.Enabled = list.Enabled = !busy;
        }

        private void DisplaySelection()
        {
            ResetImage();
            var entry = Selection;
            bool image = entry != null && entry.Note.Kind == "图片";
            picture.Visible = image;
            text.Visible = !image;
            text.Text = entry == null ? Ui.T("私密夹还是空的。先在普通列表选中想保护的图片或文字。") : entry.Note.Text ?? "";
            if (image)
            {
                try
                {
                    byte[] bytes = session.ReadImage(entry);
                    try
                    {
                        using (var stream = new MemoryStream(bytes, false))
                        using (var loaded = Image.FromStream(stream, true, true)) picture.Image = new Bitmap(loaded);
                        text.Visible = !String.IsNullOrWhiteSpace(entry.Note.Text);
                        text.Dock = DockStyle.Bottom;
                        text.Height = Math.Min(106, Math.Max(48, Font.Height * 4));
                        text.BringToFront();
                    }
                    finally { VaultCrypto.Wipe(bytes); }
                }
                catch (Exception error)
                {
                    FeatureLog.Write("vault-image", error.GetType().Name);
                    picture.Visible = false;
                    text.Dock = DockStyle.Fill;
                    text.Text = Ui.T("无法读取私密图片。");
                    text.Visible = true;
                }
            }
            else text.Dock = DockStyle.Fill;
            UpdateButtons();
        }

        private void ResetImage()
        {
            Image previous = picture.Image;
            picture.Image = null;
            if (previous != null) previous.Dispose();
        }

        private void CopySelection()
        {
            if (Selection == null) return;
            try
            {
                if (picture.Image != null) Clipboard.SetImage(picture.Image);
                else if (!String.IsNullOrEmpty(Selection.Note.Text)) Clipboard.SetText(Selection.Note.Text);
                else return;
                status.Text = Ui.T("已复制到系统剪贴板。");
            }
            catch (System.Runtime.InteropServices.ExternalException) { status.Text = Ui.T("剪贴板正忙，请再试一次"); }
        }

        private void RemoveSelection()
        {
            var entry = Selection;
            if (entry == null || MessageBox.Show(this, Ui.T("彻底删除选中的私密内容？"), Text, MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Run(async delegate {
                await Task.Run(() => session.Remove(new[] { entry }));
                return Ui.T("已删除私密内容。");
            });
        }

        private async void Run(Func<Task<string>> action)
        {
            if (busy) return;
            busy = true;
            UpdateButtons();
            status.Text = Ui.T("正在处理…");
            try
            {
                string result = await action();
                RefreshEntries();
                status.Text = result;
            }
            catch (Exception error)
            {
                FeatureLog.Write("vault", error.GetType().Name);
                RefreshEntries();
                status.Text = Ui.T("私密夹操作失败，请检查存储空间或文件是否正被占用。");
            }
            finally { busy = false; UpdateButtons(); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy) e.Cancel = true;
            base.OnFormClosing(e);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref message, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ResetImage();
            base.Dispose(disposing);
        }
    }
}
