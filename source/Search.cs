using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private ImageTextIndex imageText;
        private readonly Timer imageTextTimer = new Timer { Interval = 200 };
        private readonly Timer locateTextTimer = new Timer { Interval = 170 };
        private event Action ImageTextChanged;
        private bool reportedOcrUnavailable;
        private Note locatedNote;
        private string locatedQuery = "", previewTextQuery = "";
        private bool crossFolderLocation;

        private void StartImageSearch()
        {
            imageText = new ImageTextIndex(storage.ImageTextDirectory);
            locateTextTimer.Tick += delegate {
                locateTextTimer.Stop();
                UpdateSelectedTextHit(true);
            };
            imageTextTimer.Tick += delegate {
                // Once the queue is idle, the final result is already published.
                bool idle = !imageText.Busy;
                if (imageText.TakeChanges())
                {
                    RefineCaptureNames();
                    if (search.Text.Trim().Length != 0) RefreshList();
                    if (!locateTextTimer.Enabled) UpdateSelectedTextHit(false);
                    UpdatePreviewTextHit(false);
                    if (ImageTextChanged != null) ImageTextChanged();
                }
                if (imageText.Unavailable && !reportedOcrUnavailable)
                {
                    reportedOcrUnavailable = true;
                    Feedback(Ui.T("无法识别图片文字，请在 Windows 设置中安装对应的 OCR 语言包。"));
                }
                if (idle && !imageText.Busy && !imageText.ChangesWaiting) imageTextTimer.Stop();
            };
            QueueImageText(notebook.Notes);
        }

        private void QueueImageText(IEnumerable<Note> notes)
        {
            if (imageText == null) return;
            foreach (var note in notes) QueueImageText(note);
        }

        private void QueueImageText(Note note, bool replace = false, bool retry = false)
        {
            Guid id;
            if (imageText == null || note.Kind != "图片" || !Guid.TryParseExact(note.Id, "N", out id)) return;
            if (imageText.Queue(note.Id, storage.ImagePath(note), replace, retry)) imageTextTimer.Start();
        }

        private void IndexExistingImages()
        {
            if (imageText == null) StartImageSearch();
            reportedOcrUnavailable = false;
            foreach (var note in notebook.Notes) QueueImageText(note, replace: true);
            if (imageText.Unavailable) imageTextTimer.Start();
            Feedback(Ui.T(imageText.Busy ? "正在后台识别图片文字…" : "没有待识别的图片。"));
        }

        private string ImageTextMatch(Note note, string query)
        {
            return imageText == null || note.Kind != "图片" || !AssetMetadata.SearchQualifiers(note, ref query, storage.ReadSearchRemark(note))
                ? null : imageText.Match(note.Id, query);
        }

        private void CopyRecognizedText(Note note)
        {
            if (imageText == null) StartImageSearch();
            QueueImageText(note, false, true);
            using (var form = new IntegrationForm(Ui.T("图中文字"), Font, theme, 610, 465))
            using (var timer = new Timer { Interval = 150 })
            {
                var content = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical, AccessibleName = Ui.T("图中文字") };
                form.Body(content);
                var copyText = form.Button(Ui.T("复制"));
                copyText.Enabled = false;
                copyText.Click += delegate {
                    try { Clipboard.SetText(content.Text); form.Status(Ui.T("已复制")); }
                    catch (System.Runtime.InteropServices.ExternalException) { form.Status(Ui.T("剪贴板正忙，请再试一次")); }
                };
                form.AddClose();
                Action update = delegate {
                    string value = imageText.RecognizedText(note.Id);
                    if (value != null)
                    {
                        content.Text = value;
                        copyText.Enabled = value.Length != 0;
                        form.Status(Ui.T(value.Length == 0 ? "没有识别到文字。" : "文字识别在本机完成。"));
                        timer.Stop();
                    }
                    else if (!imageText.Busy)
                    {
                        form.Status(Ui.T("无法读取图片文字。可检查 Windows OCR 语言包。"));
                        timer.Stop();
                    }
                };
                form.Status(Ui.T("正在后台识别图片文字…"));
                timer.Tick += delegate { update(); };
                timer.Start();
                update();
                form.ShowDialog(preview != null && previewedImage == note ? (Form)preview : this);
            }
        }

        private string SearchQueryFor(Note note)
        {
            string query = search.Text.Trim();
            if (query.Length == 0 && crossFolderLocation && note != null && note == locatedNote) return locatedQuery;
            return query;
        }

        private void TrackImageText(Note note, string query, bool replay = false, bool acrossFolders = false)
        {
            if (imageText == null) return;
            if (note == null || note.Kind != "图片" || query.Length == 0) { note = null; query = ""; }
            bool changed = note != locatedNote || query != locatedQuery;
            if (!changed && !replay) return;
            crossFolderLocation = note != null && acrossFolders;
            locatedNote = note;
            locatedQuery = query;
            if (changed) page.SetTextHit(null, RectangleF.Empty, false);
            locateTextTimer.Stop();
            if (note != null) locateTextTimer.Start();
        }

        private void UpdateSelectedTextHit(bool replay)
        {
            if (locatedNote == null) return;
            page.SetTextHit(locatedNote, LocateImageText(locatedNote, locatedQuery), replay);
        }

        private RectangleF LocateImageText(Note note, string query)
        {
            if (imageText == null || !AssetMetadata.SearchQualifiers(note, ref query, storage.ReadSearchRemark(note))
                || query.Length == 0) return RectangleF.Empty;
            var bounds = imageText.Locate(note.Id, query);
            if (bounds.IsEmpty && ImageTextMatch(note, query) != null && imageText.QueuePositions(note.Id))
                imageTextTimer.Start();
            return bounds;
        }

        private void UpdatePreviewTextHit(bool replay)
        {
            if (preview == null || previewedImage == null) return;
            preview.SetTextHit(LocateImageText(previewedImage, previewTextQuery), replay);
        }

        private bool MatchesSearch(Note note, string query)
        {
            if (query.Length == 0) return true;
            string remark = note.Kind == "图片" ? storage.ReadSearchRemark(note) : note.Text;
            if (!AssetMetadata.SearchQualifiers(note, ref query, remark)) return false;
            if (note.Kind == "图片")
            {
                if (Contains(Storage.OriginalImageName(note), query) || Contains(Storage.ImageFileName(note), query)) return true;
                if (Contains(note.SourceTitle, query) || Contains(note.SourceApplication, query)) return true;
            }
            return Contains(remark, query) || Contains(note.Tags, query)
                || Contains(note.Kind, query) || Contains(Ui.T(note.Kind), query)
                || (note.Kind == "图片" && imageText != null && imageText.Match(note.Id, query) != null);
        }
    }

    internal sealed partial class Storage
    {
        internal string ImageTextDirectory { get { return System.IO.Path.Combine(folder, "ocr"); } }
    }
}
