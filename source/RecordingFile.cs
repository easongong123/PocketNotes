using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading;

namespace PocketNotes
{
    internal sealed class RecordingFrame
    {
        internal string Path;
        internal int Milliseconds;
    }

    internal static class RecordingFile
    {
        internal static void SaveGif(string path, Size size, IList<RecordingFrame> frames, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            AtomicFile.Write(path, delegate(string temporary) {
                using (var file = File.Create(temporary))
                using (var output = new BinaryWriter(file))
                {
                    output.Write(Encoding.ASCII.GetBytes("GIF89a"));
                    output.Write((ushort)size.Width);
                    output.Write((ushort)size.Height);
                    output.Write(new byte[] { 0x70, 0, 0, 0x21, 0xFF, 11 });
                    output.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
                    output.Write(new byte[] { 3, 1, 0, 0, 0 });
                    int elapsed = 0, encoded = 0;
                    foreach (RecordingFrame frame in frames)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        elapsed += frame.Milliseconds;
                        int delay = Math.Max(1, (elapsed + 5) / 10 - encoded);
                        WriteGifFrame(output, frame, delay);
                        encoded += delay;
                    }
                    cancellation.ThrowIfCancellationRequested();
                    output.Write((byte)0x3B);
                }
            });
        }

        private static void WriteGifFrame(BinaryWriter output, RecordingFrame frame, int delay)
        {
            using (var image = Image.FromFile(frame.Path))
            using (var memory = new MemoryStream())
            using (var reader = new BinaryReader(memory))
            {
                image.Save(memory, ImageFormat.Gif);
                memory.Position = 10;
                byte packed = reader.ReadByte();
                memory.Position = 13;
                int paletteSize = packed & 7;
                byte[] palette = (packed & 0x80) == 0 ? null : reader.ReadBytes(3 << (paletteSize + 1));
                int section = reader.ReadByte();
                while (section == 0x21)
                {
                    reader.ReadByte();
                    int length;
                    while ((length = reader.ReadByte()) != 0) memory.Position += length;
                    section = reader.ReadByte();
                }

                if (section != 0x2C) throw new InvalidDataException("Missing GIF image descriptor.");
                byte[] dimensions = reader.ReadBytes(8);
                byte imageFlags = reader.ReadByte();
                if ((imageFlags & 0x80) != 0)
                {
                    paletteSize = imageFlags & 7;
                    palette = reader.ReadBytes(3 << (paletteSize + 1));
                }
                if (palette == null) throw new InvalidDataException("Missing GIF palette.");

                output.Write(new byte[] { 0x21, 0xF9, 4, 4 });
                output.Write((ushort)delay);
                output.Write(new byte[] { 0, 0, 0x2C });
                output.Write(dimensions);
                output.Write((byte)(0x80 | (imageFlags & 0x40) | paletteSize));
                output.Write(palette);
                output.Write(reader.ReadByte());
                int count;
                while ((count = reader.ReadByte()) != 0)
                {
                    output.Write((byte)count);
                    output.Write(reader.ReadBytes(count));
                }
                output.Write((byte)0);
            }
        }

    }
}

