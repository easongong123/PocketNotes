using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace PocketNotes
{
    internal sealed class StartupRegistration
    {
        internal const string LaunchArgument = "--startup";
        internal static readonly StartupRegistration CurrentUser =
            new StartupRegistration(Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify));

        private readonly string folder;

        internal StartupRegistration(string folder) { this.folder = folder; }

        private string ShortcutPath()
        {
            if (String.IsNullOrEmpty(folder)) throw new InvalidOperationException(Ui.T("无法设置开机自启动。"));
            return Path.Combine(folder, "PocketNotes.lnk");
        }

        internal byte[] Read()
        {
            try { return File.ReadAllBytes(ShortcutPath()); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        internal void Write(byte[] contents)
        {
            string path = ShortcutPath();
            if (contents == null)
            {
                try { File.Delete(path); }
                catch (DirectoryNotFoundException) { }
                return;
            }
            Directory.CreateDirectory(folder);
            AtomicFile.Write(path, temporary => File.WriteAllBytes(temporary, contents));
        }

        internal static bool SameContents(byte[] first, byte[] second)
        {
            return first == second || (first != null && second != null && first.SequenceEqual(second));
        }

        internal static byte[] CreateLink(string executable)
        {
            string temporary = Path.Combine(Path.GetTempPath(), "PocketNotes-startup-" + Guid.NewGuid().ToString("N") + ".lnk");
            object instance = new ShellLink();
            try
            {
                var link = (IShellLink)instance;
                link.SetPath(executable);
                link.SetWorkingDirectory(Path.GetDirectoryName(executable));
                link.SetArguments(LaunchArgument);
                ((IPersistFile)instance).Save(temporary, false);
                return File.ReadAllBytes(temporary);
            }
            finally
            {
                Marshal.FinalReleaseComObject(instance);
                try { File.Delete(temporary); }
                catch (IOException error) { FeatureLog.Write("startup-setting", error.GetType().Name); }
                catch (UnauthorizedAccessException error) { FeatureLog.Write("startup-setting", error.GetType().Name); }
            }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLink
        {
            // Unused methods retain their slots before the setters used below.
            void GetPath();
            void GetIDList();
            void SetIDList();
            void GetDescription();
            void SetDescription();
            void GetWorkingDirectory();
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
            void GetArguments();
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
            void GetHotkey();
            void SetHotkey();
            void GetShowCmd();
            void SetShowCmd();
            void GetIconLocation();
            void SetIconLocation();
            void SetRelativePath();
            void Resolve();
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }
    }
}
