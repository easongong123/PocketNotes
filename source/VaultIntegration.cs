using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PocketNotes
{
    public sealed class PrivateCleanupItem
    {
        public Note Image;
        public string TrashDirectory;

        public PrivateCleanupItem() { }

        internal PrivateCleanupItem(Note image, string trashDirectory = null)
        {
            Image = new Note { Id = image.Id, Created = image.Created, Kind = "图片", AssetDirectory = image.AssetDirectory };
            TrashDirectory = trashDirectory;
        }

        internal static bool IsValid(PrivateCleanupItem item)
        {
            Guid id;
            if (item == null || item.Image == null || item.Image.Kind != "图片"
                || !Guid.TryParseExact(item.Image.Id, "N", out id)
                || (!String.IsNullOrEmpty(item.Image.AssetDirectory) && !Path.IsPathRooted(item.Image.AssetDirectory))) return false;
            if (String.IsNullOrEmpty(item.TrashDirectory)) return true;
            if (!Path.IsPathRooted(item.TrashDirectory)) return false;
            try
            {
                string directory = Path.GetFullPath(item.TrashDirectory);
                return Guid.TryParseExact(Path.GetFileName(directory), "N", out id)
                    && String.Equals(Path.GetFileName(Path.GetDirectoryName(directory)), ".trash", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (PathTooLongException) { return false; }
        }
    }

    internal sealed partial class MainWindow
    {
        private bool vaultOpen;
        private readonly HashSet<string> checkedPrivateSyncIds = new HashSet<string>(StringComparer.Ordinal);

        private void OpenPrivateVault(Note[] suggested)
        {
            if (vaultOpen || !CanRunDesktopCommand()) return;
            vaultOpen = true;
            try
            {
                var vault = new PrivateVault(storage.IntegrationPath("private-v1"));
                using (var session = vault.Exists ? UnlockPrivateVault(vault) : CreatePrivateVault(vault))
                {
                    if (session == null) return;
                    if (webDavRun == null && !ReconcilePrivateSync(session))
                        MessageBox.Show(this, Ui.T("私密夹已解锁，但部分旧文件未能清理。请关闭占用文件的程序，下次解锁时会重试。"), Text,
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    var selected = suggested.Where(notebook.Notes.Contains).Distinct().ToArray();
                    using (var dialog = new VaultWindow(session, () => selected.Count(notebook.Notes.Contains), Font, theme,
                        () => MoveIntoPrivateVault(session, selected),
                        entry => RestorePrivateEntry(session, entry),
                        owner => ChangePrivatePassword(session, owner)))
                        dialog.ShowDialog(this);
                }
            }
            finally { vaultOpen = false; }
        }

        private bool ReconcilePrivateSync(VaultSession session)
        {
            bool pendingCleaned = RetryPrivateCleanup();
            var ordinary = new HashSet<string>(notebook.Notes.Select(note => note.Id)
                .Concat(notebook.Trash.Select(item => item.Note.Id)), StringComparer.Ordinal);
            var archived = new HashSet<string>(session.Entries.Select(entry => entry.Note.Id)
                .Where(id => !ordinary.Contains(id) && !checkedPrivateSyncIds.Contains(id)), StringComparer.Ordinal);
            if (archived.Count == 0) return pendingCleaned;
            var previous = notebook.PrivateSyncIds;
            bool saved = true;
            if (archived.Except(previous).Any())
            {
                notebook.PrivateSyncIds = previous.Concat(archived).Distinct(StringComparer.Ordinal).ToList();
                saved = Save(true);
                if (!saved) notebook.PrivateSyncIds = previous;
            }
            bool cleaned = CleanPrivateSyncCopies(archived, new Note[0]);
            if (saved && cleaned) checkedPrivateSyncIds.UnionWith(archived);
            return pendingCleaned && saved && cleaned;
        }

        private VaultSession CreatePrivateVault(PrivateVault vault)
        {
            string recovery = VaultKeyFile.NewRecoveryCode();
            VaultSession session = null;
            if (!PromptPrivatePassword(this, Ui.T("创建私密夹"), async password => {
                using (var form = new IntegrationForm(Ui.T("保存恢复码"), Font, theme, 565, 220))
                {
                    var code = form.TextField(Ui.T("恢复码"), recovery);
                    code.ReadOnly = true;
                    form.Notice(Ui.T("请把恢复码保存在其他安全的地方。忘记密码时可以用它重设，两样都丢失就无法打开私密夹。"));
                    var copy = form.Button(Ui.T("复制恢复码"));
                    copy.Click += delegate {
                        try { Clipboard.SetText(code.Text); form.Status(Ui.T("已复制")); }
                        catch (System.Runtime.InteropServices.ExternalException) { form.Status(Ui.T("剪贴板正忙，请再试一次")); }
                    };
                    var finish = form.Button(Ui.T("完成"));
                    finish.DialogResult = DialogResult.OK;
                    form.AddClose();
                    form.AcceptButton = null;
                    if (form.ShowDialog(Form.ActiveForm ?? this) != DialogResult.OK) return false;
                }
                session = await Task.Run(() => vault.Create(password, recovery));
                return true;
            })) return null;
            return session;
        }

        private VaultSession UnlockPrivateVault(PrivateVault vault)
        {
            VaultSession session = null;
            bool recovery = false, busy = false;
            using (var form = new IntegrationForm(Ui.T("解锁私密夹"), Font, theme, 510, 190))
            {
                var secret = form.TextField(Ui.T("密码"), "", true);
                secret.MaxLength = 256;
                var switchMode = form.Button(Ui.T("忘记密码？"));
                var unlock = form.Button(Ui.T("解锁"));
                form.AddClose();
                form.AcceptButton = unlock;
                form.FormClosing += delegate(object sender, FormClosingEventArgs e) { if (busy) e.Cancel = true; };
                switchMode.Click += delegate {
                    recovery = !recovery;
                    secret.Clear();
                    var label = (Label)((TableLayoutPanel)secret.Parent).GetControlFromPosition(0, 0);
                    secret.AccessibleName = label.Text = recovery ? Ui.T("恢复码") : Ui.T("密码");
                    secret.UseSystemPasswordChar = !recovery;
                    switchMode.Text = recovery ? Ui.T("使用密码") : Ui.T("忘记密码？");
                    form.Status(recovery ? Ui.T("输入恢复码即可重设密码。") : "");
                    secret.Focus();
                };
                unlock.Click += async delegate {
                    if (busy || secret.Text.Length == 0) return;
                    string supplied = secret.Text;
                    secret.Clear();
                    busy = true;
                    unlock.Enabled = switchMode.Enabled = secret.Enabled = false;
                    form.Status(Ui.T("正在解锁…"));
                    try
                    {
                        session = await Task.Run(() => vault.Unlock(supplied, recovery));
                    }
                    catch (CryptographicException) { form.Status(Ui.T("密码或恢复码不正确，或私密夹已损坏。")); }
                    catch (Exception error)
                    {
                        FeatureLog.Write("vault", error.GetType().Name);
                        form.Status(Ui.T("无法读取私密夹。"));
                    }
                    finally { busy = false; unlock.Enabled = switchMode.Enabled = secret.Enabled = true; }
                    if (session != null) form.DialogResult = DialogResult.OK;
                    else secret.Focus();
                };
                form.ActiveControl = secret;
                if (form.ShowDialog(this) != DialogResult.OK) return null;
            }
            if (!recovery) return session;
            try
            {
                if (ChangePrivatePassword(session, this)) return session;
            }
            catch { session.Dispose(); throw; }
            session.Dispose();
            return null;
        }

        private bool ChangePrivatePassword(VaultSession session, IWin32Window owner)
        {
            return PromptPrivatePassword(owner, Ui.T("设置新密码"),
                async password => {
                    await Task.Run(() => session.ChangePassword(password));
                    return true;
                });
        }

        private bool PromptPrivatePassword(IWin32Window owner, string title, Func<string, Task<bool>> commit)
        {
            bool busy = false;
            using (var form = new IntegrationForm(title, Font, theme, 520, 228))
            {
                var password = form.TextField(Ui.T("新密码"), "", true);
                var repeat = form.TextField(Ui.T("确认密码"), "", true);
                password.MaxLength = repeat.MaxLength = 256;
                form.Notice(Ui.T("至少输入 10 个字符。可以用一句好记的话。"));
                var save = form.Button(Ui.T("保存"));
                form.AcceptButton = save;
                form.AddClose();
                form.FormClosing += delegate(object sender, FormClosingEventArgs e) { if (busy) e.Cancel = true; };
                save.Click += async delegate {
                    if (busy) return;
                    string value = password.Text;
                    if (value != repeat.Text) { form.Status(Ui.T("两次密码输入不一致。")); return; }
                    try { VaultKeyFile.ValidatePassword(value); }
                    catch (ArgumentException error) { form.Status(error.Message); return; }
                    busy = true;
                    save.Enabled = password.Enabled = repeat.Enabled = false;
                    form.Status(Ui.T("正在保存…"));
                    bool success = false;
                    try
                    {
                        success = await commit(value);
                        if (!success) form.Status(Ui.T("已取消创建私密夹。可重新确认恢复码，或关闭此窗口。"));
                    }
                    catch (Exception error)
                    {
                        FeatureLog.Write("vault", error.GetType().Name);
                        form.Status(Ui.T("无法保存私密夹。"));
                    }
                    finally { busy = false; save.Enabled = password.Enabled = repeat.Enabled = true; }
                    if (success) form.DialogResult = DialogResult.OK;
                };
                form.ActiveControl = password;
                return form.ShowDialog(owner) == DialogResult.OK;
            }
        }

        internal async Task<string> MoveIntoPrivateVault(VaultSession session, Note[] selected)
        {
            if (webDavRun != null) return Ui.T("正在同步，请完成后再移入私密夹。");
            var sources = selected.Where(notebook.Notes.Contains).Distinct().ToArray();
            if (sources.Length == 0) return Ui.T("请先在普通列表中选择要移入的内容。");
            var records = await Task.Run(() => session.Add(sources, storage));
            var ids = new HashSet<string>(sources.Select(note => note.Id), StringComparer.Ordinal);
            var previousNotes = notebook.Notes;
            var previousTrash = notebook.Trash;
            var previousPrivateSyncIds = notebook.PrivateSyncIds;
            var previousCleanup = notebook.PendingPrivateCleanup;
            string previousLastNote = notebook.LastNote;
            var trash = previousTrash.Where(item => ids.Contains(item.Note.Id)).ToArray();
            var oldImages = sources.Concat(history.SelectMany(item => item.Notes))
                .Concat(retiredImages.Values).Concat(retiredSyncAssets.Values).Concat(notebook.PendingSyncCleanup)
                .Where(note => note.Kind == "图片" && ids.Contains(note.Id))
                .GroupBy(note => storage.ImagePath(note), StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToArray();
            notebook.Notes = previousNotes.Where(note => !ids.Contains(note.Id)).ToList();
            notebook.Trash = previousTrash.Except(trash).ToList();
            notebook.PrivateSyncIds = previousPrivateSyncIds.Concat(ids).Distinct(StringComparer.Ordinal).ToList();
            notebook.PendingPrivateCleanup = previousCleanup.Concat(oldImages.Select(note => new PrivateCleanupItem(note)))
                .Concat(trash.Select(item => new PrivateCleanupItem(item.Note, item.Directory))).ToList();
            if (ids.Contains(notebook.LastNote)) notebook.LastNote = "";
            if (!Save(true, protectRecovery: true))
            {
                notebook.Notes = previousNotes;
                notebook.Trash = previousTrash;
                notebook.PrivateSyncIds = previousPrivateSyncIds;
                notebook.PendingPrivateCleanup = previousCleanup;
                notebook.LastNote = previousLastNote;
                await Task.Run(() => session.Remove(records));
                return Ui.T("普通列表未能保存，移入已取消。");
            }

            if (previewedImage != null && ids.Contains(previewedImage.Id)) preview.Close();
            foreach (var entry in history)
                entry.Notes = entry.Notes.Where(note => !ids.Contains(note.Id)).ToArray();
            foreach (var note in sources)
            {
                retiredImages.Remove(note.Id);
                pendingCaptureNames.Remove(note.Id);
                storage.ForgetSearchRemark(note.Id);
                Image thumbnail;
                if (thumbs.TryGetValue(note.Id, out thumbnail)) { thumbs.Remove(note.Id); thumbnail.Dispose(); }
            }
            if (insertionPoint != null && ids.Contains(insertionPoint.Id)) insertionPoint = null;
            RefreshList();

            bool success = RetryPrivateCleanup();
            bool syncCleaned = CleanPrivateSyncCopies(ids, oldImages);
            if (syncCleaned) checkedPrivateSyncIds.UnionWith(ids);
            success &= syncCleaned;
            bool recentlyCaptured = lastCaptured != null && ids.Contains(lastCaptured.Id);
            if (recentlyCaptured) lastCaptured = null;
            string result = success ? Ui.Format("已移入 {0} 项。", "Moved {0} items to the private vault.", sources.Length)
                : Ui.T("已加密移入，但部分旧文件未能清理。请检查普通项目目录或回收站。");
            return recentlyCaptured ? result + " " + Ui.T("这张截图可能还在 Windows 剪贴板或历史中。") : result;
        }

        private bool RetryPrivateCleanup()
        {
            var pending = notebook.PendingPrivateCleanup;
            if (pending.Count == 0) return true;
            var active = new HashSet<string>(notebook.Notes.Select(note => note.Id)
                .Concat(notebook.Trash.Select(item => item.Note.Id)), StringComparer.OrdinalIgnoreCase);
            var privateIds = new HashSet<string>(notebook.PrivateSyncIds, StringComparer.OrdinalIgnoreCase);
            var remaining = new List<PrivateCleanupItem>();
            foreach (var item in pending)
            {
                var note = item.Image;
                if (active.Contains(note.Id) || !privateIds.Contains(note.Id))
                    continue;
                bool cleaned = TryPrivateCleanup(() => {
                    if (!String.IsNullOrEmpty(item.TrashDirectory))
                    {
                        File.GetAttributes(Path.GetPathRoot(item.TrashDirectory));
                        try { Storage.RemoveTrashFiles(new TrashEntry { Note = note, Directory = item.TrashDirectory }); }
                        catch (DirectoryNotFoundException) { }
                        return;
                    }
                    string path = storage.ImagePath(note);
                    File.GetAttributes(Path.GetPathRoot(path));
                    storage.RemoveRetiredSyncAsset(note);
                    retiredSyncAssets.Remove(path);
                    notebook.PendingSyncCleanup.RemoveAll(old => String.Equals(storage.ImagePath(old), path, StringComparison.OrdinalIgnoreCase));
                });
                cleaned &= TryPrivateCleanup(() => storage.RemoveAnnotationLayers(note.Id));
                cleaned &= TryPrivateCleanup(() => {
                    if (imageText != null) imageText.ForgetPrivate(note.Id);
                    else ImageTextIndex.DeleteCache(storage.ImageTextDirectory, note.Id);
                });
                if (!cleaned) remaining.Add(item);
            }
            if (remaining.Count == pending.Count) return false;
            notebook.PendingPrivateCleanup = remaining;
            if (Save(true)) return remaining.Count == 0;
            notebook.PendingPrivateCleanup = pending;
            return false;
        }

        private bool CleanPrivateSyncCopies(ISet<string> ids, IEnumerable<Note> oldImages)
        {
            var projects = notebook.Folders.Concat(history.SelectMany(entry => entry.Folders))
                .Select(project => project.ProjectPath).Concat(new[] { notebook.InboxPath })
                .Concat(oldImages.Select(note => Storage.SyncAssetProject(note.AssetDirectory) ?? note.AssetDirectory))
                .Where(path => !String.IsNullOrWhiteSpace(path) && Path.IsPathRooted(path))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            bool success = storage.MinimizeSyncBaselines();
            foreach (string project in projects)
                success &= TryPrivateCleanup(() => Storage.RemovePrivateSyncCopies(project, ids));
            return success;
        }

        private static bool TryPrivateCleanup(Action action)
        {
            try { action(); return true; }
            catch (IOException error) { FeatureLog.Write("vault-cleanup", error.GetType().Name); return false; }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("vault-cleanup", error.GetType().Name); return false; }
        }

        internal async Task<string> RestorePrivateEntry(VaultSession session, VaultEntry entry)
        {
            var note = entry.Note.Copy();
            note.Id = Guid.NewGuid().ToString("N");
            note.FolderId = CurrentFolderId;
            if (note.Kind == "图片")
            {
                note.AssetDirectory = storage.ProjectPath(notebook, note.FolderId);
                try
                {
                    await Task.Run(() => {
                        byte[] image = session.ReadImage(entry);
                        try
                        {
                            storage.SaveImage(note, image);
                            storage.WriteRemark(note, note.Text);
                        }
                        finally { VaultCrypto.Wipe(image); }
                    });
                }
                catch { TryPrivateCleanup(() => storage.RemoveAssets(note)); throw; }
            }
            notebook.Notes.Add(note);
            if (!Save(true))
            {
                notebook.Notes.Remove(note);
                if (note.Kind == "图片") TryPrivateCleanup(() => storage.RemoveAssets(note));
                return Ui.T("无法放回普通列表，内容仍在私密夹。");
            }
            foreach (var historyEntry in history)
            {
                var copy = note.Copy();
                if (!historyEntry.Folders.Any(folder => folder.Id == copy.FolderId)) copy.FolderId = "";
                historyEntry.Notes = historyEntry.Notes.Concat(new[] { copy }).ToArray();
            }
            ClearSearch();
            QueueImageText(note);
            RefreshList(note);
            try { await Task.Run(() => session.Remove(new[] { entry })); }
            catch (Exception error)
            {
                FeatureLog.Write("vault", error.GetType().Name);
                return Ui.T("已放回普通列表，私密夹里的副本仍保留。");
            }
            return Ui.T("已放回当前文件夹。");
        }
    }
}
