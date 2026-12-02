using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed class DocumentEditor : Form
    {
        private readonly Storage storage;
        private readonly Func<Note[]> screenshots;
        private readonly Func<IEnumerable<string>> protectedFiles;
        private readonly Func<string, string> folderName;
        private readonly TextBox title = new TextBox { MaxLength = 180 };
        private readonly Panel viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        private readonly BufferedLayoutPanel page = new BufferedLayoutPanel { Dock = DockStyle.Top, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new Padding(14, 12, 14, 8) };
        private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 30, Padding = new Padding(16, 4, 0, 0) };
        private readonly Dictionary<DocumentBlock, Control> cards = new Dictionary<DocumentBlock, Control>();
        private readonly Dictionary<DocumentBlock, TextBox> editors = new Dictionary<DocumentBlock, TextBox>();
        private Appearance theme;
        private DocumentDraft draft = new DocumentDraft();
        private DocumentBlock active;
        private string draftPath;
        private bool dirty;
        private bool busy;

        internal DocumentEditor(Storage storage, Func<Note[]> screenshots, Func<IEnumerable<string>> protectedFiles,
            Func<string, string> folderName, Font font, Appearance theme)
        {
            this.storage = storage;
            this.screenshots = screenshots;
            this.protectedFiles = protectedFiles;
            this.folderName = folderName;
            this.theme = theme;
            Text = Ui.T("写文档");
            Font = font;
            Icon = AppIcon.Window;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(575, 415);
            ClientSize = new Size(860, 660);

            var tools = new BufferedFlowPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(13, 9, 13, 5) };
            tools.Controls.AddRange(new Control[] {
                Button("新建文档", NewDraft), Button("插入截图", InsertScreenshot), Button("添加段落", AddParagraph),
                Button("保存草稿", () => SaveDraft()), Button("打开草稿", OpenDraft),
                Button("导出 Word", () => Export(false)), Button("导出 PDF", () => Export(true))
            });
            var titleRow = new BubblePanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(12, 8, 12, 9),
                ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 0, 0, 11) };
            titleRow.Controls.Add(new Label { Text = Ui.T("文档标题"), AutoSize = true }, 0, 0);
            title.AccessibleName = Ui.T("文档标题");
            titleRow.Controls.Add(new RoundedField(title) { Dock = DockStyle.Top }, 0, 1);
            title.TextChanged += delegate { draft.Title = title.Text; dirty = true; };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            page.Controls.Add(titleRow, 0, 0);
            viewport.Controls.Add(page);
            Controls.Add(viewport);
            Controls.Add(status);
            Controls.Add(tools);
            ReplaceDraft(draft, null);
            Shown += delegate { title.Focus(); };
        }

        internal void ApplyTheme(Appearance appearance)
        {
            theme = appearance;
            theme.Apply(this);
            viewport.BackColor = page.BackColor = theme.Canvas;
            status.ForeColor = theme.Muted;
        }

        private static Button Button(string label, Action action)
        {
            var button = new BubbleButton(Ui.T(label));
            button.Click += delegate { action(); };
            return button;
        }

        private void ReplaceDraft(DocumentDraft value, string path)
        {
            draft = value;
            draftPath = path;
            active = null;
            title.Text = value.Title;
            if (draft.Blocks.Count == 0) draft.Blocks.Add(new DocumentBlock());
            RefreshCards();
            dirty = false;
            status.Text = Ui.T("写好正文后，可在光标位置插入随手夹里的截图。");
        }

        internal bool UseReport(DocumentDraft draft)
        {
            if (busy || !ConfirmClose()) return false;
            ReplaceDraft(draft, null);
            dirty = true;
            title.Focus();
            return true;
        }

        private Control CreateCard(DocumentBlock block)
        {
            const int actionHeight = 39;
            var card = new BubblePanel { Dock = DockStyle.Top,
                Padding = new Padding(11, 6, 11, 10), Margin = new Padding(0, 0, 0, 9), ColumnCount = 1, RowCount = 2 };
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, actionHeight));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var row = new BufferedFlowPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var label = new Label { Text = Ui.T(block.Image == null ? "正文" : "截图"), AutoSize = true, Margin = new Padding(0, 8, 10, 4) };
            row.Controls.Add(label);
            row.Controls.Add(Button("上移", () => MoveBlock(block, -1)));
            row.Controls.Add(Button("下移", () => MoveBlock(block, 1)));
            row.Controls.Add(Button("移除", () => Remove(block)));
            card.Controls.Add(row, 0, 0);
            if (block.Image == null)
            {
                var text = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true,
                    MaxLength = DocumentDraft.MaxBody, Text = block.Text, AccessibleName = Ui.T("正文") };
                card.Height = actionHeight + card.Padding.Vertical + 96;
                text.Enter += delegate { active = block; status.Text = Ui.T("插入截图会放在当前光标位置。"); };
                text.TextChanged += delegate {
                    block.Text = text.Text;
                    dirty = true;
                    ResizeText(card, text);
                };
                text.SizeChanged += delegate { ResizeText(card, text); };
                editors.Add(block, text);
                card.Controls.Add(text, 0, 1);
            }
            else
            {
                var image = block.Image.Preview();
                var picture = new PictureBox { Image = image, Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom,
                    AccessibleName = block.Image.Name, TabStop = true };
                card.Height = actionHeight + card.Padding.Vertical + image.Height;
                picture.Enter += delegate { active = block; };
                picture.Click += delegate { active = block; picture.Focus(); };
                picture.Disposed += delegate { image.Dispose(); };
                card.Controls.Add(picture, 0, 1);
            }
            return card;
        }

        private static void ResizeText(BubblePanel card, TextBox text)
        {
            if (text.Width < 45) return;
            int measured = TextRenderer.MeasureText(text.Text + "\n ", text.Font, new Size(text.Width - 31, 0),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height + 12;
            int height = card.Padding.Vertical + (int)card.RowStyles[0].Height + Math.Max(96, Math.Min(300, measured));
            if (card.Height != height) card.Height = height;
        }

        private void RefreshCards()
        {
            var keep = new HashSet<DocumentBlock>(draft.Blocks);
            viewport.SuspendLayout();
            page.SuspendLayout();
            try
            {
                foreach (var block in cards.Keys.Where(block => !keep.Contains(block)).ToArray())
                {
                    cards[block].Dispose();
                    cards.Remove(block);
                    editors.Remove(block);
                }
                page.RowCount = draft.Blocks.Count + 1;
                while (page.RowStyles.Count < page.RowCount) page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                for (int index = 0; index < draft.Blocks.Count; index++)
                {
                    var block = draft.Blocks[index];
                    Control card;
                    if (!cards.TryGetValue(block, out card))
                    {
                        card = CreateCard(block);
                        cards.Add(block, card);
                        page.Controls.Add(card, 0, index + 1);
                    }
                    else page.SetRow(card, index + 1);
                    card.TabIndex = index + 1;
                }
                ApplyTheme(theme);
            }
            finally { page.ResumeLayout(true); viewport.ResumeLayout(true); }
        }

        private void FocusBlock(DocumentBlock block)
        {
            active = block;
            Control card = cards[block];
            TextBox text;
            if (editors.TryGetValue(block, out text))
            {
                text.Focus();
                text.SelectionStart = 0;
                text.SelectionLength = 0;
            }
            viewport.ScrollControlIntoView(card);
        }

        private bool RoomFor(int blocks)
        {
            if (draft.Blocks.Count + blocks <= DocumentDraft.MaxBlocks) return true;
            status.Text = Ui.T("已达到文档内容上限。");
            return false;
        }

        private void AddParagraph()
        {
            if (!RoomFor(1)) return;
            var block = new DocumentBlock();
            draft.Blocks.Insert(active == null ? draft.Blocks.Count : draft.Blocks.IndexOf(active) + 1, block);
            dirty = true;
            RefreshCards();
            FocusBlock(block);
        }

        private void MoveBlock(DocumentBlock block, int direction)
        {
            int index = draft.Blocks.IndexOf(block), next = index + direction;
            if (next < 0 || next >= draft.Blocks.Count) return;
            draft.Blocks.RemoveAt(index);
            draft.Blocks.Insert(next, block);
            dirty = true;
            RefreshCards();
            FocusBlock(block);
        }

        private void Remove(DocumentBlock block)
        {
            if (block.Image == null && !String.IsNullOrWhiteSpace(block.Text)
                && MessageBox.Show(this, Ui.T("移除这一段正文？"), Text, MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            int index = draft.Blocks.IndexOf(block);
            draft.Blocks.RemoveAt(index);
            if (draft.Blocks.Count == 0) draft.Blocks.Add(new DocumentBlock());
            dirty = true;
            RefreshCards();
            FocusBlock(draft.Blocks[Math.Min(index, draft.Blocks.Count - 1)]);
        }

        private void InsertScreenshot()
        {
            var photos = screenshots();
            if (photos.Length == 0) { status.Text = Ui.T("随手夹里还没有截图。"); return; }
            using (var picker = new DocumentScreenshotPicker(storage, photos, folderName, Font, theme))
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try { InsertImage(DocumentImage.FromNote(storage, picker.Selected)); }
                catch (Exception e) { ShowError("无法读取这张截图。", e); }
            }
        }

        private void InsertImage(DocumentImage image)
        {
            if (!RoomFor(2)) return;
            if (draft.Blocks.Where(item => item.Image != null).Sum(item => (long)item.Image.Data.Length) + image.Data.Length
                > DocumentDraft.MaxImages)
            {
                status.Text = Ui.T("文档里的截图超过 150 MB，请先移除一张。");
                return;
            }

            var block = new DocumentBlock { Image = image };
            var after = new DocumentBlock();
            int index = active == null ? draft.Blocks.Count - 1 : draft.Blocks.IndexOf(active);
            TextBox target;
            if (active != null && editors.TryGetValue(active, out target))
            {
                int point = Math.Min(target.SelectionStart, active.Text.Length);
                if (point > 0 && point < active.Text.Length && (Char.IsLowSurrogate(active.Text[point])
                    || (active.Text[point - 1] == '\r' && active.Text[point] == '\n'))) point++;
                if (point == 0)
                {
                    draft.Blocks.Insert(index, block);
                    after = active;
                }
                else
                {
                    after.Text = active.Text.Substring(point);
                    target.Text = active.Text.Substring(0, point);
                    draft.Blocks.Insert(index + 1, block);
                    draft.Blocks.Insert(index + 2, after);
                }
            }
            else if (draft.Blocks[index].Image == null && draft.Blocks[index].Text.Length == 0)
            {
                after = draft.Blocks[index];
                draft.Blocks.Insert(index, block);
            }
            else
            {
                draft.Blocks.Insert(index + 1, block);
                draft.Blocks.Insert(index + 2, after);
            }
            dirty = true;
            RefreshCards();
            FocusBlock(after);
            status.Text = Ui.T("截图已插入，可以接着写。");
        }

        private string ChooseSave(string filter, string extension)
        {
            string name = String.IsNullOrWhiteSpace(draft.Title) ? Ui.T("随手夹文档") : draft.Title.Trim();
            foreach (char invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
            if (name.Length > 90) name = name.Substring(0, 90);
            if (name.Trim('.', ' ').Length == 0) name = Ui.T("随手夹文档");
            using (var picker = new SaveFileDialog { Filter = filter, DefaultExt = extension, FileName = name,
                AddExtension = true, OverwritePrompt = true })
                return picker.ShowDialog(this) == DialogResult.OK ? picker.FileName : null;
        }

        private bool SaveDraft()
        {
            string path = draftPath ?? ChooseSave(Ui.T("随手夹草稿") + "|*.pocketdoc", "pocketdoc");
            if (path == null) return false;
            try
            {
                draft.Save(storage.EnsureExportTarget(path, protectedFiles()));
                draftPath = path;
                dirty = false;
                status.Text = Ui.T("草稿已保存。");
                return true;
            }
            catch (Exception e) { ShowError("无法保存草稿。", e); return false; }
        }

        private void OpenDraft()
        {
            if (!ConfirmClose()) return;
            using (var picker = new OpenFileDialog { Filter = Ui.T("随手夹草稿") + "|*.pocketdoc", CheckFileExists = true })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    ReplaceDraft(DocumentDraft.Load(picker.FileName), picker.FileName);
                    title.Focus();
                    status.Text = Ui.T("草稿已打开。");
                }
                catch (Exception e) { ShowError("无法打开草稿。", e); }
            }
        }

        private void NewDraft()
        {
            if (!ConfirmClose()) return;
            ReplaceDraft(new DocumentDraft(), null);
            title.Focus();
        }

        private async void Export(bool pdf)
        {
            if (!draft.HasContent) { status.Text = Ui.T("请先写点内容或插入截图。"); return; }
            string filter = pdf ? "PDF (*.pdf)|*.pdf" : "Word (*.docx)|*.docx";
            string path = ChooseSave(filter, pdf ? "pdf" : "docx");
            if (path == null) return;
            await ExportTo(path, pdf);
        }

        private async Task ExportTo(string path, bool pdf)
        {
            busy = true;
            Enabled = false;
            UseWaitCursor = true;
            status.Text = Ui.T("正在导出文档…");
            try
            {
                path = storage.EnsureExportTarget(path, protectedFiles());
                await Task.Run(() => {
                    if (pdf) DocumentPdf.Write(path, draft);
                    else DocumentPackage.Word(path, draft);
                });
                status.Text = Ui.Format("已导出 {0}", "Exported {0}", Path.GetFileName(path));
            }
            catch (Exception e) { ShowError("无法导出文档。", e); }
            finally { busy = false; Enabled = true; UseWaitCursor = false; }
        }

        private void ShowError(string message, Exception error)
        {
            status.Text = Ui.T(message);
            MessageBox.Show(this, Ui.T(message) + "\n\n" + error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private bool ConfirmClose()
        {
            if (!dirty) return true;
            var choice = MessageBox.Show(this, Ui.T("要把当前修改保存为随手夹草稿吗？"), Text,
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
            return choice == DialogResult.No || (choice == DialogResult.Yes && SaveDraft());
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && (busy || !ConfirmClose())) e.Cancel = true;
            base.OnFormClosing(e);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys key)
        {
            if (!busy && key == (Keys.Control | Keys.N)) { NewDraft(); return true; }
            if (!busy && key == (Keys.Control | Keys.S)) { SaveDraft(); return true; }
            if (!busy && key == (Keys.Control | Keys.O)) { OpenDraft(); return true; }
            return base.ProcessCmdKey(ref message, key);
        }
    }

    internal sealed class DocumentScreenshotPicker : Form
    {
        private sealed class Item
        {
            internal Note Note;
            internal string Label;
            public override string ToString() { return Label; }
        }

        private readonly ListBox list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        private readonly PictureBox preview = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
        internal Note Selected { get { var item = list.SelectedItem as Item; return item == null ? null : item.Note; } }

        internal DocumentScreenshotPicker(Storage storage, Note[] notes, Func<string, string> folderName, Font font, Appearance theme)
        {
            Text = Ui.T("插入截图");
            Font = font;
            Icon = AppIcon.Window;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(715, 425);
            MinimumSize = new Size(520, 335);
            Padding = new Padding(13);
            var query = new TextBox { AccessibleName = Ui.T("按文件夹、文件名或备注查找") };
            var hint = new Label { Text = query.AccessibleName, AutoSize = true, Dock = DockStyle.Top };
            var search = new RoundedField(query) { Dock = DockStyle.Top };
            var accept = new BubbleButton(Ui.T("插入选中截图")) { DialogResult = DialogResult.OK, Enabled = false };
            var close = new BubbleButton(Ui.T("取消")) { DialogResult = DialogResult.Cancel };
            var buttons = new BufferedFlowPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.AddRange(new Control[] { close, accept });
            var contents = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(0, 6, 0, 6) };
            contents.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
            contents.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            contents.Controls.Add(list, 0, 0);
            contents.Controls.Add(preview, 1, 0);
            list.AccessibleName = Ui.T("截图列表");
            preview.AccessibleName = Ui.T("图片预览");
            Controls.Add(contents);
            Controls.Add(buttons);
            Controls.Add(search);
            Controls.Add(hint);
            AcceptButton = accept;
            CancelButton = close;
            var items = notes.OrderByDescending(note => note.Created).Select(note => {
                string name = String.IsNullOrWhiteSpace(note.Text) ? Storage.OriginalImageName(note) : note.Text;
                name = name.Replace('\r', ' ').Replace('\n', ' ');
                if (name.Length > 64) name = name.Substring(0, 64) + "…";
                return new Item { Note = note, Label = folderName(note.FolderId) + " · " + note.Created.ToLocalTime().ToString("MM-dd HH:mm") + " · " + name };
            }).ToArray();
            Action filter = delegate {
                string term = query.Text.Trim();
                list.BeginUpdate();
                try
                {
                    list.Items.Clear();
                    list.Items.AddRange(items.Where(i => term.Length == 0
                        || i.Label.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0
                        || (i.Note.Text ?? "").IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0
                        || Storage.OriginalImageName(i.Note).IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray());
                    if (list.Items.Count != 0) list.SelectedIndex = 0;
                }
                finally { list.EndUpdate(); }
            };
            query.TextChanged += delegate { filter(); };
            list.SelectedIndexChanged += delegate {
                accept.Enabled = Selected != null;
                Image old = preview.Image;
                preview.Image = null;
                if (old != null) old.Dispose();
                if (Selected == null) return;
                try { preview.Image = DocumentImage.FromNote(storage, Selected).Preview(); }
                catch (Exception error) { FeatureLog.Write("document-preview", error.GetType().Name); }
            };
            list.DoubleClick += delegate { if (Selected != null) DialogResult = DialogResult.OK; };
            preview.Disposed += delegate { if (preview.Image != null) preview.Image.Dispose(); };
            Theme(theme);
            filter();
            ActiveControl = query;
        }

        private void Theme(Appearance theme)
        {
            theme.Apply(this);
            preview.BackColor = theme.Canvas;
        }
    }

    internal sealed partial class MainWindow
    {
        private DocumentEditor documentEditor;

        private void OpenDocumentEditor()
        {
            if (!CanRunDesktopCommand() || paletteOpen) return;
            if (documentEditor == null || documentEditor.IsDisposed)
            {
                var editor = new DocumentEditor(storage, () => notebook.Notes.Where(note => note.Kind == "图片").ToArray(),
                    () => storage.AllProtectedExportFiles(notebook),
                    id => { var folder = notebook.Folders.Find(item => item.Id == id); return folder == null ? Ui.T("收件箱") : folder.Name; },
                    Font, theme);
                documentEditor = editor;
                editor.FormClosed += delegate { documentEditor = null; };
                editor.Show();
            }
            if (documentEditor.WindowState == FormWindowState.Minimized) documentEditor.WindowState = FormWindowState.Normal;
            documentEditor.Activate();
        }
    }
}
