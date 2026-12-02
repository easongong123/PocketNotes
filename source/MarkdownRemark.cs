using System;
using System.Drawing;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private void PreviewMarkdownRemark(Note note)
        {
            string remark = storage.ReadRemark(note);
            using (var form = new IntegrationForm(Ui.T("预览 Markdown 备注"), Font, theme, 640, 455))
            {
                var content = new RichTextBox {
                    Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false,
                    ScrollBars = RichTextBoxScrollBars.Vertical,
                    AccessibleName = Ui.T("预览 Markdown 备注")
                };
                form.Body(content);
                form.Shown += delegate { MarkdownRemark.Render(content, remark, LinkedRemarkTitle); };
                form.AddClose();
                form.ShowDialog(this);
            }
        }

        private string LinkedRemarkTitle(string id)
        {
            var note = notebook.Notes.Find(item => item.Id == id);
            return note == null ? Ui.T("关联截图不可用") : Storage.OriginalImageName(note);
        }
    }

    internal static class MarkdownRemark
    {
        private static readonly Regex Heading = new Regex(@"^ {0,3}(#{1,6})\s+(.+)$");
        private static readonly Regex Bullet = new Regex(@"^(\s*)[-+*]\s+");
        private static readonly Regex Inline = new Regex(@"@\[\[([0-9a-f]{32})\]\]|\[([^\]\r\n]+)\]\(([^)\r\n]+)\)|`([^`]+)`|\*\*([^*]+)\*\*|__([^_]+)__|(?<![\p{L}\p{N}])\*([^*]+)\*(?![\p{L}\p{N}])");

        internal static void Render(RichTextBox target, string markdown, Func<string, string> titleFor)
        {
            using (var body = new Font(target.Font, FontStyle.Regular))
            using (var bold = new Font(target.Font, FontStyle.Bold))
            using (var italic = new Font(target.Font, FontStyle.Italic))
            using (var heading = new Font(target.Font.FontFamily, target.Font.Size + 4, FontStyle.Bold))
            using (var code = new Font(FontFamily.GenericMonospace, target.Font.Size))
            {
                target.Clear();
                bool codeBlock = false;
                string text = (markdown ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
                foreach (string raw in text.Split('\n'))
                {
                    string line = raw;
                    if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                    {
                        codeBlock = !codeBlock;
                        continue;
                    }
                    if (codeBlock) { Append(target, line + Environment.NewLine, code); continue; }
                    var title = Heading.Match(line);
                    Font lineFont = body;
                    if (title.Success) { line = title.Groups[2].Value; lineFont = title.Groups[1].Length < 3 ? heading : bold; }
                    else line = Bullet.Replace(line, "$1• ", 1);
                    int previous = 0;
                    foreach (Match match in Inline.Matches(line))
                    {
                        Append(target, line.Substring(previous, match.Index - previous), lineFont);
                        if (match.Groups[1].Success) Append(target, "↗ " + titleFor(match.Groups[1].Value), bold);
                        else if (match.Groups[2].Success) Append(target, match.Groups[2].Value + " (" + match.Groups[3].Value + ")", lineFont);
                        else if (match.Groups[4].Success) Append(target, match.Groups[4].Value, code);
                        else if (match.Groups[5].Success || match.Groups[6].Success)
                            Append(target, (match.Groups[5].Success ? match.Groups[5] : match.Groups[6]).Value, bold);
                        else Append(target, match.Groups[7].Value, italic);
                        previous = match.Index + match.Length;
                    }
                    Append(target, line.Substring(previous) + Environment.NewLine, lineFont);
                }
                target.Select(0, 0);
                target.ScrollToCaret();
            }
        }

        private static void Append(RichTextBox target, string text, Font font)
        {
            if (text.Length == 0) return;
            target.SelectionStart = target.TextLength;
            target.SelectionFont = font;
            target.AppendText(text);
        }
    }
}
