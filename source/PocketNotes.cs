using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Serialization;

namespace PocketNotes
{
    public sealed class Note
    {
        public string Id = Guid.NewGuid().ToString("N");
        public DateTime Created = DateTime.UtcNow;
        public string Kind = "文字";
        public string Text = "";
        public string Tags = "";
        public string ImageHash = "";
        public string OriginalName = "";
        public string SourceTitle = "";
        public string SourceApplication = "";
        public int CaptureX, CaptureY, CaptureWidth, CaptureHeight;
        public string AssetDirectory = "";
        public string FolderId = "";
        public bool Pinned;
        public bool SyncConflict;
        internal Note Copy() { return (Note)MemberwiseClone(); }
        public override string ToString()
        {
            return String.IsNullOrWhiteSpace(Text) ? Kind : Text;
        }
    }

    public sealed class Notebook
    {
        public List<Note> Notes = new List<Note>();
        public List<NoteFolder> Folders = new List<NoteFolder>();
        public string Hotkey = "J";
        public string CaptureKey = "S";
        public string ProjectRoot = "";
        public string InboxPath = "";
        public int TrashDays;
        public List<TrashEntry> Trash = new List<TrashEntry>();
        public List<string> PrivateSyncIds = new List<string>();
        public List<Note> PendingSyncCleanup = new List<Note>();
        public List<PrivateCleanupItem> PendingPrivateCleanup = new List<PrivateCleanupItem>();
        public string Theme = Appearance.DefaultId;
        public bool OnTop = true;
        public bool HasBallPosition;
        public int BallX;
        public int BallY;
        public int BallSize = FloatingBall.DefaultLogicalSize;
        public bool ShowFloatingBall = true;
        public string BallShape = "circle";
        public string IconTheme = AppIcon.Cactus;
        public string CaptureWatermark = "";
        public int RecorderRate = 2;
        public int RecorderQuality = 1;
        public int RecorderDelay = 1;
        public bool RecorderCursor = true;
        public List<string> CaptureColors = new List<string>();
        public string LastFolder = "";
        public string LastNote = "";
        public int LastScroll;
        public int LastListTop;
        public bool QuickStartShown = true;
        public List<FolderDraft> Drafts = new List<FolderDraft>();
        public string Language = "zh";
        public InterfaceSizes InterfaceSizes = new InterfaceSizes();
        public bool ClearGlass = true;
        public string Backdrop = "";
        public int BackgroundOpacity = 84;
        public int WindowX, WindowY, WindowWidth, WindowHeight;
    }

    public sealed class NoteFolder
    {
        public string Id;
        public string Name;
        public string ProjectPath;
        internal NoteFolder Copy() { return (NoteFolder)MemberwiseClone(); }
        public override string ToString() { return Id == "" && Name == "收件箱" ? Ui.T(Name) : Name; }
    }

    internal sealed partial class Storage
    {
        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(Notebook));
        private readonly string folder;
        private readonly string index;
        private readonly string recoveryIndex;
        private readonly string recoveryPending;
        internal string DataFolder { get { return folder; } }
        internal bool RecoveredIndex { get; private set; }

        public Storage(string folder)
        {
            this.folder = folder;
            Directory.CreateDirectory(folder);
            index = Path.Combine(folder, "notes.xml");
            recoveryIndex = Path.Combine(folder, "notes.recovery.xml");
            recoveryPending = Path.Combine(folder, "notes.recovery.pending");
        }

