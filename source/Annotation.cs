using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PocketNotes
{
    internal enum AnnotationTool { Arrow, Rectangle, Ellipse, Pen, Highlight, Mosaic, Number, Text, Select, Redact, MosaicBrush }

    internal sealed partial class AnnotationDialog : Form
    {
        private readonly Bitmap original;
        private Bitmap edited;
        private readonly Canvas canvas;
        private readonly Appearance theme;
        private readonly List<Swatch> swatches = new List<Swatch>();
        private readonly ToolTip colorTips = new ToolTip();
        private readonly Panel highlightOptions;
        private readonly HighlightSlider strength;
        private readonly List<Mark> marks = new List<Mark>();
        private readonly Button undo;
        private readonly Button redo;
        private readonly TextBox remark = new TextBox();
        private int nextNumber = 1;
        private Color ink = Color.FromArgb(240, 49, 73);
        private Color highlight = Color.FromArgb(255, 225, 0);
        internal bool Modified { get; private set; }
        internal bool KeepOriginal { get; private set; }
        internal Bitmap Result { get { return edited; } }
        internal string Remark { get { return remark.Text; } }

        internal AnnotationDialog(Bitmap original, Font font, Appearance theme, bool existing = false)
        {
            this.original = original;
            this.theme = theme;
            edited = new Bitmap(original);
            Font = font;
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = Ui.T("标注截图");
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(850, 600);
            MinimumSize = new Size(650, 435);
            ShowInTaskbar = false;
            TopMost = true;

            var layout = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var tools = new BufferedFlowPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
            var colors = new BufferedFlowPanel { Dock = DockStyle.Fill, AutoSize = true,
                Padding = new Padding(0, 2, 0, 2), Margin = new Padding(0, 7, 0, 8) };
            var palette = OptionGroup();
            palette.Controls.Add(RowLabel("颜色"));
            AddSwatch(palette, "红色", ink);
            AddSwatch(palette, "橙色", Color.FromArgb(255, 121, 0));
            AddSwatch(palette, "黄色", highlight);
            AddSwatch(palette, "绿色", Color.FromArgb(45, 222, 64));
            AddSwatch(palette, "青色", Color.FromArgb(0, 213, 241));
            AddSwatch(palette, "紫色", Color.FromArgb(165, 59, 248));
            AddSwatch(palette, "白色", Color.White);
            AddSwatch(palette, "黑色", Color.Black);
            colors.Controls.Add(palette);
            highlightOptions = OptionGroup();
            var level = RowLabel("42%");
            level.AutoSize = false;
            level.Size = new Size(TextRenderer.MeasureText("100%", Font).Width, 30);
            level.TextAlign = ContentAlignment.MiddleRight;
            level.Margin = Padding.Empty;
            strength = new HighlightSlider(theme);
            strength.ValueChanged += delegate { level.Text = strength.Value + "%"; };
            highlightOptions.Controls.AddRange(new Control[] { RowLabel("高亮亮度"), strength, level });
            colors.Controls.Add(highlightOptions);
            var buttons = new Dictionary<AnnotationTool, BubbleButton>();
            canvas = new Canvas(this) { Dock = DockStyle.Fill, Cursor = Cursors.Cross, BackColor = theme.Canvas };
            var labels = new[] { "箭头", "矩形框", "圆形", "自由画笔", "高亮", "框选马赛克", "涂抹马赛克", "序号", "文字批注", "选择标注" };
            var toolsInOrder = new[] { AnnotationTool.Arrow, AnnotationTool.Rectangle, AnnotationTool.Ellipse,
                AnnotationTool.Pen, AnnotationTool.Highlight, AnnotationTool.Mosaic, AnnotationTool.MosaicBrush,
                AnnotationTool.Number, AnnotationTool.Text, AnnotationTool.Select };
            for (int i = 0; i < toolsInOrder.Length; i++)
            {
                var selected = toolsInOrder[i];
                var button = ButtonFor(labels[i], delegate {
                    canvas.FinishText(true);
                    canvas.Tool = selected;
                    SelectMark(-1);
                    canvas.Cursor = selected == AnnotationTool.Select ? Cursors.Default : Cursors.Cross;
                    foreach (var entry in buttons) entry.Value.Enabled = entry.Key != selected;
                    SyncOptions();
                });
                button.Enabled = selected != canvas.Tool;
                if (selected == AnnotationTool.Mosaic)
                    colorTips.SetToolTip(button, Ui.T("按住左键拖出矩形，松开后盖住整块。"));
                if (selected == AnnotationTool.MosaicBrush)
                    colorTips.SetToolTip(button, Ui.T("按住左键自由涂抹，也可以单击盖住一小块。"));
                buttons.Add(selected, button);
                tools.Controls.Add(button);
            }
            undo = ButtonFor("撤销", delegate { UndoMark(); });
            colorTips.SetToolTip(undo, Ui.T("撤销上一笔 Ctrl+Z"));
            undo.Enabled = false;
            tools.Controls.Add(undo);
            redo = ButtonFor("重做", delegate { RedoMark(); });
            redo.Enabled = false;
            tools.Controls.Add(redo);
            tools.Controls.Add(ButtonFor("清除标注", delegate { canvas.FinishText(false); ClearMarks(); }));
            var redact = ButtonFor("自动脱敏", null);
            redact.Click += async delegate {
                canvas.FinishText(true);
                redactionRunning = true;
                layout.Enabled = false;
                try
                {
                    Rectangle[] areas;
                    int unresolved = 0;
                    using (var snapshot = new Bitmap(edited))
                        areas = await Task.Run(() => CaptureRedaction.Find(MainWindow.ReadCaptureText(snapshot), snapshot.Size, out unresolved));
                    if (IsDisposed || DialogResult != DialogResult.None) return;
                    if (areas.Length != 0 && !AddRedactions(areas)) return;
                    if (unresolved != 0)
                    {
                        MessageBox.Show(this, Ui.Format("OCR 发现 {0} 处可能敏感的文字，但无法完整定位。请手动遮盖后再保存。",
                            "OCR found {0} possibly sensitive entries without complete positions. Cover them manually before saving.", unresolved),
                            Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    else if (areas.Length == 0)
                        MessageBox.Show(this, Ui.T("没有找到可遮盖的手机号或邮箱。"), Text);
                }
                catch (Exception error) { if (!IsDisposed) ShowEditError(error); }
                finally
                {
                    redactionRunning = false;
                    if (!IsDisposed) layout.Enabled = true;
                }
            };
            tools.Controls.Add(redact);
            var actions = new BufferedFlowPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            var cancel = ButtonFor("取消", null);
            cancel.DialogResult = DialogResult.Cancel;
            actions.Controls.Add(cancel);
            actions.Controls.Add(ButtonFor("另存标注副本", delegate { SaveMarks(true); }));
            actions.Controls.Add(ButtonFor(existing ? "保存修改" : "存入随手夹", delegate { SaveMarks(false); }));
            if (!existing)
            {
                var copy = ButtonFor("复制到剪贴板", delegate {
                    if (redactionRunning) return;
                    canvas.FinishText(true);
                    CopyOnly = true;
                    DialogResult = DialogResult.OK;
                });
                actions.Controls.Add(copy);
            }
            layout.Controls.Add(tools, 0, 0);
            layout.Controls.Add(colors, 0, 1);
            layout.Controls.Add(canvas, 0, 2);
            if (!existing)
            {
                string label = Ui.T("截图备注（可留空）");
                remark.AccessibleName = label;
                remark.Multiline = true;
                remark.ScrollBars = ScrollBars.Vertical;
                var remarkRow = new BufferedLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
                remarkRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                remarkRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                remarkRow.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 9, 6, 0) }, 0, 0);
                remarkRow.Controls.Add(new RoundedField(remark) { Height = 42, Margin = new Padding(0, 2, 0, 2) }, 1, 0);
                layout.Controls.Add(remarkRow, 0, 3);
            }
            layout.Controls.Add(actions, 0, 4);
            Controls.Add(layout);
            CancelButton = cancel;
            theme.Apply(this);
            SyncOptions();
        }

        private sealed class Mark
        {
            internal AnnotationTool Tool;
            internal Point[] Path;
            internal Color Color;
            internal int Strength;
            internal int BrushWidth;
            internal int Number;
            internal string Text;

            internal Mark Clone() { return (Mark)MemberwiseClone(); }

            internal void Render(Bitmap bitmap)
            {
                if (Tool == AnnotationTool.Number || Tool == AnnotationTool.Text)
                    DrawLabel(bitmap, Path[0], Color, Number, Text);
                else if (Tool == AnnotationTool.MosaicBrush)
                {
                    using (var graphics = Graphics.FromImage(bitmap))
                        DrawMosaic(graphics, Tool, Path, BrushWidth, bitmap.Size);
                }
                else Apply(bitmap, Tool, Path, Color, Strength);
            }
        }

        private void CommitMark(AnnotationTool tool, Point[] path, string text = null, int brushWidth = 0)
        {
            var mark = new Mark { Tool = tool, Path = path, Color = ToolColor, Strength = strength.Value, BrushWidth = brushWidth,
                Number = tool == AnnotationTool.Number ? nextNumber : 0, Text = text };
            try
            {
                mark.Render(edited);
                marks.Add(mark);
                if (mark.Number != 0) nextNumber++;
                KeepChange(new MarkChange(marks.Count - 1, new Mark[0], new[] { mark }));
                canvas.Invalidate();
            }
            catch (Exception error) { ShowEditError(error); }
        }

        private bool redactionRunning;
        internal bool CopyOnly { get; private set; }

        private void SaveMarks(bool keep)
        {
            if (redactionRunning) return;
            canvas.FinishText(true);
            if (!keep && LayerLoadWarning != null)
            {
                MessageBox.Show(this, LayerLoadWarning, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (Modified && marks.Count != 0 && !CanSaveLayers &&
                MessageBox.Show(this, Ui.T(keep
                    ? "马赛克或脱敏会将副本中的全部标注合并到图片。另存副本也会保留未脱敏的原图。继续保存吗？"
                    : "马赛克或脱敏会将全部标注合并到图片，保存后无法再单独编辑这些标注。继续保存吗？"), Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            KeepOriginal = keep && Modified;
            CopyOnly = false;
            DialogResult = DialogResult.OK;
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (redactionRunning) return base.ProcessCmdKey(ref message, keyData);
            if (!remark.Focused && !canvas.EditingText)
            {
                if (keyData == (Keys.Control | Keys.Y) || keyData == (Keys.Control | Keys.Shift | Keys.Z))
                { RedoMark(); return true; }
                if (keyData == Keys.Delete && SelectedMark != null)
                { ChangeSelected(null); return true; }
            }
            if (keyData == (Keys.Control | Keys.Z) && !remark.Focused && !canvas.EditingText)
            {
                UndoMark();
                return true;
            }
            return base.ProcessCmdKey(ref message, keyData);
        }

        private Panel OptionGroup()
        {
            return new BufferedFlowPanel { AutoSize = true, WrapContents = false, BackColor = theme.Surface,
                Padding = new Padding(10, 3, 10, 3), Margin = new Padding(0, 0, 8, 0) };
        }

        private Label RowLabel(string text)
        {
            string label = Ui.T(text);
            return new Label { Text = label, TextAlign = ContentAlignment.MiddleLeft,
                Size = new Size(TextRenderer.MeasureText(label, Font).Width, 30), Margin = new Padding(0, 0, 6, 0) };
        }

        private void AddSwatch(Control row, string name, Color color)
        {
            var swatch = new Swatch(Ui.T(name), color, theme);
            swatch.Click += delegate {
                if (canvas.Tool == AnnotationTool.Select)
                {
                    var mark = SelectedMark;
                    if (mark == null || IsDestructiveTool(mark.Tool)
                        || mark.Color.ToArgb() == color.ToArgb()) return;
                    var replacement = mark.Clone();
                    replacement.Color = color;
                    ChangeSelected(replacement);
                }
                else if (canvas.Tool == AnnotationTool.Highlight) highlight = color;
                else ink = color;
                SyncOptions();
            };
            swatches.Add(swatch);
            colorTips.SetToolTip(swatch, swatch.AccessibleName);
            row.Controls.Add(swatch);
        }

        private void SyncOptions()
        {
            highlightOptions.Visible = canvas.Tool == AnnotationTool.Highlight;
            Color selected = ToolColor;
            foreach (var swatch in swatches)
            {
                swatch.Enabled = canvas.Tool == AnnotationTool.Select
                    ? SelectedMark != null && !IsDestructiveTool(SelectedMark.Tool)
                    : !IsDestructiveTool(canvas.Tool);
                swatch.Checked = swatch.Color.ToArgb() == selected.ToArgb();
            }
        }

        private Color ToolColor
        {
            get { return canvas.Tool == AnnotationTool.Select && SelectedMark != null ? SelectedMark.Color
                : canvas.Tool == AnnotationTool.Highlight ? highlight : ink; }
        }

        private sealed class Swatch : RadioButton
        {
            private readonly Appearance theme;
            internal Color Color { get; private set; }

            internal Swatch(string name, Color color, Appearance theme)
            {
                this.theme = theme;
                Color = color;
                AccessibleName = name;
                AccessibleRole = AccessibleRole.RadioButton;
                AutoCheck = false;
                Size = new Size(30, 30);
                Margin = new Padding(0, 0, 2, 0);
                BackColor = theme.Surface;
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
                CheckedChanged += delegate { Invalidate(); };
                MouseEnter += delegate { Invalidate(); };
                MouseLeave += delegate { Invalidate(); };
                GotFocus += delegate { Invalidate(); };
                LostFocus += delegate { Invalidate(); };
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                using (var background = new SolidBrush(BackColor))
                    e.Graphics.FillRectangle(background, ClientRectangle);
                float scale = Math.Min(Width, Height) / 30f;
                e.Graphics.TranslateTransform(Width / 2f, Height / 2f);
                e.Graphics.ScaleTransform(scale, scale);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                bool focused = Focused && ShowFocusCues;
                bool hovered = Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));
                if (Enabled && (Checked || focused || hovered))
                {
                    using (var ring = new Pen(Checked || focused ? theme.Focus : theme.Border, Checked ? 2 : 1))
                        e.Graphics.DrawEllipse(ring, -13, -13, 26, 26);
                }
                var fill = Enabled ? Color : PocketNotes.Appearance.Mix(Color, theme.Surface, .7);
                using (var brush = new SolidBrush(fill)) e.Graphics.FillEllipse(brush, -9, -9, 18, 18);
                using (var border = new Pen(PocketNotes.Appearance.Mix(fill, theme.Ink, .28), 1))
                    e.Graphics.DrawEllipse(border, -9, -9, 18, 18);
                if (Enabled && Checked)
                    IconGlyph.Draw(e.Graphics, Glyph.Confirm, new Rectangle(-7, -7, 14, 14), PocketNotes.Appearance.ContrastInk(fill));
            }
        }

        private sealed class HighlightSlider : Control
        {
            private const int Minimum = 10, Maximum = 85;
            private readonly Appearance theme;
            internal event EventHandler ValueChanged;
            internal int Value { get; private set; }

            internal HighlightSlider(Appearance theme)
            {
                this.theme = theme;
                Value = 42;
                AccessibleName = Ui.T("高亮亮度");
                AccessibleRole = AccessibleRole.Slider;
                AccessibleDescription = Value + "%";
                BackColor = theme.Surface;
                Cursor = Cursors.Hand;
                Size = new Size(108, 30);
                Margin = new Padding(2, 0, 4, 0);
                TabStop = true;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            private int Inset { get { return Math.Max(5, Height / 4); } }
            private int TrackWidth { get { return Math.Max(1, Width - Inset * 2); } }

            private void SetValue(int value)
            {
                value = Math.Max(Minimum, Math.Min(Maximum, value));
                if (value == Value) return;
                Value = value;
                AccessibleDescription = Value + "%";
                AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }

            private void MoveThumb(int x)
            {
                SetValue(Minimum + (int)Math.Round((x - Inset) * (Maximum - Minimum) / (double)TrackWidth));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var graphics = e.Graphics;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float center = Height / 2f;
                float thumb = Inset + TrackWidth * (Value - Minimum) / (float)(Maximum - Minimum);
                float scale = Height / 30f;
                using (var track = new Pen(theme.Border, 4 * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    graphics.DrawLine(track, Inset, center, Inset + TrackWidth, center);
                using (var progress = new Pen(theme.Accent, 4 * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    graphics.DrawLine(progress, Inset, center, thumb, center);
                float radius = 6 * scale;
                if (Focused && ShowFocusCues)
                {
                    using (var focus = new Pen(theme.Focus, scale))
                        graphics.DrawEllipse(focus, thumb - radius - 2, center - radius - 2, radius * 2 + 4, radius * 2 + 4);
                }
                using (var fill = new SolidBrush(theme.Accent))
                    graphics.FillEllipse(fill, thumb - radius, center - radius, radius * 2, radius * 2);
                using (var edge = new Pen(Appearance.Mix(theme.Accent, theme.Ink, .35), scale))
                    graphics.DrawEllipse(edge, thumb - radius, center - radius, radius * 2, radius * 2);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                Focus();
                Capture = true;
                MoveThumb(e.X);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (Capture && (e.Button & MouseButtons.Left) != 0) MoveThumb(e.X);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && Capture)
                {
                    MoveThumb(e.X);
                    Capture = false;
                }
                base.OnMouseUp(e);
            }

            protected override bool ProcessCmdKey(ref Message message, Keys keyData)
            {
                switch (keyData)
                {
                    case Keys.Left:
                    case Keys.Down: SetValue(Value - 1); return true;
                    case Keys.Right:
                    case Keys.Up: SetValue(Value + 1); return true;
                    case Keys.PageDown: SetValue(Value - 10); return true;
                    case Keys.PageUp: SetValue(Value + 10); return true;
                    case Keys.Home: SetValue(Minimum); return true;
                    case Keys.End: SetValue(Maximum); return true;
                    default: return base.ProcessCmdKey(ref message, keyData);
                }
            }

            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        }

        private BubbleButton ButtonFor(string text, Action action)
        {
            var button = new BubbleButton(Ui.T(text));
            button.ApplyTheme(theme);
            if (action != null) button.Click += delegate { action(); };
            return button;
        }

        private void ShowEditError(Exception error)
        {
            FeatureLog.Write("annotation", error.Message);
            MessageBox.Show(this, Ui.T("无法应用标注。") + "\n" + error.Message, Text);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                colorTips.Dispose();
                if (layerOriginal != null) layerOriginal.Dispose();
                if (edited != null) edited.Dispose();
            }
            base.Dispose(disposing);
        }

        private static Rectangle Area(Point start, Point end)
        {
            return Rectangle.FromLTRB(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
                Math.Max(start.X, end.X) + 1, Math.Max(start.Y, end.Y) + 1);
        }

        internal static void Apply(Bitmap bitmap, AnnotationTool tool, Point[] path, Color color, int strength)
        {
            if (tool == AnnotationTool.Redact)
            {
                using (var canvas = Graphics.FromImage(bitmap))
                    canvas.FillRectangle(Brushes.Black, Area(path[0], path[path.Length - 1]));
                return;
            }
            if (tool == AnnotationTool.Mosaic)
            {
                using (var graphics = Graphics.FromImage(bitmap))
                    DrawMosaic(graphics, tool, path, strength, bitmap.Size);
                return;
            }
            using (var graphics = Graphics.FromImage(bitmap))
                DrawMark(graphics, tool, path, color, strength, StrokeWidth(bitmap.Size));
        }

        private static bool IsDestructiveTool(AnnotationTool tool)
        {
            return tool == AnnotationTool.Mosaic || tool == AnnotationTool.MosaicBrush || tool == AnnotationTool.Redact;
        }

        private static void DrawMosaic(Graphics graphics, AnnotationTool tool, Point[] path, int width, Size size)
        {
            // Use an opaque pattern independent of the image so no source color survives inside the mask.
            int cell = Math.Max(4, Math.Min(24, Math.Max(size.Width, size.Height) / 120));
            var tones = new[] { Color.FromArgb(35, 39, 46), Color.FromArgb(65, 70, 79),
                Color.FromArgb(96, 103, 114), Color.FromArgb(126, 135, 147) };
            int[] tiles = { 0, 2, 1, 3, 1, 3, 0, 2, 3, 1, 2, 0, 2, 0, 3, 1 };
            using (var tile = new Bitmap(cell * 4, cell * 4))
            {
                using (var pattern = Graphics.FromImage(tile))
                {
                    pattern.Clear(tones[0]);
                    for (int i = 0; i < tiles.Length; i++)
                    {
                        using (var fill = new SolidBrush(tones[tiles[i]]))
                            pattern.FillRectangle(fill, i % 4 * cell, i / 4 * cell, cell, cell);
                    }
                }
                using (var brush = new TextureBrush(tile, WrapMode.Tile))
                {
                    graphics.SmoothingMode = SmoothingMode.None;
                    graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    if (tool == AnnotationTool.Mosaic)
                        graphics.FillRectangle(brush, Area(path[0], path[path.Length - 1]));
                    else if (path.Length == 1)
                        graphics.FillEllipse(brush, path[0].X - width / 2f, path[0].Y - width / 2f, width, width);
                    else
                    {
                        using (var pen = new Pen(brush, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            graphics.DrawLines(pen, path);
                    }
                }
            }
        }

        private static int StrokeWidth(Size size)
        {
            return Math.Max(3, Math.Min(15, Math.Max(size.Width, size.Height) / 250));
        }

        private static int LabelSize(Size size)
        {
            return Math.Max(14, Math.Min(64, Math.Max(size.Width, size.Height) / 65));
        }

        private static void DrawLabel(Bitmap bitmap, Point point, Color color, int number, string text)
        {
            int size = LabelSize(bitmap.Size);
            using (var graphics = Graphics.FromImage(bitmap))
            using (var font = new Font("Microsoft YaHei UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fill = new SolidBrush(color))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                if (number == 0)
                {
                    using (var outline = new GraphicsPath())
                    using (var contrast = new Pen(Appearance.ContrastInk(color), Math.Max(2, size / 6f)) { LineJoin = LineJoin.Round })
                    {
                        outline.AddString(text, font.FontFamily, (int)font.Style, size, PointF.Empty, StringFormat.GenericTypographic);
                        var inkBounds = outline.GetBounds();
                        float x = Math.Max(0, Math.Min(point.X, bitmap.Width - inkBounds.Width - 2)) - inkBounds.Left;
                        float y = Math.Max(0, Math.Min(point.Y, bitmap.Height - inkBounds.Height - 2)) - inkBounds.Top;
                        using (var offset = new Matrix())
                        {
                            offset.Translate(x, y);
                            outline.Transform(offset);
                        }
                        graphics.DrawPath(contrast, outline);
                        graphics.FillPath(fill, outline);
                    }
                    return;
                }
                var glyph = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var measured = graphics.MeasureString(glyph, font);
                float diameter = Math.Min(Math.Min(bitmap.Width, bitmap.Height), Math.Max(size * 1.65f, measured.Width + 5));
                var bounds = new RectangleF(Math.Max(0, Math.Min(bitmap.Width - diameter, point.X - diameter / 2)),
                    Math.Max(0, Math.Min(bitmap.Height - diameter, point.Y - diameter / 2)), diameter, diameter);
                graphics.FillEllipse(fill, bounds);
                using (var ink = new SolidBrush(Appearance.ContrastInk(color)))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    graphics.DrawString(glyph, font, ink, bounds, format);
            }
        }

        private static void DrawMark(Graphics graphics, AnnotationTool tool, Point[] path, Color color, int strength, int stroke)
        {
            var start = path[0];
            var end = path[path.Length - 1];
            var area = Area(start, end);
            if (tool == AnnotationTool.Highlight)
            {
                int alpha = (int)Math.Round(strength * 255 / 100.0);
                using (var brush = new SolidBrush(Color.FromArgb(alpha, color)))
                    graphics.FillRectangle(brush, area);
                return;
            }

            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (tool == AnnotationTool.Pen && path.Length == 1)
            {
                using (var brush = new SolidBrush(color))
                    graphics.FillEllipse(brush, start.X - stroke / 2f, start.Y - stroke / 2f, stroke, stroke);
                return;
            }
            using (var pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                if (tool == AnnotationTool.Arrow)
                {
                    using (var cap = new AdjustableArrowCap(4, 5, true))
                    {
                        pen.CustomEndCap = cap;
                        graphics.DrawLine(pen, start, end);
                    }
                }
                else if (tool == AnnotationTool.Rectangle) graphics.DrawRectangle(pen, area.X, area.Y, area.Width - 1, area.Height - 1);
                else if (tool == AnnotationTool.Ellipse) graphics.DrawEllipse(pen, area);
                else if (tool == AnnotationTool.Pen) graphics.DrawLines(pen, path);
            }
        }

        private sealed class Canvas : Panel
        {
            private readonly AnnotationDialog dialog;
            private readonly List<Point> path = new List<Point>();
            private bool dragging;
            private bool movingMark;
            private int mosaicBrushWidth;
            private Point markStart, markOffset;
            internal AnnotationTool Tool;
            private TextBox textInput;
            private Point textPoint;
            internal bool EditingText { get { return textInput != null && textInput.Focused; } }

            internal Canvas(AnnotationDialog dialog)
            {
                this.dialog = dialog;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            private Rectangle Display
            {
                get
                {
                    var image = dialog.edited;
                    double ratio = Math.Min((double)Width / image.Width, (double)Height / image.Height);
                    var size = new Size(Math.Max(1, (int)(image.Width * ratio)), Math.Max(1, (int)(image.Height * ratio)));
                    return new Rectangle((Width - size.Width) / 2, (Height - size.Height) / 2, size.Width, size.Height);
                }
            }

            private Point ImagePoint(Point p)
            {
                var bounds = Display;
                var image = dialog.edited;
                return new Point(FloatingBall.Clamp((int)((p.X - bounds.X) * (double)image.Width / bounds.Width), 0, image.Width - 1),
                    FloatingBall.Clamp((int)((p.Y - bounds.Y) * (double)image.Height / bounds.Height), 0, image.Height - 1));
            }

            private bool AddPoint(Point point)
            {
                var next = ImagePoint(point);
                if (next == path[path.Count - 1]) return false;
                if (path.Count == 1 || Tool == AnnotationTool.Pen || Tool == AnnotationTool.MosaicBrush)
                    path.Add(next);
                else path[1] = next;
                return true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var bounds = Display;
                e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                e.Graphics.DrawImage(dialog.edited, bounds);
                if (Tool == AnnotationTool.Select && dialog.SelectedMark != null)
                {
                    var mark = dialog.MarkBounds(dialog.SelectedMark);
                    mark.Offset(markOffset);
                    float x = bounds.Width / (float)dialog.edited.Width;
                    float y = bounds.Height / (float)dialog.edited.Height;
                    var box = Rectangle.Round(new RectangleF(bounds.Left + mark.Left * x, bounds.Top + mark.Top * y,
                        mark.Width * x, mark.Height * y));
                    box.Inflate(4, 4);
                    using (var contrast = new Pen(Color.White, 3)) e.Graphics.DrawRectangle(contrast, box);
                    using (var line = new Pen(dialog.theme.Focus, 2) { DashStyle = DashStyle.Dash }) e.Graphics.DrawRectangle(line, box);
                }
                if (!dragging || (path.Count < 2 && Tool != AnnotationTool.Pen && Tool != AnnotationTool.MosaicBrush)) return;
                var state = e.Graphics.Save();
                try
                {
                    e.Graphics.SetClip(bounds, CombineMode.Intersect);
                    e.Graphics.TranslateTransform(bounds.X, bounds.Y);
                    e.Graphics.ScaleTransform(bounds.Width / (float)dialog.edited.Width, bounds.Height / (float)dialog.edited.Height);
                    if (Tool == AnnotationTool.Mosaic || Tool == AnnotationTool.MosaicBrush)
                        DrawMosaic(e.Graphics, Tool, path.ToArray(), mosaicBrushWidth, dialog.edited.Size);
                    else DrawMark(e.Graphics, Tool, path.ToArray(), dialog.ToolColor, dialog.strength.Value, StrokeWidth(dialog.edited.Size));
                }
                finally { e.Graphics.Restore(state); }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left || !Display.Contains(e.Location)) return;
                if (Tool == AnnotationTool.Select)
                {
                    markStart = ImagePoint(e.Location);
                    int tolerance = Math.Max(3, (int)Math.Ceiling(6.0 * dialog.edited.Width / Display.Width));
                    dialog.SelectMark(dialog.FindMark(markStart, tolerance));
                    markOffset = Point.Empty;
                    if (dialog.SelectedMark != null) movingMark = Capture = true;
                    return;
                }
                if (Tool == AnnotationTool.Number)
                {
                    dialog.CommitMark(Tool, new[] { ImagePoint(e.Location) });
                    return;
                }
                if (Tool == AnnotationTool.Text)
                {
                    BeginText(e.Location);
                    return;
                }
                path.Clear();
                path.Add(ImagePoint(e.Location));
                if (Tool == AnnotationTool.MosaicBrush)
                    mosaicBrushWidth = Math.Max(1, (int)Math.Ceiling(26.0 * dialog.edited.Width / Display.Width));
                dragging = Capture = true;
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (movingMark)
                {
                    var point = ImagePoint(e.Location);
                    markOffset = dialog.ConstrainedMove(new Point(point.X - markStart.X, point.Y - markStart.Y));
                    Invalidate();
                    return;
                }
                if (!dragging) return;
                if (AddPoint(e.Location)) Invalidate();
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (movingMark && e.Button == MouseButtons.Left)
                {
                    var point = ImagePoint(e.Location);
                    var delta = dialog.ConstrainedMove(new Point(point.X - markStart.X, point.Y - markStart.Y));
                    movingMark = false;
                    markOffset = Point.Empty;
                    Capture = false;
                    dialog.MoveSelectedMark(delta);
                    Invalidate();
                    return;
                }
                if (!dragging || e.Button != MouseButtons.Left) return;
                AddPoint(e.Location);
                dragging = false;
                Capture = false;
                if (Tool == AnnotationTool.MosaicBrush)
                    dialog.CommitMark(Tool, path.ToArray(), brushWidth: mosaicBrushWidth);
                else if (Tool == AnnotationTool.Pen || (path.Count > 1 && path[0] != path[1]))
                {
                    dialog.CommitMark(Tool, path.ToArray());
                }
                path.Clear();
                Invalidate();
            }

            private void BeginText(Point location)
            {
                FinishText(true);
                textPoint = ImagePoint(location);
                var bounds = Display;
                int width = Math.Max(1, Math.Min(260, bounds.Width));
                float scale = bounds.Height / (float)dialog.edited.Height;
                var font = new Font("Microsoft YaHei UI", Math.Max(1f, LabelSize(dialog.edited.Size) * scale),
                    FontStyle.Bold, GraphicsUnit.Pixel);
                textInput = new TextBox { Width = width, MaxLength = 160, BackColor = Appearance.ContrastInk(dialog.ToolColor),
                    ForeColor = dialog.ToolColor, Font = font, AccessibleName = Ui.T("文字批注") };
                // Keep light or white marks legible in the temporary editor too.
                textInput.Disposed += delegate { font.Dispose(); };
                textInput.Location = new Point(Math.Min(location.X, bounds.Right - width),
                    Math.Max(bounds.Top, Math.Min(location.Y, bounds.Bottom - textInput.PreferredHeight)));
                textInput.KeyDown += delegate(object sender, KeyEventArgs e) {
                    if (e.KeyCode != Keys.Enter && e.KeyCode != Keys.Escape) return;
                    e.SuppressKeyPress = true;
                    FinishText(e.KeyCode == Keys.Enter);
                };
                textInput.LostFocus += delegate { FinishText(true); };
                Controls.Add(textInput);
                textInput.Focus();
            }

            internal void FinishText(bool commit)
            {
                var entry = textInput;
                if (entry == null) return;
                textInput = null;
                string text = entry.Text.Trim();
                Controls.Remove(entry);
                entry.Dispose();
                if (commit && text.Length != 0) dialog.CommitMark(AnnotationTool.Text, new[] { textPoint }, text);
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                if (!Capture && movingMark) { movingMark = false; markOffset = Point.Empty; Invalidate(); }
                if (!Capture && dragging) { dragging = false; path.Clear(); Invalidate(); }
            }
        }
    }
}
