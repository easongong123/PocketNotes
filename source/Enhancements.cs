using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes
{
    public sealed class FolderDraft
    {
        public string Folder = "";
        public string Text = "";
    }

    internal sealed partial class MainWindow
    {
        private Button undoButton;
        private readonly List<HistoryEntry> history = new List<HistoryEntry>();
        private readonly Dictionary<string, Note> retiredImages = new Dictionary<string, Note>();
        private Note insertionPoint;
        private string draftFolder;
        private bool hasRememberedScroll = true;
        private bool capturing;
        private readonly Timer windowAnimation = new Timer { Interval = 16 };
        private readonly System.Diagnostics.Stopwatch windowClock = new System.Diagnostics.Stopwatch();
        private double windowStartOpacity;
        private bool fadingOut;

        private bool CanAnimateWindow
        {
            get { return !IsGlass && !IsMica && SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast; }
        }

        private void AnimateWindowHide()
        {
            windowAnimation.Stop();
            windowAnimation.Tick -= AdvanceWindowAnimation;
            windowAnimation.Tick += AdvanceWindowAnimation;
            fadingOut = true;
            windowStartOpacity = Opacity;
            windowClock.Restart();
            windowAnimation.Start();
        }

        private void AdvanceWindowAnimation(object sender, EventArgs args)
        {
            double elapsed = Math.Min(1, windowClock.Elapsed.TotalMilliseconds / Motion.Duration);
            double eased = Motion.Ease(elapsed);
            Opacity = windowStartOpacity + (.72 - windowStartOpacity) * eased;
            if (elapsed >= 1) FinishHiding();
        }

        private void FinishHiding()
        {
            windowAnimation.Stop();
            fadingOut = false;
            Hide();
            page.ReleasePreviews();
            BufferedGraphicsManager.Current.Invalidate();
            Opacity = 1;
        }

        private sealed class HistoryEntry
        {
            public Note[] Notes;
            public NoteFolder[] Folders;
            public string Folder;
            public string SelectedId;
            public int Scroll;
            public string RemarkChangeId;
        }

        private HistoryEntry Snapshot()
        {
            return new HistoryEntry {
                Notes = notebook.Notes.Select(note => note.Copy()).ToArray(),
                Folders = notebook.Folders.Select(folder => folder.Copy()).ToArray(),
                Folder = CurrentFolderId,
                SelectedId = Selected == null ? "" : Selected.Id,
                Scroll = page.ScrollOffset
            };
        }

        private void RecordUndo(HistoryEntry before)
        {
            history.Add(before);
            if (history.Count > 20) history.RemoveAt(0);
            CleanRetiredSyncAssets(true);
            undoButton.Enabled = true;
        }

        internal bool Undo()
        {
            if (history.Count == 0) { Feedback(Ui.T("暂无可撤销的操作")); return false; }
            var previous = history[history.Count - 1];
            var currentNotes = notebook.Notes;
            var currentFolders = notebook.Folders;
            var currentTrash = notebook.Trash;
            var restoredIds = new HashSet<string>(previous.Notes.Select(note => note.Id));
            var recovering = currentTrash.Where(item => restoredIds.Contains(item.Note.Id)).ToArray();
            var remark = previous.Notes.FirstOrDefault(note => note.Id == previous.RemarkChangeId);
            string liveRemark = remark == null ? null : storage.ReadRemark(remark);
            var staged = new List<Action>();
            var nextNotes = previous.Notes.Select(note => note.Copy()).ToList();
            bool committed = false;
            try
            {
                foreach (var item in recovering)
                {
                    staged.Add(storage.StageRestore(item));
                    nextNotes.First(note => note.Id == item.Note.Id).Text = storage.ReadRemark(item.Note);
                }
                if (remark != null) storage.WriteRemark(remark, remark.Text);
                notebook.Notes = nextNotes;
                notebook.Folders = previous.Folders.ToList();
                notebook.Trash = currentTrash.Except(recovering).ToList();
                if (!Save()) return false;
                committed = true;
            }
            catch (Exception error)
            {
                ReportFeatureError("undo", Ui.T("无法撤销。"), error);
                return false;
            }
            finally
            {
                if (!committed)
                {
                    notebook.Notes = currentNotes;
                    notebook.Folders = currentFolders;
                    notebook.Trash = currentTrash;
                    foreach (var rollback in staged) rollback();
                    if (remark != null)
                    {
                        try { storage.WriteRemark(remark, liveRemark); }
                        catch (Exception error) { FeatureLog.Write("undo", error.Message); }
                    }
                }
            }
            foreach (var item in recovering) FinishTrashRestore(item);
            var restoredNotes = notebook.Notes.ToDictionary(note => note.Id);
            var currentById = currentNotes.ToDictionary(note => note.Id);
            var changedImages = notebook.Notes.Where(note => {
                Note current;
                return note.Kind == "图片" && (!currentById.TryGetValue(note.Id, out current) || current.Kind != "图片"
                    || !String.Equals(storage.ImagePath(note), storage.ImagePath(current), StringComparison.OrdinalIgnoreCase));
            }).ToArray();
            if (previewedImage != null && (!restoredNotes.ContainsKey(previewedImage.Id)
                || changedImages.Any(note => note.Id == previewedImage.Id))) preview.Close();
            foreach (var image in changedImages)
            {
                Image thumbnail;
                if (thumbs.TryGetValue(image.Id, out thumbnail)) { thumbs.Remove(image.Id); thumbnail.Dispose(); }
                QueueImageText(image, true);
            }
            foreach (var note in currentNotes.Where(item => item.Kind == "图片"))
            {
                Note restored;
                if (!restoredNotes.TryGetValue(note.Id, out restored))
                {
                    retiredImages[note.Id] = note;
                    if (imageText != null) imageText.Forget(note.Id);
                }
                else if (restored.Kind != "图片" || !String.Equals(storage.ImagePath(note), storage.ImagePath(restored), StringComparison.OrdinalIgnoreCase))
                    RememberSyncAsset(note);
            }
            history.RemoveAt(history.Count - 1);
            CleanRetiredSyncAssets(true);
            undoButton.Enabled = history.Count != 0;
            insertionPoint = null;
            RefreshFolders(previous.Folder);
            var selection = notebook.Notes.FirstOrDefault(note => note.Id == previous.SelectedId);
            if (selection != null) list.SelectedItem = selection;
            page.RestoreScroll(previous.Scroll);
            Feedback(Ui.T("已撤销"));
            return true;
        }

        private void CleanRetiredImages()
        {
            var live = new HashSet<string>(notebook.Notes.Select(note => note.Id));
            foreach (var note in retiredImages.Values)
                if (!live.Contains(note.Id)) TryDeleteImage(note);
            CleanRetiredSyncAssets(false);
        }

        private void StoreDraft()
        {
            if (draftFolder == null) return;
            var existing = notebook.Drafts.Find(draft => draft.Folder == draftFolder);
            if (composer.Text.Length == 0)
            {
                if (existing != null) notebook.Drafts.Remove(existing);
                return;
            }
            if (existing == null)
            {
                existing = new FolderDraft { Folder = draftFolder };
                notebook.Drafts.Add(existing);
            }
            existing.Text = composer.Text;
        }

        private void SwitchDraft()
        {
            if (draftFolder == CurrentFolderId) return;
            StoreDraft();
            insertionPoint = null;
            draftFolder = CurrentFolderId;
            var draft = notebook.Drafts.Find(entry => entry.Folder == draftFolder);
            composer.Text = draft == null ? "" : draft.Text;
        }

        internal void RememberView()
        {
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            StoreDraft();
            RememberWindowBounds();
            notebook.LastFolder = CurrentFolderId;
            notebook.LastNote = Selected == null ? "" : Selected.Id;
            notebook.LastScroll = page.ScrollOffset;
            notebook.LastListTop = list.TopIndex;
            hasRememberedScroll = true;
            Save(true);
        }

        private void RestoreView()
        {
            var selected = list.Items.Cast<Note>().FirstOrDefault(note => note.Id == notebook.LastNote);
            if (selected != null) list.SelectedItem = selected;
            RestoreScroll();
        }

        private void RestoreScroll()
        {
            page.RestoreScroll(notebook.LastScroll);
            if (list.Items.Count > 0) list.TopIndex = Math.Max(0, Math.Min(notebook.LastListTop, list.Items.Count - 1));
            hasRememberedScroll = false;
        }

        internal void SelectInsertionPoint(Note after)
        {
            if (after == null || after.FolderId != CurrentFolderId || !notebook.Notes.Contains(after)) return;
            insertionPoint = after;
            page.SetInsertion(after);
            page.RevealComposer();
            composer.Focus();
        }

        private void RenameFolder()
        {
            var folder = (NoteFolder)folderPicker.SelectedItem;
            if (folder.Id.Length == 0) { Feedback(Ui.T("收件箱是固定文件夹")); return; }
            using (var dialog = new Editor(Font, theme, Ui.T("重命名文件夹"), Ui.T("文件夹名称"), folder.Name, false, false))
                if (Motion.ShowDialog(dialog, this) == DialogResult.OK) RenameFolder(folder, dialog.Value);
        }

        internal bool RenameFolder(NoteFolder folder, string name)
        {
            name = name.Trim();
            if (folder.Id.Length == 0 || name.Length == 0 || name == folder.Name || !notebook.Folders.Contains(folder)) return false;
            if (folderPicker.Items.Cast<NoteFolder>().Any(item => item != folder
                && String.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
            { Feedback(Ui.T("文件夹名称已存在")); return false; }
            var undo = Snapshot();
            string previous = folder.Name;
            folder.Name = name;
            if (!Save()) { folder.Name = previous; return false; }
            RecordUndo(undo);
            RefreshFolders(folder.Id);
            Feedback(Ui.T("已重命名"));
            return true;
        }

        private void ReorderFolders()
        {
            if (notebook.Folders.Count < 2) { Feedback(Ui.T("有两个以上文件夹时可以调整顺序")); return; }
            using (var dialog = new Form { Text = Ui.T("文件夹顺序"), Font = Font, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(360, 310), MinimumSize = new Size(335, 230),
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false })
            {
                var ordered = new ListBox { Dock = DockStyle.Fill, AccessibleName = Ui.T("文件夹顺序") };
                ordered.Items.AddRange(notebook.Folders.Cast<object>().ToArray());
                ordered.SelectedIndex = 0;
                var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(7, 4, 0, 0) };
                actions.Controls.Add(MakeButton(Ui.T("上移"), delegate { NudgeFolder(ordered, -1); }));
                actions.Controls.Add(MakeButton(Ui.T("下移"), delegate { NudgeFolder(ordered, 1); }));
                var apply = MakeButton(Ui.T("保存"), null);
                apply.DialogResult = DialogResult.OK;
                actions.Controls.Add(apply);
                dialog.Controls.Add(ordered);
                dialog.Controls.Add(actions);
                dialog.AcceptButton = apply;
                theme.Apply(dialog);
                if (Motion.ShowDialog(dialog, this) != DialogResult.OK) return;
                var previous = notebook.Folders;
                var next = ordered.Items.Cast<NoteFolder>().ToList();
                if (previous.SequenceEqual(next)) return;
                var undo = Snapshot();
                notebook.Folders = next;
                if (!Save()) { notebook.Folders = previous; return; }
                RecordUndo(undo);
                RefreshFolders(CurrentFolderId);
            }
        }

        private static void NudgeFolder(ListBox ordered, int direction)
        {
            int current = ordered.SelectedIndex;
            int next = current + direction;
            if (current < 0 || next < 0 || next >= ordered.Items.Count) return;
            var folder = ordered.Items[current];
            ordered.Items.RemoveAt(current);
            ordered.Items.Insert(next, folder);
            ordered.SelectedIndex = next;
        }

        private void SearchAll()
        {
            using (var dialog = new Form { Text = Ui.T("搜索全部文件夹"), Font = Font, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(510, 325), MinimumSize = new Size(350, 235),
                ShowInTaskbar = false, MinimizeBox = false, KeyPreview = true })
            {
                var query = new TextBox { AccessibleName = Ui.T("输入关键词") };
                var results = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, AccessibleName = Ui.T("搜索结果") };
                var open = MakeButton(Ui.T("打开位置"), null);
                var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 43 };
                actions.Controls.Add(open);
                open.DialogResult = DialogResult.OK;
                Action update = delegate {
                    var previous = results.SelectedItem as SearchHit;
                    int selection = -1;
                    results.BeginUpdate();
                    results.Items.Clear();
                    string term = query.Text.Trim();
                    var matches = notebook.Notes.Where(note => MatchesSearch(note, term));
                    foreach (var note in matches)
                    {
                        var folder = notebook.Folders.Find(item => item.Id == note.FolderId);
                        string summary = String.IsNullOrWhiteSpace(note.Text) ? Ui.T(note.Kind)
                            : note.Text.Replace('\r', ' ').Replace('\n', ' ');
                        string snippet = ImageTextMatch(note, term);
                        if (snippet != null) summary = Ui.T("图中文字") + " · " + snippet;
                        if (summary.Length > 120) summary = summary.Substring(0, 120) + "…";
                        int index = results.Items.Add(new SearchHit { Note = note, Caption = (folder == null ? Ui.T("收件箱") : folder.Name) + "  ·  " + summary });
                        if (previous != null && previous.Note == note) selection = index;
                    }
                    results.EndUpdate();
                    open.Enabled = results.Items.Count > 0;
                    if (open.Enabled) results.SelectedIndex = Math.Max(0, selection);
                };
                query.TextChanged += delegate { update(); };
                results.DoubleClick += delegate { if (results.SelectedItem != null) dialog.DialogResult = DialogResult.OK; };
                dialog.Controls.Add(results);
                dialog.Controls.Add(actions);
                dialog.Controls.Add(new RoundedField(query));
                dialog.AcceptButton = open;
                dialog.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) dialog.Close(); };
                query.Text = search.Text;
                update();
                theme.Apply(dialog);
                dialog.ActiveControl = query;
                DialogResult decision;
                ImageTextChanged += update;
                try { decision = Motion.ShowDialog(dialog, this); }
                finally { ImageTextChanged -= update; }
                if (decision != DialogResult.OK || results.SelectedItem == null) return;
                var hit = ((SearchHit)results.SelectedItem).Note;
                RefreshFolders(hit.FolderId);
                RefreshList(hit);
                TrackImageText(hit, query.Text.Trim(), true, true);
            }
        }

        private sealed class SearchHit
        {
            public Note Note;
            public string Caption;
            public override string ToString() { return Caption; }
        }

        private void StartCaptureAfter(int delay)
        {
            if (!CanRunDesktopCommand() || paletteOpen) return;
            captureReopen = Visible && WindowState != FormWindowState.Minimized;
            if (preview != null) preview.Close();
            if (captureReopen) { RememberView(); FinishHiding(); }
            capturing = true;
            lastCaptured = null;
            if (ball != null) ball.Hide();
            var settle = new Timer { Interval = delay > 0 ? delay * 1000 : 180 };
            if (delay > 0) delayedCapture = settle;
            settle.Tick += async delegate {
                settle.Dispose();
                delayedCapture = null;
                bool added = false;
                try
                {
                    Rectangle? recording = null;
                    Rectangle? scrollingRegion = null;
                    CaptureTargets.Target scrollingSource = null;
                    bool horizontal = false;
                    using (PhysicalDesktop.Enter())
                    {
                        using (var selector = CaptureOverlay.Freeze(theme, Font))
                        {
                            var decision = selector.ShowDialog();
                            SaveCapturedColors(selector.CollectedColors);
                            if (decision == DialogResult.OK)
                            {
                                if (selector.WantsScrolling)
                                {
                                    scrollingRegion = selector.ScreenSelection;
                                    scrollingSource = selector.Source;
                                    horizontal = selector.WantsHorizontalScrolling;
                                }
                                if (selector.WantsTranslation)
                                    using (var image = selector.Crop()) TranslateCapture(image);
                                if (selector.WantsRecording) recording = selector.ScreenSelection;
                                if (selector.WantsQr)
                                    using (var image = selector.Crop()) ShowQrResult(image);
                                if (!selector.WantsScrolling && !selector.WantsTranslation && !selector.WantsRecording && !selector.WantsQr)
                                    using (var image = selector.Crop())
                                    {
                                        if (selector.WantsAfterCapture)
                                            added = ShowCaptureActions(image, selector.Source, selector.ScreenSelection);
                                        else if (selector.WantsAnnotation)
                                            added = ReviewCapture(image, selector.Source, selector.ScreenSelection);
                                        else if (selector.WantsPin)
                                        {
                                            ApplyCaptureWatermark(image, notebook.CaptureWatermark);
                                            PinImage(image, selector.ScreenSelection.Location);
                                        }
                                        else added = CompleteScreenshot(image, selector.Source, selector.ScreenSelection, selector.WantsStore);
                                    }
                            }
                        }
                        if (scrollingRegion.HasValue)
                            added = RunScrollingCapture(scrollingRegion.Value, scrollingSource, horizontal);
                        if (added && !captureReopen)
                        {
                            hasRememberedScroll = false;
                            tray.ShowBalloonTip(1800, Ui.T("随手夹"), Ui.T("截图已保存到当前文件夹"), ToolTipIcon.Info);
                        }
                    }
                    if (recording.HasValue) await RunRecorder(recording);
                }
                catch (Exception error) { ReportFeatureError("capture", Ui.T("无法截图。"), error); }
                finally
                {
                    FinishCaptureSession(added);
                }
            };
            settle.Start();
        }

        private ScrollingCapture activeScrollingCapture;

        private bool RunScrollingCapture(Rectangle region, CaptureTargets.Target source, bool horizontal)
        {
            using (var scrolling = new ScrollingCapture(region, theme, Font, horizontal))
            {
                bool marked = false;
                bool added = false;
                activeScrollingCapture = scrolling;
                try
                {
                    scrolling.Run((image, output) => {
                        if (!marked)
                        {
                            ApplyCaptureWatermark(image, notebook.CaptureWatermark);
                            marked = true;
                        }
                        if (output == ScrollingCapture.Output.Copy) return CopyCapture(image, scrolling);
                        if (output == ScrollingCapture.Output.Annotate)
                            return ReviewPreparedCapture(image, source, null, scrolling, out added);
                        added = SaveCaptureCore(image, image, false, "", source == null ? "" : source.Title ?? "",
                            source == null ? "" : source.ApplicationName(), null, errorOwner: scrolling);
                        return added;
                    });
                    return added;
                }
                finally { activeScrollingCapture = null; }
            }
        }
    }

}
