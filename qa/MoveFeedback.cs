using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        // Run only with a private, empty service clipboard. No confirmation dialogs.
        static async Task CheckMoveFeedback()
        {
            var clip = Clipboard.GetDataObject();
            Assert(!Environment.UserInteractive && (clip == null || clip.GetFormats().Length == 0), "private empty clipboard");
            string file = Path.Combine(root, "feedback.xml");
            var saved = Session.Load(file);
            saved.Active = 0;
            for (int i = 0; i < 4; i++)
            {
                var state = saved.Panes[i];
                string dir = Directory.CreateDirectory(Path.Combine(root, "pane" + i, "作業中")).FullName;
                state.Current.Path = dir;
                state.Current.Pinned = false;
                for (int n = 1; n < 16; n++) state.Tabs.Add(new FolderTab(Directory.CreateDirectory(Path.Combine(root, "other" + n)).FullName));
            }
            saved.Save(file);
            string src = saved.Panes[0].Current.Path, dst = saved.Panes[1].Current.Path;
            var paths = new[] { Path.Combine(src, "one"), Path.Combine(src, "two") };
            var expected = paths.Select(p => Path.Combine(dst, Path.GetFileName(p))).ToArray();
            foreach (string path in paths) Directory.CreateDirectory(path);
            Directory.CreateDirectory(Path.Combine(dst, "existing"));
            using (var w = new MainWindow(file) { Size = new Size(830, 586) })
            {
                w.Show();
                var source = w.Panes[0];
                var target = w.Panes[1];
                await Until(() => source.List.VirtualListSize == 2 && target.List.VirtualListSize == 1, 5000, "folders loaded");
                var strip = source.Controls.OfType<TabStrip>().Single();
                var current = strip.Controls.OfType<FolderButton>().Single(b => b.Tag == source.Tab);
                Assert(current.Text == "pane0 › 作業中" && strip.ClientRectangle.Contains(current.Bounds),
                    "same folder names show the parent in the selected tab");
                Assert(strip.Height <= 2 * strip.RowHeight + strip.Padding.Vertical &&
                    source.Controls.OfType<Button>().Any(b => b.Visible && b.AccessibleName == "この枠のタブ一覧"),
                    "two rows leave the tab count available");
                source.FocusFiles();
                source.List.SelectAllRows();
                var label = w.Controls.OfType<Label>().Single();
                Command(w, Keys.Control | Keys.X);
                Command(w, Keys.F6);
                Assert(paths.All(w.IsCut) && label.Text.Contains("2件を移動待ち"), "cut feedback survives pane change");
                using (var captured = new Bitmap(w.ClientSize.Width, w.ClientSize.Height))
                {
                    foreach (Control control in w.Controls)
                        if (control.Visible) control.DrawToBitmap(captured, control.Bounds);
                    captured.Save(Path.Combine(root, "cut.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                target.ContextAt(target.List.PointToScreen(new Point(20, 104)));
                await Until(() => VisiblePopup(w) != null, 3000, "cut menu");
                var menu = VisiblePopup(w);
                Assert(menu.Items.OfType<ToolStripMenuItem>().Any(i => i.Text == "2件をここに移動" && i.Enabled),
                    "background menu says move instead of paste");
                Clipboard.SetText("replaced");
                menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "2件をここに移動").PerformClick();
                if (!menu.IsDisposed) menu.Close();
                Assert(!w.IsTransferring && paths.All(Directory.Exists), "replacing clipboard invalidates open move menu");
                await Until(() => !paths.Any(w.IsCut) && !label.Text.Contains("移動待ち"), 3000, "external clipboard update");
                Clipboard.Clear();
                source.FocusFiles();
                source.List.SelectAllRows();
                Command(w, Keys.Control | Keys.X);
                Command(w, Keys.F6);
                WithMenu(w, "操作", items => Assert(FindCommand(items, "2件をここに移動").Enabled,
                    "edit menu announces move with number of items"));
                Command(w, Keys.Control | Keys.V);
                await Until(() => !w.IsTransferring && expected.All(Directory.Exists) && target.List.VirtualListSize == 3 &&
                    !paths.Any(w.IsCut), 8000, "two folders moved");
                Assert(target.Selection().Length == 0 && !paths.Any(Directory.Exists), "no automatic selection on move");
                var button = SettingControls(w).OfType<Button>().Single(b => b.Visible && b.Text == "移動した2件を表示");
                button.PerformClick();
                await Until(() => target.Selection().OrderBy(p => p).SequenceEqual(expected), 5000, "explicit selection");
                Assert(w.Active == target && button.Text == "移動履歴" && w.Panes.Sum(p => p.State.Tabs.Count) == 64,
                    "reveal selects only moved folders in the original 64 tabs");
                w.Close();
                await Until(() => w.IsDisposed, 5000, "closed feedback window");
                Assert(Session.Load(file).Panes.Sum(p => p.Tabs.Count) == 64, "64 tabs persisted after reveal");
            }
        }
    }
}
