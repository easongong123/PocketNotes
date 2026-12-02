using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace PocketNotes
{
    internal sealed class ImageTextIndex : IDisposable
    {
        private sealed class Request
        {
            internal readonly string Id, Path;
            internal readonly bool Reindex;
            internal volatile string[] Lines;
            internal volatile OcrLine[] LocatedLines;
            internal volatile bool Finished;
            internal int PositionRequested;

            internal Request(string id, string path, bool reindex = false) { Id = id; Path = path; Reindex = reindex; }
        }

        private readonly string directory;
        private readonly BlockingCollection<Request> jobs = new BlockingCollection<Request>();
        private readonly ConcurrentDictionary<string, Request> images = new ConcurrentDictionary<string, Request>();
        private readonly object cacheWrites = new object();
        private volatile bool closed, unavailable;
        private int pending, changed;

        internal ImageTextIndex(string directory)
        {
            this.directory = directory;
            new Thread(Work) { IsBackground = true, Name = "PocketNotes image text" }.Start();
        }

        internal bool Unavailable { get { return unavailable; } }
        internal bool Busy { get { return Volatile.Read(ref pending) != 0; } }
        internal bool ChangesWaiting { get { return Volatile.Read(ref changed) != 0; } }

        internal bool Queue(string id, string path, bool replace = false, bool retry = false)
        {
            Guid key;
            if (closed || !Guid.TryParseExact(id, "N", out key)) return false;
            Request old;
            if (!replace && images.TryGetValue(id, out old)
                && (!retry || !old.Finished || old.Lines != null)) return false;
            var request = new Request(id, path, replace);
            images[id] = request;
            if (replace) Interlocked.Exchange(ref changed, 1);
            Enqueue(request);
            return true;
        }

        internal void Forget(string id)
        {
            Guid key;
            if (closed || !Guid.TryParseExact(id, "N", out key)) return;
            Request previous;
            if (images.TryRemove(id, out previous)) Interlocked.Exchange(ref changed, 1);
            Enqueue(new Request(id, null));
        }

        internal void ForgetPrivate(string id)
        {
            Request previous;
            if (images.TryRemove(id, out previous)) Interlocked.Exchange(ref changed, 1);
            lock (cacheWrites) DeleteCache(directory, id);
        }

        internal static void DeleteCache(string directory, string id)
        {
            Guid key;
            if (!Guid.TryParseExact(id, "N", out key)) throw new InvalidDataException();
            if (!Directory.Exists(directory)) return;
            string path = Path.Combine(directory, id);
            File.Delete(path + ".txt");
            File.Delete(path + ".regions");
        }

        private void Enqueue(Request request)
        {
            Interlocked.Increment(ref pending);
            jobs.Add(request);
        }

        internal bool TakeChanges() { return Interlocked.Exchange(ref changed, 0) != 0; }

        internal string RecognizedText(string id)
        {
            Request request;
            if (!images.TryGetValue(id, out request)) return null;
            var lines = request.Lines;
            return lines == null ? null : String.Join(Environment.NewLine, lines);
        }

        internal string Match(string id, string query)
        {
            Request request;
            if (String.IsNullOrEmpty(query) || !images.TryGetValue(id, out request)) return null;
            var lines = request.Lines;
            if (lines == null) return null;
            foreach (string line in lines)
            {
                int start = OcrLine.Find(line, query);
                if (start < 0) continue;
                int from = Math.Max(0, start - 8);
                // Center the snippet near the hit so it stays useful in a narrow list.
                string part = line.Substring(from, Math.Min(96, line.Length - from));
                return (from == 0 ? "" : "…") + part + (from + part.Length == line.Length ? "" : "…");
            }
            return null;
        }

        internal RectangleF Locate(string id, string query)
        {
            Request request;
            if (String.IsNullOrEmpty(query) || !images.TryGetValue(id, out request)) return RectangleF.Empty;
            var lines = request.LocatedLines;
            if (lines != null)
            {
                foreach (var line in lines)
                {
                    var region = line.Locate(query);
                    if (!region.IsEmpty) return region;
                }
            }
            return RectangleF.Empty;
        }

        internal bool QueuePositions(string id)
        {
            Request request;
            if (closed || !images.TryGetValue(id, out request)
                || !request.Finished || request.Lines == null || request.LocatedLines != null
                || Interlocked.Exchange(ref request.PositionRequested, 1) != 0) return false;
            Enqueue(request);
            return true;
        }

        private bool IsCurrent(Request request)
        {
            Request current;
            return !closed && images.TryGetValue(request.Id, out current) && current == request;
        }

        private void Work()
        {
            WindowsOcr engine = null;
            foreach (var request in jobs.GetConsumingEnumerable())
            {
                if (closed) break;
                try
                {
                    string basePath = Path.Combine(directory, request.Id);
                    string cache = basePath + ".txt", positions = basePath + ".regions";
                    if (request.Path == null)
                    {
                        lock (cacheWrites) DeleteCache(directory, request.Id);
                        continue;
                    }
                    if (!IsCurrent(request)) continue;
                    var stamp = Stamp(request.Path);
                    if (stamp == null) continue;
                    bool locate = request.Finished;
                    // Keep the background library index lightweight. Position data is only needed for a text hit.
                    var located = locate ? OcrRegionCache.Read(positions, stamp) : null;
                    var lines = located != null ? located.Select(line => line.Text).ToArray()
                        : request.Reindex || locate ? null : ReadCache(cache, stamp);
                    if (lines == null)
                    {
                        if (engine == null || !engine.Available) engine = new WindowsOcr();
                        unavailable = !engine.Available;
                        if (unavailable) continue;
                        string header = stamp + "|" + engine.Languages;
                        located = engine.ReadLines(request.Path);
                        lines = located.Select(line => line.Text).ToArray();
                        lock (cacheWrites)
                        {
                            if (!IsCurrent(request) || Stamp(request.Path) != stamp) continue;
                            try
                            {
                                Directory.CreateDirectory(directory);
                                AtomicFile.Write(cache, file => File.WriteAllLines(file,
                                    new[] { header }.Concat(lines), new UTF8Encoding(false)));
                                OcrRegionCache.Write(positions, header, located);
                            }
                            catch (Exception error) { FeatureLog.Write("ocr-cache", error.Message); }
                        }
                    }
                    if (lines != null && IsCurrent(request))
                    {
                        request.LocatedLines = located;
                        request.Lines = lines;
                        if (lines.Length != 0 || request.Finished) Interlocked.Exchange(ref changed, 1);
                    }
                }
                catch (Exception error)
                {
                    if (engine == null) unavailable = true;
                    FeatureLog.Write("ocr", error.Message);
                }
                finally
                {
                    request.Finished = true;
                    Interlocked.Decrement(ref pending);
                }
            }
        }

        private static string Stamp(string path)
        {
            var file = new FileInfo(path);
            if (!file.Exists) return null;
            return "1|" + file.Length.ToString(CultureInfo.InvariantCulture)
                + "|" + file.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private static string[] ReadCache(string path, string stamp)
        {
            if (!File.Exists(path)) return null;
            try
            {
                var lines = File.ReadAllLines(path, Encoding.UTF8);
                if (lines.Length != 0 && lines[0].StartsWith(stamp + "|", StringComparison.Ordinal))
                    return lines.Skip(1).ToArray();
            }
            catch (IOException error) { FeatureLog.Write("ocr-cache", error.Message); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("ocr-cache", error.Message); }
            return null;
        }

        public void Dispose()
        {
            closed = true;
            jobs.CompleteAdding();
        }
    }
}
