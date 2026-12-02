using System;
using System.Drawing;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private Form firstRunGuide;

        private void ShowFirstRunGuide()
        {
            if (notebook.QuickStartShown || firstRunGuide != null || closing || IsDisposed
                || !Visible || WindowState == FormWindowState.Minimized || !CanRunDesktopCommand()) return;

            Action selected = null;
            using (var guide = new Form {
                Text = Ui.T("快速上手"), Font = Font, Icon = AppIcon.Window, ShowInTaskbar = false,
                MinimizeBox = false, MaximizeBox = false, StartPosition = FormStartPosition.CenterParent,
                AutoScaleMode = AutoScaleMode.Dpi, TopMost = TopMost
            })
            {
                int width = Math.Min(UiPixels(530), Screen.FromControl(this).WorkingArea.Width - UiPixels(64));
                var cards = new BufferedFlowPanel { Dock = DockStyle.Fill, AutoScroll = true,
                    WrapContents = false, FlowDirection = FlowDirection.TopDown, Padding = new Padding(UiPixels(14)) };
                int textWidth = Math.Max(160, width - cards.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
                Action<string, string, Action> add = (title, hint, launch) => {
                    var button = MakeButton(Ui.T(title), null);
                    button.Click += delegate { selected = launch; guide.DialogResult = DialogResult.OK; };
                    cards.Controls.Add(button);
                    cards.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(textWidth, 0),
                        Margin = new Padding(UiPixels(4), UiPixels(2), UiPixels(4), UiPixels(11)), Text = Ui.T(hint) });
                };
                add("区域截图", "选好区域后，点「✓」复制到剪贴板，点「存入随手夹」归档。", StartCapture);
                add("搜索", "可以搜文件名、备注和图片里的文字。", delegate { search.Focus(); search.SelectAll(); });
                add("贴图管理", "开启鼠标穿透后，可以从「截图工具」或系统托盘恢复鼠标操作和关闭贴图。", ShowQuickStartPinActions);
                add("导出备份…", "普通备份包含图片和备注。私密夹需要单独备份。", ExportBackup);
                var close = MakeButton(Ui.T("关闭"), null);
                close.DialogResult = DialogResult.Cancel;
                guide.CancelButton = close;
                cards.Controls.Add(close);
                guide.Controls.Add(cards);
                guide.Shown += delegate {
                    theme.Apply(guide);
                    guide.Activate();
                };
                WindowSizing.FitContent(guide, cards);
                guide.Width = Math.Max(guide.Width, width);
                firstRunGuide = guide;
                try { guide.ShowDialog(this); }
                finally { firstRunGuide = null; }
            }
            if (closing || IsDisposed) return;
            notebook.QuickStartShown = true;
            Save(true);
            if (selected != null) selected();
        }

        private void ShowQuickStartPinActions()
        {
            BeginInvoke((MethodInvoker)delegate {
                if (Visible && !IsDisposed) captureToolsButton.PerformClick();
            });
        }
    }
}
