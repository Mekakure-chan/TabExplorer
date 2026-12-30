using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        static int RowNamed(Pane pane, string name)
        {
            for (int i = 0; i < pane.List.VirtualListSize; i++)
                if (pane.List.Items[i].Text == name) return i;
            return -1;
        }

        static async Task CheckLargeTotal(Pane pane)
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "aggregate")).FullName;
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            File.WriteAllBytes(Path.Combine(dir, "sub", "ignored"), new byte[500]);
            File.WriteAllBytes(Path.Combine(dir, "README"), new byte[107]);
            for (int i = 0; i < 1030; ++i)
                using (File.Create(Path.Combine(dir, i.ToString("D4") + ".txt"))) { }
            pane.AddTab(dir, false);
            var list = pane.List;
            await Until(() => list.VirtualListSize == 1032, 8000, "aggregate fixture");
            pane.SetView(false);
            var readme = RowNamed(pane, "README");
            var normal = RowNamed(pane, "0000.txt");
            var folder = RowNamed(pane, "sub");
            Assert(list.Items[readme].SubItems[2].Text == "拡張子なし" &&
                   list.Items[normal].SubItems[2].Text == "TXT" && list.Items[folder].SubItems[2].Text == "フォルダー",
                   "extensionless type is explicit without changing other labels");
            pane.SetView(true);
            Assert(list.Items[readme].ToolTipText.Contains("拡張子なし"), "extensionless thumbnail tip");
            list.SelectAllRows();
            await Until(() => pane.Status.Text.Contains("ファイルのみ 107 B"), 4000, "mixed total excludes descendants");
            list.Items[folder].Selected = false;
            await Until(() => !pane.Status.Text.Contains("ファイルのみ") && pane.Status.Text.Contains("107 B"),
                4000, "partial total over multiple batches");
            list.Items[readme].Selected = false;
            list.Items[normal].Selected = false;
            list.Items[readme].Selected = true;
            await Until(() => pane.Status.Text.Contains("107 B"), 4000, "same count new selection total");
            list.SelectAllRows();
            list.SelectedIndices.Clear();
            list.Items[normal].Selected = true;
            await Task.Delay(320);
            Assert(pane.Status.Text.Contains("0 B") && !pane.Status.Text.Contains("107 B"),
                "old large total cannot overwrite a new selection");
            pane.CloseTab(pane.Tab);
        }

        static async Task CheckShiftRange(Pane pane)
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "shift-range")).FullName;
            for (int i = 0; i < 60; ++i) File.WriteAllText(Path.Combine(dir, i.ToString("D3")+".txt"), "");
            pane.AddTab(dir, false);
            var tab = pane.Tab;
            var list = pane.List;
            await Until(() => list.VirtualListSize == 60, 5000, "Shift range fixture");
            pane.FocusFiles();
            var entering = new byte[256];
            if (!GetKeyboardState(entering)) throw new Exception("folder entry keyboard state");
            var extend = (byte[])entering.Clone();
            extend[(int)Keys.ShiftKey] = 0x80;
            try
            {
                if (!SetKeyboardState(extend)) throw new Exception("folder entry Shift unavailable");
                SendMessage(list.Handle, 0x100, (IntPtr)Keys.End, (IntPtr)1);
            }
            finally { SetKeyboardState(entering); }
            Assert(list.FocusIndex == 59 && list.SelectedIndices.Cast<int>().SequenceEqual(Enumerable.Range(0,60)),
                "Shift End from newly opened folder selects all rows");
            list.SelectedIndices.Clear();
            list.Items[0].Focused = true;
            list.EnsureVisible(0);
            pane.SetView(true);
            pane.FocusFiles();
            await Until(() => list.GetItemRect(1).Left > list.GetItemRect(0).Left, 3000, "Shift grid has columns");
            int columns = Enumerable.Range(1,59).First(i => list.GetItemRect(i).Top > list.GetItemRect(0).Top);
            list.SelectedIndices.Clear();
            list.Items[1].Selected = list.Items[1].Focused = true;
            SendMessage(list.Handle, 0x1043, IntPtr.Zero, (IntPtr)1);
            var original = new byte[256];
            if (!GetKeyboardState(original)) throw new Exception("Shift test keyboard state");
            // Start exactly at the seam. Moving left from column two alone
            // never exercises the native icon control's row boundary.
            foreach (Keys modifier in new[] {Keys.None, Keys.Shift, Keys.Control, Keys.Control | Keys.Shift})
            {
                list.SelectedIndices.Clear();
                list.Items[columns - 1].Focused = list.Items[columns - 1].Selected = true;
                bool keep = (modifier & Keys.Control) != 0;
                bool range = (modifier & Keys.Shift) != 0;
                if (keep) list.Items[0].Selected = true;
                SendMessage(list.Handle, 0x1043, IntPtr.Zero, (IntPtr)(columns - 1));
                var state = (byte[])original.Clone();
                if (keep) state[(int)Keys.ControlKey] = 0x80;
                if (range) state[(int)Keys.ShiftKey] = 0x80;
                try
                {
                    if (!SetKeyboardState(state)) throw new Exception("thumbnail modifier unavailable");
                    SendMessage(list.Handle, 0x100, (IntPtr)Keys.Right, (IntPtr)1);
                    var expected = new List<int>();
                    if (keep) expected.Add(0);
                    if (range || keep) expected.Add(columns - 1);
                    if (range || !keep) expected.Add(columns);
                    Assert(list.FocusIndex == columns && list.SelectedIndices.Cast<int>().SequenceEqual(expected),
                        "thumbnail Right crosses row with " + modifier);
                    SendMessage(list.Handle, 0x100, (IntPtr)Keys.Left, (IntPtr)1);
                    Assert(list.FocusIndex == columns - 1 && list.SelectedIndices.Cast<int>().SequenceEqual(
                        keep ? expected : new List<int>{columns - 1}), "thumbnail Left returns across row with " + modifier);
                }
                finally { SetKeyboardState(original); }
            }
            list.SelectedIndices.Clear();
            list.Items[1].Selected = list.Items[1].Focused = true;
            SendMessage(list.Handle, 0x1043, IntPtr.Zero, (IntPtr)1);
            var keys = (byte[])original.Clone();
            keys[(int)Keys.ShiftKey] = 0x80;
            try
            {
                if (!SetKeyboardState(keys)) throw new Exception("Shift modifier unavailable");
                SendMessage(list.Handle, 0x100, (IntPtr)Keys.Down, (IntPtr)1);
                SendMessage(list.Handle, 0x100, (IntPtr)Keys.Left, (IntPtr)1);
            }
            finally { SetKeyboardState(original); }
            Assert(list.FocusIndex == columns && list.SelectedIndices.Cast<int>().SequenceEqual(Enumerable.Range(1,columns)),
                "Shift wraps left across grid rows without selecting extra columns");
            pane.SetView(false);
            Assert(list.FocusIndex == columns && SendMessage(list.Handle,0x1042,IntPtr.Zero,IntPtr.Zero).ToInt32()==1,
                "Shift anchor independent of focus after view change");
            pane.SortRows(0,true);
            Assert(SendMessage(list.Handle,0x1042,IntPtr.Zero,IntPtr.Zero).ToInt32()==58,
                "Shift anchor follows file after reverse sort");
            keys[(int)Keys.ControlKey] = 0x80;
            foreach (bool grid in new[] { false, true })
            {
                pane.SetView(grid);
                list.SelectedIndices.Clear();
                list.Items[0].Selected = true;
                list.Items[4].Selected = list.Items[4].Focused = true;
                SendMessage(list.Handle, 0x1043, IntPtr.Zero, (IntPtr)4);
                try
                {
                    if (!SetKeyboardState(keys)) throw new Exception("Ctrl+Shift modifiers unavailable");
                    SendMessage(list.Handle, 0x100, (IntPtr)Keys.Down, (IntPtr)1);
                }
                finally { SetKeyboardState(original); }
                int end = 4 + (grid ? columns : 1);
                Assert(list.FocusIndex == end && list.SelectedIndices.Cast<int>().SequenceEqual(
                    new[]{0}.Concat(Enumerable.Range(4,end-3))),
                    "Ctrl+Shift keeps disjoint selection in " + list.View);
            }
            list.SelectedIndices.Clear();
            list.Items[3].Selected = true;
            list.Items[5].Focused = true;
            SendMessage(list.Handle, 0x1043, IntPtr.Zero, (IntPtr)3);
            pane.SetView(false);
            await pane.ReloadAsync(true, false);
            Assert(list.FocusIndex == 5 && list.SelectedIndices.Cast<int>().SequenceEqual(new[]{3}) &&
                SendMessage(list.Handle, 0x1042, IntPtr.Zero, IntPtr.Zero).ToInt32() == 3,
                "single selection keeps independent Shift anchor after view change and refresh");
            pane.CloseTab(tab);
        }

        static async Task CheckSelectionAndRename(MainWindow window)
        {
            var failures = new List<string>();
            Action<bool, string> observe = (ok, name) =>
            {
                Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
                if (!ok) failures.Add(name);
            };
            string parent = Path.Combine(root, "selection-check");
            string first = Path.Combine(parent, "Alpha");
            string from = Path.Combine(parent, "Beta");
            string to = Path.Combine(parent, "Renamed");
            string nested = Path.Combine(from, "Inner");
            string similar = Path.Combine(parent, "Beta-other");
            foreach (var dir in new[] { first, nested, similar }) Directory.CreateDirectory(dir);
            Directory.CreateDirectory(Path.Combine(nested, "History"));
            File.WriteAllText(Path.Combine(nested, "content.txt"), "fixture");
            File.Copy(Path.Combine(root, "preview", "large.png"), Path.Combine(nested, "preview.png"));
            var pane = window.Panes[2];
            var other = window.Panes[3];
            await CheckLargeTotal(pane);
            await CheckShiftRange(pane);
            var oldPane = pane.Tab;
            var oldOther = other.Tab;
            pane.AddTab(parent, false);
            await Until(() => pane.List.VirtualListSize == 3, 5000, "selection fixture");
            pane.List.Focus();
            pane.List.SelectedIndices.Add(RowNamed(pane, "Alpha"));
            pane.List.SelectedIndices.Add(RowNamed(pane, "Beta"));
            pane.List.Items[RowNamed(pane, "Beta")].Focused = true;
            var confirmedFolders = pane.SelectedFolders().ToArray();
            Assert(confirmedFolders.Length == 2 && pane.SameFolderSelection(confirmedFolders),
                "bulk open accepts the original folder selection");
            pane.List.Items[RowNamed(pane, "Alpha")].Selected = false;
            pane.List.Items[RowNamed(pane, "Beta-other")].Selected = true;
            Assert(!pane.SameFolderSelection(confirmedFolders), "same count but different folders invalidate confirmation");
            pane.List.Items[RowNamed(pane, "Beta-other")].Selected = false;
            pane.List.Items[RowNamed(pane, "Alpha")].Selected = true;
            Directory.CreateDirectory(Path.Combine(parent, "000"));
            await Until(() => pane.List.VirtualListSize == 4, 5000, "directory change with selection");
            observe(pane.Selection().Length == 2 && pane.List.FocusedItem != null &&
                pane.List.FocusedItem.Text == "Beta", "focused item survives watcher refresh and row shift");
            pane.List.Items[RowNamed(pane, "Beta")].Focused = true;
            pane.OpenSelection();
            observe(pane.Tab.Path == from, "open targets the focused selected folder");
            pane.History(false);
            await Until(() => RowNamed(pane, "Beta") >= 0, 5000, "back to folder list");

            other.AddTab(similar, false);
            var sibling = other.Tab;
            other.AddTab(from, false);
            var pinned = other.Tab;
            pinned.Pinned = true;
            other.AddTab(nested, false);
            await Until(() => RowNamed(other, "content.txt") >= 0, 5000, "nested listing");
            var openChild = other.Tab;
            other.Navigate(Path.Combine(nested, "History"));
            other.History(false);
            other.AddTab(nested, false);
            var closedChild = other.Tab;
            other.CloseTab(closedChild);
            other.SelectTab(openChild);
            await Until(() => RowNamed(other, "content.txt") >= 0, 5000, "nested tab restored before rename");
            window.ActivatePane(pane);
            pane.List.Focus();
            pane.List.SelectedIndices.Clear();
            pane.List.SelectedIndices.Add(RowNamed(pane, "Beta"));
            pane.List.Items[RowNamed(pane, "Beta")].Focused = true;
            Assert(window.Active == pane && pane.Selection().SequenceEqual(new[]{from}), "F2 fixture target");
            await InlineName(pane, "Renamed");
            await Until(() => RowNamed(pane, "Renamed") >= 0, 7000, "renamed row");
            observe(pane.Selection().SequenceEqual(new[]{to}), "F2 retains the renamed item selection");
            observe(other.Tab.Path == Path.Combine(to, "Inner") && pinned.Path == to && pinned.Pinned &&
                sibling.Path == similar, "open and pinned tabs follow folder rename at path boundaries");
            if (other.Tab.Path == Path.Combine(to, "Inner"))
            {
                File.WriteAllText(Path.Combine(to, "Inner", "after.txt"), "after");
                await Until(() => RowNamed(other, "after.txt") >= 0, 6000, "watcher follows renamed directory");
                other.History(true);
                observe(other.Tab.Path == Path.Combine(to, "Inner", "History"), "forward history uses new parent");
                other.History(false);
                other.ReopenTab();
                observe(other.Tab == closedChild && closedChild.Path == Path.Combine(to, "Inner"), "closed tab uses new parent");
                other.SelectTab(openChild);
                await Until(() => RowNamed(other, "after.txt") >= 0, 5000, "before collision");
                bool collision = false;
                try { await window.RenameItemAsync(to, similar); }
                catch (System.ComponentModel.Win32Exception) { collision = true; }
                observe(collision && Directory.Exists(to) && Directory.Exists(similar) && pinned.Path == to,
                        "existing destination is preserved after a failed rename");
                File.WriteAllText(Path.Combine(to, "Inner", "after-failure.txt"), "unchanged path");
                await Until(() => RowNamed(other, "after-failure.txt") >= 0, 6000, "watcher resumes after failure");
                other.List.SelectedIndices.Clear();
                other.List.SelectedIndices.Add(RowNamed(other, "preview.png"));
                Assert(other.PreviewSelection(), "preview during rename");
                var preview = window.OwnedForms.OfType<PicturePreview>().Single();
                other.Reload(true);
                string changedCase = Path.Combine(parent, "RENAMED");
                var moving = window.RenameItemAsync(to, changedCase);
                other.SelectTab(sibling);
                await moving;
                observe(other.Tab == sibling && sibling.Path == similar && pinned.Path == changedCase &&
                    openChild.Path == Path.Combine(changedCase, "Inner"), "case-only rename while switching tabs");
                var previewStatus = preview.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripLabel>().Single();
                string imagePath = Path.Combine(changedCase, "Inner", "preview.png");
                await Until(() => previewStatus.ToolTipText == imagePath &&
                    preview.Controls.OfType<PictureBox>().Single().Image != null, 7000, "open preview follows parent rename");
                string imageRenamed = Path.Combine(changedCase, "Inner", "portrait.png");
                await window.RenameItemAsync(imagePath, imageRenamed);
                await Until(() => preview.Text.StartsWith("portrait.png") && previewStatus.ToolTipText == imageRenamed,
                    7000, "open preview follows file rename");
                observe(File.ReadAllBytes(imageRenamed).SequenceEqual(File.ReadAllBytes(Path.Combine(root, "preview", "large.png"))),
                    "renamed preview image is byte-identical");
                preview.Close();
                var roundTrip = Path.Combine(root, "rename-session.xml");
                window.Model.Save(roundTrip);
                var stored = Session.Load(roundTrip);
                observe(stored.Panes[3].Tabs.Any(t => t.Path == changedCase && t.Pinned),
                    "saved pinned tab uses the new spelling");
            }
            string names = Directory.CreateDirectory(Path.Combine(root, "name-editor")).FullName;
            Directory.CreateDirectory(Path.Combine(names, "整理.v1"));
            foreach (var leaf in new[] { "写真.原本.JPG", ".設定", "README" })
                File.WriteAllText(Path.Combine(names, leaf), leaf);
            pane.AddTab(names, false);
            window.ActivatePane(pane);
            await Until(() => pane.List.VirtualListSize == 4, 5000, "name editor fixture");
            foreach (var sample in new[] {
                new[] { "写真.原本.JPG", "写真.原本", "写真.完成", "写真.完成.JPG" },
                new[] { ".設定", ".設定", ".設定済", ".設定済" },
                new[] { "README", "README", "案内", "案内" },
                new[] { "整理.v1", "整理.v1", "整理.v2", "整理.v2" } })
            {
                pane.List.SelectedIndices.Clear();
                pane.List.SelectedIndices.Add(RowNamed(pane, sample[0]));
                await InlineName(pane, sample[2], (form, box) => {
                    Assert(box.Focused && box.SelectedText == sample[1], "initial rename selection for " + sample[0]);
                    if(sample[0]=="写真.原本.JPG")
                    {
                        var warning=form.Controls.OfType<Label>().Single(l=>l.Name=="nameHint");
                        // Simulate a native edit exposing only the suffix until conversion ends.
                        SendMessage(box.Handle, 0x010D, IntPtr.Zero, IntPtr.Zero);
                        box.Text=".JPG";
                        Assert(!warning.Visible, "no missing extension warning during IME composition");
                        box.Text=sample[0];
                        SendMessage(box.Handle, 0x010E, IntPtr.Zero, IntPtr.Zero);
                        Assert(!warning.Visible, "unchanged extension after IME commit");
                        box.Text="写真.png";
                        Assert(warning.Text.Contains("形式は変わりません"),"extension change warning");
                        box.Text="写真";
                        Assert(warning.Text.Contains("拡張子がなくなります"),"extension removal warning");
                        box.Text=sample[0];
                        box.Select(0,sample[1].Length);
                    }
                    box.SelectedText = sample[2];
                });
                await Until(() => RowNamed(pane, sample[3]) >= 0, 5000, "renamed " + sample[0]);
                if (sample[0] != "整理.v1")
                    Assert(File.ReadAllText(Path.Combine(names, sample[3])) == sample[0], "renamed file contents preserved");
            }
            await CreateInline(pane, "仕分け先", (form, box) => {
                var ok = form.CreateButton;
                var message = form.Controls.OfType<Label>().Single(label => label.Name == "nameHint");
                SendMessage(box.Handle, 0x010D, IntPtr.Zero, IntPtr.Zero);
                box.Text="";
                Assert(!ok.Enabled && !form.OpenButton.Enabled && !message.Visible,
                    "incomplete IME name is neither submitted nor marked invalid");
                SendMessage(box.Handle, 0x010E, IntPtr.Zero, IntPtr.Zero);
                Assert(!ok.Enabled && message.Visible, "blank folder name checked again after IME cancellation");
                foreach (var invalid in new[] { "", "仕分け?", "末尾 ", "末尾.", "NUL.txt", new string('a', 256) })
                {
                    box.Text = invalid;
                    Assert(!ok.Enabled && message.Text.Length > 0 && box.Text == invalid, "invalid name remains editable");
                }
                box.Text = "仕分け先";
                Assert(ok.Enabled && message.Text.Length == 0, "corrected name accepted inline");
            });
            await Until(() => RowNamed(pane, "仕分け先") >= 0, 5000, "corrected folder created");
            Assert(pane.Selection().SequenceEqual(new[]{Path.Combine(names, "仕分け先")}) &&
                pane.List.FocusedItem.Text == "仕分け先", "new folder is the only F2 target");
            Command(window, Keys.Control | Keys.Z);
            Assert(Directory.Exists(Path.Combine(names, "仕分け先")) && Directory.Exists(Path.Combine(names, "整理.v2")) &&
                !window.IsTransferring, "folder creation guards the preceding rename from Ctrl+Z");
            Command((MainWindow)pane.FindForm(), Keys.Control | Keys.Shift | Keys.N);
            var retry = pane.Controls.OfType<FolderEntryBar>().Single();
            retry.Input.Text = "仕分け先";
            retry.CreateButton.PerformClick();
            await Until(() => !retry.Busy, 5000, "duplicate folder check returned");
            Assert(retry.Input.Focused && retry.Input.SelectedText == "仕分け先" &&
                retry.Controls["nameHint"].Text.Contains("同じ名前") && retry.CreateButton.Enabled,
                "duplicate folder stays selected for correction in the same input");
            retry.Input.Text = "取り消す";
            retry.CancelButton.PerformClick();
            Assert(!Directory.Exists(Path.Combine(names, "取り消す")) && pane.List.Focused,
                "cancel leaves no new folder and returns to the original list");
            pane.Filter("写真");
            await CreateInline(pane, "新しいフォルダー", (form, box) => {
                Assert(box.SelectedText == "新しいフォルダー" && form.OpenButton.Enabled &&
                    form.CreateButton.Text == "作成" && form.OpenButton.Text == "作成して開く", "named create action and editable suggested name");
                Assert(form.AccessibleDescription == names &&
                    form.Controls.OfType<Label>().Any(label => label.Text.Contains("絞り込みを解除")),
                    "editor identifies destination and warns before clearing a filter");
            });
            await Until(() => RowNamed(pane, "新しいフォルダー") >= 0, 5000, "filtered creation");
            Assert(pane.Tab.Filter == "" && pane.List.FocusedItem.Text == "新しいフォルダー",
                "creation reveals folder excluded by old filter");
            pane.List.SelectedIndices.Clear();
            pane.List.SelectedIndices.Add(RowNamed(pane, "写真.完成.JPG"));
            pane.List.SelectedIndices.Add(RowNamed(pane, "案内"));
            var picks = pane.Selection();
            await CreateInline(pane, "新しいフォルダー (2)", (form, box) => {
                var keep = form.Controls.OfType<CheckBox>().Single();
                Assert(keep.Visible && keep.Checked && box.SelectedText == "新しいフォルダー (2)",
                    "next available name and explicit keep-selection option");
            });
            await Until(() => RowNamed(pane, "新しいフォルダー (2)") >= 0, 5000, "second folder created");
            Assert(pane.Selection().SequenceEqual(picks), "multi-file picks retained by path after insertion");
            pane.Filter("新しい");
            pane.List.SelectedIndices.Add(0);
            pane.List.SelectedIndices.Add(1);
            await CreateInline(pane, "新しいフォルダー (3)", (form, box) => {
                Assert(box.SelectedText == "新しいフォルダー (3)", "numbered names advance");
                form.Controls.OfType<CheckBox>().Single().Checked = false;
            });
            await Until(() => RowNamed(pane, "新しいフォルダー (3)") >= 0, 5000, "third folder created");
            Assert(pane.Tab.Filter == "新しい" && pane.Selection().SequenceEqual(new[]{Path.Combine(names, "新しいフォルダー (3)")}),
                "matching filter retained and unchecked option selects new folder");
            pane.Filter("");
            pane.List.SelectedIndices.Clear();
            pane.List.SelectedIndices.Add(RowNamed(pane, "写真.完成.JPG"));
            await InlineName(pane, null, (form, box) => box.Text = "無効?");
            Assert(File.Exists(Path.Combine(names, "写真.完成.JPG")), "cancel leaves original file");
            await InlineName(pane, "案内");
            var editor = pane.List;
            var input = editor.Controls.OfType<TextBox>().Single();
            await Until(() => !input.ReadOnly && editor.Controls.OfType<Label>().Single(label => label.Name == "nameHint").Text.Contains("既に"),
                        5000, "duplicate name shown in original editor");
            Assert(input.Text == "案内" && input.Focused, "duplicate rename keeps proposed name editable");
            input.Text = "写真.確定.JPG";
            SendMessage(input.Handle, 0x0100, (IntPtr)Keys.Enter, IntPtr.Zero);
            await Until(() => RowNamed(pane, "写真.確定.JPG") >= 0, 5000, "retry rename from same editor");
            Assert(File.ReadAllText(Path.Combine(names, "写真.確定.JPG")) == "写真.原本.JPG" &&
                   File.ReadAllText(Path.Combine(names, "案内")) == "README", "retry preserves both file contents");
            pane.Filter("真");
            pane.List.SelectedIndices.Clear();
            pane.List.SelectedIndices.Add(RowNamed(pane,"写真.確定.JPG"));
            await InlineName(pane, "表紙.JPG", (form, box) => {
                var hint = form.Controls.OfType<Label>().Single(l=>l.Name=="nameHint");
                box.Text="表紙.png";
                Assert(hint.Text.Contains("形式は変わりません"),"extension warning takes priority over filter hint");
                box.Text="表紙.JPG";
                Assert(hint.Text.Contains("絞り込み") && hint.Text.Contains("Esc"),"F2 warns when new name will be hidden");
            });
            await Until(() => pane.Tab.Filter=="真" && pane.List.VirtualListSize == 0 &&
                File.Exists(Path.Combine(names,"表紙.JPG")),5000,"F2 preserves filter");
            await Until(() => pane.Status.Text.Contains("該当なし"),5000,"filtered rename complete");
            window.ClearPaneFilter(pane);
            Assert(pane.Selection().SequenceEqual(new[]{Path.Combine(names,"表紙.JPG")}),"filter clear reveals renamed file");
            pane.Filter("新しい");
            pane.List.SelectedIndices.Add(0);
            await InlineName(pane, "移動候補");
            await Until(() => pane.List.VirtualListSize == 2 && !window.IsTransferring,5000,"other filtered matches");
            Assert(pane.Selection().Length == 0 && pane.Tab.Filter == "新しい","rename does not select an unrelated match");
            window.ClearPaneFilter(pane);
            Assert(pane.Selection().SequenceEqual(new[]{Path.Combine(names,"移動候補")}),
                "immediate clear finds rename among other matches");
            var probe = Directory.CreateDirectory(Path.Combine(root, "name-reveal")).FullName;
            var hidden = Directory.CreateDirectory(Path.Combine(probe, "新しいフォルダー")).FullName;
            File.SetAttributes(hidden, FileAttributes.Hidden);
            string systemFile = Path.Combine(probe, "新しいフォルダー (2)");
            File.WriteAllText(systemFile, "occupied");
            File.SetAttributes(systemFile, FileAttributes.System);
            foreach (string leaf in new[] { "候補A.txt", "候補B.txt", "候補C.txt" })
                File.WriteAllText(Path.Combine(probe, leaf), leaf);
            pane.AddTab(probe, false);
            var working = pane.Tab;
            await Until(() => pane.List.VirtualListSize == 3, 5000, "hidden naming conflicts");
            await CreateInline(pane, null, (form, box) => {
                Assert(box.SelectedText == "新しいフォルダー (3)" && File.ReadAllText(systemFile) == "occupied",
                    "folder suggestion skips hidden and system entries without displaying them");
            });
            pane.Filter("候補");
            pane.List.SelectedIndices.Add(RowNamed(pane, "候補A.txt"));
            await InlineName(pane, "確定A.txt");
            await Until(() => pane.List.VirtualListSize == 2 && working.PendingRenameReveal != null, 5000, "filtered rename pending");
            pane.AddTab(probe, true);
            var duplicate = pane.Tab;
            Assert(duplicate.PendingRenameReveal == null, "new tab does not inherit pending rename");
            pane.CloseTab(duplicate);
            await Until(() => pane.Tab == working && pane.List.VirtualListSize == 2, 5000, "back to rename source");
            window.ClearPaneFilter(pane);
            Assert(pane.Selection().SequenceEqual(new[]{Path.Combine(probe, "確定A.txt")}) &&
                working.PendingRenameReveal == null, "clearing filter after switching tabs reveals renamed item exactly once");
            pane.Filter("候補");
            pane.List.SelectedIndices.Add(RowNamed(pane, "候補B.txt"));
            await InlineName(pane, "確定B.txt");
            await Until(() => pane.List.VirtualListSize == 1 && working.PendingRenameReveal != null, 5000, "second filtered rename");
            pane.List.SelectedIndices.Add(0);
            window.ClearPaneFilter(pane);
            Assert(pane.Selection().SequenceEqual(new[]{Path.Combine(probe, "候補C.txt")}) &&
                working.PendingRenameReveal == null, "later selection wins over a hidden rename");
            pane.CloseTab(working);
            string race = Directory.CreateDirectory(Path.Combine(root, "rename-replaced")).FullName;
            string saved = Path.Combine(race, "saved.txt"), original = Path.Combine(race, "original.txt");
            File.WriteAllText(original, "first");
            pane.AddTab(race, false);
            await Until(() => pane.List.VirtualListSize == 1 && RowNamed(pane, "original.txt") == 0, 5000, "replacement fixture");
            pane.List.SelectedIndices.Add(0);
            var identity = Actions.ItemIdentity(original);
            File.Move(original, saved);
            File.WriteAllText(original, "second");
            bool refused = false;
            try { await window.RenameItemAsync(original, Path.Combine(race, "wrong.txt"), Task.FromResult(identity)); }
            catch (InvalidOperationException) { refused = true; }
            Assert(refused && File.ReadAllText(original) == "second" && File.ReadAllText(saved) == "first" &&
                   !File.Exists(Path.Combine(race, "wrong.txt")), "rename refuses a replacement at the edited path");
            await pane.ReloadAsync(false, false);
            pane.FocusFiles();
            pane.List.SelectedIndices.Clear();
            pane.List.SelectedIndices.Add(RowNamed(pane, "original.txt"));
            Command(window, Keys.F2);
            var chainEditor = pane.List.Controls.OfType<TextBox>().Single(b => b.Name == "inlineRename");
            chainEditor.Text = "saved.txt";
            SendMessage(chainEditor.Handle, 0x100, (IntPtr)Keys.Tab, (IntPtr)1);
            await Until(() => !window.IsTransferring, 5000, "Tab conflict");
            Assert(chainEditor.Focused && chainEditor.Text == "saved.txt" && File.ReadAllText(saved) == "first",
                "Tab collision keeps typed text and destination bytes");
            chainEditor.Text = "z-final.txt";
            SendMessage(chainEditor.Handle, 0x100, (IntPtr)Keys.Tab, (IntPtr)1);
            await Until(() => pane.List.Controls.OfType<TextBox>().Any(b => b.Name == "inlineRename" &&
                b.Focused && b.Text == "saved.txt" && b != chainEditor), 5000, "Tab opens old neighbour after sorting");
            var nextEditor = pane.List.Controls.OfType<TextBox>().Single(b => b.Name == "inlineRename");
            SendMessage(nextEditor.Handle, 0x100, (IntPtr)Keys.Escape, (IntPtr)1);
            Assert(File.ReadAllText(Path.Combine(race, "z-final.txt")) == "second" && File.ReadAllText(saved) == "first",
                "rename chain follows the neighbour without changing it on Escape");
            pane.CloseTab(pane.Tab);
            pane.SelectTab(oldPane);
            other.SelectTab(oldOther);
            window.ActivatePane(window.Panes[0]);
            if (failures.Count != 0) throw new Exception(String.Join(" / ", failures));
        }
    }
}
