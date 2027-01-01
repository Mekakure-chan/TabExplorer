using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        // Open the real dropdown each time. Opening updates the active pane and clipboard commands.
        static void WithMenu(MainWindow window, string text, Action<ToolStripMenuItem[]> check)
        {
            var button = window.Controls.OfType<ToolStrip>().Single().Items
                .OfType<ToolStripDropDownButton>().Single(b => b.Text == text || b.AccessibleName == text);
            button.ShowDropDown();
            try
            {
                if (!button.DropDown.Visible) throw new Exception("Menu not visible: " + text);
                check(button.DropDownItems.OfType<ToolStripMenuItem>().ToArray());
            }
            finally { button.HideDropDown(); }
        }

        static ToolStripMenuItem FindCommand(ToolStripMenuItem[] items, string text)
        {
            var direct = items.SingleOrDefault(i => i.Text == text);
            if (direct != null) return direct;
            var group = items.Single(i => (i.Text == "タブの操作" || i.Text == "選択" || i.Text == "編集" || i.Text == "枠を切り替える") &&
                i.DropDownItems.OfType<ToolStripMenuItem>().Any(x => x.Text == text));
            group.ShowDropDown();
            return group.DropDownItems.OfType<ToolStripMenuItem>().Single(i => i.Text == text);
        }

        static void ChooseMenu(MainWindow w, string menu, string text)
        {
            WithMenu(w, menu, items => {
                var item = FindCommand(items, text);
                if (!item.Enabled) throw new Exception("Command disabled: " + text);
                item.PerformClick();
            });
        }

        static T Setting<T>(Control root, string text) where T : Control
        {
            return SettingControls(root).OfType<T>().Single(c=>c.Text==text && c.Visible);
        }
        static System.Collections.Generic.IEnumerable<Control> SettingControls(Control root)
        {
            foreach (Control c in root.Controls)
            {
                yield return c;
                foreach (var child in SettingControls(c)) yield return child;
            }
        }
        static void SettingsEdit(MainWindow owner, Action<SettingsDialog> edit, bool confirm)
        {
            Exception failure = null;
            using (var dialog = new SettingsDialog(owner))
            {
                dialog.Shown += (s,e) => {
                    try
                    {
                        edit(dialog);
                        var button = (Button)(confirm ? dialog.AcceptButton : dialog.CancelButton);
                        if (!button.Enabled) throw new Exception("disabled settings button " + button.Text);
                        button.PerformClick();
                    }
                    catch(Exception error)
                    {
                        failure = error;
                        dialog.DialogResult = DialogResult.Cancel;
                    }
                };
                var result = dialog.ShowDialog(owner);
                if (failure != null) throw failure;
                Assert(result==(confirm ? DialogResult.OK : DialogResult.Cancel),"settings dialog exits as requested");
            }
        }

        static async Task CheckDriveAndContext(MainWindow w, Pane p)
        {
            var effect = typeof(Pane).GetMethod("Effect", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic);
            const string dropFolder = @"X:\to";
            const DragDropEffects both = DragDropEffects.Copy | DragDropEffects.Move;
            Func<string[], int, DragDropEffects, DragDropEffects> drop = (files, keys, allowed) =>
                (DragDropEffects)effect.Invoke(p,new object[] {
                    new DragEventArgs(new DataObject(),keys,0,0,allowed,DragDropEffects.None),files,dropFolder});
            var other = new[]{@"Y:\from\one"};
            var same = new[]{@"X:\from\one"};
            Assert(!w.Model.MoveAcrossDrives && drop(other,0,both)==DragDropEffects.Copy &&
                drop(same,0,both)==DragDropEffects.Move,"legacy default copy across drives and move within drive");
            const DragDropEffects links = both | DragDropEffects.Link;
            Assert(drop(same,2,DragDropEffects.Link)==DragDropEffects.Link &&
                drop(new[]{Path.Combine(dropFolder, "sample.png")},2,DragDropEffects.Move)==DragDropEffects.None &&
                drop(new[]{dropFolder},2,links)==DragDropEffects.None,
                "right drag cannot bypass transfer restrictions");
            Assert(drop(same,32,links)==DragDropEffects.Link && drop(other,12,links)==DragDropEffects.Link &&
                drop(same,32,both)==DragDropEffects.None && drop(other,12,both)==DragDropEffects.None,
                "shortcut drop respects modifiers and allowed effects");
            Assert(drop(other,4,both)==DragDropEffects.Move && drop(other,4,DragDropEffects.Copy)==DragDropEffects.None,
                "explicit Shift cannot bypass source restrictions");
            Assert(w.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripDropDownButton>().Any(i => i.Text == "場所") &&
                Setting<Button>(w, "ドライブ容量").Visible, "location and capacity use different labels");
            var prompt = w.Controls.OfType<Button>().Single(b => b.Text == "ここで高画質化");
            w.BeginImageDrag(new[] { new Entry { Path = "notes.txt" } });
            Assert(!prompt.Visible, "no enhancement on unrelated file drag");
            var album = new Entry { Path = "Album.jpg", Folder = true };
            var picture = new Entry { Path = "example.WEBP" };
            w.BeginImageDrag(new[] { album });
            Assert(!prompt.Visible, "image extension on directory does not advertise enhancement");
            Assert(MainWindow.ImageInputs(new[] { album, picture }).SequenceEqual(new[] { picture.Path }),
                "enhancement excludes directories from mixed selection");
            w.BeginImageDrag(new[] { picture });
            Assert(prompt.Visible && w.ClientRectangle.Contains(prompt.Bounds), "image drag reveals the enhancement target");
            w.EndImageDrag();
            Assert(!prompt.Visible, "image hint disappears on drag end");
            Assert(ThumbnailCache.UsageSize(512) == "512 B" &&
                   ThumbnailCache.UsageSize(4096).EndsWith(" KB") &&
                   ThumbnailCache.UsageSize(1048576).EndsWith(" MB"), "small cache usage stays visible");
            var oldCache = w.Model.Cache;
            SettingsEdit(w,dialog => {
                Assert(Setting<RadioButton>(dialog,"コピーする（元を残す）").Checked &&
                    !((Button)dialog.AcceptButton).Enabled,"copy is default and unchanged save is disabled");
                Assert(Setting<Button>(dialog, "基本の使い方").Visible, "guide remains reachable from settings");
                var badge = SettingControls(dialog).OfType<PictureBox>().Single(c => c.Visible && c.AccessibleRole == AccessibleRole.PushButton);
                var author = Setting<RadioButton>(dialog,"作成者情報");
                Assert(badge.Image != null && badge.Width > 0 && badge.Top >= author.Bottom &&
                       badge.Bottom <= badge.Parent.ClientSize.Height && ((Bitmap)badge.Image).GetPixel(0,0).A == 0,
                       "embedded badge fits under settings navigation and has a clear background");
                var updates = Setting<RadioButton>(dialog,"アップデート");
                updates.PerformClick();
                Assert(Setting<Button>(dialog, "更新を確認").Visible && !((Button)dialog.AcceptButton).Enabled &&
                    updates.Bottom <= author.Top, "manual updates reachable without editing preferences");
                author.PerformClick();
                Assert(Setting<Label>(dialog,"ぷりん").Visible && !((Button)dialog.AcceptButton).Enabled,
                       "author is visible without changing preferences");
                Assert((string)Setting<LinkLabel>(dialog,"mekakure-works-portal.pages.dev").Links[0].LinkData ==
                       "https://mekakure-works-portal.pages.dev/#top" &&
                       (string)Setting<LinkLabel>(dialog,"@Pudding_tei").Links[0].LinkData == "https://x.com/Pudding_tei",
                       "author links target the portal and X profile");
                Setting<RadioButton>(dialog,"基本設定").PerformClick();
                Setting<RadioButton>(dialog,"移動する（元を残さない）").PerformClick();
                Setting<RadioButton>(dialog,"画像の高画質化").PerformClick();
                Setting<RadioButton>(dialog,"4倍").PerformClick();
                Setting<RadioButton>(dialog,"WebP").PerformClick();
                Setting<RadioButton>(dialog,"管理と診断").PerformClick();
                Assert(SettingControls(dialog).OfType<LocationLabel>().Single(c => c.Visible).Text == w.Active.Tab.Path &&
                    Setting<Button>(dialog,"基本の使い方").Visible, "maintenance identifies the target and keeps guide access");
                Setting<RadioButton>(dialog,"サムネイル").PerformClick();
                var limits = SettingControls(dialog).OfType<NumericUpDown>().ToArray();
                var diskEdit = limits.Single(f => f.ThousandsSeparator).Controls.OfType<TextBox>().Single();
                var ramEdit = limits.Single(f => !f.ThousandsSeparator).Controls.OfType<TextBox>().Single();
                var accept = (Button)dialog.AcceptButton;
                ramEdit.Focus();
                ramEdit.Text = "999";
                Assert(!accept.Enabled && SettingControls(dialog).OfType<Label>().Any(l =>
                    l.Visible && l.Text.Contains("メモリ上限") && l.Text.Contains("512")),
                    "invalid cache draft explains the range and blocks other pages from saving");
                Setting<RadioButton>(dialog,"基本設定").PerformClick();
                Assert(!accept.Enabled && ramEdit.Text == "999", "page change preserves invalid memory draft");
                Setting<RadioButton>(dialog,"サムネイル").PerformClick();
                ramEdit.Text = "";
                Assert(!accept.Enabled, "empty cache budget cannot be saved");
                ramEdit.Text = "16";
                Assert(accept.Enabled, "minimum memory budget is valid");
                ramEdit.Text = "512";
                diskEdit.Text = "32769";
                Assert(!accept.Enabled, "reject disk budget above maximum");
                diskEdit.Text = "32768";
                Assert(accept.Enabled && w.Model.Cache == oldCache && oldCache.MemoryMB != 512,
                    "corrected maximum budgets remain a draft until save");
                Setting<Button>(dialog,"現在の場所を追加").PerformClick();
                Setting<Button>(dialog,"現在の場所を追加").PerformClick();
                Assert(SettingControls(dialog).OfType<ListBox>().Single().Items.Count == 1,
                    "repeated exclusion is deduplicated");
                Setting<Button>(dialog,"除外を解除").PerformClick();
                Setting<RadioButton>(dialog,"基本設定").PerformClick();
                Assert(Setting<RadioButton>(dialog,"移動する（元を残さない）").Checked &&
                    !w.Model.MoveAcrossDrives && w.Model.SumiScale == 2,"draft retained without early apply");
            },false);
            Assert(!w.Model.MoveAcrossDrives && w.Model.SumiScale==2 && w.Model.SumiType=="png" &&
                   w.Model.Cache.Excluded.Length==0,"cancel discards all pending pages");
            SettingsEdit(w,dialog=>Setting<RadioButton>(dialog,"移動する（元を残さない）").PerformClick(),true);
            Assert(w.Model.Cache==oldCache,"general setting does not reconfigure cache");
            Assert(w.Model.MoveAcrossDrives && drop(other,0,both)==DragDropEffects.Move &&
                drop(same,0,both)==DragDropEffects.Move && drop(other,8,both)==DragDropEffects.Copy,
                "configured move leaves same-drive move and Ctrl copy");
            Assert(drop(other,0,DragDropEffects.Copy)==DragDropEffects.Copy &&
                drop(other,8,DragDropEffects.Move)==DragDropEffects.None,
                "copy-only source protected and explicit Ctrl never moves");
            Assert(drop(new[]{other[0],"invalid"},0,both)==DragDropEffects.None &&
                drop(new[]{@"X:\to\item"},0,both)==DragDropEffects.None &&
                drop(new[]{@"X:\to"},0,both)==DragDropEffects.None,"reject invalid mixed or recursive and same-folder drops");
            WithMenu(w,"表示形式",items=>Assert(!items.Any(i=>i.Text.Contains("設定")) &&
                items.Any(i=>i.Text=="サムネイルを再作成"), "view keeps current-tab commands only"));
            SettingsEdit(w,dialog=>{
                Assert(Setting<RadioButton>(dialog,"移動する（元を残さない）").Checked, "reopen shows move choice");
                Setting<RadioButton>(dialog,"コピーする（元を残す）").PerformClick();
            },true);
            Assert(!w.Model.MoveAcrossDrives && drop(other,0,both)==DragDropEffects.Copy,"return to default via settings");
            p.List.SelectedIndices.Add(0);
            p.List.SelectedIndices.Add(1);
            p.ContextAt(p.List.PointToScreen(new Point(20,30)));
            await Until(()=>VisiblePopup(w)!=null,2000,"multiple image menu");
            var popup=VisiblePopup(w);
            var commands=popup.Items.OfType<ToolStripMenuItem>().ToArray();
            Assert(commands[0].Text.Contains("見比べる") && !commands.Any(i=>i.Text=="名前の変更") &&
                   commands.Any(i=>i.Text=="プロパティ") && commands.Count(i=>i.Text=="Windows のメニュー…")==1 &&
                   commands.Any(i=>i.Text=="パスをコピー") &&
                   commands.Any(i=>i.Text=="このタブに新しいフォルダー" && i.Enabled),
                   "multiple images offer comparison and direct Windows commands without single-item actions");
            var zip = new Entry {Path="資料 & 写真.ZIP"};
            Assert(MainWindow.ArchiveSelection(new[]{zip}) &&
                   MainWindow.ArchiveSelection(new[]{zip, new Entry{Path="a.Rar"}, new Entry{Path="b.7z"},
                       new Entry{Path="c.7Z.001"}, new Entry{Path="d.tar.gz"}}),
                   "right click prioritizes extractor commands for one or multiple archives");
            Assert(!MainWindow.ArchiveSelection(new Entry[0]) &&
                   !MainWindow.ArchiveSelection(new[]{new Entry{Path="a.zip",Folder=true}}) &&
                   !MainWindow.ArchiveSelection(new[]{zip,new Entry{Path="a.zip.txt"}}) &&
                   !MainWindow.ArchiveSelection(new[]{new Entry{Path="photo.001"}}),
                   "folders, mixed selections and unrelated numbered files keep the app menu");
            Assert(!commands.Any(i=>i.Text=="別の枠へ移動" || i.Text=="別の枠へコピー") &&
                   commands.Any(i=>i.Text=="コピー") && commands.Any(i=>i.Text=="切り取り"),
                   "selection context keeps clipboard commands without pane submenus");
            var aliases = w.Panes.Select(pane=>pane.Tab.Alias).ToArray();
            try
            {
                foreach (var pane in w.Panes) pane.Tab.Alias = "A&B";
                Assert(Enumerable.Range(1,3).All(i => w.ContextDestination(i).Contains("A&&B") &&
                    w.ContextDestination(i).EndsWith(w.Panes[i].Tab.FolderName)), "duplicate aliases distinguish target paths and escape ampersands");
            }
            finally { for (int i=0; i<w.Panes.Length; i++) w.Panes[i].Tab.Alias = aliases[i]; }
            p.List.SelectedIndices.Clear();
            p.List.SelectedIndices.Add(2);
            commands.Single(i=>i.Text.Contains("見比べる")).PerformClick();
            if(!popup.IsDisposed)popup.Close();
            await Until(()=>popup.IsDisposed,2000,"dismiss stale menu");
            Assert(w.OwnedForms.Length==0 && !w.IsTransferring && p.Selection().Single().EndsWith("c.txt"),
                    "stale context command cannot act on a new selection");
            p.List.SelectedIndices.Clear();
        }

        static void CheckTransferPreview(MainWindow owner)
        {
            var inbox = new FolderTab(Path.Combine(root, "受信", "作業中"));
            var outbox = new FolderTab(Path.Combine(root, "納品先", "作業中"));
            var peer = new FolderTab(Path.Combine(root, "受信", "作業中"));
            Assert(MainWindow.ContextTitle(inbox, new[] { peer, inbox }) == "作業中" &&
                MainWindow.ContextTitle(outbox, new[] { inbox, outbox, peer }) == "納品先 › 作業中",
                "context appears only for distinct paths with the same visible title");
            var deep = new FolderTab(Path.Combine(root, "冬", "受信", "作業中"));
            var other = new FolderTab(Path.Combine(root, "春", "受信", "作業中"));
            Assert(MainWindow.ContextTitle(deep, new[] { deep, other }) == @"冬\受信 › 作業中",
                "matching immediate parents use enough path segments to distinguish them");
            var receipt = new MoveReceipt(4);
            receipt.Record(0, Path.Combine(outbox.Path, "renamed.txt"));
            receipt.BeginMerge(1);
            receipt.Record(1, Path.Combine(outbox.Path, "combined", "child.txt"));
            receipt.Record(3, Path.Combine(outbox.Path, "next.txt"));
            var visit = MainWindow.MovedVisit(receipt, 4, outbox.Path);
            Assert(visit.Selected.SequenceEqual(new[] { receipt.DestinationAt(0), receipt.DestinationAt(3) }) &&
                visit.Anchor == visit.Selected[0] && visit.FocusedPath == visit.Anchor,
                "move reveal uses actual destinations and excludes skipped and merged items");
            Assert(MainWindow.MovedVisit(receipt, 4, inbox.Path) == null, "no reveal in a different folder");

            var plain = new Entry { Name = "new", Folder = true };
            var merge = new Entry { Name = "Travel", Folder = true };
            var file = new Entry { Name = "notes.txt" };
            var mismatch = new Entry { Name = "album", Folder = true };
            var selected = new[] { plain, merge, file, mismatch };
            var listing = new[] { new Entry { Name = "TRAVEL", Folder = true }, file, new Entry { Name = "album" } };
            var review = new TransferItems(selected, new[] { listing, listing });
            Assert(review.Folders == 3 && review.Merges == 1 && review.Files == 1 && review.Different == 1,
                "transfer review separates merges, files and type conflicts without double counting panes");
            Assert(review.Rows.SequenceEqual(new[] { merge, file, mismatch, plain }) && selected[0] == plain,
                "name matches appear first without changing shell order");
            var unknown = new TransferItems(selected, new Entry[0][]);
            Assert(!unknown.HasListing && unknown.Summary().Contains("未確認") && !unknown.SameConflicts(review),
                "unopened destination is not presented as checked");
            var revised = new TransferItems(selected, new[] { listing.Concat(new[]{new Entry { Name = "extra" }}).ToArray() });
            Assert(review.SameConflicts(revised), "unrelated updates preserve the approval");
            var changed = new TransferItems(selected, new[] { new[] { merge, file, mismatch } });
            Assert(!review.SameConflicts(changed), "changed file type invalidates the approval");
            var replaced = new TransferItems(selected, new[] { new[] { plain, file, listing[2] } });
            Assert(!review.SameConflicts(replaced), "same count with a different conflict invalidates the approval");
            using (var dialog = new TransferReview(owner.Font, owner.Emphasis, review, false, "A&B", @"C:\A", "C&D", @"C:\D"))
            {
                dialog.Shown += (s,e) => dialog.BeginInvoke((Action)(() => {
                    var list = dialog.Controls.OfType<ListView>().Single();
                    Assert(((Button)dialog.CancelButton).Focused && dialog.AcceptButton == null, "review defaults to cancel");
                    Assert(list.VirtualListSize == 4 && list.Items[0].SubItems[2].Text.Contains("結合") &&
                        list.Items[1].SubItems[2].Text.Contains("同名ファイル") && list.Items[2].SubItems[2].Text.Contains("種類"),
                        "transfer list marks each conflict by type");
                    Assert(dialog.Controls.OfType<TextBox>().Count(t => t.ReadOnly) == 2 &&
                        dialog.Controls.OfType<Label>().Any(l => l.Text.Contains("A&B") && !l.UseMnemonic),
                        "confirmation preserves paths and ampersands");
                    ((Button)dialog.CancelButton).PerformClick();
                }));
                Assert(dialog.ShowDialog(owner) == DialogResult.Cancel, "cancel transfer approval without file operations");
            }
        }

        static async Task CheckMenus()
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "commands")).FullName;
            var file = Path.Combine(dir, "session.xml");
            var saved = Session.Load(file);
            saved.Layout = 4;
            saved.Active = 0;
            for (int i = 0; i < 4; i++)
            {
                var pane = saved.Panes[i];
                pane.Tabs.Clear();
                pane.Tabs.Add(new FolderTab(Directory.CreateDirectory(Path.Combine(dir, i.ToString())).FullName));
            }
            string source = saved.Panes[0].Current.Path;
            File.WriteAllBytes(Path.Combine(source, "a.png"), SolidPng(Color.Red));
            File.WriteAllBytes(Path.Combine(source, "b.png"), SolidPng(Color.Blue));
            File.WriteAllText(Path.Combine(source, "c.txt"), "test");
            string mixed = saved.Panes[2].Current.Path;
            string childFolder = Directory.CreateDirectory(Path.Combine(mixed, "資料")).FullName;
            File.WriteAllText(Path.Combine(mixed, "sample.txt"), "sample");
            saved.Save(file);
            using (var w = new MainWindow(file))
            {
                w.Show();
                w.Activate();
                var p = w.Panes[0];
                var dest = w.Panes[1];
                await Until(() => p.List.VirtualListSize == 3, 5000, "menu fixture");
                p.FocusFiles();
                var browser = w.Panes[2];
                await Until(() => browser.List.VirtualListSize == 2, 5000, "folder and file menu fixture");
                browser.FocusFiles();
                browser.List.SelectedIndices.Add(0);
                browser.ContextAt(browser.List.PointToScreen(new Point(30,35)));
                await Until(() => VisiblePopup(w) != null, 2000, "single folder menu");
                var singleFolder = VisiblePopup(w);
                Assert(new[]{"開く","別タブで開く","パスをコピー","Windows のメニュー…"}.All(label =>
                    singleFolder.Items.OfType<ToolStripMenuItem>().Count(item => item.Enabled && item.Text == label) == 1),
                    "open and copy path accessible directly for folders");
                Assert(singleFolder.Items[0].Text=="開く" &&
                    !singleFolder.Items.OfType<ToolStripMenuItem>().Any(i=>i.Text=="別の枠へコピー" || i.Text=="別の枠へ移動"),
                    "folder context begins with open and omits pane submenus");
                singleFolder.Close();
                await Until(() => singleFolder.IsDisposed, 2000, "single folder popup disposed");
                browser.List.SelectedIndices.Add(1);
                const string onlyFolder = "フォルダー 1 個だけを別タブで開く";
                WithMenu(w,"操作", items => Assert(items.Any(i => i.Text == onlyFolder && i.Available && i.Enabled),
                    "mixed selection operations label specifies folders only"));
                browser.ContextAt(browser.List.PointToScreen(new Point(30,35)));
                await Until(() => VisiblePopup(w) != null, 2000, "mixed context menu");
                var mixedMenu = VisiblePopup(w);
                mixedMenu.Items.OfType<ToolStripMenuItem>().Single(i=>i.Text==onlyFolder).PerformClick();
                if (!mixedMenu.IsDisposed) mixedMenu.Close();
                await Until(() => browser.Tab.Path == childFolder && browser.State.Tabs.Count == 2, 3000,
                    "mixed context opens only the selected folder");
                browser.CloseTab(browser.Tab);
                await Until(() => browser.Tab.Path == mixed && browser.List.VirtualListSize == 2, 5000, "mixed source restored");
                p.FocusFiles();
                await CheckDriveAndContext(w,p);
                CheckTransferPreview(w);
                Assert(SearchTerms.NameFilter("?.txt")("𠮷.txt") && SearchTerms.NameFilter("星?.txt")("星🌙.txt") &&
                       !SearchTerms.NameFilter("??.txt")("𠮷.txt"), "single wildcard counts a supplementary character once");
                Assert(SearchTerms.NameFilter("?.txt")("a\u0301.txt") && !SearchTerms.NameFilter("??.txt")("a\u0301.txt") &&
                       SearchTerms.NameFilter("*?b.txt")("𠮷か\u3099b.txt") && !SearchTerms.NameFilter("*??.txt")("a\u0301.txt"),
                       "single wildcard and star retries respect combining marks");
                Assert(SearchTerms.NameFilter("春\t*.jpg ； *.png ; *.webp")("春.webp") &&
                       !SearchTerms.NameFilter("春\t*.jpg ； *.png ; *.webp")("夏.webp"),
                       "spaces on either side of extension separators and tab-delimited terms");
                Assert(SearchTerms.NameFilter("春　*.jpg; *.png；*.webp")("春01.PNG") &&
                       SearchTerms.NameFilter("春　*.jpg; *.png；*.webp")("春.webp") &&
                       !SearchTerms.NameFilter("春 *.jpg;*.png")("夏.jpg") &&
                       !SearchTerms.NameFilter("*.jpg;*.png")("春.jpg.bak") &&
                       SearchTerms.NameFilter("A;B")("A;B.txt") && !SearchTerms.NameFilter("A;B")("A.txt"),
                       "extension alternatives retain AND and literal semicolons");
                Assert(SearchTerms.NameFilter("　JpG 春　")("春の旅行.jpg") &&
                    !SearchTerms.NameFilter("春 JPG")("春の旅行.png"), "full width whitespace and AND across filename");
                Assert(SearchTerms.NameFilter("\"A B\"")("1 A B.jpg") &&
                    !SearchTerms.NameFilter("\"A B\"")("A -- B.jpg"), "quotes preserve literal filename spaces");
                Assert(SearchTerms.NameFilter("*.JPG 01")("img_0102.jpg") &&
                    !SearchTerms.NameFilter("*.jpg")("img.jpg.bak") &&
                    SearchTerms.NameFilter("a*?b*.png")("a12b3.png") &&
                    !SearchTerms.NameFilter("a?b.png")("ab.png"), "extension and character wildcard matching");
                p.Filter("*.PNG");
                Assert(p.List.VirtualListSize == 2 && dest.Tab.Filter == "", "extension filter excludes text files and stays local");
                p.Filter("b　*.png");
                Assert(p.List.VirtualListSize == 1 && p.List.Items[0].Text == "b.png", "combine keyword with extension");
                p.Filter("");
                WithMenu(w, "操作", items => {
                    Assert(!items.Single(x=>x.Text=="別タブで開く").Enabled &&
                        items.Where(i => i.Available).Select(i => i.Text).SequenceEqual(new[]{
                            "新しいフォルダー", "編集", "選択", "タブの操作", "タブセット", "移動履歴" }),
                        "six commands without selection, no unavailable transfer group");
                    Assert(!items.Single(i=>i.Text=="基本の使い方").Available &&
                        items.Single(i=>i.Text=="編集").DropDownItems.OfType<ToolStripMenuItem>()
                            .Where(i=>i.Available).Select(i=>i.Text).SequenceEqual(new[]{"貼り付け","パスをコピー"}),
                        "no duplicate help or selection-only edits when idle");
                });
                w.Model.HideHelp = true;
                WithMenu(w, "操作", items => Assert(items.Single(i=>i.Text=="基本の使い方").Available,
                    "help stays accessible when footer shortcut is hidden"));
                w.Model.HideHelp = false;
                ChooseMenu(w, "操作", "タブをピン留め");
                WithMenu(w, "操作", items => Assert(p.Tab.Pinned && !FindCommand(items,"タブを閉じる").Enabled,
                    "pin command disables close"));
                ChooseMenu(w, "操作", "ピン留めを解除");
                Assert(!p.Tab.Pinned, "unpin from menu");
                Action<string> op = name => ChooseMenu(w, "操作", name);
                Action<string> view = name => ChooseMenu(w, "表示形式", name);
                Action<string> split = name => ChooseMenu(w, "分割", name);
                Func<string, bool> enabled = name => {
                    bool value = false;
                    WithMenu(w, "操作", items => value = FindCommand(items, name).Enabled);
                    return value;
                };
                Command(w,Keys.Alt | Keys.D4);
                Assert(w.Active==w.Panes[3],"Alt+4 targets the fourth pane");
                Command(w,Keys.Alt | Keys.D1);
                Assert(w.Active==p,"Alt+1 returns to first pane");
                var original = p.Tab;
                var propPaths = new[]{ Path.Combine(root, "two", "same.txt"), Path.Combine(root, "one", "same.txt") };
                Assert(MainWindow.PropertySelectionKey(propPaths) == MainWindow.PropertySelectionKey(propPaths.Reverse().ToArray()) &&
                    propPaths[0] == Path.Combine(root, "two", "same.txt"), "same property selection in either order preserves shell order");
                Assert(MainWindow.PropertySelectionKey(propPaths.Take(1).ToArray()) != MainWindow.PropertySelectionKey(propPaths.Skip(1).ToArray()) &&
                    MainWindow.PropertySelectionKey(propPaths) != MainWindow.PropertySelectionKey(propPaths.Take(1).ToArray()),
                    "properties distinguish folders and selection sizes");
                var prefixRows = new[]{ new Entry { Name = "旅行.png" }, new Entry { Name = "Draft" }, new Entry { Name = "旅行記" } };
                Assert(Pane.PrefixIndex(prefixRows, "旅行", 1) == 2 && Pane.PrefixIndex(prefixRows, "旅行.", 2) == 0 &&
                       Pane.PrefixIndex(prefixRows, "dr", 2) == 1, "prefix Japanese, case and wrap");
                var wideRows = new[] { new Entry { Name = "Ｚｏｏ.txt" }, new Entry { Name = "カメラ" },
                    new Entry { Name = "ｶﾒﾗ２" }, new Entry { Name = "Zoo" } };
                Assert(Pane.PrefixIndex(wideRows,"zO",0)==0 && Pane.PrefixIndex(wideRows,"Ｚ",1)==3,
                    "type ahead matches both widths in display order");
                Assert(Pane.PrefixIndex(wideRows,"かめ",0)==1 && Pane.PrefixIndex(wideRows,"カメラ2",3)==2,
                    "type ahead matches hiragana and half width katakana across wrap");
                Assert(Pane.PrefixIndex(wideRows,"が",0)==-1 && Pane.PrefixIndex(wideRows,"メラ",0)==-1,
                    "type ahead keeps voicing and prefix boundary");
                Assert(Pane.PrefixIndex(prefixRows, "aft", 0) == -1 && Pane.PrefixIndex(prefixRows, "", 1) == -1 &&
                       Pane.PrefixIndex(new Entry[0], "a", -1) == -1, "prefix misses and empty list");
                Assert(!enabled("別の枠へコピー") && !enabled("次の選択項目"), "no review or pane copy without selection");
                p.List.SelectedIndices.Clear();
                p.List.SelectedIndices.Add(1);
                var reviewed = p.RecycleSelection();
                Assert(reviewed.Length == 1 && reviewed[0].Name == "b.png" && p.StillSelected(reviewed),
                    "unchanged recycle selection accepted");
                var restorePath = Path.Combine(source, "unused.txt");
                Assert(Actions.MissingFromExistingFolder(restorePath) &&
                    !Actions.MissingFromExistingFolder(reviewed[0].Path) && !Actions.MissingFromExistingFolder(childFolder),
                    "undo accepts a free name but never an existing file or directory");
                Assert(!Actions.MissingFromExistingFolder(Path.Combine(restorePath, "lost.txt")),
                    "undo does not recreate a missing parent");
                Assert(!enabled("削除を元に戻す"), "no undo command before the first recycle");
                var folderEntry = new Entry { Folder = true };
                Assert(!RecycleReview.Required(reviewed) && reviewed[0].MatchesRecycleFile(reviewed[0].Path),
                    "single listed file goes directly to recycle bin");
                Assert(RecycleReview.Required(new[]{folderEntry}) &&
                       RecycleReview.Required(new[]{reviewed[0], folderEntry}) &&
                       RecycleReview.Required(new[]{reviewed[0], new Entry()}),
                    "folder, mixed selection and multiple files require review");
                string changed = Path.Combine(root, "recycle-changed.txt");
                File.WriteAllText(changed, "old");
                var snapshot = Entry.From(new FileInfo(changed));
                File.WriteAllText(changed, "new content");
                Assert(!snapshot.MatchesRecycleFile(changed), "changed file cannot bypass the selection check");
                File.Delete(changed);
                Directory.CreateDirectory(changed);
                Assert(!snapshot.MatchesRecycleFile(changed), "replacement folder cannot bypass review");
                string common = "年末特集_同一案件_正式提出用データ_関係者確認済み_改訂後_最終_";
                var numbered = new[] { new Entry { Name = common + "01.txt", Kind = "TXT" },
                                       new Entry { Name = common + "02.txt", Kind = "TXT" } };
                using (var review = new RecycleReview(w.Font, p.Tab.Path, numbered))
                {
                    review.Show(w);
                    try
                    {
                        var rows = review.Controls.OfType<ListView>().Single();
                        rows.Columns[0].Width = 180;
                        Assert(rows.Items[0].Text.EndsWith("01.txt") && rows.Items[1].Text.EndsWith("02.txt") &&
                               rows.Items[0].Text.Contains("…") && rows.Items[1].ToolTipText == numbered[1].Name,
                               "recycle review distinguishes long names and keeps the original in tooltips");
                        rows.SelectedIndices.Add(1);
                        Assert(review.Controls.OfType<TextBox>().Any(t => t.Text == numbered[1].Name) &&
                               review.AcceptButton == review.CancelButton,
                               "review shows full selected name and keeps cancellation as the default");
                    }
                    finally { review.Close(); }
                }
                using (var review = new RecycleReview(w.Font, p.Tab.Path, reviewed))
                {
                    review.Shown += (sender,args) => review.BeginInvoke((Action)(() => {
                        var confirm = review.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>()
                            .Single(button => button.DialogResult == DialogResult.OK);
                        confirm.PerformClick();
                    }));
                    Assert(review.ShowDialog(w) == DialogResult.OK, "explicit recycle button returns OK without invoking shell in test");
                }
                op("選択を反転");
                WithMenu(w, "操作", items => {
                    var copy = items.Single(i => i.Text == "別の枠へコピー");
                    copy.ShowDropDown();
                    var targets = copy.DropDownItems.OfType<ToolStripMenuItem>().Where(i => i.Available).ToArray();
                    Assert(targets.Length == 3 && targets.All(i => i.Enabled) && targets[0].ToolTipText == dest.Tab.Path &&
                        targets[0].ShortcutKeyDisplayString == "Ctrl+Alt+2", "pane copy exposes other live destinations");
                });
                var originalAliases = w.Panes.Select(pane => pane.Tab.Alias).ToArray();
                try
                {
                    foreach (var pane in w.Panes) pane.Tab.Alias = "保存先";
                    WithMenu(w, "操作", items => {
                        var copy = items.Single(i => i.Text == "別の枠へコピー");
                        copy.ShowDropDown();
                        Assert(copy.DropDownItems.OfType<ToolStripMenuItem>().Where(i => i.Available)
                            .Select(i => i.Text).SequenceEqual(Enumerable.Range(1,3).Select(w.ContextDestination)),
                            "operations copy uses the same disambiguated labels as right click");
                    });
                }
                finally { for (int i=0; i<w.Panes.Length; i++) w.Panes[i].Tab.Alias = originalAliases[i]; }
                p.List.Items[1].Focused = true;
                Command(w, Keys.F7);
                Assert(p.List.FocusedItem.Index == 2 && p.Status.Text.Contains("2 / 2"), "F7 from unselected row");
                Command(w, Keys.F7 | Keys.Shift);
                Assert(p.List.FocusedItem.Index == 0 && p.Status.Text.Contains("1 / 2"), "Shift F7 reverse with position");
                Assert(!p.StillSelected(reviewed), "changed selection invalidates recycle review");
                Assert(p.List.SelectedIndices.Cast<int>().SequenceEqual(new[]{0,2}), "invert menu selects complement");
                op("選択を反転");
                Assert(p.List.SelectedIndices.Cast<int>().SequenceEqual(new[]{1}), "invert twice restores original selection");
                WithMenu(w,"操作",items => Assert(items.Count(i=>i.Available) == 8 && items.Single(i=>i.Text=="編集").Available && !items.Any(i => i.Text == "設定") && !items.Any(i => i.Text == "プロパティ" ||
                    i.Text == "開いているタブを検索") && items.Any(i => i.Text == "タブの操作"), "compact operations menu without duplicate actions"));
                WithMenu(w,"並べ替え",choices=>{
                    Assert(choices.Length==8 && choices[0].Checked,"eight sort orders and current indicator");
                    choices[3].PerformClick();
                });
                Assert(p.Tab.SortColumn==1 && p.Tab.Descending && Path.GetFileName(p.Selection().Single())=="b.png",
                       "date sort retains selected file");
                p.SortRows(0,false);
                p.List.SelectedIndices.Clear();
                Assert(!enabled("閉じたタブを戻す"), "menu starts with no closed tabs");
                op("新しいタブ");
                var opened = p.Tab;
                Assert(p.PreviousTab == original && enabled("直前のタブに切り替え"), "prior tab enabled after new tab");
                Command(w, Keys.Alt | Keys.Q);
                Assert(p.Tab == original && p.PreviousTab == opened, "Alt Q returns to prior tab by identity");
                op("直前のタブに切り替え");
                Assert(p.Tab == opened, "prior tab menu switches back");
                Command(w,Keys.Control | Keys.Shift | Keys.PageUp);
                Assert(p.Tab==opened && p.State.Index==0 && p.State.Tabs[1]==original,"keyboard reorder preserves current tab");
                Command(w,Keys.Control | Keys.Shift | Keys.PageDown);
                Assert(p.Tab==opened && p.State.Index==1 && p.State.Tabs[0]==original,"keyboard reorder back");
                op("タブを閉じる");
                Assert(original != opened && p.Tab == original && enabled("閉じたタブを戻す"), "menu close enables reopen");
                dest.FocusFiles();
                Assert(!enabled("閉じたタブを戻す"), "closed tabs are local to each pane");
                p.FocusFiles();
                op("閉じたタブを戻す");
                Assert(p.Tab == opened && !enabled("閉じたタブを戻す"), "menu restores last tab and disables reopen");
                opened.Pinned = true;
                var activeButton = p.Controls.OfType<FlowLayoutPanel>().Single().Controls
                    .OfType<FolderButton>().Single(b => b.Tag == opened);
                Assert(activeButton.CloseBox.IsEmpty && !enabled("タブを閉じる"), "pinned tab has no close target");
                opened.Pinned = false;
                Assert(!activeButton.CloseBox.IsEmpty, "active regular tab has close target");
                dest.FocusFiles();
                Assert(activeButton.CloseBox.IsEmpty, "inactive pane cannot close tab on first click");
                p.FocusFiles();

                view("隠し項目を表示");
                await Until(()=>p.List.VirtualListSize==3,5000,"show hidden menu completes");
                Assert(p.Tab.ShowHidden && p.Tab.NewWithView(source).ShowHidden && TabSet.Copy(p.State)[p.State.Index].ShowHidden,
                    "hidden preference inherited by view copy and tab set");
                view("隠し項目を表示");
                await Until(()=>p.List.VirtualListSize==3,5000,"hide again");
                Assert(!p.Tab.ShowHidden, "hidden preference toggled off");
                p.SetThumbnailSize(2);
                p.List.SelectedIndices.Clear();
                p.List.SelectedIndices.Add(1);
                string selectedPath = p.Selection().Single();
                var sortButton = w.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripDropDownButton>()
                    .Single(b => b.AccessibleName == "並べ替え");
                var sortBounds = sortButton.Bounds;
                var tile = p.List.Items[1];
                Assert(tile.ToolTipText.Contains(File.GetLastWriteTime(selectedPath).ToString("yyyy/MM/dd HH:mm:ss")),
                    "thumbnail timestamp retains seconds");
                Assert(tile.ToolTipText.Contains(Path.GetFileName(selectedPath)) && tile.ToolTipText.Contains("更新 ") &&
                    tile.ToolTipText.Contains(tile.SubItems[3].Text) && tile.SubItems[3].Text.Length > 0,
                    "thumbnail metadata includes full name, timestamp and size");
                for (int order = 0; order < 8; order++)
                {
                    WithMenu(w, "並べ替え", choices => choices[order].PerformClick());
                    WithMenu(w, "並べ替え", choices => Assert(choices.Length == 8 && choices.Single(i => i.Checked) == choices[order] &&
                        p.Tab.SortColumn == order / 2 && p.Tab.Descending == (order % 2 == 1) && p.Tab.Pictures &&
                        p.Tab.ThumbnailSize == 2 && p.Selection().Single() == selectedPath, "large thumbnail order keeps file " + order));
                    Assert(sortButton.Bounds == sortBounds && sortButton.Text.StartsWith(order % 2 == 0 ? "↑" : "↓") &&
                        sortButton.ToolTipText.Contains(new[]{"名前", "更新日時", "種類", "サイズ"}[order / 2]),
                        "toolbar shows current sort field and direction " + order);
                }
                Command(w, Keys.Control | Keys.Shift | Keys.R);
                Assert(p.Tab.SortColumn == 3 && !p.Tab.Descending && sortButton.Text.StartsWith("↑") &&
                    p.Selection().Single() == selectedPath, "reverse sort keeps selection without changing field");
                Command(w, Keys.Control | Keys.Shift | Keys.R);
                dest.FocusFiles();
                Assert(sortButton.Text.StartsWith("↑") && sortButton.Text.EndsWith("名前"), "sort caption follows second pane");
                p.FocusFiles();
                Assert(sortButton.Text.StartsWith("↓") && p.Tab.Descending && p.Selection().Single() == selectedPath,
                    "sort caption and selection after pane return");
                p.List.SelectedIndices.Clear();
                p.ContextAt(p.List.PointToScreen(new Point(18, 26)));
                await Until(() => VisiblePopup(w) != null, 3000, "background sort menu visible");
                var background = VisiblePopup(w);
                var actions = background.Items.OfType<ToolStripMenuItem>().ToArray();
                Assert(actions.First().Text == "新しいフォルダー" && actions.Last().Text == "プロパティ" &&
                    actions.All(i=>!i.ShowShortcutKeys) && actions.Any(i=>i.Text=="パスをコピー") &&
                    actions.Where(i=>i.Text=="貼り付け").All(i=>i.Enabled), "compact background menu keeps folder properties and hides unavailable paste");
                var orders = background.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "並べ替え");
                orders.ShowDropDown();
                var options = orders.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
                Assert(options.Length == 8 && options[7].Checked, "background reflects current size sort");
                options[0].PerformClick();
                if (!background.IsDisposed) background.Close();
                Assert(p.Tab.SortColumn == 0 && !p.Tab.Descending && p.Tab.Pictures, "background menu sorts large thumbnails");
                p.SetView(false);
                var names = new[]{ "1画面", "左右2枠", "上下2枠", "左2枠・右1枠", "左1枠・右2枠", "4枠" };
                var modes = new[]{ 1, 2, 3, 5, 6, 4 };
                for (int i = 0; i < names.Length; i++)
                {
                    split(names[i]);
                    WithMenu(w, "分割", items => {
                        var jump = items.Single(x => x.Text == "枠を切り替える");
                        Assert(jump.Available == (i != 0) && items.Count(x => x.Available) == (i == 0 ? 6 : 10),
                            "compact layout commands " + names[i]);
                        if (jump.Available)
                        {
                            jump.ShowDropDown();
                            var targets = jump.DropDownItems.OfType<ToolStripMenuItem>().Skip(2).Where(x => x.Available).ToArray();
                            Assert(targets.Length == PaneLayout.VisibleCount(modes[i]) && targets.Count(x => x.Checked) == 1,
                                "pane submenu current position " + names[i]);
                            jump.HideDropDown();
                        }
                        var ratios = items.Single(x=>x.Text=="分割比率");
                        var group = ratios.DropDownItems.OfType<ToolStripMenuItem>().ToArray();
                        Assert(ratios.Enabled==(i!=0) && group.Length==6 && group.All(x=>x.Enabled==x.Available) &&
                            group.Take(3).All(x=>x.Enabled==(i!=0 && i!=2)) &&
                            group.Skip(3).All(x=>x.Enabled==(i>=2)), "split ratio axes match " + names[i]);
                    });
                    WithMenu(w, "分割", items => Assert(w.Model.Layout == modes[i] &&
                        items.Single(x => x.Checked).Text == names[i] &&
                        w.Panes.Count(x => x.Visible) == PaneLayout.VisibleCount(modes[i]) &&
                        items.Skip(6).All(x => x.Enabled == (i != 0) && x.Available == (i != 0)), "layout menu " + names[i]));
                }
                split("次の枠へ");
                Assert(w.Active == dest, "menu next pane");
                split("前の枠へ");
                split("この枠を広げる");
                WithMenu(w, "分割", items => Assert(w.Active == p && w.Panes.Count(x => x.Visible) == 1 &&
                    !items.Single(x => x.Text == "均等に分割").Available && !items.Single(x => x.Text == "分割比率").Available &&
                    items.Single(x => x.Text == "枠を切り替える").Available, "menu previous pane and expand"));
                split("分割に戻す");
                Assert(w.Panes.All(x => x.Visible), "menu restore from expanded pane");
                await Until(() => p.List.VirtualListSize == 3, 5000, "visible list");
                for(int key=1;key<=4;key++)
                {
                    Command(w, Keys.Control | Keys.Shift | (Keys)((int)Keys.D0 + key));
                    Assert(key==4 ? !p.Tab.Pictures : p.Tab.Pictures && p.Tab.ThumbnailSize==3-key,
                        "view shortcut " + key);
                }
                foreach (var size in new[]{ 0, 2, 1 })
                {
                    var name = "サムネイル　" + new[]{ "小", "標準", "大" }[size];
                    view(name);
                    WithMenu(w, "表示形式", items => Assert(p.Tab.Pictures && p.Tab.ThumbnailSize == size &&
                        items.Single(x => x.Checked).Text == name && !items.Single(x=>x.Text.StartsWith("列幅")).Available &&
                        items.Single(x=>x.Text.StartsWith("サムネイル枠")).Available &&
                        items.Single(x=>x.Text=="サムネイルを再作成").Available, "menu " + name));
                }
                Action checkKeyboardMenu = () => {
                    p.List.SelectedIndices.Clear();
                    p.List.SelectedIndices.Add(0);
                    p.List.SelectedIndices.Add(2);
                    p.List.Items[2].Focused = true;
                    Point anchor = p.List.PointToClient(p.KeyboardMenuPoint());
                    var box = Rectangle.Intersect(p.List.ClientRectangle, p.List.GetItemRect(2));
                    Assert(anchor.X >= box.Left && anchor.X < box.Right && anchor.Y == box.Bottom &&
                        p.List.SelectedIndices.Cast<int>().SequenceEqual(new[]{0,2}),
                        "keyboard menu follows focused selection without changing it: " + p.List.View);
                    p.List.SelectedIndices.Clear();
                };
                checkKeyboardMenu();
                view("サムネイル枠を正方形にする");
                Assert(p.Tab.SquareThumbnails && !original.SquareThumbnails, "square frames affect only current tab");
                view("サムネイル枠を正方形にする");
                view("詳細一覧");
                WithMenu(w, "表示形式", items => Assert(items.Single(i => i.Text.StartsWith("列幅")).Available &&
                    !items.Single(i => i.Text.StartsWith("サムネイル枠")).Available &&
                    !items.Single(i=>i.Text=="サムネイルを再作成").Available && items.Count(i => i.Available) == 6,
                    "details view shows relevant options only"));
                var resizeColumn = typeof(ListView).GetMethod("OnColumnWidthChanging",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var collapseName = new ColumnWidthChangingEventArgs(0, 0);
                var collapseSize = new ColumnWidthChangingEventArgs(3, 0);
                resizeColumn.Invoke(p.List, new object[]{ collapseName });
                resizeColumn.Invoke(p.List, new object[]{ collapseSize });
                Assert(collapseName.Cancel && collapseName.NewWidth > 45 && !collapseSize.Cancel && collapseSize.NewWidth == 0,
                    "manual widths protect the name column only");
                p.List.Columns[0].Width = 45;
                view("列幅を自動調整に戻す");
                Assert(!p.Tab.Pictures && p.List.Columns[0].Width > 45, "details and column reset menu");
                checkKeyboardMenu();
                p.List.SelectedIndices.Clear();
                foreach (int count in new[]{ 0, 1, 2 })
                {
                    if (count > 0) p.List.SelectedIndices.Add(count - 1);
                    Assert(p.SelectedImageCount() == count && !w.Controls.OfType<ToolStrip>().Single().Items
                        .OfType<ToolStripDropDownButton>().Any(i => i.AccessibleName == "画像プレビュー"),
                        "no preview toolbar button with image selection count " + count);
                    WithMenu(w,"操作",items => {
                        var edit = items.Single(i => i.Text == "編集");
                        edit.ShowDropDown();
                        Assert(edit.DropDown.Visible && edit.DropDownItems.OfType<ToolStripMenuItem>()
                            .Count(i=>i.Available) == (count == 0 ? 2 : count == 1 ? 6 : 5) &&
                            !items.Single(i=>i.Text=="別タブで開く").Available &&
                            items.Single(i=>i.Text=="別の枠・お気に入りへ移動").Available == (count > 0),
                            "editing submenu and visible commands follow selection count " + count);
                    });
                    Assert(enabled("コピー") == (count > 0) && enabled("切り取り") == (count > 0) &&
                        enabled("ごみ箱へ") == (count > 0) && enabled("名前の変更") == (count == 1),
                        "file menu selection count " + count);
                }
                var search = w.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripControlHost>()
                    .Select(h => h.Control).OfType<SearchField>().Single();
                var both = p.Selection();
                p.List.Items[1].Focused = true;
                search.Text = "missing";
                WithMenu(w, "操作", items => Assert(p.SelectedImageCount() == 0 &&
                    p.List.VirtualListSize == 0 && p.Selection().Length == 0, "pending zero-hit filter clears preview targets"));
                search.Text = "missing2";
                w.ClearPaneFilter(p);
                Assert(p.Selection().SequenceEqual(both) && p.List.FocusedItem.Index == 1,
                    "clearing repeated zero-hit queries restores selection and focus");
                search.Text = "missing";
                WithMenu(w, "操作", items => Assert(!FindCommand(items,"ごみ箱へ").Enabled &&
                    !FindCommand(items,"コピー").Enabled && p.Selection().Length == 0 &&
                    !items.Single(i=>i.Text=="別の枠へコピー").Available &&
                    !items.Single(i=>i.Text=="別の枠・お気に入りへ移動").Available &&
                    !items.Single(i=>i.Text=="選択").Available,
                    "file menu flushes pending filter before enabling commands"));
                search.Text = "b.png";
                WithMenu(w, "操作", items => Assert(FindCommand(items,"名前の変更").Enabled &&
                    p.Selection().SequenceEqual(both.Skip(1)), "correction restores only matching files"));
                w.ClearPaneFilter(p);
                Assert(p.Selection().SequenceEqual(both.Skip(1)), "clearing does not reselect a filtered-out file");
                p.List.SelectedIndices.Clear();
                p.Filter("missing");
                p.Filter("");
                Assert(p.Selection().Length == 0, "explicit deselection survives a failed search");
                p.List.SelectedIndices.Add(2);
                Assert(!p.PreviewSelection(), "text file cannot be previewed as image");
                p.List.SelectedIndices.Clear();
                p.ContextAt(p.List.PointToScreen(new Point(20, 30)));
                await ClickPopupCommand(w, "更新");
                await Until(() => p.List.VirtualListSize == 3, 5000, "menu refresh");

                var caption = p.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>()
                    .Single(b => b.Tag == original);
                Action openTabMenu = () => {
                    PostMessage(caption.Handle, 0x204, (IntPtr)2, (IntPtr)0x50005);
                    PostMessage(caption.Handle, 0x205, IntPtr.Zero, (IntPtr)0x50005);
                };
                openTabMenu();
                await Until(() => VisiblePopup(w) != null, 3000, "tab menu");
                var popup = VisiblePopup(w);
                var organize = popup.Items.OfType<ToolStripMenuItem>().Single(i=>i.Text=="タブの整理");
                organize.ShowDropDown();
                Assert(organize.DropDown.Visible && organize.DropDownItems.OfType<ToolStripMenuItem>()
                    .Select(i=>i.Text).SequenceEqual(new[]{"色と別名…","1つ前へ","1つ後ろへ","先頭へ","末尾へ"}) &&
                    popup.Items.OfType<ToolStripMenuItem>().Count(i=>i.Text=="パスをコピー")==1 &&
                    !popup.Items.OfType<ToolStripMenuItem>().Any(i=>i.Text=="絞り込みを解除"),
                    "direct path command, no redundant reset, appearance and four position commands retained");
                organize.HideDropDown();
                var transfer = popup.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "別の枠へ移動");
                Assert(transfer.DropDownItems.Count == 3 && transfer.DropDownItems[2].Text.StartsWith("枠 4（右下）"),
                    "move tab menu shows numbered positions");
                var other = popup.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "別の枠へ複製");
                other.ShowDropDown();
                Assert(other.DropDownItems.Count == 3, "open in pane lists the three other visible panes");
                other.DropDownItems.Cast<ToolStripItem>().Single(i => i.Text.StartsWith("枠 4")).PerformClick();
                popup.Close();
                await Until(() => popup.IsDisposed, 3000, "nested tab menu closed");
                Assert(w.Active == w.Panes[3] && w.Active.Tab.Path == source && w.Active.Tab != original &&
                    p.Tab == opened && dest.State.Tabs.Count == 1, "nested tab command targets fourth pane only");
                p.FocusFiles();
                var clip = offscreen && !Environment.UserInteractive ? Clipboard.GetDataObject() : null;
                if (offscreen && !Environment.UserInteractive && (clip == null || clip.GetFormats().Length == 0))
                {
                    try
                    {
                        openTabMenu();
                        await Until(() => VisiblePopup(w) != null, 3000, "tab menu for path");
                        var pathMenu = VisiblePopup(w);
                        pathMenu.Items.OfType<ToolStripMenuItem>().Single(i=>i.Text=="パスをコピー").PerformClick();
                        if (!pathMenu.IsDisposed) pathMenu.Close();
                        await Until(() => pathMenu.IsDisposed, 3000, "dismiss tab path menu");
                        Assert(Clipboard.GetText() == source, "tab context copies folder path");
                        p.List.SelectedIndices.Add(0);
                        var path = p.Selection().Single();
                        op("パスをコピー");
                        Assert(Clipboard.GetText() == path && !enabled("貼り付け"), "path text cannot be pasted as a file");
                        dest.FocusFiles();
                        dest.ContextAt(dest.List.PointToScreen(new Point(20, 30)));
                        var blank = VisiblePopup(w);
                        Assert(!blank.Items.Cast<ToolStripItem>().Any(i => i.Text == "貼り付け"),
                            "background paste hidden for path text");
                        blank.Close();
                        await Until(() => blank.IsDisposed, 3000, "dismiss background menu");
                        p.FocusFiles();
                        op("コピー");
                        dest.FocusFiles();
                        Assert(enabled("貼り付け"), "copied file enables paste");
                        var replacement = Path.Combine(source, "c.txt");
                        Assert(path != replacement && File.Exists(replacement), "distinct clipboard fixture");
                        WithMenu(w, "操作", items => {
                            var paste = FindCommand(items, "貼り付け");
                            Actions.ToClipboard(new[]{replacement}, true);
                            paste.PerformClick();
                        });
                        Assert(!w.IsTransferring && File.Exists(replacement) &&
                            Clipboard.GetFileDropList().Contains(replacement), "stale edit menu refuses a replacement cut");
                        Actions.ToClipboard(new[]{path}, false);
                        dest.ContextAt(dest.List.PointToScreen(new Point(20, 30)));
                        var stale = VisiblePopup(w);
                        Actions.ToClipboard(new[]{replacement}, false);
                        stale.Items.OfType<ToolStripMenuItem>().Single(i=>i.Text=="貼り付け").PerformClick();
                        if (!stale.IsDisposed) stale.Close();
                        await Until(() => stale.IsDisposed, 3000, "dismiss stale paste menu");
                        Assert(!w.IsTransferring && !File.Exists(Path.Combine(dest.Tab.Path, "c.txt")) &&
                            Clipboard.GetFileDropList().Contains(replacement), "stale background menu refuses replacement copy");
                        Actions.ToClipboard(new[]{path}, false);
                        op("貼り付け");
                        var copy = Path.Combine(dest.Tab.Path, Path.GetFileName(path));
                        await Until(() => !w.IsTransferring && File.Exists(copy) && dest.List.VirtualListSize == 1, 8000, "paste file");
                        Assert(File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(path)), "menu paste copies file bytes");
                        dest.List.SelectedIndices.Add(0);
                        op("切り取り");
                        var target = w.Panes[2];
                        target.FocusFiles();
                        target.ContextAt(target.List.PointToScreen(new Point(20, 30)));
                        Assert(w.IsCut(copy) && !w.IsCut(path), "cut mark follows the exact path across panes");
                        await ClickPopupCommand(w, "1件をここに移動");
                        var moved = Path.Combine(target.Tab.Path, Path.GetFileName(path));
                        await Until(() => !w.IsTransferring && File.Exists(moved) && !File.Exists(copy), 8000, "background paste move");
                        await Until(() => !w.IsCut(copy), 2000, "cut mark cleared after move");
                        Assert(!enabled("貼り付け") && File.ReadAllBytes(moved).SequenceEqual(File.ReadAllBytes(path)),
                            "cut and background paste move file and retire clipboard command");
                        var showMoved = SettingControls(w).OfType<Button>().Single(b => b.Visible && b.Text == "移動した1件を表示");
                        Assert(target.Selection().Length == 0, "move never selects the transferred item automatically");
                        showMoved.PerformClick();
                        await Until(() => target.Selection().SequenceEqual(new[] { moved }), 4000, "explicit move reveal");
                        Assert(w.Active == target && showMoved.Text == "移動履歴", "reveal reuses destination pane and restores history");
                        op("移動を元に戻す");
                        await Until(() => !w.IsTransferring && File.Exists(copy), 8000, "undo background paste");
                        Assert(!File.Exists(moved) && File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(path)),
                            "menu undo returns a cut file without disturbing its original");
                    }
                    finally { Clipboard.Clear(); }
                }
                // Exercise a real shell receipt only inside the disposable test folder.
                string undoDir = Directory.CreateDirectory(Path.Combine(dir, "undo")).FullName;
                string undoFile = Path.Combine(undoDir, "sample.txt");
                File.WriteAllText(undoFile, "original");
                p.AddTab(undoDir, false);
                await Until(() => !p.ListingChanging && p.List.VirtualListSize == 1 &&
                    RowNamed(p, "sample.txt") == 0, 5000, "undo fixture ready");
                p.List.SelectedIndices.Add(0);
                Assert(p.Selection().SequenceEqual(new[]{undoFile}), "only the isolated undo fixture is selected");
                Command(w, Keys.Delete);
                await Until(() => !w.IsTransferring && !File.Exists(undoFile), 8000, "recycle test file");
                Assert(enabled("削除を元に戻す"), "successful recycle enables undo");
                File.WriteAllText(undoFile, "new");
                Command(w, Keys.Control | Keys.Z);
                await Until(() => !w.IsTransferring, 8000, "check undo collision");
                Assert(File.ReadAllText(undoFile) == "new" && enabled("削除を元に戻す"),
                    "conflict retains the new file and keeps undo available");
                File.Move(undoFile, Path.Combine(undoDir, "new.txt"));
                Command(w, Keys.Control | Keys.Z);
                await Until(() => !w.IsTransferring && File.Exists(undoFile), 8000, "retry undo");
                Assert(File.ReadAllText(undoFile) == "original" && !enabled("削除を元に戻す"),
                    "original bytes restored exactly once");

                var caseChangedPath = Path.Combine(undoDir, "Sample.txt");
                await w.RenameItemAsync(undoFile, caseChangedPath);
                Assert(enabled("名前の変更を元に戻す") && Directory.GetFiles(undoDir).Contains(caseChangedPath),
                    "case-only rename is undoable");
                Command(w, Keys.Control | Keys.Z);
                await Until(() => !w.IsTransferring, 8000, "case-only undo");
                Assert(Directory.GetFiles(undoDir).Contains(undoFile), "exact original spelling restored");
                string otherName = Path.Combine(undoDir, "changed.txt");
                await w.RenameItemAsync(undoFile, otherName);
                File.WriteAllText(undoFile,"occupied");
                Command(w, Keys.Control | Keys.Z);
                await Until(() => !w.IsTransferring, 8000, "undo rename conflict");
                Assert(File.ReadAllText(undoFile) == "occupied" && File.ReadAllText(otherName) == "original" &&
                    enabled("名前の変更を元に戻す"), "undo rename preserves a newer occupant");
                File.Move(undoFile, Path.Combine(undoDir, "occupied.txt"));
                op("名前の変更を元に戻す");
                await Until(() => !w.IsTransferring && File.Exists(undoFile), 8000, "menu retry rename");
                Assert(!File.Exists(otherName) && File.ReadAllText(undoFile) == "original", "menu rename undo restores bytes");
                await w.RenameItemAsync(undoFile, otherName);
                File.Move(otherName, Path.Combine(undoDir,"kept.txt"));
                File.WriteAllText(otherName, "replaced");
                Command(w, Keys.Control | Keys.Z);
                await Until(() => !w.IsTransferring, 8000, "undo replaced item");
                Assert(File.ReadAllText(otherName) == "replaced" && !File.Exists(undoFile),
                    "replacement at the recorded path cannot be renamed");
                // Exercise the shell return path without assuming a second mounted volume.
                var returnDir = Directory.CreateDirectory(Path.Combine(undoDir, "return")).FullName;
                var movedPath = Path.Combine(returnDir, "changed.txt");
                var shellForward = new MoveReceipt(1) { TrackUndo = true };
                File.Move(otherName, movedPath);
                shellForward.RecordShellMove(0, movedPath);
                var shellBatch = new PathUndo(new[]{otherName}, returnDir, shellForward);
                var shellBack = new MoveReceipt(1) { TrackUndo = true };
                Actions.ReturnAcrossVolumes(shellBatch, shellBack, new System.Collections.Generic.List<int>{0});
                Assert(shellBack.DestinationAt(0) == otherName && shellBack.IdentityAt(0) == Actions.ItemIdentity(otherName)
                    && !File.Exists(movedPath) && File.ReadAllText(otherName) == "replaced",
                    "shell return path reports the actual restored identity and original name");
                w.Close();
                await Until(() => w.IsDisposed, 5000, "menu test closed");
            }
        }
    }
}
