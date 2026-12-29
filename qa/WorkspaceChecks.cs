using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Drawing;
using System.Diagnostics;

namespace TabExplorer
{
    static partial class Check
    {
        static void CheckFavoritePicker(MainWindow w)
        {
            var places = Enumerable.Range(1, 12).SelectMany(n => new[]{ "東京", "大阪", "福岡" }
                .Select(city => Path.Combine(@"C:\制作", city, "冬季", n.ToString("000"), "完成データ", "入稿用"))).ToList();
            var entries = FavoriteEntry.Describe(places);
            Assert(entries.Select(p => p.Branch).Distinct().Count() == 36 && entries[16].Branch.Contains("大阪") &&
                entries[16].Branch.Contains("006") && !entries[16].Branch.Contains("完成データ"),
                "favorite rows show distinguishing ancestors across repeated names");
            var roots = FavoriteEntry.Describe(new[]{ @"C:\", @"\\server\share", @"C:\test", @"D:\test" });
            Assert(roots[0].Name == @"C:\" && roots[1].Name == @"\\server\share" &&
                roots[2].Branch == @"C:\" && roots[3].Branch == @"D:\", "favorite labels retain drive and share roots");
            int changes = 0;
            using (var picker = new FavoritePicker(w.Font, w.Emphasis, places, () => changes++))
            {
                picker.Show(w);
                var input = picker.Controls.OfType<SearchField>().Single();
                var list = picker.Controls.OfType<ListBox>().Single();
                var path = picker.Controls.OfType<TextBox>().Single(t => t.ReadOnly);
                var buttons = picker.Controls.OfType<Button>().ToArray();
                var first = buttons.Single(b => b.Text == "先頭に表示");
                var up = buttons.Single(b => b.Text == "↑ 上へ");
                var down = buttons.Single(b => b.Text == "↓ 下へ");
                input.Text = "大阪　入稿用";
                list.SelectedIndex = 5;
                picker.Size = picker.MinimumSize;
                Assert(list.ClientRectangle.Contains(list.GetItemRectangle(5)), "favorite selection remains visible on resize");
                Assert(!list.HorizontalScrollbar && list.ClientSize.Height >= list.ItemHeight &&
                    list.Bottom <= path.Top && buttons.All(b => picker.ClientRectangle.Contains(b.Bounds) &&
                    b.Top >= path.Bottom && buttons.All(other => other == b || !other.Bounds.IntersectsWith(b.Bounds))),
                    "favorite controls fit minimum window without horizontal scrolling");
                string expected = places[16];
                Assert(list.Items.Count == 12 && path.Text == expected && first.Enabled && !up.Enabled && !down.Enabled,
                    "filtered favorites retain full path and disable ambiguous moves");
                first.PerformClick();
                Assert(picker.Visible && places[0] == expected && path.Text == expected && input.Text == "大阪　入稿用" &&
                    !first.Enabled && changes == 1, "favorite promotion retains selection and query");
                input.Clear();
                down.PerformClick();
                Assert(list.SelectedIndex == 1 && path.Text == expected && places[1] == expected && changes == 2,
                    "favorite moves keep the same registration selected");
                list.SelectedIndex = list.Items.Count - 1;
                Assert(!down.Enabled && up.Enabled, "favorite last row cannot move beyond end");
                input.Text = "missing";
                Assert(list.Items.Count == 0 && path.Text == "" && buttons.All(b => !b.Enabled || b.Text == "閉じる"),
                    "empty favorite search disables all actions except close");
                input.Clear();
                Assert(list.SelectedIndex == places.Count - 1 && path.Text == places.Last() &&
                    list.ClientRectangle.Contains(list.GetItemRectangle(list.SelectedIndex)),
                    "clearing an unsuccessful favorite search returns to the previous row");
                picker.Close();
            }
            w.Active.FocusFiles();
        }

        static void InspectWorkspaceDialog(MainWindow w, Keys shortcut, Action<Form> check)
        {
            Exception fault = null;
            bool seen = false;
            using (var timer = new System.Windows.Forms.Timer { Interval = 60 })
            {
                timer.Tick += (s,e) => {
                    var dialog = w.OwnedForms.FirstOrDefault(f => f.Visible && f.Modal);
                    if (dialog == null) return;
                    timer.Stop();
                    seen = true;
                    try { check(dialog); }
                    catch (Exception error) { fault = error; }
                    finally { dialog.Close(); }
                };
                timer.Start();
                Command(w, shortcut);
            }
            if (fault != null) throw fault;
            Assert(seen, "workspace dialog opened " + shortcut);
        }

        static void CheckSetPicker(MainWindow w)
        {
            var variants = Enumerable.Range(1, 24).Select(n => {
                var set = TabSet.Capture(w.Model, "確認 & 資料 " + n.ToString("000"));
                set.Layout = 1 + (n - 1) % 6;
                set.Active = PaneLayout.VisibleCount(set.Layout) - 1;
                return set;
            }).ToList();
            var original = w.Active.Tab;
            using (var picker = new SetPicker(w.Font, w.Emphasis, variants, null, w.Dirty))
            {
                picker.Show(w);
                var input = picker.Controls.OfType<SearchField>().Single();
                var list = picker.Controls.OfType<ListBox>().Single();
                var buttons = picker.Controls.OfType<Button>().ToArray();
                var open = buttons.Single(b => b.Text == "切り替える");
                var remove = buttons.Single(b => b.Text == "削除…");
                Assert(list.Items.Count == 24 && open.Enabled && !buttons.Single(b => b.Text == "切り替え前に戻す").Enabled,
                    "set picker populated without a previous layout");
                picker.Size = picker.MinimumSize;
                Assert(buttons.All(b => picker.ClientRectangle.Contains(b.Bounds) &&
                    buttons.All(other => other == b || !other.Bounds.IntersectsWith(b.Bounds))),
                    "set picker buttons fit minimum window");
                for (int i = 0; i < 6; ++i)
                {
                    list.SelectedIndex = i;
                    var item = variants[i];
                    Assert(picker.Controls.OfType<Label>().Any(l => l.Text.StartsWith(SetPicker.Summary(item))) &&
                        picker.Controls.OfType<Label>().Any(l => l.Text == item.Panes[item.Active].Current.Path),
                        "preview matches saved layout and active path " + item.Layout);
                }
                input.Text = "資料　023";
                Assert(list.Items.Count == 1 && list.SelectedItem == variants[22] &&
                    picker.Controls.OfType<Label>().Any(l => l.Text.Contains("非表示 16 タブ")),
                    "set filter finds matching layout and hidden tabs");
                input.Text = "missing";
                Assert(list.Items.Count == 0 && !open.Enabled && !remove.Enabled && picker.Choice == null,
                    "empty result disables switching and deleting");
                input.Text = "&";
                Assert(list.Items.Count == 24 && w.Active.Tab == original && w.Model.PreviousSet == null,
                    "preview leaves workspace unchanged and matches literal ampersand");
                Assert(list.SelectedItem == variants[22], "set picker recovers the last match after an empty result");
                picker.ClientSize = new Size(900, 600);
                list.SelectedIndex = variants.Count - 1;
                picker.Size = picker.MinimumSize;
                Assert(list.ClientRectangle.Contains(list.GetItemRectangle(list.SelectedIndex)) &&
                    list.SelectedItem == variants.Last(), "shrinking set picker keeps selected row beside its preview");
                picker.Close();
            }
            w.Active.FocusFiles();
        }

        static async Task CheckWorkspaces()
        {
            var dir = Directory.CreateDirectory(Path.Combine(root,"workspace")).FullName;
            var file = Path.Combine(dir,"session.xml");
            var model = Session.Load(file);
            model.Active = 2;
            model.Across = .42;
            for (int i=0; i<4; i++)
            {
                var pane = model.Panes[i];
                pane.Tabs.Clear();
                var folder = Directory.CreateDirectory(Path.Combine(dir,"pane"+i)).FullName;
                for (int n=0; n<16; n++)
                    pane.Tabs.Add(new FolderTab(folder) { Alias = "場所" + i + "-" + n, Pinned = n == 0,
                        Filter = n == 3 ? "*.txt" : "", TabColor = n % 9, Pictures = true });
                for (int n=0; n<8; n++) File.WriteAllBytes(Path.Combine(folder,n+".png"), SolidPng(Color.Red));
            }
            model.Save(file);
            using (var w = new MainWindow(file))
            {
                w.Show();
                w.Activate();
                await Until(() => w.Panes.All(p => p.List.VirtualListSize == 8 && p.List.LargeImageList.Images.Count >= 5),10000,"64 tabs in four loaded panes");
                var original = w.Active;
                var tabs = original.State.Tabs;
                Assert(w.DuplicateSuggestions().Count==0,"personalized duplicates are not automatically checked");
                var plain=new FolderTab(original.Tab.Path);
                var extra=new FolderTab(original.Tab.Path);
                var visited=new FolderTab(original.Tab.Path);
                visited.Back.Add(new FolderVisit(dir));
                tabs.AddRange(new[]{plain,extra,visited});
                Assert(w.DuplicateSuggestions().SetEquals(new[]{plain,extra}),"existing navigation history kept as the representative");
                extra.Selected=new[]{Path.Combine(dir,"anything")};
                Assert(w.DuplicateSuggestions().SetEquals(new[]{plain}),"selection is protected from duplicate suggestions");
                plain.ShowHidden=true;
                Assert(w.DuplicateSuggestions().Count==0,"hidden visibility distinguishes otherwise equal views");
                extra.GroupName = "午前";
                extra.GroupFolded = true;
                InspectWorkspaceDialog(w, Keys.Control | Keys.Shift | Keys.D, dialog => {
                    var list = SettingControls(dialog).OfType<ListView>().Single();
                    var grouped = list.Items.Cast<ListViewItem>().Single(i => i.Tag == extra);
                    int column = list.Columns.Cast<ColumnHeader>().Single(c => c.Text == "グループ").Index;
                    Assert(grouped.SubItems[column].Text == "午前" && grouped.ToolTipText.Contains("午前") &&
                        !w.DuplicateSuggestions().Contains(extra), "group is identified even on a selected duplicate");
                    var hidden = list.Items.Cast<ListViewItem>().Single(i => i.Tag == plain);
                    Assert(hidden.SubItems.Cast<ListViewItem.ListViewSubItem>().Any(i => i.Text == "詳細＋隠し項目"),
                        "duplicate list distinguishes hidden file display");
                });
                plain.ShowHidden=false;
                plain.Pictures=true;
                Assert(w.DuplicateSuggestions().Count==0,"different view retained when paths match");
                tabs.RemoveRange(tabs.Count-3,3);
                Command(w,Keys.Control | Keys.D);
                Assert(w.Model.Favorites.SequenceEqual(new[]{original.Tab.Path}),"Ctrl+D stores location");
                var repeatedD = Message.Create(original.List.Handle, 0x100, (IntPtr)Keys.D, (IntPtr)0x40000001);
                var shortcut = typeof(MainWindow).GetMethod("ProcessCmdKey",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                shortcut.Invoke(w, new object[] { repeatedD, Keys.Control | Keys.D });
                Assert(w.Model.Favorites.SequenceEqual(new[]{original.Tab.Path}), "holding Ctrl+D keeps new favorite");
                Command(w, Keys.Control | Keys.D);
                shortcut.Invoke(w, new object[] { repeatedD, Keys.Control | Keys.D });
                Assert(w.Model.Favorites.Count == 0, "holding Ctrl+D does not restore removed favorite");
                Command(w, Keys.Control | Keys.D);
                WithMenu(w,"場所・ドライブ", items => Assert(items.Any(x => x.Text.StartsWith("★") && x.ToolTipText.Split('\n')[0] == original.Tab.Path && x.ToolTipText.Contains("Ctrl+Enter")),"favorite listed by full path"));
                WithMenu(w,"場所・ドライブ",items=>Assert(items.Any(x=>x.Text.StartsWith("お気に入り一覧・検索…") && x.Enabled),
                    "favorite picker available after registration"));
                for(int n=1;n<=30;n++) w.Model.Favorites.Add(Path.Combine(dir, "Test & " + n, "Folder"));
                WithMenu(w,"場所・ドライブ",items=>{
                    var quick=items.Where(x=>x.Text.StartsWith("★")).ToArray();
                    Assert(quick.Length==5 && quick[1].ShortcutKeyDisplayString=="Test && 1" &&
                        quick[2].ShortcutKeyDisplayString=="Test && 2" && items.Any(x=>x.Text.Contains("31件")),
                        "favorite shortcuts bounded, same leaf names show distinct parent folders");
                });
                w.Model.Favorites.RemoveRange(1,30);
                var missing = Path.Combine(dir, "missing favorite");
                var empty = Directory.CreateDirectory(Path.Combine(dir, "empty favorite")).FullName;
                w.Model.Favorites.Add(missing);
                w.Model.Favorites.Add(empty);
                var target = w.Panes[1];
                var pinned = target.Tab;
                target.SelectTab(target.State.Tabs[2]);
                await Until(() => target.List.VirtualListSize == 8, 5000, "favorite source");
                var working = target.Tab;
                var location = working.Path;
                target.Filter("*.png");
                target.List.Items[3].Selected = true;
                var selected = target.Selection();
                await w.OpenFavorite(target, missing, false);
                await w.OpenFavorite(target, missing, true);
                Assert(target.Tab == working && target.State.Tabs.Count == 16 && working.Path == location &&
                    working.Back.Count == 0 && working.Filter == "*.png" && selected.Length != 0 &&
                    target.Selection().SequenceEqual(selected) && w.Model.Favorites.Contains(missing),
                    "missing favorite preserves source, history, registration, filter and selection");
                target.Filter("");
                target.SelectTab(pinned);
                await w.OpenFavorite(target, empty, false);
                Assert(target.Tab != pinned && target.Tab.Path == empty && target.State.Tabs[0] == pinned,
                    "empty favorite opens beside a pinned tab");
                target.CloseTab(target.Tab);
                w.Model.Favorites.Remove(missing);
                w.Model.Favorites.Remove(empty);
                original.FocusFiles();
                CheckFavoritePicker(w);
                InspectWorkspaceDialog(w, Keys.Control | Keys.Shift | Keys.S, dialog => {
                    var input = dialog.Controls.OfType<TextBox>().Single();
                    var save = Setting<Button>(dialog,"保存");
                    input.Text = new string('あ',48);
                    Assert(save.Enabled, "tab set accepts 48 characters");
                    input.AppendText("い");
                    Assert(input.MaxLength > 48 && !save.Enabled && dialog.Controls.OfType<Label>().Any(l =>
                        l.Text.Contains("49 / 48")), "long set names stay editable with a length warning");
                    input.Text = "　 ";
                    Assert(!save.Enabled, "blank set name rejected");
                    input.Text = "修正後";
                    Assert(save.Enabled, "corrected set name accepted");
                });
                CheckSetPicker(w);
                w.StoreSet("64枠");
                var set = w.Model.TabSets.Single();
                Assert(w.DuplicateGroups().Count == 4 && !w.CanRemoveTabs(new HashSet<FolderTab>{tabs[0]}),"group same paths and protect pinned tabs");
                Assert(!w.CanRemoveTabs(new HashSet<FolderTab>(tabs)), "reject empty pane");
                w.RemoveTabs(new HashSet<FolderTab>{ tabs[1], tabs[3] });
                Assert(tabs.Count == 14 && set.Panes[2].Tabs.Count == 16 && original.Tab.Pinned, "batch closes exactly checked tabs without changing preset");
                original.ReopenTab();
                Assert(tabs.Count == 15 && original.Tab.Alias == "場所2-1", "reopen a duplicate at its former position");
                w.LayoutMode(1);
                var off = w.Panes[3];
                int oldCount = off.List.LargeImageList.Images.Count;
                off.ReleaseUnusedTiles();
                int newCount = off.List.LargeImageList.Images.Count;
                Console.WriteLine("INACTIVE images_before=" + oldCount + " after=" + newCount + " tile=" + off.List.LargeImageList.ImageSize);
                Assert(oldCount >= 5 && newCount <= 3,"hidden pane releases decoded tiles");
                w.Active.ReleaseUnusedTiles();
                Assert(w.Active.List.LargeImageList.Images.Count >= 5,"visible tiles remain");
                var watch = Stopwatch.StartNew();
                WithMenu(w,"操作", items => {
                    var options = items.Single(x => x.Text == "タブセット");
                    options.ShowDropDown();
                    options.DropDownItems.OfType<ToolStripMenuItem>().Single(x => x.Text == "64枠").PerformClick();
                });
                Console.WriteLine("SET menu_and_switch_ms=" + watch.ElapsedMilliseconds);
                Assert(w.Model.Layout == 4 && w.Active == original && w.Model.Across == .42 &&
                       original.State.Tabs.Count == 16 && original.Tab.Pinned && original.State.Tabs[3].Filter == "*.txt" &&
                       original.State.Tabs[3].Alias == "場所2-3" && original.State.Tabs[3].TabColor == 3, "restore 64 tabs, pins, filters, aliases, colors and geometry");
                await Until(() => w.Panes.All(p => p.List.VirtualListSize == 8), 5000,"restored lists loaded");
                w.ApplySet(w.Model.PreviousSet);
                Assert(w.Model.Layout == 1 && w.Panes[2].State.Tabs.Count == 15,"previous workspace includes hidden panes");
                w.ApplySet(w.Model.PreviousSet);
                Assert(w.Model.Layout == 4 && w.Active == original && original.State.Tabs.Count == 16,"second switch restores live active pane");
                w.StoreSet("64枠");
                Assert(w.Model.TabSets.Count == 1,"replace only matching set");
                SettingsEdit(w, dialog => {
                    var show = Setting<CheckBox>(dialog,"下部に「使い方」を表示");
                    Assert(show.Checked && !SettingControls(dialog).OfType<CheckBox>().Any(c => c.Text.Contains("プレビュー")),
                           "only current visibility controls remain in settings");
                    show.Checked = false;
                },true);
                SettingsEdit(w,dialog=>Assert(!Setting<CheckBox>(dialog,"下部に「使い方」を表示").Checked,
                    "hidden help has no check mark"),false);
                Assert(w.Model.HideHelp && !w.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripDropDownButton>()
                    .Any(x => x.AccessibleName == "画像プレビュー"),"no preview button after applying settings");
                w.Close();
                await Until(() => w.IsDisposed,5000,"save workspace profile on close");
            }
            var saved = Session.Load(file);
            Assert(saved.HideHelp && saved.Favorites.Count == 1 && saved.PreviousSet.Layout == 1 &&
                   saved.TabSets.Count == 1 && saved.TabSets.Single().Panes.Sum(x=>x.Tabs.Count) == 64,"restart restores favorites, preferences and both setups");
            var log = Path.Combine(dir,"ui-delays.log");
            Assert(!File.Exists(log),"no delay file by default");
            File.WriteAllText(log,new string('x',262144));
            MainWindow.WriteDelay(file,"gap_ms=3001");
            Assert(File.ReadAllText(log)=="gap_ms=3001","delay log bounded");
        }
    }
}
