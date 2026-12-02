using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Serialization;

namespace PocketNotes
{
    internal sealed partial class Storage
    {
        public void Export(string path, Notebook notebook)
        {
            path = EnsureExportTarget(path, AllProtectedExportFiles(notebook));
            AtomicFile.Write(path, temporary => {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite))
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create))
                {
                    var metadata = new Notebook {
                        Notes = notebook.Notes.Select(note => {
                            var copy = note.Copy();
                            if (copy.Kind == "图片") copy.Text = ReadRemark(note);
                            copy.AssetDirectory = "";
                            return copy;
                        }).ToList(),
                        Folders = notebook.Folders.Select(project => new NoteFolder { Id = project.Id, Name = project.Name }).ToList()
                    };
                    using (var manifest = archive.CreateEntry("notes.xml").Open())
                        Serializer.Serialize(manifest, metadata);
                    var mapping = new BackupImageIndex();
                    var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var id in new[] { "" }.Concat(notebook.Folders.Select(project => project.Id)))
                    {
                        var images = notebook.Notes.Where(note => note.Kind == "图片" && note.FolderId == id).ToArray();
                        if (images.Length == 0) continue;
                        var project = id == "" ? "收件箱" : notebook.Folders.Find(item => item.Id == id).Name;
                        string root = ArchiveFolder(project);
                        string directory = root;
                        int next = 2;
                        while (!used.Add(directory)) directory = root + "_" + next++;
                        var names = ArchiveImageNames(project, images, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                        foreach (var image in images)
                        {
                            using (var source = File.OpenRead(ImagePath(image)))
                            {
                                if (source.Length > BackupBundle.MaximumImageBytes)
                                    throw new InvalidDataException(Ui.T("备份大小或条目数量超过导入上限。"));
                                CheckBackupPngSize(source);
                            }
                        }
                        WriteProjectImages(archive, directory, images, names);
                        for (int i = 0; i < images.Length; i++)
                        {
                            string entry = directory + "/" + names[i];
                            if (!Path.GetExtension(names[i]).Equals(".png", StringComparison.OrdinalIgnoreCase))
                            {
                                // Keep the normalized master for a lossless restore alongside the shareable original-format entry.
                                entry = "_pocketnotes_originals/" + images[i].Id + ".png";
                                using (var source = File.OpenRead(ImagePath(images[i])))
                                using (var destination = archive.CreateEntry(entry, CompressionLevel.NoCompression).Open())
                                    source.CopyTo(destination);
                            }
                            mapping.Images.Add(new BackupImageLink { Id = images[i].Id, Entry = entry });
                        }
                    }
                    using (var manifest = archive.CreateEntry("image-index.xml").Open())
                        new XmlSerializer(typeof(BackupImageIndex)).Serialize(manifest, mapping);
                }
                using (var backup = new BackupBundle(temporary)) { }
            });
        }

        internal void RestoreImage(Note destination, ZipArchiveEntry entry)
        {
            string path = ImagePath(destination);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".tmp");
            using (var buffer = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                65536, FileOptions.DeleteOnClose))
            {
                var block = new byte[65536];
                using (var data = entry.Open())
                {
                    int read;
                    while ((read = data.Read(block, 0, block.Length)) != 0)
                    {
                        if (buffer.Length + read > entry.Length || buffer.Length + read > BackupBundle.MaximumImageBytes)
                            throw new InvalidDataException(Ui.T("备份大小或条目数量超过导入上限。"));
                        buffer.Write(block, 0, read);
                    }
                }
                if (buffer.Length != entry.Length) throw new InvalidDataException(Ui.T("备份中的图片不完整。"));
                buffer.Position = 0;
                CheckBackupPngSize(buffer);
                buffer.Position = 0;
                using (var image = System.Drawing.Image.FromStream(buffer, false, false))
                using (var png = new System.Drawing.Bitmap(image))
                    AtomicFile.Write(path, file => png.Save(file, System.Drawing.Imaging.ImageFormat.Png), overwrite: false);
            }
        }

        private static void CheckBackupPngSize(Stream png)
        {
            byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 };
            foreach (byte value in signature)
                if (png.ReadByte() != value) throw new InvalidDataException(Ui.T("备份中的图片不完整。"));
            uint width = ReadPngDimension(png), height = ReadPngDimension(png);
            if (width == 0 || height == 0 || width > Int32.MaxValue || height > Int32.MaxValue)
                throw new InvalidDataException(Ui.T("备份中的图片不完整。"));
            if ((long)width * height > MaximumStoredImagePixels)
                throw new InvalidDataException(Ui.T("备份中有图片超过像素上限。"));
        }

        private static uint ReadPngDimension(Stream png)
        {
            uint value = 0;
            for (int i = 0; i < 4; i++)
            {
                int next = png.ReadByte();
                if (next < 0) throw new InvalidDataException(Ui.T("备份中的图片不完整。"));
                value = (value << 8) | (uint)next;
            }
            return value;
        }
    }

    public sealed class BackupImageIndex
    {
        public List<BackupImageLink> Images = new List<BackupImageLink>();
    }

    public sealed class BackupImageLink
    {
        public string Id;
        public string Entry;
    }

    internal sealed class BackupBundle : IDisposable
    {
        internal const long MaximumImageBytes = 128L * 1024 * 1024;
        private const long MaximumManifestBytes = 64L * 1024 * 1024;
        private const long MaximumArchiveBytes = 4L * 1024 * 1024 * 1024;
        private const int MaximumEntries = 30000;
        private readonly ZipArchive archive;
        private readonly Dictionary<string, ZipArchiveEntry> entries;
        private readonly Dictionary<string, string> mapping = new Dictionary<string, string>();
        public readonly Notebook Data;

        public BackupBundle(string path)
        {
            var stream = File.OpenRead(path);
            try
            {
                if (stream.Length > MaximumArchiveBytes)
                    throw new InvalidDataException(Ui.T("备份大小或条目数量超过导入上限。"));
                archive = new ZipArchive(stream, ZipArchiveMode.Read);
                var files = archive.Entries;
                if (files.Count > MaximumEntries)
                    throw new InvalidDataException(Ui.T("备份大小或条目数量超过导入上限。"));
                long remaining = MaximumArchiveBytes;
                entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
                foreach (var entry in files)
                {
                    if (entry.Length < 0 || entry.Length > remaining)
                        throw new InvalidDataException(Ui.T("备份大小或条目数量超过导入上限。"));
                    remaining -= entry.Length;
                    entries.Add(entry.FullName, entry);
                }
                ZipArchiveEntry manifest;
                if (!entries.TryGetValue("notes.xml", out manifest) || manifest.Length > MaximumManifestBytes)
                    throw new InvalidDataException(Ui.T("找不到有效的备份清单。"));
                using (var source = manifest.Open())
                using (var xml = XmlReader.Create(source, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null, MaxCharactersInDocument = MaximumManifestBytes }))
                    Data = (Notebook)new XmlSerializer(typeof(Notebook)).Deserialize(xml);
                ZipArchiveEntry imageIndex;
                if (entries.TryGetValue("image-index.xml", out imageIndex))
                {
                    if (imageIndex.Length > MaximumManifestBytes)
                        throw new InvalidDataException(Ui.T("备份大小或条目数量超过导入上限。"));
                    using (var source = imageIndex.Open())
                    using (var xml = XmlReader.Create(source, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null, MaxCharactersInDocument = MaximumManifestBytes }))
                    {
                        var data = (BackupImageIndex)new XmlSerializer(typeof(BackupImageIndex)).Deserialize(xml);
                        foreach (var link in data.Images) mapping.Add(link.Id, link.Entry);
                    }
                }
                Validate();
            }
            catch
            {
                if (archive != null) archive.Dispose();
                else stream.Dispose();
                throw;
            }
        }

        private void Validate()
        {
            if (Data == null || (long)Data.Folders.Count + Data.Notes.Count > MaximumEntries || mapping.Count > MaximumEntries)
                throw new InvalidDataException(Ui.T("备份大小或条目数量超过导入上限。"));
            var folders = new HashSet<string> { "" };
            foreach (var folder in Data.Folders)
            {
                Guid id;
                if (folder == null || String.IsNullOrWhiteSpace(folder.Name)
                    || !Guid.TryParseExact(folder.Id, "N", out id) || !folders.Add(folder.Id))
                    throw new InvalidDataException(Ui.T("备份中的文件夹信息有误。"));
            }
            var notes = new HashSet<Guid>();
            long remaining = MaximumArchiveBytes;
            foreach (var note in Data.Notes)
            {
                Guid id;
                if (note == null || !Guid.TryParseExact(note.Id, "N", out id)
                    || !notes.Add(id) || !folders.Contains(note.FolderId))
                    throw new InvalidDataException(Ui.T("备份中的条目信息有误。"));
                if (note.Kind != "图片" && note.Kind != "文字" && note.Kind != "链接")
                    throw new InvalidDataException(Ui.T("备份包含无法识别的条目。"));
                if (note.Kind != "图片") continue;
                ZipArchiveEntry image;
                if (!entries.TryGetValue(ImageEntry(note), out image)
                    || image.Length < 24)
                    throw new InvalidDataException(Ui.T("备份中的图片不完整。"));
                if (image.Length > MaximumImageBytes || image.Length > remaining)
                    throw new InvalidDataException(Ui.T("备份大小或条目数量超过导入上限。"));
                remaining -= image.Length;
            }
        }

        private string ImageEntry(Note note)
        {
            string entry;
            return mapping.TryGetValue(note.Id, out entry) ? entry : "images/" + note.Id + ".png";
        }

        internal ZipArchiveEntry GetImage(Note note) { return entries[ImageEntry(note)]; }
        public void Dispose() { archive.Dispose(); }
    }

    internal sealed partial class MainWindow
    {
        private void ExportBackup()
        {
            using (var picker = new SaveFileDialog { Filter = Ui.T("随手夹备份 (*.zip)") + "|*.zip", AddExtension = true,
                DefaultExt = "zip", FileName = Ui.T("随手夹备份-") + DateTime.Now.ToString("yyyyMMdd") + ".zip" })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    StoreDraft();
                    storage.Export(picker.FileName, notebook);
                    Feedback(Ui.T("备份已导出"));
                    FeatureLog.Write("export-backup", "Project directories, images and remarks exported.");
                }
                catch (Exception error) { MessageBox.Show(this, Ui.T("无法导出备份。\n") + error.Message, Text); }
            }
        }

        private void ImportBackup()
        {
            using (var picker = new OpenFileDialog { Filter = Ui.T("随手夹备份 (*.zip)") + "|*.zip", CheckFileExists = true })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    using (var backup = new BackupBundle(picker.FileName))
                    {
                        int images = backup.Data.Notes.Count(note => note.Kind == "图片");
                        var answer = MessageBox.Show(this, Ui.T("将导入 ") + backup.Data.Folders.Count + Ui.T(" 个文件夹、") + images
                            + Ui.T(" 张图片和 ") + (backup.Data.Notes.Count - images) + Ui.T(" 项文字或链接。\n\n")
                            + Ui.T("是：同名文件夹合并\n否：同名文件夹另建副本\n取消：返回"),
                            Ui.T("导入备份"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button3);
                        if (answer == DialogResult.Cancel) return;
                        ImportBundle(backup, answer == DialogResult.Yes);
                    }
                }
                catch (Exception error) { MessageBox.Show(this, Ui.T("无法导入备份。\n") + error.Message, Text); }
            }
        }

        internal bool ImportBundle(BackupBundle backup, bool merge)
        {
            var before = Snapshot();
            var originalNotes = notebook.Notes;
            var originalFolders = notebook.Folders;
            var nextNotes = originalNotes.ToList();
            var nextFolders = originalFolders.ToList();
            var folderMap = new Dictionary<string, string> { { "", "" } };
            var written = new List<Note>();
            bool committed = false;
            try
            {
                foreach (var incoming in backup.Data.Folders)
                {
                    var name = incoming.Name;
                    var found = nextFolders.Find(folder => String.Equals(folder.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (found != null && merge) { folderMap.Add(incoming.Id, found.Id); continue; }
                    int suffix = 2;
                    while (name == "收件箱" || nextFolders.Any(folder => String.Equals(folder.Name, name, StringComparison.OrdinalIgnoreCase)))
                        name = incoming.Name + " (" + suffix++ + ")";
                    var created = new NoteFolder { Id = Guid.NewGuid().ToString("N"), Name = name };
                    created.ProjectPath = Storage.NewProjectPath(notebook, name, created.Id);
                    nextFolders.Add(created);
                    folderMap.Add(incoming.Id, created.Id);
                }
                foreach (var incoming in backup.Data.Notes)
                {
                    var note = incoming.Copy();
                    note.Id = Guid.NewGuid().ToString("N");
                    note.FolderId = folderMap[incoming.FolderId];
                    note.AssetDirectory = "";
                    if (note.Kind == "图片")
                    {
                        var project = nextFolders.Find(item => item.Id == note.FolderId);
                        note.AssetDirectory = project == null ? storage.ProjectPath(notebook, "") : project.ProjectPath;
                        written.Add(note);
                        storage.RestoreImage(note, backup.GetImage(incoming));
                        storage.WriteRemark(note, note.Text);
                    }
                    nextNotes.Add(note);
                }
                notebook.Notes = nextNotes;
                notebook.Folders = nextFolders;
                committed = Save();
            }
            finally
            {
                if (!committed)
                {
                    notebook.Notes = originalNotes;
                    notebook.Folders = originalFolders;
                    foreach (var note in written) TryDeleteImage(note);
                }
            }
            if (!committed) return false;
            RecordUndo(before);
            QueueImageText(written);
            RefreshFolders(CurrentFolderId);
            Feedback(Ui.T("已导入 ") + backup.Data.Notes.Count + Ui.T(" 项内容，可撤销"));
            return true;
        }
    }
}
