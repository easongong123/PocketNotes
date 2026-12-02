using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed class PhysicalDesktop : IDisposable
    {
        private IntPtr previous;

        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref NativeRect rectangle, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDisplayMonitors(IntPtr device, IntPtr limit, MonitorCallback callback, IntPtr data);

        [return: MarshalAs(UnmanagedType.Bool)]
        private delegate bool MonitorCallback(IntPtr monitor, IntPtr device, IntPtr rectangle, IntPtr data);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            internal int Left, Top, Right, Bottom;
            internal Rectangle Value { get { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            internal int Size;
            internal NativeRect Bounds, WorkArea;
            internal uint Flags;
        }

        private PhysicalDesktop() { }

        internal static PhysicalDesktop Enter()
        {
            var scope = new PhysicalDesktop();
            try
            {
                scope.previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
                if (scope.previous == IntPtr.Zero)
                    scope.previous = SetThreadDpiAwarenessContext(new IntPtr(-3));
            }
            catch (EntryPointNotFoundException) { }
            return scope;
        }

        internal static Rectangle MonitorBounds(Point point)
        {
            return MonitorArea(new Rectangle(point, new Size(1, 1)), false);
        }

        internal static Rectangle WorkArea(Rectangle region) { return MonitorArea(region, true); }

        private static Rectangle MonitorArea(Rectangle region, bool workArea)
        {
            var bounds = new NativeRect { Left = region.Left, Top = region.Top, Right = region.Right, Bottom = region.Bottom };
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            IntPtr monitor = MonitorFromRect(ref bounds, 2);
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                return workArea ? info.WorkArea.Value : info.Bounds.Value;
            var screen = Screen.FromRectangle(region);
            return workArea ? screen.WorkingArea : screen.Bounds;
        }

        internal static Rectangle[] WorkAreas() { return MonitorAreas(true); }
        internal static Rectangle[] DisplayBounds() { return MonitorAreas(false); }

        internal static Rectangle VirtualBounds()
        {
            return MonitorAreas(false).Aggregate(Rectangle.Union);
        }

        private static Rectangle[] MonitorAreas(bool workArea)
        {
            var areas = new List<Rectangle>();
            if (EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr monitor, IntPtr device, IntPtr rect, IntPtr data) {
                var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
                if (GetMonitorInfo(monitor, ref info))
                {
                    var area = workArea ? info.WorkArea.Value : info.Bounds.Value;
                    if (area.Width > 0 && area.Height > 0) areas.Add(area);
                }
                return true;
            }, IntPtr.Zero) && areas.Count != 0) return areas.ToArray();
            return workArea ? Screen.AllScreens.Select(screen => screen.WorkingArea).ToArray()
                : Screen.AllScreens.Select(screen => screen.Bounds).ToArray();
        }

        public void Dispose()
        {
            if (previous == IntPtr.Zero) return;
            SetThreadDpiAwarenessContext(previous);
            previous = IntPtr.Zero;
        }
    }
}
