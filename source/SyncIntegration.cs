using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private readonly System.Windows.Forms.Timer webDavTimer = new System.Windows.Forms.Timer { Interval = 120000 };
        private CancellationTokenSource webDavRun;
        private readonly Dictionary<string, Note> retiredSyncAssets = new Dictionary<string, Note>(StringComparer.OrdinalIgnoreCase);
        private long libraryRevision;
        private string lastSyncMessage = "";

        private void StartSyncSchedule()
        {
            webDavTimer.Tick += delegate {
                if (!paletteOpen && CanRunDesktopCommand() && (!Visible || WindowState == FormWindowState.Minimized))
                    StartWebDavSync(false);
            };
            webDavTimer.Enabled = Integrations.AutoSync && !String.IsNullOrWhiteSpace(Integrations.WebDavUrl);
        }

        private void ConfigureWebDav()
        {
            if (webDavRun != null) { Feedback(Ui.T("同步正在进行…")); return; }
            var config = Integrations.Copy();
            using (var dialog = new IntegrationForm(Ui.T("WebDAV 同步设置"), Font, theme, 550, 300))
            {
                var url = dialog.TextField(Ui.T("WebDAV 目录"), config.WebDavUrl);
                var user = dialog.TextField(Ui.T("用户名"), config.WebDavUser);
                var password = dialog.TextField(Ui.T("密码"), "", true);
                var clear = new CheckBox { AutoSize = true, Text = Ui.T("清除已保存的密码") };
                dialog.Field("", clear);
                var auto = new CheckBox { AutoSize = true, Text = Ui.T("收起时每两分钟同步"), Checked = config.AutoSync };
                dialog.Field("", auto);
                dialog.Notice(Ui.T("同步会向此目录上传笔记、截图与备注。密码留空会保留已保存的密码。"));
                if (lastSyncMessage.Length != 0) dialog.Status(lastSyncMessage);
                dialog.ConfigureSave(delegate {
                    string next = url.Text.Trim();
                    if (next.Length != 0) IntegrationSecret.ServiceUrl(next, true);
                    if (user.Text.Contains(":")) throw new ArgumentException(Ui.T("用户名不能含冒号。"));
                    string account = user.Text.Trim();
                    bool targetChanged = !String.Equals(config.WebDavUrl, next, StringComparison.Ordinal) || config.WebDavUser != account;
                    config.WebDavUrl = next;
                    config.WebDavUser = account;
                    if (clear.Checked || targetChanged) config.ProtectedWebDavPassword = "";
                    if (password.Text.Length != 0) config.ProtectedWebDavPassword = IntegrationSecret.Protect(password.Text);
                    config.AutoSync = auto.Checked && next.Length != 0;
                    SaveIntegrations(config);
                    webDavTimer.Enabled = config.AutoSync;
                });
                dialog.ShowDialog(this);
            }
        }

        private async void StartWebDavSync(bool manual)
        {
            if (webDavRun != null)
            {
                if (manual) Feedback(Ui.T("同步正在进行…"));
                return;
            }
            if (String.IsNullOrWhiteSpace(Integrations.WebDavUrl))
            {
                if (!manual) return;
                ConfigureWebDav();
                if (String.IsNullOrWhiteSpace(Integrations.WebDavUrl)) return;
            }
            if (!CanRunDesktopCommand()) return;
            var config = Integrations.Copy();
            var notes = notebook.Notes.Select(note => note.Copy()).ToArray();
            var folders = notebook.Folders.Select(folder => folder.Copy()).ToArray();
            var privateIds = notebook.PrivateSyncIds.ToArray();
            long started = libraryRevision;
            var cancellation = new CancellationTokenSource();
            webDavRun = cancellation;
            if (manual) Feedback(Ui.T("同步正在进行…"));
            SyncPlan received = null;
            try
            {
                received = await Task.Run(() => {
                    var plan = new SyncPlan(storage, config);
                    try
                    {
                        plan.ReadLocal(notes, folders, cancellation.Token, privateIds);
                        using (var service = new WebDavSync(config)) plan.Exchange(service, cancellation.Token);
                        return plan;
                    }
                    catch { plan.Dispose(); throw; }
                });
                if (closing || IsDisposed || cancellation.IsCancellationRequested) return;
                if (started != libraryRevision || !received.FilesUnchanged() || !CanRunDesktopCommand() || paletteOpen || list.Capture)
                    throw new IOException(Ui.T("本地资料在同步期间有变化，已保留本地内容。请再次同步。"));
                if (!ApplySync(received)) throw new IOException(Ui.T("无法保存同步结果。"));
                received.SaveBaseline();
                lastSyncMessage = Ui.T("同步完成。");
                if (manual) Feedback(lastSyncMessage);
            }
            catch (OperationCanceledException)
            {
                lastSyncMessage = Ui.T("同步超时或已取消。");
                if (manual && !IsDisposed && !closing) Feedback(lastSyncMessage);
            }
            catch (Exception error)
            {
                FeatureLog.Write("sync", error.GetType().Name);
                lastSyncMessage = error is IOException || error is ArgumentException ? error.Message
                    : Ui.T("同步失败。请检查网络和 WebDAV 设置。");
                if (manual && !IsDisposed && !closing) Feedback(lastSyncMessage);
            }
            finally
            {
                if (received != null) received.Dispose();
                webDavRun = null;
                cancellation.Dispose();
            }
        }

        internal bool ApplySync(SyncPlan plan)
        {
            if (SyncMerge.Same(plan.Local, plan.Result)) return true;
            var oldNotes = notebook.Notes;
            var oldFolders = notebook.Folders;
            var oldTrash = notebook.Trash;
            var oldCleanup = notebook.PendingSyncCleanup;
            var before = Snapshot();
            var live = oldNotes.ToDictionary(note => note.Id);
            var versions = plan.Local.Notes.ToDictionary(entry => entry.Note.Id, entry => entry.Revision);
            var replacement = new List<Note>();
            var written = new List<Note>();
            var removed = new List<Note>();
            var movedToTrash = new List<TrashEntry>();
            var changed = new List<Note>();
            var replacedImages = new List<Note>();
            string folderId = CurrentFolderId;
            string query = search.Text;
            string previous = Selected == null ? "" : Selected.Id;
            bool committed = false;
            try
            {
                notebook.Folders = plan.Result.Folders.Select(folder => {
                    var copy = folder.Copy();
                    var original = oldFolders.Find(item => item.Id == folder.Id);
                    copy.ProjectPath = original == null ? Storage.NewProjectPath(notebook, copy.Name, copy.Id) : original.ProjectPath;
                    return copy;
                }).ToList();
                foreach (var record in plan.Result.Notes)
                {
                    string version;
                    if (versions.TryGetValue(record.Note.Id, out version) && version == record.Revision)
                    { replacement.Add(live[record.Note.Id]); continue; }
                    var incoming = record.Note.Copy();
                    Note previousImage;
                    if (live.TryGetValue(incoming.Id, out previousImage) && previousImage.Kind == "图片")
                        replacedImages.Add(previousImage);
                    if (incoming.Kind == "图片")
                    {
                        // Install the new image and sidecar before the atomic notes.xml swap,
                        // leaving the old image intact for Undo or an aborted transaction.
                        incoming.AssetDirectory = Path.Combine(storage.ProjectPath(notebook, incoming.FolderId),
                            Storage.SyncAssetsFolder, Guid.NewGuid().ToString("N"));
                        written.Add(incoming);
                        Directory.CreateDirectory(incoming.AssetDirectory);
                        File.Copy(plan.PreparedAsset(record.Asset), storage.ImagePath(incoming));
                        storage.WriteRemark(incoming, incoming.Text);
                    }
                    replacement.Add(incoming);
                    changed.Add(incoming);
                }
                var kept = new HashSet<string>(replacement.Select(note => note.Id));
                foreach (var image in oldNotes.Where(note => note.Kind == "图片" && !kept.Contains(note.Id)))
                {
                    movedToTrash.Add(storage.StageTrash(notebook, image, oldNotes.IndexOf(image)));
                    removed.Add(image);
                }
                notebook.Notes = replacement;
                notebook.Trash = oldTrash.Concat(movedToTrash).ToList();
                notebook.PendingSyncCleanup = oldCleanup.Concat(replacedImages.Where(Storage.IsManagedSyncRecord)
                    .Select(note => new Note { Id = note.Id, Kind = "图片", Created = note.Created, AssetDirectory = note.AssetDirectory }))
                    .GroupBy(storage.ImagePath, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
                if (!Save(true)) return false;
                committed = true;
            }
            finally
            {
                if (!committed)
                {
                    notebook.Folders = oldFolders;
                    notebook.Notes = oldNotes;
                    notebook.Trash = oldTrash;
                    notebook.PendingSyncCleanup = oldCleanup;
                    foreach (var note in written)
                        try { storage.RemoveRetiredSyncAsset(note); }
                        catch (Exception error) { FeatureLog.Write("sync-cleanup", error.GetType().Name); }
                    foreach (var entry in movedToTrash)
                        try { Storage.RemoveTrashFiles(entry); }
                        catch (Exception error) { FeatureLog.Write("sync-cleanup", error.GetType().Name); }
                }
            }
            if (preview != null) preview.Close();
            foreach (var note in removed) TryDeleteImage(note);
            foreach (var note in replacedImages) RememberSyncAsset(note);
            foreach (var image in changed.Concat(removed))
            {
                System.Drawing.Image thumbnail;
                if (thumbs.TryGetValue(image.Id, out thumbnail)) { thumbs.Remove(image.Id); thumbnail.Dispose(); }
            }
            RecordUndo(before);
            insertionPoint = null;
            RefreshFolders(folderId);
            if (query.Length != 0) search.Text = query;
            var selection = replacement.Find(note => note.Id == previous);
            if (selection != null && list.Items.Contains(selection)) list.SelectedItem = selection;
            foreach (var image in changed) QueueImageText(image, true);
            return true;
        }

        private void RememberSyncAsset(Note note)
        {
            retiredSyncAssets[storage.ImagePath(note)] = note;
        }

        private void CleanRetiredSyncAssets(bool keepUndo)
        {
            if (retiredSyncAssets.Count == 0) return;
            var referenced = notebook.Notes.Concat(notebook.Trash.Select(item => item.Note));
            try { referenced = referenced.Concat(storage.RecoveryImageReferences()); }
            catch (IOException error) { FeatureLog.Write("sync-cleanup", error.GetType().Name); return; }
            if (keepUndo) referenced = referenced.Concat(history.SelectMany(entry => entry.Notes));
            var paths = new HashSet<string>(referenced.Where(note => note.Kind == "图片").Select(storage.ImagePath),
                StringComparer.OrdinalIgnoreCase);
            foreach (var retired in retiredSyncAssets.ToArray())
            {
                if (paths.Contains(retired.Key)) continue;
                try
                {
                    storage.RemoveRetiredSyncAsset(retired.Value);
                    retiredSyncAssets.Remove(retired.Key);
                    notebook.PendingSyncCleanup.RemoveAll(note => String.Equals(storage.ImagePath(note), retired.Key,
                        StringComparison.OrdinalIgnoreCase));
                }
                catch (IOException error) { FeatureLog.Write("sync-cleanup", error.GetType().Name); }
                catch (UnauthorizedAccessException error) { FeatureLog.Write("sync-cleanup", error.GetType().Name); }
            }
        }
    }
}
