using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace PocketNotes
{
    internal sealed class DocumentDraft
    {
        internal const int MaxBlocks = 200;
        internal const int MaxBody = 30000;
        internal const long MaxImages = 150L * 1024 * 1024;
        internal string Title = "";
        internal readonly List<DocumentBlock> Blocks = new List<DocumentBlock>();
        internal bool HasContent
        {
            get { return !String.IsNullOrWhiteSpace(Title) || Blocks.Any(b => b.Image != null || !String.IsNullOrWhiteSpace(b.Text)); }
        }

        internal void Save(string path)
        {
            AtomicFile.Write(path, temporary => {
                using (var file = File.Create(temporary))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                {
                    var root = new XElement("PocketNotesDocument", new XAttribute("version", 1), new XElement("Title", Title));
                    int number = 0;
                    foreach (var block in Blocks)
                    {
                        if (block.Image == null) { root.Add(new XElement("Text", block.Text)); continue; }
                        string entry = "images/" + (++number) + ".png";
                        DocumentPackage.Image(zip, entry, block.Image);
                        root.Add(new XElement("Screenshot", new XAttribute("entry", entry), block.Image.Name));
                    }
                    DocumentPackage.Xml(zip, "draft.xml", root);
                }
            });
        }

        internal static DocumentDraft Load(string path)
        {
            using (var file = File.OpenRead(path))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
            {
                if (zip.Entries.Count > MaxBlocks + 1) throw new InvalidDataException();
                var index = zip.GetEntry("draft.xml");
                if (index == null || index.Length > 30L * 1024 * 1024) throw new InvalidDataException();
                XElement root;
                using (var xml = XmlReader.Create(index.Open(), new XmlReaderSettings { CloseInput = true,
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 30L * 1024 * 1024 }))
                    root = XElement.Load(xml, LoadOptions.PreserveWhitespace);
                if (root.Name != "PocketNotesDocument" || (string)root.Attribute("version") != "1" || root.Element("Title") == null)
                    throw new InvalidDataException();
                var draft = new DocumentDraft { Title = (string)root.Element("Title") };
                if (draft.Title.Length > 180) throw new InvalidDataException();
                long imageBytes = 0;
                int imageCount = 0;
                foreach (var element in root.Elements().Where(x => x.Name != "Title"))
                {
                    if (draft.Blocks.Count >= MaxBlocks) throw new InvalidDataException();
                    if (element.Name == "Text" && element.Value.Length <= MaxBody)
                        draft.Blocks.Add(new DocumentBlock { Text = element.Value });
                    else if (element.Name == "Screenshot" && (string)element.Attribute("entry") == "images/" + (++imageCount) + ".png")
                    {
                        var asset = zip.GetEntry((string)element.Attribute("entry"));
                        if (asset == null || (imageBytes += asset.Length) > MaxImages) throw new InvalidDataException();
                        using (var data = asset.Open())
                            draft.Blocks.Add(new DocumentBlock { Image = DocumentImage.Read(data, asset.Length, element.Value) });
                    }
                    else throw new InvalidDataException();
                }
                return draft;
            }
        }
    }

    internal sealed class DocumentBlock
    {
        internal string Text = "";
        internal DocumentImage Image;
    }

    internal sealed class DocumentImage
    {
        internal readonly byte[] Data;
        internal readonly string Name;
        internal readonly Size Size;

        private DocumentImage(byte[] data, string name, Size size)
        {
            Data = data;
            Name = name.Length > 240 ? name.Substring(0, 240) : name;
            Size = size;
        }

        internal static DocumentImage FromNote(Storage storage, Note note)
        {
            using (var file = File.OpenRead(storage.ImagePath(note)))
                return Read(file, file.Length, Storage.OriginalImageName(note));
        }

        internal static DocumentImage Read(Stream source, long length, string name)
        {
            if (length < 24 || length > 60L * 1024 * 1024) throw new InvalidDataException();
            byte[] data = new byte[(int)length];
            int position = 0;
            while (position < data.Length)
            {
                int read = source.Read(data, position, data.Length - position);
                if (read == 0) throw new EndOfStreamException();
                position += read;
            }
            if (!data.Take(16).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 }))
                throw new InvalidDataException();
            int width = ReadDimension(data, 16), height = ReadDimension(data, 20);
            if (width < 1 || height < 1 || (long)width * height > 80000000) throw new InvalidDataException();
            using (var memory = new MemoryStream(data, false))
            using (var image = Image.FromStream(memory, true, true))
                if (image.Width != width || image.Height != height || image.RawFormat.Guid != ImageFormat.Png.Guid)
                    throw new InvalidDataException();
            return new DocumentImage(data, name ?? "", new Size(width, height));
        }

        private static int ReadDimension(byte[] data, int offset)
        {
            return (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];
        }

        internal SizeF Fit(float width, float height, float scale)
        {
            float ratio = Math.Min(scale, Math.Min(width / Size.Width, height / Size.Height));
            return new SizeF(Size.Width * ratio, Size.Height * ratio);
        }

        internal void Draw(Graphics graphics, RectangleF area)
        {
            using (var memory = new MemoryStream(Data, false))
            using (var image = Image.FromStream(memory)) graphics.DrawImage(image, area);
        }

        internal Bitmap Preview()
        {
            var size = System.Drawing.Size.Ceiling(Fit(660, 280, 1));
            var bitmap = new Bitmap(size.Width, size.Height);
            try
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    Draw(graphics, new Rectangle(Point.Empty, size));
                }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
    }

    internal static class DocumentPackage
    {
        private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace Content = "http://schemas.openxmlformats.org/package/2006/content-types";
        private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
        private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
        private static readonly XNamespace Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";

        internal static void Word(string path, DocumentDraft draft)
        {
            AtomicFile.Write(path, temporary => {
                using (var file = File.Create(temporary))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
                {
                    Xml(zip, "[Content_Types].xml", new XElement(Content + "Types",
                        new XElement(Content + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                        new XElement(Content + "Default", new XAttribute("Extension", "png"), new XAttribute("ContentType", "image/png")),
                        new XElement(Content + "Override", new XAttribute("PartName", "/word/document.xml"),
                            new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"))));
                    Xml(zip, "_rels/.rels", new XElement(Rel + "Relationships", Relationship("rId1", "officeDocument", "word/document.xml")));
                    var body = new XElement(W + "body");
                    var relationships = new XElement(Rel + "Relationships");
                    if (!String.IsNullOrWhiteSpace(draft.Title)) body.Add(Paragraph(draft.Title, true));
                    int number = 0;
                    foreach (var block in draft.Blocks)
                    {
                        if (block.Image == null)
                        {
                            if (block.Text.Length != 0) body.Add(Paragraph(block.Text, false));
                            continue;
                        }
                        string id = "rId" + (++number);
                        string asset = "media/image" + number + ".png";
                        relationships.Add(Relationship(id, "image", asset));
                        Image(zip, "word/" + asset, block.Image);
                        body.Add(Picture(block.Image, id, number));
                    }
                    body.Add(new XElement(W + "sectPr",
                        new XElement(W + "pgSz", Attr("w", 11906), Attr("h", 16838)),
                        new XElement(W + "pgMar", Attr("top", 1008), Attr("right", 1008), Attr("bottom", 1008), Attr("left", 1008),
                            Attr("header", 400), Attr("footer", 400), Attr("gutter", 0))));
                    Xml(zip, "word/document.xml", new XElement(W + "document", new XAttribute(XNamespace.Xmlns + "w", W),
                        new XAttribute(XNamespace.Xmlns + "r", R), new XAttribute(XNamespace.Xmlns + "wp", Wp),
                        new XAttribute(XNamespace.Xmlns + "a", A), new XAttribute(XNamespace.Xmlns + "pic", Pic), body));
                    if (number > 0) Xml(zip, "word/_rels/document.xml.rels", relationships);
                }
            });
        }

        private static XElement Relationship(string id, string type, string target)
        {
            return new XElement(Rel + "Relationship", new XAttribute("Id", id), new XAttribute("Type", R.NamespaceName + "/" + type),
                new XAttribute("Target", target));
        }

        private static XAttribute Attr(string local, object value) { return new XAttribute(W + local, value); }

        private static XElement Paragraph(string text, bool title)
        {
            var run = new XElement(W + "r", new XElement(W + "rPr",
                new XElement(W + "rFonts", Attr("ascii", "Calibri"), Attr("hAnsi", "Calibri"), Attr("eastAsia", "Microsoft YaHei")),
                title ? new XElement(W + "b") : null,
                new XElement(W + "sz", Attr("val", title ? 40 : 23)), new XElement(W + "szCs", Attr("val", title ? 40 : 23))));
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int index = 0; index < lines.Length; index++)
            {
                if (index > 0) run.Add(new XElement(W + "br"));
                var parts = lines[index].Split('\t');
                for (int part = 0; part < parts.Length; part++)
                {
                    if (part > 0) run.Add(new XElement(W + "tab"));
                    run.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), parts[part]));
                }
            }
            return new XElement(W + "p", new XElement(W + "pPr",
                title ? new XElement(W + "keepNext") : null,
                new XElement(W + "spacing", Attr("after", title ? 260 : 150))), run);
        }

        private static XElement Picture(DocumentImage image, string id, int number)
        {
            SizeF size = image.Fit(6.7f * 914400, 8.7f * 914400, 9525);
            var extent = new[] { new XAttribute("cx", Math.Max(1, (int)size.Width)), new XAttribute("cy", Math.Max(1, (int)size.Height)) };
            var picture = new XElement(Pic + "pic",
                new XElement(Pic + "nvPicPr", new XElement(Pic + "cNvPr", new XAttribute("id", number), new XAttribute("name", image.Name)),
                    new XElement(Pic + "cNvPicPr")),
                new XElement(Pic + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", id)),
                    new XElement(A + "stretch", new XElement(A + "fillRect"))),
                new XElement(Pic + "spPr", new XElement(A + "xfrm",
                    new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(A + "ext", extent)),
                    new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))));
            var inline = new XElement(Wp + "inline", new XElement(Wp + "extent", extent),
                new XElement(Wp + "docPr", new XAttribute("id", number), new XAttribute("name", "Screenshot " + number),
                    new XAttribute("descr", image.Name)),
                new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", Pic.NamespaceName), picture)));
            return new XElement(W + "p", new XElement(W + "pPr", new XElement(W + "spacing", Attr("after", 160)),
                new XElement(W + "jc", Attr("val", "center"))), new XElement(W + "r", new XElement(W + "drawing", inline)));
        }

        internal static void Xml(ZipArchive zip, string path, XElement data)
        {
            using (var stream = zip.CreateEntry(path, CompressionLevel.Optimal).Open())
            using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { NewLineHandling = NewLineHandling.Entitize }))
                data.Save(writer);
        }

        internal static void Image(ZipArchive zip, string path, DocumentImage image)
        {
            using (var stream = zip.CreateEntry(path, CompressionLevel.NoCompression).Open())
                stream.Write(image.Data, 0, image.Data.Length);
        }
    }
}
