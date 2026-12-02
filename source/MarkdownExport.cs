using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PocketNotes
{
    internal sealed partial class Storage
    {
        private static string MarkdownText(string value)
        {
            if (value == null) return "";
            var text = new StringBuilder(value.Length);
            foreach (char character in value)
            {
                if ("\\`*_{}[]<>()#+-.!|~&:>".IndexOf(character) >= 0) text.Append('\\');
                text.Append(character);
            }
            return text.ToString();
        }

        internal void ExportMarkdown(string path, string project, IEnumerable<Note> images, bool embedded = true)
        {
            images = new List<Note>(images);
            path = EnsureExportTarget(path, ExportInputFiles(images));
            if (embedded) WriteMarkdown(path, project, images, null);
            else ExportMarkdownWithAssets(path, project, images);
        }

        private void ExportMarkdownWithAssets(string path, string project, IEnumerable<Note> images)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(path));
            string stem = FilePart(Path.GetFileNameWithoutExtension(path), 72);
            string assets = stem + "_assets";
            for (int i = 2; File.Exists(Path.Combine(directory, assets)) || Directory.Exists(Path.Combine(directory, assets)); i++)
                assets = stem + "_" + i + "_assets";
            string staging = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
            string published = Path.Combine(directory, assets);
            var copied = new List<string>();
            bool moved = false, completed = false;
            try
            {
                Directory.CreateDirectory(staging);
                var notes = new List<Note>(images);
                foreach (var note in notes)
                {
                    string name = ImageFileName(note);
                    copied.Add(name);
                    File.Copy(ImagePath(note), Path.Combine(staging, name));
                }
                Directory.Move(staging, published);
                moved = true;
                WriteMarkdown(path, project, notes, assets);
                completed = true;
            }
            finally
            {
                string cleanup = moved ? published : staging;
                if (!completed && Directory.Exists(cleanup))
                {
                    try
                    {
                        foreach (string name in copied) File.Delete(Path.Combine(cleanup, name));
                        Directory.Delete(cleanup);
                    }
                    catch (IOException error) { FeatureLog.Write("export-md", error.Message); }
                    catch (UnauthorizedAccessException error) { FeatureLog.Write("export-md", error.Message); }
                }
            }
        }

        private void WriteMarkdown(string path, string project, IEnumerable<Note> images, string assets)
        {
            AtomicFile.Write(path, temporary => {
                using (var file = File.Create(temporary))
                using (var output = new StreamWriter(file, new UTF8Encoding(false), 8192, true))
                {
                    output.WriteLine("# " + MarkdownText(project).Replace('\r', ' ').Replace('\n', ' '));
                    var selected = images.ToArray();
                    var targets = selected.ToDictionary(item => item.Id);
                    foreach (var note in selected)
                    {
                        output.WriteLine();
                        output.WriteLine("<a id=\"shot-" + Guid.ParseExact(note.Id, "N").ToString("N") + "\"></a>");
                        output.Write("![" + MarkdownText(OriginalImageName(note)).Replace('\r', ' ').Replace('\n', ' ') + "](");
                        if (assets != null)
                            output.Write(Uri.EscapeDataString(assets) + "/" + Uri.EscapeDataString(ImageFileName(note)));
                        else
                        {
                            output.Write("data:image/png;base64,");
                            output.Flush();
                            using (var image = File.OpenRead(ImagePath(note)))
                            using (var transform = new ToBase64Transform())
                            using (var encoded = new CryptoStream(file, transform, CryptoStreamMode.Write, true))
                                image.CopyTo(encoded);
                        }
                        output.WriteLine(")");
                        string metadata = AssetMetadata.ExportLabel(note);
                        if (metadata.Length != 0)
                        {
                            output.WriteLine();
                            output.WriteLine(MarkdownText(metadata));
                            output.WriteLine();
                        }
                        var lines = ReadRemark(note).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                        bool fenced = false;
                        foreach (var line in lines)
                        {
                            bool fence = line.TrimStart().StartsWith("```", StringComparison.Ordinal);
                            string formatted = fenced || fence ? line : line.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
                            if (!fenced && !fence)
                                formatted = AssetMetadata.Link.Replace(formatted, match => {
                                    Note linked;
                                    return targets.TryGetValue(match.Groups[1].Value, out linked)
                                        ? "[" + MarkdownText(OriginalImageName(linked)) + "](#shot-" + linked.Id + ")"
                                        : Ui.T("关联截图（未包含在此导出）");
                                });
                            output.WriteLine("> " + formatted);
                            if (fence) fenced = !fenced;
                        }
                        var tags = AssetMetadata.Tags(note);
                        if (tags.Length != 0) output.WriteLine("> " + Ui.T("标签") + " · " + String.Join(", ", tags));
                        output.WriteLine();
                    }
                }
            });
        }
    }
}
