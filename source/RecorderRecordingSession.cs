using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;

namespace PocketNotes.Recorder
{
    internal sealed class RecordingStats
    {
        internal double Seconds;
        internal long Bytes;
    }

    internal sealed class RecordingResult
    {
        internal bool Success;
        internal bool Cancelled;
        internal string Path;
        internal string PartialPath;
        internal string Error;
        internal bool Finalized;
        internal double Seconds;
        internal long Frames;
        internal long Bytes;
    }

    /// <summary>
    /// Captures and encodes on a dedicated thread. The MP4 is finalized before the file is moved into
    /// place, and a failed move never deletes the encoded result: the caller gets the partial path.
    /// </summary>
    internal sealed class RecordingSession : IDisposable
    {
        private readonly Rectangle region;
        private readonly int fps;
        private readonly int bitsPerSecond;
        private readonly bool showCursor;
        private readonly string finalPath;
        private readonly string partialPath;
        private readonly RecordingRecovery recovery;
        private readonly Stopwatch clock = new Stopwatch();
        private readonly object gate = new object();
        private Thread worker;
        private volatile bool stopRequested;
        private volatile bool paused;
        private long pausedMilliseconds;
        private long pauseStarted;
        private long frames;
        private bool disposed;

        internal event EventHandler<RecordingStats> Updated;
        internal event EventHandler<RecordingResult> Finished;

        internal RecordingSession(Rectangle region, int fps, int bitsPerSecond, bool showCursor, string finalPath,
            RecordingRecovery recovery)
        {
            this.region = region;
            this.fps = Math.Max(5, Math.Min(60, fps));
            this.bitsPerSecond = bitsPerSecond;
            this.showCursor = showCursor;
            this.finalPath = finalPath;
            this.recovery = recovery;
            this.partialPath = Path.Combine(Path.GetDirectoryName(finalPath),
                Path.GetFileNameWithoutExtension(finalPath) + "." + Guid.NewGuid().ToString("N").Substring(0, 12) + ".partial.mp4");
        }

        internal bool IsPaused { get { return paused; } }

        internal void Start()
        {
            if (worker != null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(finalPath));
            worker = new Thread(Loop);
            worker.IsBackground = true;
            worker.Name = "PocketRecorder capture";
            worker.Start();
        }

        internal void Stop()
        {
            stopRequested = true;
        }

        internal void TogglePause()
        {
            lock (gate)
            {
                if (!clock.IsRunning) return;
                if (paused)
                {
                    pausedMilliseconds += clock.ElapsedMilliseconds - pauseStarted;
                    paused = false;
                    FeatureLog.Write("record", "Resumed.");
                }
                else
                {
                    pauseStarted = clock.ElapsedMilliseconds;
                    paused = true;
                    FeatureLog.Write("record", "Paused.");
                }
            }
        }

        private long ElapsedMilliseconds()
        {
            lock (gate)
            {
                long value = clock.ElapsedMilliseconds - pausedMilliseconds;
                if (paused) value -= clock.ElapsedMilliseconds - pauseStarted;
                return Math.Max(0, value);
            }
        }

        private void Loop()
        {
            var result = new RecordingResult { Path = finalPath, PartialPath = partialPath };
            Mp4Writer writer = null;
            string failure = null;
            double seconds = 0;
            uint executionState = 0;
            bool preciseTimer = false;
            string marker = null;
            try
            {
                marker = recovery.Track(partialPath);
                executionState = RecorderNative.KeepAwake();
                if (executionState == 0) FeatureLog.Write("recording", "Could not request display/system wakefulness.");
                preciseTimer = RecorderNative.timeBeginPeriod(1) == 0;
                using (PhysicalDesktop.Enter())
                using (var capture = new ScreenCapture(region))
                {
                    writer = new Mp4Writer(partialPath, region.Width, region.Height, fps, bitsPerSecond);
                    // Let the main window finish hiding and the control bar settle.
                    Thread.Sleep(220);
                    lock (gate)
                    {
                        paused = false;
                        pausedMilliseconds = 0;
                        pauseStarted = 0;
                        clock.Start();
                    }
                    double interval = 1000.0 / fps;
                    long lastTime = -1;
                    double nextFrame = 0;
                    while (!stopRequested)
                    {
                        if (paused)
                        {
                            Thread.Sleep(15);
                            continue;
                        }
                        long now = ElapsedMilliseconds();
                        if (now + 1 < nextFrame)
                        {
                            Thread.Sleep(1);
                            continue;
                        }
                        capture.Capture(showCursor);
                        Bitmap frame = capture.Frame;
                        long time = now;
                        if (time <= lastTime) time = lastTime + 1;
                        long duration = Math.Max(1, lastTime < 0 ? (long)Math.Round(interval) : time - lastTime);
                        var data = frame.LockBits(new Rectangle(0, 0, frame.Width, frame.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                        try
                        {
                            writer.WriteFrame(data.Scan0, data.Stride, time, duration);
                        }
                        finally
                        {
                            frame.UnlockBits(data);
                        }
                        lastTime = time;
                        frames++;
                        nextFrame += interval;
                        if (now > nextFrame + interval * 2) nextFrame = now + interval;
                        if ((frames % 8) == 0) Report();
                    }
                    if (frames == 0) { result.Cancelled = true; return; }
                    clock.Stop();
                    seconds = ElapsedMilliseconds() / 1000.0;
                    writer.Complete();
                    result.Finalized = frames != 0;
                    writer.Dispose();
                    writer = null;
                    File.Move(partialPath, finalPath);
                    result.Success = true;
                }
            }
            catch (Exception error)
            {
                failure = error.Message;
                FeatureLog.Write("record", "录制失败：" + error);
                if (writer != null)
                {
                    try { writer.Complete(); result.Finalized = frames != 0; }
                    catch (Exception finalizeError) { FeatureLog.Write("record", "补写 MP4 失败：" + finalizeError.Message); }
                    writer.Dispose();
                    writer = null;
                }
            }
            finally
            {
                if (preciseTimer) RecorderNative.timeEndPeriod(1);
                RecorderNative.RestoreExecutionState(executionState);
                clock.Stop();
                if (writer != null) writer.Dispose();
                result.Frames = frames;
                result.Seconds = seconds;
                result.Error = failure;
                result.Bytes = SizeOf(result.Success ? finalPath : partialPath);
                if (!result.Success && !result.Finalized && (frames == 0 || result.Bytes == 0))
                {
                    TryDelete(partialPath);
                    result.PartialPath = null;
                }
                if (result.Success || result.PartialPath == null) recovery.Forget(marker);
                if (!result.Cancelled)
                    FeatureLog.Write("record", result.Success
                        ? string.Format("保存完成：{0}（{1:0.0} 秒，{2} 帧，{3:0.0} MB）", finalPath, seconds, frames, result.Bytes / 1048576.0)
                        : "录制中止：" + failure);
                var handler = Finished;
                if (handler != null) handler(this, result);
            }
        }

        private void Report()
        {
            var handler = Updated;
            if (handler == null) return;
            var stats = new RecordingStats
            {
                Seconds = ElapsedMilliseconds() / 1000.0,
                Bytes = SizeOf(partialPath)
            };
            handler(this, stats);
        }

        private static long SizeOf(string path)
        {
            try
            {
                var file = new FileInfo(path);
                return file.Exists ? file.Length : 0;
            }
            catch (IOException)
            {
                return 0;
            }
            catch (UnauthorizedAccessException)
            {
                return 0;
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            stopRequested = true;
            if (worker != null)
            {
                try { worker.Join(5000); }
                catch (ThreadStateException) { }
                worker = null;
            }
        }
    }
}
