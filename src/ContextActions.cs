using System;
using System.Drawing;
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

        // Use the same selection for the caption, the operation and any modal confirmation.
        internal void SelectionMenu(Pane pane, Point point)
        {
            var tab = pane.Tab;
            var origin = tab.Path;
            var items = pane.RecycleSelection();
            if (items.Length == 0) return;
            var paths = items.Select(r => r.Path).ToArray();
            var menu = CreatePopupMenu(true);
            bool single = items.Length == 1;
            bool folders = items.All(r => r.Folder);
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
            if (folders)
                PopupAction(menu, single ? "別タブで開く" : items.Length + " 個を別タブで開く",
                            guarded(OpenSelectedFolders), "Ctrl+Enter").Enabled = items.Length <= 32;
            if (menu.Items.Count > 0 && !(menu.Items[menu.Items.Count - 1] is ToolStripSeparator))
                menu.Items.Add(new ToolStripSeparator());
            PopupAction(menu, "コピー", guarded(() => Copy(false)), "Ctrl+C");
            PopupAction(menu, "切り取り", guarded(() => Copy(true)), "Ctrl+X");
            if (folders && single && CanPasteFiles())
                PopupAction(menu, "この中に貼り付け", guarded(() => PasteInto(paths[0])));
            if (single) PopupAction(menu, "名前の変更", guarded(RenameSelection), "F2");
            PopupAction(menu, "ごみ箱へ…", guarded(Delete), "Delete");
            menu.Items.Add(new ToolStripSeparator());
            PopupAction(menu, "プロパティ", guarded(() => Shell(pane, paths, point, true)), "Alt+Enter");
            var more = new ToolStripMenuItem("その他");
            menu.Items.Add(more);
            if (folders && single) AddCommand(more, "開く", guarded(pane.OpenSelection), "Enter");
            AddCommand(more, "パスをコピー", guarded(CopyPaths), "Ctrl+Shift+C");
            AddCommand(more, "Windows のメニュー…", guarded(() => Shell(pane, paths, point)))
                .ToolTipText = "送る、プログラムから開く、圧縮など。Shift＋右クリックでも開けます";
            menu.Show(point);
        }

        public void BackgroundMenu(Pane pane, Point at)
        {
            var menu = CreatePopupMenu(true);
            var folder = pane.Tab.Path;
            PopupAction(menu, "新しいフォルダー", NewFolder, "Ctrl+Shift+N");
            if (CanPasteFiles()) PopupAction(menu, "貼り付け", Paste, "Ctrl+V");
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
