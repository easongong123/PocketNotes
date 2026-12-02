using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private void AnnotateSavedImage(Note note, ImageWindow window)
        {
            try
            {
                using (var original = storage.LoadImage(note))
                using (var annotation = new AnnotationDialog(original, Font, theme, true))
                {
                    annotation.LayerLoadWarning = storage.TryReadAnnotationLayers(note, annotation);
                    if (annotation.LayerLoadWarning != null)
                        MessageBox.Show(window, annotation.LayerLoadWarning, annotation.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    if (Motion.ShowDialog(annotation, window) != DialogResult.OK || !annotation.Modified) return;
                    if (annotation.KeepOriginal)
                    {
                        string name = Path.GetFileNameWithoutExtension(Storage.OriginalImageName(note)) + "_annotated.png";
                        var copy = StageImage(annotation.Result, name, storage.ReadRemark(note), note.FolderId);
                        copy.SourceTitle = note.SourceTitle;
                        copy.SourceApplication = note.SourceApplication;
                        copy.CaptureX = note.CaptureX;
                        copy.CaptureY = note.CaptureY;
                        copy.CaptureWidth = note.CaptureWidth;
                        copy.CaptureHeight = note.CaptureHeight;
                        if (AddNotes(new[] { copy }, note.FolderId))
                            ShowAnnotationSaved(copy, annotation);
                        else TryDeleteImage(copy);
                        return;
                    }

                    SaveImageAnnotations(note, window, annotation);
                }
            }
            catch (Exception error) { ReportFeatureError("annotation", Ui.T("无法保存图片。\n"), error); }
        }

        private void ShowAnnotationSaved(Note note, AnnotationDialog annotation)
        {
            Feedback(Ui.T(storage.TryWriteAnnotationLayers(note, annotation) ? "图片标注已保存" : "图片已保存，可编辑标注未能写入或清理。"));
        }

        private void SaveImageAnnotations(Note note, ImageWindow window, AnnotationDialog annotation)
        {
            Bitmap result = annotation.Result;
            storage.SaveAnnotatedImage(note, result, !annotation.CanSaveLayers, annotation.SavedLayerHash);
            if (!annotation.CanSaveLayers) Feedback(Ui.T("图片标注已保存"));
            else ShowAnnotationSaved(note, annotation);
            QueueImageText(note, true);
            Image cached;
            if (thumbs.TryGetValue(note.Id, out cached))
            {
                thumbs.Remove(note.Id);
                cached.Dispose();
            }
            window.ReplaceImage(new Bitmap(result));
            if (note.FolderId != CurrentFolderId) return;
            int scrollOffset = page.ScrollOffset;
            page.SetNotes(list.Items.Cast<Note>().ToArray(), Selected);
            page.SetInsertion(insertionPoint);
            page.RestoreScroll(scrollOffset);
            list.Invalidate();
        }

        private bool ReviewCapture(Bitmap original, CaptureTargets.Target source, Rectangle? region = null)
        {
            ApplyCaptureWatermark(original, notebook.CaptureWatermark);
            bool added;
            ReviewPreparedCapture(original, source, region, null, out added);
            return added;
        }

        private bool ReviewPreparedCapture(Bitmap original, CaptureTargets.Target source, Rectangle? region,
            Form retryOwner, out bool added)
        {
            added = false;
            string title = source == null ? "" : source.Title ?? "";
            string application = source == null ? "" : source.ApplicationName();
            using (var annotation = new AnnotationDialog(original, Font, theme))
            {
                DialogResult decision = retryOwner == null ? Motion.ShowDialog(annotation) : annotation.ShowDialog(retryOwner);
                while (decision == DialogResult.OK)
                {
                    if (annotation.CopyOnly)
                    {
                        if (CopyCapture(annotation.Result, retryOwner)) return true;
                    }
                    else if (SaveCaptureCore(original, annotation.Result, annotation.KeepOriginal,
                        annotation.Remark, title, application, annotation, region, retryOwner))
                    {
                        added = true;
                        FeatureLog.Write("annotation", annotation.KeepOriginal ? "Saved original and annotated copy." : "Saved final screenshot.");
                        return true;
                    }
                    decision = retryOwner == null ? annotation.ShowDialog() : annotation.ShowDialog(retryOwner);
                }
                return false;
            }
        }

        private bool CompleteScreenshot(Bitmap image, CaptureTargets.Target source, Rectangle region, bool store)
        {
            ApplyCaptureWatermark(image, notebook.CaptureWatermark);
            string title = source == null ? "" : source.Title ?? "";
            string application = source == null ? "" : source.ApplicationName();
            return RetryScreenshotOutput(store, (save, owner) => save
                ? SaveCaptureCore(image, image, false, "", title, application, null, region, owner)
                : CopyCapture(image, owner));
        }

        private bool RetryScreenshotOutput(bool store, Func<bool, Form, bool> deliver)
        {
            if (deliver(store, null)) return store;
            bool added = false;
            using (var dialog = new IntegrationForm(Ui.T("截图后续操作"), Font, theme, 490, 180))
            {
                dialog.StartPosition = FormStartPosition.CenterScreen;
                dialog.TopMost = true;
                dialog.Notice(Ui.T("截图仍在，可以重新复制或保存。"));
                var copy = dialog.Button(Ui.T("复制到剪贴板"));
                var save = dialog.Button(Ui.T("存入随手夹"));
                copy.Click += delegate { if (deliver(false, dialog)) dialog.DialogResult = DialogResult.OK; };
                save.Click += delegate {
                    if (!deliver(true, dialog)) return;
                    added = true;
                    dialog.DialogResult = DialogResult.OK;
                };
                dialog.AddClose();
                dialog.AcceptButton = store ? save : copy;
                dialog.ShowDialog();
            }
            return added;
        }

        private bool CopyCapture(Image image, IWin32Window owner = null)
        {
            try
            {
                CopyImageToClipboard(image);
                Feedback(Ui.T("已复制，可切回原窗口粘贴"));
                return true;
            }
            catch (Exception error) { ReportFeatureError("clipboard", Ui.T("复制失败："), error, owner); return false; }
        }

        private static void CopyImageToClipboard(Image image)
        {
            using (var stream = new MemoryStream())
            {
                image.Save(stream, ImageFormat.Png);
                stream.Position = 0;
                var data = new DataObject();
                data.SetData(DataFormats.Bitmap, true, image);
                data.SetData("PNG", false, stream);
                Clipboard.SetDataObject(data, true, 5, 60);
            }
        }

        internal bool SaveCapturedImages(Image original, Image result, bool keepOriginal, string remark,
            string title = "", string application = "")
        {
            return SaveCaptureCore(original, result, keepOriginal, remark, title, application, null);
        }

        private bool SaveCaptureCore(Image original, Image result, bool keepOriginal, string remark,
            string title, string application, AnnotationDialog annotation, Rectangle? region = null, IWin32Window errorOwner = null)
        {
            var staged = new List<Note>();
            bool committed = false;
            try
            {
                string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                string filename = "Screenshot_" + timestamp;
                if (keepOriginal) staged.Add(StageImage(original, filename + ".png", remark));
                staged.Add(StageImage(result, filename + (keepOriginal ? "_annotated.png" : ".png"), remark));
                foreach (var note in staged)
                {
                    note.SourceTitle = title;
                    note.SourceApplication = application;
                    if (region.HasValue)
                    {
                        note.CaptureX = region.Value.X;
                        note.CaptureY = region.Value.Y;
                        note.CaptureWidth = region.Value.Width;
                        note.CaptureHeight = region.Value.Height;
                    }
                    note.OriginalName = AssetMetadata.CaptureName(note, null);
                    pendingCaptureNames.Add(note.Id);
                }
                insertionPoint = null;
                committed = AddNotes(staged, owner: errorOwner);
                if (committed)
                {
                    lastCaptured = staged.Last();
                    Feedback(Ui.T("截图已保存到当前文件夹"));
                    if (annotation != null && !storage.TryWriteAnnotationLayers(staged.Last(), annotation))
                        Feedback(Ui.T("图片已保存，可编辑标注未能写入或清理。"));
                    FeatureLog.Write("remarks", "Screenshot and matching UTF-8 sidecar saved.");
                }
            }
            catch (Exception error)
            {
                if (committed) FeatureLog.Write("capture-refresh", error.GetType().Name);
                else ReportFeatureError("capture", Ui.T("无法保存截图。"), error, errorOwner);
            }
            finally
            {
                if (!committed)
                    foreach (var note in staged) { pendingCaptureNames.Remove(note.Id); TryDeleteImage(note); }
            }
            return committed;
        }
    }
}
