using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace PocketNotes
{
    internal sealed partial class AnnotationDialog
    {
        private Bitmap layerOriginal;
        private Bitmap BaseImage { get { return layerOriginal ?? original; } }
        private Mark[] openingMarks = new Mark[0];
        private readonly Stack<MarkChange> past = new Stack<MarkChange>(), future = new Stack<MarkChange>();
        private int selectedMark = -1;
        private Mark SelectedMark { get { return selectedMark >= 0 && selectedMark < marks.Count ? marks[selectedMark] : null; } }

        private sealed class MarkChange
        {
            internal readonly int Index;
            internal readonly Mark[] Removed, Inserted;
            internal MarkChange(int index, Mark[] removed, Mark[] inserted)
            {
                Index = index;
                Removed = removed;
                Inserted = inserted;
            }
        }

        private void UpdateHistory()
        {
            undo.Enabled = past.Count != 0;
            redo.Enabled = future.Count != 0;
            Modified = !marks.SequenceEqual(openingMarks);
        }

        private void KeepChange(MarkChange change)
        {
            past.Push(change);
            future.Clear();
            UpdateHistory();
        }

        internal bool UndoMark() { return Replay(past, future, false); }
        internal bool RedoMark() { return Replay(future, past, true); }

        private bool Replay(Stack<MarkChange> from, Stack<MarkChange> to, bool forward)
        {
            if (from.Count == 0 || !ApplyChange(from.Peek(), forward)) return false;
            to.Push(from.Pop());
            UpdateHistory();
            return true;
        }

        private void ClearMarks()
        {
            if (marks.Count == 0) return;
            var change = new MarkChange(0, marks.ToArray(), new Mark[0]);
            if (ApplyChange(change, true)) KeepChange(change);
        }

        private bool AddRedactions(IEnumerable<Rectangle> regions)
        {
            var blocks = regions.Select(area => new Mark { Tool = AnnotationTool.Redact, Color = Color.Black,
                Path = new[] { area.Location, new Point(area.Right - 1, area.Bottom - 1) } }).ToArray();
            var change = new MarkChange(marks.Count, new Mark[0], blocks);
            if (!ApplyChange(change, true)) return false;
            KeepChange(change);
            return true;
        }

        private bool ApplyChange(MarkChange change, bool forward)
        {
            var next = new List<Mark>(marks);
            next.RemoveRange(change.Index, (forward ? change.Removed : change.Inserted).Length);
            next.InsertRange(change.Index, forward ? change.Inserted : change.Removed);
            try { RenderLayers(next); SelectMark(-1); return true; }
            catch (Exception error) { ShowEditError(error); return false; }
        }

        private void RenderLayers(IList<Mark> next)
        {
            var rendered = new Bitmap(BaseImage);
            try
            {
                foreach (var mark in next) mark.Render(rendered);
                var previous = edited;
                edited = rendered;
                rendered = null;
                previous.Dispose();
                marks.Clear();
                marks.AddRange(next);
                nextNumber = marks.Count == 0 ? 1 : marks.Max(item => item.Number) + 1;
                canvas.Invalidate();
            }
            finally { if (rendered != null) rendered.Dispose(); }
        }

        private void ChangeSelected(Mark replacement)
        {
            var mark = SelectedMark;
            if (mark == null) return;
            var change = new MarkChange(selectedMark, new[] { mark }, replacement == null ? new Mark[0] : new[] { replacement });
            if (!ApplyChange(change, true)) return;
            KeepChange(change);
            if (replacement != null) SelectMark(change.Index);
        }

        private void SelectMark(int index)
        {
            selectedMark = index;
            SyncOptions();
            canvas.Invalidate();
        }

        private int FindMark(Point point, int tolerance)
        {
            for (int index = marks.Count - 1; index >= 0; index--)
            {
                var mark = marks[index];
                if (IsDestructiveTool(mark.Tool)) continue;
                var bounds = MarkBounds(mark);
                if (!Rectangle.Inflate(bounds, tolerance, tolerance).Contains(point)) continue;
                if (mark.Tool == AnnotationTool.Rectangle && Rectangle.Inflate(bounds, -tolerance, -tolerance).Contains(point))
                    continue;
                if ((mark.Tool == AnnotationTool.Arrow || mark.Tool == AnnotationTool.Pen) && mark.Path.Length > 1
                    && !NearStroke(mark.Path, point, tolerance + StrokeWidth(edited.Size))) continue;
                return index;
            }
            return -1;
        }

        private static bool NearStroke(Point[] path, Point point, int tolerance)
        {
            for (int i = 1; i < path.Length; i++)
            {
                var start = path[i - 1];
                double dx = path[i].X - start.X, dy = path[i].Y - start.Y;
                double length = dx * dx + dy * dy;
                double t = length == 0 ? 0 : Math.Max(0, Math.Min(1, ((point.X - start.X) * dx + (point.Y - start.Y) * dy) / length));
                double x = point.X - start.X - t * dx, y = point.Y - start.Y - t * dy;
                if (x * x + y * y <= tolerance * (double)tolerance) return true;
            }
            return false;
        }

        private Rectangle MarkBounds(Mark mark)
        {
            var point = mark.Path[0];
            if (mark.Tool == AnnotationTool.Text)
            {
                var size = LabelSize(edited.Size);
                using (var font = new Font("Microsoft YaHei UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var outline = new GraphicsPath())
                {
                    outline.AddString(mark.Text, font.FontFamily, (int)font.Style, size, PointF.Empty, StringFormat.GenericTypographic);
                    var box = outline.GetBounds();
                    int width = (int)Math.Ceiling(box.Width), height = (int)Math.Ceiling(box.Height);
                    return new Rectangle(Math.Max(0, Math.Min(point.X, edited.Width - width - 2)),
                        Math.Max(0, Math.Min(point.Y, edited.Height - height - 2)), width, height);
                }
            }
            if (mark.Tool == AnnotationTool.Number)
            {
                int diameter = Math.Min(Math.Min(edited.Width, edited.Height), LabelSize(edited.Size) * 2);
                return new Rectangle(Math.Max(0, Math.Min(point.X - diameter / 2, edited.Width - diameter)),
                    Math.Max(0, Math.Min(point.Y - diameter / 2, edited.Height - diameter)), diameter, diameter);
            }
            return Area(new Point(mark.Path.Min(p => p.X), mark.Path.Min(p => p.Y)),
                new Point(mark.Path.Max(p => p.X), mark.Path.Max(p => p.Y)));
        }

        private Point ConstrainedMove(Point offset)
        {
            var mark = SelectedMark;
            if (mark == null) return Point.Empty;
            return new Point(
                FloatingBall.Clamp(offset.X, -mark.Path.Min(p => p.X), edited.Width - 1 - mark.Path.Max(p => p.X)),
                FloatingBall.Clamp(offset.Y, -mark.Path.Min(p => p.Y), edited.Height - 1 - mark.Path.Max(p => p.Y)));
        }

        private void MoveSelectedMark(Point delta)
        {
            if (SelectedMark == null || delta.IsEmpty) return;
            var updated = SelectedMark.Clone();
            updated.Path = updated.Path.Select(point => new Point(point.X + delta.X, point.Y + delta.Y)).ToArray();
            ChangeSelected(updated);
        }
    }
}
