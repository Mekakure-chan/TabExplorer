using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        static void CheckLongHistory()
        {
            var tab = new FolderTab(root);
            foreach (var history in new[] {tab.Back, tab.Forward})
            {
                for (int i = 0; i < 50000; ++i)
                {
                    tab.Path = "visit" + i;
                    tab.Filter = "filter" + i;
                    tab.Selected = new[] { "image" + i };
                    tab.RecordHistory(history);
                }
                string name = history == tab.Back ? "back" : "forward";
                Assert(history.Count == 1024 && history[0].Path == "visit48976" &&
                    history[1023].Path == "visit49999", name + " retains newest 1024 paths after 50000 visits");
                Assert(history.Take(960).All(v => v.Selected.Length == 0 && v.Filter == "") &&
                       history.Skip(960).All(v => v.Selected.Length == 1) &&
                       history[960].Filter == "filter49936" && history[1023].Selected[0] == "image49999",
                       name + " preserves only 64 recent view snapshots");
            }
        }

        [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
        static extern bool PostButton(IntPtr window, int message, IntPtr w, IntPtr l);

        static async Task CheckSideButtons(MainWindow window)
        {
            var original = window.Active;
            var p = window.Panes[1];
            var old = p.Tab;
            string a = Directory.CreateDirectory(Path.Combine(root, "mouse-history")).FullName;
            string b = Directory.CreateDirectory(Path.Combine(a, "納品")).FullName;
            string c = Directory.CreateDirectory(Path.Combine(b, "画像")).FullName;
            string from = original.Tab.Path;
            p.AddTab(a, false);
            var t = p.Tab;
            try
            {
                await Until(() => RowNamed(p, "納品") == 0, 5000, "mouse fixture root");
                p.List.Items[0].Selected = p.List.Items[0].Focused = true;
                p.Navigate(b);
                await Until(() => RowNamed(p, "画像") == 0, 5000, "mouse fixture child");
                p.Filter("画像");
                p.List.Items[0].Selected = p.List.Items[0].Focused = true;
                p.Navigate(c);
                original.FocusFiles();
                Action<Control,int> press = (target, button) => {
                    var word = (IntPtr)(button << 16);
                    if (!PostButton(target.Handle, 0x20b, (IntPtr)((button << 16) | (button << 5)), (IntPtr)0x00060006)
                        || !PostButton(target.Handle, 0x20c, word, (IntPtr)0x00060006))
                        throw new Exception("XButton post failed");
                };
                press(p.List, 1);
                await Until(() => t.Path == b && p.Selection().Contains(c), 5000, "side Back");
                await Task.Delay(100);
                Assert(window.Active == p && t.Back.Count == 1 && t.Forward.Count == 1 &&
                       original.Tab.Path == from && t.Filter == "画像" && p.Selection().Single() == c,
                       "XButton1 on inactive pane goes back exactly once and restores filter and selection");
                var tabButton = p.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>()
                                 .Single(button => button.Tag == t);
                press(tabButton, 1);
                await Until(() => t.Path == a && p.Selection().Contains(b), 5000, "mouse back over tab");
                Assert(t.Back.Count == 0 && t.Forward.Count == 2, "side button over tab reaches oldest visit");
                p.History(true, 3);
                Assert(t.Path == a && t.Forward.Count == 2, "out-of-range visit ignored");
                p.History(true, 2);
                await Until(() => t.Path == c && p.List.VirtualListSize == 0, 5000, "jump to grandchild");
                Assert(t.Back.Count == 2 && t.Back.Last().Filter == "画像" && t.Back.Last().Selected.SequenceEqual(new[]{c}),
                    "jump preserves skipped visit selection and filter");
                p.TogglePin(t);
                p.History(false, 2);
                Assert(p.Tab != t && p.Tab.Path == a && t.Path == c && t.Back.Count == 2,
                    "pinned history jump opens adjacent and keeps original stack");
                p.CloseTab(p.Tab);
                p.TogglePin(t);
                p.History(false, 2);
                await Until(() => p.Tab == t && t.Path == a && p.Selection().Contains(b),5000,"jump restores root");
                Assert(t.Forward.Count == 2 && t.Back.Count == 0, "round trip restores both steps");
                original.FocusFiles();
                Assert(window.Controls.OfType<Label>().Single().Text.StartsWith("枠 "),
                       "tab notice clears immediately when switching panes");
                press(p.List, 1);
                await Task.Delay(100);
                Assert(t.Path == a && window.Active == original && original.Tab.Path == from,
                       "empty history does not navigate another pane or steal focus");
                press(p.List, 2);
                await Until(() => t.Path == b && p.Selection().Contains(c), 5000, "side Forward");
                Assert(t.Forward.Count == 1 && t.Filter == "画像", "XButton2 restores filtered child");
                Command(window, Keys.BrowserForward);
                Assert(t.Path == c && t.Forward.Count == 0, "browser forward key follows active pane");
                Command(window, Keys.BrowserBack);
                Assert(t.Path == b, "browser back key follows active pane");
                PostButton(window.Handle, 0x319, window.Handle, (IntPtr)(1 << 16));
                await Until(() => t.Path == a, 5000, "AppCommand back");
                PostButton(window.Handle, 0x319, window.Handle, (IntPtr)(2 << 16));
                await Until(() => t.Path == b, 5000, "AppCommand forward");
                Assert(t.Back.Count == 1 && t.Forward.Count == 1, "app commands navigate one step");
                var held = Message.Create(p.List.Handle, 0x20b, (IntPtr)0x10021, IntPtr.Zero);
                Assert(((IMessageFilter)window).PreFilterMessage(ref held) && t.Path == b,
                       "side button during left-button drag does not navigate");
                using (var dialog = new Form())
                {
                    var other = Message.Create(dialog.Handle, 0x20b, (IntPtr)0x10020, IntPtr.Zero);
                    Assert(!((IMessageFilter)window).PreFilterMessage(ref other) && t.Path == b,
                           "secondary windows do not navigate the file list");
                }
            }
            finally
            {
                p.CloseTab(t);
                p.SelectTab(old);
                original.FocusFiles();
            }
        }
    }
}
