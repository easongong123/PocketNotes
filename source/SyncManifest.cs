using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Serialization;

namespace PocketNotes
{
    public sealed class SyncManifest
    {
        public int Version = 1;
        public List<SyncRecord> Notes = new List<SyncRecord>();
        public List<NoteFolder> Folders = new List<NoteFolder>();
    }

    public sealed class SyncRecord
    {
        public Note Note;
        public string Asset = "";
        public string Revision = "";
    }

    public sealed class SyncBaseline
    {
        public List<SyncRevision> Notes = new List<SyncRevision>();
        public List<NoteFolder> Folders = new List<NoteFolder>();
    }

    public sealed class SyncRevision
    {
        public string Id;
        public string Revision;
    }

    internal static class SyncMerge
    {
        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(SyncManifest));
        private static readonly XmlSerializer BaselineSerializer = new XmlSerializer(typeof(SyncBaseline));

        internal static string Hash(Stream input)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }

        internal static string Hash(string text)
        {
            using (var content = new MemoryStream(Encoding.UTF8.GetBytes(text))) return Hash(content);
        }

        internal static SyncRecord Record(Note note, string asset)
        {
            using (var bytes = new MemoryStream())
            using (var writer = new BinaryWriter(bytes, Encoding.UTF8))
            {
                foreach (string value in new[] { note.Id, note.Kind, note.FolderId, note.Text, note.Tags, note.OriginalName,
                    note.SourceTitle, note.SourceApplication, asset })
                    writer.Write(value ?? "");
                writer.Write(note.Created.ToUniversalTime().Ticks);
                writer.Write(note.Pinned);
                writer.Write(note.SyncConflict);
                writer.Flush();
                bytes.Position = 0;
                return new SyncRecord { Note = note, Asset = asset, Revision = Hash(bytes) };
            }
        }

        internal static SyncManifest Read(Stream stream)
        {
            using (var reader = OpenReader(stream))
            {
                var manifest = (SyncManifest)Serializer.Deserialize(reader);
                Validate(manifest);
                return manifest;
            }
        }

        private static XmlReader OpenReader(Stream stream)
        {
            return XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null, MaxCharactersInDocument = 32 * 1024 * 1024 });
        }

        internal static SyncManifest ReadBaseline(Stream stream, out bool legacy)
        {
            using (var reader = OpenReader(stream))
            {
                reader.MoveToContent();
                legacy = reader.IsStartElement("SyncManifest");
                if (legacy)
                {
                    var full = (SyncManifest)Serializer.Deserialize(reader);
                    Validate(full);
                    return MinimalManifest(ToBaseline(full));
                }
                var saved = (SyncBaseline)BaselineSerializer.Deserialize(reader);
                return MinimalManifest(saved);
            }
        }

        internal static void WriteBaseline(Stream stream, SyncManifest data)
        {
            BaselineSerializer.Serialize(stream, ToBaseline(data));
        }

        private static SyncBaseline ToBaseline(SyncManifest data)
        {
            return new SyncBaseline {
                Notes = data.Notes.Select(item => new SyncRevision { Id = item.Note.Id, Revision = item.Revision }).ToList(),
                Folders = data.Folders.Select(folder => new NoteFolder { Id = folder.Id, Name = folder.Name }).ToList()
            };
        }

        private static SyncManifest MinimalManifest(SyncBaseline saved)
        {
            if (saved == null || saved.Notes == null || saved.Notes.Count > 100000)
                throw new InvalidDataException("Invalid local sync baseline.");
            ValidateFolders(saved.Folders);
            var ids = new HashSet<string>();
            var result = new SyncManifest { Folders = saved.Folders };
            foreach (var item in saved.Notes)
            {
                if (item == null || !CanonicalId(item.Id) || !ids.Add(item.Id) || !IsHash(item.Revision))
                    throw new InvalidDataException("Invalid revision in local sync baseline.");
                result.Notes.Add(new SyncRecord { Note = new Note { Id = item.Id }, Revision = item.Revision });
            }
            return result;
        }

        internal static void Write(Stream stream, SyncManifest data)
        {
            Validate(data);
            Serializer.Serialize(stream, data);
        }

        private static void Validate(SyncManifest manifest)
        {
            if (manifest == null || manifest.Version != 1 || manifest.Notes == null || manifest.Notes.Count > 100000)
                throw new InvalidDataException("Invalid PocketNotes sync manifest.");
            var folders = ValidateFolders(manifest.Folders);
            var ids = new HashSet<string>();
            foreach (var item in manifest.Notes)
            {
                if (item == null || item.Note == null || !CanonicalId(item.Note.Id) || !ids.Add(item.Note.Id)
                    || !folders.Contains(item.Note.FolderId) || !String.IsNullOrEmpty(item.Note.AssetDirectory))
                    throw new InvalidDataException("Invalid note in sync manifest.");
                string kind = item.Note.Kind;
                if ((kind != "图片" && kind != "文字" && kind != "链接")
                    || (kind == "图片" ? !IsHash(item.Asset) : item.Asset != "")
                    || item.Revision != Record(item.Note, item.Asset).Revision)
                    throw new InvalidDataException("Invalid note revision in sync manifest.");
            }
        }

        private static HashSet<string> ValidateFolders(List<NoteFolder> items)
        {
            if (items == null || items.Count > 10000) throw new InvalidDataException("Invalid sync folder list.");
            var folders = new HashSet<string> { "" };
            foreach (var folder in items)
                if (folder == null || !CanonicalId(folder.Id) || !folders.Add(folder.Id)
                    || String.IsNullOrWhiteSpace(folder.Name) || !String.IsNullOrEmpty(folder.ProjectPath))
                    throw new InvalidDataException("Invalid folder in sync manifest.");
            return folders;
        }

        internal static bool IsHash(string value)
        {
            return value != null && value.Length == 64 && value.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));
        }

        private static bool CanonicalId(string value)
        {
            Guid id;
            return Guid.TryParseExact(value, "N", out id) && id.ToString("N") == value;
        }

        private static string Revision(SyncRecord value) { return value == null ? null : value.Revision; }

        internal static bool Same(SyncManifest left, SyncManifest right)
        {
            return left.Notes.Select(Revision).SequenceEqual(right.Notes.Select(Revision))
                && left.Folders.Select(f => f.Id + "\0" + f.Name).SequenceEqual(right.Folders.Select(f => f.Id + "\0" + f.Name));
        }

        internal static SyncManifest Merge(SyncManifest local, SyncManifest remote, SyncManifest baseline)
        {
            var result = new SyncManifest();
            var left = local.Notes.ToDictionary(item => item.Note.Id);
            var right = remote.Notes.ToDictionary(item => item.Note.Id);
            var before = baseline.Notes.ToDictionary(item => item.Note.Id);
            var localOrder = local.Notes.Select(item => item.Note.Id);
            var remoteOrder = remote.Notes.Select(item => item.Note.Id);
            var previousOrder = baseline.Notes.Select(item => item.Note.Id);
            var first = remoteOrder.SequenceEqual(previousOrder) ? localOrder : remoteOrder;
            var ids = first.Concat(localOrder).Concat(remoteOrder).Distinct();
            var conflicts = new List<SyncRecord>();
            foreach (string id in ids)
            {
                SyncRecord a, b, initial;
                left.TryGetValue(id, out a);
                right.TryGetValue(id, out b);
                before.TryGetValue(id, out initial);
                SyncRecord chosen;
                if (Revision(a) == Revision(b) || Revision(b) == Revision(initial)) chosen = a;
                else if (Revision(a) == Revision(initial)) chosen = b;
                else
                {
                    // Concurrent delete/edit keeps the edited content as a recoverable conflict copy.
                    chosen = a != null && b != null ? (String.CompareOrdinal(a.Revision, b.Revision) < 0 ? a : b) : null;
                    var other = chosen == a ? b : a ?? b;
                    var copy = other.Note.Copy();
                    copy.Id = Hash("pocketnotes-conflict\0" + id + "\0" + other.Revision).Substring(0, 32);
                    copy.SyncConflict = true;
                    conflicts.Add(Record(copy, other.Asset));
                }
                if (chosen != null) result.Notes.Add(chosen);
            }
            var kept = new HashSet<string>(result.Notes.Select(item => item.Note.Id));
            result.Notes.AddRange(conflicts.Where(item => kept.Add(item.Note.Id)));

            var oldNames = baseline.Folders.ToDictionary(item => item.Id, item => item.Name);
            var remoteFolders = remote.Folders.ToDictionary(item => item.Id);
            var mergedFolders = new Dictionary<string, NoteFolder>(remoteFolders);
            var localFolderIds = new HashSet<string>(local.Folders.Select(item => item.Id));
            foreach (var folder in local.Folders)
            {
                NoteFolder remoteFolder;
                string old;
                oldNames.TryGetValue(folder.Id, out old);
                if (!remoteFolders.TryGetValue(folder.Id, out remoteFolder) || remoteFolder.Name == old)
                    mergedFolders[folder.Id] = folder;
                else if (folder.Name != old && String.CompareOrdinal(folder.Name, remoteFolder.Name) < 0)
                    mergedFolders[folder.Id] = folder;
            }
            var occupied = new HashSet<string>(result.Notes.Select(item => item.Note.FolderId));
            foreach (var folder in baseline.Folders)
            {
                NoteFolder current;
                if ((!localFolderIds.Contains(folder.Id) || !remoteFolders.ContainsKey(folder.Id))
                    && !occupied.Contains(folder.Id) && mergedFolders.TryGetValue(folder.Id, out current)
                    && current.Name == folder.Name) mergedFolders.Remove(folder.Id);
            }
            var previousFolders = baseline.Folders.Select(f => f.Id);
            var remoteFoldersOrder = remote.Folders.Select(f => f.Id);
            var localFoldersOrder = local.Folders.Select(f => f.Id);
            var folderOrder = remoteFoldersOrder.SequenceEqual(previousFolders) ? localFoldersOrder : remoteFoldersOrder;
            result.Folders.AddRange(folderOrder.Concat(localFoldersOrder).Concat(remoteFoldersOrder).Distinct()
                .Where(mergedFolders.ContainsKey).Select(id => mergedFolders[id]));
            return result;
        }
    }
}
