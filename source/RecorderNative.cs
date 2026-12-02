using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace PocketNotes.Recorder
{
    internal static class RecorderNative
    {
        private const uint Continuous = 0x80000000, SystemRequired = 1, DisplayRequired = 2;

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint state);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point point);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr window, uint flags);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        [DllImport("user32.dll")]
        private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

        internal static bool ExcludeFromCapture(IntPtr handle)
        {
            return Environment.OSVersion.Version.Build >= 19041 && SetWindowDisplayAffinity(handle, 0x11);
        }

        internal static uint KeepAwake()
        {
            return SetThreadExecutionState(Continuous | SystemRequired | DisplayRequired);
        }

        internal static void RestoreExecutionState(uint previous)
        {
            if (previous != 0) SetThreadExecutionState(Continuous | previous);
        }

        internal static void RestoreRecordingFocus(Rectangle area, IntPtr previous, bool preferTarget = false)
        {
            if (!preferTarget && IsOtherApp(GetForegroundWindow())) return;
            var center = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
            var target = GetAncestor(WindowFromPoint(center), 2); // GA_ROOT
            if (!IsOtherApp(target)) target = previous;
            if (IsOtherApp(target)) SetForegroundWindow(target);
        }

        private static bool IsOtherApp(IntPtr window)
        {
            uint process;
            return window != IntPtr.Zero && GetWindowThreadProcessId(window, out process) != 0
                && process != GetCurrentProcessId();
        }

        [DllImport("winmm.dll")]
        internal static extern uint timeBeginPeriod(uint milliseconds);

        [DllImport("winmm.dll")]
        internal static extern uint timeEndPeriod(uint milliseconds);

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorInfo
        {
            public int Size;
            public int Flags;
            public IntPtr Cursor;
            public Point Position;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IconInfo
        {
            public int Icon;
            public int HotspotX;
            public int HotspotY;
            public IntPtr Mask;
            public IntPtr Color;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorInfo(ref CursorInfo info);

        [DllImport("user32.dll")]
        private static extern bool GetIconInfo(IntPtr cursor, out IconInfo info);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int width, int height, int step, IntPtr brush, int flags);

        internal static void DrawCursor(Graphics graphics, Rectangle region)
        {
            var info = new CursorInfo();
            info.Size = Marshal.SizeOf(typeof(CursorInfo));
            if (!GetCursorInfo(ref info) || info.Flags != 1 || info.Cursor == IntPtr.Zero) return;
            IconInfo icon;
            if (!GetIconInfo(info.Cursor, out icon)) return;
            try
            {
                IntPtr hdc = graphics.GetHdc();
                try
                {
                    DrawIconEx(hdc, info.Position.X - region.X - icon.HotspotX,
                        info.Position.Y - region.Y - icon.HotspotY, info.Cursor, 0, 0, 0, IntPtr.Zero, 3);
                }
                finally { graphics.ReleaseHdc(hdc); }
            }
            finally
            {
                if (icon.Mask != IntPtr.Zero) DeleteObject(icon.Mask);
                if (icon.Color != IntPtr.Zero) DeleteObject(icon.Color);
            }
        }
    }
}
