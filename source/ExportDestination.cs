using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PocketNotes
{
    internal sealed partial class Storage
    {
        internal string EnsureExportTarget(string path, IEnumerable<string> protectedFiles = null)
        {
            string full = Path.GetFullPath(path);
            string data = Path.GetFullPath(DataFolder);
            if (Within(full, data)) throw ProtectedDestination();
            string resolvedData = ResolveExistingPath(data, true);
            string parent = Path.GetDirectoryName(full);
            if (String.IsNullOrEmpty(parent)) throw new IOException(Ui.T("无法确认保存位置。"));
            string resolvedParent = ResolveExportPath(parent);
            if (Within(resolvedParent, resolvedData)) throw ProtectedDestination();
            bool exists = File.Exists(full) || Directory.Exists(full);
            string resolved = exists ? ResolveExportPath(full) : Path.Combine(resolvedParent, Path.GetFileName(full));
            if (Within(resolved, resolvedData) || (protectedFiles != null
                && ProtectedFileMatches(protectedFiles, full, resolved, exists)))
                throw ProtectedDestination();
            return full;
        }

        private static IOException ProtectedDestination()
        {
            return new IOException(Ui.T("请选择随手夹资料库以外的保存位置。"));
        }

        private static bool ProtectedFileMatches(IEnumerable<string> files, string full, string resolved, bool exists)
        {
            var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string destinationFolder = Path.GetDirectoryName(resolved);
            foreach (string file in files)
            {
                if (String.IsNullOrEmpty(file)) continue;
                string candidate = Path.GetFullPath(file);
                if (String.Equals(candidate, full, StringComparison.OrdinalIgnoreCase)) return true;
                string parent = Path.GetDirectoryName(candidate);
                if (String.IsNullOrEmpty(parent)) continue;
                string resolvedParent;
                if (!folders.TryGetValue(parent, out resolvedParent))
                {
                    try { resolvedParent = Directory.Exists(parent) ? ResolveExistingPath(parent, true) : null; }
                    catch (IOException) { resolvedParent = null; }
                    catch (UnauthorizedAccessException) { resolvedParent = null; }
                    folders.Add(parent, resolvedParent);
                }
                if (resolvedParent == null) continue;
                if (String.Equals(Path.Combine(resolvedParent, Path.GetFileName(candidate)), resolved, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!exists) continue;
                try
                {
                    if ((String.Equals(resolvedParent, destinationFolder, StringComparison.OrdinalIgnoreCase)
                            || (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
                        && File.Exists(candidate)
                        && String.Equals(ResolveExistingPath(candidate, false), resolved, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return false;
        }

        private static bool Within(string path, string root)
        {
            root = root.TrimEnd('\\');
            return String.Equals(path, root, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolveExportPath(string full)
        {
            if (File.Exists(full) || Directory.Exists(full))
                return ResolveExistingPath(full, Directory.Exists(full));
            string parent = Path.GetDirectoryName(full);
            if (String.IsNullOrEmpty(parent)) throw new IOException(Ui.T("无法确认保存位置。"));
            return Path.Combine(ResolveExportPath(parent), Path.GetFileName(full));
        }

        private static string ResolveExistingPath(string path, bool directory)
        {
            using (var handle = CreateFile(path, 0, 7, IntPtr.Zero, 3, directory ? 0x02000000u : 0u, IntPtr.Zero))
            {
                if (handle.IsInvalid) throw new IOException(Ui.T("无法确认保存位置。"), new System.ComponentModel.Win32Exception());
                var buffer = new StringBuilder(512);
                uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
                if (length >= buffer.Capacity)
                {
                    buffer.Capacity = checked((int)length + 1);
                    length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
                }
                if (length == 0 || length >= buffer.Capacity)
                    throw new IOException(Ui.T("无法确认保存位置。"), new System.ComponentModel.Win32Exception());
                string resolved = buffer.ToString();
                if (resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + resolved.Substring(8);
                return resolved.StartsWith(@"\\?\", StringComparison.Ordinal) ? resolved.Substring(4) : resolved;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint sharing,
            IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

        internal IEnumerable<string> ExportInputFiles(IEnumerable<Note> notes)
        {
            return notes.Where(note => note.Kind == "图片").SelectMany(note => new[] { ImagePath(note), RemarkPath(note) });
        }

        internal IEnumerable<string> AllProtectedExportFiles(Notebook notebook)
        {
            return ExportInputFiles(notebook.Notes.Concat(notebook.PendingSyncCleanup)
                .Concat(notebook.PendingPrivateCleanup.Where(item => String.IsNullOrEmpty(item.TrashDirectory)).Select(item => item.Image)))
                .Concat(notebook.Trash.Concat(notebook.PendingPrivateCleanup.Where(item => !String.IsNullOrEmpty(item.TrashDirectory))
                    .Select(item => new TrashEntry { Directory = item.TrashDirectory, Note = item.Image }))
                    .SelectMany(item => new[] { TrashImage(item), TrashRemark(item) }));
        }
    }
}
