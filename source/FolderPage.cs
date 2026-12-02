using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed class FolderPage : Panel, IMessageFilter
    {
        private sealed class Card
        {
            internal Note Note;
            internal Size ImageSize;
            internal Rectangle Bounds, Gap, ImageBounds;
            internal Bitmap Preview;
            internal Size PreviewLimit;
            internal bool Failed;
            internal void Release() { if (Preview != null) { Preview.Dispose(); Preview = null; } }
        }

        private readonly Storage storage;
        private readonly Control compose;
        private readonly VScrollBar scrollbar = new PageScrollBar { TabStop = false };
        private readonly BubbleButton end = new BubbleButton(Ui.T("到末尾继续添加"));
        private readonly List<Card> cards = new List<Card>();
        private readonly Dictionary<string, Size> imageSizes = new Dictionary<string, Size>();
        private readonly Timer highlightTimer = new Timer { Interval = 550 };
        private readonly MotionValue imageHover;
        private readonly TextHitPulse textHit;
        private string textHitId;
        private Appearance theme = Appearance.FromId(Appearance.DefaultId);
        private Card active, highlighted, hovered;
        private Note insertAfter;
        private Rectangle composerBounds, endBounds;
        private bool arranging;
        private int contentHeight, contentWidth, scrollOffset, wheelRemainder;

        internal FolderPage(Storage storage, Control compose)
        {
            this.storage = storage;
            this.compose = compose;
            SetStyle(ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.StandardDoubleClick, true);
            BackColor = theme.Canvas;
            AccessibleName = Ui.T("可滚动的文件夹内容");
            scrollbar.AccessibleName = AccessibleName;
            Controls.AddRange(new[] { compose, (Control)end, scrollbar });
            scrollbar.Visible = end.Visible = compose.Visible = false;
            scrollbar.BringToFront();
            end.Click += delegate { if (EndRequested != null) EndRequested(); };
            scrollbar.Scroll += delegate(object sender, ScrollEventArgs args) { ScrollTo(args.NewValue); };
            highlightTimer.Tick += delegate { highlightTimer.Stop(); highlighted = null; Invalidate(); };
            imageHover = new MotionValue(Invalidate);
            textHit = new TextHitPulse(InvalidateTextHit);
            Application.AddMessageFilter(this);
        }

        public event Action<Note> NoteSelected;
        public event Action<Note> NoteOpened;
        public event Action<Note, Point> NoteContext;
        public event Action EndRequested;
        public event Action<Note> InsertRequested;

        public int ScrollOffset { get { return scrollOffset; } }

        public void ApplyTheme(Appearance value)
        {
            theme = value;
            bool glass = ClearGlassPaint.Active(this);
            BackColor = glass ? ClearGlassPaint.Key : theme.Canvas;
            theme.Apply(compose);
            end.ApplyTheme(theme);
            Invalidate(true);
        }

        public void SetNotes(Note[] notes, Note selected)
        {
            ReleasePreviews();
            cards.Clear();
            active = highlighted = hovered = null;
            imageHover.Reset();
            highlightTimer.Stop();
            foreach (var note in notes)
            {
                var card = new Card { Note = note };
                if (note.Kind == "图片" && !imageSizes.TryGetValue(note.Id, out card.ImageSize))
                {
                    try { card.ImageSize = storage.ReadImageSize(note); }
                    catch (Exception error) { FeatureLog.Write("image-size", error.Message); }
                    if (!card.ImageSize.IsEmpty) imageSizes[note.Id] = card.ImageSize;
                }
                cards.Add(card);
                if (note == selected) active = card;
            }
            ArrangeCards();
        }

        internal void ReleasePreviews()
        {
            foreach (var card in cards) card.Release();
        }

        public void SetInsertion(Note note)
        {
            if (insertAfter == note) return;
            insertAfter = note;
            ArrangeCards();
        }

        public void SelectNote(Note note, bool reveal)
        {
            var next = cards.Find(card => card.Note == note);
            if (active != next) { active = next; Invalidate(); }
            if (reveal && next != null)
            {
                if (next.Note.Id == textHitId && !textHit.Region.IsEmpty) RevealTextHit(next);
                else ScrollTo(next.Bounds.Top - 8);
            }
        }

        internal void SetTextHit(Note note, RectangleF region, bool replay)
        {
            var id = note == null || region.IsEmpty ? null : note.Id;
            bool moved = textHitId != id;
            if (moved) InvalidateTextHit();
            textHitId = id;
            if (!textHit.Show(region, (replay || moved) && id != null) || id == null) return;
            var card = cards.Find(item => item.Note.Id == id);
            if (card != null) RevealTextHit(card);
        }

        private void InvalidateTextHit()
        {
            if (textHitId == null) return;
            var card = cards.Find(item => item.Note.Id == textHitId);
            if (card != null) Invalidate(OnScreen(card.Bounds));
        }

        private void RevealTextHit(Card card)
        {
            if (card.ImageBounds.IsEmpty) return;
            var target = TextHitPulse.OnImage(textHit.Region, ImageInCard(card));
            if (target.Top >= scrollOffset + 12 && target.Bottom <= scrollOffset + ClientSize.Height - 12) return;
            ScrollTo((int)Math.Round(target.Top + target.Height / 2 - ClientSize.Height / 2.0));
        }

        private static Rectangle ImageInCard(Card card)
        {
            var slot = card.ImageBounds;
            int inset = Math.Min(6, Math.Max(0, (Math.Min(slot.Width, slot.Height) - 1) / 2));
            return Motion.FitImage(card.ImageSize, Rectangle.Inflate(slot, -inset, -inset));
        }

        public void RevealComposer() { ScrollTo(composerBounds.Bottom + 8 - ClientSize.Height); }
        public void RestoreScroll(int offset) { ScrollTo(offset); }

        public void Flash(Note note)
        {
            highlighted = cards.Find(card => card.Note == note);
            if (highlighted == null) return;
            highlightTimer.Stop();
            highlightTimer.Start();
            Invalidate();
        }

        private void ArrangeCards()
        {
            if (arranging || compose == null || ClientSize.Width <= 1) return;
            arranging = true;
            try
            {
                contentWidth = Math.Max(1, ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
                int cardWidth = Math.Max(1, contentWidth - 16);
                int innerWidth = Math.Max(1, cardWidth - 20);
                int composeHeight = ComposerHeight;
                int y = 8;
                bool placedComposer = false;
                for (int i = 0; i < cards.Count; i++)
                {
                    var card = cards[i];
                    int contentY = y + Font.Height + 13;
                    bool image = !card.ImageSize.IsEmpty;
                    int height = image
                        ? Math.Max(1, (int)Math.Min(840, innerWidth * (double)card.ImageSize.Height / card.ImageSize.Width))
                        : Math.Max(Font.Height, TextRenderer.MeasureText(BodyText(card), Font,
                            new Size(innerWidth, Int32.MaxValue), BodyFlags).Height);
                    card.Bounds = new Rectangle(8, y, cardWidth, contentY - y + height + 10);
                    card.ImageBounds = image ? new Rectangle(18, contentY, innerWidth, height) : Rectangle.Empty;
                    card.Gap = Rectangle.Empty;
                    y = card.Bounds.Bottom + 8;
                    if (card.Note == insertAfter)
                    {
                        composerBounds = new Rectangle(8, y, cardWidth, composeHeight);
                        y = composerBounds.Bottom + 8;
                        placedComposer = true;
                    }
                    else if (i < cards.Count - 1)
                    {
                        card.Gap = new Rectangle(8 + (cardWidth - 30) / 2, y, 30, 24);
                        y = card.Gap.Bottom + 8;
                    }
                }
                if (!placedComposer)
                {
                    composerBounds = new Rectangle(8, y, cardWidth, composeHeight);
                    y = composerBounds.Bottom + 8;
                }
                endBounds = placedComposer ? new Rectangle(new Point(8, y), end.Size) : Rectangle.Empty;
                contentHeight = placedComposer ? endBounds.Bottom + 8 : y;
                scrollbar.SetBounds(contentWidth, 0, SystemInformation.VerticalScrollBarWidth, ClientSize.Height);
                scrollbar.LargeChange = Math.Max(1, ClientSize.Height);
                scrollbar.SmallChange = Math.Max(1, Font.Height);
                scrollbar.Maximum = Math.Max(0, contentHeight - 1);
                scrollbar.Visible = contentHeight > ClientSize.Height;
                ScrollTo(scrollOffset);
            }
            finally { arranging = false; }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            ArrangeCards();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            ArrangeCards();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (compose == null || imageHover == null) return;
            if (Visible) PlaceControls();
            else { wheelRemainder = 0; hovered = null; imageHover.Reset(); }
        }

        internal int ComposerHeight { get { return Math.Max(94, Font.Height * 5 + 12); } }

        private Rectangle Viewport { get { return new Rectangle(0, 0, contentWidth, ClientSize.Height); } }

        private Rectangle OnScreen(Rectangle bounds)
        {
            bounds.Offset(0, -scrollOffset);
            return bounds;
        }

        private void PlaceControls()
        {
            var bounds = OnScreen(composerBounds);
            bool showComposer = bounds.IntersectsWith(Viewport);
            if (showComposer && compose.Bounds != bounds) compose.Bounds = bounds;
            compose.Visible = showComposer;
            var endPosition = OnScreen(endBounds);
            bool showEnd = !endBounds.IsEmpty && endPosition.IntersectsWith(Viewport);
            if (showEnd && end.Location != endPosition.Location) end.Location = endPosition.Location;
            end.Visible = showEnd;
            foreach (var card in cards)
                if (card.Preview != null && (card.Bounds.Bottom < scrollOffset - 160
                    || card.Bounds.Top > scrollOffset + ClientSize.Height + 160)) card.Release();
            Invalidate(true);
        }

        private int ClampScroll(int value)
        {
            return Math.Max(0, Math.Min(value, contentHeight - ClientSize.Height));
        }

        private void ScrollTo(int offset)
        {
            offset = ClampScroll(offset);
            scrollOffset = offset;
            if (scrollbar.Value != offset) scrollbar.Value = offset;
            PlaceControls();
            if (hovered != null && !OnScreen(hovered.ImageBounds).Contains(PointToClient(Cursor.Position)))
                SetHovered(null);
        }

        internal void ScrollWheel(int delta)
        {
            int lines = SystemInformation.MouseWheelScrollLines;
            if (lines == 0) return;
            wheelRemainder += delta;
            int steps = wheelRemainder / 120;
            if (steps == 0) return;
            wheelRemainder %= 120;
            int distance = lines < 0 ? ClientSize.Height : lines * Math.Max(18, Font.Height);
            int next = ClampScroll(scrollOffset - steps * distance);
            if (next != scrollOffset) ScrollTo(next);
        }

        public bool PreFilterMessage(ref Message message)
        {
            if (message.Msg != 0x020A || !Visible || !scrollbar.Visible) return false;
            var form = FindForm();
            if (form == null || !form.ContainsFocus || !form.Enabled) return false;
            long position = message.LParam.ToInt64();
            var pointer = new Point((short)(position & 0xffff), (short)((position >> 16) & 0xffff));
            if (!RectangleToScreen(ClientRectangle).Contains(pointer)) return false;
            ScrollWheel((short)((message.WParam.ToInt64() >> 16) & 0xffff));
            return true;
        }

        private static readonly TextFormatFlags LineFlags = TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine
            | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
        private static readonly TextFormatFlags BodyFlags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl
            | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;

        private static string BodyText(Card card)
        {
            return card.Note.Kind == "图片" ? Ui.T("找不到这张图片，或图片已损坏。") : card.Note.Text;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool glass = ClearGlassPaint.Active(this);
            using (var background = new SolidBrush(BackColor))
                e.Graphics.FillRectangle(background, e.ClipRectangle);
            var state = e.Graphics.Save();
            try
            {
                e.Graphics.SetClip(Viewport, CombineMode.Intersect);
                foreach (var card in cards)
                {
                    var bounds = OnScreen(card.Bounds);
                    if (bounds.IntersectsWith(e.ClipRectangle) && bounds.IntersectsWith(Viewport))
                        DrawCard(e.Graphics, card, bounds);
                    if (card.Gap.IsEmpty) continue;
                    var gap = OnScreen(card.Gap);
                    if (!gap.IntersectsWith(e.ClipRectangle)) continue;
                    BubblePaint.Draw(e.Graphics, gap, 12, theme.Accent, theme.Accent, !glass);
                    TextRenderer.DrawText(e.Graphics, "＋", Font, gap, theme.OnAccent, LineFlags | TextFormatFlags.HorizontalCenter);
                }
            }
            finally { e.Graphics.Restore(state); }
        }

        private void DrawCard(Graphics canvas, Card card, Rectangle bounds)
        {
            bool selected = card == active || card == highlighted;
            Color fill = selected ? theme.Selected : theme.Surface;
            BubblePaint.Draw(canvas, bounds, 19, fill, selected ? theme.Focus : theme.Border, !ClearGlassPaint.Active(this));
            var title = Ui.T(card.Note.Kind) + "  ·  " + card.Note.Created.ToLocalTime().ToString("MM-dd HH:mm");
            if (card.Note.Kind == "图片" && !String.IsNullOrWhiteSpace(card.Note.Text))
                title += "  ·  " + card.Note.Text.Replace('\r', ' ').Replace('\n', ' ');
            var line = new Rectangle(bounds.X + 10, bounds.Y + 5, Math.Max(1, bounds.Width - 20), Font.Height + 4);
            TextRenderer.DrawText(canvas, title, Font, line, theme.Muted, LineFlags);
            var main = FindForm() as MainWindow;
            bool resizing = main != null && main.ResizingWindow;
            if (card.ImageBounds.IsEmpty || !LoadPreview(card, resizing))
            {
                var body = new Rectangle(line.X, line.Bottom + 4, line.Width, Math.Max(1, bounds.Bottom - line.Bottom - 13));
                TextRenderer.DrawText(canvas, BodyText(card), Font, body, theme.Ink, BodyFlags);
                return;
            }
            double hover = card == hovered ? imageHover.Value : 0;
            var image = OnScreen(ImageInCard(card));
            Motion.PaintThumbnail(canvas, card.Preview, image, resizing ? 0 : hover, fill, resizing);
            if (card.Note.Id == textHitId) textHit.Paint(canvas, Motion.ThumbnailTarget(image, resizing ? 0 : hover));
        }

        private bool LoadPreview(Card card, bool resizing)
        {
            var target = ImageInCard(card).Size;
            // Quantize to 64 pixels so live resizing does not repeatedly decode the same image.
            var limit = new Size(Math.Min(1600, (target.Width + 95) / 64 * 64),
                Math.Min(1200, (target.Height + 95) / 64 * 64));
            if (card.Preview != null)
            {
                if (resizing || (card.PreviewLimit.Width >= limit.Width && card.PreviewLimit.Height >= limit.Height)) return true;
                card.Release();
            }
            if (card.Failed) return false;
            try
            {
                card.Preview = storage.LoadThumbnail(card.Note, limit);
                card.PreviewLimit = limit;
                return true;
            }
            catch (Exception error) { card.Failed = true; FeatureLog.Write("image-preview", error.Message); return false; }
        }

        private Card CardAt(Point point)
        {
            point.Y += scrollOffset;
            return cards.Find(card => card.Bounds.Contains(point));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var card = CardAt(e.Location);
            bool overImage = card != null && OnScreen(card.ImageBounds).Contains(e.Location);
            SetHovered(overImage ? card : null);
            Cursor = card != null || cards.Any(item => !item.Gap.IsEmpty && OnScreen(item.Gap).Contains(e.Location))
                ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e) { SetHovered(null); base.OnMouseLeave(e); }

        private void SetHovered(Card card)
        {
            if (card == hovered) { if (card != null) imageHover.To(1); return; }
            if (card == null) { imageHover.To(0); return; }
            hovered = card;
            imageHover.Reset();
            imageHover.To(1);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (!Viewport.Contains(e.Location)) return;
            var card = CardAt(e.Location);
            if (e.Button == MouseButtons.Right && card != null && NoteContext != null)
                NoteContext(card.Note, PointToScreen(e.Location));
            if (e.Button != MouseButtons.Left) return;
            if (card != null)
            {
                if (NoteSelected != null) NoteSelected(card.Note);
                return;
            }
            var gap = cards.Find(item => !item.Gap.IsEmpty && OnScreen(item.Gap).Contains(e.Location));
            if (gap != null && InsertRequested != null) InsertRequested(gap.Note);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || !Viewport.Contains(e.Location)) return;
            var card = CardAt(e.Location);
            if (card != null && NoteOpened != null) NoteOpened(card.Note);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Application.RemoveMessageFilter(this);
                highlightTimer.Dispose();
                textHit.Dispose();
                imageHover.Dispose();
                ReleasePreviews();
            }
            base.Dispose(disposing);
        }

        private sealed class PageScrollBar : VScrollBar
        {
            protected override void WndProc(ref Message message)
            {
                // Its old pixels belong to the previous viewport, even during a move without a size change.
                if (ClearGlassPaint.Active(this)) Native.PreventPixelCopy(ref message, true);
                base.WndProc(ref message);
            }
        }
    }
}
