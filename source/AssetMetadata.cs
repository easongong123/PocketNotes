using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace PocketNotes
{
    internal static class AssetMetadata
    {
        private static readonly Regex InlineTags = new Regex(@"(?<![\p{L}\p{N}_])[@#]([\p{L}\p{N}_-]{1,32})(?![\p{L}\p{N}_-])");
        internal static readonly Regex Link = new Regex(@"@\[\[([0-9a-f]{32})\]\]");
        private static readonly Regex ValidTag = new Regex(@"^[\p{L}\p{N}_-]{1,32}$");

        internal static string[] Tags(Note note) { return Tags(note, note.Text); }

        internal static string[] Tags(Note note, string remark)
        {
            return ExplicitTags(note.Tags).Concat(InlineTags.Matches(remark ?? "").Cast<Match>()
                .Select(match => match.Groups[1].Value)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal static IEnumerable<string> ExplicitTags(string value)
        {
            return (value ?? "").Split(new[] { ' ', '\t', '\r', '\n', ',', '，', ';', '；', '、' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(item => item.TrimStart('#', '@')).Where(item => ValidTag.IsMatch(item))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(24);
        }

        internal static bool SearchQualifiers(Note note, ref string query, string remark = null)
        {
            var words = query.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (!words.Any(word => word.StartsWith("tag:", StringComparison.OrdinalIgnoreCase)
                || word.StartsWith("source:", StringComparison.OrdinalIgnoreCase) || InlineTags.Match(word).Value == word))
                return true;
            var rest = new List<string>();
            foreach (string word in words)
            {
                string tag = word.StartsWith("tag:", StringComparison.OrdinalIgnoreCase) ? word.Substring(4) : null;
                var marker = InlineTags.Match(word);
                if (marker.Success && marker.Value == word) tag = marker.Groups[1].Value;
                if (tag != null)
                {
                    if (!Tags(note, remark ?? note.Text).Contains(tag, StringComparer.OrdinalIgnoreCase)) return false;
                }
                else if (word.StartsWith("source:", StringComparison.OrdinalIgnoreCase))
                {
                    if ((note.SourceApplication ?? "").IndexOf(word.Substring(7), StringComparison.OrdinalIgnoreCase) < 0
                        && (note.SourceTitle ?? "").IndexOf(word.Substring(7), StringComparison.OrdinalIgnoreCase) < 0) return false;
                }
                else rest.Add(word);
            }
            query = String.Join(" ", rest);
            return true;
        }

        internal static string Classify(string text, string title)
        {
            string combined = (title ?? "") + "\n" + (text ?? "");
            if (Regex.IsMatch(combined, @"报错|异常|堆栈|\b(?:exception|traceback|fatal error|error [A-Z0-9]{3,})\b", RegexOptions.IgnoreCase))
                return "报错";
            if (Regex.IsMatch(combined, @"电子表格|工作表|单价|合计|\b(?:spreadsheet|subtotal|excel)\b", RegexOptions.IgnoreCase))
                return "表格";
            return String.IsNullOrWhiteSpace(text) ? "界面" : "文字";
        }

        internal static string ExportLabel(Note note)
        {
            string app = (note.SourceApplication ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            string date = note.Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            return app.Length == 0 ? date : date + " · " + Ui.T("来源") + " · " + app;
        }

        internal static string CaptureName(Note note, string text)
        {
            var date = note.Created.ToLocalTime();
            string app = Storage.FilePart(String.IsNullOrWhiteSpace(note.SourceApplication) ? "桌面" : note.SourceApplication, 24);
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "_" + Classify(text, note.SourceTitle)
                + "_" + app + "_" + date.ToString("HHmmss", CultureInfo.InvariantCulture) + "_" + note.Id.Substring(0, 5) + ".png";
        }
    }
}
