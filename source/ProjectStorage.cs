using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace PocketNotes
{
    internal sealed partial class Storage
    {
        internal const string SyncAssetsFolder = ".pocketnotes-sync";
        internal const long MaximumStoredImagePixels = 80000000;
        private readonly Dictionary<string, SearchRemark> searchRemarks = new Dictionary<string, SearchRemark>(StringComparer.Ordinal);
        internal static readonly string DefaultProjectRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures", "ScreenshotManager");

        internal static bool HasUnindexedProjectImages(string root, bool namedProjects)
        {
            if (!Directory.Exists(root)) return false;
            var directories = new Stack<string>();
            directories.Push(root);
            while (directories.Count != 0)
            {
                string current = directories.Pop();
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) continue;
                if ((!namedProjects || !String.Equals(current, root, StringComparison.OrdinalIgnoreCase))
                    && Directory.EnumerateFiles(current, "*.png").Any()) return true;
                foreach (string child in Directory.EnumerateDirectories(current))
                {
                    string name = Path.GetFileName(child);
                    Guid id;
                    if (namedProjects && current == root && !name.EndsWith("_inbox", StringComparison.OrdinalIgnoreCase)
                        && (name.Length < 33 || name[name.Length - 33] != '_'
                            || !Guid.TryParseExact(name.Substring(name.Length - 32), "N", out id))) continue;
                    directories.Push(child);
                }
            }
            return false;
        }

        internal static bool IsManagedSyncRecord(Note note)
        {
            Guid id;
            return note != null && note.Kind == "图片" && Guid.TryParseExact(note.Id, "N", out id)
                && SyncAssetProject(note.AssetDirectory) != null;
        }

        internal IEnumerable<Note> RecoveryImageReferences()
        {
            Exception error;
            var recovery = ReadIndex(recoveryIndex, out error);
            if (error != null) throw new IOException("Unable to verify recovery index asset references.", error);
            return recovery == null ? Enumerable.Empty<Note>() : recovery.Notes.Concat(recovery.Trash.Select(item => item.Note));
        }

        internal void InitializeProjects(Notebook notebook)
        {
            if (String.IsNullOrEmpty(notebook.ProjectRoot)) notebook.ProjectRoot = DefaultProjectRoot;
            if (String.IsNullOrEmpty(notebook.InboxPath))
                notebook.InboxPath = RecoveredIndex || File.Exists(index) ? Path.Combine(folder, "projects", "inbox")
                    : NewProjectPath(notebook, "Inbox", "");
            foreach (var project in notebook.Folders)
                if (String.IsNullOrEmpty(project.ProjectPath))
                    project.ProjectPath = Path.Combine(folder, "projects", ProjectKey(project.Id));
        }

        private static string ProjectKey(string id)
        {
            return String.IsNullOrEmpty(id) ? "inbox" : Guid.ParseExact(id, "N").ToString("N");
        }

        internal string ProjectPath(Notebook notebook, string id)
        {
            var project = notebook.Folders.Find(item => item.Id == id);
            if (String.IsNullOrEmpty(id) && !String.IsNullOrEmpty(notebook.InboxPath)) return notebook.InboxPath;
            if (project != null && !String.IsNullOrEmpty(project.ProjectPath)) return project.ProjectPath;
            return Path.Combine(folder, "projects", ProjectKey(id));
        }

        internal static string FilePart(string value, int limit = 64)
        {
            const string invalid = "<>:\"/\\|?*";
            string clean = new string((value ?? "").Select(ch => Char.IsControl(ch) || invalid.IndexOf(ch) >= 0 ? '_' : ch).ToArray());
            if (clean.Length > limit) clean = clean.Substring(0, limit);
            if (clean.Length > 0 && Char.IsHighSurrogate(clean[clean.Length - 1])) clean = clean.Substring(0, clean.Length - 1);
            clean = clean.Trim().TrimEnd('.');
            return clean.Length == 0 ? "PocketNotes" : clean;
        }

        internal static string NewProjectPath(Notebook notebook, string name, string id)
        {
            return Path.Combine(notebook.ProjectRoot, FilePart(name) + "_" + ProjectKey(id));
        }

        internal static string OriginalImageName(Note note)
        {
            if (String.IsNullOrWhiteSpace(note.OriginalName)) return ImageFileName(note);
            string name = note.OriginalName.Replace('\\', '/');
            return name.Substring(name.LastIndexOf('/') + 1);
        }

        internal static string ImageFileName(Note note)
        {
            string id = Guid.ParseExact(note.Id, "N").ToString("N");
            if (String.IsNullOrEmpty(note.AssetDirectory)) return id + ".png";
            string filename = note.Created.ToUniversalTime().ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "_" + id;
            return filename + ".png";
        }

        internal string RemarkPath(Note note)
        {
            return Path.ChangeExtension(ImagePath(note), ".txt");
        }

        internal string ReadRemark(Note note)
        {
            return ReadRemark(RemarkPath(note), note.Text);
        }

        private sealed class SearchRemark
        {
            internal string Path, Text;
            internal long Length, Modified;
        }

        internal string ReadSearchRemark(Note note)
        {
            string path = RemarkPath(note);
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists)
                {
                    ForgetSearchRemark(note.Id);
                    return note.Text ?? "";
                }
                long length = file.Length, modified = file.LastWriteTimeUtc.Ticks;
                lock (searchRemarks)
                {
                    SearchRemark cached;
                    if (searchRemarks.TryGetValue(note.Id, out cached) && cached.Path == path &&
                        cached.Length == length && cached.Modified == modified) return cached.Text;
                }
                string value;
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(input, Encoding.UTF8)) value = reader.ReadToEnd();
                if (value.Length <= 8192)
                {
                    lock (searchRemarks)
                    {
                        if (searchRemarks.Count >= 8192) searchRemarks.Clear();
                        searchRemarks[note.Id] = new SearchRemark { Path = path, Text = value, Length = length, Modified = modified };
                    }
                }
                return value;
            }
            catch (IOException error) { FeatureLog.Write("remarks", error.GetType().Name); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("remarks", error.GetType().Name); }
            return note.Text ?? "";
        }

        internal void ForgetSearchRemark(string id)
        {
            lock (searchRemarks) searchRemarks.Remove(id);
        }

        internal void MaterializeLegacyRemarks(Notebook notebook)
        {
            foreach (var note in notebook.Notes.Where(item => item.Kind == "图片"))
            {
                try
                {
                    if (String.IsNullOrEmpty(note.AssetDirectory) && File.Exists(ImagePath(note)) && !File.Exists(RemarkPath(note)))
                        WriteRemark(note, note.Text);
                }
                catch (Exception error) { FeatureLog.Write("remarks", "Legacy sidecar: " + error.Message); }
            }
        }

        internal static string ReadRemark(string path, string fallback)
        {
            try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : fallback ?? ""; }
            catch (IOException error) { FeatureLog.Write("remarks", error.Message); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("remarks", error.Message); }
            return fallback ?? "";
        }

        internal void WriteRemark(Note note, string value)
        {
            AtomicFile.Write(RemarkPath(note), path => File.WriteAllText(path, value ?? "", new UTF8Encoding(false)));
            ForgetSearchRemark(note.Id);
        }

        internal void RemoveAssets(Note note)
        {
            File.Delete(ImagePath(note));
            File.Delete(RemarkPath(note));
            ForgetSearchRemark(note.Id);
        }

        internal void RemoveRetiredSyncAsset(Note note)
        {
            string directory = note.AssetDirectory;
            string project = SyncAssetProject(directory);
            if (project != null)
            {
                CheckSyncDirectory(Path.Combine(project, SyncAssetsFolder));
                CheckSyncDirectory(directory);
            }
            try { RemoveAssets(note); }
            catch (DirectoryNotFoundException) { return; }
            if (project != null) RemoveEmptySyncDirectory(directory);
        }

        internal static string SyncAssetProject(string directory)
        {
            Guid id;
            if (String.IsNullOrEmpty(directory) || !Guid.TryParseExact(Path.GetFileName(directory), "N", out id)) return null;
            string parent = Path.GetDirectoryName(directory);
            return String.Equals(Path.GetFileName(parent), SyncAssetsFolder, StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(parent) : null;
        }

        private static void CheckSyncDirectory(string directory)
        {
            try
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("A sync directory is a link.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        private static void RemoveEmptySyncDirectory(string directory)
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }

        internal static void RemovePrivateSyncCopies(string project, ISet<string> privateIds)
        {
            string sync = Path.Combine(project, SyncAssetsFolder);
            CheckSyncDirectory(sync);
            if (!Directory.Exists(sync)) return;
            foreach (string directory in Directory.EnumerateDirectories(sync))
            {
                Guid id;
                if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out id)) continue;
                CheckSyncDirectory(directory);
                bool removed = false;
                foreach (string file in Directory.EnumerateFiles(directory))
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    string extension = Path.GetExtension(file);
                    DateTime stamp;
                    if (name.Length != 48 || name[15] != '_' || !privateIds.Contains(name.Substring(16)) ||
                        !DateTime.TryParseExact(name.Substring(0, 15), "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out stamp) ||
                        (!extension.Equals(".png", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    File.Delete(file);
                    removed = true;
                }
                if (removed) RemoveEmptySyncDirectory(directory);
            }
        }
    }
}
