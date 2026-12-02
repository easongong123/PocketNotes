using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PocketNotes
{
    internal static class AppIcon
    {
        internal const string Cactus = "cactus";
        internal const string Galaxy = "galaxy";
        private static string current = Cactus;
        private static readonly Lazy<Icon> cactusWindow = new Lazy<Icon>(() => Load(SystemInformation.IconSize, Cactus));
        private static readonly Lazy<Icon> cactusTray = new Lazy<Icon>(() => Load(SystemInformation.SmallIconSize, Cactus));
        private static readonly Lazy<Icon> galaxyWindow = new Lazy<Icon>(() => Load(SystemInformation.IconSize, Galaxy));
        private static readonly Lazy<Icon> galaxyTray = new Lazy<Icon>(() => Load(SystemInformation.SmallIconSize, Galaxy));
        private static readonly Lazy<Icon> recordingTray = new Lazy<Icon>(CreateRecordingTray);

        internal static Icon Window { get { return (current == Galaxy ? galaxyWindow : cactusWindow).Value; } }
        internal static Icon Tray { get { return (current == Galaxy ? galaxyTray : cactusTray).Value; } }
        internal static Icon RecordingTray { get { return recordingTray.Value; } }

        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

        private static Icon CreateRecordingTray()
        {
            using (var bitmap = new Bitmap(16, 16))
            using (var graphics = Graphics.FromImage(bitmap))
            using (var red = new SolidBrush(Color.FromArgb(207, 39, 60)))
            {
                graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                graphics.FillEllipse(red, 1, 1, 14, 14);
                graphics.FillRectangle(Brushes.White, 5, 5, 6, 6);
                IntPtr icon = bitmap.GetHicon();
                try { return (Icon)Icon.FromHandle(icon).Clone(); }
                finally { DestroyIcon(icon); }
            }
        }

        internal static string Normalize(string value) { return value == Galaxy ? Galaxy : Cactus; }
        internal static void Select(string value) { current = Normalize(value); }

        internal static Icon Load(Size size, string selection = Cactus)
        {
            string name = selection == Galaxy ? "PocketNotes.Galaxy.ico" : "PocketNotes.App.ico";
            using (var resource = typeof(AppIcon).Assembly.GetManifestResourceStream(name))
                return resource == null ? (Icon)SystemIcons.Application.Clone() : new Icon(resource, size);
        }
    }

    internal static class GalaxyAnimation
    {
        internal const int FrameMilliseconds = 84;
        private const int FrameCount = 224;
        private static readonly Lazy<ZipArchive> frames = new Lazy<ZipArchive>(() => new ZipArchive(
            typeof(GalaxyAnimation).Assembly.GetManifestResourceStream("PocketNotes.Galaxy.frames.zip"), ZipArchiveMode.Read));
        private static Bitmap currentFrame;
        private static int currentIndex = -1;

        internal static void Draw(Graphics graphics, RectangleF target, long milliseconds)
        {
            int frame = (int)(milliseconds / FrameMilliseconds % FrameCount);
            if (frame != currentIndex)
            {
                var entry = frames.Value.GetEntry(frame.ToString(CultureInfo.InvariantCulture) + ".png");
                using (var stream = entry.Open())
                using (var bitmap = new Bitmap(stream))
                {
                    var next = bitmap.Clone(new Rectangle(Point.Empty, bitmap.Size), PixelFormat.Format32bppPArgb);
                    if (currentFrame != null) currentFrame.Dispose();
                    currentFrame = next;
                    currentIndex = frame;
                }
            }
            graphics.DrawImage(currentFrame, target, new RectangleF(PointF.Empty, currentFrame.Size), GraphicsUnit.Pixel);
        }
    }
}
