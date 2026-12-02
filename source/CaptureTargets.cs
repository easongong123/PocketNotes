using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PocketNotes
{
    internal sealed class CaptureTargets
    {
        private const uint ExtendedFrameBounds = 9, Cloaked = 14;
        private readonly Target[] windows;

        internal CaptureTargets(Rectangle[] windows)
        {
            this.windows = Array.ConvertAll(windows, bounds => new Target { Bounds = bounds });
        }

        private CaptureTargets(Target[] windows) { this.windows = windows; }

        internal sealed class Target
        {
            internal Rectangle Bounds;
            internal string Title;
            internal uint ProcessId;

            internal string ApplicationName()
            {
                if (ProcessId == 0) return "";
                try { using (var process = Process.GetProcessById((int)ProcessId)) return process.ProcessName; }
                catch (ArgumentException) { return ""; }
                catch (InvalidOperationException) { return ""; }
                catch (System.ComponentModel.Win32Exception) { return ""; }
            }
        }

        internal static CaptureTargets Read(Rectangle screen)
        {
            var windows = new List<Target>();
            var className = new StringBuilder(256);
            var title = new StringBuilder(513);
            EnumWindows(delegate(IntPtr window, IntPtr unused) {
                if (!IsWindowVisible(window) || IsIconic(window)) return true;
                int cloaked;
                if (DwmGetWindowAttribute(window, Cloaked, out cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
                className.Clear();
                GetClassName(window, className, className.Capacity);
                switch (className.ToString())
                {
                    case "Progman":
                    case "WorkerW":
                    case "Shell_TrayWnd":
                    case "Shell_SecondaryTrayWnd":
                    case "Windows.UI.Core.CoreWindow":
                        return true;
                }
                WindowRect rect;
                if (DwmGetWindowAttribute(window, ExtendedFrameBounds, out rect, Marshal.SizeOf(typeof(WindowRect))) != 0
                    && !GetWindowRect(window, out rect)) return true;
                var bounds = Rectangle.Intersect(rect.Bounds, screen);
                if (bounds.Width < 2 || bounds.Height < 2) return true;
                bounds.Offset(-screen.X, -screen.Y);
                uint process;
                GetWindowThreadProcessId(window, out process);
                title.Clear();
                GetWindowText(window, title, title.Capacity);
                windows.Add(new Target { Bounds = bounds, Title = CleanTitle(title), ProcessId = process });
                return true;
            }, IntPtr.Zero);
            return new CaptureTargets(windows.ToArray());
        }

        private static string CleanTitle(StringBuilder raw)
        {
            var title = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char value = raw[i];
                if (Char.IsHighSurrogate(value) && i + 1 < raw.Length && Char.IsLowSurrogate(raw[i + 1]))
                {
                    title.Append(value).Append(raw[++i]);
                }
                else if (System.Xml.XmlConvert.IsXmlChar(value)) title.Append(value);
            }
            return title.ToString().Trim();
        }

        internal Rectangle At(Point point, Rectangle display)
        {
            // The initial list follows desktop stacking order, captured before the overlay is visible.
            var target = WindowAt(point);
            if (target != null) return target.Bounds;
            return display.Contains(point) ? display : Rectangle.Empty;
        }

        internal Target WindowAt(Point point)
        {
            foreach (var window in windows)
                if (window.Bounds.Contains(point)) return window;
            return null;
        }

        internal Point Snap(Point point, int tolerance)
        {
            int x = point.X, y = point.Y, dx = tolerance + 1, dy = tolerance + 1;
            foreach (var window in windows)
            {
                var bounds = window.Bounds;
                if (point.Y >= bounds.Top - tolerance && point.Y <= bounds.Bottom + tolerance)
                {
                    SnapEdge(point.X, bounds.Left, ref x, ref dx);
                    SnapEdge(point.X, bounds.Right, ref x, ref dx);
                }
                if (point.X >= bounds.Left - tolerance && point.X <= bounds.Right + tolerance)
                {
                    SnapEdge(point.Y, bounds.Top, ref y, ref dy);
                    SnapEdge(point.Y, bounds.Bottom, ref y, ref dy);
                }
            }
            return new Point(x, y);
        }

        private static void SnapEdge(int value, int edge, ref int result, ref int distance)
        {
            int delta = Math.Abs(value - edge);
            if (delta >= distance) return;
            result = edge;
            distance = delta;
        }

        internal Target WindowFor(Rectangle region)
        {
            if (region.Width <= 0 || region.Height <= 0) return null;
            long total = (long)region.Width * region.Height;
            using (var uncovered = new Region(region))
            using (var identity = new Matrix())
            {
                foreach (var window in windows)
                {
                    var overlap = Rectangle.Intersect(window.Bounds, region);
                    if (overlap.Width <= 0 || overlap.Height <= 0) continue;
                    if ((long)overlap.Width * overlap.Height * 5 >= total * 4)
                    {
                        long visible = 0;
                        using (var candidate = uncovered.Clone())
                        {
                            candidate.Intersect(overlap);
                            foreach (var scan in candidate.GetRegionScans(identity))
                                visible += (long)scan.Width * (long)scan.Height;
                        }
                        if (visible * 5 >= total * 4) return window;
                    }
                    // Subtract windows above the next candidate in stacking order.
                    uncovered.Exclude(overlap);
                }
            }
            return null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowRect
        {
            public int Left, Top, Right, Bottom;
            public Rectangle Bounds { get { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
        }

        private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out WindowRect bounds);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder title, int capacity);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, uint attribute, out int value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, uint attribute, out WindowRect value, int size);
    }
}
