using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace PocketNotes
{
    internal sealed class QrScan
    {
        private readonly byte[] levels;
        private readonly int width, height, threshold;
        private bool inverted;

        private sealed class Finder
        {
            internal double X, Y, Pitch;
            internal int Hits = 1;
        }

        private QrScan(Bitmap source)
        {
            width = source.Width;
            height = source.Height;
            levels = new byte[width * height];
            var histogram = new int[256];
            var data = source.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                var pixels = new int[width];
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, 0, width);
                    for (int x = 0; x < width; x++)
                    {
                        int p = pixels[x];
                        byte gray = (byte)((77 * ((p >> 16) & 255) + 150 * ((p >> 8) & 255) + 29 * (p & 255)) >> 8);
                        levels[y * width + x] = gray;
                        histogram[gray]++;
                    }
                }
            }
            finally { source.UnlockBits(data); }
            threshold = Threshold(histogram, levels.Length);
        }

        internal static string Read(Image image)
        {
            if (image.Width < 21 || image.Height < 21) return null;
            double scale = Math.Min(1, 2700d / Math.Max(image.Width, image.Height));
            using (var bitmap = new Bitmap(Math.Max(21, (int)(image.Width * scale)), Math.Max(21, (int)(image.Height * scale)), PixelFormat.Format32bppRgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.White);
                    graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    graphics.DrawImage(image, new Rectangle(Point.Empty, bitmap.Size));
                }
                var scan = new QrScan(bitmap);
                string value = scan.Read();
                if (value != null) return value;
                scan.inverted = true;
                return scan.Read();
            }
        }

        private static int Threshold(int[] histogram, int total)
        {
            long sum = 0, below = 0;
            for (int i = 0; i < histogram.Length; i++) sum += (long)histogram[i] * i;
            int count = 0, best = 127, end = 127;
            double score = 0;
            for (int i = 0; i < histogram.Length; i++)
            {
                count += histogram[i];
                below += (long)histogram[i] * i;
                if (count == 0 || count == total) continue;
                double delta = below * (double)total - sum * (double)count;
                double variance = delta * delta / ((double)count * (total - count));
                if (variance > score) { score = variance; best = end = i; }
                else if (variance == score) end = i;
            }
            return (best + end) / 2;
        }

        private bool Dark(int x, int y) { return (levels[y * width + x] <= threshold) != inverted; }

        private string Read()
        {
            Finder[] candidates = FindPatterns().OrderByDescending(item => item.Hits).Take(21).ToArray();
            foreach (Finder origin in candidates)
                for (int a = 0; a < candidates.Length; a++)
                    for (int b = a + 1; b < candidates.Length; b++)
                    {
                        Finder right = candidates[a], down = candidates[b];
                        if (right == origin || down == origin) continue;
                        double ux = right.X - origin.X, uy = right.Y - origin.Y;
                        double vx = down.X - origin.X, vy = down.Y - origin.Y;
                        double u = Math.Sqrt(ux * ux + uy * uy), v = Math.Sqrt(vx * vx + vy * vy);
                        if (u < 11 || v < 11 || Math.Min(u, v) < Math.Max(u, v) * .81) continue;
                        if (Math.Abs(ux * vx + uy * vy) > u * v * .17) continue;
                        if (ux * vy - uy * vx < 0) { var swap = right; right = down; down = swap; }
                        double pitch = (origin.Pitch + right.Pitch + down.Pitch) / 3;
                        if (Math.Min(origin.Pitch, Math.Min(right.Pitch, down.Pitch)) < pitch * .72) continue;
                        double estimate = ((u + v) / (2 * pitch) - 10) / 4;
                        int guess = Math.Min(40, Math.Max(1, (int)Math.Round(estimate)));
                        if (Math.Abs(guess - estimate) > 3.4) continue;
                        int[] attempts = { guess, guess - 1, guess + 1, guess - 2, guess + 2, guess - 3, guess + 3 };
                        foreach (int version in attempts)
                        {
                            if (version < 1 || version > 40) continue;
                            string value = Sample(origin, right, down, version);
                            if (value != null) return value;
                        }
                    }
            return null;
        }

        private List<Finder> FindPatterns()
        {
            var found = new List<Finder>();
            var runs = new int[5];
            for (int y = 0; y < height; y++)
            {
                Array.Clear(runs, 0, runs.Length);
                int count = 0;
                bool previous = Dark(0, y);
                for (int x = 0; x <= width; x++)
                {
                    bool active = x < width && Dark(x, y);
                    if (x < width && active == previous) { count++; continue; }
                    for (int i = 0; i < 4; i++) runs[i] = runs[i + 1];
                    runs[4] = count;
                    double pitch = previous ? FinderPitch(runs) : 0;
                    if (pitch > 0)
                    {
                        double centerX = x - runs[4] - runs[3] - (runs[2] + 1) / 2.0;
                        int sampleX = (int)Math.Round(centerX);
                        double centerY, verticalPitch;
                        if (CrossCheck(sampleX, y, true, pitch, out centerY, out verticalPitch))
                        {
                            double correctedX, horizontalPitch;
                            if (CrossCheck(sampleX, (int)Math.Round(centerY), false, pitch, out correctedX, out horizontalPitch))
                                AddFinder(found, correctedX, centerY, (verticalPitch + horizontalPitch) / 2);
                        }
                    }
                    previous = active;
                    count = 1;
                }
            }
            return found;
        }

        private static double FinderPitch(int[] runs)
        {
            double pitch = (runs[0] + runs[1] + runs[2] + runs[3] + runs[4]) / 7.0;
            if (pitch < .99) return 0;
            for (int i = 0; i < 5; i++)
            {
                double desired = i == 2 ? 3 * pitch : pitch;
                if (runs[i] == 0 || Math.Abs(runs[i] - desired) > desired * .51) return 0;
            }
            return pitch;
        }

        private bool CrossCheck(int x, int y, bool vertical, double original, out double center, out double pitch)
        {
            center = pitch = 0;
            if (!Dark(x, y)) return false;
            int p = vertical ? y : x, limit = vertical ? height : width;
            int left = p, right = p + 1;
            int cap = Math.Max(2, (int)Math.Ceiling(original * 5));
            var runs = new int[5];
            for (int i = 2; i >= 0; i--)
            {
                bool color = i != 1;
                while (left >= 0 && runs[i] <= cap && (vertical ? Dark(x, left) : Dark(left, y)) == color)
                {
                    runs[i]++;
                    left--;
                }
            }
            for (int i = 2; i <= 4; i++)
            {
                bool color = i != 3;
                while (right < limit && runs[i] <= cap && (vertical ? Dark(x, right) : Dark(right, y)) == color)
                {
                    runs[i]++;
                    right++;
                }
            }
            pitch = FinderPitch(runs);
            if (pitch <= original * .67 || pitch >= original * 1.45) return false;
            center = right - runs[4] - runs[3] - (runs[2] + 1) / 2.0;
            return true;
        }

        private static void AddFinder(List<Finder> found, double x, double y, double pitch)
        {
            for (int i = 0; i < found.Count; i++)
            {
                Finder current = found[i];
                if (Math.Abs(x - current.X) > pitch || Math.Abs(y - current.Y) > pitch) continue;
                current.Hits++;
                current.X += (x - current.X) / current.Hits;
                current.Y += (y - current.Y) / current.Hits;
                current.Pitch += (pitch - current.Pitch) / current.Hits;
                return;
            }
            if (found.Count < 350) found.Add(new Finder { X = x, Y = y, Pitch = pitch });
        }

        private string Sample(Finder start, Finder right, Finder down, int version)
        {
            int side = version * 4 + 17;
            var modules = new bool[side, side];
            for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                {
                    double dx = (x - 3.0) / (side - 7), dy = (y - 3.0) / (side - 7);
                    int px = (int)Math.Round(start.X + dx * (right.X - start.X) + dy * (down.X - start.X));
                    int py = (int)Math.Round(start.Y + dx * (right.Y - start.Y) + dy * (down.Y - start.Y));
                    if (px < 0 || py < 0 || px >= width || py >= height) return null;
                    modules[x, y] = Dark(px, py);
                }
            return QrPayload.Decode(modules, version);
        }
    }
}
