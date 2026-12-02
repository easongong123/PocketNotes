using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace PocketNotes
{
    internal sealed partial class AnnotationDialog
    {
        private const int MaxLayerPoints = 2000000;
        internal string SavedLayerHash { get; set; }
        internal string LayerLoadWarning { get; set; }
        internal bool HasDestructiveMarks
        {
            get { return marks.Any(mark => IsDestructiveTool(mark.Tool)); }
        }

        internal bool CanSaveLayers
        {
            get { return marks.Count != 0 && !HasDestructiveMarks; }
        }

        internal void WriteLayers(ZipArchive archive)
        {
            using (var stream = archive.CreateEntry("base.png", CompressionLevel.NoCompression).Open())
            using (var encoded = new MemoryStream())
            {
                BaseImage.Save(encoded, ImageFormat.Png);
                encoded.Position = 0;
                encoded.CopyTo(stream);
            }
            using (var writer = new BinaryWriter(archive.CreateEntry("marks.bin", CompressionLevel.Optimal).Open()))
            {
                writer.Write(1);
                writer.Write(marks.Count);
                int points = 0;
                foreach (var mark in marks)
                {
                    points += mark.Path.Length;
                    if (points > MaxLayerPoints) throw new IOException("Annotation point limit.");
                    writer.Write((byte)mark.Tool);
                    writer.Write(mark.Color.ToArgb());
                    writer.Write(mark.Strength);
                    writer.Write(mark.Number);
                    writer.Write(mark.Text ?? "");
                    writer.Write(mark.Path.Length);
                    foreach (var point in mark.Path) { writer.Write(point.X); writer.Write(point.Y); }
                }
            }
        }

        internal void ReadLayers(ZipArchive archive)
        {
            var records = archive.GetEntry("marks.bin");
            var source = archive.GetEntry("base.png");
            if (records == null || source == null || records.Length > 24L * 1024 * 1024 || source.Length > 100L * 1024 * 1024)
                throw new InvalidDataException();
            Bitmap parent = null;
            try
            {
                using (var stream = source.Open())
                using (var buffer = new MemoryStream())
                {
                    stream.CopyTo(buffer);
                    buffer.Position = 0;
                    using (var image = Image.FromStream(buffer, true, true))
                    {
                        if (image.Size != edited.Size) throw new InvalidDataException();
                        parent = new Bitmap(image);
                    }
                }
                var next = new List<Mark>();
                using (var reader = new BinaryReader(records.Open()))
                {
                    if (reader.ReadInt32() != 1) throw new InvalidDataException();
                    int count = reader.ReadInt32(), total = 0;
                    if (count < 1 || count > 100000) throw new InvalidDataException();
                    for (int i = 0; i < count; i++)
                    {
                        var tool = (AnnotationTool)reader.ReadByte();
                        if (tool < AnnotationTool.Arrow || tool > AnnotationTool.Text || tool == AnnotationTool.Mosaic)
                            throw new InvalidDataException();
                        var mark = new Mark { Tool = tool, Color = Color.FromArgb(reader.ReadInt32()),
                            Strength = reader.ReadInt32(), Number = reader.ReadInt32(), Text = reader.ReadString() };
                        int length = reader.ReadInt32();
                        if (length < 1 || length > MaxLayerPoints - total || mark.Strength < 0 || mark.Strength > 100
                            || mark.Number < 0 || mark.Number > 1000000 || mark.Text.Length > 160
                            || (tool == AnnotationTool.Number && mark.Number == 0)
                            || (tool == AnnotationTool.Text && mark.Text.Length == 0)) throw new InvalidDataException();
                        total += length;
                        mark.Path = new Point[length];
                        for (int p = 0; p < length; p++)
                        {
                            var point = new Point(reader.ReadInt32(), reader.ReadInt32());
                            if (point.X < 0 || point.Y < 0 || point.X >= parent.Width || point.Y >= parent.Height)
                                throw new InvalidDataException();
                            mark.Path[p] = point;
                        }
                        next.Add(mark);
                    }
                }
                layerOriginal = parent;
                RenderLayers(next);
                openingMarks = next.ToArray();
                UpdateHistory();
                parent = null;
            }
            finally
            {
                if (parent != null) { layerOriginal = null; parent.Dispose(); }
            }
        }
    }

    internal sealed partial class Storage
    {
        private string AnnotationPath(string id)
        {
            return IntegrationPath(Path.Combine("annotation-layers", Guid.ParseExact(id, "N").ToString("N") + ".zip"));
        }

        internal void RemoveAnnotationLayers(string id)
        {
            string path = AnnotationPath(id);
            try
            {
                File.Delete(path);
                File.Delete(path + ".cleanup");
            }
            catch (DirectoryNotFoundException) { }
        }

        internal void SaveAnnotatedImage(Note note, Bitmap result, bool discardLayers, string openedLayerHash)
        {
            FileStream layers = null;
            bool deletePending = false;
            try
            {
                AtomicFile.Write(ImagePath(note), temp => {
                    result.Save(temp, ImageFormat.Png);
                    if (!discardLayers) return;
                    bool layerChanged;
                    try
                    {
                        layers = OpenAnnotationLayersForDeletion(AnnotationPath(note.Id));
                        if (layers == null) return;
                        layerChanged = openedLayerHash == null || HashLayerFile(layers) != openedLayerHash;
                        if (!layerChanged)
                        {
                            // Hold this exact file until PNG replacement finishes, and cancel deletion if it fails.
                            SetLayerDeletion(layers.SafeFileHandle, true);
                            deletePending = true;
                        }
                    }
                    catch (Exception error)
                    {
                        if (!(error is IOException) && !(error is UnauthorizedAccessException)) throw;
                        throw new IOException(Ui.T("无法清理旧标注图层，原图未覆盖。请关闭占用文件的程序后重试。"), error);
                    }
                    if (layerChanged)
                        throw new IOException(Ui.T("旧标注图层在编辑期间已变化。请另存副本来保存新的标注。"));
                });
            }
            catch (Exception error)
            {
                if (deletePending)
                {
                    try { SetLayerDeletion(layers.SafeFileHandle, false); }
                    catch (IOException rollbackError) { throw new AggregateException(error.Message, error, rollbackError); }
                }
                throw;
            }
            finally { if (layers != null) layers.Dispose(); }
        }

        private static FileStream OpenAnnotationLayersForDeletion(string path)
        {
            const uint readAndDelete = 0x80000000u | 0x00010000u;
            const uint openExisting = 3;
            var handle = CreateFile(path, readAndDelete, 0, IntPtr.Zero, openExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (error == 2 || error == 3) return null;
                var cause = new Win32Exception(error);
                throw new IOException(cause.Message, cause);
            }
            try { return new FileStream(handle, FileAccess.Read); }
            catch { handle.Dispose(); throw; }
        }

        private static void SetLayerDeletion(SafeFileHandle handle, bool delete)
        {
            const int fileDispositionInfo = 4;
            byte flag = delete ? (byte)1 : (byte)0;
            if (!SetFileInformationByHandle(handle, fileDispositionInfo, ref flag, 1))
            {
                var error = new Win32Exception();
                throw new IOException(error.Message, error);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass,
            ref byte information, uint informationSize);

        internal string TryReadAnnotationLayers(Note note, AnnotationDialog dialog)
        {
            string path = AnnotationPath(note.Id);
            try
            {
                if (!File.Exists(path) && !Directory.Exists(Path.GetDirectoryName(path))) return null;
                using (var file = File.OpenRead(path))
                {
                    string currentHash = HashAnnotationImage(note);
                    using (var archive = new ZipArchive(file, ZipArchiveMode.Read, true))
                    {
                        var hash = archive.GetEntry("png-hash.txt");
                        if (hash == null || hash.Length > 70) throw new InvalidDataException();
                        using (var reader = new StreamReader(hash.Open()))
                            if (reader.ReadToEnd() != currentHash)
                                return Ui.T("图片和旧标注图层不匹配。旧图层已保留。请另存副本来保存新的标注。");
                        dialog.ReadLayers(archive);
                    }
                    dialog.SavedLayerHash = HashLayerFile(file);
                    return null;
                }
            }
            catch (FileNotFoundException error)
            {
                if (String.Equals(error.FileName, path, StringComparison.OrdinalIgnoreCase)) return null;
                FeatureLog.Write("annotation-layers", error.GetType().Name);
            }
            catch (Exception error) { FeatureLog.Write("annotation-layers", error.GetType().Name); }
            return Ui.T("旧标注图层暂时无法读取或清理。旧图层已保留。请另存副本来保存新的标注。");
        }

        private static string HashLayerFile(Stream file)
        {
            file.Position = 0;
            using (var hash = SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(file));
        }

        internal bool TryWriteAnnotationLayers(Note note, AnnotationDialog dialog)
        {
            try
            {
                if (!dialog.CanSaveLayers) { RemoveAnnotationLayers(note.Id); return true; }
                string path = AnnotationPath(note.Id);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string hash = HashAnnotationImage(note);
                AtomicFile.Write(path, temp => {
                    using (var file = File.Create(temp))
                    using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
                    {
                        using (var writer = new StreamWriter(archive.CreateEntry("png-hash.txt").Open())) writer.Write(hash);
                        dialog.WriteLayers(archive);
                    }
                });
                File.Delete(path + ".cleanup");
                return true;
            }
            catch (Exception error) { FeatureLog.Write("annotation-layers", error.GetType().Name); return false; }
        }

        private string HashAnnotationImage(Note note)
        {
            using (var hash = SHA256.Create())
            using (var file = File.OpenRead(ImagePath(note)))
                return Convert.ToBase64String(hash.ComputeHash(file));
        }
    }
}