        public Notebook Load()
        {
            RecoveredIndex = false;
            Exception primaryError, recoveryError;
            var notebook = ReadIndex(index, out primaryError);
            if (notebook == null)
            {
                recoveryError = null;
                bool recoveryIsPending = RecoveryUpdatePending();
                if (!recoveryIsPending) notebook = ReadIndex(recoveryIndex, out recoveryError);
                if (notebook != null)
                {
                    RecoveredIndex = true;
                    if (!(primaryError is IOException) && !(primaryError is UnauthorizedAccessException))
                    {
                        try { CopyIndex(recoveryIndex, index); }
                        catch (IOException error) { FeatureLog.Write("index-recovery", error.GetType().Name); }
                        catch (UnauthorizedAccessException error) { FeatureLog.Write("index-recovery", error.GetType().Name); }
                    }
                    FeatureLog.Write("storage", "Notebook recovered from the last complete local index.");
                }
                else if (primaryError != null || recoveryError != null || recoveryIsPending)
                    throw new InvalidDataException(Ui.T("无法读取笔记索引，且没有可用的本地恢复副本。原有文件已保留。"),
                        primaryError ?? recoveryError);
                else
                {
                    if (Directory.EnumerateFiles(folder, "*.png").Any(path => {
                            Guid id;
                            return Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out id);
                        }) || HasUnindexedProjectImages(Path.Combine(folder, "projects"), false)
                        || HasUnindexedProjectImages(DefaultProjectRoot, true))
                        throw new InvalidDataException("两个笔记索引均缺失，但发现旧项目图片。请先备份资料目录和项目目录，再恢复索引。");
                    notebook = new Notebook {
                        Language = Ui.NormalizeLanguage(System.Globalization.CultureInfo.CurrentUICulture.Name),
                        QuickStartShown = false
                    };
                }
            }
            if (notebook.Hotkey == notebook.CaptureKey) notebook.CaptureKey = notebook.Hotkey == "S" ? "C" : "S";
            if (notebook.Backdrop == "clear") { notebook.Backdrop = "soft"; notebook.ClearGlass = true; }
            notebook.BallSize = FloatingBall.NormalizeSize(notebook.BallSize);
            notebook.BallShape = FloatingBall.NormalizeShape(notebook.BallShape);
            notebook.IconTheme = AppIcon.Normalize(notebook.IconTheme);
            notebook.Language = Ui.NormalizeLanguage(notebook.Language);
            notebook.InterfaceSizes = (notebook.InterfaceSizes ?? new InterfaceSizes()).Normalized();
            InitializeProjects(notebook);
            notebook.PendingSyncCleanup = (notebook.PendingSyncCleanup ?? new List<Note>())
                .Where(IsManagedSyncRecord).ToList();
            notebook.PendingPrivateCleanup = (notebook.PendingPrivateCleanup ?? new List<PrivateCleanupItem>())
                .Where(PrivateCleanupItem.IsValid).ToList();
            return notebook;
        }

        public void Save(Notebook notebook, bool protectRecovery = false)
        {
            bool marked = false, removedRecovery = false;
            byte[] previousRecovery = null;
            try
            {
                AtomicFile.Write(index, temp => {
                    using (var stream = File.Create(temp))
                    {
                        Serializer.Serialize(stream, notebook);
                        stream.Flush(true);
                    }
                    if (!RecoveryUpdatePending())
                    {
                        AtomicFile.Write(recoveryPending, flag => {
                            using (var stream = File.Create(flag)) stream.Flush(true);
                        }, overwrite: false);
                        marked = true;
                    }
                    // Moving a note to the vault must not leave its plaintext in a stale recovery file.
                    if (protectRecovery)
                    {
                        if (marked)
                        {
                            try { previousRecovery = File.ReadAllBytes(recoveryIndex); }
                            catch (FileNotFoundException) { }
                        }
                        File.Delete(recoveryIndex);
                        removedRecovery = true;
                    }
                });
            }
            catch
            {
                if (marked)
                {
                    try
                    {
                        if (removedRecovery && previousRecovery != null)
                            AtomicFile.Write(recoveryIndex, temp => File.WriteAllBytes(temp, previousRecovery), overwrite: false);
                        File.Delete(recoveryPending);
                    }
                    catch (IOException error) { FeatureLog.Write("index-recovery", error.GetType().Name); }
                    catch (UnauthorizedAccessException error) { FeatureLog.Write("index-recovery", error.GetType().Name); }
                }
                throw;
            }
            finally { if (previousRecovery != null) VaultCrypto.Wipe(previousRecovery); }
            try
            {
                CopyIndex(index, recoveryIndex);
                File.Delete(recoveryPending);
            }
            catch (IOException error) { FeatureLog.Write("index-recovery", error.GetType().Name); }
            catch (UnauthorizedAccessException error) { FeatureLog.Write("index-recovery", error.GetType().Name); }
        }

        private bool RecoveryUpdatePending()
        {
            try { File.GetAttributes(recoveryPending); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private static Notebook ReadIndex(string path, out Exception error)
        {
            error = null;
            try
            {
                using (var stream = File.OpenRead(path))
                using (var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                {
                    var value = (Notebook)Serializer.Deserialize(xml);
                    if (value == null) throw new InvalidDataException();
                    while (xml.Read()) { }
                    return value;
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (InvalidOperationException invalid) { error = invalid; }
            catch (InvalidDataException invalid) { error = invalid; }
            catch (XmlException invalid) { error = invalid; }
            catch (IOException unavailable) { error = unavailable; }
            catch (UnauthorizedAccessException unavailable) { error = unavailable; }
            return null;
        }

        private static void CopyIndex(string source, string destination)
        {
            AtomicFile.Write(destination, temp => {
                using (var input = File.OpenRead(source))
                using (var output = File.Create(temp))
                {
                    input.CopyTo(output);
                    output.Flush(true);
                }
            });
        }

        public string ImagePath(Note note)
        {
            return Path.Combine(String.IsNullOrEmpty(note.AssetDirectory) ? folder : note.AssetDirectory, ImageFileName(note));
        }

        public Bitmap LoadImage(Note note)
        {
            using (var image = Image.FromFile(ImagePath(note))) return new Bitmap(image);
        }

        internal Bitmap LoadThumbnail(Note note, Size limit)
        {
            using (var source = Image.FromFile(ImagePath(note)))
            {
                double scale = Math.Min(1, Math.Min(limit.Width / (double)source.Width, limit.Height / (double)source.Height));
                return new Bitmap(source, Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)));
            }
        }

        public Size ReadImageSize(Note note)
        {
            using (var image = Image.FromFile(ImagePath(note))) return image.Size;
        }

        public void SaveImage(Note note, byte[] png)
        {
            string path = ImagePath(note);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                file.Write(png, 0, png.Length);
        }
    }

    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            bool atSignIn = args.Length == 1 && String.Equals(args[0], StartupRegistration.LaunchArgument, StringComparison.OrdinalIgnoreCase);
            CommandLine command;
            try
            {
                command = atSignIn ? null : CommandLine.Parse(args);
                if (command != null) command.Validate();
            }
            catch (Exception error) { CommandLine.WriteConsole(error.Message, true); return 2; }
            if (command != null && command.Kind == CommandLine.Help)
            {
                CommandLine.WriteConsole("Usage: PocketNotes.exe [--capture | --add-text TEXT | --stdin | --help]", false);
                return 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PocketNotes");
            string inbox = CommandInbox.PathFor(folder);
            bool created;
            using (var single = new System.Threading.Mutex(true, @"Local\PocketNotesDesktop_1", out created))
            {
                if (!created)
                {
                    if (atSignIn) return 0;
                    if (command != null)
                    {
                        try
                        {
                            int status = CommandInbox.Send(inbox, command);
                            if (status != 0) CommandLine.WriteConsole("PocketNotes could not accept the command. Exit code: " + status, true);
                            return status;
                        }
                        catch (Exception)
                        {
                            CommandLine.WriteConsole("PocketNotes did not acknowledge the command. Check the app before retrying.", true);
                            return 1;
                        }
                    }
                    FeatureLog.Write("single-instance", "Existing instance contacted.");
                    Native.PostMessage(new IntPtr(0xffff), Native.Reopen, IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }
                try
                {
                    Ui.SetLanguage(System.Globalization.CultureInfo.CurrentUICulture.Name);
                    FeatureLog.Write("single-instance", "Instance lock acquired.");
                    using (var window = new MainWindow(new Storage(folder), true))
                    using (var context = new ApplicationContext())
                    {
                        if (command != null && command.Kind == CommandLine.AddText)
                            return window.AddCliText(command.Text) ? 0 : 1;
                        window.FormClosed += delegate { context.ExitThread(); };
                        window.StartFloating();
                        if (command == null && !atSignIn && !window.HasFloatingBall) window.ShowWindow();
                        using (var mailbox = new CommandInbox(window, inbox))
                        {
                            if (command != null) window.BeginInvoke((MethodInvoker)delegate { window.RunCliCommand(command); });
                            Application.Run(context);
                        }
                    }
                }
                catch (Exception error)
                {
                    FeatureLog.Write("startup", error.Message);
                    if (command != null) CommandLine.WriteConsole(error.Message, true);
                    else MessageBox.Show(Ui.T("随手夹无法打开。\n\n") + error.Message, Ui.T("随手夹"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
            }
            return 0;
        }

    }

    internal static class Native
    {
        public static readonly uint Reopen = RegisterWindowMessage("PocketNotesDesktop_Reopen_1");
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] internal static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll")] internal static extern bool ReleaseCapture();
        [DllImport("user32.dll")] internal static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr window, IntPtr rect, IntPtr region, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        internal struct WindowPosition
        {
            public IntPtr Window, InsertAfter;
            public int X, Y, Width, Height;
            public uint Flags;
        }

        internal const int PositionChanging = 0x0046, PositionChanged = 0x0047;
        internal const int SizeChanged = 0x0005, Activate = 0x0006;
        internal const int ExitSizeMove = 0x0232, CaptionMouseDown = 0x00a1;
        internal const uint NoSize = 0x0001, NoMove = 0x0002, NoZOrder = 0x0004, NoActivate = 0x0010, NoOwnerZOrder = 0x0200;
        private static readonly int PositionFlagsOffset = Marshal.OffsetOf(typeof(WindowPosition), "Flags").ToInt32();

        internal static void PreventPixelCopy(ref Message message, bool includeMoves)
        {
            if (message.Msg != PositionChanging || message.LParam == IntPtr.Zero) return;
            int flags = Marshal.ReadInt32(message.LParam, PositionFlagsOffset);
            int unchanged = (int)(includeMoves ? NoMove | NoSize : NoSize);
            if ((flags & unchanged) != unchanged)
                Marshal.WriteInt32(message.LParam, PositionFlagsOffset, flags | 0x0100); // SWP_NOCOPYBITS
        }

        internal static void PaintResizedWindow(IntPtr handle)
        {
            const uint invalidate = 0x0001, erase = 0x0004, allChildren = 0x0080, updateNow = 0x0100, frame = 0x0400;
            RedrawWindow(handle, IntPtr.Zero, IntPtr.Zero, invalidate | erase | allChildren | updateNow | frame);
        }
    }

    internal sealed partial class MainWindow : Form, IMessageFilter
    {
        private readonly Storage storage;
        private readonly Notebook notebook;
        private readonly bool nativeIntegration;
        private readonly Dictionary<string, Image> thumbs = new Dictionary<string, Image>();
        private Size cachedThumbnailSize;
        private readonly ListBox list = new ListBox();
        private readonly TextBox search = new TextBox();
        private readonly ComboBox folderPicker = new FolderPicker();
        private readonly TextBox composer = new TextBox();
        private readonly Label status = new GlassLabel();
        private readonly Label itemCount = new GlassLabel();
        private readonly ToolTip statusTip = new ToolTip();
        private readonly FlowLayoutPanel header = new BufferedFlowPanel { Dock = DockStyle.Fill, WrapContents = false };
        private readonly Label headerTitle = new GlassLabel { AutoSize = true };
        private readonly FolderPage page;
        private readonly WorkspaceSplit split;
        private readonly ToolStripMenuItem top = new ToolStripMenuItem(Ui.T("窗口置顶"));
        private readonly ToolStripMenuItem changeKey = new ToolStripMenuItem();
        private readonly ContextMenuStrip options = new ContextMenuStrip();
        private readonly ToolStripMenuItem themeMenu = new ToolStripMenuItem(Ui.T("主题颜色"));
        private Appearance theme;
        private readonly Timer feedbackTimer = new Timer();
        private readonly NotifyIcon tray;
        private bool closing;
        private bool hotkeyReady;
        private bool filtering;
        private bool selectingFromPage;
        private ImageWindow preview;
        private BufferedFlowPanel quickActions;
        private Button captureToolsButton;
        private BufferedLayoutPanel folderFilters;
        private Note previewedImage;
        private Note CurrentPreviewImage
        {
            get { return previewedImage == null ? null : notebook.Notes.Find(note => note.Id == previewedImage.Id); }
        }
        private FloatingBall ball;

        public MainWindow(Storage storage, bool nativeIntegration)
        {
            this.storage = storage;
            this.nativeIntegration = nativeIntegration;
            notebook = storage.Load();
            storage.MaterializeLegacyRemarks(notebook);
            storage.ReconcileTrash(notebook);
            foreach (var note in notebook.PendingSyncCleanup.Where(Storage.IsManagedSyncRecord))
                RememberSyncAsset(note);
            CleanRetiredSyncAssets(false);
            Ui.SetLanguage(notebook.Language);
            theme = Appearance.FromId(notebook.Theme);
            Text = Ui.T("随手夹");
            AppIcon.Select(notebook.IconTheme);
            Icon = AppIcon.Window;
            activeInterfaceSizes = notebook.InterfaceSizes;
            Font = GetInterfaceFont(activeInterfaceSizes.FontPoints, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.Dpi;
            DoubleBuffered = true;
            ClientSize = new Size(760, 500);
            MinimumSize = new Size(665, 420);
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = notebook.OnTop;
            KeyPreview = true;

            var layout = new BufferedLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 5 };
            mainLayout = layout;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            Controls.Add(layout);

            headerTitle.Text = Ui.T("随手夹");
            header.Controls.Add(headerTitle);
            header.Controls.Add(MakeIconButton(Ui.T("新建文件夹"), Glyph.Folder, CreateFolder));
            deleteFolder = MakeIconButton(Ui.T("删除文件夹"), Glyph.Trash, ConfirmDeleteFolder);
            header.Controls.Add(deleteFolder);
            header.Controls.Add(MakeIconButton(Ui.T("粘贴 Ctrl+V"), Glyph.Clipboard, PasteClipboard));
            header.Controls.Add(MakeIconButton(Ui.T("截图"), Glyph.Capture, StartCapture));
            foreach (var palette in Appearance.All)
            {
                var choice = new ToolStripMenuItem(Ui.T(palette.Name), palette.CreateSwatch()) { Tag = palette };
                choice.Click += delegate { ChangeTheme((Appearance)choice.Tag); };
                themeMenu.DropDownItems.Add(choice);
            }
            options.Items.Add(changeKey);
            options.Items.Add(Ui.T("AI 解析设置"), null, delegate { ConfigureVision(); });
            options.Items.Add(Ui.T("命令面板"), null, delegate { OpenCommandPalette(); });
            options.Items.Add(top);
            options.Items.Add(new ToolStripSeparator());
            options.Items.Add(Ui.T("收起到系统托盘"), null, delegate { HideWindow(); });
            options.Items.Add(Ui.T("退出随手夹"), null, delegate { Quit(); });
            top.Click += delegate { ToggleTop(); };
            changeKey.Click += delegate { ShowSettings(); };
            var settings = MakeIconButton(Ui.T("设置 ▾"), Glyph.More, null);
            settings.Click += delegate {
                settings.HoldExpanded(true);
                options.Show(settings, new Point(0, settings.Height));
            };
            options.Closed += delegate { settings.HoldExpanded(false); };
            header.Controls.Add(settings);
            layout.Controls.Add(BuildTitleBar(), 0, 0);

            var filters = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1 };
            folderFilters = filters;
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 75));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 83));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            filters.Controls.Add(new GlassLabel { Text = Ui.T("文件夹"), Dock = DockStyle.Fill, Padding = new Padding(0, 5, 0, 0) }, 0, 0);
            filters.Controls.Add(new GlassLabel { Text = Ui.T("搜索"), Dock = DockStyle.Fill, Padding = new Padding(4, 5, 0, 0), Margin = Padding.Empty }, 2, 0);
            search.AccessibleName = Ui.T("搜索当前文件夹");
            search.TextChanged += delegate { crossFolderLocation = false; RefreshList(); };
            filters.Controls.Add(new RoundedField(search) { Margin = new Padding(3, 0, 3, 0) }, 3, 0);
            folderPicker.AccessibleName = Ui.T("当前文件夹");
            folderPicker.DropDownStyle = ComboBoxStyle.DropDownList;
            folderPicker.DrawMode = DrawMode.OwnerDrawFixed;
            folderPicker.DrawItem += DrawFolderChoice;
            folderPicker.SelectedIndexChanged += delegate {
                if (filtering) return;
                SwitchDraft();
                ClearSearch();
                RefreshList();
            };
            filters.Controls.Add(new RoundedField(folderPicker) { Margin = new Padding(3, 0, 3, 0) }, 1, 0);
            layout.Controls.Add(filters, 0, 1);
            layout.Controls.Add(BuildQuickActions(), 0, 2);

            split = new WorkspaceSplit {
                Dock = DockStyle.Fill, Size = new Size(700, 330), SplitterDistance = 302,
                Panel1MinSize = 210, Panel2MinSize = 285, AccessibleName = Ui.T("调整左右区域宽度")
            };
            split.AdjustingChanged += delegate(bool active) {
                if (IsGlass && !Disposing && !IsDisposed) SetResizeSurfaces(active);
            };
            list.Dock = DockStyle.Fill;
            list.BorderStyle = BorderStyle.None;
            list.DrawMode = DrawMode.OwnerDrawFixed;
            list.ItemHeight = 62;
            list.IntegralHeight = false;
            list.SelectionMode = SelectionMode.MultiExtended;
            WireReordering();
            WireRemarks();
            list.AccessibleName = Ui.T("便签列表");
            list.DrawItem += DrawNote;
            list.SelectedIndexChanged += delegate { RefreshDetail(); };
            list.MouseDoubleClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button != MouseButtons.Left) return;
                int index = list.IndexFromPoint(e.Location);
                if (index >= 0 && list.GetItemRectangle(index).Contains(e.Location))
                    OpenNote((Note)list.Items[index]);
            };
            list.MouseClick += delegate(object sender, MouseEventArgs e) {
                int index = list.IndexFromPoint(e.Location);
                if (index < 0 || !list.GetItemRectangle(index).Contains(e.Location)) return;
                var note = (Note)list.Items[index];
                if (e.Button == MouseButtons.Right) ShowNoteActions(note, list.PointToScreen(e.Location));
                else if (e.Button == MouseButtons.Left && note == Selected)
                    TrackImageText(note, SearchQueryFor(note), true, crossFolderLocation);
            };
            list.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode != Keys.Enter || Selected == null) return;
                if (Selected.Kind == "图片") OpenNote(Selected); else CopySelected();
                e.SuppressKeyPress = true;
            };
            split.Panel1.Controls.Add(list);

            var content = new BufferedLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 1, RowCount = 2 };
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var actions = new BufferedFlowPanel {
                Dock = DockStyle.Fill, WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
            };
            detailActions = actions;
            copy = MakeButton(Ui.T("复制"), CopySelected);
            edit = MakeIconButton(Ui.T("编辑"), Glyph.Edit, delegate { if (Selected != null) Edit(Selected); });
            move = MakeIconButton(Ui.T("移到…"), Glyph.Move, MoveSelected);
            delete = MakeIconButton(Ui.T("删除"), Glyph.Trash, delegate { DeleteSelected(); });
            actions.Controls.AddRange(new Control[] { copy, edit, move, delete });
            content.Controls.Add(actions, 0, 1);
            split.Panel2.Controls.Add(content);
            layout.Controls.Add(split, 0, 3);

            var composeRow = new BubblePanel { ColumnCount = 2, RowCount = 2, Padding = new Padding(8, 6, 8, 6) };
            composeLayout = composeRow;
            composeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            composeRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            composeRow.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            composeRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var composeLabel = new GlassLabel { Text = Ui.T("在这里继续添加"), AutoSize = true, BackColor = Color.Transparent };
            composeRow.Controls.Add(composeLabel, 0, 0);
            composeRow.SetColumnSpan(composeLabel, 2);
            composer.Multiline = true;
            composer.ScrollBars = ScrollBars.Vertical;
            composer.AccessibleName = Ui.T("输入要插入的文字");
            composeRow.Controls.Add(new RoundedField(composer), 0, 1);
            var composeActions = new BufferedFlowPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            composeActions.Controls.Add(MakeIconButton(Ui.T("粘贴"), Glyph.Clipboard, PasteClipboard));
            composeActions.Controls.Add(MakeIconButton(Ui.T("插入文字"), Glyph.Text, InsertComposedText));
            composeRow.Controls.Add(composeActions, 1, 1);
            page = new FolderPage(storage, composeRow) { Dock = DockStyle.Fill };
            page.NoteSelected += SelectPageNote;
            page.NoteOpened += OpenNote;
            page.NoteContext += ShowNoteActions;
            page.EndRequested += SelectFolderEnd;
            page.InsertRequested += SelectInsertionPoint;
            content.Controls.Add(page, 0, 0);

            status.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.AutoEllipsis = true;
            status.TextChanged += delegate { statusTip.SetToolTip(status, status.Text); };
            itemCount.AutoSize = true;
            itemCount.Anchor = AnchorStyles.Left;
            itemCount.TextAlign = ContentAlignment.MiddleLeft;
            itemCount.Margin = new Padding(6, 0, 10, 0);
            var footer = new BufferedLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = Padding.Empty };
            footerLayout = footer;
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.Controls.Add(status, 0, 0);
            footer.Controls.Add(itemCount, 1, 0);
            undoButton = MakeIconButton(Ui.T("撤销"), Glyph.Undo, delegate { Undo(); });
            undoButton.Enabled = false;
            footer.Controls.Add(undoButton, 2, 0);
            footer.Controls.Add(MakeIconButton(Ui.T("私密夹"), Glyph.Lock,
                () => OpenPrivateVault(list.SelectedItems.Cast<Note>().ToArray())), 3, 0);
            footer.Controls.Add(BuildResizeGrip(), 4, 0);
            layout.Controls.Add(footer, 0, 4);

            tray = CreateTray();
            feedbackTimer.Interval = 3600;
            feedbackTimer.Tick += delegate { feedbackTimer.Stop(); UpdateStatus(); };
            Activated += delegate {
                if (nativeIntegration && !notebook.QuickStartShown && firstRunGuide == null)
                    BeginInvoke((MethodInvoker)ShowFirstRunGuide);
            };
            Shown += delegate {
                FitWorkspaceMinimum();
                UpdateStatus();
                list.Focus();
                if (hasRememberedScroll) RestoreView();
                if (nativeIntegration && !notebook.QuickStartShown) BeginInvoke((MethodInvoker)ShowFirstRunGuide);
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (!closing && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    HideWindow();
                }
                else if (!closing) RememberView();
            };
            KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode == Keys.Escape)
                {
                    if (glassResizing) { FinishGlassResize(false); e.SuppressKeyPress = true; }
                    else HideWindow();
                }
                if (e.Control && e.KeyCode == Keys.F) { search.Focus(); search.SelectAll(); e.SuppressKeyPress = true; }
            };
            ApplyGlassMode();
            ApplyLanguage();
            split.SizeChanged += delegate { FitSidebar(); };
            split.DividerDragCompleted += RememberSidebar;
            quickActions.SizeChanged += delegate { QueueWorkspaceMinimum(); };
            split.Panel2.SizeChanged += delegate { QueueWorkspaceMinimum(); };
            FitSidebar();
            RefreshFolders(notebook.LastFolder);
            if (nativeIntegration) StartTrashSchedule();
            FeatureLog.Write("projects", "Project locations loaded.");
            FeatureLog.Write("search", "Live filename and remark search initialized.");
            VisibleChanged += delegate {
                frameDragSource = null;
                if (!Visible)
                {
                    split.FinishDrag(false);
                    FinishGlassResize(false);
                }
                SyncGlassBacking();
                QueueGlassRepaint();
            };
            Application.AddMessageFilter(this);
            UpdateStatus();
        }

        private readonly Button copy, edit, move, delete, deleteFolder;
        private Note Selected { get { return list.SelectedItem as Note; } }
        private string CurrentFolderId { get { return ((NoteFolder)folderPicker.SelectedItem).Id; } }

        internal bool HasFloatingBall { get { return notebook.ShowFloatingBall; } }

        internal void StartFloating()
        {
            if (!IsHandleCreated) CreateHandle();
            StartImageSearch();
            StartSyncSchedule();
            Point? saved = notebook.HasBallPosition ? new Point(notebook.BallX, notebook.BallY) : (Point?)null;
            ball = new FloatingBall(saved, notebook.BallSize, notebook.BallShape, notebook.IconTheme);
            ball.ApplyTheme(theme);
            ball.ToggleRequested += TogglePanel;
            ball.FastOpenRequested = OpenPanelFromBall;
            ball.DocumentRequested += OpenDocumentEditor;
            ball.ExitRequested += Quit;
            ball.ScreenshotRequested += StartCapture;
            ball.CanAcceptDrop = delegate { return !capturing && !closing && Enabled; };
            ball.DropRequested += delegate(IDataObject data) { return PasteData(data, true); };
            ball.PositionChanged += SaveBallPosition;
            UpdateFloatingBallVisibility(notebook.ShowFloatingBall);
            if (nativeIntegration && storage.RecoveredIndex)
                tray.ShowBalloonTip(4500, Text, Ui.T("笔记索引已从本机备份恢复。"), ToolTipIcon.Info);
            if (nativeIntegration) CheckRecordingRecovery();
        }

        private void UpdateFloatingBallVisibility(bool show)
        {
            if (ball != null && !ball.IsDisposed) ball.Visible = show && !capturing && !closing;
        }

        private void SaveBallPosition(Point location)
        {
            var oldLocation = new Point(notebook.BallX, notebook.BallY);
            bool hadPosition = notebook.HasBallPosition;
            notebook.HasBallPosition = true;
            notebook.BallX = location.X;
            notebook.BallY = location.Y;
            if (Save(true)) return;
            notebook.HasBallPosition = hadPosition;
            notebook.BallX = oldLocation.X;
            notebook.BallY = oldLocation.Y;
        }

        private Button MakeButton(string label, Action action)
        {
            var button = new BubbleButton(label);
            button.ApplyTheme(theme);
            if (action != null) button.Click += delegate { action(); };
            return button;
        }

        private Control BuildQuickActions()
        {
            var row = new BufferedFlowPanel {
                Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = true,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(0, 0, 0, 8)
            };
            quickActions = row;
            row.Controls.Add(QuickAction("录屏", new[] { "录屏", "Record", "画面録画", "Filmer", "Aufnehmen" }, StartRecorder));
            row.Controls.Add(QuickAction("截图历史", new[] { "截图历史", "History", "履歴", "Historique", "Verlauf" }, ShowCaptureHistory));
            row.Controls.Add(QuickAction("写文档", new[] { "写文档", "Write", "文書を作成", "Rédiger", "Schreiben" }, OpenDocumentEditor));

            row.Controls.Add(QuickMenu("导出 ▾", items => {
                AddProjectExportChoices(items);
                items.Add(ReportMenu());
            }));
            captureToolsButton = QuickMenu("截图工具 ▾", items => {
                items.Add(DelayedCaptureMenu());
                items.Add(PinMenu());
                items.Add(Ui.T("取色收藏"), null, delegate { OpenColorCollection(); });
                items.Add(Ui.T("截图水印…"), null, delegate { ConfigureWatermark(); });
                items.Add(Ui.T("对比两张所选截图"), null, delegate { CompareSelection(); });
                items.Add(Ui.T("录屏恢复"), null, delegate { ShowRecordingRecovery(); });
            });
            row.Controls.Add(captureToolsButton);
            row.Controls.Add(QuickMenu("整理 ▾", items => {
                items.Add(Ui.T("搜索全部文件夹"), null, delegate { SearchAll(); });
                items.Add(Ui.T("重命名文件夹"), null, delegate { RenameFolder(); });
                items.Add(Ui.T("调整文件夹顺序"), null, delegate { ReorderFolders(); });
                items.Add(Ui.T("补识别已有图片"), null, delegate { IndexExistingImages(); });
                items.Add(Ui.T("回收站"), null, delegate { OpenTrash(); });
                items.Add(new ToolStripSeparator());
                items.Add(Ui.T("存储设置…"), null, delegate { ShowStorageSettings(); });
                items.Add(Ui.T("导出备份…"), null, delegate { ExportBackup(); });
                items.Add(Ui.T("导入备份…"), null, delegate { ImportBackup(); });
                var sync = new ToolStripMenuItem(Ui.T("WebDAV 同步"));
                sync.DropDownItems.Add(Ui.T("WebDAV 同步设置"), null, delegate { ConfigureWebDav(); });
                sync.DropDownItems.Add(Ui.T("立即同步"), null, delegate { StartWebDavSync(true); });
                items.Add(sync);
            }));
            row.Controls.Add(QuickMenu("外观 ▾", AddAppearanceOptions));

            foreach (Control button in row.Controls) button.Margin = new Padding(0, 4, 8, 4);

            languageButton = BuildLanguageButton();
            languageButton.Margin = new Padding(8, 4, 0, 4);
            row.RightAlignedControl = languageButton;
            row.Controls.Add(languageButton);
            return row;
        }

        private Button QuickMenu(string name, Action<ToolStripItemCollection> populate)
        {
            var button = MakeButton(Ui.T(name), null);
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.AccessibleName = button.Text;
            var menu = new ContextMenuStrip();
            populate(menu.Items);
            menu.Opening += delegate { theme.ApplyMenu(menu); };
            button.ContextMenuStrip = menu;
            button.Click += delegate { menu.Show(button, new Point(0, button.Height)); };
            button.Disposed += delegate { menu.Dispose(); };
            return button;
        }

        private Button QuickAction(string name, string[] labels, Action action)
        {
            var button = MakeButton(Ui.T(name), action);
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.AccessibleName = Ui.T(name);
            button.Tag = labels;
            return button;
        }

        private void RefreshQuickActionLabels()
        {
            int locale = Array.IndexOf(Ui.LanguageIds, Ui.Language);
            foreach (Button button in quickActions.Controls.OfType<Button>())
            {
                var labels = button.Tag as string[];
                if (labels != null) button.Text = labels[locale];
                if (button != languageButton && button.ContextMenuStrip != null) Ui.Refresh(button.ContextMenuStrip);
            }
        }

        internal bool ChangeTheme(Appearance palette)
        {
            if (palette.Id == notebook.Theme) return true;
            string previous = notebook.Theme;
            notebook.Theme = palette.Id;
            if (!Save()) { notebook.Theme = previous; return false; }
            theme = palette;
            ApplyTheme();
            return true;
        }

        private void ApplyTheme()
        {
            UpdateSystemBackdrop();
            theme.Apply(this);
            split.ApplyTheme(theme);
            page.ApplyTheme(theme);
            status.ForeColor = theme.Muted;
            itemCount.ForeColor = theme.Muted;
            if (PaintGlass) ApplyBackdropContainers(this, ClearGlassPaint.Key);
            foreach (ToolStripMenuItem item in themeMenu.DropDownItems)
                item.Checked = (Appearance)item.Tag == theme;
            theme.ApplyMenu(options);
            if (ball != null) ball.ApplyTheme(theme);
            if (preview != null) preview.ApplyTheme(theme);
            if (documentEditor != null) documentEditor.ApplyTheme(theme);
            list.Invalidate();
            folderPicker.Invalidate();
            SyncGlassBacking();
        }

        private void DrawFolderChoice(object sender, DrawItemEventArgs e)
        {
            bool field = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool selected = !field && (e.State & DrawItemState.Selected) != 0;
            Color fill = selected ? theme.Selected : theme.Surface;
            using (var brush = new SolidBrush(fill)) e.Graphics.FillRectangle(brush, e.Bounds);
            if (e.Index < 0 || e.Index >= folderPicker.Items.Count) return;
            var bounds = new Rectangle(e.Bounds.X + 4, e.Bounds.Y, Math.Max(1, e.Bounds.Width - 8), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, folderPicker.Items[e.Index].ToString(), e.Font, bounds, theme.Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if ((e.State & DrawItemState.Focus) != 0)
                ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds, theme.Ink, fill);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Z) && !search.Focused && !composer.Focused)
            {
                Undo();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Enter) && composer.Focused)
            {
                InsertComposedText();
                return true;
            }
            if (keyData == (Keys.Control | Keys.V) && !search.Focused)
            {
                if (!composer.Focused)
                {
                    PasteClipboard();
                    return true;
                }
                try
                {
                    var data = Clipboard.GetDataObject();
                    if (data != null && (data.GetDataPresent("PNG", false)
                        || data.GetDataPresent(DataFormats.Bitmap) || data.GetDataPresent(DataFormats.FileDrop, false)))
                    {
                        PasteData(data);
                        return true;
                    }
                }
                catch (Exception error)
                {
                    Feedback(Ui.T("无法粘贴：") + error.Message);
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void TogglePanel()
        {
            if (capturing) { ShowWindow(); return; }
            if (!Enabled) return;
            if (Visible && WindowState != FormWindowState.Minimized && !fadingOut) HideWindow();
            else ShowWindow();
        }

        private Action OpenPanelFromBall()
        {
            if (!CanRunDesktopCommand() || paletteOpen || (Visible && WindowState != FormWindowState.Minimized && !fadingOut)) return null;
            ShowWindow();
            return delegate {
                if (Visible && CanRunDesktopCommand()) FinishHiding();
            };
        }

        internal void ShowWindow()
        {
            if (capturing)
            {
                if (activeScrollingCapture != null) activeScrollingCapture.ShowControls();
                return;
            }
            if (firstRunGuide != null)
            {
                firstRunGuide.Activate();
                return;
            }
            bool wasVisible = Visible && WindowState != FormWindowState.Minimized;
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (!wasVisible && TryRestoreWindowBounds())
            {
                StartPosition = FormStartPosition.Manual;
            }
            else if (!wasVisible && ball != null && notebook.ShowFloatingBall)
            {
                StartPosition = FormStartPosition.Manual;
                var area = Screen.FromRectangle(ball.Bounds).WorkingArea;
                int gap = 10;
                int left = ball.Left - Width - gap;
                int right = ball.Right + gap;
                int x = right + Width <= area.Right ? right : left;
                int y = ball.Top - (Height - ball.Height) / 2;
                if (left < area.Left && right + Width > area.Right)
                {
                    x = ball.Left - (Width - ball.Width) / 2;
                    y = ball.Bottom + gap + Height <= area.Bottom ? ball.Bottom + gap : ball.Top - Height - gap;
                }
                Location = new Point(FloatingBall.Clamp(x, area.Left, area.Right - Width),
                    FloatingBall.Clamp(y, area.Top, area.Bottom - Height));
            }
            windowAnimation.Stop();
            fadingOut = false;
            Opacity = 1;
            Show();
            Activate();
            if (ball != null) ball.BringToFront();
            if (preview != null) preview.Activate();
            else if (!wasVisible) list.Focus();
            if (!wasVisible && hasRememberedScroll) RestoreScroll();
        }

        private void HideWindow()
        {
            if (preview != null) preview.Close();
            RememberView();
            if (Visible && WindowState != FormWindowState.Minimized && CanAnimateWindow)
                AnimateWindowHide();
            else FinishHiding();
        }

        private void Quit()
        {
            if (activeScrollingCapture != null)
            {
                if (activeScrollingCapture.ConfirmQuit())
                {
                    quitAfterCapture = true;
                    activeScrollingCapture.DialogResult = DialogResult.Cancel;
                }
                return;
            }
            if (capturing || vaultOpen) return;
            if (documentEditor != null && !documentEditor.IsDisposed)
            {
                documentEditor.Close();
                if (documentEditor != null && !documentEditor.IsDisposed) return;
            }
            RememberView();
            CleanRetiredImages();
            closing = true;
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (documentEditor != null) documentEditor.Dispose();
                if (ball != null) ball.Dispose();
                if (delayedCapture != null) delayedCapture.Dispose();
                if (postCaptureProcess != null) postCaptureProcess.Dispose();
                foreach (var pin in pinnedCaptures.ToArray()) pin.Dispose();
                if (tray != null)
                {
                    var menu = tray.ContextMenuStrip;
                    tray.Dispose();
                    if (menu != null) menu.Dispose();
                }
                noteTips.Dispose();
                statusTip.Dispose();
                if (thumbnailMotion != null) thumbnailMotion.Dispose();
                trashTimer.Dispose();
                webDavTimer.Dispose();
                if (webDavRun != null) webDavRun.Cancel();
                imageTextTimer.Dispose();
                locateTextTimer.Dispose();
                if (imageText != null) imageText.Dispose();
                foreach (ToolStripMenuItem item in themeMenu.DropDownItems)
                    if (item.Image != null) item.Image.Dispose();
                options.Dispose();
                feedbackTimer.Dispose();
                windowAnimation.Dispose();
                ReleaseAppearance();
                foreach (var image in thumbs.Values) image.Dispose();
            }
            base.Dispose(disposing);
            if (disposing) ReleaseInterfaceFonts();
        }

        private void UpdateStatus()
        {
            top.Checked = notebook.OnTop;
            changeKey.Text = Ui.T("应用设置…");
            string message = Ui.T("手动粘贴") + "  ·  "
                + (hotkeyReady ? "Ctrl + Alt + " + notebook.Hotkey + Ui.T(" 呼出 / 收起") : Ui.T("快捷键不可用"));
            if (captureHotkey) message += "  ·  Ctrl + Alt + " + notebook.CaptureKey + " " + Ui.T("截图");
            status.Text = message;
            itemCount.Text = Ui.Format("条目：{0}", "Items: {0}", list.Items.Count);
        }

        private void Feedback(string message)
        {
            status.Text = message;
            feedbackTimer.Stop();
            feedbackTimer.Start();
        }

        private bool Save(bool quiet = false, bool protectRecovery = false, IWin32Window owner = null)
        {
            try { storage.Save(notebook, protectRecovery); libraryRevision++; return true; }
            catch (Exception error)
            {
                Feedback(Ui.T("保存失败：") + error.Message);
                if (quiet && tray != null && !Visible)
                {
                    tray.BalloonTipTitle = Ui.T("随手夹");
                    tray.BalloonTipText = Ui.T("随手夹的数据未能保存。");
                    tray.ShowBalloonTip(3000);
                }
                if (!quiet) MessageBox.Show(owner ?? this, Ui.T("保存失败。\n") + error.Message, Text);
                return false;
            }
        }

        private void ToggleTop()
        {
            notebook.OnTop = !notebook.OnTop;
            if (!Save()) notebook.OnTop = !notebook.OnTop;
            TopMost = notebook.OnTop;
            SyncGlassBacking();
            UpdateStatus();
        }

        private void PasteClipboard()
        {
            try
            {
                PasteData(Clipboard.GetDataObject());
            }
            catch (ExternalException)
            {
                Feedback(Ui.T("剪贴板正忙，请再试一次"));
            }
            catch (Exception error)
            {
                Feedback(Ui.T("无法粘贴：") + error.Message);
            }
        }

        internal bool PasteData(IDataObject data, bool quietly = false)
        {
            if (data != null)
            {
                using (var image = ClipboardImage(data))
                {
                    if (image != null) return AddImage(image);
                }
                var files = data.GetData(DataFormats.FileDrop, false) as string[];
                if (quietly && files != null && !files.Any(SupportedImageFile))
                {
                    string link = DropText(data);
                    if (!String.IsNullOrWhiteSpace(link)) return AddText(link);
                }
                if (files != null)
                {
                    var staged = new List<Note>();
                    var failed = new List<string>();
                    foreach (string file in files)
                    {
                        if (!SupportedImageFile(file)) { failed.Add(Path.GetFileName(file)); continue; }
                        try
                        {
                            using (var image = Image.FromFile(file))
                                staged.Add(StageImage(image, Path.GetFileName(file)));
                        }
                        catch (IOException) { failed.Add(Path.GetFileName(file)); }
                        catch (ArgumentException) { failed.Add(Path.GetFileName(file)); }
                        catch (UnauthorizedAccessException) { failed.Add(Path.GetFileName(file)); }
                        catch (ExternalException) { failed.Add(Path.GetFileName(file)); }
                        catch (OutOfMemoryException) { failed.Add(Path.GetFileName(file)); }
                    }
                    int count = 0;
                    if (staged.Count > 0)
                    {
                        if (AddNotes(staged)) count = staged.Count;
                        else
                        {
                            foreach (var item in staged) TryDeleteImage(item);
                            return false;
                        }
                    }
                    if (failed.Count > 0 && !quietly)
                        MessageBox.Show(this, Ui.T("已添加 ") + count + Ui.T(" 张图片。\n未添加：") + String.Join("、", failed), Text);
                    Feedback(Ui.T("已粘贴 ") + count + Ui.T(" 张图片"));
                    return count > 0;
                }
                string text = DropText(data);
                if (!String.IsNullOrWhiteSpace(text)) return AddText(text);
            }
            Feedback(Ui.T("剪贴板里没有可粘贴的图片或文字"));
            return false;
        }

        internal static bool SupportedImageFile(string path)
        {
            switch ((Path.GetExtension(path) ?? "").ToLowerInvariant())
            {
                case ".png": case ".jpg": case ".jpeg": case ".gif": case ".bmp": case ".tif": case ".tiff":
                    return true;
                default: return false;
            }
        }

        private static string DropText(IDataObject data)
        {
            var text = data.GetData(DataFormats.UnicodeText) as string ?? data.GetData(DataFormats.Text) as string;
            if (!String.IsNullOrWhiteSpace(text)) return text;
            var value = data.GetData("UniformResourceLocatorW", false);
            var stream = value as MemoryStream;
            if (stream != null && stream.Length <= 65536)
                return System.Text.Encoding.Unicode.GetString(stream.ToArray()).TrimEnd('\0');
            if (value is string) return (string)value;
            value = data.GetData("UniformResourceLocator", false);
            stream = value as MemoryStream;
            if (stream != null && stream.Length <= 65536)
                return System.Text.Encoding.Default.GetString(stream.ToArray()).TrimEnd('\0');
            return value as string;
        }

        private static Image ClipboardImage(IDataObject data)
        {
            var png = data.GetData("PNG", false) as Stream;
            if (png != null)
            {
                try
                {
                    if (png.CanSeek) png.Position = 0;
                    using (var decoded = Image.FromStream(png)) return new Bitmap(decoded);
                }
                catch (ArgumentException) { }
            }
            if (data.GetDataPresent(DataFormats.Bitmap)) return data.GetData(DataFormats.Bitmap) as Image;
            return null;
        }

        internal bool AddText(string value)
        {
            return AddNote(new Note { Text = value, Kind = KindOf(value) });
        }

        private static string KindOf(string text)
        {
            Uri url;
            string candidate = text.Trim();
            if (!candidate.Any(Char.IsWhiteSpace) && Uri.TryCreate(candidate, UriKind.Absolute, out url)
                && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)) return "链接";
            return "文字";
        }

        private bool AddImage(Image image)
        {
            var note = StageImage(image);
            if (AddNote(note)) return true;
            TryDeleteImage(note);
            return false;
        }

        private Note StageImage(Image image, string name = null, string remark = "", string folderId = null)
        {
            byte[] bytes;
            using (var stream = new MemoryStream())
            {
                image.Save(stream, ImageFormat.Png);
                bytes = stream.ToArray();
            }
            folderId = folderId ?? CurrentFolderId;
            var note = new Note { Kind = "图片", Text = remark, OriginalName = name ?? "", FolderId = folderId,
                AssetDirectory = storage.ProjectPath(notebook, folderId) };
            try
            {
                storage.SaveImage(note, bytes);
                storage.WriteRemark(note, remark);
            }
            catch (Exception) { TryDeleteImage(note); throw; }
            return note;
        }

        private bool AddNote(Note note)
        {
            return AddNotes(new[] { note });
        }

        private bool AddNotes(IList<Note> added, string folderId = null, bool quiet = false, IWin32Window owner = null)
        {
            var before = Snapshot();
            bool current = folderId == null || folderId == CurrentFolderId;
            folderId = folderId ?? CurrentFolderId;
            foreach (var note in added) note.FolderId = folderId;
            var previous = (current ? insertionPoint : null) ?? notebook.Notes.LastOrDefault(n => n.FolderId == folderId);
            int index = previous == null ? notebook.Notes.Count : notebook.Notes.IndexOf(previous) + 1;
            notebook.Notes.InsertRange(index, added);
            bool committed = false;
            try { committed = Save(quiet, owner: owner); }
            finally { if (!committed) notebook.Notes.RemoveRange(index, added.Count); }
            if (!committed) return false;

            // Callers use the return value to decide whether to remove the staged files.
            try
            {
                RecordUndo(before);
                QueueImageText(added);
                if (current)
                {
                    insertionPoint = null;
                    var last = added[added.Count - 1];
                    ClearSearch();
                    RefreshList(last);
                    page.RevealComposer();
                    page.Flash(last);
                    list.Focus();
                    Feedback(last.Kind == "图片" ? Ui.T("已粘贴图片") : Ui.T("已插入") + Ui.T(last.Kind));
                }
            }
            catch (Exception error) { FeatureLog.Write("add-note-refresh", error.GetType().Name); }
            return true;
        }

        private void TryDeleteImage(Note note)
        {
            try
            {
                storage.RemoveAssets(note);
                if (imageText != null) imageText.Forget(note.Id);
            }
            catch (Exception error)
            {
                FeatureLog.Write("files", "Image cleanup: " + error.Message);
                Feedback(Ui.T("图片文件暂时无法删除"));
            }
        }

        private void CopySelected()
        {
            if (Selected != null) CopyNote(Selected);
        }

        private string CopyNote(Note note)
        {
            string result;
            try
            {
                if (note.Kind == "图片")
                {
                    using (var image = storage.LoadImage(note)) CopyImageToClipboard(image);
                }
                else Clipboard.SetText(note.Text);
                result = Ui.T("已复制，可切回原窗口粘贴");
            }
            catch (Exception error) { result = Ui.T("复制失败：") + error.Message; }
            Feedback(result);
            return result;
        }

        private void DeleteSelected()
        {
            if (Selected != null) ConfirmDelete(Selected, this);
        }

        private bool ConfirmDelete(Note note, Form owner)
        {
            return notebook.Notes.Contains(note)
                && MessageBox.Show(owner, Ui.T("删除这项内容？"), Text, MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes
                && DeleteNote(note);
        }

        internal bool DeleteNote(Note note)
        {
            var before = Snapshot();
            int index = notebook.Notes.IndexOf(note);
            if (index < 0) return false;
            if (note.Kind == "图片") return TrashImageNote(note, index, before);
            notebook.Notes.RemoveAt(index);
            if (!Save()) { notebook.Notes.Insert(index, note); return false; }
            RecordUndo(before);
            if (insertionPoint == note) insertionPoint = null;
            RefreshList();
            Feedback(Ui.T("已删除，可撤销"));
            return true;
        }

        private void Edit(Note note)
        {
            bool isImage = note.Kind == "图片";
            using (var dialog = new Editor(Font, theme, isImage ? Ui.T("编辑图片备注") : Ui.T("编辑文字"),
                isImage ? Ui.T("图片备注") : Ui.T("文字内容"), note.Text, true, isImage))
            {
                if (Motion.ShowDialog(dialog, this) != DialogResult.OK) return;
                var before = Snapshot();
                if (isImage)
                {
                    if (EditImageRemark(note, dialog.Value, before)) RecordUndo(before);
                    RefreshList(note);
                    return;
                }
                string oldText = note.Text, oldKind = note.Kind;
                note.Text = dialog.Value;
                note.Kind = KindOf(note.Text);
                if (!Save()) { note.Text = oldText; note.Kind = oldKind; }
                else RecordUndo(before);
                RefreshList(note);
            }
        }

        private void InsertComposedText()
        {
            if (String.IsNullOrWhiteSpace(composer.Text)) { composer.Focus(); return; }
            if (!AddText(composer.Text)) return;
            composer.Clear();
            list.Focus();
        }

        private void CreateFolder()
        {
            using (var dialog = new Editor(Font, theme, Ui.T("新建文件夹"), Ui.T("文件夹名称"), "", false, false))
            {
                if (Motion.ShowDialog(dialog, this) != DialogResult.OK) return;
                AddFolder(dialog.Value);
            }
        }

        internal bool AddFolder(string name)
        {
            name = name.Trim();
            if (name.Length == 0) return false;
            if (folderPicker.Items.Cast<NoteFolder>().Any(folder => String.Equals(folder.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                Feedback(Ui.T("文件夹名称已存在，请换一个名字"));
                return false;
            }
            var created = new NoteFolder { Id = Guid.NewGuid().ToString("N"), Name = name };
            try
            {
                created.ProjectPath = Storage.NewProjectPath(notebook, name, created.Id);
                Directory.CreateDirectory(created.ProjectPath);
                FeatureLog.Write("projects", "Project directory created.");
            }
            catch (Exception error)
            {
                ReportFeatureError("projects", Ui.T("无法创建项目目录。"), error);
                return false;
            }
            var before = Snapshot();
            notebook.Folders.Add(created);
            if (!Save())
            {
                notebook.Folders.Remove(created);
                try { Directory.Delete(created.ProjectPath); }
                catch (Exception error) { FeatureLog.Write("projects", error.Message); }
                return false;
            }
            RecordUndo(before);
            RefreshFolders(created.Id);
            list.Focus();
            return true;
        }

        private void ConfirmDeleteFolder()
        {
            var folder = (NoteFolder)folderPicker.SelectedItem;
            if (folder.Id.Length == 0) return;
            int count = notebook.Notes.Count(note => note.FolderId == folder.Id);
            string question = Ui.Format("删除文件夹「{0}」？", "Delete folder “{0}”?", folder.Name);
            if (count > 0) question += Ui.T("\n\n里面的 ") + count + Ui.T(" 项内容会移到收件箱。");
            if (MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes) RemoveFolder(folder.Id);
        }

        internal bool RemoveFolder(string folderId)
        {
            int index = notebook.Folders.FindIndex(candidate => candidate.Id == folderId);
            if (String.IsNullOrEmpty(folderId) || index < 0) return false;
            var before = Snapshot();
            var folder = notebook.Folders[index];
            var previousNotes = notebook.Notes;
            var moved = previousNotes.Where(note => note.FolderId == folderId).ToArray();
            notebook.Folders.RemoveAt(index);
            if (moved.Length > 0)
            {
                notebook.Notes = previousNotes.Where(note => note.FolderId != folderId).ToList();
                foreach (var note in moved) note.FolderId = "";
                notebook.Notes.AddRange(moved);
            }
            if (!Save())
            {
                notebook.Folders.Insert(index, folder);
                foreach (var note in moved) note.FolderId = folderId;
                notebook.Notes = previousNotes;
                return false;
            }
            RecordUndo(before);
            RefreshFolders("");
            list.Focus();
            Feedback(moved.Length == 0 ? Ui.T("已删除文件夹") : Ui.T("已删除文件夹，") + moved.Length + Ui.T(" 项内容已移到收件箱"));
            return true;
        }

        private void RefreshFolders(string folderId)
        {
            filtering = true;
            try
            {
                folderPicker.Items.Clear();
                folderPicker.Items.Add(new NoteFolder { Id = "", Name = "收件箱" });
                folderPicker.Items.AddRange(notebook.Folders.Cast<object>().ToArray());
                folderPicker.SelectedItem = folderPicker.Items.Cast<NoteFolder>().FirstOrDefault(folder => folder.Id == folderId)
                    ?? folderPicker.Items[0];
                SwitchDraft();
                search.Clear();
            }
            finally { filtering = false; }
            QueueImageText(notebook.Notes);
            RefreshList();
        }

        private void ClearSearch()
        {
            filtering = true;
            try { search.Clear(); }
            finally { filtering = false; }
        }

        private void MoveSelected()
        {
            var selection = list.SelectedItems.Cast<Note>().ToArray();
            if (selection.Length == 0) return;
            var menu = new ContextMenuStrip();
            foreach (var destination in folderPicker.Items.Cast<NoteFolder>().Where(f => f.Id != CurrentFolderId))
            {
                var folder = destination;
                menu.Items.Add(folder.Name, null, delegate { MoveNotes(selection, folder); });
            }
            theme.ApplyMenu(menu);
            menu.Closed += delegate { menu.Dispose(); };
            menu.Show(move, new Point(0, move.Height));
        }

        private void MoveNote(Note note, NoteFolder destination)
        {
            MoveNotes(new[] { note }, destination);
        }

        internal bool MoveNotes(Note[] selection, NoteFolder destination)
        {
            var notes = notebook.Notes.Where(n => selection.Contains(n) && n.FolderId != destination.Id).ToArray();
            if (notes.Length == 0) return false;
            var before = Snapshot();
            var previous = notebook.Notes.ToArray();
            var folders = notes.Select(n => n.FolderId).ToArray();
            notebook.Notes.RemoveAll(n => notes.Contains(n));
            foreach (var note in notes) note.FolderId = destination.Id;
            notebook.Notes.AddRange(notes);
            if (!Save())
            {
                for (int i = 0; i < notes.Length; i++) notes[i].FolderId = folders[i];
                notebook.Notes = previous.ToList();
                return false;
            }
            RecordUndo(before);
            if (notes.Contains(insertionPoint)) insertionPoint = null;
            RefreshList();
            Feedback(Ui.Format("已移到「{0}」", "Moved to “{0}”", destination.ToString()));
            return true;
        }

        internal void RefreshList(Note preferred = null)
        {
            if (filtering) return;
            Note[] visible;
            filtering = true;
            try
            {
                var current = preferred ?? Selected;
                int previousScroll = list.TopIndex;
                string query = search.Text.Trim();
                string folderId = CurrentFolderId;
                visible = notebook.Notes.Where(n => n.FolderId == folderId &&
                    MatchesSearch(n, query)).ToArray();
                ResetRemarkTip();
                list.BeginUpdate();
                list.Items.Clear();
                list.Items.AddRange(visible);
                int index = Array.IndexOf(visible, current);
                if (visible.Length > 0)
                {
                    list.SelectedIndex = index >= 0 ? index : visible.Length - 1;
                    if (preferred == null && index >= 0) list.TopIndex = Math.Min(previousScroll, visible.Length - 1);
                }
                list.EndUpdate();
            }
            finally { filtering = false; }
            page.SetNotes(visible, Selected);
            page.SetInsertion(insertionPoint);
            RefreshDetail();
            if (!feedbackTimer.Enabled) UpdateStatus();
        }

        private static bool Contains(string text, string query)
        {
            return (text ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void RefreshDetail()
        {
            if (filtering) return;
            var selected = Selected;
            deleteFolder.Enabled = CurrentFolderId.Length > 0;
            copy.Enabled = edit.Enabled = delete.Enabled = selected != null;
            move.Enabled = selected != null && folderPicker.Items.Count > 1;
            page.SelectNote(selected, !selectingFromPage);
            TrackImageText(selected, SearchQueryFor(selected));
        }

        private void SelectPageNote(Note note)
        {
            selectingFromPage = true;
            try
            {
                filtering = true;
                list.ClearSelected();
                list.SelectedItem = note;
                filtering = false;
                RefreshDetail();
            }
            finally { filtering = false; selectingFromPage = false; }
        }

        private void SelectFolderEnd()
        {
            insertionPoint = null;
            var last = notebook.Notes.LastOrDefault(n => n.FolderId == CurrentFolderId);
            ClearSearch();
            RefreshList(last);
            page.RevealComposer();
        }

        private int NoteLineHeight
        {
            get { return Math.Max(UiPixels(23), (int)Math.Ceiling(list.Font.GetHeight(DeviceDpi)) + UiPixels(3)); }
        }

        private Rectangle NoteIconBounds(Rectangle row)
        {
            int height = Math.Max(1, row.Height - UiPixels(16));
            int width = Math.Max(1, height - UiPixels(4));
            return new Rectangle(row.Left + UiPixels(10), row.Top + (row.Height - height) / 2, width, height);
        }

        private void DrawNote(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var note = (Note)list.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            bool dragging = note == draggedNote;
            using (var fill = new SolidBrush(PaintGlass ? ClearGlassPaint.Key : theme.Canvas))
                e.Graphics.FillRectangle(fill, e.Bounds);
            var bubble = Rectangle.Inflate(e.Bounds, -4, -3);
            var fillColor = selected ? theme.Selected : theme.Surface;
            var edgeColor = selected ? theme.Focus : theme.Border;
            if (dragging) fillColor = Appearance.Mix(fillColor, theme.Canvas, .55);
            if (PaintGlass && e.Bounds.Width > 0 && e.Bounds.Height > 0)
            {
                var local = bubble;
                local.Offset(-e.Bounds.X, -e.Bounds.Y);
                using (var edge = ClearGlassPaint.RenderWithMatte(e.Bounds.Size, GlassMatte,
                    canvas => BubblePaint.Draw(canvas, local, 16, fillColor, edgeColor)))
                    e.Graphics.DrawImageUnscaled(edge, e.Bounds.Location);
            }
            else BubblePaint.Draw(e.Graphics, bubble, 16, fillColor, edgeColor, !PaintGlass);
            var icon = NoteIconBounds(e.Bounds);
            var thumbnailBounds = Rectangle.Inflate(icon, -UiPixels(2), -UiPixels(3));
            var thumbnail = note.Kind == "图片" ? GetThumbnail(note, thumbnailBounds.Size) : null;
            if (thumbnail != null)
            {
                var bounds = Motion.FitImage(thumbnail.Size, thumbnailBounds);
                Motion.PaintThumbnail(e.Graphics, thumbnail, bounds, note == hoveredThumbnail ? thumbnailMotion.Value : 0,
                    fillColor);
            }
            else
            {
                BubblePaint.Draw(e.Graphics, icon, 10, theme.Selected, Color.Empty);
                TextRenderer.DrawText(e.Graphics, Ui.T(note.Kind), list.Font, icon, theme.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            string title = note.Kind == "图片" && !String.IsNullOrEmpty(note.OriginalName) ? Storage.OriginalImageName(note)
                : String.IsNullOrWhiteSpace(note.Text) ? Ui.T("图片 · 双击查看") : note.Text.Replace('\r', ' ').Replace('\n', ' ');
            if (note.SyncConflict) title = Ui.T("同步冲突") + " · " + title;
            int lineHeight = Math.Min(NoteLineHeight, Math.Max(1, e.Bounds.Height / 2));
            int textLeft = icon.Right + UiPixels(10);
            var line = new Rectangle(textLeft, e.Bounds.Top + (e.Bounds.Height - lineHeight * 2) / 2,
                Math.Max(1, e.Bounds.Right - textLeft - UiPixels(10)), lineHeight);
            var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            if (PaintGlass) ClearGlassPaint.DrawSoftText(e.Graphics, title, list.Font, line, theme.Ink, fillColor);
            else TextRenderer.DrawText(e.Graphics, title, list.Font, line, theme.Ink, flags);
            line.Y += lineHeight;
            string snippet = ImageTextMatch(note, search.Text.Trim());
            string detail = snippet ?? note.Created.ToLocalTime().ToString("MM-dd HH:mm");
            if (PaintGlass) ClearGlassPaint.DrawSoftText(e.Graphics, detail, list.Font, line, theme.Muted, fillColor);
            else TextRenderer.DrawText(e.Graphics, detail, list.Font, line, theme.Muted, flags);
            if (dragging)
                using (var veil = new SolidBrush(Color.FromArgb(105, fillColor)))
                using (var shape = BubblePaint.Rounded(bubble, 16)) e.Graphics.FillPath(veil, shape);
            DrawDropPlaceholder(e.Graphics, e.Bounds, e.Index);
        }

        private Image GetThumbnail(Note note, Size size)
        {
            if (size.Width <= 0 || size.Height <= 0) return null;
            if (size != cachedThumbnailSize)
            {
                foreach (var image in thumbs.Values) image.Dispose();
                thumbs.Clear();
                cachedThumbnailSize = size;
            }
            Image result;
            if (thumbs.TryGetValue(note.Id, out result)) return result;
            try
            {
                result = storage.LoadThumbnail(note, size);
                if (thumbs.Count >= 128)
                {
                    string evicted = thumbs.Keys.First();
                    thumbs[evicted].Dispose();
                    thumbs.Remove(evicted);
                }
                thumbs.Add(note.Id, result);
                return result;
            }
            catch (Exception) { return null; }
        }

        private void OpenNote(Note note)
        {
            if (note.Kind == "图片") OpenImageWithTextHit(note, SearchQueryFor(note));
            else OpenTextNote(note);
        }

        private void OpenImageWithTextHit(Note note, string query)
        {
            OpenImage(note);
            if (preview == null || previewedImage != note) return;
            previewTextQuery = query;
            UpdatePreviewTextHit(true);
        }

        private void OpenTextNote(Note note)
        {
            using (var window = new Form {
                Text = Ui.T("文字预览"), Font = Font, AutoScaleMode = AutoScaleMode.Dpi,
                StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false,
                ClientSize = new Size(520, 290), MinimumSize = new Size(360, 210), Padding = new Padding(10),
                KeyPreview = true
            })
            {
                var text = new TextBox {
                    Text = note.Text, Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical, AccessibleName = Ui.T("文字内容")
                };
                var actions = new PreviewActions(DockStyle.Bottom);
                actions.CopyRequested += delegate { actions.ShowStatus(CopyNote(note)); };
                actions.DeleteRequested += delegate {
                    if (ConfirmDelete(note, window)) window.Close();
                };
                window.KeyDown += delegate(object sender, KeyEventArgs e) {
                    if (e.KeyCode != Keys.Escape) return;
                    e.SuppressKeyPress = true;
                    window.Close();
                };
                window.Controls.Add(text);
                window.Controls.Add(actions);
                window.ActiveControl = actions.Controls[0];
                theme.Apply(window);
                Motion.ShowDialog(window, this);
            }
        }

        private void OpenImage(Note note)
        {
            try
            {
                if (preview != null)
                {
                    if (previewedImage != note) ShowPreviewImage(note);
                    preview.Activate();
                    return;
                }
                var image = storage.LoadImage(note);
                preview = new ImageWindow(image, Font, path => storage.EnsureExportTarget(path,
                    storage.AllProtectedExportFiles(notebook)));
                preview.SetCaptureSource(note);
                previewedImage = note;
                preview.StepRequested += delegate(int direction) {
                    var shown = CurrentPreviewImage;
                    if (shown == null) { preview.Close(); return; }
                    var images = notebook.Notes.Where(item => item.FolderId == shown.FolderId && item.Kind == "图片").ToArray();
                    int position = Array.IndexOf(images, shown) + direction;
                    if (position < 0 || position >= images.Length) return;
                    try { ShowPreviewImage(images[position]); }
                    catch (Exception error) { MessageBox.Show(preview, Ui.T("无法打开图片。\n") + error.Message, Text); }
                };
                preview.AnnotationRequested += delegate {
                    var shown = CurrentPreviewImage;
                    if (shown == null) preview.Close();
                    else AnnotateSavedImage(shown, preview);
                };
                preview.AnalysisRequested += delegate { AnalyzeImage(CurrentPreviewImage, preview); };
                preview.PinRequested += delegate { if (CurrentPreviewImage != null) PinImage(CurrentPreviewImage); };
                preview.LocalOcrRequested += delegate { if (CurrentPreviewImage != null) CopyRecognizedText(CurrentPreviewImage); };
                preview.Actions.CopyRequested += delegate {
                    var shown = CurrentPreviewImage;
                    if (shown == null) preview.Close();
                    else preview.Actions.ShowStatus(CopyNote(shown));
                };
                preview.Actions.DeleteRequested += delegate {
                    var shown = CurrentPreviewImage;
                    if (shown == null) preview.Close();
                    else ConfirmDelete(shown, preview);
                };
                preview.ApplyTheme(theme);
                preview.FormClosed += delegate { preview = null; previewedImage = null; previewTextQuery = ""; };
                var animation = Motion.PreparePopup(preview);
                try { preview.Show(this); }
                catch
                {
                    if (animation != null) animation.Dispose();
                    if (preview != null) preview.Dispose();
                    preview = null;
                    previewedImage = null;
                    throw;
                }
            }
            catch (Exception error) { Feedback(Ui.T("无法打开图片：") + error.Message); }
        }

        private void ShowPreviewImage(Note note)
        {
            previewTextQuery = "";
            preview.ReplaceImage(storage.LoadImage(note));
            preview.SetCaptureSource(note);
            previewedImage = note;
            preview.Actions.ShowStatus("");
        }
    }

    internal sealed class Appearance
    {
        public static readonly Appearance[] All = {
            new Appearance("klein-orange", "克莱因蓝 + 爱马仕橙", 0x002FA7, 0xF37021),
            new Appearance("rose-army", "复古粉 + 军绿色", 0xC98D9E, 0x4B5320),
            new Appearance("yellow-royal", "明黄 + 皇家紫", 0xFFD60A, 0x6033A8),
            new Appearance("mono", "黑白", 0x121212, 0xFFFFFF, true),
            new Appearance("cyan-magenta", "青色 + 洋红", 0x008A97, 0xE60088),
            new Appearance("cobalt-yellow", "钴蓝 + 明黄", 0x0047AB, 0xFFD60A),
            new Appearance("cyan-amber", "青色 + 暖琥珀", 0x008A97, 0xFFAE3B),
            new Appearance("violet-avocado", "紫罗兰 + 牛油果绿", 0x7048AD, 0x8CB844),
            new Appearance("electric-neon", "电光紫 + 荧光绿", 0x7900FF, 0xA5FF00),
            new Appearance(CharcoalBlueId, "深灰 + 亮蓝", 0x1C1C1C, 0x0078D4, true, accentInk: Color.White)
        };

        public readonly string Id, Name;
        public readonly Color Primary, Accent, OnAccent, Background, Canvas, Surface, Selected, Border, Focus, Ink, Muted, Ball, OnBall;

        internal const string DefaultId = "klein-orange";
        internal const string CharcoalBlueId = "charcoal-blue";

        private Appearance(string id, string name, int primary, int accent, bool dark = false, Color? accentInk = null)
        {
            Id = id;
            Name = name;
            Primary = Hex(primary);
            Accent = Hex(accent);
            Background = dark ? Primary : Mix(Primary, Color.White, .82);
            Canvas = dark ? Mix(Primary, Color.White, .045) : Mix(Primary, Color.White, .89);
            Surface = dark ? Mix(Primary, Color.White, .10) : Mix(Primary, Color.White, .96);
            Selected = dark ? Mix(Primary, Color.White, .18) : Mix(Primary, Color.White, .77);
            Border = dark ? Mix(Primary, Color.White, .30) : Mix(Primary, Color.White, .65);
            Focus = dark ? Accent : Mix(Primary, Color.Black, .38);
            Ink = dark ? Hex(0xf6f6f6) : Mix(Primary, Color.Black, .83);
            Muted = dark ? Hex(0xbfc0c2) : Mix(Mix(Primary, Color.Black, .80), Color.White, .22);
            Ball = Primary;
            OnAccent = accentInk ?? ContrastInk(Accent);
            OnBall = ContrastInk(Ball);
        }

        public static Appearance FromId(string id)
        {
            switch (id)
            {
                case "red": id = "rose-army"; break;
                case "orange": id = "cyan-amber"; break;
                case "purple": id = "violet-avocado"; break;
                case "green": id = "rose-army"; break;
                case "yellow": id = "yellow-royal"; break;
                case "black":
                case "white": id = "mono"; break;
            }
            return All.FirstOrDefault(theme => theme.Id == id) ?? All[0];
        }

        internal Bitmap CreateSwatch()
        {
            var image = new Bitmap(20, 14);
            using (var graphics = Graphics.FromImage(image))
            using (var secondary = new SolidBrush(Accent))
            {
                graphics.Clear(Primary);
                graphics.FillRectangle(secondary, 16, 0, 4, 14);
            }
            return image;
        }

        private static Color Hex(int value)
        {
            return Color.FromArgb((value >> 16) & 255, (value >> 8) & 255, value & 255);
        }

        public static Color Mix(Color a, Color b, double amount)
        {
            return Color.FromArgb((int)Math.Round(a.R + (b.R - a.R) * amount),
                (int)Math.Round(a.G + (b.G - a.G) * amount), (int)Math.Round(a.B + (b.B - a.B) * amount));
        }

        internal static Color ContrastInk(Color color)
        {
            double luminance = .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
            return luminance > .179 ? Color.Black : Color.White;
        }

        private static double Linear(byte component)
        {
            double value = component / 255.0;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }

        public void Apply(Control control)
        {
            if (control is FolderPage) return;
            control.ForeColor = Ink;
            var button = control as BubbleButton;
            var bubble = control as BubblePanel;
            var field = control as RoundedField;
            if (button != null) button.ApplyTheme(this);
            else if (bubble != null) bubble.ApplyTheme(this);
            else if (field != null) field.ApplyTheme(this);
            else if (control is TextBox || control is ComboBox) control.BackColor = Surface;
            else if (control is ListBox) control.BackColor = Canvas;
            else if (control is Form) control.BackColor = Background;
            foreach (Control child in control.Controls) Apply(child);
        }

        public void ApplyMenu(ContextMenuStrip menu)
        {
            menu.Renderer = new ToolStripProfessionalRenderer(new MenuColors(this)) { RoundedEdges = true };
            menu.BackColor = Surface;
            menu.ForeColor = Ink;
            foreach (ToolStripItem item in menu.Items) ColorMenuItem(item);
        }

        private void ColorMenuItem(ToolStripItem item)
        {
            item.ForeColor = Ink;
            var parent = item as ToolStripDropDownItem;
            if (parent == null || !parent.HasDropDownItems) return;
            parent.DropDown.BackColor = Surface;
            parent.DropDown.ForeColor = Ink;
            foreach (ToolStripItem child in parent.DropDownItems) ColorMenuItem(child);
        }

        private sealed class MenuColors : ProfessionalColorTable
        {
            private readonly Appearance theme;
            public MenuColors(Appearance theme) { this.theme = theme; UseSystemColors = false; }
            public override Color ToolStripDropDownBackground { get { return theme.Surface; } }
            public override Color ImageMarginGradientBegin { get { return theme.Canvas; } }
            public override Color ImageMarginGradientMiddle { get { return theme.Canvas; } }
            public override Color ImageMarginGradientEnd { get { return theme.Canvas; } }
            public override Color MenuBorder { get { return theme.Border; } }
            public override Color MenuItemBorder { get { return theme.Border; } }
            public override Color MenuItemSelected { get { return theme.Selected; } }
            public override Color MenuItemSelectedGradientBegin { get { return theme.Selected; } }
            public override Color MenuItemSelectedGradientEnd { get { return theme.Selected; } }
            public override Color MenuItemPressedGradientBegin { get { return theme.Selected; } }
            public override Color MenuItemPressedGradientMiddle { get { return theme.Selected; } }
            public override Color MenuItemPressedGradientEnd { get { return theme.Selected; } }
            public override Color CheckBackground { get { return theme.Focus; } }
            public override Color SeparatorDark { get { return theme.Border; } }
            public override Color SeparatorLight { get { return theme.Surface; } }
        }
    }

    internal static class BubblePaint
    {
        internal static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            int arc = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            if (arc < 2) { path.AddRectangle(bounds); return path; }
            path.AddArc(bounds.Left, bounds.Top, arc, arc, 180, 90);
            path.AddArc(bounds.Right - arc, bounds.Top, arc, arc, 270, 90);
            path.AddArc(bounds.Right - arc, bounds.Bottom - arc, arc, arc, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - arc, arc, arc, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void Draw(Graphics graphics, Rectangle bounds, int radius, Color fill, Color border, bool smooth = true)
        {
            if (bounds.Width < 2 || bounds.Height < 2) return;
            bounds.Width--;
            bounds.Height--;
            using (var path = Rounded(bounds, radius))
            {
                var previousMode = graphics.SmoothingMode;
                graphics.SmoothingMode = smooth ? SmoothingMode.AntiAlias : SmoothingMode.None;
                if (!fill.IsEmpty)
                    using (var brush = new SolidBrush(fill)) graphics.FillPath(brush, path);
                if (!border.IsEmpty)
                    using (var pen = new Pen(border)) graphics.DrawPath(pen, path);
                graphics.SmoothingMode = previousMode;
            }
        }
    }

    internal class BufferedLayoutPanel : TableLayoutPanel
    {
        public BufferedLayoutPanel()
        {
            DoubleBuffered = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (!ClearGlassPaint.Active(this) || BackColor != ClearGlassPaint.Key)
            {
                base.OnPaintBackground(e);
                return;
            }
            using (var background = new SolidBrush(ClearGlassPaint.Key))
                e.Graphics.FillRectangle(background, e.ClipRectangle);
        }
    }

    internal sealed class BufferedFlowPanel : FlowLayoutPanel
    {
        internal Control RightAlignedControl { get; set; }

        public BufferedFlowPanel()
        {
            DoubleBuffered = true;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            var control = RightAlignedControl;
            if (control == null || control.Parent != this) return;

            int alignedLeft = ClientSize.Width - Padding.Right - control.Margin.Right - control.Width;
            if (alignedLeft <= control.Left) return;
            SuspendLayout();
            try { control.Left = alignedLeft; }
            finally { ResumeLayout(false); }
        }
    }

    internal sealed class BubblePanel : BufferedLayoutPanel
    {
        private Appearance theme = Appearance.FromId(Appearance.DefaultId);

        public BubblePanel()
        {
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        public void ApplyTheme(Appearance value)
        {
            theme = value;
            BackColor = ClearGlassPaint.Active(this) ? ClearGlassPaint.Key : value.Canvas;
            foreach (Control child in Controls)
                if (child is FlowLayoutPanel) child.BackColor = value.Surface;
            Invalidate();
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            BubblePaint.Draw(e.Graphics, ClientRectangle, 19, theme.Surface, theme.Border, !ClearGlassPaint.Active(this));
        }
    }

    internal sealed class BubbleButton : Button
    {
        private Appearance theme = Appearance.FromId(Appearance.DefaultId);
        private readonly Timer animation = new Timer { Interval = 15 };
        private readonly System.Diagnostics.Stopwatch animationClock = new System.Diagnostics.Stopwatch();
        private bool hover, pressed;
        private Glyph glyph;
        private bool expands, heldOpen;
        private readonly Timer hoverMotion = new Timer { Interval = 15 };
        private readonly System.Diagnostics.Stopwatch hoverClock = new System.Diagnostics.Stopwatch();
        private double hoverAmount, hoverFrom;
        private int hoverWidthFrom;
        private double compression, startCompression, targetCompression;

        public BubbleButton(string label)
        {
            Text = label;
            AutoSize = true;
            MinimumSize = new Size(54, 32);
            Margin = new Padding(0, 4, 6, 0);
            Padding = new Padding(5, 0, 5, 0);
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
            animation.Tick += delegate { AdvanceAnimation(); };
            hoverMotion.Tick += delegate { AdvanceHover(); };
        }

        internal void UseGlyph(Glyph icon, bool expand)
        {
            glyph = icon;
            expands = expand;
            AccessibleName = Text;
            AutoSize = false;
            MinimumSize = new Size(34, 32);
            Size = new Size(CollapsedWidth, 34);
        }

        private int CollapsedWidth { get { return Math.Max(MinimumSize.Width, Math.Max(36, Font.Height * 2 + 2)); } }

        internal void SetBarSize(Size minimum)
        {
            MinimumSize = minimum;
            if (glyph == Glyph.None) return;
            Height = minimum.Height;
            RefreshGlyphWidth();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            RefreshGlyphWidth();
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            RefreshGlyphWidth();
        }

        private void RefreshGlyphWidth()
        {
            if (glyph == Glyph.None) return;
            hoverMotion.Stop();
            hoverAmount = hover ? 1 : 0;
            Width = HoverTarget();
        }

        internal void HoldExpanded(bool value)
        {
            heldOpen = value;
            if (!value) hover = ClientRectangle.Contains(PointToClient(Cursor.Position));
            UpdateHover();
        }

        private int HoverTarget()
        {
            return expands && (hover || heldOpen) ? CollapsedWidth + TextRenderer.MeasureText(Text, Font).Width + 8
                : CollapsedWidth;
        }

        private void UpdateHover()
        {
            hoverFrom = hoverAmount;
            hoverWidthFrom = Width;
            if (Motion.Enabled)
            {
                hoverClock.Restart();
                hoverMotion.Start();
            }
            else
            {
                hoverMotion.Stop();
                hoverAmount = hover ? 1 : 0;
                if (expands) Width = HoverTarget();
                Invalidate();
            }
        }

        internal void AdvanceHover()
        {
            double time = hoverClock.Elapsed.TotalMilliseconds / Motion.Duration;
            double eased = Motion.Ease(time);
            hoverAmount = hoverFrom + ((hover ? 1 : 0) - hoverFrom) * eased;
            if (expands) Width = (int)Math.Round(hoverWidthFrom + (HoverTarget() - hoverWidthFrom) * eased);
            if (time >= 1) hoverMotion.Stop();
            Invalidate();
        }

        public void ApplyTheme(Appearance value)
        {
            theme = value;
            ForeColor = value.OnAccent;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // The button owns every pixel, including the space outside the rounded shape.
            bool onCard = Parent is BubblePanel || (Parent is FlowLayoutPanel && Parent.Parent is BubblePanel);
            bool clear = !onCard && ClearGlassPaint.Active(this);
            bool transparentParent = !clear && Parent != null && Parent.BackColor.A == 0;
            Color background = clear ? ClearGlassPaint.Key : onCard ? theme.Surface
                : transparentParent ? theme.Canvas : Parent == null ? theme.Background : Parent.BackColor;
            using (var brush = new SolidBrush(background)) e.Graphics.FillRectangle(brush, ClientRectangle);
            if (transparentParent)
            {
                var state = e.Graphics.Save();
                e.Graphics.TranslateTransform(-Left, -Top);
                using (var under = new PaintEventArgs(e.Graphics, Bounds)) InvokePaintBackground(Parent, under);
                e.Graphics.Restore(state);
            }
            Color fill = theme.Accent;
            Color border = theme.Accent;
            if (!Enabled)
            {
                fill = Appearance.Mix(theme.Accent, theme.Surface, .55);
                border = Appearance.Mix(theme.Accent, theme.Border, .45);
            }
            else
            {
                double tint = Math.Max(0, compression) * .14 + hoverAmount * .105;
                Color interactionTint = theme.Id == Appearance.CharcoalBlueId ? Color.Black : ForeColor;
                fill = Appearance.Mix(fill, interactionTint, tint);
            }
            if (Focused && ShowFocusCues) border = theme.Focus;
            int insetX = Math.Max(0, (int)Math.Round(1 + Width * .039 * compression));
            int insetY = Math.Max(0, (int)Math.Round(1 + Height * .063 * compression));
            var pill = Rectangle.Inflate(ClientRectangle, -insetX, -insetY);
            var main = FindForm() as MainWindow;
            if (clear && main != null && Width > 0 && Height > 0)
            {
                Color matte = main.GlassMatte;
                using (var rounded = ClearGlassPaint.RenderWithMatte(ClientSize, matte,
                    delegate(Graphics canvas) { BubblePaint.Draw(canvas, pill, Math.Max(1, pill.Height / 2), fill, border); }))
                    e.Graphics.DrawImageUnscaled(rounded, Point.Empty);
            }
            else BubblePaint.Draw(e.Graphics, pill, Math.Max(1, pill.Height / 2), fill, border, !clear);
            Color ink = Enabled ? ForeColor : Appearance.ContrastInk(fill);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            if (glyph == Glyph.None)
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ink, flags | TextFormatFlags.HorizontalCenter);
            else
            {
                int slot = Math.Min(CollapsedWidth, Width);
                int size = Math.Min(slot - 8, Math.Max(16, Height / 2 + 2));
                if (size > 0)
                    IconGlyph.Draw(e.Graphics, glyph, new Rectangle((slot - size) / 2, (Height - size) / 2, size, size), ink);
                if (expands && Width > slot + 12)
                    TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(slot - 2, 0, Width - slot - 6, Height), ink, flags);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; UpdateHover(); Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; UpdateHover(); Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                pressed = true;
                compression = Math.Max(.28, compression);
                AnimateTo(1);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && pressed) ReleasePress();
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture && pressed) ReleasePress();
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnClick(EventArgs e)
        {
            if (!pressed && !animation.Enabled)
            {
                compression = .68;
                AnimateTo(0);
                Update();
            }
            base.OnClick(e);
        }

        private void ReleasePress()
        {
            pressed = false;
            compression = Math.Max(.76, compression);
            AnimateTo(0);
            Update();
        }

        private void AnimateTo(double target)
        {
            targetCompression = target;
            startCompression = compression;
            animationClock.Restart();
            if (Motion.Enabled) animation.Start();
            else { animation.Stop(); compression = target; }
            Invalidate();
        }

        private void AdvanceAnimation()
        {
            double elapsed = animationClock.Elapsed.TotalMilliseconds / Motion.Duration;
            compression = startCompression + (targetCompression - startCompression) * Motion.Ease(elapsed);
            if (elapsed >= 1)
            {
                compression = targetCompression;
                animation.Stop();
            }
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { animation.Dispose(); hoverMotion.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class FloatingBall : Form
    {
        private Appearance theme = Appearance.FromId(Appearance.DefaultId);
        internal const int DefaultLogicalSize = 30;
        internal const int MinimumLogicalSize = 24;
        internal const int MaximumLogicalSize = 96;
        private readonly ToolTip tooltip = new ToolTip();
        private Point mouseStart;
        private Point windowStart;
        private bool pressed;
        private bool dragging;
        private bool dropHovered;
        private readonly Timer dropTimer = new Timer { Interval = 16 };
        private readonly Timer singleClickTimer = new Timer();
        private readonly Timer mascotTimer = new Timer { Interval = GalaxyAnimation.FrameMilliseconds };
        private Point firstClick;
        private int firstClickTime;
        private Action undoFastOpen;
        private readonly System.Diagnostics.Stopwatch dropClock = new System.Diagnostics.Stopwatch();
        private readonly System.Diagnostics.Stopwatch mascotClock = new System.Diagnostics.Stopwatch();
        private const float GalaxyScale = 1.94f;
        private static readonly Color GalaxyBackground = Color.FromArgb(16, 26, 53);
        private readonly Bitmap mascot;
        private readonly float dpiScale;
        private string shape;
        private string iconTheme = AppIcon.Cactus;
        private int logicalSize = DefaultLogicalSize;
        private Rectangle frame;
        private bool galaxyLayerUnavailable;
        private bool UsesGalaxyLayer { get { return iconTheme == AppIcon.Galaxy && !galaxyLayerUnavailable; } }
        internal Point FrameLocation { get { return new Point(Left + frame.X, Top + frame.Y); } }

        public event Action ToggleRequested;
        public event Action DocumentRequested;
        internal Func<Action> FastOpenRequested;
        public event Action ExitRequested;
        public event Action ScreenshotRequested;
        public event Action<Point> PositionChanged;
        internal Func<bool> CanAcceptDrop;
        internal event Func<IDataObject, bool> DropRequested;

        public FloatingBall(Point? savedPosition, int size = DefaultLogicalSize, string shape = "circle",
            string icon = AppIcon.Cactus)
        {
            Text = Ui.T("随手夹小圆球");
            AccessibleName = Text;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            AllowDrop = true;
            Cursor = Cursors.Hand;
            BackColor = theme.Ball;
            using (var graphics = CreateGraphics()) dpiScale = graphics.DpiX / 96f;
            using (var cactus = AppIcon.Load(new Size(128, 128))) mascot = cactus.ToBitmap();
            ApplyAppearance(size, shape, savedPosition);
            mascotTimer.Tick += delegate {
                UpdateMascotAnimation();
                RedrawMascot();
            };
            ApplyIcon(icon);
            dropTimer.Tick += delegate {
                if (dropClock.ElapsedMilliseconds >= 360) dropTimer.Stop();
                RedrawMascot();
            };
            singleClickTimer.Tick += delegate { FinishSingleClick(); };
            tooltip.SetToolTip(this, Ui.T("单击展开或收起，双击写文档。也可拖入图片、文字或链接。"));
            var menu = new ContextMenuStrip();
            menu.Items.Add(Ui.T("区域截图"), null, delegate { if (ScreenshotRequested != null) ScreenshotRequested(); });
            menu.Items.Add(Ui.T("展开 / 收起"), null, delegate { CancelPendingClick(); if (ToggleRequested != null) ToggleRequested(); });
            menu.Items.Add(Ui.T("写文档"), null, delegate { RequestDocument(); });
            menu.Items.Add(Ui.T("退出随手夹"), null, delegate { if (ExitRequested != null) ExitRequested(); });
            ContextMenuStrip = menu;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        internal static int NormalizeSize(int size)
        {
            return Clamp(size, MinimumLogicalSize, MaximumLogicalSize);
        }

        internal static string NormalizeShape(string value)
        {
            return value == "rounded-square" || value == "capsule" ? value : "circle";
        }

        internal void ApplyAppearance(int logicalSize, string value, Point? anchor)
        {
            this.logicalSize = NormalizeSize(logicalSize);
            var nextShape = NormalizeShape(value);
            var area = Screen.FromPoint(anchor ?? Cursor.Position).WorkingArea;
            int height = Math.Min(area.Height, (int)Math.Round(this.logicalSize * dpiScale));
            int width = Math.Min(area.Width, nextShape == "capsule" ? (int)Math.Round(height * 1.5) : height);
            int horizontalMargin = UsesGalaxyLayer ? (int)Math.Ceiling(height * .50) : 0;
            int verticalMargin = UsesGalaxyLayer ? (int)Math.Ceiling(height * .22) : 0;
            var size = new Size(width + 2 * horizontalMargin, height + 2 * verticalMargin);
            Point frameLocation = anchor ?? new Point(area.Right - width - horizontalMargin - 14, area.Top + area.Height / 3);
            var location = KeepOnScreen(new Point(frameLocation.X - horizontalMargin, frameLocation.Y - verticalMargin), area, size);
            var bounds = new Rectangle(location, size);
            var nextFrame = new Rectangle(horizontalMargin, verticalMargin, width, height);
            if (shape == nextShape && Bounds == bounds && frame == nextFrame) return;
            shape = nextShape;
            frame = nextFrame;
            Bounds = bounds;
            if (UsesGalaxyLayer) Region = null;
            else using (var outline = Outline(frame)) Region = new Region(outline);
            RedrawMascot();
        }

        private GraphicsPath Outline(Rectangle bounds)
        {
            if (shape == "circle")
            {
                var path = new GraphicsPath();
                path.AddEllipse(bounds);
                return path;
            }
            int radius = shape == "capsule" ? (bounds.Height + 1) / 2 : Math.Max(1, bounds.Height / 5);
            return BubblePaint.Rounded(bounds, radius);
        }

        public void ApplyTheme(Appearance value)
        {
            theme = value;
            BackColor = iconTheme == AppIcon.Galaxy ? GalaxyBackground : theme.Ball;
            if (ContextMenuStrip != null) theme.ApplyMenu(ContextMenuStrip);
            RedrawMascot();
        }

        internal void ApplyIcon(string value)
        {
            string next = AppIcon.Normalize(value);
            if (iconTheme == next) return;
            var anchor = FrameLocation;
            bool layered = UsesGalaxyLayer;
            iconTheme = next;
            mascotClock.Reset();
            BackColor = iconTheme == AppIcon.Galaxy ? GalaxyBackground : theme.Ball;
            if (layered != UsesGalaxyLayer && IsHandleCreated) RecreateHandle();
            ApplyAppearance(logicalSize, shape, anchor);
            UpdateMascotAnimation();
            RedrawMascot();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            UpdateMascotAnimation();
            RedrawMascot();
        }

        private void UpdateMascotAnimation()
        {
            if (IsDisposed || Disposing || mascotTimer == null) return;
            if (iconTheme == AppIcon.Galaxy && Visible && Motion.Enabled)
            {
                if (!mascotTimer.Enabled) { mascotClock.Start(); mascotTimer.Start(); }
            }
            else
            {
                mascotTimer.Stop();
                mascotClock.Stop();
            }
        }

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (message.Msg == 0x001A && iconTheme == AppIcon.Galaxy) // WM_SETTINGCHANGE
            {
                UpdateMascotAnimation();
                RedrawMascot();
            }
        }

        public void RefreshLanguage()
        {
            Ui.Refresh(this);
            if (ContextMenuStrip != null) Ui.Refresh(ContextMenuStrip);
            tooltip.SetToolTip(this, Ui.T("单击展开或收起，双击写文档。也可拖入图片、文字或链接。"));
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                if (UsesGalaxyLayer) parameters.ExStyle |= 0x00080000; // WS_EX_LAYERED
                return parameters;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (UsesGalaxyLayer) return;
            base.OnPaint(e);
            PaintMascot(e.Graphics, false);
        }

        private void RedrawMascot()
        {
            if (IsDisposed || Disposing || frame.IsEmpty) return;
            if (!UsesGalaxyLayer) { Invalidate(); return; }
            if (!Visible || !IsHandleCreated) return;
            if (GlassBacking.RenderLayered(Handle, Bounds, graphics => PaintMascot(graphics, true))) return;
            var anchor = FrameLocation;
            galaxyLayerUnavailable = true;
            FeatureLog.Write("floating-icon", "Could not render the layered galaxy button.");
            RecreateHandle();
            ApplyAppearance(logicalSize, shape, anchor);
        }

        private void PaintMascot(Graphics graphics, bool overflow)
        {
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float scale = frame.Height / (float)DefaultLogicalSize;
            int inset = Math.Max(1, (int)Math.Round(1.5f * scale));
            bool galaxy = iconTheme == AppIcon.Galaxy;
            var rimColor = galaxy ? Color.FromArgb(79, 104, 161) : Appearance.Mix(theme.Ball, theme.OnBall, .45);
            if (overflow)
            {
                graphics.Clear(Color.Transparent);
                using (var outline = Outline(Rectangle.Inflate(frame, -1, -1)))
                using (var field = new SolidBrush(GalaxyBackground))
                    graphics.FillPath(field, outline);
            }
            using (var outline = Outline(Rectangle.Inflate(frame, -inset, -inset)))
            using (var rim = new Pen(dropHovered ? theme.Accent : rimColor,
                Math.Max(1, scale) * (dropHovered ? 2 : 1)))
                graphics.DrawPath(rim, outline);
            float t = Math.Min(1, dropClock.ElapsedMilliseconds / 360f);
            float pulse = dropTimer.Enabled ? (float)(Math.Sin(t * Math.PI * 3) * (1 - t)) * 2.5f : 0;
            float iconSize = overflow ? DefaultLogicalSize * GalaxyScale : galaxy ? 27 : 24;
            float size = (iconSize - pulse) * scale;
            float height = (iconSize + pulse) * scale;
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            float centerX = frame.Left + frame.Width / 2f;
            float centerY = frame.Top + frame.Height / 2f;
            var target = new RectangleF(centerX - size / 2, centerY - height / 2, size, height);
            if (galaxy) GalaxyAnimation.Draw(graphics, target, Motion.Enabled ? mascotClock.ElapsedMilliseconds : 0);
            else graphics.DrawImage(mascot, target);
        }

        protected override void OnDragEnter(DragEventArgs e) { base.OnDragEnter(e); SetDropEffect(e); }
        protected override void OnDragOver(DragEventArgs e) { base.OnDragOver(e); SetDropEffect(e); }
        protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); SetDropHover(false); }

        private void SetDropEffect(DragEventArgs e)
        {
            bool allowed = false;
            try
            {
                var data = e.Data;
                if ((e.AllowedEffect & DragDropEffects.Copy) != 0 && data != null && CanAcceptDrop != null && CanAcceptDrop())
                {
                    var files = data.GetDataPresent(DataFormats.FileDrop, false) ? data.GetData(DataFormats.FileDrop, false) as string[] : null;
                    allowed = (files != null && files.Any(MainWindow.SupportedImageFile))
                        || data.GetDataPresent(DataFormats.Bitmap) || data.GetDataPresent("PNG", false)
                        || data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(DataFormats.Text)
                        || data.GetDataPresent("UniformResourceLocatorW", false) || data.GetDataPresent("UniformResourceLocator", false);
                }
            }
            catch (Exception error) { FeatureLog.Write("drop", error.Message); }
            e.Effect = allowed ? DragDropEffects.Copy : DragDropEffects.None;
            SetDropHover(allowed);
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            SetDropEffect(e);
            SetDropHover(false);
            if (e.Effect == DragDropEffects.None || DropRequested == null) return;
            try
            {
                if (!DropRequested(e.Data)) { e.Effect = DragDropEffects.None; return; }
                if (Motion.Enabled) { dropClock.Restart(); dropTimer.Start(); }
                RedrawMascot();
            }
            catch (Exception error) { e.Effect = DragDropEffects.None; FeatureLog.Write("drop", error.Message); }
        }

        private void SetDropHover(bool value)
        {
            if (dropHovered == value) return;
            dropHovered = value;
            RedrawMascot();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right) CancelPendingClick();
            if (e.Button != MouseButtons.Left) return;
            mouseStart = PointToScreen(e.Location);
            windowStart = Location;
            pressed = true;
            dragging = false;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!pressed) return;
            Point point = PointToScreen(e.Location);
            int dx = point.X - mouseStart.X;
            int dy = point.Y - mouseStart.Y;
            Size threshold = SystemInformation.DragSize;
            if (!dragging && Math.Abs(dx) < Math.Max(2, threshold.Width / 2)
                && Math.Abs(dy) < Math.Max(2, threshold.Height / 2)) return;
            CancelPendingClick();
            dragging = true;
            Location = KeepOnScreen(new Point(windowStart.X + dx, windowStart.Y + dy), Screen.FromPoint(point).WorkingArea, Size);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !pressed) return;
            pressed = false;
            Capture = false;
            if (dragging)
            {
                if (PositionChanged != null) PositionChanged(FrameLocation);
            }
            else if (Region == null ? ClientRectangle.Contains(e.Location) : Region.IsVisible(e.Location))
                CompleteClick(PointToScreen(e.Location));
        }

        private void CompleteClick(Point location)
        {
            if (DocumentRequested == null) { if (ToggleRequested != null) ToggleRequested(); return; }
            int elapsed = ClickElapsed;
            if (singleClickTimer.Enabled && elapsed >= 0 && elapsed <= SystemInformation.DoubleClickTime
                && IsNearFirstClick(location))
            {
                var undo = undoFastOpen;
                CancelPendingClick();
                if (undo != null) undo();
                RequestDocument();
                return;
            }
            if (singleClickTimer.Enabled) FinishSingleClick();
            firstClick = location;
            firstClickTime = Environment.TickCount;
            singleClickTimer.Interval = SystemInformation.DoubleClickTime;
            singleClickTimer.Start();
            if (FastOpenRequested != null) undoFastOpen = FastOpenRequested();
        }

        private int ClickElapsed { get { return unchecked(Environment.TickCount - firstClickTime); } }

        private bool IsNearFirstClick(Point location)
        {
            var threshold = SystemInformation.DoubleClickSize;
            return Math.Abs(location.X - firstClick.X) <= threshold.Width / 2
                && Math.Abs(location.Y - firstClick.Y) <= threshold.Height / 2;
        }

        private void FinishSingleClick()
        {
            bool alreadyOpened = undoFastOpen != null;
            CancelPendingClick();
            if (!alreadyOpened && ToggleRequested != null) ToggleRequested();
        }

        private void CancelPendingClick()
        {
            singleClickTimer.Stop();
            undoFastOpen = null;
        }

        private void RequestDocument()
        {
            CancelPendingClick();
            if (DocumentRequested != null) DocumentRequested();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) pressed = false;
        }

        private static Point KeepOnScreen(Point location, Rectangle area, Size size)
        {
            return new Point(Clamp(location.X, area.Left, area.Right - size.Width),
                Clamp(location.Y, area.Top, area.Bottom - size.Height));
        }

        internal static int Clamp(int value, int min, int max)
        {
            return Math.Max(min, Math.Min(max, value));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                dropTimer.Dispose();
                singleClickTimer.Dispose();
                mascotTimer.Dispose();
                if (mascot != null) mascot.Dispose();
                tooltip.Dispose();
                if (ContextMenuStrip != null) ContextMenuStrip.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class Editor : Form
    {
        private readonly TextBox note = new TextBox();
        public string Value { get { return note.Text; } }

        public Editor(Font font, Appearance theme, string title, string label, string initial, bool multiline, bool allowEmpty)
        {
            Font = font;
            Text = title;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(multiline ? 454 : 350, multiline ? 258 : Math.Max(135, Font.Height * 3 + 72));
            MinimumSize = multiline ? new Size(390, 220) : Size;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = label, AutoSize = true }, 0, 0);
            note.Dock = DockStyle.Fill;
            note.Multiline = multiline;
            if (multiline) note.ScrollBars = ScrollBars.Vertical;
            else note.MaxLength = 60;
            note.Text = initial;
            note.AccessibleName = label;
            layout.Controls.Add(note, 0, 1);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            var cancel = new BubbleButton(Ui.T("取消")) { DialogResult = DialogResult.Cancel };
            var ok = new BubbleButton(Ui.T("保存"));
            ok.Click += delegate {
                if (!allowEmpty && String.IsNullOrWhiteSpace(note.Text)) { note.Focus(); return; }
                DialogResult = DialogResult.OK;
            };
            buttons.Controls.AddRange(new Control[] { cancel, ok });
            layout.Controls.Add(buttons, 0, 2);
            Controls.Add(layout);
            CancelButton = cancel;
            AcceptButton = ok;
            ActiveControl = note;
            theme.Apply(this);
        }
    }

    internal sealed class ImageWindow : Form
    {
        private Image image;
        private readonly Panel scroll = new Panel();
        private readonly PictureBox picture = new PictureBox();
        private readonly TextHitPulse textHit;
        private readonly Label zoomText = new Label();
        private readonly Label sourceText = new Label { Dock = DockStyle.Top, AutoEllipsis = true, Height = 26,
            Padding = new Padding(10, 3, 10, 0), Visible = false };
        private readonly ToolTip sourceTip = new ToolTip();
        private string source = "";
        private double zoom;
        private bool fit = true;
        private bool panning;
        private Point panStart, scrollStart;
        public event Action<int> StepRequested;
        public event Action AnnotationRequested;
        public event Action AnalysisRequested;
        public event Action PinRequested;
        public event Action LocalOcrRequested;
        internal readonly PreviewActions Actions = new PreviewActions(DockStyle.Top);

        private readonly Func<string, string> validateExport;

        public ImageWindow(Image image, Font font, Func<string, string> validateExport)
        {
            this.image = image;
            this.validateExport = validateExport;
            Font = font;
            Text = Ui.T("图片预览");
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(950, area.Width - 80), Math.Min(680, area.Height - 100));
            MinimumSize = new Size(320, 240);
            ShowInTaskbar = false;
            KeyPreview = true;
            var toolbar = new BufferedFlowPanel {
                Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8, 4, 0, 4)
            };
            var reset = new BubbleButton(Ui.T("适应窗口"));
            reset.Click += delegate { Fit(); };
            var original = new BubbleButton(Ui.T("原始大小"));
            original.Click += delegate { fit = false; SetZoom(1); };
            var previous = new BubbleButton(Ui.T("‹ 上一张"));
            previous.Click += delegate { Step(-1); };
            var next = new BubbleButton(Ui.T("下一张 ›"));
            next.Click += delegate { Step(1); };
            var save = new BubbleButton(Ui.T("另存 PNG"));
            save.Click += delegate { SaveImage(); };
            var annotate = new BubbleButton(Ui.T("标注图片"));
            annotate.Click += delegate { if (AnnotationRequested != null) AnnotationRequested(); };
            var analyze = new BubbleButton(Ui.T("AI 解析"));
            analyze.Click += delegate { if (AnalysisRequested != null) AnalysisRequested(); };
            var pin = new BubbleButton(Ui.T("置顶贴图"));
            pin.Click += delegate { if (PinRequested != null) PinRequested(); };
            var recognize = new BubbleButton(Ui.T("复制图中文字"));
            recognize.Click += delegate { if (LocalOcrRequested != null) LocalOcrRequested(); };
            zoomText.AutoSize = true;
            zoomText.Margin = new Padding(12, 7, 0, 0);
            toolbar.Controls.AddRange(new Control[] { previous, next, reset, original, annotate, analyze, pin, recognize, save, zoomText });
            scroll.AutoScroll = true;
            scroll.Dock = DockStyle.Fill;
            picture.SizeMode = PictureBoxSizeMode.StretchImage;
            picture.Image = image;
            textHit = new TextHitPulse(picture.Invalidate);
            picture.Paint += delegate(object sender, PaintEventArgs e) { textHit.Paint(e.Graphics, picture.ClientRectangle); };
            picture.MouseDown += delegate(object sender, MouseEventArgs e) {
                if (e.Button != MouseButtons.Left || !(scroll.HorizontalScroll.Visible || scroll.VerticalScroll.Visible)) return;
                panning = true;
                panStart = Cursor.Position;
                scrollStart = new Point(-scroll.AutoScrollPosition.X, -scroll.AutoScrollPosition.Y);
                picture.Cursor = Cursors.SizeAll;
                picture.Capture = true;
            };
            picture.MouseMove += delegate {
                if (!panning) return;
                var point = Cursor.Position;
                scroll.AutoScrollPosition = new Point(Math.Max(0, scrollStart.X + panStart.X - point.X),
                    Math.Max(0, scrollStart.Y + panStart.Y - point.Y));
            };
            picture.MouseUp += delegate { picture.Capture = false; };
            picture.MouseCaptureChanged += delegate { if (!picture.Capture) { panning = false; picture.Cursor = Cursors.Default; } };
            scroll.Controls.Add(picture);
            Controls.Add(scroll);
            Controls.Add(toolbar);
            Controls.Add(sourceText);
            Controls.Add(Actions);
            scroll.Resize += delegate { if (fit) Fit(); };
            MouseWheel += delegate(object sender, MouseEventArgs e) {
                var handled = e as HandledMouseEventArgs;
                if (handled != null) handled.Handled = true;
                fit = false;
                Point pointer = scroll.PointToClient(Cursor.Position);
                bool anchored = scroll.ClientRectangle.Contains(pointer);
                double x = (pointer.X - picture.Left) / (double)Math.Max(1, picture.Width);
                double y = (pointer.Y - picture.Top) / (double)Math.Max(1, picture.Height);
                SetZoom(zoom * Math.Pow(1.2, e.Delta / 120.0));
                if (anchored)
                    scroll.AutoScrollPosition = new Point(Math.Max(0, (int)(picture.Left + x * picture.Width - pointer.X)),
                        Math.Max(0, (int)(picture.Top + y * picture.Height - pointer.Y)));
            };
            Shown += delegate { Fit(); };
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == Keys.Escape) { Close(); return true; }
            if (key == Keys.Left || key == Keys.Right) { Step(key == Keys.Left ? -1 : 1); return true; }
            return base.ProcessCmdKey(ref msg, key);
        }

        private void Step(int direction) { if (StepRequested != null) StepRequested(direction); }

        internal void SetCaptureSource(Note note)
        {
            source = note.SourceTitle ?? "";
            if (!String.IsNullOrWhiteSpace(note.SourceApplication))
                source = source.Length == 0 ? note.SourceApplication : note.SourceApplication + " · " + source;
            RefreshSource();
        }

        private void RefreshSource()
        {
            sourceText.Text = Ui.Format("来源  {0}", "Source  {0}", source);
            sourceText.Visible = source.Length != 0;
            sourceTip.SetToolTip(sourceText, sourceText.Text);
        }

        public void ReplaceImage(Image replacement)
        {
            textHit.Show(RectangleF.Empty);
            var old = image;
            image = replacement;
            picture.Image = replacement;
            old.Dispose();
            Fit();
        }

        internal void SetTextHit(RectangleF region, bool replay)
        {
            if (region.IsEmpty) { textHit.Show(region); return; }
            if (textHit.Region == region && !replay) return;
            if (fit && region.Height * picture.Height < 16)
            {
                double enlarged = Math.Min(1, 20 / (region.Height * image.Height));
                if (enlarged > zoom) { fit = false; SetZoom(enlarged); }
            }
            var position = TextHitPulse.OnImage(region, picture.Bounds);
            if (!scroll.ClientRectangle.Contains(Rectangle.Ceiling(position)))
            {
                var offset = scroll.AutoScrollPosition;
                scroll.AutoScrollPosition = new Point(
                    Math.Max(0, (int)(position.Left + position.Width / 2 - offset.X - scroll.ClientSize.Width / 2)),
                    Math.Max(0, (int)(position.Top + position.Height / 2 - offset.Y - scroll.ClientSize.Height / 2)));
            }
            textHit.Show(region, replay);
        }

        private void SaveImage()
        {
            using (var dialog = new SaveFileDialog { Filter = Ui.T("PNG 图片 (*.png)") + "|*.png", DefaultExt = "png",
                AddExtension = true, FileName = Ui.T("随手夹-") + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { AtomicFile.Write(validateExport(dialog.FileName), path => image.Save(path, ImageFormat.Png)); }
                catch (Exception error) { MessageBox.Show(this, Ui.T("无法保存图片。\n") + error.Message, Text); }
            }
        }

        public void ApplyTheme(Appearance theme)
        {
            theme.Apply(this);
            scroll.BackColor = theme.Canvas;
            zoomText.ForeColor = theme.Muted;
            sourceText.ForeColor = theme.Muted;
        }

        public void RefreshLanguage()
        {
            Ui.Refresh(this);
            zoomText.Text = Math.Round(zoom * 100) + Ui.T("%  ·  滚轮缩放");
            RefreshSource();
        }

        private void Fit()
        {
            fit = true;
            if (scroll.ClientSize.Width <= 20 || scroll.ClientSize.Height <= 20) return;
            double scale = Math.Min((scroll.ClientSize.Width - 20.0) / image.Width,
                (scroll.ClientSize.Height - 20.0) / image.Height);
            SetZoom(Math.Min(1, scale));
        }

        private void SetZoom(double value)
        {
            zoom = Math.Min(5, Math.Max(fit ? 0.001 : Math.Min(0.05, zoom), value));
            int width = Math.Max(1, (int)(image.Width * zoom));
            int height = Math.Max(1, (int)(image.Height * zoom));
            scroll.AutoScrollPosition = Point.Empty;
            picture.Bounds = new Rectangle(Math.Max(0, (scroll.ClientSize.Width - width) / 2),
                Math.Max(0, (scroll.ClientSize.Height - height) / 2), width, height);
            scroll.AutoScrollMinSize = new Size(width, height);
            zoomText.Text = Math.Round(zoom * 100) + Ui.T("%  ·  滚轮缩放");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                sourceTip.Dispose();
                textHit.Dispose();
                picture.Image = null;
                image.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
