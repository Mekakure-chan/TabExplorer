using System;
using System.Drawing;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        static ToolStripMenuItem PopupAction(ContextMenuStrip menu, string title, Action command, string keys = null)
        {
            var item = new ToolStripMenuItem(title, null, (s,e) => command()) { ShortcutKeyDisplayString = keys };
            menu.Items.Add(item);
            return item;
        }
        // A tab alias can hide the entire location. Compare only the four visible tabs.
        internal string ContextDestination(int index)
        {
            var tab = Panes[index].Tab;
            string name = Entry.FitName(tab.Title, Font, LogicalToDeviceUnits(185));
            var same = Panes.Where(p => p.Live && String.Equals(p.Tab.Title, tab.Title,
                StringComparison.OrdinalIgnoreCase)).Select(p => p.Tab.Path).ToArray();
            if (same.Length > 1)
            {
                var entry = FavoriteEntry.Describe(same).First(e => e.Location == tab.Path);
                string hint = entry.Branch;
                if (!String.Equals(entry.Name, tab.Title, StringComparison.OrdinalIgnoreCase))
                    hint = String.IsNullOrEmpty(hint) ? entry.Name : hint + "  ›  " + entry.Name;
                if (!String.IsNullOrEmpty(hint))
                    name += "　｜　" + Entry.FitName(hint, Font, LogicalToDeviceUnits(200));
            }
            return MenuText(PanePosition(index) + "　" + name);
        }

        // Extensions only: never open archives or load a shell extension on the UI thread.
        static readonly HashSet<string> archives = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".zip", ".zipx", ".rar", ".7z", ".lzh", ".lha", ".cab", ".tar", ".gz", ".tgz",
            ".bz2", ".tbz", ".tbz2", ".xz", ".txz", ".zst", ".tzst", ".lz", ".lzma", ".arj"
        };
        internal static bool IsArchivePath(string path)
        {
            var ext = Path.GetExtension(path);
            if (archives.Contains(ext)) return true;
            return ext == ".001" && archives.Contains(Path.GetExtension(Path.GetFileNameWithoutExtension(path)));
        }
        internal static bool ArchiveSelection(Entry[] items)
        {
            return items.Length > 0 && items.All(item => !item.Folder && IsArchivePath(item.Path));
        }

        // Use the same selection for the caption, the operation and any modal confirmation.
        internal void SelectionMenu(Pane pane, Point point, bool preferShell = true)
        {
            var tab = pane.Tab;
            var origin = tab.Path;
            var items = pane.RecycleSelection();
            if (items.Length == 0) return;
            var paths = items.Select(r => r.Path).ToArray();
            bool single = items.Length == 1;
            int folderCount = items.Count(r => r.Folder);
            bool folders = folderCount == items.Length;
            bool images = items.All(r => r.Image);
            Func<Action,Action> guarded = command => () => {
                if (closing || IsDisposed) return;
                if (pane != Active || pane.Tab != tab || tab.Path != origin || !pane.StillSelected(items))
                {
                    TabHint("一覧が変わりました。対象を確認して選び直してください");
                    return;
                }
                command();
            };
            if (preferShell && ArchiveSelection(items))
            {
                Shell(pane, paths, point, archiveMenu: guarded(() => SelectionMenu(pane, point, false)),
                      archiveDelete: guarded(Delete),
                      archivePaste: CanPasteFiles() ? MenuPaste(pane, tab, origin) : null);
                return;
            }
            var menu = CreatePopupMenu(true);
            if (single && !folders) PopupAction(menu, "開く", guarded(pane.OpenSelection), "Enter");
            if (images)
                PopupAction(menu, single ? "プレビュー" : items.Length + " 枚を見比べる",
                            guarded(() => pane.PreviewSelection(!single)), single ? "Space" : "Ctrl+Shift+P");
            if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
            if (Panes.Any(p => p.Live && p != pane))
            {
                foreach (bool copy in new[]{false, true})
                {
                    var group = new ToolStripMenuItem(copy ? "別の枠へコピー" : "別の枠へ移動");
                    menu.Items.Add(group);
                    for (int i = 0; i < Panes.Length; i++)
                    {
                        var target = Panes[i];
                        if (target == pane || !target.Live) continue;
                        var destination = target.Tab.Path;
                        var option = AddCommand(group, ContextDestination(i), guarded(() => {
                            BeginInvoke((Action)(() => {
                                if (!closing && !IsDisposed && pane.StillSelected(items))
                                    ConfirmTransfer(pane, tab, paths, destination, target, !copy);
                            }));
                        }), copy ? "Ctrl+Alt+" + (i+1) : null);
                        option.Enabled = !IsTransferring && CanCopyToPane(pane, target, paths);
                        option.ToolTipText = destination;
                    }
                    group.Enabled = group.DropDownItems.Cast<ToolStripItem>().Any(i => i.Enabled);
                }
            }
            if (single && folders) PopupAction(menu, "開く", guarded(pane.OpenSelection), "Enter");
            if (folderCount > 0)
                PopupAction(menu, FolderOpenLabel(folderCount, items.Length),
                            guarded(OpenSelectedFolders), "Ctrl+Enter").Enabled = folderCount <= 32;
            if (menu.Items.Count > 0 && !(menu.Items[menu.Items.Count - 1] is ToolStripSeparator))
                menu.Items.Add(new ToolStripSeparator());
            PopupAction(menu, "コピー", guarded(() => Copy(false)), "Ctrl+C");
            PopupAction(menu, "切り取り", guarded(() => Copy(true)), "Ctrl+X");
            if (CanPasteFiles())
            {
                bool moving = cutPaths != null && cutSequence == Actions.GetClipboardSequenceNumber();
                string action = moving ? cutPaths.Count.ToString("N0") + "件を" : "";
                string verb = moving ? "に移動" : "に貼り付け";
                PopupAction(menu, action + "このタブ" + verb, MenuPaste(pane, tab, origin), "Ctrl+V")
                    .ToolTipText = origin;
                AddMemoryMove(menu, pane, tab);
                if (folders && single)
                {
                    string name = Entry.FitName(items[0].Name, Font, LogicalToDeviceUnits(165));
                    PopupAction(menu, action + "「" + MenuText(name) + "」" + verb,
                        guarded(MenuPaste(pane, tab, paths[0]))).ToolTipText = paths[0];
                }
            }
            if (single) PopupAction(menu, "名前の変更", guarded(RenameSelection), "F2");
            PopupAction(menu, RecycleReview.Required(items) ? "ごみ箱へ…" : "ごみ箱へ", guarded(Delete), "Delete");
            menu.Items.Add(new ToolStripSeparator());
            PopupAction(menu, "プロパティ", guarded(() => Shell(pane, paths, point, true)), "Alt+Enter");
            PopupAction(menu, "Windows のメニュー…", guarded(() => Shell(pane, paths, point)))
                .ToolTipText = "圧縮・解凍、送る、プログラムから開くなど。Shift＋右クリックでも開けます";
            PopupAction(menu, "パスをコピー", guarded(CopyPaths), "Ctrl+Shift+C");
            menu.Show(point);
        }

        static string FolderOpenLabel(int count, int total)
        {
            if (count > 32) return "別タブで開く（32個まで）";
            if (count > 0 && count != total) return "フォルダー " + count + " 個だけを別タブで開く";
            return count > 1 ? count + " 個を別タブで開く" : "別タブで開く";
        }

        // Capture identity only. Opening a menu must not retrieve delayed shell data.
        // A tab context menu explicitly targets the clicked tab, even in the background.
        Action MenuPaste(Pane pane, FolderTab tab, string destination, bool tabMenu = false, bool memoryMove = false)
        {
            string origin = tab.Path;
            uint sequence = Actions.GetClipboardSequenceNumber();
            return () => {
                if (closing || IsDisposed) return;
                if (!pane.Live || !pane.State.Tabs.Contains(tab) || tab.Path != origin ||
                    (!tabMenu && (Active != pane || pane.Tab != tab)) ||
                    sequence != Actions.GetClipboardSequenceNumber() || !CanPasteFiles())
                {
                    PasteChanged();
                    return;
                }
                if (!tabMenu || !WorkspaceBusy()) PasteInto(destination, sequence, memoryMove);
            };
        }

        // Only our own cut has a known origin without reading delayed clipboard data.
        void AddMemoryMove(ContextMenuStrip menu, Pane pane, FolderTab tab, bool tabMenu=false)
        {
            if (cutPaths == null || cutSequence != Actions.GetClipboardSequenceNumber() ||
                !Actions.DifferentDrive(cutPaths.First(), tab.Path)) return;
            var item = PopupAction(menu, "メモリを使ってこのタブに移動",
                MenuPaste(pane, tab, tab.Path, tabMenu, true));
            item.Enabled = !IsTransferring;
            item.ToolTipText = tab.Path + "\r\n今回だけ読み書きをまとめます。対象外なら移動を開始しません。";
        }

        void PasteChanged()
        {
            TabHint("貼り付け先かコピー内容が変わりました。選び直してください");
        }

        internal void AddTabPaste(ContextMenuStrip menu, Pane pane, FolderTab tab)
        {
            if (!CanPasteFiles()) return;
            menu.Items.Add(new ToolStripSeparator());
            var paste = PopupAction(menu, PasteLabel("このタブに貼り付け"), MenuPaste(pane, tab, tab.Path, true));
            paste.Enabled = !IsTransferring;
            paste.ToolTipText = tab.Path;
            AddMemoryMove(menu, pane, tab, true);
        }

        public void BackgroundMenu(Pane pane, Point at)
        {
            var menu = CreatePopupMenu(true);
            var folder = pane.Tab.Path;
            PopupAction(menu, "新しいフォルダー", NewFolder, "Ctrl+Shift+N");
            if (CanPasteFiles())
            {
                PopupAction(menu, PasteLabel("貼り付け"), MenuPaste(pane, pane.Tab, folder), "Ctrl+V");
                AddMemoryMove(menu, pane, pane.Tab);
            }
            menu.Items.Add(new ToolStripSeparator());
            PopupAction(menu, pane.Tab.Pictures ? "詳細一覧" : "画像サムネイル",
                () => pane.SetView(!pane.Tab.Pictures), pane.Tab.Pictures ? "Ctrl+Shift+4" : null);
            var sort = new ToolStripMenuItem("並べ替え");
            AddOrders(sort, pane);
            menu.Items.Add(sort);
            PopupAction(menu, "更新", () => pane.RefreshFolder(), "F5");
            menu.Items.Add(new ToolStripSeparator());
            PopupAction(menu, "パスをコピー", () => CopyText(folder), "Ctrl+Shift+C");
            PopupAction(menu, "プロパティ", () => Shell(pane, new[] { folder }, at, true), "Alt+Enter");
            menu.Show(at);
        }
    }
}
