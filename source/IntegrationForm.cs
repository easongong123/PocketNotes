using System;
using System.Drawing;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed class IntegrationForm : Form
    {
        private readonly Appearance theme;
        private readonly BufferedLayoutPanel layout = new BufferedLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1 };
        private readonly BufferedLayoutPanel fields = new BufferedLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        private readonly BufferedFlowPanel actions = new BufferedFlowPanel { Dock = DockStyle.Fill, AutoSize = true };
        private readonly Label status = new Label { AutoSize = true };
        private int row;

        internal IntegrationForm(string title, Font font, Appearance theme, int width, int height)
        {
            this.theme = theme;
            Text = title;
            Font = font;
            Icon = AppIcon.Window;
            ClientSize = new Size(width, height);
            MinimumSize = new Size(width - 70, height - 30);
            ShowInTaskbar = false;
            MinimizeBox = MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            layout.Padding = new Padding(12);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.Controls.Add(fields, 0, 0);
            var bottom = new BufferedFlowPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            status.MaximumSize = new Size(width - 44, 0);
            bottom.Controls.Add(status);
            bottom.Controls.Add(actions);
            layout.Controls.Add(bottom, 0, 2);
            Controls.Add(layout);
            Shown += delegate { theme.Apply(this); };
        }

        internal void Field(string label, Control input)
        {
            fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fields.Controls.Add(new Label { Text = label, Anchor = AnchorStyles.Left, AutoSize = true, Margin = new Padding(3, 3, 12, 3) }, 0, row);
            if (input.AccessibleName == null) input.AccessibleName = label;
            input.Dock = DockStyle.Fill;
            fields.Controls.Add(input, 1, row++);
        }

        internal TextBox TextField(string label, string value, bool secret = false)
        {
            var input = new TextBox { Text = value, UseSystemPasswordChar = secret, MaxLength = 4096 };
            Field(label, input);
            return input;
        }

        internal void Notice(string text)
        {
            var note = new Label { Text = text, AutoSize = true, MaximumSize = new Size(ClientSize.Width - 90, 0), Margin = new Padding(3, 7, 3, 9) };
            fields.Controls.Add(note, 0, row++);
            fields.SetColumnSpan(note, 2);
        }

        internal void Body(Control content) { layout.Controls.Add(content, 0, 1); }
        internal void Status(string value) { status.Text = value; }

        internal Button Button(string label)
        {
            var button = new BubbleButton(label);
            actions.Controls.Add(button);
            return button;
        }

        internal void AddClose()
        {
            var close = Button(Ui.T("关闭"));
            close.DialogResult = DialogResult.Cancel;
            CancelButton = close;
        }

        internal void ConfigureSave(Action save, string label = null)
        {
            var button = Button(label ?? Ui.T("保存"));
            button.Click += delegate {
                try { save(); DialogResult = DialogResult.OK; }
                catch (Exception error) { Status(error.Message); }
            };
            AddClose();
            AcceptButton = button;
        }
    }
}
