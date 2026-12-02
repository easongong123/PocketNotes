using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed class CommandLine
    {
        internal const int Limit = 1024 * 1024;
        internal const byte Capture = 1, AddText = 2, Help = 3;
        internal readonly byte Kind;
        internal readonly string Text;
        internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal CommandLine(byte kind, string text = "") { Kind = kind; Text = text; }

        [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int handle);
        [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern bool AttachConsole(uint processId);

        internal static CommandLine Parse(string[] args)
        {
            if (args.Length == 0) return null;
            if (args.Length == 1 && (args[0] == "--help" || args[0] == "-h")) return new CommandLine(Help);
            if (args.Length == 1 && args[0] == "--capture") return new CommandLine(Capture);
            if (args.Length == 1 && args[0] == "--stdin") return new CommandLine(AddText, ReadInput());
            if (args.Length >= 2 && args[0] == "--add-text") return new CommandLine(AddText, String.Join(" ", args, 1, args.Length - 1));
            throw new ArgumentException("Usage: PocketNotes.exe [--capture | --add-text TEXT | --stdin | --help]");
        }

        private static string ReadInput()
        {
            using (var reader = new StreamReader(Console.OpenStandardInput(), Utf8, true))
            {
                var text = new StringBuilder();
                var block = new char[4096];
                int read;
                while ((read = reader.Read(block, 0, block.Length)) != 0)
                {
                    if (text.Length + read > Limit) throw new InvalidDataException("Input is too large.");
                    text.Append(block, 0, read);
                }
                return text.ToString().TrimEnd('\r', '\n');
            }
        }

        internal void Validate()
        {
            if (Kind == AddText && (String.IsNullOrWhiteSpace(Text) || Utf8.GetByteCount(Text) > Limit))
                throw new ArgumentException("Text must be nonempty and at most 1 MiB of UTF-8.");
            if (Kind == AddText) System.Xml.XmlConvert.VerifyXmlChars(Text);
        }

        internal static void WriteConsole(string message, bool error)
        {
            int handle = error ? -12 : -11;
            if (GetFileType(GetStdHandle(handle)) == 0) AttachConsole(UInt32.MaxValue);
            var stream = error ? Console.OpenStandardError() : Console.OpenStandardOutput();
            var data = Utf8.GetBytes(message + Environment.NewLine);
            try { stream.Write(data, 0, data.Length); stream.Flush(); }
            catch (IOException) { }
        }
    }

    internal sealed class CommandInbox : IDisposable
    {
        private static readonly TimeSpan RequestLifetime = TimeSpan.FromSeconds(8);
        private readonly MainWindow window;
        private readonly string directory;
        private readonly System.Windows.Forms.Timer timer;
        private DateTime nextCleanup;
        private bool handling;

        internal CommandInbox(MainWindow window, string directory)
        {
            this.window = window;
            this.directory = directory;
            Directory.CreateDirectory(directory);
            timer = new System.Windows.Forms.Timer { Interval = 200 };
            timer.Tick += Receive;
            timer.Start();
        }

        internal static string PathFor(string library)
        {
            using (var process = Process.GetCurrentProcess())
                return Path.Combine(library, "commands-v1-" + process.SessionId);
        }

        internal static int Send(string directory, CommandLine command)
        {
            command.Validate();
            Directory.CreateDirectory(directory);
            string name = Path.Combine(directory, Guid.NewGuid().ToString("N"));
            string request = name + ".request", reply = name + ".reply";
            var wait = Stopwatch.StartNew();
            try
            {
                AtomicFile.Write(request, path => {
                    using (var stream = File.Create(path))
                    {
                        stream.WriteByte(command.Kind);
                        byte[] payload = CommandLine.Utf8.GetBytes(command.Text);
                        stream.Write(payload, 0, payload.Length);
                    }
                });
                while (wait.Elapsed < RequestLifetime)
                {
                    if (File.Exists(reply))
                        using (var stream = File.OpenRead(reply)) return stream.ReadByte();
                    Thread.Sleep(40);
                }
                throw new TimeoutException();
            }
            finally { Remove(request); Remove(reply); }
        }

        private void Receive(object sender, EventArgs e)
        {
            if (handling) return;
            handling = true;
            try
            {
                DateTime now = DateTime.UtcNow;
                if (now >= nextCleanup)
                {
                    nextCleanup = now.AddMinutes(5);
                    foreach (string path in Directory.EnumerateFiles(directory))
                    {
                        string extension = Path.GetExtension(path);
                        if ((extension == ".request" || extension == ".reply" || extension == ".tmp")
                            && now - File.GetLastWriteTimeUtc(path) > TimeSpan.FromMinutes(1)) Remove(path);
                    }
                }
                int processed = 0;
                foreach (string path in Directory.EnumerateFiles(directory, "*.request"))
                {
                    Guid id;
                    if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out id)) ReceiveRequest(path);
                    if (++processed >= 8) break;
                }
            }
            catch (IOException error) { FeatureLog.Write("cli", error.GetType().Name); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("cli", error.GetType().Name); }
            finally { handling = false; }
        }

        private void ReceiveRequest(string path)
        {
            DateTime lastWrite = File.GetLastWriteTimeUtc(path);
            int status = 2;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete, 4096, FileOptions.DeleteOnClose))
                using (var reader = new BinaryReader(stream))
                {
                    if (DateTime.UtcNow - lastWrite >= RequestLifetime) return;
                    if (stream.Length < 1 || stream.Length > CommandLine.Limit + 1) return;
                    byte kind = reader.ReadByte();
                    string text = CommandLine.Utf8.GetString(reader.ReadBytes((int)stream.Length - 1));
                    status = window.RunCliCommand(new CommandLine(kind, text));
                }
            }
            catch (FileNotFoundException) { return; }
            catch (Exception error) { FeatureLog.Write("cli", error.GetType().Name); }
            AtomicFile.Write(Path.ChangeExtension(path, ".reply"), reply => File.WriteAllBytes(reply, new[] { (byte)status }));
        }

        private static void Remove(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void Dispose() { timer.Dispose(); }
    }

    internal sealed partial class MainWindow
    {
        internal int RunCliCommand(CommandLine command)
        {
            if (!CanRunDesktopCommand() || paletteOpen) return 3;
            command.Validate();
            if (command.Kind == CommandLine.AddText) return AddCliText(command.Text) ? 0 : 1;
            if (command.Kind == CommandLine.Capture) { StartCapture(); return 0; }
            return 2;
        }

        internal bool AddCliText(string text)
        {
            return AddNotes(new[] { new Note { Text = text, Kind = KindOf(text) } }, quiet: true);
        }
    }
}
