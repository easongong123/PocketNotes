using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PocketNotes
{
    internal static class Ui
    {
        internal static readonly string[] LanguageIds = { "zh", "en", "ja", "fr", "de" };
        internal static readonly string[] LanguageNames = { "简体中文", "English", "日本語", "Français", "Deutsch" };
        private static string language = "zh", previousLanguage = "zh";
        internal static string Language { get { return language; } }

        internal static string NormalizeLanguage(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return "en";
            string code = value.Trim().ToLowerInvariant();
            int separator = code.IndexOfAny(new[] { '-', '_' });
            if (separator >= 0) code = code.Substring(0, separator);
            return Array.IndexOf(LanguageIds, code) >= 0 ? code : "en";
        }

        internal static string FontGroup { get { return language == "zh" || language == "ja" ? language : "latin"; } }

        internal static Font CreateInterfaceFont(float size, FontStyle style)
        {
            string[] candidates;
            switch (FontGroup)
            {
                case "zh": candidates = new[] { "Microsoft YaHei UI", "Segoe UI" }; break;
                case "ja": candidates = new[] { "Yu Gothic UI", "Meiryo UI", "Segoe UI" }; break;
                default: candidates = new[] { "Segoe UI" }; break;
            }
            foreach (string name in candidates)
            {
                FontFamily family;
                try { family = new FontFamily(name); }
                catch (ArgumentException) { continue; }
                using (family)
                    if (family.IsStyleAvailable(style)) return new Font(family, size, style);
            }
            return new Font(SystemFonts.MessageBoxFont.Name, size, style);
        }

        internal static void SetLanguage(string value)
        {
            var next = NormalizeLanguage(value);
            if (next == language) return;
            previousLanguage = language;
            language = next;
        }
        private static readonly Dictionary<string, string> Translations = new Dictionary<string, string>(StringComparer.Ordinal) {
            { "随手夹", "PocketNotes" },
            { "随手夹小圆球", "PocketNotes floating button" },
            { "随手夹区域截图", "PocketNotes screen capture" },
            { "＋ 新建文件夹", "＋ Folder" },
            { "新建文件夹", "New folder" },
            { "删除文件夹", "Delete folder" },
            { "粘贴 Ctrl+V", "Paste Ctrl+V" },
            { "截图", "Capture" },
            { "设置 ▾", "Settings ▾" },
            { "截图工具 ▾", "Capture tools ▾" },
            { "整理 ▾", "Organize ▾" },
            { "外观 ▾", "Appearance ▾" },
            { "存储设置…", "Storage settings…" },
            { "悬浮球和图标…", "Floating button and icon…" },
            { "主题颜色", "Theme" },
            { "红色", "Red" },
            { "橙色", "Orange" },
            { "蓝色", "Blue" },
            { "紫色", "Purple" },
            { "绿色", "Green" },
            { "黄色", "Yellow" },
            { "黑色", "Black" },
            { "白色", "White" },
            { "青色", "Cyan" },
            { "克莱因蓝 + 爱马仕橙", "Klein Blue + Hermès Orange" },
            { "复古粉 + 军绿色", "Vintage Pink + Army Green" },
            { "明黄 + 皇家紫", "Bright Yellow + Royal Purple" },
            { "黑白", "Black + White" },
            { "青色 + 洋红", "Cyan + Magenta" },
            { "钴蓝 + 明黄", "Cobalt Blue + Bright Yellow" },
            { "青色 + 暖琥珀", "Cyan + Warm Amber" },
            { "紫罗兰 + 牛油果绿", "Violet + Avocado Green" },
            { "电光紫 + 荧光绿", "Electric Purple + Neon Green" },
            { "深灰 + 亮蓝", "Charcoal + Bright Blue" },
            { "重命名文件夹", "Rename folder" },
            { "调整文件夹顺序", "Reorder folders" },
            { "搜索全部文件夹", "Search all folders" },
            { "命令面板", "Command palette" },
            { "搜索或输入命令", "Search or type a command" },
            { "↑ ↓ 选择 · Enter 打开 · > 命令 · Esc 关闭", "↑ ↓ Select · Enter Open · > Commands · Esc Close" },
            { "回收站为空。", "Trash is empty." },
            { "彻底删除回收站中的全部项目？此操作无法撤销。", "Permanently delete all items in Trash? This cannot be undone." },
            { "写文档", "Write a document" },
            { "新建文档", "New document" },
            { "单击展开或收起，双击写文档。也可拖入图片、文字或链接。", "Click to toggle PocketNotes, or double-click to write a document. You can also drop images, text, and links." },
            { "插入截图", "Insert screenshot" },
            { "添加段落", "Add paragraph" },
            { "保存草稿", "Save draft" },
            { "打开草稿", "Open draft" },
            { "导出 Word", "Export Word" },
            { "导出 PDF", "Export PDF" },
            { "文档标题", "Document title" },
            { "正文", "Body text" },
            { "移除", "Remove" },
            { "随手夹文档", "PocketNotes document" },
            { "随手夹草稿", "PocketNotes draft" },
            { "写好正文后，可在光标位置插入随手夹里的截图。", "Write in the text box, then insert a saved screenshot at the cursor." },
            { "插入截图会放在当前光标位置。", "Screenshots will be inserted at the cursor." },
            { "已达到文档内容上限。", "The document has reached its content limit." },
            { "移除这一段正文？", "Remove this paragraph?" },
            { "随手夹里还没有截图。", "There are no screenshots in PocketNotes yet." },
            { "无法读取这张截图。", "Could not read this screenshot." },
            { "文档里的截图超过 150 MB，请先移除一张。", "The screenshots exceed 150 MB. Remove one to continue." },
            { "截图已插入，可以接着写。", "Screenshot inserted. You can continue writing." },
            { "草稿已保存。", "Draft saved." },
            { "草稿已打开。", "Draft opened." },
            { "无法保存草稿。", "Could not save the draft." },
            { "无法打开草稿。", "Could not open the draft." },
            { "请先写点内容或插入截图。", "Write some text or insert a screenshot first." },
            { "正在导出文档…", "Exporting the document…" },
            { "无法导出文档。", "Could not export the document." },
            { "这一页的内容无法排版。", "The content does not fit on this page." },
            { "要把当前修改保存为随手夹草稿吗？", "Save your changes as a PocketNotes draft?" },
            { "按文件夹、文件名或备注查找", "Find by folder, filename, or remark" },
            { "插入选中截图", "Insert selected screenshot" },
            { "截图列表", "Screenshot list" },
            { "AI 解析设置", "AI extraction settings" },
            { "AI 解析", "AI extraction" },
            { "AI 服务", "AI provider" },
            { "停用", "Disabled" },
            { "OpenAI 模型", "OpenAI model" },
            { "Ollama 地址", "Ollama URL" },
            { "Ollama 模型", "Ollama model" },
            { "清除已保存的 OpenAI API Key", "Clear the saved OpenAI API key" },
            { "清除已保存的 DeepSeek API Key", "Clear the saved DeepSeek API key" },
            { "请填写 DeepSeek API Key。", "Enter the DeepSeek API key." },
            { "开始解析时仅发送所选图片。API Key 留空会保留已保存的值。", "Start sends only the selected image. Leave the API key blank to keep the saved value." },
            { "请填写 API Key 和模型名称。", "Enter the API key and model name." },
            { "请填写模型名称。", "Enter the model name." },
            { "输出格式", "Output format" },
            { "自动识别", "Automatic" },
            { "Markdown 表格", "Markdown table" },
            { "LaTeX 公式", "LaTeX formula" },
            { "代码块", "Code block" },
            { "开始解析", "Start" },
            { "停止解析", "Cancel extraction" },
            { "存为文字", "Save as text" },
            { "正在解析图片…", "Extracting text…" },
            { "解析完成，可先核对结果再复制。", "Extraction complete. Check the result before copying." },
            { "解析已取消。", "Extraction canceled." },
            { "AI 服务响应超时。", "AI service timed out." },
            { "无法完成 AI 解析，请检查连接和服务设置。", "Extraction failed. Check the connection and AI settings." },
            { "已复制", "Copied" },
            { "已保存", "Saved" },
            { "滚动长截图", "Scrolling capture" },
            { "首帧就绪后，在原窗口慢慢向下滚动。", "Wait for the first frame, then slowly scroll in the original window." },
            { "保存长图", "Save long image" },
            { "先标注", "Annotate first" },
            { "请选一个更大的区域来拼接长图。", "Select a larger area for scrolling capture." },
            { "选区外没有空间放工具栏。开始后可从托盘的「显示随手夹」找回工具栏，再保存或取消。", "The toolbar does not fit outside the selection. Use Show PocketNotes in the system tray to get the toolbar back and save or cancel." },
            { "开始长截图", "Start scrolling capture" },
            { "继续长截图", "Resume scrolling capture" },
            { "放弃未保存的长截图并退出随手夹？", "Discard the unsaved scrolling capture and quit PocketNotes?" },
            { "长截图仍在，可重新复制、保存或标注。", "The capture is still available. Try copying, saving, or annotating again." },
            { "长截图处理失败，可以重试。", "Could not process the capture. You can try again." },
            { "长截图快捷键已被占用，请缩小选区，让工具栏能放在旁边。", "The shortcut is taken. Choose a smaller area so the toolbar can sit beside it." },
            { "等待原窗口恢复…", "Waiting for the original window…" },
            { "已达到长度上限，请保存长图。", "Reached the length limit. Save the long image." },
            { "没有可靠重叠。请向上回一点，再慢慢向下滚。", "No reliable overlap. Scroll back a little, then scroll down slowly." },
            { "无法取得下一帧。可以保存已拼接部分。", "Could not capture the next frame. You can save what was joined." },
            { "WebDAV 同步", "WebDAV sync" },
            { "WebDAV 同步设置", "WebDAV settings" },
            { "立即同步", "Sync now" },
            { "同步冲突", "Sync conflict" },
            { "同步正在进行…", "Sync in progress…" },
            { "WebDAV 目录", "WebDAV directory" },
            { "用户名", "Username" },
            { "密码", "Password" },
            { "私密夹", "Private vault" },
            { "延时截图", "Delayed capture" },
            { "选择标注", "Select annotation" },
            { "图片已保存，可编辑标注未能写入或清理。", "Image saved. Editable annotations could not be saved or removed." },
            { "重做", "Redo" },
            { "截图历史", "Capture history" },
            { "按项目筛选", "Filter by project" },
            { "所有项目", "All projects" },
            { "按来源筛选", "Filter by source" },
            { "所有来源", "All sources" },
            { "按标签筛选", "Filter by tag" },
            { "所有标签", "All tags" },
            { "打开图片", "Open image" },
            { "编辑标签", "Edit tags" },
            { "用空格或逗号分隔标签", "Separate tags with spaces or commas" },
            { "智能命名", "Suggest an image name" },
            { "关联另一张截图", "Link another screenshot" },
            { "打开关联截图", "Open linked screenshot" },
            { "插入关联", "Insert link" },
            { "已添加截图关联。", "Screenshot link added." },
            { "目录", "Contents" },
            { "标签", "Tags" },
            { "关联截图", "Linked screenshot" },
            { " · 续", " · continued" },
            { "生成图文报告", "Create a screenshot report" },
            { "故障报告", "Bug report" },
            { "图文教程", "Illustrated tutorial" },
            { "需求文档", "Requirements document" },
            { "问题描述和影响", "Problem and impact" },
            { "复现步骤", "Steps to reproduce" },
            { "预期结果与实际结果", "Expected and actual results" },
            { "目标与准备工作", "Goal and prerequisites" },
            { "操作步骤", "Instructions" },
            { "结果与注意事项", "Results and notes" },
            { "背景和目标", "Background and goals" },
            { "需求与交互", "Requirements and interactions" },
            { "验收条件", "Acceptance criteria" },
            { "附图", "Screenshots" },
            { "截图太多，请先选一部分再生成报告。", "Select fewer screenshots before creating a report." },
            { "无法生成报告。", "Could not create the report." },
            { "截图后续操作", "Capture actions" },
            { "截图仍在，可以重新复制或保存。", "The screenshot is still available. Try copying or saving it again." },
            { "截图已保存到当前文件夹。", "Screenshot saved to the current folder." },
            { "复制截图", "Copy screenshot" },
            { "导出 ZIP", "Export ZIP" },
            { "生成 Markdown", "Create Markdown" },
            { "运行脚本…", "Run a script…" },
            { "上一个截图脚本仍在运行。", "A capture script is already running." },
            { "选择要运行的 PowerShell 脚本", "Choose a PowerShell script to run" },
            { "已启动截图脚本。", "Capture script started." },
            { "无法运行截图脚本。", "Could not run the capture script." },
            { "取色收藏", "Saved colors" },
            { "屏幕翻译", "Screen translation" },
            { "本地 AI 写备注", "Draft remarks with local AI" },
            { "屏幕翻译与本地备注只接受本机 Ollama 地址。", "Screen translation and local remarks accept only a local Ollama address." },
            { "请填写已经下载的本地 Ollama 模型名。", "Enter the name of a downloaded local Ollama model." },
            { "输出语言", "Output language" },
            { "原图覆盖", "Translated overlay" },
            { "识别结果", "Text result" },
            { "生成草稿", "Generate a draft" },
            { "开始翻译", "Translate" },
            { "追加到备注", "Append to remark" },
            { "已追加到备注。", "Appended to the remark." },
            { "先安装并启动 Ollama，再填入已下载的本地模型名。", "Start Ollama, then enter the name of a downloaded local model." },
            { "正在本机处理…", "Processing locally…" },
            { "文字太多，请缩小选区。", "Select a smaller area with less text." },
            { "已完成，请核对内容。", "Done. Review the result." },
            { "已停止或超时。", "Stopped or timed out." },
            { "无法连接本机 Ollama，请确认服务已启动。", "Could not reach local Ollama. Check that the service is running." },
            { "本地模型返回了无法读取的内容。", "The local model returned unreadable output." },
            { "自动脱敏", "Redact detected details" },
            { "没有找到可遮盖的手机号或邮箱。", "No mobile numbers or email addresses were detected." },
            { "马赛克或脱敏会将副本中的全部标注合并到图片。另存副本也会保留未脱敏的原图。继续保存吗？", "Mosaic or redaction flattens all annotations in the copy. Saving a copy also keeps the unredacted original. Save?" },
            { "马赛克或脱敏会将全部标注合并到图片，保存后无法再单独编辑这些标注。继续保存吗？", "Mosaic or redaction flattens all annotations into the image. Individual annotations will no longer be editable. Save?" },
            { "这张截图可能还在 Windows 剪贴板或历史中。", "The screenshot may still be in the Windows clipboard or its history." },
            { "私密夹已解锁，但部分旧版同步副本未能清理。", "The private vault is unlocked, but some old local sync copies could not be cleaned up." },
            { "私密夹已解锁，但部分旧文件未能清理。请关闭占用文件的程序，下次解锁时会重试。", "The private vault is unlocked, but some old files could not be removed. Close any program using these files. PocketNotes will try again on the next unlock." },
            { "截图水印…", "Screenshot watermark…" },
            { "对比两张所选截图", "Compare two selected screenshots" },
            { "对比同区域上一版", "Compare with the previous capture of this area" },
            { "按住 Ctrl 选中两张截图再对比。", "Hold Ctrl and select two screenshots to compare them." },
            { "无法对比图片。", "Could not compare the images." },
            { "水印文字，留空关闭", "Watermark text. Leave empty to turn off." },
            { "截图对比", "Screenshot comparison" },
            { "滑块对比", "Wipe" },
            { "透明叠放", "Overlay opacity" },
            { "像素差异", "Pixel differences" },
            { "4 收藏", "4 Save" },
            { "已收藏颜色", "Color saved" },
            { "在截图界面按 C 取色，再按 4 收藏。", "In the capture overlay, press C to sample, then 4 to save." },
            { "关联截图（未包含在此导出）", "Linked screenshot (outside this export)" },
            { "横向长截图", "Horizontal scrolling capture" },
            { "首帧就绪后，在原窗口慢慢向右滚动。", "Wait for the first frame, then scroll right in the source window." },
            { "没有可靠重叠。请向左回一点，再慢慢向右滚。", "No reliable overlap. Scroll back a little, then proceed right slowly." },
            { "取消延时截图", "Cancel delayed capture" },
            { "贴图管理", "Manage pinned images" },
            { "恢复贴图鼠标操作", "Restore mouse interaction" },
            { "关闭全部贴图", "Close all pinned images" },
            { "置顶贴图", "Pin image" },
            { "鼠标穿透", "Click through" },
            { "滚轮缩放 · Shift + 滚轮调透明度", "Scroll to zoom · Shift + scroll for opacity" },
            { "单击选窗口 · 拖动选区域 · C 取色", "Click a window · Drag a region · C picks a color" },
            { "  ·  滚轮缩放  ·  C 取色", "  ·  Scroll to resize  ·  C picks a color" },
            { "复制图中文字", "Copy image text" },
            { "没有识别到文字。", "No text was recognized." },
            { "文字识别在本机完成。", "Text recognized on this device." },
            { "无法读取图片文字。可检查 Windows OCR 语言包。", "Could not read image text. Check the Windows OCR language packs." },
            { "移入私密夹…", "Move to private vault…" },
            { "创建私密夹", "Create private vault" },
            { "保存恢复码", "Save recovery code" },
            { "恢复码", "Recovery code" },
            { "复制恢复码", "Copy recovery code" },
            { "完成", "Done" },
            { "请把恢复码保存在其他安全的地方。忘记密码时可以用它重设，两样都丢失就无法打开私密夹。", "Keep the recovery code somewhere safe. It can reset a forgotten password. Without either, the vault cannot be opened." },
            { "解锁私密夹", "Unlock private vault" },
            { "忘记密码？", "Forgot password?" },
            { "解锁", "Unlock" },
            { "使用密码", "Use password" },
            { "输入恢复码即可重设密码。", "Enter the recovery code to reset the password." },
            { "正在解锁…", "Unlocking…" },
            { "密码或恢复码不正确，或私密夹已损坏。", "The password or recovery code is incorrect, or the vault is damaged." },
            { "无法读取私密夹。", "Could not read the private vault." },
            { "设置新密码", "Set a new password" },
            { "新密码", "New password" },
            { "确认密码", "Confirm password" },
            { "至少输入 10 个字符。可以用一句好记的话。", "Use at least 10 characters. A memorable passphrase works." },
            { "两次密码输入不一致。", "The passwords do not match." },
            { "正在保存…", "Saving…" },
            { "无法保存私密夹。", "Could not save the private vault." },
            { "正在同步，请完成后再移入私密夹。", "Wait for sync to finish before moving items into the private vault." },
            { "请先在普通列表中选择要移入的内容。", "Select the items to move in the main list first." },
            { "普通列表未能保存，移入已取消。", "The main list could not be saved, so the move was canceled." },
            { "已加密移入，但部分旧文件未能清理。请检查普通项目目录或回收站。", "The items were encrypted, but some original files could not be removed. Check the original project folder or Trash." },
            { "无法放回普通列表，内容仍在私密夹。", "Could not restore the item. It is still in the private vault." },
            { "已放回普通列表，私密夹里的副本仍保留。", "The item was restored. A copy is still in the private vault." },
            { "已放回当前文件夹。", "Restored to the current folder." },
            { "私密内容", "Private items" },
            { "私密内容预览", "Private item preview" },
            { "移入所选", "Move selected" },
            { "放回当前文件夹", "Restore to current folder" },
            { "修改密码", "Change password" },
            { "密码已更新。", "Password updated." },
            { "锁定", "Lock" },
            { "移入后会从普通列表移除。以前导出、同步或复制的副本仍可能存在。", "Moved items leave the main list. Copies previously exported, synced, or copied may still exist." },
            { "私密夹还是空的。先在普通列表选中想保护的图片或文字。", "The vault is empty. Select images or text in the main list to move them here." },
            { "无法读取私密图片。", "Could not read the private image." },
            { "已复制到系统剪贴板。", "Copied to the system clipboard." },
            { "彻底删除选中的私密内容？", "Permanently delete the selected private item?" },
            { "已删除私密内容。", "Private item deleted." },
            { "正在处理…", "Working…" },
            { "私密夹操作失败，请检查存储空间或文件是否正被占用。", "The private vault operation failed. Check available storage and whether the files are in use." },
            { "清除已保存的密码", "Clear the saved password" },
            { "收起时每两分钟同步", "Sync every two minutes while hidden" },
            { "同步会向此目录上传笔记、截图与备注。密码留空会保留已保存的密码。", "Sync sends notes, images and remarks to this directory. Leave the password blank to keep it." },
            { "用户名不能含冒号。", "The username cannot contain a colon." },
            { "本地资料在同步期间有变化，已保留本地内容。请再次同步。", "Local content changed during sync and was kept. Sync again to include those changes." },
            { "无法保存同步结果。", "Could not save the sync result." },
            { "同步完成。", "Sync complete." },
            { "同步超时或已取消。", "Sync timed out or was canceled." },
            { "同步失败。请检查网络和 WebDAV 设置。", "Sync failed. Check your connection and WebDAV settings." },
            { "WebDAV 未提供可用于更新的 ETag，已停止同步。", "WebDAV did not provide a usable ETag. Sync was stopped." },
            { "服务器上的同步清单不见了。请先检查服务器设置和备份。", "The server sync manifest is missing. Check server settings and backups." },
            { "另一台设备正在同步，请稍后重试。", "Another device is syncing. Try again later." },
            { "图片在同步过程中有变化，请重试。", "An image changed during sync. Try again." },
            { "这次同步的图片超过 600 MiB。", "This sync exceeds the 600 MiB image staging limit." },
            { "补识别已有图片", "Index existing images" },
            { "图中文字", "Image text" },
            { "正在后台识别图片文字…", "Indexing image text in the background…" },
            { "没有待识别的图片。", "No images waiting to be indexed." },
            { "无法识别图片文字，请在 Windows 设置中安装对应的 OCR 语言包。", "Image text recognition is unavailable. Install the OCR language pack in Windows Settings." },
            { "导出备份…", "Export backup…" },
            { "导入备份…", "Import backup…" },
            { "窗口置顶", "Always on top" },
            { "收起到系统托盘", "Hide to system tray" },
            { "显示桌面悬浮球", "Show desktop floating button" },
            { "退出随手夹", "Quit PocketNotes" },
            { "文件夹", "Folder" },
            { "搜索", "Search" },
            { "搜索当前文件夹", "Search this folder" },
            { "当前文件夹", "Current folder" },
            { "便签列表", "Note list" },
            { "复制", "Copy" },
            { "编辑", "Edit" },
            { "移到…", "Move…" },
            { "删除", "Delete" },
            { "在这里继续添加", "Add content here" },
            { "输入要插入的文字", "Enter text to insert" },
            { "粘贴", "Paste" },
            { "插入文字", "Add text" },
            { "撤销", "Undo" },
            { "显示随手夹", "Show PocketNotes" },
            { "区域截图", "Capture region" },
            { "退出", "Quit" },
            { "呼出快捷键", "Show/hide shortcut" },
            { "快捷键字母", "Shortcut letter" },
            { "保存", "Save" },
            { "取消", "Cancel" },
            { "关闭", "Close" },
            { "呼出快捷键（Ctrl + Alt + ", "Show/hide shortcut (Ctrl + Alt + " },
            { "手动粘贴", "Manual paste" },
            { " 呼出 / 收起", " show / hide" },
            { "快捷键未启用，可在设置中更换", "Shortcut unavailable. Change it in Settings." },
            { " 条", " items" },
            { "保存失败：", "Save failed: " },
            { "保存失败。\n", "Could not save.\n" },
            { "随手夹的数据未能保存。", "PocketNotes could not save your data." },
            { "随手夹无法打开。\n\n", "PocketNotes could not open.\n\n" },
            { "这个组合键已被占用。请换一个字母。", "That shortcut is already in use. Choose another letter." },
            { "剪贴板里没有可粘贴的图片或文字", "No image or text on the clipboard." },
            { "剪贴板正忙，请再试一次", "The clipboard is busy. Try again." },
            { "无法粘贴：", "Could not paste: " },
            { "已添加 ", "Added " },
            { " 张图片。\n未添加：", " image(s).\nSkipped: " },
            { "已粘贴 ", "Pasted " },
            { " 张图片", " image(s)" },
            { "已粘贴图片", "Image pasted" },
            { "已插入", "Added: " },
            { "图片文件暂时无法删除", "Could not delete the image file." },
            { "已复制，可切回原窗口粘贴", "Copied. Switch back to paste." },
            { "复制失败：", "Could not copy: " },
            { "删除这项内容？", "Delete this item?" },
            { "已删除，可撤销", "Deleted. You can undo this." },
            { "编辑图片备注", "Edit image caption" },
            { "编辑文字", "Edit text" },
            { "图片备注", "Image caption" },
            { "文字内容", "Text" },
            { "文件夹名称", "Folder name" },
            { "文件夹名称已存在，请换一个名字", "That folder name is already in use." },
            { "文件夹名称已存在", "Folder name already exists." },
            { "删除文件夹「", "Delete folder “" },
            { "\n\n里面的 ", "\n\nIts " },
            { " 项内容会移到收件箱。", " item(s) will move to the Inbox." },
            { "已删除文件夹，", "Folder deleted. " },
            { " 项内容已移到收件箱", " item(s) moved to the Inbox." },
            { "已删除文件夹", "Folder deleted" },
            { "已移到「", "Moved to “" },
            { "图片 · 双击查看", "Image · Double-click to open" },
            { "无法打开图片：", "Could not open image: " },
            { "无法打开图片。\n", "Could not open image.\n" },
            { "在末尾继续添加", "Add at end" },
            { "可滚动的文件夹内容", "Scrollable folder contents" },
            { "在此条目后插入", "Insert after this item" },
            { "找不到这张图片，或图片已损坏。", "This image is missing or damaged." },
            { "点击打开大图", "Open image preview" },
            { "单击展开或收起，拖动移动位置", "Click to show or hide. Drag to move." },
            { "展开 / 收起", "Show / hide" },
            { "图片预览", "Image preview" },
            { "文字预览", "Text preview" },
            { "适应窗口", "Fit window" },
            { "原始大小", "Actual size" },
            { "‹ 上一张", "‹ Previous" },
            { "下一张 ›", "Next ›" },
            { "另存 PNG", "Save PNG" },
            { "PNG 图片 (*.png)", "PNG image (*.png)" },
            { "随手夹-", "PocketNotes-" },
            { "无法保存图片。\n", "Could not save the image.\n" },
            { "%  ·  滚轮缩放", "%  ·  Scroll to zoom" },
            { "暂无可撤销的操作", "Nothing to undo" },
            { "已撤销", "Undone" },
            { "已调整顺序", "Order updated" },
            { "收件箱是固定文件夹", "The Inbox is a built-in folder." },
            { "已重命名", "Renamed" },
            { "有两个以上文件夹时可以调整顺序", "Create at least two folders to reorder them." },
            { "文件夹顺序", "Folder order" },
            { "上移", "Move up" },
            { "下移", "Move down" },
            { "输入关键词", "Enter a keyword" },
            { "搜索结果", "Search results" },
            { "打开位置", "Open location" },
            { "截图已保存到当前文件夹", "Screenshot saved to the current folder." },
            { "无法截图。\n", "Could not capture the screen.\n" },
            { "单击选窗口 · 拖动选区域 · Esc 取消", "Click window · Drag area · Esc to cancel" },
            { "放弃截图", "Discard screenshot" },
            { "保留截图", "Keep screenshot" },
            { "复制到剪贴板", "Copy to clipboard" },
            { "存入随手夹", "Save to PocketNotes" },
            { "备份包含无法识别的图片。", "The backup contains an unsupported image." },
            { "找不到有效的备份清单。", "The backup manifest is missing or invalid." },
            { "备份中的文件夹信息有误。", "The backup contains invalid folder data." },
            { "备份中的条目信息有误。", "The backup contains invalid items." },
            { "备份包含无法识别的条目。", "The backup contains unsupported items." },
            { "备份中的图片不完整。", "The backup contains missing or incomplete images." },
            { "备份大小或条目数量超过导入上限。", "The backup exceeds the import limit for size or entry count." },
            { "备份中有图片超过像素上限。", "An image in the backup exceeds the pixel limit." },
            { "随手夹备份 (*.zip)", "PocketNotes backup (*.zip)" },
            { "随手夹备份-", "PocketNotes-Backup-" },
            { "备份已导出", "Backup exported" },
            { "无法导出备份。\n", "Could not export backup.\n" },
            { "导入备份", "Import backup" },
            { "将导入 ", "Import " },
            { " 个文件夹、", " folder(s), " },
            { " 张图片和 ", " image(s), and " },
            { " 项文字或链接。\n\n", " text item(s) or link(s).\n\n" },
            { "是：同名文件夹合并\n否：同名文件夹另建副本\n取消：返回", "Yes: Merge folders with matching names\nNo: Make a separate copy\nCancel: Go back" },
            { "无法导入备份。\n", "Could not import backup.\n" },
            { "已导入 ", "Imported " },
            { " 项内容，可撤销", " item(s). You can undo this." },
            { "图片", "Image" },
            { "文字", "Text" },
            { "链接", "Link" },
            { "收件箱", "Inbox" },
            { "界面语言", "Language" },
            { "悬浮球大小", "Floating button size" },
            { "悬浮球形状", "Floating button shape" },
            { "应用图标", "App icon" },
            { "仙人掌", "Cactus" },
            { "银河系", "Milky Way" },
            { "圆角方形", "Rounded square" },
            { "胶囊形", "Capsule" },
            { "悬浮球外观即时预览，保存后下次启动沿用。", "Preview the floating button as you adjust it. Save to keep the changes." },
            { "背景外观", "Background" },
            { "柔和玻璃", "Soft glass" },
            { "系统云母（Windows 11）", "System Mica (Windows 11)" },
            { "实色背景", "Solid background" },
            { "底色浓度…", "Background opacity…" },
            { "底色浓度", "Background opacity" },
            { "底色越浓，后面的窗口越淡。", "Higher opacity dims the window behind PocketNotes." },
            { "最小化", "Minimize" },
            { "最大化或还原", "Maximize or restore" },
            { "调整窗口大小", "Resize window" },
            { "调整左右区域宽度", "Resize left and right panes" },
            { "窗口位置已保存", "Window position saved" },
            { "应用设置…", "App settings…" },
            { "界面大小…", "Interface size…" },
            { "顶部栏大小", "Top bars" },
            { "底部栏大小", "Bottom bars" },
            { "左侧栏宽度", "Left sidebar width" },
            { "全局字号", "App font size" },
            { "恢复默认大小", "Reset sizes" },
            { "调整会即时预览。窗口较窄时，两栏会各自保留最小宽度。", "Changes preview immediately. Both panes keep a minimum width when the window is narrow." },
            { "开机自启动", "Start with Windows" },
            { "笔记索引已从本机备份恢复。", "The notebook index was recovered from its local copy." },
            { "无法读取笔记索引，且没有可用的本地恢复副本。原有文件已保留。", "The notebook index could not be read and no recovery copy is available. Existing files were preserved." },
            { "登录 Windows 后启动随手夹", "Launch PocketNotes when I sign in" },
            { "无法读取 Windows 自启动设置", "Could not read Windows startup settings" },
            { "无法设置开机自启动。", "Could not update Windows startup settings." },
            { "无法恢复之前的自启动设置，请检查 Windows 的启动应用。", "Could not restore the previous startup setting. Check Startup apps in Windows." },
            { "呼出 / 收起热键", "Toggle window hotkey" },
            { "截图热键", "Screenshot hotkey" },
            { "新项目存储路径", "Storage for new projects" },
            { "浏览…", "Browse…" },
            { "回收站保留天数", "Trash retention (days)" },
            { "现有项目保留原路径。回收站天数设为 0 时关闭自动清理。", "Existing projects stay in place. Set retention to 0 to disable cleanup." },
            { "请为呼出和截图选择不同的热键。", "Choose different hotkeys for toggling and capturing." },
            { "请选择截图存储路径。", "Choose where to save screenshots." },
            { "请输入完整的存储路径。", "Enter a full storage path." },
            { "超过保留天数的回收站截图会自动彻底删除。启用此设置？", "Expired items in Trash will be permanently deleted. Enable automatic cleanup?" },
            { "无法创建项目目录。", "Could not create the project directory." },
            { "无法调整顺序。", "Could not reorder the items." },
            { "无法撤销。", "Could not undo the last change." },
            { "标注截图", "Annotate screenshot" },
            { "箭头", "Arrow" },
            { "矩形框", "Rectangle" },
            { "圆形", "Ellipse" },
            { "自由画笔", "Freehand" },
            { "颜色", "Color" },
            { "高亮", "Highlight" },
            { "高亮亮度", "Highlight intensity" },
            { "保存修改", "Save changes" },
            { "标注图片", "Annotate image" },
            { "图片标注已保存", "Image annotations saved." },
            { "马赛克", "Mosaic" },
            { "框选马赛克", "Area mosaic" },
            { "涂抹马赛克", "Mosaic brush" },
            { "按住左键拖出矩形，松开后盖住整块。", "Drag with the left mouse button to cover a rectangle." },
            { "按住左键自由涂抹，也可以单击盖住一小块。", "Drag with the left mouse button to paint, or click to cover a small spot." },
            { "无法清理旧标注图层，原图未覆盖。请关闭占用文件的程序后重试。", "The old annotation layers could not be removed. The image was not overwritten. Close any program using the files and try again." },
            { "图片和旧标注图层不匹配。旧图层已保留。请另存副本来保存新的标注。", "The image no longer matches its old annotation layers. The layers were kept. Save a copy to keep your new annotations." },
            { "旧标注图层在编辑期间已变化。请另存副本来保存新的标注。", "The original annotation layers changed while you were editing. Save a copy to keep your new annotations." },
            { "旧标注图层暂时无法读取或清理。旧图层已保留。请另存副本来保存新的标注。", "The old annotation layers could not be read or cleaned up. Save a copy to keep your new annotations." },
            { "清除标注", "Clear annotations" },
            { "撤销上一笔 Ctrl+Z", "Undo last mark (Ctrl+Z)" },
            { "序号", "Number" },
            { "文字批注", "Text annotation" },
            { "单击展开或收起，可拖入图片、文字或链接", "Click to show or hide. Drop an image, text, or a link to save it." },
            { "Markdown + 图片文件夹", "Markdown + image folder" },
            { "Markdown 单文件（Base64）", "Single-file Markdown (Base64)" },
            { "另存标注副本", "Keep original and copy" },
            { "用标注图覆盖保存", "Save annotated image" },
            { "无法应用标注。", "Could not apply the annotation." },
            { "截图备注", "Screenshot remark" },
            { "截图备注（可留空）", "Screenshot remark (optional)" },
            { "无法保存截图。", "Could not save the screenshot." },
            { "无法截图。", "Could not capture the screen." },
            { "回收站", "Trash" },
            { "恢复", "Restore" },
            { "彻底删除", "Delete permanently" },
            { "已移到回收站，可撤销", "Moved to Trash. You can undo this." },
            { "截图已恢复", "Screenshot restored" },
            { "无法移到回收站。", "Could not move the screenshot to Trash." },
            { "无法恢复截图。", "Could not restore the screenshot." },
            { "无法彻底删除截图。", "Could not permanently delete the screenshot." },
            { "彻底删除这张截图和备注？此操作无法撤销。", "Permanently delete this screenshot and its remark? This cannot be undone." },
            { "导出当前项目", "Export current project" },
            { "导出 ▾", "Export ▾" },
            { "当前项目没有可导出的截图", "This project has no screenshots to export." },
            { "请选择与截图文件不同的导出位置。", "Choose a destination that is different from any source image or remark." },
            { "请选择随手夹资料库以外的保存位置。", "Choose a location outside the PocketNotes library." },
            { "无法确认保存位置。", "The save location could not be verified." },
            { "已取消创建私密夹。可重新确认恢复码，或关闭此窗口。", "Vault setup was canceled. Confirm the recovery code again or close this window." },
            { "无法导出项目。", "Could not export the project." },
            { "请在 Windows 功能里启用 Microsoft Print to PDF。", "Enable Microsoft Print to PDF in Windows Features." },
            { "PDF 打印机没有生成文件。", "The PDF printer did not create a file." },
            { "区域录屏", "Record region" },
            { "录屏", "Record screen" },
            { "随手录", "PocketRecorder" },
            { "确认录制区域", "Use this recording area" },
            { "录制区域", "Recording area" },
            { "录制格式", "Recording format" },
            { "自定义区域", "Custom area" },
            { "选择区域…", "Select area…" },
            { "帧率", "Frame rate" },
            { "画质", "Quality" },
            { "较小文件", "Smaller file" },
            { "标准画质", "Standard" },
            { "高清", "High" },
            { "超清", "Highest" },
            { "倒计时", "Countdown" },
            { "无倒计时", "No countdown" },
            { "录制鼠标指针", "Record mouse pointer" },
            { "MP4 无声音 · F9 停止 · F10 暂停或继续", "MP4 without audio · F9 to stop · F10 to pause or resume" },
            { "录成 GIF", "Record GIF" },
            { "录成 MP4", "Record MP4" },
            { "GIF 每秒 8 帧，最长 45 秒。下一步设置字幕和指针。Ctrl+Shift+F10 停止。", "GIF: 8 fps, up to 45 seconds. Set caption and pointer next. Press Ctrl+Shift+F10 to stop." },
            { "显示器布局已改变，请重新选择录制区域。", "The display layout changed. Select the recording area again." },
            { "暂停录制", "Pause recording" },
            { "继续录制", "Resume recording" },
            { "录制已暂停", "Recording paused" },
            { "正在录制…", "Recording…" },
            { "录制控制也可在任务栏通知区域打开。", "Recording controls are also available in the notification area." },
            { "无法开始录制。", "Could not start recording." },
            { "选择录屏保存位置", "Choose where to save the recording" },
            { "这个文件名已被占用，请换一个。", "That name is already in use. Choose another one." },
            { "录制未能完成。", "Recording could not be completed." },
            { "已保留录制中断时写入的文件。", "The file written before the recording stopped was retained." },
            { "打开所在文件夹吗？", "Open the containing folder?" },
            { "打开所在文件夹", "Open containing folder" },
            { "录屏恢复", "Recording recovery" },
            { "有未处理的录屏恢复记录。可从菜单打开「录屏恢复」。", "Recording recovery entries are available from the Recording recovery menu." },
            { "录屏文件", "Recording file" },
            { "没有录屏恢复记录。", "No recording recovery entries." },
            { "中途退出留下的 MP4 可能不完整。可打开所在文件夹查看。清除记录会保留文件。", "An MP4 left by an interrupted recording may be incomplete. Open its folder to check it. Clearing the entry keeps the file." },
            { "清除记录", "Clear entry" },
            { "目前无法打开这个文件夹。", "This folder is currently unavailable." },
            { "这个录屏文件已被移动、删除或尚未生成。", "This recording was moved, deleted, or never created." },
            { "无法清除录屏恢复记录。", "Could not clear the recovery entry." },
            { "无法打开文件夹。", "Could not open the folder." },
            { "GIF 最长 45 秒，每秒 8 帧。", "Record up to 45 seconds at 8 fps as a GIF." },
            { "突出显示鼠标位置", "Highlight pointer position" },
            { "录屏字幕（可留空）", "Recording caption (optional)" },
            { "录屏时按 Ctrl+Shift+F10 停止并保存。", "Press Ctrl+Shift+F10 to stop and save." },
            { "录制时可单击通知区域的 GIF 图标，或按 Ctrl+Shift+F10 停止并保存。", "Click the GIF icon in the notification area or press Ctrl+Shift+F10 to stop and save." },
            { "GIF · 点击停止并保存", "GIF · Click to stop and save" },
            { "快速上手", "Quick start" },
            { "选好区域后，点「✓」复制到剪贴板，点「存入随手夹」归档。", "Select an area, then click ✓ to copy it, or choose Add to PocketNotes to archive it." },
            { "可以搜文件名、备注和图片里的文字。", "Search file names, notes and text inside images." },
            { "开启鼠标穿透后，可以从「截图工具」或系统托盘恢复鼠标操作和关闭贴图。", "In Capture Tools or the system tray, you can restore mouse control and close click-through pinned images." },
            { "普通备份包含图片和备注。私密夹需要单独备份。", "A standard backup includes images and notes. Back up the private vault separately." },
            { "开始录屏", "Start recording" },
            { "停止并保存", "Stop and save" },
            { "正在生成录屏文件…", "Encoding recording…" },
            { "无法生成录屏文件。", "Could not create the recording." },
            { "录制达到容量上限，正在生成已录制的片段…", "Recording size limit reached. Encoding the captured clip…" },
            { "录制达到容量上限。已保存自动停止前的片段。", "Recording size limit reached. The clip up to the automatic stop was saved." },
            { "录制达到容量上限，已自动停止。", "Recording stopped automatically at the size limit." },
            { "取消生成", "Cancel encoding" },
            { "要取消生成并放弃这段录屏吗？", "Cancel encoding and discard this recording?" },
            { "正在取消生成…", "Canceling encoding…" },
            { "正在保存录屏文件…", "Saving recording…" },
            { "请选择恢复文件以外的保存位置。", "Choose a destination other than the recovery file." },
            { "无法保存到所选位置。", "Could not save to the selected location." },
            { "已保留可播放的录屏文件。恢复位置：", "The playable recording was kept at:" },
            { "可在「截图工具 → 录屏恢复」中找回这段录屏。", "You can retrieve this recording from Capture Tools → Recording recovery." },
            { "要换个位置保存吗？", "Save to a different location?" },
            { "选择新的录屏保存位置", "Choose another location for the recording" },
            { "文件已存在。覆盖吗？", "The file already exists. Replace it?" },
            { "录屏已保存", "Recording saved" },
            { "识别二维码", "Read QR code" },
            { "正在本机识别二维码…", "Reading the QR code locally…" },
            { "识别完成，可复制内容。", "QR content is ready to copy." },
            { "没有读到二维码。请缩小选区并保留二维码四周的边缘。", "No QR code found. Crop closer while keeping the margin around the code." },
            { "无法识别二维码。", "Could not read the QR code." },
            { "按日期筛选", "Filter by date" },
            { "所有日期", "All dates" },
            { "预览 Markdown 备注", "Preview Markdown remark" },
            { "关联截图不可用", "Linked screenshot unavailable" },
            { "仅复制", "Copy only" },
            { "保存到当前项目", "Save to current project" },
            { "保存并导出 ZIP", "Save and export ZIP" },
            { "保存并生成 Markdown", "Save and generate Markdown" },
            { "保存并运行脚本…", "Save and run a script…" },
            { "来源", "Source" },
            { "到末尾继续添加", "Add more at the end" },
            { "无法读取图片。", "Could not read the image." },
            { "停止", "Stop" },
            { "快捷键不可用", "Hotkeys unavailable" },
        };
        private sealed class TextKey
        {
            internal string Original, Last;
        }

        private static readonly Dictionary<string, string[]> Additional = ReadAdditional();
        private static readonly Dictionary<string, Dictionary<string, string>> Reverse = BuildReverse();
        private static readonly ConditionalWeakTable<object, TextKey> captions = new ConditionalWeakTable<object, TextKey>();
        private static readonly ConditionalWeakTable<object, TextKey> descriptions = new ConditionalWeakTable<object, TextKey>();

        private static Dictionary<string, string[]> ReadAdditional()
        {
            var entries = new Dictionary<string, string[]>(StringComparer.Ordinal);
            using (var stream = typeof(Ui).Assembly.GetManifestResourceStream("PocketNotes.Localization.tsv"))
            {
                if (stream == null) return entries;
                using (var reader = new StreamReader(stream))
                    for (string line = reader.ReadLine(); line != null; line = reader.ReadLine())
                    {
                        var fields = line.Split('\t');
                        if (fields.Length != 4) continue;
                        entries[Regex.Unescape(fields[0])] = fields.Skip(1).Select(Regex.Unescape).ToArray();
                    }
            }
            return entries;
        }

        private static Dictionary<string, Dictionary<string, string>> BuildReverse()
        {
            var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (string id in LanguageIds.Skip(1))
            {
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var entry in Translations)
                {
                    string label = ForLanguage(id, entry.Key, entry.Value);
                    if (!map.ContainsKey(label)) map.Add(label, entry.Key);
                }
                if (id != "en")
                    foreach (var entry in Additional)
                    {
                        if (Translations.ContainsKey(entry.Key)) continue;
                        string label = ForLanguage(id, entry.Key, "");
                        if (label.Length != 0 && !map.ContainsKey(label)) map.Add(label, entry.Key);
                    }
                result.Add(id, map);
            }
            return result;
        }

        private static string ForLanguage(string id, string key, string english)
        {
            if (id == "zh") return key;
            string[] choices;
            int index = Array.IndexOf(LanguageIds, id) - 2;
            return index >= 0 && Additional.TryGetValue(key, out choices) && choices[index].Length != 0 ? choices[index] : english;
        }

        private static string FindKey(string text)
        {
            if (Translations.ContainsKey(text) || Additional.ContainsKey(text)) return text;
            string key;
            Dictionary<string, string> map;
            if (Reverse.TryGetValue(previousLanguage, out map) && map.TryGetValue(text, out key)) return key;
            if (Reverse.TryGetValue(language, out map) && map.TryGetValue(text, out key)) return key;
            return Reverse["en"].TryGetValue(text, out key) ? key : text;
        }

        public static string T(string text)
        {
            if (text == null) return null;
            return TranslateKey(FindKey(text), text);
        }

        private static string TranslateKey(string key, string original)
        {
            string english;
            if (Translations.TryGetValue(key, out english)) return ForLanguage(language, key, english);
            return Additional.ContainsKey(key) ? ForLanguage(language, key, key) : original;
        }

        public static string Format(string chinese, string english, params object[] values)
        {
            return String.Format(ForLanguage(language, chinese, english), values);
        }

        private static string RefreshLabel(object owner, string text, ConditionalWeakTable<object, TextKey> cache)
        {
            var label = cache.GetValue(owner, key => new TextKey());
            if (label.Last != text || label.Original == null) label.Original = FindKey(text);
            label.Last = TranslateKey(label.Original, text);
            return label.Last;
        }

        public static void Refresh(Control root, Control fixedCaption = null)
        {
            if (root != fixedCaption)
            {
                if (root is Label || root is Button || root is Form) root.Text = RefreshLabel(root, root.Text, captions);
                if (root.AccessibleName != null) root.AccessibleName = RefreshLabel(root, root.AccessibleName, descriptions);
            }
            foreach (Control child in root.Controls) Refresh(child, fixedCaption);
        }

        public static void Refresh(ToolStrip menu)
        {
            foreach (ToolStripItem item in menu.Items)
            {
                item.Text = RefreshLabel(item, item.Text, captions);
                var parent = item as ToolStripDropDownItem;
                if (parent != null && parent.HasDropDownItems) Refresh(parent.DropDown);
            }
        }
    }
}
