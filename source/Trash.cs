using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes
{
    public sealed class TrashEntry
    {
        public Note Note;
        public string Directory;
        public DateTime DeletedUtc;
        public int Index;
    }

    internal sealed partial class Storage
    {
        internal void ReconcileTrash(Notebook notebook)
        {
            var active = new System.Collections.Generic.HashSet<string>(notebook.Notes.Select(note => note.Id));
            foreach (var item in notebook.Trash)
            {
                try
                {
                    if (!active.Contains(item.Note.Id) && File.Exists(TrashImage(item))) RemoveAssets(item.Note);
                }
                catch (Exception error) { FeatureLog.Write("trash", "Pending move: " + error.Message); }
            }
        }

        internal TrashEntry StageTrash(Notebook notebook, Note note, int index)
        {
            var item = new TrashEntry {
                Note = note.Copy(), Index = index, DeletedUtc = DateTime.UtcNow,
                Directory = Path.Combine(ProjectPath(notebook, note.FolderId), ".trash", Guid.NewGuid().ToString("N"))
            };
            Directory.CreateDirectory(item.Directory);
            try
            {
                if (File.Exists(ImagePath(note))) File.Copy(ImagePath(note), TrashImage(item));
                else FeatureLog.Write("trash", "The image was already missing: " + note.Id);
                File.WriteAllText(TrashRemark(item), ReadRemark(note));
                return item;
            }
            catch
            {
                try { RemoveTrashFiles(item); }
                catch (Exception error) { FeatureLog.Write("trash", "Staging cleanup: " + error.Message); }
                throw;
            }
        }

        internal Action StageRestore(TrashEntry item)
        {
            var note = item.Note;
            string image = ImagePath(note);
            string remark = RemarkPath(note);
            bool createdImage = false, createdRemark = false;
            Action rollback = delegate {
                if (createdImage) RemoveRestoreFile(image);
                if (createdRemark) RemoveRestoreFile(remark);
            };
            Directory.CreateDirectory(Path.GetDirectoryName(image));
            try
            {
                if (!File.Exists(image))
                {
                    AtomicFile.Write(image, temporary => File.Copy(TrashImage(item), temporary), overwrite: false);
                    createdImage = true;
                }
                if (!File.Exists(remark))
                {
                    AtomicFile.Write(remark, temporary => File.WriteAllText(temporary,
                        ReadRemark(TrashRemark(item), note.Text)), overwrite: false);
                    createdRemark = true;
                }
                ForgetSearchRemark(note.Id);
                return rollback;
            }
            catch { rollback(); throw; }
        }

        private static void RemoveRestoreFile(string path)
        {
            try { File.Delete(path); }
            catch (IOException error) { FeatureLog.Write("trash-restore", error.GetType().Name); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("trash-restore", error.GetType().Name); }
        }

        internal static string TrashImage(TrashEntry item)
        {
            return Path.Combine(item.Directory, ImageFileName(item.Note));
        }

        internal static string TrashRemark(TrashEntry item)
        {
            return Path.ChangeExtension(TrashImage(item), ".txt");
        }

        internal static void RemoveTrashFiles(TrashEntry item)
        {
            File.Delete(TrashImage(item));
            File.Delete(TrashRemark(item));
            if (Directory.Exists(item.Directory) && !Directory.EnumerateFileSystemEntries(item.Directory).Any())
                Directory.Delete(item.Directory);
        }
    }

    internal sealed partial class MainWindow
    {
        private readonly Timer trashTimer = new Timer { Interval = 60 * 60 * 1000 };

        private void StartTrashSchedule()
        {
            CleanExpiredTrash();
            trashTimer.Tick += delegate { CleanExpiredTrash(); };
            trashTimer.Start();
        }

        private bool TrashImageNote(Note note, int index, HistoryEntry before)
        {
            TrashEntry item = null;
            try
            {
                item = storage.StageTrash(notebook, note, index);
                notebook.Trash.Add(item);
                notebook.Notes.RemoveAt(index);
                if (!Save())
                {
                    notebook.Notes.Insert(index, note);
                    notebook.Trash.Remove(item);
                    Storage.RemoveTrashFiles(item);
                    return false;
                }
            }
            catch (Exception error)
            {
                ReportFeatureError("trash", Ui.T("无法移到回收站。"), error);
                return false;
            }
            if (previewedImage != null && previewedImage.Id == note.Id) preview.Close();
            TryDeleteImage(note);
            Image cached;
            if (thumbs.TryGetValue(note.Id, out cached))
            {
                thumbs.Remove(note.Id);
                cached.Dispose();
            }
            RecordUndo(before);
            if (insertionPoint == note) insertionPoint = null;
            RefreshList();
            FeatureLog.Write("trash", "Image and remark sent to trash.");
            Feedback(Ui.T("已移到回收站，可撤销"));
            return true;
        }

        internal bool RestoreTrash(TrashEntry item)
        {
            int trashIndex = notebook.Trash.IndexOf(item);
            if (trashIndex < 0) return false;
            var note = item.Note.Copy();
            if (notebook.Notes.Any(existing => existing.Id == note.Id)) return false;
            Action rollback = null;
            bool committed = false;
            try
            {
                rollback = storage.StageRestore(item);
                note.Text = storage.ReadRemark(note);
                if (!String.IsNullOrEmpty(note.FolderId) && !notebook.Folders.Any(folder => folder.Id == note.FolderId))
                    note.FolderId = "";
                int index = Math.Min(Math.Max(0, item.Index), notebook.Notes.Count);
                notebook.Notes.Insert(index, note);
                notebook.Trash.RemoveAt(trashIndex);
                if (!Save()) return false;
                committed = true;
            }
            catch (Exception error)
            {
                ReportFeatureError("trash", Ui.T("无法恢复截图。"), error);
                return false;
            }
            finally
            {
                if (!committed)
                {
                    notebook.Notes.Remove(note);
                    if (!notebook.Trash.Contains(item)) notebook.Trash.Insert(trashIndex, item);
                    if (rollback != null) rollback();
                }
            }
            FinishTrashRestore(item);
            // Existing undo snapshots may predate this independent recovery operation.
            foreach (var entry in history)
                if (!entry.Notes.Any(old => old.Id == note.Id))
                {
                    var copy = note.Copy();
                    if (!entry.Folders.Any(folder => folder.Id == copy.FolderId)) copy.FolderId = "";
                    var notes = entry.Notes.ToList();
                    notes.Insert(Math.Min(Math.Max(0, item.Index), notes.Count), copy);
                    entry.Notes = notes.ToArray();
                }
            RefreshList(note);
            QueueImageText(note);
            Feedback(Ui.T("截图已恢复"));
            return true;
        }

        private static void FinishTrashRestore(TrashEntry item)
        {
            try { Storage.RemoveTrashFiles(item); }
            catch (Exception error) { FeatureLog.Write("trash", error.Message); }
            FeatureLog.Write("trash", "Screenshot restored.");
        }

        private bool PurgeTrash(TrashEntry item, bool quiet)
        {
            if (!notebook.Trash.Contains(item)) return false;
            if (notebook.Notes.Any(note => note.Id == item.Note.Id)) return false;
            try
            {
                // A prior interrupted move may have left the original copy behind.
                storage.RemoveAssets(item.Note);
                Storage.RemoveTrashFiles(item);
                storage.RemoveAnnotationLayers(item.Note.Id);
                foreach (var entry in history)
                    entry.Notes = entry.Notes.Where(note => note.Id != item.Note.Id).ToArray();
                notebook.Trash.Remove(item);
                if (!Save(quiet)) { notebook.Trash.Add(item); return false; }
                FeatureLog.Write("trash", "Old screenshot and remark permanently removed.");
                return true;
            }
            catch (Exception error)
            {
                FeatureLog.Write("trash", error.Message);
                if (!quiet) MessageBox.Show(this, Ui.T("无法彻底删除截图。") + "\n" + error.Message, Text);
                return false;
            }
        }

        private void CleanExpiredTrash()
        {
            if (notebook.TrashDays <= 0) return;
            var threshold = DateTime.UtcNow.AddDays(-notebook.TrashDays);
            foreach (var item in notebook.Trash.Where(record => record.DeletedUtc <= threshold).ToArray())
                PurgeTrash(item, true);
        }

        private void OpenTrash()
        {
            using (var dialog = new Form { Text = Ui.T("回收站"), Font = Font, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(665, 397), MinimumSize = new Size(480, 310), ShowInTaskbar = false, MinimizeBox = false })
            using (var picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom })
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 3 };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 51));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 49));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
                var entries = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
                var remark = new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical };
                var actions = new FlowLayoutPanel { Dock = DockStyle.Fill };
                var recover = MakeButton(Ui.T("恢复"), null);
                var erase = MakeButton(Ui.T("彻底删除"), null);
                var close = MakeButton(Ui.T("关闭"), null);
                close.DialogResult = DialogResult.Cancel;
                Action refresh = delegate {
                    entries.Items.Clear();
                    foreach (var item in notebook.Trash.OrderByDescending(entry => entry.DeletedUtc))
                    {
                        var project = notebook.Folders.Find(folder => folder.Id == item.Note.FolderId);
                        string label = project == null ? Ui.T("收件箱") : project.Name;
                        entries.Items.Add(new TrashRow { Item = item, Caption = label + " · " + item.DeletedUtc.ToLocalTime().ToString("MM-dd HH:mm")
                            + " · " + Storage.OriginalImageName(item.Note) });
                    }
                    if (entries.Items.Count > 0) entries.SelectedIndex = 0;
                };
                Func<TrashEntry> current = delegate { return entries.SelectedItem == null ? null : ((TrashRow)entries.SelectedItem).Item; };
                entries.SelectedIndexChanged += delegate {
                    var old = picture.Image;
                    picture.Image = null;
                    if (old != null) old.Dispose();
                    var item = current();
                    recover.Enabled = erase.Enabled = item != null;
                    remark.Text = item == null ? "" : Storage.ReadRemark(Storage.TrashRemark(item), item.Note.Text);
                    if (item == null) return;
                    try { using (var image = Image.FromFile(Storage.TrashImage(item))) picture.Image = new Bitmap(image); }
                    catch (Exception error) { FeatureLog.Write("trash-preview", error.Message); }
                };
                recover.Click += delegate { var item = current(); if (item != null && RestoreTrash(item)) refresh(); };
                erase.Click += delegate {
                    var item = current();
                    if (item != null && MessageBox.Show(dialog, Ui.T("彻底删除这张截图和备注？此操作无法撤销。"), dialog.Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes
                        && PurgeTrash(item, false)) refresh();
                };
                recover.Enabled = erase.Enabled = false;
                actions.Controls.AddRange(new Control[] { recover, erase, close });
                layout.Controls.Add(entries, 0, 0);
                layout.SetRowSpan(entries, 2);
                layout.Controls.Add(picture, 1, 0);
                layout.Controls.Add(remark, 1, 1);
                layout.Controls.Add(actions, 0, 2);
                layout.SetColumnSpan(actions, 2);
                dialog.Controls.Add(layout);
                dialog.CancelButton = close;
                theme.Apply(dialog);
                refresh();
                try { Motion.ShowDialog(dialog, this); }
                finally { if (picture.Image != null) picture.Image.Dispose(); }
            }
        }

        private sealed class TrashRow
        {
            public TrashEntry Item;
            public string Caption;
            public override string ToString() { return Caption; }
        }

        private void ReportFeatureError(string feature, string message, Exception error, IWin32Window owner = null)
        {
            FeatureLog.Write(feature, error.GetType().Name + ": " + error.Message);
            MessageBox.Show(owner ?? this, message + "\n" + error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
