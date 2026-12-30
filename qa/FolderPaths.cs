using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        [DllImport("user32.dll")]
        static extern bool GetKeyboardState([Out] byte[] state);
        [DllImport("user32.dll")]
        static extern bool SetKeyboardState(byte[] state);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr window, int msg, IntPtr w, IntPtr l);

        static void EditorKey(TextBox input, Keys code)
        {
            if (!input.Focused) throw new Exception("Expected focus on " + input.AccessibleName);
            var key = Message.Create(input.Handle, 0x100, (IntPtr)(int)code, (IntPtr)1);
            if (input.PreProcessControlMessage(ref key) == PreProcessControlState.MessageNeeded)
                SendMessage(key.HWnd, key.Msg, key.WParam, key.LParam);
        }

        static void AltArrow(TextBox input, Keys arrow)
        {
            if (!input.Focused) throw new Exception("Expected keyboard focus in " + input.AccessibleName);
            var original = new byte[256];
            if (!GetKeyboardState(original)) throw new Exception("Could not read test thread keyboard state");
            var keys = (byte[])original.Clone();
            keys[(int)Keys.Menu] = 0x80;
            try
            {
                if (!SetKeyboardState(keys)) throw new Exception("Could not set test thread Alt modifier");
                var key = Message.Create(input.Handle, 0x104, (IntPtr)(int)arrow, (IntPtr)0x20000001);
                input.PreProcessMessage(ref key);
            }
            finally { SetKeyboardState(original); }
        }

        // Simulate a driver that stays blocked even after a cancellation request.
        static async Task CheckDelayedCapacity(MainWindow window, ToolStripDropDownButton menu, string rootDrive)
        {
            var original = window.CapacityReader;
            var entered = new TaskCompletionSource<MainWindow.SpaceRead>();
            var release = new System.Threading.ManualResetEventSlim();
            int calls = 0;
            Func<ToolStripMenuItem> item = () => menu.DropDownItems.OfType<ToolStripMenuItem>()
                .Single(i => String.Equals(i.Tag as string, rootDrive, StringComparison.OrdinalIgnoreCase));
            try
            {
                window.CapacityReader = (letter, read) => {
                    if (letter != rootDrive) return original(letter, read);
                    System.Threading.Interlocked.Increment(ref calls);
                    entered.TrySetResult(read);
                    release.Wait(8000);
                    return new MainWindow.Space { Free = "STALE", Total = "STALE" };
                };
                window.UpdateCapacity();
                await Until(() => entered.Task.IsCompleted, 2000, "capacity probe started");
                for (int n = 0; n < 4; n++)
                {
                    menu.HideDropDown();
                    Command(window, Keys.F4);
                    window.UpdateCapacity();
                }
                await Until(() => item().ShortcutKeyDisplayString == "応答なし", 4800, "capacity deadline");
                Assert(entered.Task.Result.Stopped && calls == 1 && item().Enabled,
                    "timeout cancels once, no duplicate reads, drive still selectable");
                window.UpdateCapacity();
                menu.HideDropDown();
                Command(window, Keys.F4);
                Assert(calls == 1 && item().ShortcutKeyDisplayString == "応答なし",
                    "reopening after timeout cannot pile up work");
                release.Set();
                await Until(() => !window.ReadingSpace(rootDrive), 2000, "capacity worker drained");
                menu.HideDropDown();
                Command(window, Keys.F4);
                Assert(calls == 1 && item().ShortcutKeyDisplayString == "応答なし",
                    "late result discarded and no passive retry");
            }
            finally
            {
                release.Set();
                window.CapacityReader = original;
            }
            window.UpdateCapacity();
            await Until(() => item().ShortcutKeyDisplayString.StartsWith("空き "), 3000, "explicit capacity retry");
            Assert(!item().ShortcutKeyDisplayString.Contains("STALE"), "manual refresh recovers real capacity");

            // Simulate volume notifications only inside this test window, never broadcast.
            IntPtr volume = Marshal.AllocHGlobal(20);
            entered = new TaskCompletionSource<MainWindow.SpaceRead>();
            release.Reset();
            try
            {
                Marshal.Copy(new[] { 20, 2, 0, 1 << (rootDrive[0] - 'A'), 0 }, 0, volume, 5);
                window.CapacityReader = (letter, read) => {
                    if (letter != rootDrive) return original(letter, read);
                    entered.TrySetResult(read);
                    release.Wait(5000);
                    return new MainWindow.Space { Free = "STALE", Total = "STALE" };
                };
                window.UpdateCapacity();
                await Until(() => entered.Task.IsCompleted, 2000, "pending read before removal");
                var originalTab = window.Active.Tab;
                var paths = window.Panes.Select(p => p.Tab.Path).ToArray();
                SendMessage(window.Handle, 0x0219, (IntPtr)0x8004, volume);
                Assert(window.Panes.Where(p => p.Live && Path.GetPathRoot(p.Tab.Path) == rootDrive)
                    .All(p => p.List.VirtualListSize == 0 && p.Status.Text.Contains("未接続")),
                    "disconnected panes clear stale rows and show the reason");
                window.Active.Reload(false);
                Assert(window.Active.Tab == originalTab && window.Active.Status.Text.Contains("未接続"),
                    "offline tab stays open without restarting a listing");
                Assert(entered.Task.Result.Stopped && !item().Enabled && item().ShortcutKeyDisplayString == "取り外し済み",
                    "removing media invalidates pending read and disables stale choice");
                window.CapacityReader = original;
                SendMessage(window.Handle, 0x0219, (IntPtr)0x8000, volume);
                release.Set();
                await Until(() => item().Enabled && item().ShortcutKeyDisplayString.StartsWith("空き "), 4000, "reattached volume");
                Assert(!item().ShortcutKeyDisplayString.Contains("STALE"), "same-letter replacement ignores old worker");
                await Until(() => window.Panes.Where(p => p.Live).All(p => !p.Status.Text.Contains("未接続") &&
                    !p.Status.Text.Contains("読み込み中")), 5000, "reconnected pane listings");
                Assert(window.Active.Tab == originalTab && paths.SequenceEqual(window.Panes.Select(p => p.Tab.Path)),
                    "reconnect preserves all pane paths and the active tab");
            }
            finally
            {
                Marshal.FreeHGlobal(volume);
                release.Set();
                window.CapacityReader = original;
            }
        }

        static void CheckOverviewCommands(MainWindow window)
        {
            foreach (var shortcut in new[] { Keys.F1, Keys.Control | Keys.Oemcomma, Keys.Control | Keys.Shift | Keys.A })
            {
                bool opened = false;
                Exception fault = null;
                using (var timer = new System.Windows.Forms.Timer { Interval = 60 })
                {
                    timer.Tick += (s,e) => {
                        var dialog = window.OwnedForms.FirstOrDefault(f => f.Visible && f.Modal);
                        if (dialog == null) return;
                        timer.Stop();
                        try
                        {
                            opened = shortcut == Keys.F1 ? dialog.Text == "基本の使い方" :
                                shortcut == (Keys.Control | Keys.Oemcomma) ? dialog is SettingsDialog : dialog is TabSearch;
                            if (shortcut != Keys.F1 || !opened) return;
                            var controls = SettingControls(dialog).ToArray();
                            var search = controls.OfType<SearchField>().Single();
                            var drive = controls.OfType<Label>().Single(l => l.Text.StartsWith("ドライブ容量"));
                            Assert(drive.Top == drive.Parent.Controls.OfType<Label>().Where(l => l.Visible).Min(l => l.Top),
                                "contextual drive instructions come first");
                            foreach (string query in new[]{"Ｆ８", "Ctrl+,", "ctrl+shift+a", "作成者", "高画質化　4倍",
                                "Ctrl+H", "Ｆ７", "Ctrl+Shift+H", "Ctrl+Shift+C", "Alt+4"})
                            {
                                search.Text = query;
                                Assert(controls.OfType<Label>().Any(l => l.Visible && l.Text.StartsWith("1 / ")),
                                    "guide finds " + query);
                            }
                        }
                        catch (Exception error) { fault = error; }
                        finally { dialog.Close(); }
                    };
                    timer.Start();
                    Command(window, shortcut);
                }
                if (fault != null) throw fault;
                Assert(opened && window.Panes.Count(p => p.Visible) == 1,
                    "drive overview keeps global shortcut " + shortcut);
            }
        }

        static async Task CheckDriveMenu(MainWindow w)
        {
            var pane = w.Panes[1];
            var pinned = pane.Tab;
            var originalPaths = w.Panes.Select(p => p.Tab.Path).ToArray();
            var drive = Path.GetPathRoot(root);
            var menu = w.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripDropDownButton>()
                .Single(item => item.AccessibleName == "場所・ドライブ");
            pane.FocusFiles();
            Command(w, Keys.F4);
            var choices = menu.DropDownItems.OfType<ToolStripMenuItem>().Where(i => i.Tag is string).ToArray();
            Assert(menu.DropDownItems.OfType<ToolStripMenuItem>().Where(i => i.Tag == null).Select(i => i.Text)
                .SequenceEqual(new[]{"ダウンロード","デスクトップ","ドキュメント","ピクチャ","ユーザーフォルダー"}),
                "F4 also offers common Windows folders");
            Assert(menu.DropDown.Visible && choices.Single(item => item.Checked).Text == "&" + drive &&
                   choices.Select(item => item.Text.Substring(1)).SequenceEqual(Environment.GetLogicalDrives()),
                   "F4 lists current drive letters and marks the active drive");
            var current = choices.Single(item => item.Checked);
            var footer = w.Controls.OfType<Label>().Single();
            await Until(() => current.ShortcutKeyDisplayString.StartsWith("空き ") &&
                current.ShortcutKeyDisplayString.EndsWith(" / " + MainWindow.CapacityText(new DriveInfo(drive).TotalSize)),
                5000, "drive menu reports available space and actual total size");
            Assert(MainWindow.CapacityText(0) == "0 B" && MainWindow.CapacityText(1024L * 1024 * 1024 * 1024) == "1 TB",
                "zero and terabyte capacity formatting");
            Assert(footer.Width == w.ClientSize.Width && footer.Text.Contains(drive.Substring(0, 2) + " 空き "),
                "active drive free space visible in the full width footer");
            var meter = new MainWindow.Space();
            meter.SetCapacity(1000, 250);
            Assert(meter.Used == "750 B" && meter.Percent == 75 && !meter.Low, "used capacity and fraction");
            meter.SetCapacity(1000, 100);
            Assert(meter.Low && meter.Percent == 90, "low space starts at ninety percent used");
            meter.Type = DriveType.CDRom;
            meter.SetCapacity(1000, 0);
            Assert(meter.DiscSizeOnly && !meter.Low && meter.CapacityLabel == "容量 " + meter.Total,
                   "mounted image reports size without a low space alarm");
            meter.SetCapacity(1000, 400);
            Assert(!meter.DiscSizeOnly && meter.CapacityLabel == "空き 400 B", "writable disc retains free space");
            meter.Type = DriveType.Fixed;
            meter.SetCapacity(1000, 0);
            Assert(!meter.DiscSizeOnly && meter.Low && meter.CapacityLabel == "空き 0 B", "full local drive still warns");
            menu.HideDropDown();
            var bounds = pane.Bounds;
            var layout = w.Model.Layout;
            Command(w, Keys.F8);
            Assert(pane.Visible && w.Panes.Count(p => p.Visible) == 1 && w.Active == pane &&
                   Math.Abs(pane.Width * 2 - pane.Parent.ClientSize.Width) <= 1,
                   "F8 keeps the active pane on the left");
            Assert(!w.ReadingSpace(drive), "overview reuses the drive menu capacity");
            var rowType=typeof(MainWindow).GetNestedType("DriveRow",BindingFlags.NonPublic);
            using(var sampleRow=(Button)Activator.CreateInstance(rowType,w,drive))
            {
                var reportHealth=rowType.GetMethod("SetHealth",BindingFlags.Instance|BindingFlags.NonPublic);
                var reportSpace=rowType.GetMethod("UpdateValue",BindingFlags.Instance|BindingFlags.NonPublic);
                var status=DriveHealth.FromCode(1);
                status.DiskNumber=2;
                meter.ReadAt=DateTime.UtcNow;
                reportSpace.Invoke(sampleRow,new object[]{meter});
                reportHealth.Invoke(sampleRow,new object[]{status,false});
                sampleRow.Width=w.LogicalToDeviceUnits(850);
                int wideHeight=sampleRow.Height;
                sampleRow.Width=w.LogicalToDeviceUnits(315);
                Assert(sampleRow.Height>wideHeight && sampleRow.AccessibleDescription.Contains("注意") &&
                    sampleRow.AccessibleDescription.Contains("ディスク 2"),"compact health row includes status and disk");
                reportHealth.Invoke(sampleRow,new object[]{null,false});
                Assert(sampleRow.AccessibleDescription.Contains("取得不可") &&
                    !sampleRow.AccessibleDescription.Contains("ディスク 2"),"missing health clears previous disk");
                meter.Type=DriveType.Network;
                reportSpace.Invoke(sampleRow,new object[]{meter});
                Assert(!sampleRow.AccessibleDescription.Contains("健康状態"),"network has no local disk status");
            }
            var snapshot=await DriveHealth.Read();
            if(snapshot!=null)
            {
                var reused=await DriveHealth.Read();
                var immediate=await DriveHealth.Read(true);
                Assert(Object.ReferenceEquals(snapshot,reused) && Object.ReferenceEquals(snapshot,immediate),
                       "overview caches health and coalesces immediate refresh");
                DriveHealth.InvalidateDevices();
                var changed=await DriveHealth.Read();
                Assert(!Object.ReferenceEquals(changed,snapshot),"device change discards health cache");
            }
            CheckOverviewCommands(w);
            Command(w, Keys.Alt | Keys.D1);
            Assert(w.Active == w.Panes[0] && w.Panes[0].List.Focused && w.Panes.Count(p => p.Visible) == 1 &&
                   w.Model.Layout == layout, "numbered pane shortcut keeps drive overview open");
            Command(w, Keys.Alt | Keys.D2);
            Assert(w.Active == pane && pane.List.Focused && w.Panes.Select(p => p.Tab.Path).SequenceEqual(originalPaths),
                   "return from drive overview shortcut preserves all pane paths");
            Command(w, Keys.Escape);
            Assert(pane.Bounds == bounds && pane.Tab == pinned && w.Model.Layout == layout && pane.List.Focused,
                   "closing the overview restores the original pane and focus");
            Command(w, Keys.F4);
            await CheckDelayedCapacity(w, menu, drive);
            Assert(MainWindow.NetworkLoss(new IOException("share lost", unchecked((int)0x80070040))) &&
                   MainWindow.NetworkLoss(new IOException("network unreachable", unchecked((int)0x800704CF))) &&
                   !MainWindow.NetworkLoss(new DirectoryNotFoundException()) &&
                   !MainWindow.NetworkLoss(new UnauthorizedAccessException()),
                   "ordinary folder errors do not suspend a whole share");
            var activePath = pane.Tab.Path;
            w.ShareLost(activePath);
            pane.Reload(false);
            Assert(w.ShareOffline(activePath) && pane.Status.Text.Contains("F5") &&
                   pane.List.VirtualListSize == 0 && pane.Tab == pinned,
                   "reselecting an offline tab keeps it paused");
            var disconnectedDrive = menu.DropDownItems.OfType<ToolStripMenuItem>().Single(i => i.Checked && i.Tag is string);
            Assert(disconnectedDrive.ShortcutKeyDisplayString == "未接続" && !w.ReadingSpace(drive),
                   "offline drive drops cached capacity");
            menu.HideDropDown();
            Command(w, Keys.F8);
            var board = pane.Parent.Controls.OfType<Panel>().Single(x => x.AccessibleName == "ドライブの容量");
            var row = board.Controls.OfType<Panel>().SelectMany(x => x.Controls.OfType<Button>())
                .Single(x => x.AccessibleName == drive + " を新しいタブで開く");
            Command(w, Keys.F5);
            Assert(row.AccessibleDescription == "未接続" && !w.ReadingSpace(drive) && w.ShareOffline(activePath),
                   "overview refresh does not probe an offline drive");
            Command(w, Keys.Escape);
            pane.RefreshFolder();
            await Until(() => !w.ShareOffline(activePath) && disconnectedDrive.ShortcutKeyDisplayString.StartsWith("空き ") &&
                   w.Panes.Where(p => p.Live).All(p => !p.Status.Text.Contains("F5") && !p.Status.Text.Contains("読み込み中")),
                   5000, "manual share recovery");
            Assert(pane.Tab == pinned && originalPaths.SequenceEqual(w.Panes.Select(p => p.Tab.Path)),
                   "manual reconnect refreshes visible folders in place");
            current = menu.DropDownItems.OfType<ToolStripMenuItem>().Single(i => i.Checked && i.Tag is string);
            current.PerformClick();
            menu.HideDropDown();
            Assert(pinned.Pinned && pane.Tab.Path == drive && !pane.Tab.Pinned &&
                   pane.State.Tabs[pane.State.Index - 1] == pinned && pane.List.Focused,
                   "drive root opens next to the pinned tab in its own pane");
            var buttons = menu.Owner.Items.OfType<ToolStripButton>().ToDictionary(b => b.AccessibleName);
            Assert(!buttons["上へ"].Enabled && !buttons["戻る"].Enabled && !buttons["進む"].Enabled,
                   "new drive root disables parent, back and forward buttons");
            pane.Navigate(root);
            Command(w, Keys.F4);
            menu.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Checked).PerformClick();
            menu.HideDropDown();
            Command(w, Keys.Alt | Keys.Left);
            Assert(pane.Tab.Path == root, "drive navigation can go back in a normal tab");
            Assert(buttons["上へ"].Enabled && buttons["戻る"].Enabled && buttons["進む"].Enabled,
                   "parent and history buttons follow the active location");
            pane.CloseTab(pane.Tab);
            pane.SelectTab(pinned);
            Command(w, Keys.F4);
            menu.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text == "ユーザーフォルダー").PerformClick();
            menu.HideDropDown();
            await Until(() => pane.Tab.Path == Session.Home && pane.Tab != pinned, 5000, "home shortcut from a pinned tab");
            Assert(pane.State.Tabs[pane.State.Index - 1] == pinned && pinned.Pinned && !pane.Tab.Pinned,
                   "common location opens next to pinned tab without replacing it");
            pane.CloseTab(pane.Tab);
            pane.SelectTab(pinned);
            Assert(originalPaths.SequenceEqual(w.Panes.Select(p => p.Tab.Path)), "other pane locations preserved");
            w.Panes[0].FocusFiles();
        }

        static async Task CheckNavigationFromInputs(MainWindow w)
        {
            var pane = w.Panes[0];
            var original = pane.Tab;
            string parent = Directory.CreateDirectory(Path.Combine(root, "input-navigation")).FullName;
            string child = Directory.CreateDirectory(Path.Combine(parent, "納品")).FullName;
            File.WriteAllText(Path.Combine(child, "画像メモ.txt"), "fixture");
            File.WriteAllText(Path.Combine(child, "一覧.txt"), "fixture");
            var inputs = w.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripControlHost>()
                .Select(h => h.Control).OfType<TextBox>().ToArray();
            var address = inputs.Single(box => box.AccessibleName.Contains("アドレス"));
            var filter = inputs.Single(box => box != address);
            pane.AddTab(parent, false);
            pane.Navigate(child);
            await Until(() => pane.List.VirtualListSize == 2, 5000, "input navigation fixture");
            Command(w, Keys.Control | Keys.F);
            var sourceTab = pane.Tab;
            int initialCount = pane.State.Tabs.Count;
            pane.List.SelectedIndices.Add(0);
            pane.List.SelectedIndices.Add(1);
            filter.Text = "画像";
            Command(w, Keys.Control | Keys.T);
            var copy = pane.Tab;
            Assert(copy != sourceTab && pane.State.Tabs.Count == initialCount + 1 &&
                copy.Path == child && copy.Filter == "画像", "Ctrl+T while filtering adds a tab with the pending query");
            await Until(() => pane.List.VirtualListSize == 1, 5000, "filtered copy loaded");
            Assert(pane.Selection().SequenceEqual(new[]{Path.Combine(child, "画像メモ.txt")}) &&
                sourceTab.Selected.SequenceEqual(pane.Selection()), "tab snapshot includes only visible selected files");
            Command(w, Keys.Control | Keys.L);
            address.Text = "未確定";
            Command(w, Keys.Control | Keys.W);
            Assert(pane.Tab == sourceTab && address.Text == child && pane.State.Tabs.Count == initialCount,
                "Ctrl+W in address closes the copy without navigating");
            Command(w, Keys.Control | Keys.F);
            Command(w, Keys.Control | Keys.Shift | Keys.T);
            await Until(() => pane.Tab == copy && pane.List.VirtualListSize == 1, 5000, "reopen from filter");
            Assert(pane.List.Focused && pane.Selection().Length == 1 && filter.Text == "画像",
                "Ctrl+Shift+T in filter restores selection and focus");
            Command(w, Keys.Control | Keys.F);
            Command(w, Keys.Control | Keys.W);
            Assert(pane.Tab == sourceTab, "Ctrl+W in filter returns to opener");
            Command(w, Keys.Control | Keys.L);
            address.Text = "未確定";
            Command(w, Keys.Control | Keys.Shift | Keys.T);
            Assert(pane.Tab == copy && address.Text == child, "Ctrl+Shift+T in address ignores draft path");
            pane.CloseTab(copy);
            await Until(() => pane.List.VirtualListSize == 1, 5000, "return after reopening");
            Command(w, Keys.Control | Keys.L);
            address.Text = "未確定";
            Command(w, Keys.Control | Keys.T);
            Assert(pane.Tab != sourceTab && pane.Tab.Path == child, "Ctrl+T uses current location, not an address draft");
            pane.CloseTab(pane.Tab);
            await Until(() => pane.Tab == sourceTab && pane.List.VirtualListSize == 1, 5000, "original filter intact");
            var selected = Path.Combine(child, "画像メモ.txt");
            int visits = sourceTab.Back.Count;
            Command(w, Keys.Control | Keys.L);
            address.Text = "存在しない場所";
            await w.NavigateAddress(address.Text, false);
            Assert(address.Focused && address.Text == "存在しない場所" && pane.Tab == sourceTab &&
                sourceTab.Path == child && sourceTab.Back.Count == visits && filter.Text == "画像" &&
                pane.Selection().SequenceEqual(new[]{selected}), "invalid address preserves location, filter, history and selection");
            Command(w, Keys.Control | Keys.F);
            Assert(filter.Focused && address.Text == child, "leaving invalid address restores current path");
            Command(w, Keys.Control | Keys.L);
            address.Text = "一覧.txt";
            var pending = w.NavigateAddress(address.Text, true);
            address.Text = "訂正中";
            await pending;
            Assert(address.Text == "訂正中" && pane.Tab == sourceTab && pane.State.Tabs.Count == initialCount,
                "new address draft cancels pending navigation");
            address.Text = "一覧.txt";
            EditorKey(address, Keys.Enter);
            await Until(() => pane.Tab != sourceTab && pane.List.VirtualListSize == 2, 5000, "reveal filtered file");
            Assert(pane.Selection().SequenceEqual(new[]{Path.Combine(child, "一覧.txt")}) &&
                pane.Tab.Path == child && pane.Tab.Filter == "" && sourceTab.Filter == "画像",
                "file excluded by filter is selected in adjacent unfiltered tab");
            pane.CloseTab(pane.Tab);
            await Until(() => pane.Tab == sourceTab && pane.List.VirtualListSize == 1, 5000, "return from file address");
            pane.List.SelectedIndices.Clear();
            Command(w, Keys.Control | Keys.L);
            address.Text = "\"" + selected + "\"";
            await w.NavigateAddress(address.Text, false);
            Assert(pane.List.Focused && pane.Tab == sourceTab && pane.Selection().SequenceEqual(new[]{selected}) &&
                sourceTab.Filter == "画像" && sourceTab.Back.Count == visits, "matching file selected in place without history entry");
            w.ClearPaneFilter(pane);
            pane.List.SelectedIndices.Clear();
            Command(w, Keys.Control | Keys.F);
            var split = w.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripDropDownButton>().Single(b => b.Text == "分割");
            filter.Text = "画像 test";
            filter.Select(filter.TextLength, 0);
            var savedKeys = new byte[256];
            if (!GetKeyboardState(savedKeys)) throw new Exception("Cannot read keyboard state");
            var controlKeys = (byte[])savedKeys.Clone();
            controlKeys[(int)Keys.ControlKey] = 0x80;
            try
            {
                if (!SetKeyboardState(controlKeys)) throw new Exception("Cannot press Ctrl");
                Command(w, Keys.Control | Keys.L);
                address.Text = "資料 test";
                address.Select(address.TextLength, 0);
                EditorKey(address, Keys.Back);
                Assert(address.Text == "資料 " && address.CanUndo, "Ctrl-Backspace removes the address word");
                address.Undo();
                Assert(address.Text == "資料 test", "word removal in address is undoable");
                Command(w, Keys.Control | Keys.F);
                filter.Select(filter.TextLength, 0);
                EditorKey(filter, Keys.Back);
                Assert(filter.Text == "画像 " && filter.CanUndo, "Ctrl-Backspace removes one filter word");
                filter.Undo();
                Assert(filter.Text == "画像 test", "filter word removal is one undo step");
                filter.Select(0, 2);
                EditorKey(filter, Keys.Back);
                Assert(filter.Text == " test", "Ctrl-Backspace respects highlighted filter text");
                EditorKey(filter, Keys.Back);
                Assert(filter.Text == " test", "Ctrl-Backspace at the beginning is harmless");
            }
            finally { SetKeyboardState(savedKeys); }
            filter.Text = "画像";
            split.Select();
            EditorKey(filter, Keys.Enter);
            Assert(!split.DropDown.Visible && pane.List.Focused && pane.List.VirtualListSize == 1 &&
                pane.List.SelectedIndices.Count == 1, "Enter applies the filter instead of opening a highlighted toolbar menu");
            Command(w, Keys.Control | Keys.F);
            filter.Text = "存在しない";
            await Until(() => pane.List.VirtualListSize == 0, 2500, "empty filtered child");
            EditorKey(filter, Keys.Escape);
            Assert(pane.List.Focused && filter.Text == "" && pane.List.VirtualListSize == 2,
                "one Escape clears an empty filter from the toolbar");
            Command(w, Keys.Control | Keys.L);
            address.Text = "未確定";
            EditorKey(address, Keys.Escape);
            Assert(pane.List.Focused && address.Text == child, "one Escape cancels address editing");
            Command(w, Keys.Control | Keys.F);
            filter.Text = "画像";
            AltArrow(filter, Keys.Left);
            Assert(pane.Tab.Path == parent && address.Text == parent && filter.Text == "",
                "Alt+Left while typing filter returns to parent without carrying filter");
            Command(w, Keys.Control | Keys.L);
            address.Text = "未確定のアドレス";
            AltArrow(address, Keys.Right);
            await Until(() => pane.Tab.Path == child && RowNamed(pane, "画像メモ.txt") == 0, 5000, "forward to filtered child");
            Assert(address.Text == child && filter.Text == "画像" && pane.List.VirtualListSize == 1 &&
                pane.List.Focused, "Alt+Right from address restores filtered results and list focus");
            Command(w, Keys.Control | Keys.F);
            AltArrow(filter, Keys.Up);
            await Until(() => pane.Tab.Path == parent && pane.Selection().SequenceEqual(new[]{child}), 5000,
                        "Alt+Up from filter selects child in parent");
            Assert(filter.Text == "" && pane.List.Focused, "parent navigation clears child filter and focuses list");
            pane.Navigate(child);
            await Until(() => pane.List.VirtualListSize == 2, 5000, "child before Backspace");
            Command(w, Keys.Control | Keys.L);
            Command(w, Keys.Back);
            Assert(pane.Tab.Path == child && address.Focused, "Backspace in address stays in editor");
            EditorKey(address, Keys.Escape);
            int opened = pane.State.Tabs.Count;
            foreach (var key in new[]{ Keys.Control|Keys.W, Keys.Control|Keys.T, Keys.Control|Keys.Shift|Keys.T, Keys.Back })
            {
                var message = Message.Create(pane.List.Handle, 0x100, IntPtr.Zero, (IntPtr)0x40000001);
                typeof(MainWindow).GetMethod("ProcessCmdKey", BindingFlags.NonPublic|BindingFlags.Instance)
                    .Invoke(w, new object[]{message, key});
                Assert(pane.State.Tabs.Count == opened && pane.Tab == sourceTab && pane.Tab.Path == child,
                    "held key does not repeat tab or parent operation " + key);
            }
            Command(w, Keys.Back);
            await Until(() => pane.Tab.Path == parent && pane.Selection().SequenceEqual(new[]{child}), 5000,
                        "Backspace from file list selects the child");
            Assert(pane.List.Focused && address.Text == parent, "parent opened from list with Backspace");
            pane.CloseTab(pane.Tab);
            pane.SelectTab(original);
        }

        static void CheckTrail()
        {
            // Only record navigation requests. No file or network access for these synthetic paths.
            string a = @"C:\東京\A&B\保存用\第012回", b = @"C:\大阪\A&B\保存用\第012回";
            var labels = FolderAddress.HistoryLabels(new[]{ a, b, a.ToLowerInvariant(),
                @"D:\", @"\\host\share\画像", @"C:\資料\画像", @"C:\A\B" }, x => x, x => x);
            Assert(labels.Count == 6 && labels[a] == "東京  ›  …  ›  第012回" &&
                labels[b] == "大阪  ›  …  ›  第012回", "history labels distinguish distant branches and ignore repeat visits");
            Assert(labels[@"D:\"] == @"D:\" && labels[@"\\host\share\画像"] == @"\\host\share  ›  画像" &&
                labels[@"C:\A\B"] == "A  ›  B", "history labels preserve roots and adjacent parents");
            labels = FolderAddress.HistoryLabels(new[]{ @"C:\A\data", @"C:\B\data", @"D:\A\data", @"D:\B\data" },
                x => x, x => x);
            Assert(labels.Values.Distinct().Count() == 4, "history labels distinguish repeated branches across drives");
            var links = new Dictionary<string, string>();
            int edits = 0;
            using (var trail = new FolderTrail((parent, child) => links[parent] = child, () => edits++))
            {
                var flags = BindingFlags.NonPublic | BindingFlags.Instance;
                var down = typeof(FolderTrail).GetMethod("OnMouseDown", flags);
                var up = typeof(FolderTrail).GetMethod("OnMouseUp", flags);
                Action<string, int> scan = (path, width) => {
                    links.Clear();
                    edits = 0;
                    trail.Width = width;
                    trail.Height = 24;
                    trail.ShowPath(path);
                    for (int x = 0; x < width; x += 3)
                    {
                        var args = new object[]{ new MouseEventArgs(MouseButtons.Left, 1, x, 10, 0) };
                        down.Invoke(trail, args);
                        up.Invoke(trail, args);
                    }
                };
                string longName = new string('あ', 30) + "_第013回";
                string fitted = Entry.FitName(longName, trail.Font, trail.LogicalToDeviceUnits(132), true);
                Assert(fitted.StartsWith("あ") && fitted.EndsWith("第013回") && fitted.Contains("…"),
                    "narrow breadcrumb preserves folder number");
                scan(@"C:\A&B\納品\画像", 700);
                Assert(edits > 0 && links.Count == 3 && links[@"C:\"] == @"C:\A&B" &&
                    links[@"C:\A&B"] == @"C:\A&B\納品" && links[@"C:\A&B\納品"] == @"C:\A&B\納品\画像",
                    "breadcrumb drive root, literal ampersand and intermediate selection");
                scan(@"\\host\share\A\B", 700);
                Assert(links.Count == 2 && links[@"\\host\share"] == @"\\host\share\A" &&
                    links[@"\\host\share\A"] == @"\\host\share\A\B", "UNC trail stops at share");
                scan(@"C:\" + new string('x', 80) + @"\near\leaf", 210);
                Assert(links.Count == 1 && links.Keys.Single().EndsWith(@"\near") && edits > 0,
                    "narrow trail exposes nearest parent and edit area");
                scan(@"C:\", 80);
                Assert(links.Count == 0 && edits > 0, "drive root remains editable after resize");
            }
        }

        static async Task CheckFolderPaths(MainWindow w)
        {
            CheckTrail();
            string parent = Directory.CreateDirectory(Path.Combine(root, "整理 テスト")).FullName;
            string variable = "TABEXPLORER_QA_" + Guid.NewGuid().ToString("N");
            string token = "%" + variable + "%";
            string literal = Directory.CreateDirectory(Path.Combine(parent, token)).FullName;
            string other = Directory.CreateDirectory(Path.Combine(parent, "展開先")).FullName;
            File.WriteAllText(Path.Combine(literal, "literal.txt"), "literal");
            File.WriteAllText(Path.Combine(other, "other.txt"), "other");
            Environment.SetEnvironmentVariable(variable, "展開先");
            Environment.SetEnvironmentVariable(variable + "_ROOT", parent);
            var pane = w.Panes[3];
            var original = pane.Tab;
            var failures = new List<string>();
            Action<bool, string> check = (ok, message) => {
                Console.WriteLine((ok ? "PASS " : "FAIL ") + message);
                if (!ok) failures.Add(message);
            };
            var address = w.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripControlHost>()
                .Select(h => h.Control).OfType<TextBox>().Single(b => b.AccessibleName.Contains("アドレス"));
            Func<string, Task> enter = async value => {
                Command(w, Keys.Control | Keys.L);
                address.Text = value;
                typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(address, new object[]{new KeyEventArgs(Keys.Enter)});
                await Until(() => pane.List.Focused, 5000, "address navigation completed");
            };
            try
            {
                pane.AddTab(parent, false);
                var pinned = pane.Tab;
                pinned.Pinned = true;
                // In a narrow pane the GUID in the middle is elided. Require the exact name
                // in the full caption or tooltip, and check the actual selected path as well.
                ListViewItem folder = null;
                await Until(() => {
                    for (int i = 0; i < pane.List.VirtualListSize; i++)
                    {
                        var item = pane.List.Items[i];
                        if (item.Text == token || (item.Text.Contains("…") && item.ToolTipText.Split('\n')[0] == token))
                        {
                            folder = item;
                            return true;
                        }
                    }
                    return false;
                }, 5000, "literal folder listed");
                folder.Selected = true;
                check(pane.Selection().SequenceEqual(new[]{literal}), "literal path selected via " +
                      (folder.Text == token ? "full caption" : "ellipsized caption and exact tooltip"));
                pane.OpenSelection();
                await Until(() => pane.List.VirtualListSize == 1, 5000, "open selected folder");
                check(pane.Tab.Path == literal && RowNamed(pane, "literal.txt") == 0 &&
                    pane.State.Tabs[pane.State.Index - 1] == pinned, "literal percent folder opens in adjacent tab");
                await enter(parent);
                await enter(literal);
                check(pane.Tab.Path == literal, "absolute address with embedded variable stays literal");
                await enter("%" + variable + "_ROOT%\\" + token);
                check(pane.Tab.Path == literal, "expand leading alias while retaining literal child");
                await enter("\"" + other + "\\\"");
                check(pane.Tab.Path == other, "quoted spaced address opens exact folder");
                int backCount = pane.Tab.Back.Count;
                await enter(other);
                check(pane.Tab.Back.Count == backCount, "trailing separator creates no duplicate history");
                // Older sessions can already contain the trailing separator.
                pane.AddTab(other + "\\", false);
                pane.Up();
                await Until(() => pane.List.VirtualListSize > 0, 5000, "parent contents");
                check(pane.Tab.Path == parent && pane.Selection().SequenceEqual(new[]{other}),
                    "up from old trailing-separator tab selects child in real parent");
                await enter(other.Substring(Path.GetPathRoot(other).Length - 1));
                check(pane.Tab.Path == other, "root-relative address uses active volume");
                await enter(parent);
                await enter(Path.GetPathRoot(parent).Substring(0, 2) + "展開先");
                check(pane.Tab.Path == other, "drive-relative address uses active folder on same volume");
                await enter("..");
                check(pane.Tab.Path == parent, "ordinary relative parent still resolves against current tab");
                check(FolderAddress.ChildOnPath(@"C:\", @"C:\A\B") == @"C:\A" &&
                      FolderAddress.ChildOnPath(parent.ToUpperInvariant() + Path.DirectorySeparatorChar, Path.Combine(parent, "a", "b")) == Path.Combine(parent, "a") &&
                      FolderAddress.ChildOnPath(@"\\host\share", @"\\host\share\A\B") == @"\\host\share\A",
                      "address ancestor reveals direct child including drive and share roots");
                check(FolderAddress.ChildOnPath(parent, Path.Combine(parent + "2", "a")) == null &&
                      FolderAddress.ChildOnPath(parent, parent + Path.DirectorySeparatorChar) == null &&
                      FolderAddress.ChildOnPath(@"C:\working\child", @"C:\working\sub") == null &&
                      FolderAddress.ChildOnPath(@"C:\", @"D:\test") == null,
                      "address reveal respects path boundaries and same-folder navigation");
                check(FolderAddress.Resolve("c:", @"C:\working\sub") == @"C:\" &&
                      FolderAddress.Resolve("D:", @"C:\working\sub") == @"D:\" &&
                      FolderAddress.Resolve(@"""d:""", @"\\server\share\dir") == @"D:\" &&
                      FolderAddress.Resolve("C:child", @"C:\working") == @"C:\working\child",
                      "bare drive always navigates to root but drive-relative child stays relative");
                check(FolderAddress.Resolve(@"\", parent) == Path.GetPathRoot(parent) &&
                    FolderAddress.TrimEndSeparators(Path.GetPathRoot(parent)) == Path.GetPathRoot(parent),
                    "drive root keeps its separator");
                pane.CloseTab(pane.Tab);
                pane.CloseTab(pane.Tab);
                pinned.Pinned = false;
                pane.CloseTab(pinned);
                pane.SelectTab(original);
                w.Panes[0].List.Focus();
            }
            finally
            {
                Environment.SetEnvironmentVariable(variable, null);
                Environment.SetEnvironmentVariable(variable + "_ROOT", null);
            }
            if (failures.Count != 0) throw new Exception(String.Join(" / ", failures));
        }
    }
}
