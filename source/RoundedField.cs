using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed class RoundedField : Panel
    {
        private readonly Control input;
        private Appearance theme = Appearance.All[0];

        internal RoundedField(TextBox input) : this((Control)input, input.Multiline ? 61 : 34)
        {
            input.BorderStyle = BorderStyle.None;
        }

        internal RoundedField(ComboBox input) : this((Control)input, 34) { }

        private RoundedField(Control input, int height)
        {
            this.input = input;
            Height = height;
            Dock = DockStyle.Top;
            DoubleBuffered = true;
            ResizeRedraw = true;
            TabStop = false;
            Controls.Add(input);
            input.GotFocus += delegate { Invalidate(); };
            input.LostFocus += delegate { Invalidate(); };
        }

        internal void ApplyTheme(Appearance value)
        {
            theme = value;
            Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (input == null) return;
            int padding = Math.Max(5, Font.Height / 3);
            int height;
            var box = input as TextBox;
            if (box == null) height = ((ComboBox)input).PreferredHeight;
            else height = box.Multiline ? Height - padding * 2 : box.PreferredHeight;
            input.SetBounds(padding, Math.Max(1, (Height - height) / 2),
                Math.Max(1, Width - padding * 2), Math.Max(1, height));
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            bool onCard = Parent is BubblePanel;
            var main = FindForm() as MainWindow;
            bool glass = !onCard && main != null && main.PaintGlass;
            Color surround = onCard ? theme.Surface : glass ? ClearGlassPaint.Key : BackColor;
            using (var brush = new SolidBrush(surround)) e.Graphics.FillRectangle(brush, e.ClipRectangle);
            Color edge = input.Focused ? theme.Focus : theme.Border;
            int radius = Math.Max(6, Font.Height / 2);
            if (glass && Width > 1 && Height > 1)
            {
                using (var field = ClearGlassPaint.RenderWithMatte(ClientSize, main.GlassMatte,
                    graphics => BubblePaint.Draw(graphics, ClientRectangle, radius, theme.Surface, edge)))
                    e.Graphics.DrawImageUnscaled(field, Point.Empty);
            }
            else BubblePaint.Draw(e.Graphics, ClientRectangle, radius, theme.Surface, edge, !glass);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !input.Focus()) return;
            var combo = input as ComboBox;
            if (combo != null) combo.DroppedDown = true;
        }
    }

    internal sealed class FolderPicker : ComboBox
    {
        internal FolderPicker()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnSelectedIndexChanged(EventArgs e)
        {
            base.OnSelectedIndexChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            int arrow = Math.Max(14, Font.Height);
            var bounds = new Rectangle(3, 0, Math.Max(0, Width - arrow - 3), Height);
            TextRenderer.DrawText(e.Graphics, GetItemText(SelectedItem), Font, bounds, ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float x = Width - arrow / 2f;
            float y = Height / 2f;
            float radius = Math.Max(3, Font.Height / 6f);
            using (var pen = new Pen(ForeColor, 1.15f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                e.Graphics.DrawLines(pen, new[] { new PointF(x - radius, y - 2), new PointF(x, y + 2), new PointF(x + radius, y - 2) });
        }
    }
}
