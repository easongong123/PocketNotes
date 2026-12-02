using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private readonly ToolStripMenuItem glassMenu = new ToolStripMenuItem("背景外观");
        private readonly ToolStripMenuItem glassStrength = new ToolStripMenuItem("底色浓度…");
        private FlowLayoutPanel captionButtons;
        private Control titleBar;
        private BubbleButton resizeGrip;
        private readonly Dictionary<string, Font> interfaceFonts = new Dictionary<string, Font>();
        private GlassBacking glassBacking;
        private bool syncingBacking;
        private bool glassUnavailable;
        private Rectangle glassFrame;
        private Appearance glassTheme;
        private int glassOpacity;
        private Control frameDragSource;
        private Point frameDragStart;
        private readonly Timer resizeTimer = new Timer { Interval = 16 };
        private Rectangle resizeStartBounds, resizeTargetBounds;
        private Point resizeStartPointer;
        private ResizeEdges glassResizeEdges;
        private bool glassResizing;
        private bool resizingSurfaces;
        private bool glassRepaintQueued;
        private bool glassRestorePending;
        private bool glassRestoreQueued;

        internal string BackdropMode
        {
            get
            {
                if (notebook == null || (glassUnavailable && notebook.Backdrop != "mica")
                    || (micaUnavailable && notebook.Backdrop == "mica")) return "solid";
                return ResolveBackdrop(notebook.Backdrop, notebook.ClearGlass, Environment.OSVersion.Version.Build);
            }
        }

        internal static string ResolveBackdrop(string mode, bool glassEnabled, int windowsBuild)
        {
            if (mode == "clear") return "soft";
            if (mode == "soft" || mode == "solid") return mode;
            if (mode == "mica") return windowsBuild >= 22621 ? "mica" : "solid";
            return glassEnabled && windowsBuild >= 22000 ? "soft" : "solid";
        }
        internal bool IsGlass { get { return BackdropMode == "soft"; } }
        internal bool PaintGlass { get { return IsGlass && !resizingSurfaces; } }
        internal bool ResizingWindow { get { return resizingSurfaces; } }
        internal Color GlassMatte { get { return theme.Background; } }
        internal Color GlassSurface { get { return theme.Surface; } }

        private void AddAppearanceOptions(ToolStripItemCollection items)
        {
            items.Add(themeMenu);
            AddBackdropChoice("柔和玻璃", "soft");
            AddBackdropChoice("实色背景", "solid");
            if (MicaSupported) AddBackdropChoice("系统云母（Windows 11）", "mica");
            glassMenu.DropDownItems.Add(new ToolStripSeparator());
            glassStrength.Click += delegate { EditGlassStrength(); };
            glassMenu.DropDownItems.Add(glassStrength);
            items.Add(glassMenu);
            items.Add(Ui.T("界面大小…"), null, delegate { ShowInterfaceSizes(); });
            items.Add(Ui.T("悬浮球和图标…"), null, delegate { ShowFloatingAppearance(); });
        }

        private Control languageButton;

        private Control BuildLanguageButton()
        {
            var button = MakeButton("Language ▾", null);
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.AccessibleName = "Language / 语言";
            var menu = new ContextMenuStrip();
            AddLanguageChoices(menu.Items);
            menu.Opening += delegate {
                MarkActiveLanguage(menu.Items);
                theme.ApplyMenu(menu);
            };
            button.ContextMenuStrip = menu;
            button.Click += delegate { menu.Show(button, new Point(button.Width, button.Height), ToolStripDropDownDirection.BelowLeft); };
            button.Disposed += delegate { menu.Dispose(); };
            return button;
        }

        private void AddLanguageChoices(ToolStripItemCollection items)
        {
            for (int i = 0; i < Ui.LanguageIds.Length; i++)
            {
                string id = Ui.LanguageIds[i];
                var item = new ToolStripMenuItem(Ui.LanguageNames[i]) { Tag = id };
                item.Click += delegate { ChangeLanguage(id); };
                items.Add(item);
            }
        }

        private void MarkActiveLanguage(ToolStripItemCollection items)
        {
            foreach (ToolStripMenuItem choice in items)
                choice.Checked = (string)choice.Tag == Ui.Language;
        }

        private void AddBackdropChoice(string label, string mode)
        {
            var item = new ToolStripMenuItem(label) { Tag = mode };
            item.Click += delegate { ChangeBackdrop(mode); };
            glassMenu.DropDownItems.Add(item);
        }

        private BubbleButton MakeIconButton(string title, Glyph glyph, Action action)
        {
            var button = (BubbleButton)MakeButton(title, action);
            button.UseGlyph(glyph, true);
            return button;
        }

        private Control BuildTitleBar()
        {
            var strip = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            strip.Controls.Add(header, 0, 0);
            captionButtons = new BufferedFlowPanel { Dock = DockStyle.Fill, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
            AddCaptionButton(Ui.T("最小化"), Glyph.Minimize, MinimizeToTaskbar);
            AddCaptionButton(Ui.T("最大化或还原"), Glyph.Maximize, ToggleMaximized);
            AddCaptionButton(Ui.T("收起到系统托盘"), Glyph.Close, HideWindow);
            strip.Controls.Add(captionButtons, 1, 0);
            headerTitle.Cursor = Cursors.SizeAll;
            titleBar = strip;
            return strip;
        }

        private void AddCaptionButton(string text, Glyph glyph, Action action)
        {
            var button = (BubbleButton)MakeButton(text, action);
            button.UseGlyph(glyph, false);
            captionButtons.Controls.Add(button);
        }

        private Control BuildResizeGrip()
        {
            resizeGrip = (BubbleButton)MakeButton(Ui.T("调整窗口大小"), null);
            resizeGrip.UseGlyph(Glyph.Resize, false);
            resizeGrip.Cursor = Cursors.SizeNWSE;
            resizeGrip.TabStop = false;
            resizeTimer.Tick += delegate {
                resizeTimer.Stop();
                if (glassResizing) ApplyPendingResize();
            };
            resizeGrip.MouseDown += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left)
                    BeginGlassResize(Cursor.Position, ResizeEdges.Right | ResizeEdges.Bottom);
            };
            resizeGrip.MouseCaptureChanged += delegate {
                if (!resizeGrip.Capture) FinishGlassResize(true);
            };
            return resizeGrip;
        }

        private ResizeEdges GlassResizeHit(Point pointer)
        {
            return IsGlass && WindowState == FormWindowState.Normal
                ? WindowSizing.HitTest(Bounds, pointer, UiPixels(8))
                : ResizeEdges.None;
        }

        private void BeginGlassResize(Point pointer, ResizeEdges edges)
        {
            if (!IsGlass || glassResizing || WindowState != FormWindowState.Normal) return;
            if (!ContainsFocus) Activate();
            resizeStartPointer = pointer;
            resizeStartBounds = resizeTargetBounds = Bounds;
            glassResizeEdges = edges;
            glassResizing = true;
            resizeGrip.Capture = true;
            Cursor.Current = WindowSizing.CursorFor(edges);
        }

        private void QueueGlassResize(Point pointer)
        {
            var delta = new Point(pointer.X - resizeStartPointer.X, pointer.Y - resizeStartPointer.Y);
            var next = WindowSizing.Resize(resizeStartBounds, delta, glassResizeEdges, MinimumSize);
            if (next == resizeTargetBounds) return;
            resizeTargetBounds = next;
            if (!resizeTimer.Enabled) resizeTimer.Start();
        }

        private void ApplyPendingResize()
        {
            if (resizeTargetBounds == Bounds) return;
            SetResizeSurfaces(true);
            // The action bar can wrap as the width changes and increase the minimum height.
            Bounds = resizeTargetBounds;
            if ((glassResizeEdges & ResizeEdges.Top) != 0 && Height > resizeTargetBounds.Height)
                Top = resizeTargetBounds.Bottom - Height;
        }

        private void FinishGlassResize(bool apply)
        {
            if (!glassResizing) return;
            glassResizing = false;
            resizeTimer.Stop();
            resizeGrip.Capture = false;
            try
            {
                if (apply) ApplyPendingResize();
                else if (!Disposing && !IsDisposed && resizingSurfaces) Bounds = resizeStartBounds;
            }
            finally
            {
                if (!Disposing && !IsDisposed) SetResizeSurfaces(false);
            }
            if (apply && Bounds != resizeStartBounds && !closing && !capturing) RememberView();
        }

        private void SetResizeSurfaces(bool active)
        {
            if (resizingSurfaces == active) return;
            resizingSurfaces = active;
            if (active)
            {
                ResetTransparentContainers(this);
                ApplyTheme();
                TransparencyKey = Color.Empty;
                AllowTransparency = false;
                if (Visible && IsHandleCreated) Native.PaintResizedWindow(Handle);
                if (glassBacking != null && glassBacking.Visible) glassBacking.Hide();
            }
            else
            {
                ApplyTheme();
                TransparencyKey = IsGlass ? ClearGlassPaint.Key : Color.Empty;
                if (Visible && IsHandleCreated) Native.PaintResizedWindow(Handle);
            }
        }

        private void QueueGlassRepaint()
        {
            if (glassRepaintQueued || !PaintGlass || !Visible || !IsHandleCreated || Disposing || IsDisposed
                || WindowState == FormWindowState.Minimized) return;
            glassRepaintQueued = true;
            BeginInvoke((MethodInvoker)delegate {
                glassRepaintQueued = false;
                if (!PaintGlass || !Visible || !IsHandleCreated || Disposing || IsDisposed
                    || WindowState == FormWindowState.Minimized) return;
                Native.PaintResizedWindow(Handle);
            });
        }

        private void ToggleMaximized()
        {
            split.FinishDrag(false);
            FinishGlassResize(false);
            if (IsGlass) SetResizeSurfaces(true);
            try
            {
                if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
                else
                {
                    MaximizedBounds = Screen.FromControl(this).WorkingArea;
                    WindowState = FormWindowState.Maximized;
                }
            }
            finally { SetResizeSurfaces(false); }
        }

        private void BeginFrameDrag(Point position)
        {
            frameDragSource = null;
            if (!Visible || !Enabled || capturing || closing) return;
            Native.ReleaseCapture();
            if (!ContainsFocus) Activate();
            int coordinates = (position.X & 0xffff) | (position.Y << 16);
            Native.SendMessage(Handle, Native.CaptionMouseDown, new IntPtr(2), new IntPtr(coordinates));
        }

        bool IMessageFilter.PreFilterMessage(ref Message message)
        {
            const int mouseMove = 0x0200, leftDown = 0x0201, leftUp = 0x0202, leftDoubleClick = 0x0203;
            const int cancelMode = 0x001f, captureChanged = 0x0215;
            switch (message.Msg)
            {
                case leftDown:
                case leftDoubleClick:
                    frameDragSource = null;
                    if (!Visible || !Enabled || capturing || closing) return false;
                    var source = Control.FromChildHandle(message.HWnd);
                    if (source == null || (source != glassBacking && source.FindForm() != this)) return false;
                    var pointer = Cursor.Position;
                    var coordinates = message.LParam.ToInt32();
                    var press = source.Handle == message.HWnd
                        ? source.PointToScreen(new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16))))
                        : pointer;
                    var edges = GlassResizeHit(press);
                    if (edges != ResizeEdges.None)
                    {
                        BeginGlassResize(press, edges);
                        return true;
                    }
                    bool anywhere = (ModifierKeys & Keys.Alt) != 0;
                    if (!anywhere && !CanDragFrom(source, pointer)) return false;
                    if (!anywhere && IsGlass && message.Msg == leftDoubleClick
                        && titleBar.RectangleToScreen(titleBar.ClientRectangle).Contains(pointer))
                    {
                        ToggleMaximized();
                        return true;
                    }
                    if (anywhere)
                    {
                        BeginFrameDrag(pointer);
                        return true;
                    }
                    frameDragStart = pointer;
                    frameDragSource = source;
                    break;
                case mouseMove:
                    if (glassResizing)
                    {
                        Cursor.Current = WindowSizing.CursorFor(glassResizeEdges);
                        QueueGlassResize(Cursor.Position);
                        return true;
                    }
                    if (Visible && Enabled && !capturing && !closing && IsGlass)
                    {
                        var hovered = Control.FromChildHandle(message.HWnd);
                        if (hovered != null && (hovered == glassBacking || hovered.FindForm() == this))
                        {
                            var hoveredEdges = GlassResizeHit(Cursor.Position);
                            Cursor.Current = hoveredEdges == ResizeEdges.None ? hovered.Cursor : WindowSizing.CursorFor(hoveredEdges);
                        }
                    }
                    if (frameDragSource == null) break;
                    if ((message.WParam.ToInt64() & 1) == 0)
                    {
                        frameDragSource = null;
                        break;
                    }
                    var current = Cursor.Position;
                    var threshold = SystemInformation.DragSize;
                    var click = new Rectangle(frameDragStart.X - threshold.Width / 2,
                        frameDragStart.Y - threshold.Height / 2, threshold.Width, threshold.Height);
                    if (!click.Contains(current))
                    {
                        BeginFrameDrag(current);
                        return true;
                    }
                    break;
                case leftUp:
                    frameDragSource = null;
                    if (glassResizing && resizeGrip.IsHandleCreated && message.HWnd == resizeGrip.Handle)
                    {
                        QueueGlassResize(Cursor.Position);
                        FinishGlassResize(true);
                        return true;
                    }
                    break;
                case cancelMode:
                case captureChanged:
                    if (frameDragSource != null && frameDragSource.IsHandleCreated && message.HWnd == frameDragSource.Handle)
                        frameDragSource = null;
                    break;
            }
            return false;
        }

        private bool CanDragFrom(Control source, Point pointer)
        {
            if (source == list)
            {
                var point = list.PointToClient(pointer);
                int row = list.IndexFromPoint(point);
                return row == ListBox.NoMatches || !list.GetItemRectangle(row).Contains(point);
            }
            // The splitter, list rows, buttons, and editors keep their own mouse gestures.
            return source == this || source == glassBacking || (source is Panel && !(source is RoundedField)) || source is Label;
        }

        internal bool ChangeLanguage(string language)
        {
            if (Ui.NormalizeLanguage(language) != language) return false;
            if (notebook.Language == language) return true;
            string previous = notebook.Language;
            notebook.Language = language;
            if (!Save()) { notebook.Language = previous; return false; }
            Ui.SetLanguage(language);
            ApplyLanguage();
            int offset = page.ScrollOffset;
            RefreshList(Selected);
            page.RestoreScroll(offset);
            return true;
        }

        private void ApplyLanguage()
        {
            Ui.Refresh(this, languageButton);
            RefreshQuickActionLabels();
            Ui.Refresh(options);
            Ui.Refresh(tray.ContextMenuStrip);
            tray.Text = Ui.T("随手夹");
            if (ball != null) ball.RefreshLanguage();
            if (preview != null) preview.RefreshLanguage();
            ApplyInterfaceSizes(activeInterfaceSizes);
            folderPicker.Invalidate();
            list.Invalidate();
            PerformLayout();
            UpdateStatus();
        }

        private Font GetInterfaceFont(int points, FontStyle style)
        {
            string group = Ui.FontGroup + ":" + points + ":" + style;
            Font font;
            if (!interfaceFonts.TryGetValue(group, out font))
            {
                font = Ui.CreateInterfaceFont(points, style);
                interfaceFonts.Add(group, font);
            }
            // WinForms can keep an equal font instead of replacing it.
            // Keep every assigned font alive until the controls are disposed.
            return font;
        }

        private void ReleaseInterfaceFonts()
        {
            foreach (var font in interfaceFonts.Values) font.Dispose();
            interfaceFonts.Clear();
        }

        private void FitFilterCaptions()
        {
            var folder = folderFilters.GetControlFromPosition(0, 0);
            var query = folderFilters.GetControlFromPosition(2, 0);
            folderFilters.ColumnStyles[0].Width = Math.Max(75, TextRenderer.MeasureText(folder.Text, folder.Font).Width + 16);
            folderFilters.ColumnStyles[2].Width = Math.Max(83, TextRenderer.MeasureText(query.Text, query.Font).Width + 16);
            folderFilters.ColumnStyles[1].Width = Math.Max(155, TextRenderer.MeasureText(Ui.T("收件箱"), folderPicker.Font).Width + 64);
        }

        internal void RememberWindowBounds()
        {
            Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (bounds.Width < 100 || bounds.Height < 100) return;
            notebook.WindowX = bounds.Left;
            notebook.WindowY = bounds.Top;
            notebook.WindowWidth = bounds.Width;
            notebook.WindowHeight = bounds.Height;
        }

        private bool TryRestoreWindowBounds()
        {
            if (notebook.WindowWidth < 100 || notebook.WindowHeight < 100) return false;
            var saved = new Rectangle(notebook.WindowX, notebook.WindowY, notebook.WindowWidth, notebook.WindowHeight);
            Bounds = FitToWorkArea(saved, Screen.FromRectangle(saved).WorkingArea);
            return true;
        }

        internal static Rectangle FitToWorkArea(Rectangle saved, Rectangle area)
        {
            int width = Math.Min(saved.Width, area.Width);
            int height = Math.Min(saved.Height, area.Height);
            return new Rectangle(FloatingBall.Clamp(saved.Left, area.Left, area.Right - width),
                FloatingBall.Clamp(saved.Top, area.Top, area.Bottom - height), width, height);
        }

        internal bool ChangeBackdrop(string mode)
        {
            if (mode != "soft" && mode != "solid" && (mode != "mica" || !MicaSupported)) return false;
            if (mode == BackdropMode && !glassUnavailable) return true;
            string previous = notebook.Backdrop;
            bool previousGlass = notebook.ClearGlass;
            notebook.Backdrop = mode;
            notebook.ClearGlass = mode != "solid";
            if (!Save()) { notebook.Backdrop = previous; notebook.ClearGlass = previousGlass; return false; }
            glassUnavailable = false;
            micaUnavailable = false;
            var bounds = Bounds;
            ApplyGlassMode();
            Bounds = bounds;
            return true;
        }

        private void EditGlassStrength()
        {
            using (var dialog = new Form { Text = Ui.T("底色浓度"), Font = Font,
                StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
                AutoScaleMode = AutoScaleMode.None,
                MinimizeBox = false, MaximizeBox = false })
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(UiPixels(14)) };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var label = new Label { AutoSize = true, Text = Ui.T("底色越浓，后面的窗口越淡。") };
                int width = Math.Max(UiPixels(395), TextRenderer.MeasureText(label.Text, Font).Width + UiPixels(36));
                var slider = new TrackBar { Minimum = 60, Maximum = 96, TickFrequency = 6, LargeChange = 6,
                    Anchor = AnchorStyles.Left | AnchorStyles.Right, Value = Math.Max(60, Math.Min(96, notebook.BackgroundOpacity)),
                    AccessibleName = Ui.T("底色浓度") };
                var value = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
                Action update = delegate { value.Text = slider.Value + "%"; };
                slider.ValueChanged += delegate { update(); };
                update();
                var cancel = MakeButton(Ui.T("取消"), null);
                cancel.DialogResult = DialogResult.Cancel;
                var ok = MakeButton(Ui.T("保存"), null);
                ok.DialogResult = DialogResult.OK;
                var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
                actions.Controls.AddRange(new Control[] { cancel, ok });
                layout.Controls.Add(label, 0, 0);
                layout.SetColumnSpan(label, 2);
                layout.Controls.Add(slider, 0, 1);
                layout.SetColumnSpan(slider, 2);
                layout.Controls.Add(value, 0, 2);
                layout.Controls.Add(actions, 1, 2);
                dialog.Controls.Add(layout);
                dialog.ClientSize = new Size(width, UiPixels(125) + Font.Height * 2);
                dialog.MinimumSize = dialog.Size;
                dialog.AcceptButton = ok;
                dialog.CancelButton = cancel;
                dialog.ActiveControl = slider;
                theme.Apply(dialog);
                if (Motion.ShowDialog(dialog, this) != DialogResult.OK) return;
                int previous = notebook.BackgroundOpacity;
                notebook.BackgroundOpacity = slider.Value;
                if (!Save()) notebook.BackgroundOpacity = previous;
                SyncGlassBacking();
            }
        }

        private void ApplyGlassMode()
        {
            split.FinishDrag(false);
            FinishGlassResize(false);
            windowAnimation.Stop();
            fadingOut = false;
            Opacity = 1;
            FormBorderStyle = IsGlass ? FormBorderStyle.None : FormBorderStyle.Sizable;
            TransparencyKey = IsGlass ? ClearGlassPaint.Key : Color.Empty;
            if (IsMica) AllowTransparency = false;
            captionButtons.Visible = IsGlass;
            resizeGrip.Visible = IsGlass;
            if (!IsGlass) ResetTransparentContainers(this);
            ApplyTheme();
            foreach (ToolStripMenuItem choice in glassMenu.DropDownItems.OfType<ToolStripMenuItem>())
                choice.Checked = (choice.Tag as string) == BackdropMode;
            glassStrength.Enabled = IsGlass;
            Invalidate(true);
            QueueGlassRepaint();
        }

        private void QueueGlassRestore()
        {
            if (glassRestoreQueued || !PaintGlass || !Visible || !IsHandleCreated || Disposing || IsDisposed
                || WindowState == FormWindowState.Minimized) return;
            glassRestoreQueued = true;
            BeginInvoke((MethodInvoker)delegate {
                glassRestoreQueued = false;
                if (!PaintGlass || !Visible || !IsHandleCreated || Disposing || IsDisposed
                    || WindowState == FormWindowState.Minimized) return;
                SyncGlassBacking(true);
                QueueGlassRepaint();
            });
        }

        private void SyncGlassBacking(bool restack = false)
        {
            if (syncingBacking || notebook == null || theme == null) return;
            syncingBacking = true;
            try
            {
                bool minimized = WindowState == FormWindowState.Minimized;
                if (IsGlass && minimized) glassRestorePending = true;
                if ((minimized || !Visible) && glassBacking != null)
                {
                    // Release the layered surface while hidden and recreate it when the main window returns.
                    if (Owner == glassBacking) Owner = null;
                    glassBacking.Dispose();
                    glassBacking = null;
                }
                if (!IsGlass && glassBacking != null && Owner == glassBacking) Owner = null;
                if (closing || Disposing || IsDisposed || !IsGlass || !Visible || !IsHandleCreated || minimized)
                {
                    if (glassBacking != null && glassBacking.Visible) glassBacking.Hide();
                    return;
                }
                if (resizingSurfaces) return;

                if (glassBacking == null) glassBacking = new GlassBacking();
                if (glassBacking.TopMost != TopMost) glassBacking.TopMost = TopMost;
                Rectangle frame = Bounds;
                bool wasVisible = glassBacking.Visible;
                int opacity = Math.Max(60, Math.Min(96, notebook.BackgroundOpacity));
                if (!wasVisible || (restack && glassRestorePending) || glassFrame.Size != frame.Size
                    || glassTheme != theme || glassOpacity != opacity)
                {
                    if (!RenderGlassBacking(frame, opacity)) return;
                }
                // Win32 keeps an owned window above its owner when either window is activated.
                if (Owner != glassBacking) Owner = glassBacking;
                if (!wasVisible) glassBacking.Show();
                if (restack || !wasVisible || glassFrame.Location != frame.Location)
                {
                    uint flags = Native.NoSize | Native.NoActivate | Native.NoOwnerZOrder;
                    if (!restack && wasVisible) flags |= Native.NoZOrder;
                    if (Native.SetWindowPos(glassBacking.Handle, Handle, frame.X, frame.Y, 0, 0, flags))
                        glassFrame.Location = frame.Location;
                }
                if (restack) glassRestorePending = false;
                else if (glassRestorePending) QueueGlassRestore();
            }
            finally { syncingBacking = false; }
        }

        private bool RenderGlassBacking(Rectangle frame, int opacity)
        {
            if (frame.Width < 2 || frame.Height < 2) return false;
            if (glassBacking.Render(frame, delegate(Graphics graphics)
            {
                // Keep the rounded frame responsive around its edge.
                graphics.Clear(Color.FromArgb(1, 0, 0, 0));
                int alpha = (int)Math.Round(opacity * 2.55);
                BubblePaint.Draw(graphics, new Rectangle(Point.Empty, frame.Size), 22,
                    Color.FromArgb(alpha, theme.Background), Color.FromArgb(125, theme.Border));
            }))
            {
                glassFrame = frame;
                glassTheme = theme;
                glassOpacity = opacity;
                return true;
            }
            glassUnavailable = true;
            glassBacking.Hide();
            BeginInvoke((MethodInvoker)delegate {
                if (!IsDisposed && !closing && glassUnavailable) ApplyGlassMode();
            });
            return false;
        }

        private static void ResetTransparentContainers(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                if (child.BackColor.ToArgb() == ClearGlassPaint.Key.ToArgb()) child.BackColor = Color.Empty;
                ResetTransparentContainers(child);
            }
        }

        private static void ApplyBackdropContainers(Control control, Color background)
        {
            if (control is FolderPage) return;
            if (control is Form || control is Panel || control is SplitContainer || control is ListBox)
                control.BackColor = background;
            foreach (Control child in control.Controls) ApplyBackdropContainers(child, background);
        }

        private void ReleaseAppearance()
        {
            FinishGlassResize(false);
            resizeTimer.Dispose();
            Application.RemoveMessageFilter(this);
            if (glassBacking != null)
            {
                if (Owner == glassBacking) Owner = null;
                glassBacking.Dispose();
                glassBacking = null;
            }
        }
    }

    internal sealed class GlassBacking : Form
    {
        public GlassBacking()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x08080080; // Layered, no activation, tool window.
                return parameters;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapHeader
        {
            public int Size, Width, Height;
            public short Planes, Bits;
            public int Compression, ImageSize, XResolution, YResolution, Colors, ImportantColors;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Blend
        {
            public byte Operation, Flags, Opacity, Format;
        }

        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader info,
            uint usage, out IntPtr pixels, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(IntPtr window,
            IntPtr screen, ref Point destination, ref Size size, IntPtr source, ref Point origin, uint key, ref Blend blend, uint flags);

        public bool Render(Rectangle bounds, Action<Graphics> paint)
        {
            return RenderLayered(Handle, bounds, paint);
        }

        internal static bool RenderLayered(IntPtr window, Rectangle bounds, Action<Graphics> paint)
        {
            var dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
            var header = new BitmapHeader { Size = Marshal.SizeOf(typeof(BitmapHeader)), Width = bounds.Width,
                Height = -bounds.Height, Planes = 1, Bits = 32 };
            IntPtr bits;
            var dib = CreateDIBSection(dc, ref header, 0, out bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) { DeleteDC(dc); return false; }
            IntPtr old = IntPtr.Zero;
            try
            {
                var size = bounds.Size;
                var location = bounds.Location;
                using (var bitmap = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits))
                using (var graphics = Graphics.FromImage(bitmap))
                    paint(graphics);
                old = SelectObject(dc, dib);
                if (old == IntPtr.Zero || old == new IntPtr(-1)) return false;
                var origin = Point.Empty;
                var blend = new Blend { Opacity = 255, Format = 1 };
                return UpdateLayeredWindow(window, IntPtr.Zero, ref location, ref size, dc, ref origin, 0, ref blend, 2);
            }
            finally
            {
                if (old != IntPtr.Zero && old != new IntPtr(-1)) SelectObject(dc, old);
                DeleteObject(dib);
                DeleteDC(dc);
            }
        }
    }
}
