using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PocketNotes
{
    internal sealed class RecordingRecovery
    {
        private const string FramePrefix = "PocketNotes-recording-";
        private const string MarkerPrefix = "recording-";
        private const string FrameLock = ".recording-lock";
        private static readonly Regex FrameFile = new Regex(@"\A[0-9]{4}\.png\z", RegexOptions.CultureInvariant);
        private readonly string root;
        private readonly string temp;

        internal RecordingRecovery(string appFolder, string tempFolder = null)
        {
            root = Path.Combine(Path.GetFullPath(appFolder), "recording-recovery");
            temp = Path.GetFullPath(tempFolder ?? Path.GetTempPath());
        }

        internal string PrepareRoot()
        {
            Directory.CreateDirectory(root);
            if (!ManagedDirectory(root)) throw new IOException("Recording recovery directory is unavailable.");
            return root;
        }

        internal string CreateGifStaging(string id, out FileStream lease)
        {
            string directory;
            try { directory = PrepareRoot(); }
            catch (IOException error) { FeatureLog.Write("recording", error.Message); directory = temp; }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("recording", error.Message); directory = temp; }
            string staging = Path.Combine(directory, FramePrefix + id);
            Directory.CreateDirectory(staging);
            if (!ManagedDirectory(staging)) throw new IOException("Recording staging directory is unavailable.");
            lease = new FileStream(Path.Combine(staging, FrameLock), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            return staging;
        }

        internal void CleanGifStaging(string path)
        {
            if (path == null || !HasId(Path.GetFileName(path), FramePrefix)) return;
            string parent = Path.GetDirectoryName(path);
            if (!String.Equals(parent, root, StringComparison.OrdinalIgnoreCase) &&
                !String.Equals(parent, Path.GetFullPath(temp).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                return;
            try
            {
                if (!ManagedDirectory(path)) return;
                string lockPath = Path.Combine(path, FrameLock);
                if (File.Exists(lockPath) && (File.GetAttributes(lockPath) & FileAttributes.ReparsePoint) != 0) return;
                // A recording ongoing in another Windows session may still own this directory.
                using (new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose))
                    foreach (var frame in Directory.EnumerateFiles(path, "*.png", SearchOption.TopDirectoryOnly))
                        if (FrameFile.IsMatch(Path.GetFileName(frame)) && (File.GetAttributes(frame) & FileAttributes.ReparsePoint) == 0)
                            File.Delete(frame);
                if (!Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
            }
            catch (IOException error) { FeatureLog.Write("recording", error.Message); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("recording", error.Message); }
        }

        internal void CleanInterruptedGifFrames()
        {
            foreach (var parent in new[] { root, temp })
            {
                try
                {
                    if (!ManagedDirectory(parent)) continue;
                    foreach (var candidate in Directory.EnumerateDirectories(parent, FramePrefix + "*", SearchOption.TopDirectoryOnly))
                        CleanGifStaging(candidate);
                }
                catch (IOException error) { FeatureLog.Write("recording", error.Message); }
                catch (UnauthorizedAccessException error) { FeatureLog.Write("recording", error.Message); }
            }
        }

        internal string Track(string clip)
        {
            try
            {
                PrepareRoot();
                string marker = Path.Combine(root, MarkerPrefix + Guid.NewGuid().ToString("N") + ".txt");
                AtomicFile.Write(marker, path => {
                    using (var stream = File.Create(path))
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(clip);
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush(true);
                    }
                });
                return marker;
            }
            catch (IOException error) { FeatureLog.Write("recording", error.Message); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("recording", error.Message); }
            return null;
        }

        internal bool Forget(string marker)
        {
            if (marker == null) return true;
            if (!String.Equals(Path.GetDirectoryName(marker), root, StringComparison.OrdinalIgnoreCase) ||
                !HasId(Path.GetFileNameWithoutExtension(marker), MarkerPrefix)) return false;
            try
            {
                if (!ManagedDirectory(root)) return false;
                File.Delete(marker);
                return true;
            }
            catch (IOException error) { FeatureLog.Write("recording", error.Message); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("recording", error.Message); }
            return false;
        }

        internal List<Entry> Entries()
        {
            var entries = new List<Entry>();
            try
            {
                if (!ManagedDirectory(root)) return entries;
                foreach (var marker in Directory.EnumerateFiles(root, MarkerPrefix + "*.txt"))
                {
                    if (!HasId(Path.GetFileNameWithoutExtension(marker), MarkerPrefix)) continue;
                    try
                    {
                        var info = new FileInfo(marker);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > 32768) continue;
                        string clip = File.ReadAllText(marker, Encoding.UTF8);
                        if (!Path.IsPathRooted(clip)) continue;
                        clip = Path.GetFullPath(clip);
                        if (!clip.EndsWith(".partial.mp4", StringComparison.OrdinalIgnoreCase) &&
                            !clip.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)) continue;
                        // Avoid accessing an unplugged drive or a network share during startup.
                        entries.Add(new Entry(marker, clip, info.LastWriteTimeUtc));
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (ArgumentException) { }
                    catch (NotSupportedException) { }
                }
            }
            catch (IOException error) { FeatureLog.Write("recording", error.Message); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("recording", error.Message); }
            return entries.OrderByDescending(entry => entry.Date).ToList();
        }

        private static bool ManagedDirectory(string path)
        {
            return Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        }

        private static bool HasId(string name, string prefix)
        {
            Guid id;
            return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && Guid.TryParseExact(name.Substring(prefix.Length), "N", out id);
        }

        internal sealed class Entry
        {
            internal readonly string Marker, Clip;
            internal readonly DateTime Date;

            internal Entry(string marker, string clip, DateTime date)
            {
                Marker = marker;
                Clip = clip;
                Date = date;
            }

            public override string ToString()
            {
                return Date.ToLocalTime().ToString("g") + "  ·  " + Path.GetFileName(Clip);
            }
        }
    }
}
