using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.RegularExpressions;

namespace PocketNotes
{
    internal static class CaptureRedaction
    {
        private static readonly Regex Sensitive = new Regex(
            @"(?<!\d)(?:\+?86[ -]*)?1[3-9](?:[ -]*\d){9}(?!\d)|[\p{L}\p{N}_.+%-]+\s*[@＠]\s*[\p{L}\p{N}-]+(?:\s*[.．]\s*[\p{L}\p{N}-]+)+",
            RegexOptions.IgnoreCase);

        internal static Rectangle[] Find(IEnumerable<OcrLine> lines, Size image, out int unresolved)
        {
            unresolved = 0;
            var result = new List<Rectangle>();
            var bounds = new Rectangle(Point.Empty, image);
            foreach (var line in lines)
            {
                foreach (Match match in Sensitive.Matches(line.Text))
                {
                    var normalized = line.LocateRange(match.Index, match.Length);
                    if (normalized.IsEmpty || !HasCompleteLocation(line, match))
                    {
                        unresolved++;
                        continue;
                    }
                    var pixels = TextHitPulse.OnImage(normalized, bounds);
                    pixels.Inflate(Math.Max(3, pixels.Height * .13f), Math.Max(3, pixels.Height * .23f));
                    var cover = Rectangle.Intersect(bounds, Rectangle.FromLTRB((int)Math.Floor(pixels.Left),
                        (int)Math.Floor(pixels.Top), (int)Math.Ceiling(pixels.Right), (int)Math.Ceiling(pixels.Bottom)));
                    if (cover.Width > 0 && cover.Height > 0) result.Add(cover);
                    else unresolved++;
                }
            }
            return result.ToArray();
        }

        private static bool HasCompleteLocation(OcrLine line, Match match)
        {
            int end = match.Index + match.Length;
            int next = match.Index;
            foreach (var word in line.Words)
            {
                while (next < end && Char.IsWhiteSpace(line.Text[next])) next++;
                if (next == end) return true;
                if (word.End <= next || word.Bounds.IsEmpty) continue;
                if (word.Start > next) return false;
                next = Math.Min(end, word.End);
            }
            while (next < end && Char.IsWhiteSpace(line.Text[next])) next++;
            return next == end;
        }
    }
}
