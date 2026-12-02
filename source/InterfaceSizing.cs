using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes
{
    public sealed class InterfaceSizes
    {
        internal const int MinScale = 80, MaxScale = 130;
        internal const int MinSidebar = 5, MaxSidebar = 95;
        internal const int MinFont = 9, MaxFont = 14;

        public int TopPercent = 100;
        public int BottomPercent = 100;
        public int SidebarPercent = 43;
        public int FontPoints = 10;

        internal InterfaceSizes Normalized()
        {
            return new InterfaceSizes {
                TopPercent = Clamp(TopPercent, MinScale, MaxScale),
                BottomPercent = Clamp(BottomPercent, MinScale, MaxScale),
                SidebarPercent = Clamp(SidebarPercent, MinSidebar, MaxSidebar),
                FontPoints = Clamp(FontPoints, MinFont, MaxFont)
            };
        }

        internal static int Clamp(int value, int min, int max)
        {
            return Math.Max(min, Math.Min(max, value));
        }
    }

    internal sealed partial class MainWindow
    {
        private BufferedLayoutPanel mainLayout, footerLayout;
        private BubblePanel composeLayout;
        private BufferedFlowPanel detailActions;
        private InterfaceSizes activeInterfaceSizes;
        private bool fittingWorkspace, workspaceFitQueued;

        private int UiPixels(int pixels, int percent = 100)
        {
            return Math.Max(1, (int)Math.Round(pixels * (DeviceDpi / 96.0) * percent / 100.0));
        }

        private void ApplyInterfaceSizes(InterfaceSizes sizes)
        {
            activeInterfaceSizes = sizes;
            int scrollOffset = page.ScrollOffset;
            mainLayout.SuspendLayout();
            try
            {
                Font = GetInterfaceFont(sizes.FontPoints, FontStyle.Regular);
                headerTitle.Font = GetInterfaceFont(sizes.FontPoints + (Ui.Language == "zh" ? 7 : 3), FontStyle.Bold);

                int topScale = sizes.TopPercent, bottomScale = sizes.BottomPercent;
                int titleButtonHeight = SizeBarButtons(header, topScale);
                SizeBarButtons(captionButtons, topScale);
                SizeBarButtons(quickActions, topScale);
                quickActions.Padding = new Padding(0, 0, 0, UiPixels(8, topScale));
                languageButton.Margin = new Padding(UiPixels(8, topScale), UiPixels(4, topScale), 0, UiPixels(4, topScale));
                headerTitle.Margin = new Padding(0, Math.Max(UiPixels(4, topScale),
                    (titleButtonHeight + UiPixels(8, topScale) - headerTitle.Height) / 2), UiPixels(10, topScale), 0);
                mainLayout.RowStyles[0].Height = Math.Max(UiPixels(49, topScale),
                    Math.Max(titleButtonHeight + UiPixels(11, topScale), headerTitle.Height + headerTitle.Margin.Vertical + UiPixels(4, topScale)));

                FitFilterCaptions();
                folderPicker.ItemHeight = Math.Max(UiPixels(16), Font.Height + UiPixels(2));
                int fieldHeight = Math.Max(UiPixels(34, topScale),
                    Math.Max(search.PreferredHeight, folderPicker.PreferredHeight) + UiPixels(8));
                foreach (var field in folderFilters.Controls.OfType<RoundedField>()) field.Height = fieldHeight;
                mainLayout.RowStyles[1].Height = fieldHeight + UiPixels(9, topScale);

                SizeBarButtons(detailActions, bottomScale);
                int footerHeight = SizeBarButtons(footerLayout, bottomScale);
                mainLayout.RowStyles[4].Height = Math.Max(UiPixels(38, bottomScale),
                    Math.Max(Font.Height, footerHeight) + UiPixels(8, bottomScale));
                list.ItemHeight = Math.Min(255, NoteLineHeight * 2 + UiPixels(16));
                var composeLabel = composeLayout.GetControlFromPosition(0, 0);
                composeLayout.RowStyles[0].Height = Math.Max(UiPixels(22), composeLabel.Font.Height + composeLabel.Margin.Vertical);

                options.Font = Font;
                tray.ContextMenuStrip.Font = Font;
                foreach (Control button in quickActions.Controls)
                    if (button.ContextMenuStrip != null) button.ContextMenuStrip.Font = Font;
                if (preview != null && !preview.IsDisposed) preview.Font = Font;
                if (documentEditor != null && !documentEditor.IsDisposed) documentEditor.Font = Font;
            }
            finally { mainLayout.ResumeLayout(true); }
            FitSidebar();
            FitWorkspaceMinimum();
            page.RestoreScroll(scrollOffset);
            QueueGlassRepaint();
        }

        private void QueueWorkspaceMinimum()
        {
            if (!IsHandleCreated || Disposing || IsDisposed || workspaceFitQueued) return;
            workspaceFitQueued = true;
            BeginInvoke((MethodInvoker)delegate {
                workspaceFitQueued = false;
                if (!Disposing && !IsDisposed) FitWorkspaceMinimum();
            });
        }

        private void FitWorkspaceMinimum()
        {
            // Minimized layout uses the icon-sized client area and can overwrite the restore bounds.
            if (!IsHandleCreated || WindowState == FormWindowState.Minimized || fittingWorkspace || detailActions.Width <= 0) return;
            fittingWorkspace = true;
            try
            {
                var rows = mainLayout.GetRowHeights();
                int chrome = Height - ClientSize.Height + mainLayout.Padding.Vertical + rows[0] + rows[1] + rows[2] + rows[4];
                int actionHeight = detailActions.GetPreferredSize(new Size(detailActions.Width, 0)).Height;
                int viewport = Math.Max(UiPixels(100), page.ComposerHeight + UiPixels(14));
                int body = actionHeight + detailActions.Margin.Vertical + detailActions.Parent.Padding.Vertical + viewport;
                int height = Math.Min(Screen.FromControl(this).WorkingArea.Height, Math.Max(UiPixels(420), chrome + body));
                if (MinimumSize.Height != height) MinimumSize = new Size(MinimumSize.Width, height);
            }
            finally { fittingWorkspace = false; }
        }

        private int SizeBarButtons(Control bar, int percent)
        {
            int vertical = UiPixels(4, percent), gap = UiPixels(bar == quickActions ? 8 : 6, percent);
            int height = Math.Max(UiPixels(34, percent), Font.Height + UiPixels(10, percent));
            bar.SuspendLayout();
            try
            {
                foreach (var button in bar.Controls.OfType<BubbleButton>())
                {
                    button.Margin = new Padding(0, vertical, gap, vertical);
                    button.Padding = new Padding(UiPixels(5, percent), 0, UiPixels(5, percent), 0);
                    button.SetBarSize(new Size(button.AutoSize ? UiPixels(54, percent) : height, height));
                }
            }
            finally { bar.ResumeLayout(true); }
            return height;
        }

        private void FitSidebar()
        {
            int span = split.ClientSize.Width - split.SplitterWidth;
            int maximum = span - split.Panel2MinSize;
            if (maximum < split.Panel1MinSize) return;
            int wanted = InterfaceSizes.Clamp((int)Math.Round(span * activeInterfaceSizes.SidebarPercent / 100.0),
                split.Panel1MinSize, maximum);
            if (wanted != split.SplitterDistance) split.SplitterDistance = wanted;
        }

        private void RememberSidebar()
        {
            int span = split.ClientSize.Width - split.SplitterWidth;
            if (span <= 0) return;
            int percent = InterfaceSizes.Clamp((int)Math.Round(split.SplitterDistance * 100.0 / span),
                InterfaceSizes.MinSidebar, InterfaceSizes.MaxSidebar);
            if (percent == notebook.InterfaceSizes.SidebarPercent) return;
            notebook.InterfaceSizes.SidebarPercent = percent;
            activeInterfaceSizes.SidebarPercent = percent;
            Save(true);
        }

        private void ShowInterfaceSizes()
        {
            var saved = notebook.InterfaceSizes;
            var beforePreview = Bounds;
            bool restoreBounds = WindowState == FormWindowState.Normal;
            using (var dialog = new Form {
                Text = Ui.T("界面大小…"), Font = Font, AutoScaleMode = AutoScaleMode.None, Icon = AppIcon.Window,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
                AutoScroll = true
            })
            {
                var layout = new TableLayoutPanel { ColumnCount = 3, RowCount = 6,
                    Padding = new Padding(UiPixels(18)), Margin = Padding.Empty };
                dialog.Controls.Add(layout);

                var topSize = AddSizeInput(layout, 0, "顶部栏大小", saved.TopPercent, InterfaceSizes.MinScale, InterfaceSizes.MaxScale, "%");
                var bottomSize = AddSizeInput(layout, 1, "底部栏大小", saved.BottomPercent, InterfaceSizes.MinScale, InterfaceSizes.MaxScale, "%");
                var sidebar = AddSizeInput(layout, 2, "左侧栏宽度", saved.SidebarPercent, InterfaceSizes.MinSidebar, InterfaceSizes.MaxSidebar, "%");
                var font = AddSizeInput(layout, 3, "全局字号", saved.FontPoints, InterfaceSizes.MinFont, InterfaceSizes.MaxFont, "pt");
                var hint = new Label { Text = Ui.T("调整会即时预览。窗口较窄时，两栏会各自保留最小宽度。"),
                    Dock = DockStyle.Fill, Margin = new Padding(0, UiPixels(10), 0, UiPixels(10)) };
                layout.Controls.Add(hint, 0, 4);
                layout.SetColumnSpan(hint, 3);

                Func<InterfaceSizes> read = () => new InterfaceSizes { TopPercent = (int)topSize.Value,
                    BottomPercent = (int)bottomSize.Value, SidebarPercent = (int)sidebar.Value, FontPoints = (int)font.Value };
                bool updating = false;
                EventHandler previewSize = delegate { if (!updating) ApplyInterfaceSizes(read()); };
                foreach (var input in new[] { topSize, bottomSize, sidebar, font }) input.ValueChanged += previewSize;
                var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft,
                    Dock = DockStyle.Fill, Margin = Padding.Empty };
                var reset = MakeButton(Ui.T("恢复默认大小"), delegate {
                    var values = new InterfaceSizes();
                    updating = true;
                    try
                    {
                        topSize.Value = values.TopPercent;
                        bottomSize.Value = values.BottomPercent;
                        sidebar.Value = values.SidebarPercent;
                        font.Value = values.FontPoints;
                    }
                    finally { updating = false; }
                    ApplyInterfaceSizes(values);
                });
                var cancel = MakeButton(Ui.T("取消"), null);
                cancel.DialogResult = DialogResult.Cancel;
                var save = MakeButton(Ui.T("保存"), delegate {
                    notebook.InterfaceSizes = read();
                    if (!Save()) { notebook.InterfaceSizes = saved; return; }
                    ApplyInterfaceSizes(notebook.InterfaceSizes);
                    dialog.DialogResult = DialogResult.OK;
                });
                buttons.Controls.AddRange(new Control[] { save, cancel, reset });
                foreach (BubbleButton button in buttons.Controls)
                {
                    button.Margin = new Padding(UiPixels(8), UiPixels(4), 0, 0);
                    button.SetBarSize(new Size(UiPixels(64), Math.Max(UiPixels(32), dialog.Font.Height + UiPixels(10))));
                }
                layout.Controls.Add(buttons, 0, 5);
                layout.SetColumnSpan(buttons, 3);
                dialog.AcceptButton = save;
                dialog.CancelButton = cancel;
                theme.Apply(dialog);
                SizeInterfaceDialog(dialog, layout, hint, buttons);
                try { Motion.ShowDialog(dialog, this); }
                finally
                {
                    if (dialog.DialogResult != DialogResult.OK)
                    {
                        ApplyInterfaceSizes(saved);
                        if (restoreBounds) Bounds = beforePreview;
                    }
                }
            }
        }

        private void SizeInterfaceDialog(Form dialog, TableLayoutPanel layout, Label hint, FlowLayoutPanel buttons)
        {
            int labelWidth = 0, numberWidth = 0, unitWidth = 0, rowHeight = UiPixels(38);
            for (int row = 0; row < 4; row++)
            {
                var label = layout.GetControlFromPosition(0, row);
                var number = (NumericUpDown)layout.GetControlFromPosition(1, row);
                var unit = layout.GetControlFromPosition(2, row);
                labelWidth = Math.Max(labelWidth, label.GetPreferredSize(Size.Empty).Width + label.Margin.Horizontal);
                numberWidth = Math.Max(numberWidth, number.MinimumSize.Width + number.Margin.Horizontal);
                unitWidth = Math.Max(unitWidth, unit.GetPreferredSize(Size.Empty).Width + unit.Margin.Horizontal);
                rowHeight = Math.Max(rowHeight, Math.Max(number.PreferredHeight, label.PreferredSize.Height) + UiPixels(8));
            }
            int buttonWidth = buttons.Controls.Cast<Control>().Sum(button => button.PreferredSize.Width + button.Margin.Horizontal);
            int pageWidth = Math.Max(labelWidth + numberWidth + unitWidth, buttonWidth) + layout.Padding.Horizontal;
            int width = Math.Max(UiPixels(390), pageWidth);
            var screen = Screen.FromControl(this).WorkingArea;
            int maxWidth = Math.Max(1, screen.Width - UiPixels(24) - (dialog.Width - dialog.ClientSize.Width));
            int maxHeight = Math.Max(1, screen.Height - UiPixels(24) - (dialog.Height - dialog.ClientSize.Height));
            int height = MeasureInterfaceDialog(layout, hint, buttons, width, labelWidth, numberWidth, rowHeight);
            if (width > maxWidth || height > maxHeight)
            {
                width = Math.Max(pageWidth, Math.Min(width, maxWidth - SystemInformation.VerticalScrollBarWidth));
                height = MeasureInterfaceDialog(layout, hint, buttons, width, labelWidth, numberWidth, rowHeight);
            }
            layout.Size = new Size(width, height);
            dialog.ClientSize = new Size(Math.Min(width, maxWidth), Math.Min(height, maxHeight));
            dialog.MinimumSize = dialog.Size;
            if (width <= maxWidth && height <= maxHeight)
                layout.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        }

        private static int MeasureInterfaceDialog(TableLayoutPanel layout, Label hint, FlowLayoutPanel buttons, int width,
            int labelWidth, int numberWidth, int rowHeight)
        {
            int contentWidth = width - layout.Padding.Horizontal;
            layout.ColumnStyles.Clear();
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labelWidth));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, numberWidth));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Clear();
            for (int row = 0; row < 4; row++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, rowHeight));
            // AutoSize is needed to ask Label for the height of wrapped text.
            hint.AutoSize = true;
            int hintHeight = hint.GetPreferredSize(new Size(contentWidth, 0)).Height + hint.Margin.Vertical;
            hint.AutoSize = false;
            int footerHeight = buttons.GetPreferredSize(new Size(contentWidth, 0)).Height;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, hintHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, footerHeight));
            return layout.Padding.Vertical + rowHeight * 4 + hintHeight + footerHeight;
        }

        private NumericUpDown AddSizeInput(TableLayoutPanel layout, int row, string key, int value, int min, int max, string unit)
        {
            string name = Ui.T(key);
            int width = Math.Max(UiPixels(84), layout.Font.Height * 4);
            var number = new NumericUpDown { Minimum = min, Maximum = max, Value = value,
                Width = width, MinimumSize = new Size(width, 0), Anchor = AnchorStyles.Left, AccessibleName = name,
                Margin = new Padding(0, 0, UiPixels(10), 0) };
            var label = new Label { Text = name, AutoSize = true, Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, UiPixels(24), 0) };
            layout.Controls.Add(label, 0, row);
            layout.Controls.Add(number, 1, row);
            layout.Controls.Add(new Label { Text = unit, AutoSize = true, Anchor = AnchorStyles.Left }, 2, row);
            return number;
        }
    }
}
