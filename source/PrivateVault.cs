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
    public sealed class VaultEntry
    {
        public string Id;
        public Note Note;
    }

    internal sealed class PrivateVault
    {
        private readonly string directory;

        internal PrivateVault(string directory) { this.directory = directory; }
        internal bool Exists { get { return Directory.Exists(directory); } }

        internal VaultSession Create(string password, string recovery)
        {
            VaultKeyFile.ValidatePassword(password);
            var lease = TakeLease();
            byte[] master = null;
            string stage = directory + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                master = VaultCrypto.Random(VaultCrypto.KeySize);
                Directory.CreateDirectory(stage);
                VaultKeyFile.Create(master, password, recovery).Save(Path.Combine(stage, "key.bin"));
                VaultSession.SaveEntries(stage, master, new List<VaultEntry>());
                Directory.Move(stage, directory);
                return new VaultSession(directory, master, new List<VaultEntry>(), lease);
            }
            catch
            {
                VaultCrypto.Wipe(master);
                lease.Dispose();
                if (Directory.Exists(stage))
                {
                    File.Delete(Path.Combine(stage, "key.bin"));
                    File.Delete(Path.Combine(stage, "items.bin"));
                    Directory.Delete(stage);
                }
                throw;
            }
        }

        internal VaultSession Unlock(string secret, bool recovery)
        {
            var lease = TakeLease();
            byte[] master = null;
            try
            {
                var header = VaultKeyFile.Read(Path.Combine(directory, "key.bin"));
                master = header.Unlock(secret, recovery);
                if (master.Length != VaultCrypto.KeySize) throw new CryptographicException();
                return new VaultSession(directory, master, VaultSession.LoadEntries(directory, master), lease);
            }
            catch
            {
                VaultCrypto.Wipe(master);
                lease.Dispose();
                throw;
            }
        }

        private FileStream TakeLease()
        {
            return new FileStream(directory + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
    }

    internal sealed class VaultSession : IDisposable
    {
        internal const int ImageLimit = 80 * 1024 * 1024;
        private const int IndexLimit = 24 * 1024 * 1024;
        private const int EntryLimit = 20000;
        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(List<VaultEntry>));
        private readonly string directory;
        private readonly byte[] master;
        private readonly FileStream lease;
        private List<VaultEntry> entries;

        internal VaultSession(string directory, byte[] master, List<VaultEntry> entries, FileStream lease)
        {
            this.directory = directory;
            this.master = master;
            this.entries = entries;
            this.lease = lease;
        }

        internal VaultEntry[] Entries { get { return entries.ToArray(); } }

        internal void ChangePassword(string password)
        {
            string path = Path.Combine(directory, "key.bin");
            var file = VaultKeyFile.Read(path);
            file.SetPassword(master, password);
            file.Save(path);
        }

        internal VaultEntry[] Add(Note[] notes, Storage storage)
        {
            if (entries.Count + notes.Length > EntryLimit)
                throw new IOException(Ui.Format("私密夹内容太多，请先移出一些。", "Move some items out of the private vault before adding more."));
            var added = new List<VaultEntry>();
            try
            {
                foreach (var source in notes)
                {
                    var note = source.Copy();
                    note.AssetDirectory = "";
                    if (note.Kind == "图片")
                    {
                        try { note.Text = File.ReadAllText(storage.RemarkPath(source), Encoding.UTF8); }
                        catch (FileNotFoundException) { }
                        catch (DirectoryNotFoundException) { }
                    }
                    var entry = new VaultEntry { Id = Guid.NewGuid().ToString("N"), Note = note };
                    added.Add(entry);
                    if (note.Kind != "图片") continue;
                    byte[] data = ReadLimited(storage.ImagePath(source), ImageLimit);
                    try { WriteEncrypted(ImagePath(entry.Id), master, "image/" + entry.Id, data); }
                    finally { VaultCrypto.Wipe(data); }
                }
                var next = entries.Concat(added).ToList();
                SaveEntries(directory, master, next);
                entries = next;
                return added.ToArray();
            }
            catch
            {
                foreach (var entry in added) DeleteImage(entry);
                throw;
            }
        }

        internal byte[] ReadImage(VaultEntry entry)
        {
            return VaultCrypto.Open(master, "image/" + entry.Id, ReadLimited(ImagePath(entry.Id), ImageLimit + VaultCrypto.OverheadLimit));
        }

        internal void Remove(IEnumerable<VaultEntry> selected)
        {
            var removed = new HashSet<string>(selected.Select(item => item.Id), StringComparer.Ordinal);
            var next = entries.Where(item => !removed.Contains(item.Id)).ToList();
            SaveEntries(directory, master, next);
            var previous = entries;
            entries = next;
            foreach (var entry in previous.Where(item => removed.Contains(item.Id))) DeleteImage(entry);
        }

        private string ImagePath(string id)
        {
            Guid value;
            if (!Guid.TryParseExact(id, "N", out value) || value.ToString("N") != id) throw new InvalidDataException();
            return Path.Combine(directory, id + ".bin");
        }

        private void DeleteImage(VaultEntry entry)
        {
            if (entry.Note.Kind != "图片") return;
            try { File.Delete(ImagePath(entry.Id)); }
            catch (IOException error) { FeatureLog.Write("vault-cleanup", error.GetType().Name); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("vault-cleanup", error.GetType().Name); }
        }

        private static byte[] ReadLimited(string path, int limit)
        {
            using (var file = File.OpenRead(path))
            {
                if (file.Length <= 0 || file.Length > limit)
                    throw new IOException(Ui.Format("文件为空或超过私密夹允许的大小。", "The file is empty or exceeds the private vault size limit."));
                byte[] data = new byte[(int)file.Length];
                int offset = 0;
                while (offset < data.Length)
                {
                    int read = file.Read(data, offset, data.Length - offset);
                    if (read == 0) { VaultCrypto.Wipe(data); throw new EndOfStreamException(); }
                    offset += read;
                }
                return data;
            }
        }

        private static void WriteEncrypted(string path, byte[] key, string purpose, byte[] data)
        {
            byte[] encoded = VaultCrypto.Seal(key, purpose, data);
            AtomicFile.Write(path, temp => {
                using (var file = File.Create(temp))
                {
                    file.Write(encoded, 0, encoded.Length);
                    file.Flush(true);
                }
            });
        }

        internal static void SaveEntries(string directory, byte[] key, List<VaultEntry> entries)
        {
            using (var content = new MemoryStream())
            {
                try
                {
                    Serializer.Serialize(content, entries);
                    if (content.Length > IndexLimit) throw new IOException(Ui.Format("私密夹文字总量已达上限。", "Private vault text has reached the size limit."));
                    byte[] data = content.ToArray();
                    try { WriteEncrypted(Path.Combine(directory, "items.bin"), key, "entries", data); }
                    finally { VaultCrypto.Wipe(data); }
                }
                finally { VaultCrypto.Wipe(content.GetBuffer()); }
            }
        }

        internal static List<VaultEntry> LoadEntries(string directory, byte[] key)
        {
            byte[] data = VaultCrypto.Open(key, "entries", ReadLimited(Path.Combine(directory, "items.bin"), IndexLimit + VaultCrypto.OverheadLimit));
            try
            {
                using (var stream = new MemoryStream(data, false))
                using (var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null, MaxCharactersInDocument = IndexLimit }))
                {
                    var result = (List<VaultEntry>)Serializer.Deserialize(reader);
                    var ids = new HashSet<string>(StringComparer.Ordinal);
                    if (result == null || result.Count > EntryLimit) throw new InvalidDataException();
                    foreach (var item in result)
                    {
                        Guid id;
                        if (item == null || item.Note == null || !Guid.TryParseExact(item.Id, "N", out id)
                            || id.ToString("N") != item.Id || !ids.Add(item.Id)
                            || (item.Note.Kind != "图片" && item.Note.Kind != "文字" && item.Note.Kind != "链接"))
                            throw new InvalidDataException();
                    }
                    return result;
                }
            }
            finally { VaultCrypto.Wipe(data); }
        }

        public void Dispose()
        {
            VaultCrypto.Wipe(master);
            entries.Clear();
            lease.Dispose();
        }
    }
}
