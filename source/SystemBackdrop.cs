using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private bool micaUnavailable;
        private IntPtr micaHandle;

        internal bool IsMica { get { return BackdropMode == "mica"; } }
        internal static bool MicaSupported { get { return Environment.OSVersion.Version.Build >= 22621; } }

        private void UpdateSystemBackdrop()
        {
            if (!MicaSupported || !IsHandleCreated || notebook == null || theme == null) return;
            bool mica = IsMica;
            if (!mica && micaHandle != Handle) return;
            int dark = mica && Appearance.ContrastInk(theme.Background) == Color.White ? 1 : 0;
            NativeBackdrop.SetWindow(Handle, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            int backdrop = mica ? 2 : 1; // DWMSBT_MAINWINDOW / DWMSBT_NONE
            int result = NativeBackdrop.SetWindow(Handle, 38, ref backdrop, sizeof(int)); // DWMWA_SYSTEMBACKDROP_TYPE
            // Use the system-painted frame and give WinForms content its normal opaque theme surface.
            micaHandle = mica ? Handle : IntPtr.Zero;
            if (!mica || result >= 0) return;
            micaUnavailable = true;
            micaHandle = IntPtr.Zero;
            FeatureLog.Write("mica", "DWM did not enable the system backdrop.");
        }

        private static class NativeBackdrop
        {
            [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
            internal static extern int SetWindow(IntPtr handle, int attribute, ref int value, int bytes);
        }
    }
}
