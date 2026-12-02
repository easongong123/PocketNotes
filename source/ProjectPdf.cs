using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Printing;
using System.IO;
using System.Windows.Forms;
using System.Linq;

namespace PocketNotes
{
    internal sealed partial class Storage
    {
        private sealed class ReportSheet
        {
            internal Note Image;
            internal string Caption, Remark, Metadata;
            internal SizeF ImageSize;
        }

        internal void ExportPdf(string path, string project, Note[] images)
        {
            path = EnsureExportTarget(path, ExportInputFiles(images));
            PdfFile.Write(path, "PocketNotes - " + project, printer => {
                printer.DefaultPageSettings.Margins = new Margins(64, 64, 62, 62);
                foreach (PaperSize paper in printer.PrinterSettings.PaperSizes)
                    if (paper.Kind == PaperKind.A4) { printer.DefaultPageSettings.PaperSize = paper; break; }
                using (var display = new Font("Microsoft YaHei UI", 26, FontStyle.Bold))
                using (var heading = new Font("Microsoft YaHei UI", 15, FontStyle.Bold))
                using (var body = new Font("Microsoft YaHei UI", 11.5f))
                using (var format = new StringFormat(StringFormatFlags.LineLimit))
                {
                    List<ReportSheet> pages = null;
                    int[] destinations = null;
                    int index = 0, perToc = 0, tocPages = 0;
                    printer.PrintPage += delegate(object sender, PrintPageEventArgs item) {
                        var bounds = item.MarginBounds;
                        var graphics = item.Graphics;
                        if (pages == null)
                        {
                            perToc = Math.Max(1, (bounds.Height - 80) / 29);
                            tocPages = Math.Max(1, (images.Length + perToc - 1) / perToc);
                            pages = new List<ReportSheet>();
                            destinations = new int[images.Length];
                            for (int i = 0; i < images.Length; i++)
                            {
                                destinations[i] = 2 + tocPages + pages.Count;
                                AddReportSection(images[i], pages, graphics, bounds, body, format);
                            }
                        }

                        if (index == 0)
                        {
                            graphics.DrawString(project, display, Brushes.Black,
                                new RectangleF(bounds.X, bounds.Y + bounds.Height * .20f, bounds.Width, 180));
                            graphics.DrawString(Ui.Format("截图报告 · {0} 张截图", "Screenshot report · {0} images", images.Length),
                                heading, Brushes.Black, new RectangleF(bounds.X, bounds.Y + bounds.Height * .45f, bounds.Width, 35));
                            graphics.DrawString(DateTime.Today.ToString("yyyy-MM-dd"), body, Brushes.Black,
                                new RectangleF(bounds.X, bounds.Y + bounds.Height * .45f + 42, bounds.Width, 30));
                        }
                        else if (index <= tocPages)
                        {
                            graphics.DrawString(Ui.T("目录"), heading, Brushes.Black, bounds.X, bounds.Y);
                            int from = (index - 1) * perToc;
                            using (var ellipsis = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter })
                                for (int i = from; i < Math.Min(from + perToc, images.Length); i++)
                                {
                                    int y = bounds.Y + 53 + (i - from) * 29;
                                    graphics.DrawString((i + 1) + ". " + OriginalImageName(images[i]), body, Brushes.Black,
                                        new RectangleF(bounds.X, y, bounds.Width - 68, 23), ellipsis);
                                    graphics.DrawString(destinations[i].ToString(), body, Brushes.Black, bounds.Right - 55, y);
                                }
                        }
                        else
                        {
                            var page = pages[index - 1 - tocPages];
                            using (var ellipsis = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter })
                                graphics.DrawString(page.Caption, heading, Brushes.Black,
                                    new RectangleF(bounds.X, bounds.Y, bounds.Width, 31), ellipsis);
                            float y = bounds.Y + 46;
                            if (page.Metadata != null)
                            {
                                graphics.DrawString(page.Metadata, body, Brushes.DimGray, bounds.X, bounds.Y + 34);
                                y += 22;
                            }
                            if (page.Image != null)
                            {
                                using (var image = LoadImage(page.Image))
                                    graphics.DrawImage(image, new RectangleF(bounds.Left + (bounds.Width - page.ImageSize.Width) / 2,
                                        y, page.ImageSize.Width, page.ImageSize.Height));
                                y += page.ImageSize.Height + 15;
                            }
                            if (page.Remark.Length != 0)
                                graphics.DrawString(page.Remark, body, Brushes.Black,
                                    new RectangleF(bounds.X, y, bounds.Width, Math.Max(1, bounds.Bottom - 30 - y)), format);
                        }

                        int total = 1 + tocPages + pages.Count;
                        graphics.DrawString((index + 1) + " / " + total, body, Brushes.DimGray, bounds.Right - 78, bounds.Bottom - 17);
                        item.HasMorePages = ++index < total;
                    };
                    printer.Print();
                }
            });
        }

        private void AddReportSection(Note note, List<ReportSheet> pages, Graphics graphics,
            Rectangle bounds, Font body, StringFormat format)
        {
            var size = ReadImageSize(note);
            float ratio = Math.Min((float)bounds.Width / size.Width, bounds.Height * .59f / size.Height);
            var first = new ReportSheet { Image = note, Caption = OriginalImageName(note), Metadata = AssetMetadata.ExportLabel(note),
                ImageSize = new SizeF(size.Width * ratio, size.Height * ratio) };
            var text = ReadRemark(note);
            var tags = AssetMetadata.Tags(note);
            if (tags.Length != 0) text += Environment.NewLine + Ui.T("标签") + " · " + String.Join(", ", tags);
            text = AssetMetadata.Link.Replace(text, Ui.T("关联截图"));
            var page = first;
            do
            {
                float height = bounds.Height - 76 - (page.Image == null ? 0 : page.ImageSize.Height + 37);
                int count, lines;
                graphics.MeasureString(text, body, new SizeF(bounds.Width, Math.Max(1, height)), format, out count, out lines);
                count = Math.Min(text.Length, count);
                if (count < text.Length && count > 0 && Char.IsHighSurrogate(text[count - 1])) count--;
                if (count == 0 && text.Length != 0 && page.Image == null) throw new IOException(Ui.T("这一页的内容无法排版。"));
                page.Remark = text.Substring(0, count);
                pages.Add(page);
                text = text.Substring(count);
                page = new ReportSheet { Caption = first.Caption + Ui.T(" · 续") };
            } while (text.Length != 0);
        }
    }
}
