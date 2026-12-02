using System;
using System.Drawing;
using System.Drawing.Printing;
using System.IO;

namespace PocketNotes
{
    internal static class PdfFile
    {
        internal static void Write(string path, string name, Action<PrintDocument> print)
        {
            AtomicFile.Write(path, temporary => {
                // The Windows PDF driver expects a .pdf output path.
                string spoolPath = temporary + ".pdf";
                try
                {
                    using (var document = new PrintDocument())
                    {
                        document.DocumentName = name;
                        document.PrintController = new StandardPrintController();
                        document.PrinterSettings.PrinterName = "Microsoft Print to PDF";
                        if (!document.PrinterSettings.IsValid)
                            throw new InvalidOperationException(Ui.T("请在 Windows 功能里启用 Microsoft Print to PDF。"));
                        document.PrinterSettings.PrintToFile = true;
                        document.PrinterSettings.PrintFileName = spoolPath;
                        print(document);
                    }
                    var info = new FileInfo(spoolPath);
                    if (!info.Exists || info.Length == 0) throw new IOException(Ui.T("PDF 打印机没有生成文件。"));
                    File.Move(spoolPath, temporary);
                }
                finally { if (File.Exists(spoolPath)) File.Delete(spoolPath); }
            });
        }
    }

    internal static class DocumentPdf
    {
        internal static void Write(string path, DocumentDraft draft)
        {
            PdfFile.Write(path, "PocketNotes", printer => {
                printer.DefaultPageSettings.Margins = new Margins(70, 70, 70, 70);
                foreach (PaperSize paper in printer.PrinterSettings.PaperSizes)
                    if (paper.Kind == PaperKind.A4) { printer.DefaultPageSettings.PaperSize = paper; break; }
                using (var heading = new Font("Microsoft YaHei UI", 20, FontStyle.Bold))
                using (var body = new Font("Microsoft YaHei UI", 11.5f))
                using (var format = new StringFormat(StringFormatFlags.LineLimit))
                {
                    bool titlePending = !String.IsNullOrWhiteSpace(draft.Title);
                    int index = 0, consumed = 0;
                    printer.PrintPage += delegate(object sender, PrintPageEventArgs page) {
                        var bounds = page.MarginBounds;
                        int pageStart = index, previousOffset = consumed;
                        bool hasTitle = titlePending;
                        float y = bounds.Y;
                        if (titlePending)
                        {
                            y += Text(page.Graphics, draft.Title, heading, bounds, y, format, out consumed) + 15;
                            titlePending = false;
                            consumed = 0;
                        }
                        while (index < draft.Blocks.Count && y < bounds.Bottom)
                        {
                            var block = draft.Blocks[index];
                            if (block.Image != null)
                            {
                                var size = block.Image.Fit(bounds.Width, bounds.Height - 12, 100f / 96);
                                if (y + size.Height > bounds.Bottom) break;
                                block.Image.Draw(page.Graphics, new RectangleF(bounds.X + (bounds.Width - size.Width) / 2,
                                    y, size.Width, size.Height));
                                y += size.Height + 10;
                            }
                            else if (block.Text.Length > 0)
                            {
                                string remaining = block.Text.Substring(consumed);
                                int fitted;
                                y += Text(page.Graphics, remaining, body, bounds, y, format, out fitted);
                                consumed += fitted;
                                if (consumed < block.Text.Length) break;
                                y += 10;
                            }
                            consumed = 0;
                            index++;
                        }
                        page.HasMorePages = index < draft.Blocks.Count;
                        if (page.HasMorePages && !hasTitle && index == pageStart && consumed == previousOffset)
                            throw new IOException(Ui.T("这一页的内容无法排版。"));
                    };
                    printer.Print();
                }
            });
        }

        private static float Text(Graphics graphics, string text, Font font, Rectangle bounds, float y,
            StringFormat format, out int length)
        {
            var available = new RectangleF(bounds.X, y, bounds.Width, Math.Max(0, bounds.Bottom - y));
            int lines;
            var measured = graphics.MeasureString(text, font, available.Size, format, out length, out lines);
            if (length > 0 && length < text.Length && Char.IsHighSurrogate(text[length - 1])) length--;
            if (length <= 0) return 0;
            graphics.DrawString(text.Substring(0, length), font, Brushes.Black, available, format);
            return measured.Height;
        }
    }
}
