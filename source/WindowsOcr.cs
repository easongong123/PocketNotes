using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace PocketNotes
{
    internal sealed class WindowsOcr
    {
        private readonly OcrEngine[] engines;
        private static readonly Regex ChineseSpacing = new Regex(@"(?<=[\u3400-\u9FFF])\s+(?=[\u3400-\u9FFF])");

        internal WindowsOcr()
        {
            var available = OcrEngine.AvailableRecognizerLanguages;
            var selected = new List<OcrEngine>();
            AddEngine(selected, OcrEngine.TryCreateFromUserProfileLanguages());
            foreach (string prefix in new[] { "zh", "en" })
            {
                var language = available.FirstOrDefault(item => item.LanguageTag.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase));
                if (language != null) AddEngine(selected, OcrEngine.TryCreateFromLanguage(language));
            }
            if (selected.Count == 0 && available.Count != 0)
                AddEngine(selected, OcrEngine.TryCreateFromLanguage(available[0]));
            engines = selected.ToArray();
        }

        private static void AddEngine(List<OcrEngine> engines, OcrEngine engine)
        {
            if (engine != null && !engines.Any(item => item.RecognizerLanguage.LanguageTag == engine.RecognizerLanguage.LanguageTag))
                engines.Add(engine);
        }

        internal bool Available { get { return engines.Length != 0; } }
        internal string Languages { get { return String.Join(",", engines.Select(item => item.RecognizerLanguage.LanguageTag)); } }

        internal OcrLine[] ReadLines(string path)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return ReadLines(file);
        }

        internal OcrLine[] ReadLines(Stream file)
        {
            using (var input = new InMemoryRandomAccessStream())
            {
                // Read through .NET so custom project paths work without a WinRT file broker.
                using (var writer = new DataWriter(input))
                {
                    var buffer = new byte[256 * 1024];
                    int count;
                    while ((count = file.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        if (count == buffer.Length) writer.WriteBytes(buffer);
                        else
                        {
                            var tail = new byte[count];
                            System.Buffer.BlockCopy(buffer, 0, tail, 0, count);
                            writer.WriteBytes(tail);
                        }
                        Wait((IAsyncOperation<uint>)writer.StoreAsync());
                    }
                    writer.DetachStream();
                }
                input.Seek(0);
                var decoder = Wait(BitmapDecoder.CreateAsync(input));
                var transform = new BitmapTransform();
                uint size = Math.Max(decoder.PixelWidth, decoder.PixelHeight);
                if (size > OcrEngine.MaxImageDimension)
                {
                    double scale = OcrEngine.MaxImageDimension / (double)size;
                    transform.ScaledWidth = Math.Max(1u, (uint)(decoder.PixelWidth * scale));
                    transform.ScaledHeight = Math.Max(1u, (uint)(decoder.PixelHeight * scale));
                }
                using (var bitmap = Wait(decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                    transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)))
                {
                    var lines = new List<OcrLine>();
                    var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var engine in engines)
                    {
                        var result = Wait(engine.RecognizeAsync(bitmap));
                        double angle = (result.TextAngle ?? 0) * Math.PI / 180;
                        foreach (var line in result.Lines)
                        {
                            var measured = Measure(line, bitmap.PixelWidth, bitmap.PixelHeight, angle);
                            if (String.IsNullOrWhiteSpace(measured.Text)) continue;
                            int index;
                            if (!seen.TryGetValue(measured.Text, out index))
                            {
                                seen.Add(measured.Text, lines.Count);
                                lines.Add(measured);
                            }
                            else if (lines[index].Words.Length == 0 && measured.Words.Length != 0) lines[index] = measured;
                        }
                    }
                    return lines.ToArray();
                }
            }
        }

        private static OcrLine Measure(Windows.Media.Ocr.OcrLine line, int width, int height, double angle)
        {
            string original = line.Text;
            var spaces = ChineseSpacing.Matches(original);
            string text = spaces.Count == 0 ? original : ChineseSpacing.Replace(original, "");
            var words = new List<OcrWordRegion>();
            int cursor = 0;
            foreach (var word in line.Words)
            {
                string value = word.Text;
                if (String.IsNullOrEmpty(value)) continue;
                int index = original.IndexOf(value, cursor, StringComparison.Ordinal);
                if (index < 0) continue;
                cursor = index + value.Length;
                int start = RemoveChineseSpaces(index, spaces), end = RemoveChineseSpaces(cursor, spaces);
                var bounds = word.BoundingRect;
                var box = Normalize(bounds.X, bounds.Y, bounds.Width, bounds.Height, width, height, angle);
                if (!box.IsEmpty && end > start) words.Add(new OcrWordRegion(start, end, box));
            }
            return new OcrLine(text, words.ToArray());
        }

        private static int RemoveChineseSpaces(int offset, MatchCollection spaces)
        {
            int adjusted = offset;
            foreach (Match space in spaces)
            {
                if (space.Index >= offset) break;
                adjusted -= Math.Min(space.Length, offset - space.Index);
            }
            return adjusted;
        }

        private static RectangleF Normalize(double x, double y, double wordWidth, double wordHeight, int width, int height, double angle)
        {
            var extent = RectangleF.FromLTRB(0, 0, 1, 1);
            if (Math.Abs(angle) < .00001)
                return RectangleF.Intersect(extent, new RectangleF((float)(x / width), (float)(y / height),
                    (float)(wordWidth / width), (float)(wordHeight / height)));
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            double left = 1, top = 1, right = 0, bottom = 0;
            for (int corner = 0; corner < 4; corner++)
            {
                double dx = x + ((corner & 1) == 0 ? 0 : wordWidth) - width / 2.0;
                double dy = y + ((corner & 2) == 0 ? 0 : wordHeight) - height / 2.0;
                double rotatedX = .5 + (dx * cos - dy * sin) / width;
                double rotatedY = .5 + (dx * sin + dy * cos) / height;
                left = Math.Min(left, rotatedX);
                top = Math.Min(top, rotatedY);
                right = Math.Max(right, rotatedX);
                bottom = Math.Max(bottom, rotatedY);
            }
            return RectangleF.Intersect(extent, RectangleF.FromLTRB((float)left, (float)top, (float)right, (float)bottom));
        }

        // Desktop C# compiler references the system's individual WinMD files.
        private static T Wait<T>(IAsyncOperation<T> operation)
        {
            var result = new TaskCompletionSource<T>();
            operation.Completed = delegate(IAsyncOperation<T> completed, AsyncStatus state) {
                try { result.TrySetResult(completed.GetResults()); }
                catch (Exception error) { result.TrySetException(error); }
            };
            return result.Task.GetAwaiter().GetResult();
        }
    }
}
