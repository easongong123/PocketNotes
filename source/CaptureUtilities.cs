using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private Note EarlierVersion(Note note)
        {
            if (note.CaptureWidth <= 0 || note.CaptureHeight <= 0) return null;
            return notebook.Notes.Where(item => item.Kind == "图片" && item.Id != note.Id && item.Created < note.Created
                && item.FolderId == note.FolderId && item.CaptureX == note.CaptureX && item.CaptureY == note.CaptureY
                && item.CaptureWidth == note.CaptureWidth && item.CaptureHeight == note.CaptureHeight
                && String.Equals(item.SourceApplication, note.SourceApplication, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.Created).FirstOrDefault();
        }

        private void CompareSelection()
        {
            var selected = list.SelectedItems.Cast<Note>().Where(note => note.Kind == "图片").OrderBy(note => note.Created).ToArray();
            if (selected.Length != 2) { Feedback(Ui.T("按住 Ctrl 选中两张截图再对比。")); return; }
            CompareImages(selected[0], selected[1]);
        }

        private void CompareImages(Note older, Note newer)
        {
            try
            {
                using (var left = storage.LoadImage(older))
                using (var right = storage.LoadImage(newer))
                using (var dialog = new CaptureComparison(left, right, older, newer, Font, theme))
                    dialog.ShowDialog(this);
            }
            catch (Exception error) { ReportFeatureError("compare", Ui.T("无法对比图片。"), error); }
        }

        private void ConfigureWatermark()
        {
            using (var dialog = new Editor(Font, theme, Ui.T("截图水印…"), Ui.T("水印文字，留空关闭"), notebook.CaptureWatermark ?? "", false, true))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string previous = notebook.CaptureWatermark;
                notebook.CaptureWatermark = dialog.Value.Trim();
                if (!Save()) notebook.CaptureWatermark = previous;
            }
        }

        internal static void ApplyCaptureWatermark(Bitmap bitmap, string text)
        {
            if (String.IsNullOrWhiteSpace(text) || bitmap.Width < 26 || bitmap.Height < 24) return;
            using (var canvas = Graphics.FromImage(bitmap))
            using (var font = new Font("Microsoft YaHei UI", Math.Max(9, Math.Min(54, bitmap.Width / 46)), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var format = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter })
            using (var background = new SolidBrush(Color.FromArgb(163, 18, 23, 32)))
            {
                int margin = Math.Max(4, bitmap.Width / 100);
                var measure = canvas.MeasureString(text, font);
                var width = Math.Min(bitmap.Width - 2 * margin, measure.Width + font.Size * .9f);
                var height = Math.Min(bitmap.Height - 2 * margin, measure.Height + font.Size * .6f);
                if (width <= 10 || height <= 4) return;
                var bounds = new RectangleF(bitmap.Width - width - margin, bitmap.Height - height - margin, width, height);
                canvas.FillRectangle(background, bounds);
                bounds.Inflate(-font.Size * .35f, -font.Size * .18f);
                if (bounds.Width > 0 && bounds.Height > 0) canvas.DrawString(text, font, Brushes.White, bounds, format);
            }
        }

        private void SaveCapturedColors(System.Collections.Generic.IList<string> colors)
        {
            if (colors.Count == 0) return;
            var previous = notebook.CaptureColors;
            notebook.CaptureColors = (previous ?? new System.Collections.Generic.List<string>()).Concat(colors)
                .Reverse().Distinct(StringComparer.OrdinalIgnoreCase).Take(64).Reverse().ToList();
            if (!Save(true)) notebook.CaptureColors = previous;
        }

        private void OpenColorCollection()
        {
            using (var dialog = new IntegrationForm(Ui.T("取色收藏"), Font, theme, 470, 335))
            {
                var colors = new ListBox { Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 29 };
                colors.DrawItem += delegate(object sender, DrawItemEventArgs e) {
                    if (e.Index < 0) return;
                    e.DrawBackground();
                    string value = colors.Items[e.Index].ToString();
                    using (var fill = new SolidBrush(ColorTranslator.FromHtml(value)))
                        e.Graphics.FillRectangle(fill, e.Bounds.Left + 8, e.Bounds.Top + 5, 32, 19);
                    TextRenderer.DrawText(e.Graphics, value, Font, new Point(e.Bounds.Left + 49, e.Bounds.Top + 5), e.ForeColor);
                };
                dialog.Body(colors);
                for (int i = 0; i < 3; i++)
                {
                    int format = i;
                    var button = dialog.Button(new[] { "HEX", "RGB", "HSL" }[i]);
                    button.Click += delegate {
                        if (colors.SelectedItem == null) return;
                        string value = CaptureColor.Format(ColorTranslator.FromHtml(colors.SelectedItem.ToString()), format);
                        try { Clipboard.SetText(value); dialog.Status(Ui.T("已复制") + " · " + value); }
                        catch (ExternalException) { dialog.Status(Ui.T("剪贴板正忙，请再试一次")); }
                    };
                }
                var delete = dialog.Button(Ui.T("移除"));
                Action refresh = delegate {
                    colors.Items.Clear();
                    colors.Items.AddRange((notebook.CaptureColors ?? new System.Collections.Generic.List<string>()).AsEnumerable().Reverse()
                        .Where(ColorHex).Cast<object>().ToArray());
                    if (colors.Items.Count != 0) colors.SelectedIndex = 0;
                    else dialog.Status(Ui.T("在截图界面按 C 取色，再按 4 收藏。"));
                };
                delete.Click += delegate {
                    if (colors.SelectedItem == null) return;
                    var stored = notebook.CaptureColors;
                    notebook.CaptureColors = stored.Where(value => value != colors.SelectedItem.ToString()).ToList();
                    if (Save(true)) refresh();
                    else notebook.CaptureColors = stored;
                };
                dialog.AddClose();
                refresh();
                dialog.ShowDialog(this);
            }
        }

        private static bool ColorHex(string value)
        {
            int integer;
            return value != null && value.Length == 7 && value[0] == '#'
                && Int32.TryParse(value.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out integer);
        }
    }

    internal sealed class CaptureComparison : Form
    {
        private readonly Bitmap first, second;
        private Bitmap difference;
        private readonly ComboBox mode;
        private readonly TrackBar position = new TrackBar { Minimum = 0, Maximum = 100, Value = 50, Width = 245, TickStyle = TickStyle.None };
        private readonly Panel preview;

        internal CaptureComparison(Bitmap older, Bitmap newer, Note a, Note b, Font font, Appearance theme)
        {
            Text = Ui.T("截图对比");
            Font = font;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(920, 610);
            MinimumSize = new Size(510, 350);
            AutoScaleMode = AutoScaleMode.Dpi;
            ShowInTaskbar = false;
            int maxWidth = Math.Max(older.Width, newer.Width), maxHeight = Math.Max(older.Height, newer.Height);
            float factor = Math.Min(1, 1800f / Math.Max(maxWidth, maxHeight));
            var size = new Size(Math.Max(1, (int)(maxWidth * factor)), Math.Max(1, (int)(maxHeight * factor)));
            first = Normalize(older, size, factor);
            second = Normalize(newer, size, factor);
            preview = new PreviewSurface { Dock = DockStyle.Fill, BackColor = theme.Canvas };
            preview.Paint += DrawPreview;
            mode = new ComboBox { Width = 160, DropDownStyle = ComboBoxStyle.DropDownList };
            mode.Items.AddRange(new object[] { Ui.T("滑块对比"), Ui.T("透明叠放"), Ui.T("像素差异") });
            mode.SelectedIndex = 0;
            mode.SelectedIndexChanged += delegate { position.Enabled = mode.SelectedIndex != 2; preview.Invalidate(); };
            position.ValueChanged += delegate { preview.Invalidate(); };
            var head = new BufferedFlowPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(9, 6, 9, 0) };
            head.Controls.AddRange(new Control[] { mode, position });
            var pair = new Label { Text = Storage.OriginalImageName(a) + "   /   " + Storage.OriginalImageName(b),
                Dock = DockStyle.Bottom, AutoEllipsis = true, Height = 30, Padding = new Padding(9, 5, 9, 0) };
            Controls.Add(preview);
            Controls.Add(head);
            Controls.Add(pair);
            theme.Apply(this);
        }

        private sealed class PreviewSurface : Panel
        {
            internal PreviewSurface() { DoubleBuffered = true; ResizeRedraw = true; }
        }

        private static Bitmap Normalize(Bitmap source, Size size, float factor)
        {
            var result = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            using (var canvas = Graphics.FromImage(result))
            {
                canvas.Clear(Color.White);
                canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float width = source.Width * factor, height = source.Height * factor;
                canvas.DrawImage(source, new RectangleF((size.Width - width) / 2f, (size.Height - height) / 2f, width, height));
            }
            return result;
        }

        private void DrawPreview(object sender, PaintEventArgs e)
        {
            var bounds = Motion.FitImage(first.Size, Rectangle.Inflate(preview.ClientRectangle, -12, -10));
            if (bounds.Width <= 1 || bounds.Height <= 1) return;
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            if (mode.SelectedIndex == 2)
            {
                if (difference == null) difference = Difference(first, second);
                e.Graphics.DrawImage(difference, bounds);
                return;
            }
            e.Graphics.DrawImage(first, bounds);
            double fraction = position.Value / 100.0;
            if (mode.SelectedIndex == 1)
            {
                using (var attributes = new ImageAttributes())
                {
                    attributes.SetColorMatrix(new ColorMatrix { Matrix33 = (float)fraction });
                    e.Graphics.DrawImage(second, bounds, 0, 0, second.Width, second.Height, GraphicsUnit.Pixel, attributes);
                }
                return;
            }
            var cut = bounds;
            cut.Width = (int)Math.Round(bounds.Width * fraction);
            var saved = e.Graphics.Save();
            e.Graphics.SetClip(cut, CombineMode.Intersect);
            e.Graphics.DrawImage(second, bounds);
            e.Graphics.Restore(saved);
            e.Graphics.DrawLine(Pens.DodgerBlue, cut.Right, bounds.Top, cut.Right, bounds.Bottom);
        }

        internal static Bitmap Difference(Bitmap a, Bitmap b)
        {
            if (a.Size != b.Size) throw new ArgumentException("Comparison images must have the same dimensions.");
            var result = new Bitmap(a.Width, a.Height, PixelFormat.Format32bppArgb);
            try
            {
                WriteDifference(a, b, result);
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        private static void WriteDifference(Bitmap a, Bitmap b, Bitmap result)
        {
            var rectangle = new Rectangle(Point.Empty, a.Size);
            BitmapData firstBits = null, secondBits = null, output = null;
            try
            {
                firstBits = a.LockBits(rectangle, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                secondBits = b.LockBits(rectangle, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                output = result.LockBits(rectangle, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                var firstRow = new int[a.Width];
                var right = new int[a.Width];
                for (int y = 0; y < a.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(firstBits.Scan0, y * firstBits.Stride), firstRow, 0, firstRow.Length);
                    Marshal.Copy(IntPtr.Add(secondBits.Scan0, y * secondBits.Stride), right, 0, right.Length);
                    for (int x = 0; x < firstRow.Length; x++)
                    {
                        int left = firstRow[x], next = right[x];
                        int change = Math.Max(Math.Abs((left & 255) - (next & 255)),
                            Math.Max(Math.Abs(((left >> 8) & 255) - ((next >> 8) & 255)),
                                Math.Abs(((left >> 16) & 255) - ((next >> 16) & 255))));
                        if (change > 15) firstRow[x] = unchecked((int)0xffd84646);
                        else
                        {
                            int gray = (int)((((left >> 16) & 255) + ((left >> 8) & 255) + (left & 255)) / 6.0) + 85;
                            firstRow[x] = unchecked((int)0xff000000) | gray * 0x10101;
                        }
                    }
                    Marshal.Copy(firstRow, 0, IntPtr.Add(output.Scan0, y * output.Stride), firstRow.Length);
                }
            }
            finally
            {
                if (output != null) result.UnlockBits(output);
                if (secondBits != null) b.UnlockBits(secondBits);
                if (firstBits != null) a.UnlockBits(firstBits);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { first.Dispose(); second.Dispose(); if (difference != null) difference.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
