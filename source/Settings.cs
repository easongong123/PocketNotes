using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private readonly StartupRegistration startupRegistration = StartupRegistration.CurrentUser;

        private void ShowSettings()
        {
            var panel = KeyChoice(notebook.Hotkey);
            var capture = KeyChoice(notebook.CaptureKey);
            var startup = new CheckBox { Text = Ui.T("登录 Windows 后启动随手夹"), AutoSize = true };
            try { startup.Checked = startupRegistration.Read() != null; }
            catch (Exception error)
            {
                FeatureLog.Write("startup-setting", error.GetType().Name);
                startup.Enabled = false;
                startup.Text = Ui.T("无法读取 Windows 自启动设置");
            }

            ShowPreferences("应用设置…", new[] { "呼出 / 收起热键", "截图热键", "开机自启动" },
                new Control[] { panel, capture, startup }, null, dialog =>
                    ApplyProjectSettings(((char)('A' + panel.SelectedIndex)).ToString(),
                        ((char)('A' + capture.SelectedIndex)).ToString(), notebook.ProjectRoot, notebook.TrashDays,
                        dialog, startWithWindows: startup.Enabled ? (bool?)startup.Checked : null));
        }

        private void ShowStorageSettings()
        {
            var root = new TextBox { Text = notebook.ProjectRoot, Dock = DockStyle.Fill };
            var days = new NumericUpDown { Minimum = 0, Maximum = 3650,
                Value = Math.Max(0, Math.Min(3650, notebook.TrashDays)), Width = UiPixels(100) };
            var pathRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pathRow.Controls.Add(root, 0, 0);
            pathRow.Controls.Add(MakeButton(Ui.T("浏览…"), delegate {
                using (var picker = new FolderBrowserDialog())
                {
                    if (Directory.Exists(root.Text)) picker.SelectedPath = root.Text;
                    if (picker.ShowDialog(pathRow.FindForm()) == DialogResult.OK) root.Text = picker.SelectedPath;
                }
            }), 1, 0);

            ShowPreferences("存储设置…", new[] { "新项目存储路径", "回收站保留天数" }, new Control[] { pathRow, days },
                Ui.T("现有项目保留原路径。回收站天数设为 0 时关闭自动清理。"), dialog =>
                    ApplyProjectSettings(notebook.Hotkey, notebook.CaptureKey, root.Text.Trim(), (int)days.Value, dialog));
        }

        private void ShowFloatingAppearance()
        {
            var visible = new CheckBox { AutoSize = true, Checked = notebook.ShowFloatingBall };
            var size = new TrackBar { Minimum = FloatingBall.MinimumLogicalSize, Maximum = FloatingBall.MaximumLogicalSize,
                Value = notebook.BallSize, TickStyle = TickStyle.None, LargeChange = 8,
                AutoSize = false, Dock = DockStyle.Fill, AccessibleName = Ui.T("悬浮球大小") };
            var sizeValue = new Label { TextAlign = ContentAlignment.MiddleRight, Dock = DockStyle.Right, Width = UiPixels(55) };
            var sizeRow = new Panel { Dock = DockStyle.Fill };
            sizeRow.Controls.Add(size);
            sizeRow.Controls.Add(sizeValue);

            var shapeIds = new[] { "circle", "rounded-square", "capsule" };
            var shape = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = UiPixels(150) };
            shape.Items.AddRange(new object[] { Ui.Format("圆形", "Circle"), Ui.T("圆角方形"), Ui.T("胶囊形") });
            shape.SelectedIndex = Array.IndexOf(shapeIds, notebook.BallShape);
            var iconIds = new[] { AppIcon.Cactus, AppIcon.Galaxy };
            var iconPicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = UiPixels(150) };
            iconPicker.Items.AddRange(new object[] { Ui.T("仙人掌"), Ui.T("银河系") });
            iconPicker.SelectedIndex = Array.IndexOf(iconIds, notebook.IconTheme);

            var floating = ball;
            Point? anchor = floating == null ? (Point?)null : floating.FrameLocation;
            Action preview = delegate {
                sizeValue.Text = size.Value + " px";
                sizeRow.Enabled = shape.Enabled = visible.Checked;
                if (floating != null) floating.ApplyAppearance(size.Value, shapeIds[shape.SelectedIndex], anchor);
                UpdateFloatingBallVisibility(visible.Checked);
            };
            visible.CheckedChanged += delegate { preview(); };
            size.ValueChanged += delegate { preview(); };
            shape.SelectedIndexChanged += delegate { preview(); };
            iconPicker.SelectedIndexChanged += delegate {
                ApplyIconTheme(iconIds[iconPicker.SelectedIndex]);
                iconPicker.FindForm().Icon = AppIcon.Window;
            };
            preview();

            bool accepted = false;
            bool wasEnabled = floating != null && floating.Enabled;
            if (floating != null) floating.Enabled = false;
            try
            {
                accepted = ShowPreferences("悬浮球和图标…", new[] { "显示桌面悬浮球", "悬浮球大小", "悬浮球形状", "应用图标" },
                    new Control[] { visible, sizeRow, shape, iconPicker }, Ui.T("悬浮球外观即时预览，保存后下次启动沿用。"),
                    dialog => ApplyProjectSettings(notebook.Hotkey, notebook.CaptureKey, notebook.ProjectRoot,
                        notebook.TrashDays, dialog, size.Value, shapeIds[shape.SelectedIndex], appIcon: iconIds[iconPicker.SelectedIndex],
                        showFloatingBall: visible.Checked));
            }
            finally
            {
                if (!accepted) ApplyIconTheme(notebook.IconTheme);
                if (floating != null && !floating.IsDisposed)
                {
                    if (!accepted) floating.ApplyAppearance(notebook.BallSize, notebook.BallShape, anchor);
                    floating.Enabled = wasEnabled;
                }
                UpdateFloatingBallVisibility(notebook.ShowFloatingBall);
            }
        }

        private bool ShowPreferences(string title, string[] labels, Control[] fields, string help, Func<Form, bool> commit)
        {
            using (var dialog = new Form {
                Text = Ui.T(title), Font = Font, AutoScaleMode = AutoScaleMode.None, Icon = AppIcon.Window,
                StartPosition = FormStartPosition.Manual, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
                AutoScroll = true, TopMost = TopMost
            })
            {
                var layout = new TableLayoutPanel { Padding = new Padding(UiPixels(16)), Margin = Padding.Empty };
                dialog.Controls.Add(layout);
                var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, Font = dialog.Font,
                    FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
                var save = (BubbleButton)MakeButton(Ui.T("保存"), delegate {
                    if (commit(dialog)) dialog.DialogResult = DialogResult.OK;
                });
                var cancel = (BubbleButton)MakeButton(Ui.T("取消"), null);
                cancel.DialogResult = DialogResult.Cancel;
                save.SetBarSize(new Size(UiPixels(66), Math.Max(UiPixels(34), dialog.Font.Height + UiPixels(10))));
                cancel.SetBarSize(save.MinimumSize);
                actions.Controls.AddRange(new Control[] { save, cancel });
                dialog.AcceptButton = save;
                dialog.CancelButton = cancel;

                var captions = labels.Select(label => new Label { Text = Ui.T(label), AutoSize = true,
                    Font = dialog.Font, Anchor = AnchorStyles.Left }).ToArray();
                int labelWidth = captions.Max(label => label.PreferredSize.Width + label.Margin.Horizontal) + UiPixels(10);
                int fieldsWidth = UiPixels(270);
                foreach (Control field in fields)
                {
                    field.Font = dialog.Font;
                    if (field.Dock == DockStyle.Fill) continue;
                    fieldsWidth = Math.Max(fieldsWidth, Math.Max(field.Width, field.PreferredSize.Width) + field.Margin.Horizontal);
                }

                Rectangle work = Screen.FromControl(this).WorkingArea;
                int maxWidth = Math.Max(1, work.Width - UiPixels(16) - (dialog.Width - dialog.ClientSize.Width));
                int maxHeight = Math.Max(1, work.Height - UiPixels(16) - (dialog.Height - dialog.ClientSize.Height));
                int availableWidth = Math.Max(1, maxWidth - SystemInformation.VerticalScrollBarWidth);
                Size actionSize = actions.GetPreferredSize(Size.Empty);
                int width = Math.Max(labelWidth + fieldsWidth, actionSize.Width) + layout.Padding.Horizontal;
                bool stacked = width > availableWidth;
                if (stacked)
                    width = Math.Max(Math.Max(labelWidth, fieldsWidth), actionSize.Width) + layout.Padding.Horizontal;
                layout.ColumnCount = stacked ? 1 : 2;
                if (!stacked) layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labelWidth));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

                int row = 0;
                int height = layout.Padding.Vertical;
                for (int index = 0; index < fields.Length; index++)
                {
                    var caption = captions[index];
                    var field = fields[index];
                    if (field.AccessibleName == null) field.AccessibleName = caption.Text;
                    if (field.Dock != DockStyle.Fill) field.Anchor = AnchorStyles.Left;
                    layout.Controls.Add(caption, 0, row);
                    int captionHeight = caption.PreferredSize.Height + caption.Margin.Vertical;
                    if (stacked)
                    {
                        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, captionHeight));
                        height += captionHeight;
                        row++;
                    }
                    layout.Controls.Add(field, stacked ? 0 : 1, row++);
                    int fieldHeight = field.GetPreferredSize(new Size(fieldsWidth, 0)).Height + field.Margin.Vertical;
                    int rowHeight = Math.Max(UiPixels(stacked ? 38 : 43), Math.Max(fieldHeight, captionHeight) + UiPixels(8));
                    layout.RowStyles.Add(new RowStyle(SizeType.Absolute, rowHeight));
                    height += rowHeight;
                }

                if (help != null)
                {
                    var hint = new Label { Text = help, AutoSize = true, Margin = new Padding(3, UiPixels(8), 3, UiPixels(6)) };
                    hint.MaximumSize = new Size(Math.Max(1, width - layout.Padding.Horizontal - hint.Margin.Horizontal), 0);
                    layout.Controls.Add(hint, 0, row++);
                    layout.SetColumnSpan(hint, layout.ColumnCount);
                    int hintHeight = hint.PreferredSize.Height + hint.Margin.Vertical;
                    layout.RowStyles.Add(new RowStyle(SizeType.Absolute, hintHeight));
                    height += hintHeight;
                }

                layout.Controls.Add(actions, 0, row);
                layout.SetColumnSpan(actions, layout.ColumnCount);
                int footerHeight = actionSize.Height + UiPixels(8);
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, footerHeight));
                height += footerHeight;
                layout.Size = new Size(width, height);
                int viewportWidth = width + (height > maxHeight ? SystemInformation.VerticalScrollBarWidth : 0);
                int viewportHeight = height + (viewportWidth > maxWidth ? SystemInformation.HorizontalScrollBarHeight : 0);
                dialog.ClientSize = new Size(Math.Min(viewportWidth, maxWidth), Math.Min(viewportHeight, maxHeight));
                dialog.MinimumSize = dialog.Size;
                if (width <= availableWidth) layout.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                dialog.Location = new Point(
                    Math.Max(work.Left, Math.Min(Left + (Width - dialog.Width) / 2, work.Right - dialog.Width)),
                    Math.Max(work.Top, Math.Min(Top + (Height - dialog.Height) / 2, work.Bottom - dialog.Height)));
                theme.Apply(dialog);
                return Motion.ShowDialog(dialog, this) == DialogResult.OK;
            }
        }

        private ComboBox KeyChoice(string letter)
        {
            var keys = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            keys.Items.AddRange("ABCDEFGHIJKLMNOPQRSTUVWXYZ".Select(ch => (object)("Ctrl + Alt + " + ch)).ToArray());
            int textWidth = keys.Items.Cast<string>().Max(text => TextRenderer.MeasureText(text, Font).Width);
            keys.Width = Math.Max(UiPixels(145), textWidth + SystemInformation.VerticalScrollBarWidth + UiPixels(12));
            keys.SelectedIndex = Math.Max(0, "ABCDEFGHIJKLMNOPQRSTUVWXYZ".IndexOf(letter ?? "J", StringComparison.Ordinal));
            return keys;
        }

        private void ApplyIconTheme(string value)
        {
            AppIcon.Select(value);
            Icon = AppIcon.Window;
            if (tray != null) tray.Icon = AppIcon.Tray;
            if (preview != null && !preview.IsDisposed) preview.Icon = AppIcon.Window;
            if (documentEditor != null && !documentEditor.IsDisposed) documentEditor.Icon = AppIcon.Window;
            if (ball != null && !ball.IsDisposed) ball.ApplyIcon(value);
        }

        internal bool ApplyProjectSettings(string panel, string capture, string root, int days, IWin32Window owner,
            int? ballSize = null, string ballShape = null, bool? startWithWindows = null, string appIcon = null,
            bool? showFloatingBall = null)
        {
            var oldPanel = notebook.Hotkey;
            var oldCapture = notebook.CaptureKey;
            var oldRoot = notebook.ProjectRoot;
            int oldDays = notebook.TrashDays;
            int oldBallSize = notebook.BallSize;
            bool oldFloatingBall = notebook.ShowFloatingBall;
            string oldBallShape = notebook.BallShape;
            string oldIcon = notebook.IconTheme;
            Point oldBallPosition = new Point(notebook.BallX, notebook.BallY);
            bool restartKeys = nativeIntegration && IsHandleCreated && (oldPanel != panel || oldCapture != capture);
            bool changedKeys = false;
            bool committed = false;
            bool changedStartup = false;
            byte[] previousStartup = null, nextStartup = null;
            try
            {
                if (panel == capture) throw new ArgumentException(Ui.T("请为呼出和截图选择不同的热键。"));
                if (String.IsNullOrWhiteSpace(root)) throw new ArgumentException(Ui.T("请选择截图存储路径。"));
                if (!Path.IsPathRooted(root)) throw new ArgumentException(Ui.T("请输入完整的存储路径。"));
                if (days < 0 || days > 3650) throw new ArgumentOutOfRangeException("days");
                if (days != oldDays && days > 0 &&
                    MessageBox.Show(owner, Ui.T("超过保留天数的回收站截图会自动彻底删除。启用此设置？"), Text,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
                root = Path.GetFullPath(root);
                if (root != oldRoot) Directory.CreateDirectory(root);
                if (restartKeys) { ReleaseShortcuts(); changedKeys = true; }
                notebook.Hotkey = panel;
                notebook.CaptureKey = capture;
                notebook.ProjectRoot = root;
                notebook.TrashDays = days;
                if (ballSize.HasValue) notebook.BallSize = FloatingBall.NormalizeSize(ballSize.Value);
                if (showFloatingBall.HasValue) notebook.ShowFloatingBall = showFloatingBall.Value;
                if (ballShape != null) notebook.BallShape = FloatingBall.NormalizeShape(ballShape);
                if (appIcon != null) notebook.IconTheme = AppIcon.Normalize(appIcon);
                if (notebook.HasBallPosition && ball != null &&
                    (notebook.BallSize != oldBallSize || notebook.BallShape != oldBallShape || notebook.IconTheme != oldIcon))
                {
                    notebook.BallX = ball.FrameLocation.X;
                    notebook.BallY = ball.FrameLocation.Y;
                }
                if (changedKeys)
                {
                    RegisterShortcuts();
                    if (!hotkeyReady || !captureHotkey)
                        throw new InvalidOperationException(Ui.T("这个组合键已被占用。请换一个字母。"));
                }
                if (startWithWindows.HasValue)
                {
                    previousStartup = startupRegistration.Read();
                    nextStartup = startWithWindows.Value ? StartupRegistration.CreateLink(Application.ExecutablePath) : null;
                    changedStartup = !StartupRegistration.SameContents(previousStartup, nextStartup);
                    if (changedStartup) startupRegistration.Write(nextStartup);
                }
                if (!Save()) return false;
                committed = true;
                FeatureLog.Write("settings", "Application settings saved.");
            }
            catch (Exception error)
            {
                FeatureLog.Write("settings", error.Message);
                MessageBox.Show(owner, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            finally
            {
                if (!committed)
                {
                    if (changedStartup)
                    {
                        try
                        {
                            if (StartupRegistration.SameContents(startupRegistration.Read(), nextStartup))
                                startupRegistration.Write(previousStartup);
                        }
                        catch (Exception error)
                        {
                            FeatureLog.Write("startup-setting", error.GetType().Name);
                            MessageBox.Show(owner, Ui.T("无法恢复之前的自启动设置，请检查 Windows 的启动应用。"),
                                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    }
                    if (changedKeys) ReleaseShortcuts();
                    notebook.Hotkey = oldPanel;
                    notebook.CaptureKey = oldCapture;
                    notebook.ProjectRoot = oldRoot;
                    notebook.TrashDays = oldDays;
                    notebook.BallSize = oldBallSize;
                    notebook.ShowFloatingBall = oldFloatingBall;
                    notebook.BallShape = oldBallShape;
                    notebook.IconTheme = oldIcon;
                    notebook.BallX = oldBallPosition.X;
                    notebook.BallY = oldBallPosition.Y;
                    if (changedKeys) RegisterShortcuts();
                    UpdateStatus();
                }
            }
            if (appIcon != null) ApplyIconTheme(notebook.IconTheme);
            if (showFloatingBall.HasValue) UpdateFloatingBallVisibility(notebook.ShowFloatingBall);
            UpdateStatus();
            CleanExpiredTrash();
            return true;
        }
    }
}
