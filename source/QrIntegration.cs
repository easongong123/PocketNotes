using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private void RecognizeQr(Note note)
        {
            try
            {
                using (var bitmap = storage.LoadImage(note)) ShowQrResult(bitmap);
            }
            catch (Exception error) { ReportFeatureError("qr", Ui.T("无法读取图片。"), error); }
        }

        private void ShowQrResult(Bitmap bitmap)
        {
            using (var dialog = new IntegrationForm(Ui.T("识别二维码"), Font, theme, 540, 285))
            {
                var text = new TextBox {
                    Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                    AccessibleName = Ui.T("识别结果")
                };
                dialog.Body(text);
                var copy = dialog.Button(Ui.T("复制"));
                copy.Enabled = false;
                copy.Click += delegate {
                    try { Clipboard.SetText(text.Text); dialog.Status(Ui.T("已复制")); }
                    catch (ExternalException) { dialog.Status(Ui.T("剪贴板正忙，请再试一次")); }
                };
                dialog.AddClose();
                dialog.Status(Ui.T("正在本机识别二维码…"));
                dialog.Shown += async delegate {
                    try
                    {
                        string value;
                        using (var image = new Bitmap(bitmap)) value = await Task.Run(() => QrScan.Read(image));
                        if (dialog.IsDisposed) return;
                        text.Text = value ?? "";
                        copy.Enabled = !String.IsNullOrEmpty(value);
                        dialog.Status(value != null ? Ui.T("识别完成，可复制内容。") : Ui.T("没有读到二维码。请缩小选区并保留二维码四周的边缘。"));
                    }
                    catch (Exception error)
                    {
                        FeatureLog.Write("qr", error.Message);
                        if (!dialog.IsDisposed) dialog.Status(Ui.T("无法识别二维码。"));
                    }
                };
                if (Visible) dialog.ShowDialog(this);
                else
                {
                    dialog.StartPosition = FormStartPosition.CenterScreen;
                    dialog.ShowDialog();
                }
            }
        }
    }
}
