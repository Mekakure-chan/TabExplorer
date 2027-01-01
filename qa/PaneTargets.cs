using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        static ContextMenuStrip VisiblePopup(MainWindow owner)
        {
            ContextMenuStrip found = null;
            EnumThreadWindows(GetWindowThreadProcessId(owner.Handle, IntPtr.Zero), (handle, unused) => {
                var menu = Control.FromHandle(handle) as ContextMenuStrip;
                if (menu == null || !menu.Visible) return true;
                found = menu;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        static async Task CheckPaneLabelClick(MainWindow window)
        {
            var pane = window.Panes[0];
            pane.FocusFiles();
            var original = pane.Tab;
            var bar = window.Controls.OfType<ToolStrip>().Single();
            Assert(!bar.Items.OfType<ToolStripLabel>().Any(item => item.Text.StartsWith("枠 ")),
                "toolbar no longer duplicates the pane number");
            var divider = bar.Items.OfType<ToolStripSeparator>().First();
            var caption = pane.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>()
                .Single(button => button.Tag == original);
            var footer = window.Controls.OfType<Label>().Single();
            await Until(() => footer.Text.StartsWith("枠 1"), 8000, "pane number shown in footer");
            foreach (bool atFooter in new[] { false, true })
            foreach (bool fromTab in new[] { true, false })
            {
                if (fromTab)
                {
                    PostMessage(caption.Handle, 0x204, (IntPtr)2, (IntPtr)0x50005);
                    PostMessage(caption.Handle, 0x205, IntPtr.Zero, (IntPtr)0x50005);
                }
                else
                {
                    pane.List.SelectedIndices.Clear();
                    pane.ContextAt(pane.List.PointToScreen(new Point(20, 40)));
                }
                await Until(() => VisiblePopup(window) != null, 3000, "context menu opened");
                var popup = VisiblePopup(window);
                var target = atFooter ? footer.Handle : bar.Handle;
                var bounds = divider.Bounds;
                int x = atFooter ? 12 : bounds.Left + bounds.Width / 2;
                int y = atFooter ? footer.ClientSize.Height / 2 : bounds.Top + bounds.Height / 2;
                var point = (IntPtr)((y << 16) | x);
                // For the original failure, surface exceptions in the menu filter inside this test.
                var down = Message.Create(target, 0x201, (IntPtr)1, point);
                if (atFooter || !fromTab || !Application.FilterMessage(ref down))
                    PostMessage(target, down.Msg, down.WParam, down.LParam);
                PostMessage(target, 0x202, IntPtr.Zero, point);
                await Until(() => !popup.Visible && popup.IsDisposed, 3000, "toolbar or footer click dismissed and released popup");
                Assert(window.Visible && pane.Tab == original && window.Active == pane,
                       (atFooter ? "footer" : "toolbar") + " dismisses " +
                       (fromTab ? "tab" : "background") + " menu and preserves active tab");
            }
        }

        static async Task CheckInactivePaneClick(MainWindow window)
        {
            var source = window.Panes[0];
            var target = window.Panes[1];
            foreach (var surface in new Control[] { target.List,
                         target.Controls.OfType<FlowLayoutPanel>().Single(), target })
            {
                source.FocusFiles();
                int sourceCount = source.State.Tabs.Count;
                var original = target.Tab;
                var point = (IntPtr)((1 << 16) | (surface.ClientSize.Width - 2));
                PostMessage(surface.Handle, 0x201, (IntPtr)1, point);
                PostMessage(surface.Handle, 0x202, IntPtr.Zero, point);
                await Until(() => window.Active == target && target.List.Focused, 3000,
                            "inactive pane click gives its list keyboard focus: " + surface.GetType().Name);
                Command(window, Keys.Control | Keys.T);
                Assert(target.Tab != original && target.Tab.Path == original.Path &&
                       source.State.Tabs.Count == sourceCount, "new tab opens in the clicked pane");
                target.CloseTab(target.Tab);
                target.SelectTab(original);
            }
            source.FocusFiles();
        }

        static async Task ClickPopupCommand(MainWindow window, string command)
        {
            await Until(() => VisiblePopup(window) != null, 3000, "open menu for " + command);
            var menu = VisiblePopup(window);
            var item = menu.Items.Cast<ToolStripItem>().Single(i => i.Text == command);
            var box = item.Bounds;
            var point = (IntPtr)(((box.Top + box.Height / 2) << 16) | (box.Left + box.Width / 2));
            PostMessage(menu.Handle, 0x201, (IntPtr)1, point);
            PostMessage(menu.Handle, 0x202, IntPtr.Zero, point);
            await Until(() => menu.IsDisposed, 3000, "dismiss menu after " + command);
        }

        static async Task CheckPopupCommands(MainWindow window)
        {
            var pane = window.Panes[1];
            var initial = pane.Tab;
            var a = Directory.CreateDirectory(Path.Combine(root, "menu-a")).FullName;
            var b = Directory.CreateDirectory(Path.Combine(root, "menu-b")).FullName;
            var c = Directory.CreateDirectory(Path.Combine(root, "menu-c")).FullName;
            pane.AddTab(a, false);
            var source = pane.Tab;
            pane.Navigate(b);
            pane.Navigate(c);
            pane.History(false);
            pane.SelectTab(initial);
            window.Panes[0].FocusFiles();
            Action<FolderTab> rightClick = tab => {
                var caption = pane.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().Single(i => i.Tag == tab);
                PostMessage(caption.Handle, 0x204, (IntPtr)2, (IntPtr)0x50005);
                PostMessage(caption.Handle, 0x205, IntPtr.Zero, (IntPtr)0x50005);
            };
            rightClick(source);
            await ClickPopupCommand(window, "ピン留め");
            Assert(source.Pinned && pane.Tab == initial && window.Active == pane, "pin targets right-clicked background tab in another pane");
            source.TabColor = 6;
            source.Alias = "整理用";
            pane.RenderTabs();
            rightClick(source);
            await ClickPopupCommand(window, "タブを複製");
            var copy = pane.Tab;
            Assert(copy != source && copy.Path == b && !copy.Pinned &&
                pane.State.Index == pane.State.Tabs.IndexOf(source) + 1, "duplicate opens beside right-clicked tab");
            Assert(copy.Title == "整理用" && copy.TabColor == 6 && copy.FolderName == Path.GetFileName(b),
                "duplicate inherits tab appearance independently of pinning");
            copy.Alias = "確認用";
            copy.TabColor = 3;
            pane.RenderTabs();
            Assert(source.Title == "整理用" && source.TabColor == 6 && copy.NewWithView(copy.Path).TabColor == 0 &&
                copy.NewWithView(copy.Path).Alias == "", "duplicate changes do not affect original or plain new tabs");
            pane.List.SelectedIndices.Clear();
            pane.ContextAt(pane.List.PointToScreen(new Point(25, 40)));
            await ClickPopupCommand(window, "画像サムネイル");
            Assert(copy.Pictures && !source.Pictures, "background view command changes duplicate only");
            pane.History(true);
            Assert(copy.Path == c, "duplicate can go forward to previously visited folder");
            pane.History(false);
            pane.History(false);
            Assert(copy.Path == a && source.Path == b && source.Back.Count == 1 && source.Forward.Count == 1,
                "duplicate can go back without changing original history");
            rightClick(copy);
            await ClickPopupCommand(window, "タブを閉じる");
            Assert(pane.State.Tabs.Contains(source) && source.Pinned && !pane.State.Tabs.Contains(copy),
                "close command removes only the duplicate");
            rightClick(source);
            await Until(() => VisiblePopup(window) != null, 3000, "pinned background tab menu");
            var pinnedMenu = VisiblePopup(window).Items.OfType<ToolStripMenuItem>().ToArray();
            Assert(!pinnedMenu.Any(i=>i.Text=="タブを閉じる") && pinnedMenu.Any(i=>i.Text=="閉じたタブを戻す"),
                "pinned context retains history without offering close");
            await ClickPopupCommand(window, "ピン留めを解除");
            pane.CloseTab(source);
            pane.SelectTab(initial);
            window.Panes[0].FocusFiles();
        }

        static async Task CheckPaneTargets(MainWindow w)
        {
            var source = w.Panes[2];
            var target = w.Panes[3];
            var sourceTab = source.Tab;
            var targetTab = target.Tab;
            string a = Directory.CreateDirectory(Path.Combine(root, "focus-source")).FullName;
            string b = Directory.CreateDirectory(Path.Combine(root, "focus-target")).FullName;
            string item = Path.Combine(a, "source.txt");
            File.WriteAllText(item, "source");
            File.WriteAllText(Path.Combine(a, "other.txt"), "other");
            File.WriteAllText(Path.Combine(b, "target.txt"), "target");
            source.AddTab(a, false);
            target.AddTab(b, false);
            target.SetThumbnailSize(1);
            await Until(() => source.List.VirtualListSize == 2 && target.List.VirtualListSize == 1, 5000, "pane target fixture");
            var failures = new List<string>();
            Action<bool,string> check = (ok, label) => {
                if (ok) Assert(true, label);
                else { failures.Add(label); Console.WriteLine("FAIL " + label); }
            };
            var address = w.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripControlHost>()
                .Select(h => h.Control).OfType<TextBox>().Single(t => t.AccessibleName.Contains("アドレス"));
            w.Activate();
            source.List.Focus();
            PostMessage(target.List.Handle, 0x020A, (IntPtr)((120 << 16) | 8), IntPtr.Zero);
            await Until(() => target.Tab.ThumbnailSize == 2, 4000, "zoom second pane by wheel");
            Command(w, Keys.Control | Keys.A);
            check(source.List.Focused && w.Active == source && address.Text == a &&
                source.Selection().Length == 2 && target.Selection().Length == 0,
                "zoom in another pane leaves keyboard selection and address on source");

            source.List.Focus();
            var button = source.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().Single(bt => bt.Tag == source.Tab);
            button.Focus();
            button.PerformClick();
            check(source.List.Focused && w.Active == source, "click current tab returns focus to its file list");

            source.List.Focus();
            w.ActivatePane(source);
            var point = target.List.PointToScreen(new Point(3, target.List.ClientSize.Height - 5));
            var invalid = new DragEventArgs(new DataObject(DataFormats.FileDrop, new[]{b}), 4,
                point.X, point.Y, DragDropEffects.Move, DragDropEffects.None);
            typeof(Control).GetMethod("OnDragDrop", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(target.List, new object[]{invalid});
            check(invalid.Effect == DragDropEffects.None && w.Active == source && source.List.Focused &&
                address.Text == a, "rejected folder drop leaves keyboard target unchanged");

            var summary = w.Controls.OfType<Label>().Single();
            var hoverData = new DataObject(DataFormats.FileDrop, new[]{item});
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var right = new DragEventArgs(hoverData, 2, point.X, point.Y,
                DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link, DragDropEffects.None);
            typeof(Control).GetMethod("OnDragEnter", flags).Invoke(target.List, new object[]{right});
            check(summary.Text.StartsWith("ドロップして操作を選択") && w.Active == source && File.Exists(item),
                "right drag preview promises a choice without transferring");
            typeof(Control).GetMethod("OnDragLeave", flags).Invoke(target.List, new object[]{EventArgs.Empty});
            foreach (int keyState in new[]{0, 8})
            {
                var hover = new DragEventArgs(hoverData, keyState, point.X, point.Y,
                    DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.None);
                typeof(Control).GetMethod("OnDragOver", flags).Invoke(target.List, new object[]{hover});
                check(summary.Text.StartsWith(keyState == 0 ? "移動先" : "コピー先") &&
                    summary.Text.EndsWith(b) && target.BackColor == ExplorerColors.DropEdge &&
                    w.Active == source && address.Text == a, "drop preview follows effect while source stays active");
            }
            // A final Windows DragOver may still report the left button
            // after it has been released, immediately before Drop.
            var late = new DragEventArgs(hoverData, 1, point.X, point.Y,
                DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.Copy);
            typeof(Control).GetMethod("OnDragOver", flags).Invoke(target.List, new object[]{late});
            check(late.Effect == DragDropEffects.Copy && summary.Text.StartsWith("コピー先"),
                "late DragOver after mouse release keeps Ctrl copy preview");
            typeof(Control).GetMethod("OnDragLeave", flags).Invoke(target.List, new object[]{EventArgs.Empty});
            check(target.BackColor == ExplorerColors.Line && summary.BackColor == ExplorerColors.Surface,
                "leaving drop target restores pane and shared status");
            DropFiles(target, new[]{item}, 8);
            check(target.List.Focused, "accepted list drop gives destination keyboard focus");
            string copy = Path.Combine(b, "source.txt");
            await Until(() => File.Exists(copy) && target.List.VirtualListSize == 2, 7000, "drop copied into other pane");
            // The shell may still own foreground when the file first appears.
            // Check the logical target then, and require actual focus again on return.
            check(w.ActiveControl == target.List, "accepted list drop retains its keyboard target during shell transfer");
            await Until(() => !w.IsTransferring && target.Selection().SequenceEqual(new[]{copy}) &&
                target.List.Focused, 5000, "drop selects actual destination file with keyboard focus");
            check(target.List.Focused, "accepted list drop keeps destination keyboard focus");
            check(w.Active == target && address.Text == b, "accepted list drop activates destination and its address");
            check(File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(item)),
                "accepted list drop copies correct bytes");

            check(target.Selection().SequenceEqual(new[]{copy}), "drop selects the new file in the destination pane");
            target.List.Focus();
            w.LayoutMode(2);
            check(w.Active == w.Panes[1] && w.Panes[1].List.Focused &&
                address.Text == w.Panes[1].Tab.Path, "hidden focused pane hands keyboard to visible active list");
            w.LayoutMode(4);
            source.CloseTab(source.Tab);
            target.CloseTab(target.Tab);
            source.SelectTab(sourceTab);
            target.SelectTab(targetTab);
            w.Panes[0].List.Focus();
            if (failures.Count > 0) throw new Exception(String.Join(" / ", failures));
        }
    }
}
