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
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        static extern int ReadListStyle(IntPtr handle, int index);

        static async Task UseTabSearch(MainWindow w, Func<TabSearch, Task> interact)
        {
            var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            w.BeginInvoke((Action)(() => {
                try { Command(w, Keys.Control | Keys.Shift | Keys.A); closed.SetResult(true); }
                catch (Exception ex) { closed.SetException(ex); }
            }));
            await Until(() => Application.OpenForms.OfType<TabSearch>().Any(d => d.Visible), 5000, "tab search opened");
            var dialog = Application.OpenForms.OfType<TabSearch>().Single();
            try { await interact(dialog); }
            finally { if (!dialog.IsDisposed && dialog.Visible) dialog.Close(); }
            await closed.Task;
        }

        static void CheckPaneTabLabels(Font font, string dir)
        {
            string prefix = "2026年度_長期制作プロジェクト_クライアント確認用_高解像度データ_";
            var tabs = Enumerable.Range(1,16).Select(i => {
                string n = i.ToString("00");
                if (i <= 8) return new FolderTab(Path.Combine(dir, prefix + "第" + n + "回"));
                if (i <= 12) return new FolderTab(Path.Combine(dir, prefix + n + "月", "納品"));
                return new FolderTab(Path.Combine(dir, "照合用")) { Filter = "展示用ポスター_書き出しデータ_" + n };
            }).ToArray();
            var places = Pane.DistinctPlaces(tabs, false);
            var compact = Pane.DistinctPlaces(tabs, true);
            Assert(compact.Count == 4 && compact[tabs[8]] == "09月" && compact[tabs[11]] == "12月",
                "pane captions distinguish identical folder names without repeating identical paths");
            Assert(tabs[8].Title == "納品" && Pane.DistinctPlaces(new[]{tabs[8]},true).Count == 0,
                "pane label never changes the folder name and disappears for a single tab");
            foreach (int width in new[]{380,850})
            {
                var captions = tabs.Select(t => Pane.MenuCaption(t, places.ContainsKey(t) ? places[t] : "", font, width)).ToArray();
                Assert(captions.Distinct().Count() == 16 && captions[0].EndsWith("第01回") &&
                    captions[8].EndsWith("09月") && captions[15].EndsWith("16]"),
                    "pane menu retains distinct title, location and filter endings at width " + width);
            }
            Assert(FolderButton.CompactQuery(tabs[14].Filter) == "15" && FolderButton.CompactQuery("春") == "春" &&
                FolderButton.CompactQuery("番号12345") == "" && FolderButton.CompactQuery("photo") == "",
                "compact filter keeps small queries and complete numbers only");
            var emoji = String.Concat(Enumerable.Repeat("📁", 20));
            Assert(Pane.ShortLabel(emoji, 8) == "📁📁📁📁📁…📁📁", "pane labels preserve UTF16 pairs");
        }

        static async Task CheckManyTabs()
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, "tab-search")).FullName;
            string file = Path.Combine(dir, "session.xml");
            var saved = Session.Load(file);
            for (int i = 0; i < 4; i++) saved.Panes[i].Current.Path = dir;
            var state = saved.Panes[3];
            for (int i = 1; i <= 32; i++)
            {
                string name = i == 18 || i == 32 ? "同名の作業フォルダー" : "タブの長い名前を確認する" + i;
                string folder = Directory.CreateDirectory(Path.Combine(dir, "分類" + i, name)).FullName;
                state.Tabs.Add(new FolderTab(folder) { Pinned = i == 18 });
            }
            Assert(DriveHealth.FromCode(0).State=="正常" && !DriveHealth.FromCode(0).Alert &&
                DriveHealth.FromCode(1).State=="注意" && DriveHealth.FromCode(1).Alert &&
                DriveHealth.FromCode(2).State=="異常" && DriveHealth.FromCode(2).Alert &&
                DriveHealth.FromCode(5).State=="不明", "disk health codes and unknown status");
            state.Tabs[1].GroupName=state.Tabs[4].GroupName="制作チーム";
            state.Tabs[1].GroupFolded=state.Tabs[4].GroupFolded=true;
            state.Index = 32;
            saved.Active = 3;
            // A parent-only match appears before a matching tab in physical order.
            saved.Panes[1].Current.Path = Directory.CreateDirectory(Path.Combine(dir, "分類32", "資料")).FullName;
            saved.Panes[2].Current.Path = Directory.CreateDirectory(Path.Combine(dir, "分類32")).FullName;
            saved.Panes[2].Current.Filter = "春";
            state.Tabs[2].TabColor = 2;
            state.Tabs[2].Alias = "  仕分け & 保留  ";
            state.Tabs[3].TabColor = 6;
            state.Tabs[3].Alias = "仕分け & 保留";
            state.Tabs[4].TabColor = 999;
            saved.Down = .74;
            saved.Save(file);
            using (var w = new MainWindow(file) { ClientSize = new Size(850, 490) })
            {
                w.Show();
                w.Activate();
                await Until(() => w.Active != null, 5000, "restored window initialized");
                CheckPaneTabLabels(w.Font, dir);
                var pane = w.Panes[3];
                var grouped=pane.State.Tabs[1];
                var rail=pane.Controls.OfType<FlowLayoutPanel>().Single();
                var header=rail.Controls.OfType<Button>().Single(b=>b.AccessibleName=="グループ 制作チーム");
                var member=rail.Controls.OfType<Button>().Single(b=>b.Tag==grouped);
                Assert(grouped.GroupFolded && !member.Visible && header.Visible,"collapsed group reload");
                var groupCopy=TabSet.Copy(pane.State);
                Assert(groupCopy[1].GroupName=="制作チーム" && groupCopy[4].GroupFolded,"tab set keeps group and collapse");
                header.PerformClick();
                Assert(!grouped.GroupFolded && member.Visible && !pane.State.Tabs[4].GroupFolded,"expand non-adjacent tabs");
                header.PerformClick();
                Assert(!member.Visible && pane.State.Index==32,"fold preserves selected tab");
                var other=pane.State.Tabs[32];
                other.GroupName="資料";
                pane.RenderTabs();
                var unchanged=pane.State.Tabs.ToArray();
                pane.SetGroupVisibility(false,"制作チーム");
                Assert(!grouped.GroupFolded && other.GroupFolded && pane.Tab==other &&
                    rail.Controls.OfType<Button>().Single(b=>b.Tag==other).Visible,"isolate group keeps active visible");
                w.Panes[0].FocusFiles();
                var passive = rail.Controls.OfType<FolderButton>().Single(b => b.Tag == other);
                Assert(passive.Current && !passive.Operating && passive.BackColor == ExplorerColors.CurrentTab &&
                    passive.ForeColor == ExplorerColors.CurrentTabInk &&
                    passive.FlatAppearance.MouseOverBackColor == passive.BackColor,
                    "current tab in another pane retains its tint on hover");
                using (var view = new Bitmap(passive.Width, passive.Height))
                {
                    passive.DrawToBitmap(view, passive.ClientRectangle);
                    int mid = view.Width / 2;
                    Assert(view.GetPixel(mid, 0).ToArgb() == ExplorerColors.Accent.ToArgb() &&
                        view.GetPixel(mid, view.Height - passive.LogicalToDeviceUnits(2)).ToArgb() ==
                            Pane.GroupInk(other.GroupName).ToArgb(),
                        "current tab outline does not obscure group colour in another pane");
                }
                pane.FocusFiles();
                Assert(passive.Operating && passive.BackColor == ExplorerColors.Accent,
                    "returning to grouped tab restores operating colour");
                pane.SetGroupVisibility(true);
                Assert(!other.GroupFolded && !grouped.GroupFolded,"expand pane groups");
                pane.SetGroupVisibility(false);
                Assert(other.GroupFolded && grouped.GroupFolded && unchanged.SequenceEqual(pane.State.Tabs),
                    "fold pane groups retains order");
                other.GroupName="";
                other.GroupFolded=false;
                pane.RenderTabs();
                using(var editTimer=new Timer { Interval=70 })
                {
                    editTimer.Tick+=(s,e)=>{
                        var dialog=w.OwnedForms.FirstOrDefault(f=>f.Modal && f.Visible && f.Text=="グループを編集");
                        if(dialog==null)return;
                        editTimer.Stop();
                        var groupName = dialog.Controls.OfType<TextBox>().Single();
                        groupName.Text = new string('名', 33);
                        Assert(groupName.TextLength == 33 && !((Button)dialog.AcceptButton).Enabled &&
                            dialog.Controls.OfType<Label>().Any(l => l.Text.Contains("33 / 32")),
                            "group editor rejects long input without truncation");
                        groupName.Text = new string('名', 32);
                        Assert(((Button)dialog.AcceptButton).Enabled, "group editor accepts 32 characters after correction");
                        groupName.Text="編集後";
                        dialog.AcceptButton.PerformClick();
                    };
                    editTimer.Start();
                    typeof(Pane).GetMethod("EditGroup",System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Instance).Invoke(pane,new object[]{grouped.GroupName,null});
                }
                Assert(grouped.GroupName=="編集後" && grouped.GroupFolded && pane.State.Tabs[4].GroupFolded &&
                    !member.Visible && pane.State.Index==32,"rename preserves folded group and active tab");
                foreach(var t in pane.State.Tabs){t.GroupName="";t.GroupFolded=false;}
                pane.RenderTabs();
                Assert(header.IsDisposed && member.Visible,"remove group leaves all tabs");
                var single = w.Panes[2];
                var moved = single.Tab;
                var idle = w.Panes[1];
                var idleTab = idle.Tab;
                idle.MoveTabHere(single, moved, 0);
                Assert(single.State.Tabs.Count == 1 && single.Tab.Path == Session.Home &&
                       idle.Tab == moved && moved.Filter == "春" && !single.CanReopenTab,
                       "moving final tab leaves one usable home tab and no duplicate");
                var home = single.Tab;
                single.MoveTabHere(idle, moved, 0);
                single.CloseTab(home);
                Assert(single.Tab == moved && idle.Tab == idleTab, "returning a tab restores both panes");
                single.CloseTab(moved);
                var placeholder = single.Tab;
                single.CloseTab(placeholder);
                single.CloseTab(single.Tab);
                single.ReopenTab();
                Assert(single.State.Tabs.Count == 1 && single.Tab == moved && single.Tab.Filter == "春",
                    "repeated close on the automatic home does not bury the previous tab");
                single.CloseTab(moved);
                var kept = single.Tab;
                kept.Pinned = true;
                single.ReopenTab();
                Assert(single.State.Tabs.Count == 2 && single.State.Tabs[1] == kept && single.Tab == moved,
                    "undo preserves a pinned home");
                kept.Pinned = false;
                single.CloseTab(kept);
                single.CloseTab(moved);
                kept = single.Tab;
                kept.Filter = "保留";
                single.ReopenTab();
                Assert(single.State.Tabs.Count == 2 && single.State.Tabs[1] == kept && kept.Filter == "保留",
                    "undo preserves a filtered home");
                single.CloseTab(kept);
                var left = new FolderTab(Path.Combine(dir, "春", "出力", "完成"));
                var right = new FolderTab(Path.Combine(dir, "秋", "出力", "完成"));
                var labels = single.ClosedTabLabels(new[] { left, right });
                Assert(labels[left].Contains("春") && labels[right].Contains("秋"),
                    "closed tabs distinguish paths above a matching parent");
                left.Alias = right.Alias = new string('長', 60);
                left.Filter = "写真";
                right.Filter = "原稿";
                labels = single.ClosedTabLabels(new[] { left, right });
                Assert(labels[left].Contains("春") && labels[left].Contains("写真") &&
                    labels[right].Contains("秋") && labels[right].Contains("原稿"),
                    "long aliases leave room for the location and filter");
                pane.FocusFiles();
                var personalized = pane.State.Tabs[2];
                Assert(personalized.Title == "仕分け & 保留" && personalized.TabColor == 2 &&
                    personalized.FolderName.EndsWith("2") && pane.State.Tabs[4].TabColor == 0,
                    "per-tab alias and color restore independently and invalid palette indexes default safely");
                Assert(TabPalette.CleanAlias("　　") == "" && TabPalette.CleanAlias("a\nb") == "a b" &&
                    TabPalette.CleanAlias(new string('a', 63) + "\U0001f4f7").Length == 63,
                    "aliases stay single-line without broken surrogate pairs");
                var bar = w.Controls.OfType<ToolStrip>().Single();
                var fullSize = w.Size;
                var wider = new Size(Math.Max(fullSize.Width, w.MinimumSize.Width + w.LogicalToDeviceUnits(160)), fullSize.Height);
                foreach (var size in new[] {w.MinimumSize, new Size(w.LogicalToDeviceUnits(806), fullSize.Height),
                    new Size(w.LogicalToDeviceUnits(930), fullSize.Height), new Size(w.LogicalToDeviceUnits(1080), fullSize.Height),
                    new Size(w.LogicalToDeviceUnits(1100), fullSize.Height), new Size(w.LogicalToDeviceUnits(1220), fullSize.Height),
                    new Size(w.LogicalToDeviceUnits(1310), fullSize.Height), new Size(w.LogicalToDeviceUnits(1400), fullSize.Height), wider})
                {
                    w.Size = size;
                    bar.PerformLayout();
                    var visible = bar.Items.Cast<ToolStripItem>().ToArray();
                    foreach (var item in visible)
                        if (item.Placement != ToolStripItemPlacement.Main || !bar.ClientRectangle.Contains(item.Bounds))
                            throw new Exception("Toolbar item " + item.GetType().Name + " " + item.Text + " " + item.Bounds +
                                " placement " + item.Placement + " outside " + bar.ClientRectangle);
                    var addressBox = bar.Items.OfType<ToolStripControlHost>().Select(h => h.Control)
                        .OfType<TextBox>().Single(t => t.AccessibleName == "フォルダーのアドレス");
                    Assert(addressBox.ClientSize.Width >= w.LogicalToDeviceUnits(46),
                        "address remains visible at width " + w.Width + " pixels " + addressBox.ClientSize.Width);
                    var filterBox = bar.Items.OfType<ToolStripControlHost>().Select(h => h.Control)
                        .OfType<TextBox>().Single(t => t.AccessibleName == "名前で絞り込み");
                    Assert(filterBox.ClientSize.Width >= TextRenderer.MeasureText("絞り込み", filterBox.Font).Width,
                        "filter hint fits at width " + w.Width);
                    if (w.Width >= w.LogicalToDeviceUnits(1080))
                        Assert(addressBox.ClientSize.Width >= w.LogicalToDeviceUnits(190) &&
                               filterBox.ClientSize.Width >= w.LogicalToDeviceUnits(130),
                               "usable path and query at " + w.Width + " pixels");
                    // The overload without a device context adds glyph overhang even with NoPadding.
                    using (var dc = filterBox.CreateGraphics())
                    {
                        int dateWidth = TextRenderer.MeasureText(dc, "2026-12-18", filterBox.Font, Size.Empty,
                            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
                        int available = filterBox.ClientSize.Width - filterBox.LogicalToDeviceUnits(21) - 2;
                        Assert(available >= dateWidth, "date fits beside clear button at " + w.Width +
                            " text " + dateWidth + " available " + available);
                    }
                    Assert(true, "navigation and menus fit at width " + w.Width);
                    for (int i = 1; i < visible.Length; i++)
                        if (visible[i-1].Bounds.Right > visible[i].Bounds.Left) throw new Exception("toolbar items overlap at " + w.Width + " " + visible[i-1].Bounds + " " + visible[i].Bounds);
                }
                w.Size = fullSize;
                Assert(w.Active == pane && w.Controls.OfType<Label>().Single().Text.StartsWith("枠 4"),
                       "footer shows fourth operating pane");
                var strip = pane.Controls.OfType<FlowLayoutPanel>().Single();
                Func<Button> selected = () => strip.Controls.OfType<Button>().Single(b => b.Tag == pane.Tab);
                await Until(() => strip.VerticalScroll.Visible && strip.ClientRectangle.Contains(selected().Bounds),
                            4000, "restored last tab is visible");
                int rowHeight = ((TabStrip)strip).RowHeight;
                var add = pane.Controls.OfType<Button>().Single(b => b.AccessibleName == "新しいタブ");
                Assert(add.Visible && pane.ClientRectangle.Contains(add.Bounds) &&
                    strip.Controls.OfType<FolderButton>().All(b => !b.Bounds.IntersectsWith(
                        new Rectangle(add.Left-strip.Left, add.Top-strip.Top, add.Width,add.Height))),
                    "fixed add remains visible without covering crowded tabs");
                Assert(selected().BackColor == ExplorerColors.Accent && selected().ForeColor == ExplorerColors.OnAccent,
                    "one operating tab uses the active palette");
                var plainTab = strip.Controls.OfType<FolderButton>().First(b =>
                    !b.Current && ((FolderTab)b.Tag).TabColor == 0 && !b.ClientRectangle.Contains(b.PointToClient(Cursor.Position)));
                using (var image = new Bitmap(plainTab.Width, plainTab.Height))
                {
                    plainTab.DrawToBitmap(image, plainTab.ClientRectangle);
                    int inset = Math.Max(1, plainTab.LogicalToDeviceUnits(1));
                    int x = image.Width / 2, y = image.Height / 2;
                    int outline = ExplorerColors.TabEdge.ToArgb();
                    Assert(image.GetPixel(x, 0).ToArgb() == outline &&
                        image.GetPixel(x, image.Height - 1).ToArgb() == outline &&
                        image.GetPixel(inset, y).ToArgb() == outline &&
                        image.GetPixel(image.Width - 1 - inset, y).ToArgb() == outline &&
                        image.GetPixel(0, y).ToArgb() == strip.BackColor.ToArgb(),
                        "inactive tab outline encloses all sides and leaves a gutter");
                }
                strip.AutoScrollPosition = new Point(0, Math.Max(0, -strip.AutoScrollPosition.Y - rowHeight / 2));
                pane.SelectTab(pane.Tab);
                // WinForms clamps the last offset at the end of the strip, excluding its
                // trailing padding. Check the visible button rather than a scrollbar multiple.
                Assert(strip.ClientRectangle.Contains(selected().Bounds) &&
                    selected().Top <= strip.ClientSize.Height - selected().Height,
                    "fractional end scroll after rewrap shows the complete selected tab");
                var lastTab = pane.Tab;
                pane.SelectTab(pane.State.Tabs[14]);
                int aligned = -strip.AutoScrollPosition.Y;
                strip.AutoScrollPosition = new Point(0, aligned + rowHeight / 2 - 1);
                pane.SelectTab(pane.Tab);
                Assert(strip.ClientRectangle.Contains(selected().Bounds) &&
                    Math.Abs(-strip.AutoScrollPosition.Y - aligned) <= 1,
                    "fractional scroll on an interior row restores full tab visibility");
                pane.SelectTab(lastTab);
                strip.AutoScrollPosition = Point.Empty;
                Assert(add.Visible && add.Top < strip.Bottom, "fixed add still visible when scrolled away from last tab");
                Assert(!strip.ClientRectangle.IntersectsWith(selected().Bounds), "operating tab can be scrolled out of sight");
                var address = bar.Items.OfType<ToolStripControlHost>().Select(h => h.Control).OfType<TextBox>().First();
                address.Focus();
                pane.List.Focus();
                Assert(strip.ClientRectangle.Contains(selected().Bounds), "returning to the list reveals its operating tab");
                for (int delta = 0; delta < selected().Height; delta += 3)
                {
                    w.Size = new Size(fullSize.Width, fullSize.Height + delta);
                    foreach (var b in strip.Controls.OfType<Button>())
                    {
                        var line = b.Bounds;
                        line.Y += (line.Height - b.Font.Height) / 2;
                        line.Height = b.Font.Height;
                        if (line.IntersectsWith(strip.ClientRectangle) && (line.Top < 0 || line.Bottom > strip.ClientSize.Height))
                            throw new Exception("Partly visible tab text: " + b.Text + " at " + line + " within " + strip.ClientRectangle);
                    }
                }
                w.Size = fullSize;
                Assert(true, "tab text stays on complete lines as a crowded pane changes height");
                Assert(pane.List.Height >= strip.Height - 2, "short pane reserves room for file list");
                // A long filter used to cover the title and move the close target over the colour dot.
                var current = pane.Tab;
                current.TabColor = 4;
                current.Filter = "長い絞り込み条件のテスト";
                pane.RenderTabs();
                var compact = (FolderButton)selected();
                Assert(!compact.HasChildren, "filtered tab has no independent reset target");
                w.Model.Across = .85;
                w.Size = w.MinimumSize;
                w.LayoutMode(4);
                await Task.Delay(150);
                Console.WriteLine("Compact strip {0} tab {1} horizontal {2} filter {3}/{4} close {5} children {6} pane {7}",
                    strip.ClientRectangle, compact.Bounds, strip.HorizontalScroll.Visible, compact.FilterWidth,
                    compact.PreferredFilterWidth, compact.CloseBox, compact.HasChildren, pane.Bounds);
                Assert(!strip.HorizontalScroll.Visible && strip.ClientRectangle.Contains(compact.Bounds) &&
                    compact.FilterWidth > 0 && compact.FilterWidth < compact.PreferredFilterWidth &&
                    compact.CloseBox.IsEmpty && !compact.HasChildren,
                    "minimum pane keeps title and funnel visible without a close target over the colour dot");
                var neighbour = pane.State.Tabs[30];
                string original = neighbour.Path;
                string renamed = Path.Combine(Path.GetDirectoryName(original), "変更後のとても長いフォルダー名");
                Directory.Move(original, renamed);
                pane.FollowRename(new PathRename(original, renamed, true));
                var neighbourButton = strip.Controls.OfType<FolderButton>().Single(b => b.Tag == neighbour);
                Assert(neighbourButton.Text == Path.GetFileName(renamed) && neighbourButton.Right <= strip.ClientSize.Width &&
                    !strip.HorizontalScroll.Visible && strip.ClientRectangle.Contains(compact.Bounds),
                    "renaming a neighbour rewraps its new caption without pushing the active row out of view");
                Directory.Move(renamed, original);
                pane.FollowRename(new PathRename(renamed, original, true));
                w.Size = fullSize;
                foreach (double ratio in new[] { .8, .77, .75, .70, .60, .50, .85, .50 })
                {
                    w.Model.Across = ratio;
                    w.LayoutMode(4);
                    var closeBox = compact.CloseBox;
                    if (strip.HorizontalScroll.Visible || !strip.ClientRectangle.Contains(compact.Bounds) ||
                        (!closeBox.IsEmpty && (closeBox.Left - compact.FilterWidth < compact.Padding.Left + compact.LogicalToDeviceUnits(34) ||
                        closeBox.Right > compact.Width)) ||
                        compact.HasChildren || compact.FilterRight > compact.Width ||
                        compact.FilterRight - compact.FilterWidth < compact.Padding.Left)
                        throw new Exception("overlap or clipping at split " + ratio + " tab " + compact.Bounds + " strip " + strip.ClientRectangle);
                }
                Assert(compact.FilterWidth == compact.PreferredFilterWidth && !compact.HasChildren &&
                    !compact.CloseBox.IsEmpty && current.Filter == compact.FilterText,
                    "widening the pane restores the full badge and separate close target");
                compact.PerformClick();
                Assert(pane.Tab == current && current.Filter == "長い絞り込み条件のテスト",
                    "selecting a resized filtered tab retains its query");
                w.ClearPaneFilter(pane);
                Assert(pane.Tab == current && current.Filter == "" && compact.FilterWidth == 0 && !compact.HasChildren,
                    "reset after resizing clears the filter without closing the tab");
                current.TabColor = 0;
                pane.RenderTabs();
                var firstButton = strip.Controls.OfType<Button>().Single(b => b.Tag == pane.State.Tabs[0]);
                pane.AddTab(dir, false);
                var added = pane.Tab;
                pane.CloseTab(added);
                pane.ReopenTab();
                Assert(!firstButton.IsDisposed && pane.Tab == added && strip.ClientRectangle.Contains(selected().Bounds),
                       "reopened tab visible and existing tab buttons reused");
                w.LayoutMode(1);
                var before = w.Active.Tab;
                Assert(w.Active == w.Panes[0] && w.Controls.OfType<Label>().Single().Text.StartsWith("枠 1"),
                       "footer follows active pane");
                await UseTabSearch(w, async dialog => {
                    var query = dialog.Controls.OfType<TextBox>().Single();
                    var list = dialog.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<ListView>()).Single();
                    await Until(() => query.Focused, 3000, "tab search input focus");
                    var options = dialog.Controls.OfType<Panel>().Single(p => p.Dock == DockStyle.Top);
                    var scope = options.Controls.OfType<ComboBox>().Single(c => c.AccessibleName == "検索する枠");
                    var status = options.Controls.OfType<ComboBox>().Single(c => c.AccessibleName == "タブの色・状態");
                    var clear = options.Controls.OfType<Button>().Single();
                    Assert(!clear.Enabled && list.Items.Count == 37 && list.SelectedItems.Count == 1 &&
                        list.SelectedItems[0].Tag == before, "all tabs ready without criteria on first focus");
                    query.Text = "橙 保留";
                    Assert(list.Items.Count == 1 && list.Items[0].Tag == personalized, "tab search matches palette name and alias");
                    query.Text = "操作中";
                    Assert(list.Items.Count == 1 && list.Items[0].Tag == before, "find the active tab by state");
                    query.Clear();
                    scope.SelectedIndex = 4;
                    status.SelectedItem = "橙";
                    Assert(list.Items.Count == 1 && list.Items[0].Tag == personalized, "target a hidden pane and exact color");
                    query.Text = "missing";
                    Assert(!((Button)dialog.AcceptButton).Enabled && clear.Enabled, "reset available even when filters have no hits");
                    query.Controls.OfType<Button>().Single().PerformClick();
                    Assert(list.Items.Count == 1 && status.Text == "橙" && scope.SelectedIndex == 4, "text clear preserves both dropdowns");
                    status.SelectedItem = "ピン留め";
                    Assert(list.Items.Count == 1 && list.Items[0].Tag == pane.State.Tabs[18], "pinned status uses tab metadata");
                    status.SelectedItem = "絞り込み中";
                    Assert(list.Items.Count == 0, "saved filter limited to selected pane");
                    scope.SelectedIndex = 3;
                    Assert(list.Items.Count == 1 && list.Items[0].Tag == moved, "find a saved filter in another pane");
                    query.Text = "春";
                    clear.PerformClick();
                    Assert(query.Focused && query.TextLength == 0 && list.Items.Count == 37 && list.SelectedItems[0].Tag == before &&
                        !clear.Enabled, "restore original selection and query focus");
                    query.Text = "仕分け　保留";
                    Assert(list.Items.Count == 2 && list.Items[0].SubItems[1].Text == personalized.Alias &&
                        list.Items[0].SubItems[2].Text == personalized.FolderName &&
                        list.Items[0].SubItems[3].Text.Contains("橙"), "alias search shows original folder and color");
                    query.Text = "保留　分類3\\";
                    Assert(list.Items.Count == 1 && list.Items[0].Tag == pane.State.Tabs[3],
                        "tab search combines an alias with the real parent path");
                    query.Text = personalized.FolderName;
                    Assert(list.Items[0].Tag == personalized, "exact folder match still wins after adding alias");
                    query.Text = "no-tab-here";
                    Assert(list.Items.Count == 0 && !((Button)dialog.AcceptButton).Enabled, "empty tab search disables navigation");
                    var reset = query.Controls.OfType<Button>().Single();
                    reset.PerformClick();
                    Assert(query.Focused && query.TextLength == 0 && list.Items.Count == 37 &&
                        list.SelectedItems[0].Tag == before && !reset.Visible, "clear tab search returns to current tab");
                    query.Text = "枠3 春";
                    Assert(list.Items.Count == 1 && list.Items[0].Tag == w.Panes[2].Tab, "tab search combines pane and saved filter");
                    query.Text = "分類32";
                    Assert(list.Items.Count == 3 && list.SelectedItems[0].Tag == w.Panes[2].Tab &&
                        list.Items[0].SubItems[0].Text.Contains("非表示") &&
                        list.Items[0].SubItems[3].Text.Contains("春") &&
                        ((Button)dialog.AcceptButton).Text.Contains("枠3"), "exact tab name beats parent, hidden pane and filter identified");
                    query.Text = "";
                    dialog.Size = dialog.MinimumSize;
                    await Task.Delay(140);
                    Assert(list.SelectedItems.Count == 1 && list.SelectedItems[0].Tag == before &&
                        list.ClientRectangle.IntersectsWith(list.SelectedItems[0].Bounds) &&
                        list.Columns[3].Width == 0, "narrow search keeps selection visible and collapses status");
                    Assert((ReadListStyle(list.Handle, -16) & 0x00100000) == 0,
                        "narrow search has no residual horizontal scrollbar");
                    Assert(options.ClientRectangle.Contains(clear.Bounds) && scope.Right < status.Left &&
                        status.Right < clear.Left && TextRenderer.MeasureText(clear.Text, clear.Font).Width < clear.Width,
                        "narrow search options have distinct click targets");
                    var counts = options.Controls.OfType<Label>().Single();
                    Assert(counts.Text.Contains("37 / 37") && TextRenderer.MeasureText(counts.Text,counts.Font).Width <= counts.Width,
                        "narrow search count fits");
                    Assert(list.Parent.Controls.OfType<Label>().Any(l=>l.Visible && l.Text.Contains(before.Title)),
                        "selected tab shown below narrow search");
                    Assert(dialog.ClientRectangle.Contains(query.Bounds) && list.ClientSize.Height > 0 &&
                        list.Columns.Cast<ColumnHeader>().Sum(c => c.Width) <= list.ClientSize.Width,
                        "minimum tab search window keeps columns and results in view");
                    PostMessage(query.Handle, 0x100, (IntPtr)Keys.Escape, (IntPtr)1);
                    await Until(() => !dialog.Visible, 3000, "cancel tab search");
                });
                Assert(w.Model.Layout == 1 && w.Active.Tab == before, "cancel keeps pane and layout");
                var wanted = pane.State.Tabs[32];
                await UseTabSearch(w, async dialog => {
                    var query = dialog.Controls.OfType<TextBox>().Single();
                    var list = dialog.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<ListView>()).Single();
                    query.Text = "作業　分類32";
                    Assert(list.Items.Count == 1 && list.Items[0].Tag == wanted &&
                        dialog.Controls.OfType<Panel>().Single(p => p.Dock == DockStyle.Top).Controls.OfType<Label>().Any(l => l.Text.Contains("1 / 37 タブ")),
                        "AND search across title and parent with result count");
                    query.Text = "\"作業　分類32\"";
                    Assert(list.Items.Count == 0, "quoted phrase keeps literal whitespace");
                    query.Text = "分類18";
                    Assert(list.Items.Count == 1 && list.Items[0].SubItems[3].Text.Contains("ピン留め"), "search by parent path shows pinned tab");
                    query.Text = "同名の作業";
                    Assert(list.Items.Count == 2 && list.Items[0].SubItems[2].Text == "分類18" &&
                           list.Items[1].SubItems[2].Text == "分類32",
                           "same-name tabs show distinguishing parent folders first");
                    await new KeyBarrier().Press(query, Keys.Down);
                    var detail = list.Parent.Controls.OfType<TextBox>().Single();
                    Assert(detail.ReadOnly && detail.Text == wanted.Path, "full path follows keyboard selection");
                    PostMessage(query.Handle, 0x100, (IntPtr)Keys.Enter, (IntPtr)1);
                    await Until(() => !dialog.Visible, 3000, "enter accepts chosen tab");
                });
                Assert(w.Model.Layout == 4 && w.Active == pane && pane.Tab == wanted && pane.List.Focused &&
                    strip.ClientRectangle.Contains(selected().Bounds), "hidden pane revealed with correct tab, focus and caption");
                // Close two neighbours, insert ahead of them, and reopen out of order.
                var order = pane.State.Tabs.ToArray();
                pane.CloseTab(order[6]);
                pane.CloseTab(order[7]);
                pane.SelectTab(order[0]);
                pane.OpenFolders(new[] { dir, dir });
                var inserts = pane.State.Tabs.Skip(1).Take(2).ToArray();
                pane.ReopenClosed(order[6]);
                Assert(pane.Tab == order[6] && pane.State.Index == 8 && pane.State.Tabs[7] == order[5],
                    "reopening an older close accounts for multiple tabs inserted before it");
                pane.ReopenTab();
                Assert(pane.Tab == order[7] && pane.State.Index == 9 && pane.State.Tabs[10] == order[8],
                    "adjacent closed tabs retain their order after selective restore");
                foreach (var tab in inserts) pane.CloseTab(tab);
                pane.CloseTab(order[6]);
                idle.MoveTabHere(pane, order[2], 0);
                pane.ReopenTab();
                Assert(pane.Tab == order[6] && pane.State.Index == 5 && pane.State.Tabs[6] == order[7],
                    "detaching a tab before a closed tab shifts its slot left");
                pane.CloseTab(order[6]);
                pane.MoveTabHere(idle, order[2], 2);
                pane.ReopenTab();
                Assert(pane.State.Tabs.SequenceEqual(order), "returning a tab to another pane updates the restore slot");
                pane.CloseTab(order[6]);
                pane.ShiftTab(order[3], 9);
                pane.ReopenTab();
                Assert(pane.State.Index == 5 && pane.State.Tabs[4] == order[5] && pane.State.Tabs[6] == order[7],
                    "reordering across a closed slot preserves both neighbours");
                pane.MoveTabHere(pane, order[3], 3);
                pane.SelectTab(wanted);
                Assert(pane.State.Tabs.SequenceEqual(order), "tab order recovered after reordering and reopening");
                pane.CloseTab(order[6]);
                pane.SelectTab(order[0]);
                pane.ReopenTab();
                pane.CloseTab(order[6]);
                Assert(pane.Tab == order[0], "closing a restored tab returns to the tab that restored it");
                pane.SelectTab(order[3]);
                pane.ReopenClosed(order[6]);
                pane.CloseTab(order[6]);
                Assert(pane.Tab == order[3], "selective restore replaces stale opener after switching tasks");
                pane.ReopenTab();
                Assert(pane.State.Tabs.SequenceEqual(order), "repeat restores preserve original slots");
                pane.SelectTab(order[1]);
                order[1].GroupName=order[2].GroupName="グループ";
                pane.RenderTabs();
                var activeBefore=pane.Tab;
                var previousBefore=pane.PreviousTab;
                pane.OpenInBackground(order[6].Path);
                pane.OpenInBackground(order[7].Path);
                var firstBehind=pane.State.Tabs[3];
                var nextBehind=pane.State.Tabs[4];
                Assert(pane.Tab==activeBefore && pane.PreviousTab==previousBefore &&
                    firstBehind.Path==order[6].Path && nextBehind.Path==order[7].Path &&
                    String.IsNullOrEmpty(firstBehind.GroupName) && !firstBehind.Pinned,
                    "background tabs follow group in click order without switching");
                pane.CloseTab(nextBehind);
                pane.OpenInBackground(order[8].Path);
                var replacement = pane.State.Tabs[4];
                Assert(pane.State.Tabs[3] == firstBehind && replacement.Path == order[8].Path && pane.Tab == activeBefore,
                    "closing last background tab preserves middle click order after a group");
                pane.CloseTab(firstBehind);
                pane.CloseTab(replacement);
                order[1].GroupName=order[2].GroupName="";
                pane.RenderTabs();
                pane.SelectTab(wanted);
                Assert(pane.State.Tabs.SequenceEqual(order),"background tabs close without changing original order");
                var destination = w.Panes[0];
                var peerTab = destination.Tab;
                peerTab.GroupName = "まとめ";
                peerTab.GroupFolded = true;
                destination.AddTab(dir, false);
                var tail = destination.Tab;
                order[2].GroupName = order[18].GroupName = "まとめ";
                pane.RenderTabs();
                pane.SelectTab(order[18]);
                int slot = destination.ListDropSlot(order[2]);
                Assert(slot == 1, "group list drop precedes unrelated tail");
                destination.MoveTabHere(pane, order[2], slot, true);
                Assert(destination.Tab == order[18] && destination.Tab.Pinned &&
                       destination.State.Tabs[1] == order[2] && destination.State.Tabs[2] == order[18] &&
                       destination.State.Tabs[3] == tail && order[2].GroupFolded && order[18].GroupFolded,
                       "group move retains nonadjacent order, selection, pin and destination fold");
                Assert(pane.Tab == order[19] && !pane.State.Tabs.Contains(order[2]),
                       "group move selects neighbour in source");
                w.LayoutMode(2);
                w.LayoutMode(4);
                Assert(destination.Tab == order[18] && pane.Tab == order[19] && order[2].GroupFolded,
                       "group selection survives layout cycle");
                pane.MoveTabHere(destination, order[2], 2);
                pane.MoveTabHere(destination, order[18], 18);
                Assert(pane.State.Tabs.SequenceEqual(order) && destination.State.Tabs.Count == 2,
                       "individual return keeps group moves reversible");
                destination.CloseTab(tail);
                peerTab.GroupName = order[2].GroupName = order[18].GroupName = "";
                peerTab.GroupFolded = order[2].GroupFolded = order[18].GroupFolded = false;
                destination.RenderTabs();
                pane.RenderTabs();
                pane.SelectTab(wanted);
                w.Close();
                await Until(() => w.IsDisposed, 5000, "tab search window closed");
            }
            var restored = Session.Load(file);
            Assert(restored.Active == 3 && restored.Panes[3].Index == 32 && restored.Panes[3].Tabs[18].Pinned,
                   "chosen tab and existing pinned order persist");
        }
    }
}
