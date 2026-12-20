using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        static async Task CheckTabFilters(MainWindow w)
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "filter-tabs")).FullName;
            foreach (string name in new[] { "春.txt", "夏.txt", "春.zip" })
                File.WriteAllText(Path.Combine(dir, name), "test");
            var pane = w.Panes[2];
            var original = pane.Tab;
            var editor = w.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripControlHost>()
                .Select(h => h.Control).OfType<TextBox>().Single(b => b.AccessibleName == "名前で絞り込み");
            var strip = pane.Controls.OfType<FlowLayoutPanel>().Single();
            Func<FolderTab, FolderButton> button = t => strip.Controls.OfType<FolderButton>().Single(b => b.Tag == t);
            pane.AddTab(dir, false);
            var first = pane.Tab;
            pane.SetView(false);
            await Until(() => pane.List.VirtualListSize == 3, 5000, "first unfiltered tab");
            editor.Text = "*.txt";
            Command(w, Keys.Control | Keys.T);
            var second = pane.Tab;
            try
            {
                await Until(() => pane.List.VirtualListSize == 2, 5000, "duplicate filtered view");
                editor.Text = "*.zip";
                pane.SelectTab(first); // Before the delayed application of the second edit.
                await Until(() => pane.List.VirtualListSize == 2, 5000, "first tab filtered");
                Assert(first != second && first.Filter == "*.txt" && second.Filter == "*.zip" &&
                       editor.Text == first.Filter && button(first).FilterText == first.Filter &&
                       button(second).FilterText == second.Filter && button(second).FilterWidth > 0,
                       "same folder has two independent filters, both badges visible after immediate switch");
                int left = button(second).Left;
                pane.SelectTab(second);
                await Until(() => pane.List.VirtualListSize == 1, 5000, "second tab filtered");
                Assert(button(second).Left == left && editor.Text == "*.zip" && pane.List.Items[0].Text == "春.zip",
                       "switching filters keeps the tab position and restores the matching row");
                string path = Path.Combine(root, "filter-session.xml");
                w.Model.Save(path);
                var saved = Session.Load(path).Panes[2].Tabs.Where(t => t.Path == dir).ToArray();
                Assert(saved.Length == 2 && saved[0].Filter == "*.txt" && saved[1].Filter == "*.zip",
                       "both filters survive serialization and loading");
                editor.Text = "長い条件でも隣のタブの絞り込みを解除しない";
                await Until(() => pane.List.VirtualListSize == 0, 5000, "no matching files on duplicate");
                Assert(button(second).AccessibleDescription.Contains(editor.Text) &&
                       button(second).FilterWidth <= pane.LogicalToDeviceUnits(104), "long query is bounded with full tooltip");
                Assert(pane.Status.Text.Contains("該当なし"), "nonempty directory explains filter mismatch");
                w.ClearPaneFilter(pane);
                Assert(first.Filter == "*.txt" && button(first).FilterWidth > 0 && second.Filter == "" &&
                       button(second).FilterWidth == 0 && editor.Text == "" && pane.List.VirtualListSize == 3,
                       "clearing the second filter leaves the first untouched");
                editor.Text = "*.zip";
                await Until(() => pane.List.VirtualListSize == 1, 5000, "restore zip filter");
                var caption = button(first);
                PostMessage(caption.Handle, 0x204, (IntPtr)2, (IntPtr)0x50005);
                PostMessage(caption.Handle, 0x205, IntPtr.Zero, (IntPtr)0x50005);
                await Until(() => VisiblePopup(w) != null, 3000, "filtered tab menu");
                var menu = VisiblePopup(w);
                menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "絞り込みを解除").PerformClick();
                if (!menu.IsDisposed) menu.Close();
                await Until(() => menu.IsDisposed, 3000, "filtered tab menu disposed");
                Assert(first.Filter == "" && button(first).FilterWidth == 0 && pane.Tab == second &&
                       second.Filter == "*.zip" && editor.Text == "*.zip" && pane.List.VirtualListSize == 1,
                       "context reset on a background tab leaves the active filter and list untouched");
                var empty = Directory.CreateDirectory(Path.Combine(root, "empty-filter")).FullName;
                pane.AddTab(empty, false);
                var testTab = pane.Tab;
                await Until(() => pane.Status.Text.Contains("空です"), 5000, "empty folder");
                pane.Filter("見本");
                var message = pane.List.Controls.OfType<LinkLabel>().Single();
                Assert(message.Visible && message.AccessibleName.Contains("空です") &&
                    pane.Status.Text.Contains("絞り込み中"), "empty folder remains identifiable under a filter");
                string hidden = Path.Combine(empty, "見本.txt");
                File.WriteAllText(hidden, "test");
                File.SetAttributes(hidden, FileAttributes.Hidden);
                pane.RefreshFolder(true);
                await Until(() => pane.Status.Text.Contains("隠し項目 1 件"), 5000, "hidden only");
                Assert(message.Visible && message.Text.Contains("隠し項目を表示") && !testTab.ShowHidden &&
                    pane.List.VirtualListSize == 0, "hidden-only folder offers display without revealing names");
                pane.ToggleHidden();
                await Until(() => pane.List.VirtualListSize == 1, 5000, "visible hidden row");
                Assert(!message.Visible && testTab.Filter == "見本" && !first.ShowHidden && !second.ShowHidden,
                    "hidden item display preserves filter and scope");
                pane.CloseTab(testTab);
            }
            finally
            {
                pane.SelectTab(original);
                pane.CloseTab(second);
                if (second != first) pane.CloseTab(first);
            }
        }
    }
}