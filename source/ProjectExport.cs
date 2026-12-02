using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class Storage
    {
        internal static string[] ArchiveImageNames(string project, IEnumerable<Note> images, ISet<string> used)
        {
            return images.Select(note => {
                string stem = FilePart(project, 50) + "_" + note.Created.ToLocalTime().ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + "_"
                    + FilePart(Path.GetFileNameWithoutExtension(OriginalImageName(note)), 112);
                string name = stem;
                int duplicate = 2;
                while (!used.Add(name)) name = stem + "_" + duplicate++;
                switch (Path.GetExtension(OriginalImageName(note)).ToLowerInvariant())
                {
                    case ".jpeg": return name + ".jpeg";
                    case ".jpg": return name + ".jpg";
                    case ".gif": return name + ".gif";
                    case ".bmp": return name + ".bmp";
                    case ".tif": return name + ".tif";
                    case ".tiff": return name + ".tiff";
                    default: return name + ".png";
                }
            }).ToArray();
        }

        internal void WriteProjectImages(ZipArchive archive, string folderPath, Note[] images, string[] names)
        {
            for (int i = 0; i < images.Length; i++)
            {
                var note = images[i];
                string name = folderPath + "/" + names[i];
                using (var output = archive.CreateEntry(name, CompressionLevel.NoCompression).Open())
                {
                    if (Path.GetExtension(name).Equals(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        using (var source = File.OpenRead(ImagePath(note))) source.CopyTo(output);
                    }
                    else WriteOriginalFormat(note, name, output);
                }
                using (var text = new StreamWriter(archive.CreateEntry(Path.ChangeExtension(name, ".txt")).Open(), new UTF8Encoding(false)))
                    text.Write(ReadRemark(note));
            }
        }

        private void WriteOriginalFormat(Note note, string name, Stream output)
        {
            var extension = Path.GetExtension(name).ToLowerInvariant();
            var format = extension == ".jpg" || extension == ".jpeg" ? System.Drawing.Imaging.ImageFormat.Jpeg
                : extension == ".bmp" ? System.Drawing.Imaging.ImageFormat.Bmp
                : extension == ".gif" ? System.Drawing.Imaging.ImageFormat.Gif : System.Drawing.Imaging.ImageFormat.Tiff;
            using (var bitmap = LoadImage(note))
            using (var data = new MemoryStream())
            {
                bitmap.Save(data, format);
                data.Position = 0;
                data.CopyTo(output);
            }
        }

        internal void ExportProjectZip(string path, string project, Note[] images)
        {
            path = EnsureExportTarget(path, ExportInputFiles(images));
            AtomicFile.Write(path, temporary => {
                using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
                    WriteProjectImages(archive, ArchiveFolder(project), images,
                        ArchiveImageNames(project, images, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
            });
        }

        internal static string ArchiveFolder(string project)
        {
            string name = FilePart(project, 90);
            string first = name.Split('.')[0].TrimEnd();
            if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³" }
                .Contains(first, StringComparer.OrdinalIgnoreCase)) return "_" + name;
            return name;
        }
    }

    internal sealed partial class MainWindow
    {
        private void AddProjectExportChoices(ToolStripItemCollection items)
        {
            items.Add("ZIP", null, delegate { ExportProject("zip"); });
            items.Add("Markdown", null, delegate { ExportProject("md"); });
            items.Add("PDF", null, delegate { ExportProject("pdf"); });
        }

        private void ExportProject(string type)
        {
            var project = (NoteFolder)folderPicker.SelectedItem;
            var images = notebook.Notes.Where(note => note.FolderId == project.Id && note.Kind == "图片").ToArray();
            if (images.Length == 0) { Feedback(Ui.T("当前项目没有可导出的截图")); return; }
            string name = project.Name;
            string filter = type == "md"
                ? Ui.T("Markdown + 图片文件夹") + " (*.md)|*.md|" + Ui.T("Markdown 单文件（Base64）") + " (*.md)|*.md"
                : type.ToUpperInvariant() + " (*." + type + ")|*." + type;
            using (var picker = new SaveFileDialog { Filter = filter,
                DefaultExt = type, AddExtension = true, FileName = Storage.FilePart(name) + "." + type })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                var inputFiles = storage.AllProtectedExportFiles(notebook);
                if (type == "zip") WriteReport(picker.FileName, type, inputFiles, () => storage.ExportProjectZip(picker.FileName, name, images));
                else if (type == "md") WriteReport(picker.FileName, type, inputFiles,
                    () => storage.ExportMarkdown(picker.FileName, name, images, picker.FilterIndex == 2));
                else WriteReport(picker.FileName, type, inputFiles, () => storage.ExportPdf(picker.FileName, name, images));
            }
        }

        private void WriteReport(string path, string type, IEnumerable<string> inputFiles, Action export)
        {
            try
            {
                storage.EnsureExportTarget(path, inputFiles);
                UseWaitCursor = true;
                export();
                Feedback(Ui.Format("已导出 {0}", "{0} exported", type.ToUpperInvariant()));
                FeatureLog.Write("export-" + type, "Project export completed.");
            }
            catch (Exception error) { ReportFeatureError("export-" + type, Ui.T("无法导出项目。"), error); }
            finally { UseWaitCursor = false; }
        }
    }
}
