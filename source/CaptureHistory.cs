using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PocketNotes
{
    internal sealed partial class MainWindow
    {
        private readonly HashSet<string> pendingCaptureNames = new HashSet<string>(StringComparer.Ordinal);

        private void RefineCaptureNames()
        {
            if (pendingCaptureNames.Count == 0) return;
            var updates = new List<KeyValuePair<Note, string>>();
            foreach (string id in pendingCaptureNames.ToArray())
            {
                var note = notebook.Notes.Find(item => item.Id == id);
                if (note == null) { pendingCaptureNames.Remove(id); continue; }
                var content = imageText.RecognizedText(id);
                if (content == null) continue;
                pendingCaptureNames.Remove(id);
                string name = AssetMetadata.CaptureName(note, content);
                if (name == note.OriginalName) continue;
                updates.Add(new KeyValuePair<Note, string>(note, note.OriginalName));
                note.OriginalName = name;
            }
            if (updates.Count == 0) return;
            if (!Save(true))
            {
                foreach (var update in updates) update.Key.OriginalName = update.Value;
            }
            else list.Invalidate();
        }

        private void RenameFromImageText(Note note)
        {
            string previous = note.OriginalName;
            string text = imageText == null ? null : imageText.RecognizedText(note.Id);
            note.OriginalName = AssetMetadata.CaptureName(note, text);
            if (!Save()) { note.OriginalName = previous; return; }
            if (text == null && imageText != null)
            {
                pendingCaptureNames.Add(note.Id);
                QueueImageText(note, false, true);
            }
            RefreshList(note);
            Feedback(Ui.Format("图片名已更新为 {0}", "Image named {0}", note.OriginalName));
        }

        private sealed class AssetChoice
        {
            internal Note Note;
            internal string Title;
            public override string ToString() { return Title; }
        }

        private string ProjectName(Note note) { return NameForProject(note.FolderId); }

        private string NameForProject(string id)
        {
            var folder = notebook.Folders.Find(item => item.Id == id);
            return folder == null ? Ui.T("收件箱") : folder.Name;
        }

        private void ShowCaptureHistory()
        {
            string query;
            var hit = ChooseCapture(null, Ui.T("截图历史"), out query);
            if (hit != null) OpenAsset(hit, query);
        }

        private void OpenAsset(Note hit, string query)
        {
            if (CurrentFolderId != hit.FolderId) RefreshFolders(hit.FolderId);
            ClearSearch();
            RefreshList(hit);
            OpenImageWithTextHit(hit, query);
        }

        private Note ChooseCapture(Note excluded, string title, out string searchTerm)
        {
            searchTerm = "";
            using (var form = new IntegrationForm(title, Font, theme, 740, 510))
            using (var menu = excluded == null ? new ContextMenuStrip() : null)
            {
                var entries = notebook.Notes.Where(note => note.Kind == "图片" && note != excluded)
                    .OrderByDescending(note => note.Created).ThenBy(note => note.Id).ToArray();
                var query = form.TextField(Ui.T("搜索"), "");
                query.MaxLength = 256;
                var project = Choice(form, Ui.T("按项目筛选"), Ui.T("所有项目"), entries.Select(ProjectName));
                var date = Choice(form, Ui.T("按日期筛选"), Ui.T("所有日期"), entries.Select(CaptureDate), true);
                var source = Choice(form, Ui.T("按来源筛选"), Ui.T("所有来源"), entries.Select(note => note.SourceApplication));
                var tags = Choice(form, Ui.T("按标签筛选"), Ui.T("所有标签"),
                    entries.SelectMany(note => AssetMetadata.Tags(note, storage.ReadSearchRemark(note))));
                var results = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true,
                    AccessibleName = Ui.T("截图历史") };
                form.Body(results);
                var open = form.Button(Ui.T(excluded == null ? "打开图片" : "插入关联"));
                form.AddClose();
                form.AcceptButton = open;
                open.Click += delegate { if (results.SelectedItem != null) form.DialogResult = DialogResult.OK; };
                results.DoubleClick += delegate { open.PerformClick(); };
                if (menu != null)
                {
                    menu.Items.Add(Ui.T("导出 ZIP"), null, delegate {
                        var item = results.SelectedItem as AssetChoice;
                        if (item != null) ExportCapturedItem(item.Note, "zip", form);
                    });
                    menu.Items.Add(Ui.T("生成 Markdown"), null, delegate {
                        var item = results.SelectedItem as AssetChoice;
                        if (item != null) ExportCapturedItem(item.Note, "md", form);
                    });
                    menu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
                        e.Cancel = results.SelectedItem == null;
                    };
                    results.MouseDown += delegate(object sender, MouseEventArgs e) {
                        if (e.Button == MouseButtons.Right) results.SelectedIndex = results.IndexFromPoint(e.Location);
                    };
                    theme.ApplyMenu(menu);
                    results.ContextMenuStrip = menu;
                }
                Action refresh = delegate {
                    var selected = results.SelectedItem as AssetChoice;
                    string term = query.Text.Trim();
                    var matched = entries.Where(note =>
                        (project.SelectedIndex <= 0 || ProjectName(note) == project.Text)
                        && (date.SelectedIndex <= 0 || CaptureDate(note) == date.Text)
                        && (source.SelectedIndex <= 0 || String.Equals(note.SourceApplication, source.Text, StringComparison.OrdinalIgnoreCase))
                        && (tags.SelectedIndex <= 0 || AssetMetadata.Tags(note, storage.ReadSearchRemark(note))
                            .Contains(tags.Text, StringComparer.OrdinalIgnoreCase))
                        && MatchesSearch(note, term));
                    results.BeginUpdate();
                    try
                    {
                        results.Items.Clear();
                        foreach (var note in matched)
                        {
                            var item = new AssetChoice { Note = note,
                                Title = note.Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + "  ·  " + ProjectName(note)
                                    + (String.IsNullOrEmpty(note.SourceApplication) ? "" : "  ·  " + note.SourceApplication)
                                    + "  ·  " + Storage.OriginalImageName(note) };
                            results.Items.Add(item);
                            if (selected != null && note == selected.Note) results.SelectedItem = item;
                        }
                        if (results.SelectedIndex < 0 && results.Items.Count != 0) results.SelectedIndex = 0;
                    }
                    finally { results.EndUpdate(); }
                    open.Enabled = results.Items.Count != 0;
                    form.Status(Ui.Format("{0} 张截图", "{0} screenshots", results.Items.Count));
                };
                query.TextChanged += delegate { refresh(); };
                foreach (var filter in new[] { project, date, source, tags }) filter.SelectedIndexChanged += delegate { refresh(); };
                form.ActiveControl = query;
                refresh();
                ImageTextChanged += refresh;
                try
                {
                    if (form.ShowDialog(this) != DialogResult.OK || results.SelectedItem == null) return null;
                    searchTerm = query.Text.Trim();
                    return ((AssetChoice)results.SelectedItem).Note;
                }
                finally { ImageTextChanged -= refresh; }
            }
        }

        private static string CaptureDate(Note note)
        {
            return note.Created.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static ComboBox Choice(IntegrationForm form, string label, string any, IEnumerable<string> values, bool newestFirst = false)
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            box.Items.Add(any);
            var options = values.Where(value => !String.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase);
            foreach (string option in newestFirst ? options.Reverse() : options) box.Items.Add(option);
            box.SelectedIndex = 0;
            form.Field(label, box);
            return box;
        }

        private void EditAssetTags(Note note)
        {
            var before = Snapshot();
            string previous = note.Tags;
            using (var editor = new Editor(Font, theme, Ui.T("编辑标签"), Ui.T("用空格或逗号分隔标签"), note.Tags ?? "", true, true))
            {
                if (Motion.ShowDialog(editor, this) != DialogResult.OK) return;
                note.Tags = String.Join(", ", AssetMetadata.ExplicitTags(editor.Value));
                if (!Save()) { note.Tags = previous; return; }
            }
            RecordUndo(before);
            RefreshList(note);
        }

        private void LinkAsset(Note note)
        {
            string term;
            var other = ChooseCapture(note, Ui.T("关联另一张截图"), out term);
            if (other == null) return;
            string old = storage.ReadRemark(note), link = "@[[" + other.Id + "]]";
            if (old.Contains(link)) return;
            var before = Snapshot();
            if (!EditImageRemark(note, old.TrimEnd() + (old.Length == 0 ? "" : Environment.NewLine) + link, before)) return;
            RecordUndo(before);
            RefreshList(note);
            Feedback(Ui.T("已添加截图关联。"));
        }

        private IEnumerable<Note> RelatedAssets(Note note)
        {
            foreach (System.Text.RegularExpressions.Match match in AssetMetadata.Link.Matches(storage.ReadRemark(note)))
            {
                var target = notebook.Notes.Find(item => item.Kind == "图片" && item.Id == match.Groups[1].Value);
                if (target != null) yield return target;
            }
        }
    }
}
