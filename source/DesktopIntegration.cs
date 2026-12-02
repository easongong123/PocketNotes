using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private const uint ShortcutModifiers = 0x4003;
        private bool captureHotkey;
        private bool paletteHotkey;
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);

        private bool CanRunDesktopCommand()
        {
            return !IsDisposed && !Disposing && !closing && !capturing && IsHandleCreated && IsWindowEnabled(Handle);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (nativeIntegration) RegisterShortcuts();
            UpdateSystemBackdrop();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (nativeIntegration) ReleaseShortcuts();
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message message)
        {
            if (PaintGlass) Native.PreventPixelCopy(ref message, false);
            if (nativeIntegration)
            {
                if (message.Msg == Native.Reopen) { ShowWindow(); return; }
                if (message.Msg == 0x0312)
                {
                    if (message.WParam.ToInt32() == 1 && hotkeyReady) { TogglePanel(); return; }
                    if (message.WParam.ToInt32() == 2 && captureHotkey) { StartCapture(); return; }
                    if (message.WParam.ToInt32() == 3 && paletteHotkey) { OpenCommandPalette(); return; }
                }
            }
            base.WndProc(ref message);
            if (message.Msg == Native.PositionChanged && message.LParam != IntPtr.Zero)
            {
                var position = (Native.WindowPosition)Marshal.PtrToStructure(
                    message.LParam, typeof(Native.WindowPosition));
                const uint unchanged = Native.NoMove | Native.NoSize;
                if ((position.Flags & unchanged) != unchanged)
                    SyncGlassBacking();
                if ((position.Flags & Native.NoSize) == 0) QueueGlassRepaint();
            }
            if (message.Msg == Native.SizeChanged && glassRestorePending && Visible && WindowState != FormWindowState.Minimized)
            {
                SyncGlassBacking(true);
                QueueGlassRepaint();
            }
            else if (message.Msg == Native.Activate && (message.WParam.ToInt64() & 0xffff) != 0)
                QueueGlassRestore();
            if (message.Msg == Native.ExitSizeMove && nativeIntegration && !closing && !capturing) RememberView();
        }

        private bool RegisterShortcut(int id, string value)
        {
            return value != null && value.Length == 1 && value[0] >= 'A' && value[0] <= 'Z'
                && Native.RegisterHotKey(Handle, id, ShortcutModifiers, value[0]);
        }

        private void RegisterShortcuts()
        {
            hotkeyReady = RegisterShortcut(1, notebook.Hotkey);
            if (!hotkeyReady) FeatureLog.Write("hotkeys", "Panel registration error: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            captureHotkey = RegisterShortcut(2, notebook.CaptureKey);
            if (!captureHotkey) FeatureLog.Write("hotkeys", "Screenshot registration error: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            paletteHotkey = Native.RegisterHotKey(Handle, 3, ShortcutModifiers, (uint)Keys.Space);
            if (!paletteHotkey) FeatureLog.Write("hotkeys", "Command palette shortcut is unavailable.");
            FeatureLog.Write("hotkeys", "Panel: " + hotkeyReady + ", screenshot: " + captureHotkey + ".");
        }

        private void ReleaseShortcuts()
        {
            if (hotkeyReady) Native.UnregisterHotKey(Handle, 1);
            if (captureHotkey) Native.UnregisterHotKey(Handle, 2);
            if (paletteHotkey) Native.UnregisterHotKey(Handle, 3);
            hotkeyReady = captureHotkey = false;
            paletteHotkey = false;
        }

        private NotifyIcon CreateTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add(Ui.T("显示随手夹"), null, delegate { ShowWindow(); });
            menu.Items.Add(Ui.T("区域截图"), null, delegate { StartCapture(); });
            menu.Items.Add(Ui.T("随手录"), null, delegate { StartRecorder(); });
            menu.Items.Add(Ui.T("录屏恢复"), null, delegate { ShowRecordingRecovery(); });
            menu.Items.Add(DelayedCaptureMenu());
            menu.Items.Add(PinMenu());
            menu.Items.Add(Ui.T("命令面板"), null, delegate { OpenCommandPalette(); });
            menu.Items.Add(Ui.T("写文档"), null, delegate { OpenDocumentEditor(); });
            menu.Items.Add(Ui.T("应用设置…"), null, delegate {
                if (capturing || !Enabled) return;
                ShowWindow();
                ShowSettings();
            });
            menu.Items.Add(Ui.T("退出"), null, delegate { Quit(); });
            var icon = new NotifyIcon { Icon = AppIcon.Tray, Text = Text, ContextMenuStrip = menu, Visible = nativeIntegration };
            icon.DoubleClick += delegate { ShowWindow(); };
            FeatureLog.Write("tray", "Tray menu initialized.");
            return icon;
        }

        private void MinimizeToTaskbar()
        {
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            split.FinishDrag(false);
            FinishGlassResize(false);
            RememberView();
            windowAnimation.Stop();
            fadingOut = false;
            Opacity = 1;
            // Detach the separate glass window before hiding it so the shell can restore this window directly.
            syncingBacking = true;
            try
            {
                if (glassBacking != null && Owner == glassBacking) Owner = null;
                WindowState = FormWindowState.Minimized;
            }
            finally { syncingBacking = false; }
            SyncGlassBacking();
        }
    }
}
