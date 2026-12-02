using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;

namespace PocketNotes
{
    internal sealed class OcrLine
    {
        internal readonly string Text;
        internal readonly OcrWordRegion[] Words;

        internal OcrLine(string text, OcrWordRegion[] words) { Text = text; Words = words; }

        internal static int Find(string text, string query)
        {
            return CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth);
        }

        internal RectangleF Locate(string query)
        {
            int start = Find(Text, query);
            if (start < 0) return RectangleF.Empty;
            return LocateRange(start, query.Length);
        }

        internal RectangleF LocateRange(int start, int length)
        {
            int end = Math.Min(Text.Length, start + length);
            var region = RectangleF.Empty;
            foreach (var word in Words)
                if (word.Start < end && word.End > start)
                    region = region.IsEmpty ? word.Bounds : RectangleF.Union(region, word.Bounds);
            return region;
        }
    }

    internal struct OcrWordRegion
    {
        internal readonly int Start, End;
        internal readonly RectangleF Bounds;
        internal OcrWordRegion(int start, int end, RectangleF bounds) { Start = start; End = end; Bounds = bounds; }
    }

    internal static class OcrRegionCache
    {
        private const string Format = "PocketNotes-OCR-regions-1";

        internal static OcrLine[] Read(string path, string stamp)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length > 16 * 1024 * 1024) return null;
                using (var stream = File.OpenRead(path))
                using (var reader = new BinaryReader(stream, Encoding.UTF8))
                {
                    if (reader.ReadString() != Format) return null;
                    string cached = reader.ReadString();
                    if (!cached.StartsWith(stamp + "|", StringComparison.Ordinal)) return null;
                    int count = reader.ReadInt32();
                    if (count < 0 || count > 30000) return null;
                    var lines = new OcrLine[count];
                    for (int i = 0; i < count; i++)
                    {
                        string text = reader.ReadString();
                        int length = reader.ReadInt32();
                        if (length < 0 || length > text.Length || length > 30000) return null;
                        var words = new OcrWordRegion[length];
                        for (int j = 0; j < words.Length; j++)
                        {
                            int start = reader.ReadInt32(), end = reader.ReadInt32();
                            var rect = new RectangleF(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                            if (start < 0 || end <= start || end > text.Length || !(rect.Left >= 0 && rect.Top >= 0
                                && rect.Right <= 1.00001f && rect.Bottom <= 1.00001f && rect.Width > 0 && rect.Height > 0)) return null;
                            words[j] = new OcrWordRegion(start, end, rect);
                        }
                        lines[i] = new OcrLine(text, words);
                    }
                    return lines;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (FormatException) { return null; }
        }

        internal static void Write(string path, string header, OcrLine[] lines)
        {
            AtomicFile.Write(path, temp => {
                using (var stream = File.Create(temp))
                using (var writer = new BinaryWriter(stream, Encoding.UTF8))
                {
                    writer.Write(Format);
                    writer.Write(header);
                    writer.Write(lines.Length);
                    foreach (var line in lines)
                    {
                        writer.Write(line.Text);
                        writer.Write(line.Words.Length);
                        foreach (var word in line.Words)
                        {
                            writer.Write(word.Start);
                            writer.Write(word.End);
                            writer.Write(word.Bounds.X);
                            writer.Write(word.Bounds.Y);
                            writer.Write(word.Bounds.Width);
                            writer.Write(word.Bounds.Height);
                        }
                    }
                }
            });
        }
    }
}
