using System;
using System.IO;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private readonly ToolTip noteTips = new ToolTip { AutoPopDelay = 12000 };
        private Note hoveredNote;
        private Note hoveredThumbnail;
        private MotionValue thumbnailMotion;

        private void WireRemarks()
        {
            thumbnailMotion = new MotionValue(list.Invalidate);
            list.MouseMove += delegate(object sender, MouseEventArgs e) {
                int index = list.IndexFromPoint(e.Location);
                var note = index >= 0 ? list.Items[index] as Note : null;
                var over = note != null && note.Kind == "图片" && NoteIconBounds(list.GetItemRectangle(index)).Contains(e.Location)
                    ? note : null;
                if (over == null) thumbnailMotion.To(0);
                else
                {
                    if (hoveredThumbnail != over) { hoveredThumbnail = over; thumbnailMotion.Reset(); }
                    thumbnailMotion.To(1);
                }
                if (note == hoveredNote) return;
                hoveredNote = note;
                noteTips.SetToolTip(list, note == null || note.Kind != "图片" ? null :
                    Storage.OriginalImageName(note) + (String.IsNullOrWhiteSpace(note.Text) ? "" : "\n" + note.Text));
            };
            list.MouseLeave += delegate {
                hoveredNote = null;
                noteTips.SetToolTip(list, null);
                thumbnailMotion.To(0);
            };
        }

        private void ResetRemarkTip()
        {
            hoveredThumbnail = null;
            if (thumbnailMotion != null) thumbnailMotion.Reset();
            if (hoveredNote == null) return;
            hoveredNote = null;
            noteTips.SetToolTip(list, null);
        }

        private bool EditImageRemark(Note note, string next, HistoryEntry undo)
        {
            string previous = storage.ReadRemark(note);
            try
            {
                storage.WriteRemark(note, next);
                note.Text = next;
                if (!Save())
                {
                    note.Text = previous;
                    storage.WriteRemark(note, previous);
                    return false;
                }
                undo.RemarkChangeId = note.Id;
                FeatureLog.Write("remarks", "Image remark saved.");
                return true;
            }
            catch (Exception error)
            {
                note.Text = storage.ReadRemark(note);
                FeatureLog.Write("remarks", error.Message);
                MessageBox.Show(this, Ui.T("保存失败。\n") + error.Message, Text);
                return false;
            }
        }
    }
}
