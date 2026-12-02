using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace PocketNotes
{
    internal static class FeatureLog
    {
        private const long MaximumLogBytes = 2 * 1024 * 1024;
        private static readonly object FileLock = new object();

        internal static void Write(string feature, string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + feature + "] " + message;
            // Diagnostic output must not turn an already committed operation into a failure.
            try { Console.WriteLine(line); }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            try { Trace.WriteLine(line); }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            lock (FileLock)
            {
                try
                {
                    string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PocketNotes");
                    Directory.CreateDirectory(root);
                    string path = Path.Combine(root, "features.log");
                    if (File.Exists(path) && new FileInfo(path).Length >= MaximumLogBytes)
                    {
                        string previous = Path.Combine(root, "features.previous.log");
                        if (File.Exists(previous)) File.Delete(previous);
                        File.Move(path, previous);
                    }
                    File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal static class AtomicFile
    {
        internal static void Write(string path, Action<string> write, bool overwrite = true)
        {
            string temporary = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                write(temporary);
                if (overwrite && File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    try { File.Delete(temporary); }
                    catch (IOException error) { FeatureLog.Write("files", error.Message); }
                    catch (UnauthorizedAccessException error) { FeatureLog.Write("files", error.Message); }
                }
            }
        }
    }
}
