using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;

namespace PocketNotes
{
    internal sealed class WebDavSync : IDisposable
    {
        internal const int AssetLimit = 80 * 1024 * 1024;
        private readonly HttpClient client;
        private readonly Uri root;
        private readonly string user;
        private readonly string password;

        internal WebDavSync(IntegrationSettings settings, HttpMessageHandler handler = null)
        {
            root = new Uri(IntegrationSecret.ServiceUrl(settings.WebDavUrl, true), "pocketnotes-v1/");
            user = settings.WebDavUser ?? "";
            password = IntegrationSecret.Reveal(settings.ProtectedWebDavPassword);
            client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(45) };
        }

        private HttpResponseMessage Send(string method, string path, Stream body, string condition, bool createOnly, CancellationToken token)
        {
            using (var request = new HttpRequestMessage(new HttpMethod(method), new Uri(root, path)))
            {
                if (user.Length != 0)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password)));
                if (createOnly) request.Headers.TryAddWithoutValidation("If-None-Match", "*");
                else if (condition != null) request.Headers.TryAddWithoutValidation("If-Match", condition);
                if (body != null)
                {
                    request.Content = new StreamContent(body);
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue(path.EndsWith(".xml", StringComparison.Ordinal) ? "application/xml" : "image/png");
                }
                return client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).GetAwaiter().GetResult();
            }
        }

        internal void EnsureFolder(CancellationToken token)
        {
            using (var response = Send("MKCOL", "", null, null, false, token))
                if (response.StatusCode != HttpStatusCode.MethodNotAllowed) Check(response);
        }

        internal SyncManifest DownloadManifest(out string version, CancellationToken token)
        {
            using (var response = Send("GET", "library.xml", null, null, false, token))
            {
                version = null;
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                Check(response);
                var tag = response.Headers.ETag;
                if (tag != null && !tag.IsWeak) version = tag.ToString();
                using (var data = new MemoryStream())
                {
                    CopyResponse(response, data, 32 * 1024 * 1024, token);
                    data.Position = 0;
                    return SyncMerge.Read(data);
                }
            }
        }

        internal bool PublishManifest(SyncManifest data, string version, bool isNew, CancellationToken token)
        {
            if (!isNew && String.IsNullOrEmpty(version))
                throw new IOException(Ui.T("WebDAV 未提供可用于更新的 ETag，已停止同步。"));
            using (var content = new MemoryStream())
            {
                SyncMerge.Write(content, data);
                if (content.Length > 32 * 1024 * 1024) throw new IOException("Sync manifest is too large.");
                content.Position = 0;
                using (var response = Send("PUT", "library.xml", content, version, isNew, token))
                {
                    if (response.StatusCode == HttpStatusCode.PreconditionFailed) return false;
                    Check(response);
                    return true;
                }
            }
        }

        internal void UploadAsset(string hash, string path, CancellationToken token)
        {
            using (var input = File.OpenRead(path))
            using (var response = Send("PUT", AssetName(hash), input, null, true, token))
                if (response.StatusCode != HttpStatusCode.PreconditionFailed) Check(response);
        }

        internal void DownloadAsset(string hash, string path, CancellationToken token)
        {
            using (var response = Send("GET", AssetName(hash), null, null, false, token))
            {
                Check(response);
                using (var buffer = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
                {
                    CopyResponse(response, buffer, AssetLimit, token);
                    buffer.Position = 0;
                    if (SyncMerge.Hash(buffer) != hash) throw new InvalidDataException("WebDAV image checksum does not match.");
                    buffer.Position = 0;
                    ValidatePngHeader(buffer);
                    buffer.Position = 0;
                    using (var image = Image.FromStream(buffer, true, true))
                        if (image.RawFormat.Guid != System.Drawing.Imaging.ImageFormat.Png.Guid ||
                            (long)image.Width * image.Height > Storage.MaximumStoredImagePixels)
                            throw new InvalidDataException("Unsupported image in the sync library.");
                }
            }
        }

        private static void ValidatePngHeader(Stream source)
        {
            var bytes = new byte[24];
            if (source.Read(bytes, 0, bytes.Length) != bytes.Length ||
                !bytes.Take(16).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 }))
                throw new InvalidDataException("Invalid PNG header in sync asset.");
            long width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            long height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            if (width <= 0 || height <= 0 || width * height > Storage.MaximumStoredImagePixels)
                throw new InvalidDataException("Sync PNG exceeds the image dimensions limit.");
        }

        private static string AssetName(string hash)
        {
            if (!SyncMerge.IsHash(hash)) throw new InvalidDataException("Invalid asset name.");
            return "image-" + hash + ".png";
        }

        private static void Check(HttpResponseMessage response)
        {
            if (!response.IsSuccessStatusCode)
                throw new IOException(Ui.Format("WebDAV 返回 HTTP {0}。请检查地址、权限和登录信息。", "WebDAV returned HTTP {0}. Check the address, permissions and credentials.", (int)response.StatusCode));
        }

        private static void CopyResponse(HttpResponseMessage response, Stream destination, int max, CancellationToken token)
        {
            if (response.Content.Headers.ContentLength > max) throw new IOException("WebDAV file exceeds the size limit.");
            using (var input = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                // Disposing the response stream also cancels Framework transports that ignore a read token.
                using (timeout.Token.Register(input.Dispose))
                {
                    var bytes = new byte[65536];
                    int read;
                    while ((read = input.ReadAsync(bytes, 0, bytes.Length, timeout.Token).GetAwaiter().GetResult()) != 0)
                    {
                        if (destination.Length + read > max) throw new IOException("WebDAV file exceeds the size limit.");
                        destination.Write(bytes, 0, read);
                    }
                }
            }
        }

        public void Dispose() { client.Dispose(); }
    }

    internal sealed class SyncPlan : IDisposable
    {
        private readonly Storage storage;
        private readonly string temporary;
        private readonly string baselineFile;
        private readonly Dictionary<string, string> localAssets = new Dictionary<string, string>();
        private readonly Dictionary<string, string> prepared = new Dictionary<string, string>();
        private readonly Dictionary<string, string> fileStamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> privateIds = new HashSet<string>(StringComparer.Ordinal);
        private long stagedBytes;
        internal readonly SyncManifest Local = new SyncManifest();
        internal SyncManifest Result { get; private set; }

        internal SyncPlan(Storage storage, IntegrationSettings config)
        {
            this.storage = storage;
            string origin = IntegrationSecret.ServiceUrl(config.WebDavUrl, true).AbsoluteUri + "\0" + config.WebDavUser;
            baselineFile = storage.IntegrationPath("sync-" + SyncMerge.Hash(origin) + ".xml");
            temporary = storage.IntegrationPath("sync-stage-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporary);
        }

        internal void ReadLocal(Note[] notes, NoteFolder[] folders, CancellationToken token, IEnumerable<string> excluded = null)
        {
            if (excluded != null) privateIds.UnionWith(excluded);
            Local.Folders.AddRange(folders.Select(folder => new NoteFolder { Id = folder.Id, Name = folder.Name }));
            foreach (var note in notes)
            {
                token.ThrowIfCancellationRequested();
                if (privateIds.Contains(note.Id)) continue;
                string asset = "";
                if (note.Kind == "图片")
                {
                    string path = storage.ImagePath(note), remark = storage.RemarkPath(note);
                    fileStamps[path] = Stamp(path);
                    fileStamps[remark] = Stamp(remark);
                    note.Text = fileStamps[remark] == null ? note.Text : File.ReadAllText(remark, Encoding.UTF8);
                    using (var file = OpenCurrent(path))
                    {
                        if (file.Length > WebDavSync.AssetLimit) throw new IOException("An image exceeds the 80 MiB sync limit.");
                        asset = SyncMerge.Hash(file);
                    }
                    localAssets[asset] = path;
                }
                note.AssetDirectory = "";
                note.ImageHash = "";
                note.Created = note.Created.ToUniversalTime();
                Local.Notes.Add(SyncMerge.Record(note, asset));
            }
        }

        internal void Exchange(WebDavSync service, CancellationToken token)
        {
            SyncManifest baseline = null;
            bool legacy;
            if (File.Exists(baselineFile))
                using (var stream = File.OpenRead(baselineFile)) baseline = SyncMerge.ReadBaseline(stream, out legacy);
            service.EnsureFolder(token);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                string etag;
                var remote = service.DownloadManifest(out etag, token);
                bool isNew = remote == null;
                if (isNew && baseline != null)
                    throw new IOException(Ui.T("服务器上的同步清单不见了。请先检查服务器设置和备份。"));
                remote = remote ?? new SyncManifest();
                Result = MergeRemote(remote, baseline ?? new SyncManifest());
                var localVersions = new HashSet<string>(Local.Notes.Select(note => note.Revision));
                var remoteAssets = new HashSet<string>(remote.Notes.Where(note => note.Asset.Length != 0).Select(note => note.Asset));
                foreach (var item in Result.Notes.Where(note => note.Asset.Length != 0))
                {
                    token.ThrowIfCancellationRequested();
                    if (!remoteAssets.Contains(item.Asset))
                    {
                        service.UploadAsset(item.Asset, PrepareAsset(item.Asset, service, token), token);
                        remoteAssets.Add(item.Asset);
                    }
                    if (!localVersions.Contains(item.Revision)) PrepareAsset(item.Asset, service, token);
                }
                if (!isNew && SyncMerge.Same(Result, remote)) return;
                if (service.PublishManifest(Result, etag, isNew, token)) return;
            }
            throw new IOException(Ui.T("另一台设备正在同步，请稍后重试。"));
        }

        internal SyncManifest MergeRemote(SyncManifest remote, SyncManifest baseline)
        {
            var allowed = privateIds.Count == 0 ? remote : new SyncManifest {
                Notes = remote.Notes.Where(item => !privateIds.Contains(item.Note.Id)).ToList(),
                Folders = remote.Folders
            };
            return SyncMerge.Merge(Local, allowed, baseline);
        }

        private string PrepareAsset(string hash, WebDavSync service, CancellationToken token)
        {
            string path;
            if (prepared.TryGetValue(hash, out path)) return path;
            path = Path.Combine(temporary, hash + ".png");
            string local;
            if (localAssets.TryGetValue(hash, out local))
            {
                using (var input = OpenCurrent(local))
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
                {
                    if (input.Length > WebDavSync.AssetLimit) throw new IOException("An image exceeds the 80 MiB sync limit.");
                    input.CopyTo(output);
                    output.Position = 0;
                    if (SyncMerge.Hash(output) != hash) throw new IOException(Ui.T("图片在同步过程中有变化，请重试。"));
                }
            }
            else service.DownloadAsset(hash, path, token);
            stagedBytes += new FileInfo(path).Length;
            if (stagedBytes > 600L * 1024 * 1024) throw new IOException(Ui.T("这次同步的图片超过 600 MiB。"));
            prepared[hash] = path;
            return path;
        }

        private static FileStream OpenCurrent(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        private static string Stamp(string path)
        {
            var file = new FileInfo(path);
            return file.Exists ? file.Length + ":" + file.LastWriteTimeUtc.Ticks : null;
        }

        internal bool FilesUnchanged() { return fileStamps.All(pair => Stamp(pair.Key) == pair.Value); }
        internal string PreparedAsset(string hash) { return prepared[hash]; }

        internal void SaveBaseline()
        {
            AtomicFile.Write(baselineFile, path => {
                using (var output = File.Create(path)) SyncMerge.WriteBaseline(output, Result);
            });
        }

        public void Dispose()
        {
            try
            {
                foreach (var file in Directory.GetFiles(temporary, "*.png")) File.Delete(file);
                Directory.Delete(temporary);
            }
            catch (IOException error) { FeatureLog.Write("sync", error.GetType().Name); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("sync", error.GetType().Name); }
        }
    }

    internal sealed partial class Storage
    {
        internal bool MinimizeSyncBaselines()
        {
            bool success = true;
            string[] files;
            try { files = Directory.GetFiles(folder, "sync-*.xml"); }
            catch (IOException error) { FeatureLog.Write("sync-cleanup", error.GetType().Name); return false; }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("sync-cleanup", error.GetType().Name); return false; }
            foreach (string file in files)
            {
                if (!SyncMerge.IsHash(Path.GetFileNameWithoutExtension(file).Substring(5))) continue;
                try
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("A sync baseline is a link.");
                    bool legacy;
                    SyncManifest baseline;
                    using (var stream = File.OpenRead(file)) baseline = SyncMerge.ReadBaseline(stream, out legacy);
                    if (!legacy) continue;
                    AtomicFile.Write(file, temporary => {
                        using (var output = File.Create(temporary)) SyncMerge.WriteBaseline(output, baseline);
                    });
                }
                catch (Exception error)
                {
                    FeatureLog.Write("sync-cleanup", error.GetType().Name);
                    success = false;
                }
            }
            return success;
        }
    }
}
