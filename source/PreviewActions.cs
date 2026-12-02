using System;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed class PreviewActions : FlowLayoutPanel
    {
        private readonly Label status = new Label { AutoSize = true, Margin = new Padding(8, 11, 0, 4) };

        internal event Action CopyRequested;
        internal event Action DeleteRequested;

        internal PreviewActions(DockStyle dock)
        {
            Dock = dock;
            AutoSize = true;
            Padding = new Padding(8, 4, 8, 4);
            DoubleBuffered = true;

            var copy = new BubbleButton(Ui.T("复制"));
            copy.Click += delegate { if (CopyRequested != null) CopyRequested(); };
            var delete = new BubbleButton(Ui.T("删除"));
            delete.Click += delegate { if (DeleteRequested != null) DeleteRequested(); };
            Controls.AddRange(new Control[] { copy, delete, status });
        }

        internal void ShowStatus(string message) { status.Text = message; }
    }
}
