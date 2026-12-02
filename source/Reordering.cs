using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private int dropIndex = -1;
        private Note draggedNote;

        private void DrawDropPlaceholder(Graphics canvas, Rectangle row, int index)
        {
            if (dropIndex != index && !(dropIndex == list.Items.Count && index == list.Items.Count - 1)) return;
            int y = dropIndex == index ? row.Top + 3 : row.Bottom - 4;
            var slot = new Rectangle(row.Left + 13, y - 3, Math.Max(1, row.Width - 26), 7);
            BubblePaint.Draw(canvas, slot, 4, theme.Selected, theme.Accent);
        }

        private void WireReordering()
        {
            Note dragged = null;
            Note carrying = null;
            Point dragStart = Point.Empty;
            list.AllowDrop = true;
            list.MouseDown += delegate(object sender, MouseEventArgs e) {
                int index = list.IndexFromPoint(e.Location);
                dragged = e.Button == MouseButtons.Left && index >= 0 && search.TextLength == 0
                    ? list.Items[index] as Note : null;
                dragStart = e.Location;
            };
            list.MouseUp += delegate { dragged = null; };
            list.MouseMove += delegate(object sender, MouseEventArgs e) {
                if (dragged == null || e.Button != MouseButtons.Left) return;
                Size threshold = SystemInformation.DragSize;
                if (Math.Abs(e.X - dragStart.X) < threshold.Width / 2
                    && Math.Abs(e.Y - dragStart.Y) < threshold.Height / 2) return;
                var note = dragged;
                dragged = null;
                carrying = note;
                draggedNote = note;
                list.Invalidate();
                list.Update();
                try { list.DoDragDrop(note.Id, DragDropEffects.Move); }
                catch (Exception error) { ReportFeatureError("reorder", Ui.T("无法调整顺序。"), error); }
                finally { carrying = null; draggedNote = null; dropIndex = -1; list.Invalidate(); }
            };
            list.DragOver += delegate(object sender, DragEventArgs e) {
                var note = carrying;
                if (note == null || note.FolderId != CurrentFolderId || search.TextLength != 0)
                {
                    e.Effect = DragDropEffects.None;
                    return;
                }
                e.Effect = DragDropEffects.Move;
                var point = list.PointToClient(new Point(e.X, e.Y));
                if (point.Y < 17 && list.TopIndex > 0) list.TopIndex--;
                else if (point.Y > list.ClientSize.Height - 17 && list.TopIndex < list.Items.Count - 1) list.TopIndex++;
                int index = list.IndexFromPoint(point);
                dropIndex = index < 0 ? list.Items.Count
                    : index + (point.Y > list.GetItemRectangle(index).Top + list.ItemHeight / 2 ? 1 : 0);
                list.Invalidate();
            };
            list.DragLeave += delegate { dropIndex = -1; list.Invalidate(); };
            list.DragDrop += delegate(object sender, DragEventArgs e) {
                var note = carrying;
                var target = dropIndex >= 0 && dropIndex < list.Items.Count ? (Note)list.Items[dropIndex] : null;
                int index = dropIndex;
                dropIndex = -1;
                if (index >= 0 && note != null) ReorderNote(note, target);
                list.Invalidate();
            };
        }

        internal bool ReorderNote(Note note, Note before)
        {
            if (note == before || note.FolderId != CurrentFolderId || !notebook.Notes.Contains(note)
                || before != null && (before.FolderId != note.FolderId || !notebook.Notes.Contains(before))) return false;
            var original = notebook.Notes.ToList();
            var undo = Snapshot();
            notebook.Notes.Remove(note);
            int target = before != null ? notebook.Notes.IndexOf(before)
                : notebook.Notes.FindLastIndex(item => item.FolderId == note.FolderId) + 1;
            notebook.Notes.Insert(target, note);
            if (notebook.Notes.SequenceEqual(original)) return false;
            if (!Save()) { notebook.Notes = original; return false; }
            RecordUndo(undo);
            RefreshList(note);
            Feedback(Ui.T("已调整顺序"));
            FeatureLog.Write("reorder", "Project order saved to notes.xml.");
            return true;
        }
    }
}
