using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Collections.Generic;
using System.Windows.Forms;

namespace TabExplorer
{
    // Deliberately omit navigation stacks, transient selections and window/cache preferences.
    public sealed class TabSet
    {
        public string Name;
        public int Layout, Active;
        public double Across, Down;
        public List<PaneState> Panes = new List<PaneState>();

        internal bool Valid()
        {
            return !String.IsNullOrWhiteSpace(Name) && Active >= 0 && Active < PaneLayout.VisibleCount(Layout) &&
                Across > 0 && Across < 1 && Down > 0 && Down < 1 && Panes.Count == 4 &&
                Panes.All(p => p != null && p.Index >= 0 && p.Index < p.Tabs.Count &&
                    p.Tabs.All(t => Session.ValidTab(t) && t.TabColor >= 0 && t.TabColor < TabPalette.Names.Length &&
                        t.ThumbnailSize >= 0 && t.ThumbnailSize < 3 && t.SortColumn >= 0 && t.SortColumn < 4));
        }
        internal static List<FolderTab> Copy(PaneState source)
        {
            return source.Tabs.Select(t => new FolderTab(t.Path) {
                Alias = t.Alias, TabColor = t.TabColor, Filter = t.Filter ?? "", Pinned = t.Pinned,
                Pictures = t.Pictures, ShowHidden = t.ShowHidden, ThumbnailSize = t.ThumbnailSize, SquareThumbnails = t.SquareThumbnails,
                SortColumn = t.SortColumn, Descending = t.Descending
            }).ToList();
        }
        internal static TabSet Capture(Session model, string name)
        {
            return new TabSet { Name = name, Layout = model.Layout, Active = model.Active,
                Across = model.Across, Down = model.Down, Panes = model.Panes.Take(4)
                    .Select(p => new PaneState { Index = p.Index, Tabs = Copy(p) }).ToList() };
        }
    }

    sealed partial class Pane
    {
        internal HashSet<string> SelectedFolderNames()
        {
            return new HashSet<string>(List.SelectedIndices.Cast<int>()
                .Where(i => i >= 0 && i < rows.Length && rows[i].Folder)
                .Select(i => rows[i].Name), StringComparer.OrdinalIgnoreCase);
        }
        internal bool ContainsFolderNames(HashSet<string> names)
        {
            return live && loaded && all.Any(r => r.Folder && names.Contains(r.Name));
        }
        internal void ReplaceTabs(PaneState saved)
        {
            State.Tabs = TabSet.Copy(saved);
            State.Index = saved.Index;
            recentlyClosed.Clear();
            UpdateFilterCaption();
            RenderTabs();
        }
        internal void CloseDuplicates(HashSet<FolderTab> removed)
        {
            var old = Tab;
            if (!State.Tabs.Any(removed.Contains)) return;
            if (removed.Contains(old)) Remember();
            for (int i = State.Tabs.Count - 1; i >= 0; --i)
            {
                var tab = State.Tabs[i];
                if (!removed.Contains(tab)) continue;
                recentlyClosed.Add(new KeyValuePair<int, FolderTab>(i, tab));
                if (recentlyClosed.Count > 10) recentlyClosed.RemoveAt(0);
                State.Tabs.RemoveAt(i);
                if (i < State.Index) State.Index--;
            }
            State.Index = Math.Min(State.Index, State.Tabs.Count - 1);
            RenderTabs();
            if (old != Tab) Reload(false);
        }
    }

    sealed partial class MainWindow
    {
        internal static string PathKey(string path) { return path.Replace('/', '\\').TrimEnd('\\'); }
        static bool SamePlace(string a, string b)
        {
            return String.Equals(PathKey(a), PathKey(b), StringComparison.OrdinalIgnoreCase);
        }
        static string MenuText(string name)
        {
            return name.Replace("&","&&");
        }
        internal void ToggleFavorite()
        {
            string path = Active.Tab.Path;
            if (Model.Favorites.RemoveAll(p => SamePlace(p, path)) == 0)
            {
                Model.Favorites.Add(path);
                SetResult("お気に入りに追加 → " + path, "お気に入りに追加 → " + Active.Tab.FolderName);
            }
            else SetResult("お気に入りから解除 → " + path, "お気に入りから解除 → " + Active.Tab.FolderName);
            Dirty();
        }
        void FavoriteMenu(Pane pane)
        {
            drives.DropDownItems.Add(new ToolStripSeparator());
            bool saved = Model.Favorites.Any(p => SamePlace(p, pane.Tab.Path));
            AddCommand(drives, saved ? "お気に入りから解除" : "この場所をお気に入りに追加", ToggleFavorite, "Ctrl+D").Tag = this;
            if (Model.Favorites.Count == 0) return;
            var show = AddCommand(drives, "お気に入り一覧・検索…（" + Model.Favorites.Count + "件）", BrowseFavorites, "Ctrl+Shift+B");
            show.Tag = this;
            show.ToolTipText = "全件から検索、先頭への移動、登録の解除";
            // Keep this menu bounded even when hundreds of paths are registered.
            var front = Model.Favorites.Take(5).ToArray();
            foreach (var path in front)
            {
                string leaf = new FolderTab(path).FolderName;
                string parent = Path.GetDirectoryName(FolderAddress.TrimEndSeparators(path));
                string where = "";
                if (!String.IsNullOrEmpty(parent))
                {
                    var others = front.Where(p => p != path && String.Equals(new FolderTab(p).FolderName, leaf,
                        StringComparison.OrdinalIgnoreCase)).Select(p => Path.GetDirectoryName(FolderAddress.TrimEndSeparators(p)))
                        .Where(p => !String.IsNullOrEmpty(p)).SelectMany(p => FolderAddress.Suffixes(p));
                    var used = new HashSet<string>(others, StringComparer.OrdinalIgnoreCase);
                    where = FolderAddress.Suffixes(parent).FirstOrDefault(s => !used.Contains(s)) ?? parent;
                    if (where.Length > 26)
                    {
                        int at = where.Length - 25;
                        if (Char.IsLowSurrogate(where[at])) at++;
                        where = "…" + where.Substring(at);
                    }
                }
                var go = AddCommand(drives, "★  " + MenuText(Pane.ShortLabel(leaf, 24)), () => {
                    FlushFilter();
                    pane.Navigate(path);
                    pane.FocusFiles();
                }, MenuText(where));
                go.Tag = this;
                go.Padding = new Padding(0, 1, 0, 1);
                go.ToolTipText = path;
            }
        }

        internal void StoreSet(string name)
        {
            FlushFilter();
            var saved = TabSet.Capture(Model, name);
            if (!saved.Valid()) throw new InvalidOperationException("現在の配置を保存できません。");
            int i = Model.TabSets.FindIndex(x => String.Equals(name, x.Name, StringComparison.OrdinalIgnoreCase));
            if (i < 0) Model.TabSets.Add(saved);
            else Model.TabSets[i] = saved;
            Dirty();
        }
        bool WorkspaceBusy()
        {
            if (!IsTransferring && MovingTab == null && dropPane == null && !closing) return false;
            if (!closing) MessageBox.Show(this, "ファイルやタブの操作が終わってからお試しください。", "タブの整理");
            return true;
        }
        internal void ApplySet(TabSet saved)
        {
            if (WorkspaceBusy() || saved == null || !saved.Valid()) return;
            FlushFilter();
            var previous = TabSet.Capture(Model, "切り替え前");
            if (preview != null && !preview.IsDisposed) preview.Close();
            placeRequest++;
            hiddenWorkPane = expanded = null;
            foreach (var pane in Panes) pane.SetLive(false);
            for (int i = 0; i < 4; ++i) Panes[i].ReplaceTabs(saved.Panes[i]);
            Model.Active = saved.Active;
            Model.Across = saved.Across;
            Model.Down = saved.Down;
            Model.PreviousSet = previous;
            LayoutMode(saved.Layout);
            Panes[saved.Active].FocusFiles();
            SetResult("タブセットを開きました　" + saved.Name, "タブセット　" + saved.Name);
        }
        void SaveSetDialog()
        {
            if (WorkspaceBusy()) return;
            using (var dialog = new Form { Font = Font, Text = "タブセットを保存", ClientSize = new Size(424,169),
                FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
                StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, BackColor = ExplorerColors.Surface,
                AutoScaleDimensions = new SizeF(96,96), AutoScaleMode = AutoScaleMode.Dpi })
            {
                var label = new Label { Text = "セット名　（全 " + Panes.Sum(p => p.State.Tabs.Count) + " タブと分割位置を保存）", AutoSize = true, Left = 17, Top = 17 };
                var input = new TextBox { AccessibleName = "セット名", MaxLength = 48, Width = 384, Left = 20, Top = 46 };
                var saveSet = new Button { Text = "保存", Left = 208, Top = 120, Width = 92, Height = 32, Enabled = false };
                var cancel = new Button { Text = "キャンセル", Left = 308, Top = 120, Width = 96, Height = 32, DialogResult = DialogResult.Cancel };
                var hint=new Label {Left=17,Top=80,Width=390,Height=32,UseMnemonic=false,AutoEllipsis=true};
                Func<string> entered=()=>TabPalette.CleanAlias(input.Text).Trim();
                Func<TabSet> existing=()=>Model.TabSets.FirstOrDefault(x=>String.Equals(x.Name,entered(),StringComparison.OrdinalIgnoreCase));
                Action refresh=()=>{
                    var found=existing();
                    saveSet.Enabled=entered().Length>0;
                    saveSet.Text=found==null?"保存":"上書き…";
                    hint.ForeColor=found==null?ExplorerColors.SecondaryInk:ExplorerColors.ErrorInk;
                    hint.Text=found!=null?"同名のセットがあります（"+found.Panes.Sum(p=>p.Tabs.Count)+" タブ）。上書き前に確認します。":
                        saveSet.Enabled?"新しいタブセットとして保存します。":"あとで見分けやすい名前を入力してください。";
                };
                input.TextChanged+=(s,e)=>refresh();
                refresh();
                saveSet.Click+=(s,e)=>{
                    if(existing()!=null && MessageBox.Show(dialog,"同じ名前のタブセット「"+entered()+"」を上書きしますか？",
                        "タブセット",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                    {
                        input.Focus();
                        input.SelectAll();
                        return;
                    }
                    dialog.DialogResult=DialogResult.OK;
                };
                dialog.Controls.AddRange(new Control[] { input, label, hint, saveSet, cancel });
                dialog.AcceptButton = saveSet;
                dialog.CancelButton = cancel;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string name = entered();
                try { StoreSet(name); }
                catch (InvalidOperationException ex) { Error(ex); return; }
                SetResult("タブセットに登録　" + name, "タブセットに登録　" + name);
            }
        }
        bool ConfirmSet(string question)
        {
            return MessageBox.Show(this, question, "タブセット", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }
        void FillSets(ToolStripMenuItem menu)
        {
            var items = menu.DropDownItems;
            while (items.Count > 0) items[items.Count - 1].Dispose();
            AddCommand(menu, "現在の配置を保存…", SaveSetDialog, "Ctrl+Shift+S");
            AddCommand(menu, "切り替え前の配置に戻す", () => ApplySet(Model.PreviousSet)).Enabled = Model.PreviousSet != null;
            if (Model.TabSets.Count == 0) return;
            items.Add(new ToolStripSeparator());
            var remove = new ToolStripMenuItem("セットを削除");
            foreach (var set in Model.TabSets)
            {
                string label = MenuText(set.Name);
                AddCommand(menu, label, () => ApplySet(set), set.Panes.Sum(p => p.Tabs.Count) + " タブ").ToolTipText =
                    "全枠を切り替えます。元のタブ配置は「切り替え前の配置に戻す」で復元できます。";
                AddCommand(remove, label, () => {
                    if (!ConfirmSet("保存したセット「" + set.Name + "」を削除しますか？\n開いているタブやファイルは残ります。")) return;
                    Model.TabSets.Remove(set);
                    Dirty();
                });
            }
            items.Add(new ToolStripSeparator());
            items.Add(remove);
        }

        internal void UpdateSavedPaths(PathRename rename)
        {
            Model.Favorites = Model.Favorites.Select(rename.Map).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var set in Model.TabSets.Concat(new[] { Model.PreviousSet }))
                if (set != null)
                    foreach (var tab in set.Panes.SelectMany(p => p.Tabs)) rename.Update(tab);
        }
        internal List<FolderTab[]> DuplicateGroups()
        {
            return Panes.SelectMany(p => p.State.Tabs)
                .GroupBy(t => PathKey(t.Path), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).Select(g => g.ToArray()).ToList();
        }
        internal bool CanRemoveTabs(HashSet<FolderTab> removed)
        {
            if (removed.Count == 0 || removed.Any(t => t.Pinned)) return false;
            var remaining = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Panes)
            {
                var keep = p.State.Tabs.Where(t => !removed.Contains(t)).ToArray();
                if (keep.Length == 0) return false;
                foreach (var tab in keep) remaining.Add(PathKey(tab.Path));
            }
            return removed.All(t => remaining.Contains(PathKey(t.Path)));
        }
        internal void RemoveTabs(HashSet<FolderTab> removed)
        {
            if (!CanRemoveTabs(removed) || WorkspaceBusy()) return;
            FlushFilter();
            foreach (var p in Panes) p.CloseDuplicates(removed);
            Active.FocusFiles();
            Dirty();
        }
        // A path in another pane can be an intentional second working view.
        // Suggest redundant plain tabs only, never a distinct presentation or a navigation history.
        internal HashSet<FolderTab> DuplicateSuggestions()
        {
            var result=new HashSet<FolderTab>();
            foreach(var p in Panes)
            {
                var groups=p.State.Tabs.Where(t=>String.IsNullOrEmpty(t.Alias) && t.TabColor==0 &&
                    String.IsNullOrEmpty(t.Filter)).GroupBy(t=>new {
                        Path=PathKey(t.Path).ToUpperInvariant(), t.Pictures, t.ThumbnailSize,
                        t.SquareThumbnails,t.ShowHidden,t.SortColumn,t.Descending });
                foreach(var group in groups)
                {
                    var keeper=group.FirstOrDefault(t=>t==p.Tab || t.Pinned || t.Back.Count>0 ||
                        t.Forward.Count>0 || t.Selected.Length>0) ?? group.First();
                    foreach(var t in group)
                        if(t!=keeper && t!=p.Tab && !t.Pinned && t.Back.Count==0 && t.Forward.Count==0 &&
                           t.Selected.Length==0)result.Add(t);
                }
            }
            return result;
        }
        void ShowDuplicates()
        {
            if (WorkspaceBusy()) return;
            FlushFilter();
            var groups = DuplicateGroups();
            if (groups.Count == 0)
            {
                MessageBox.Show(this, "同じフォルダーを開いているタブはありません。", "重複タブの整理");
                return;
            }
            using (var dialog = new Form { Text = "重複タブの整理", Font = Font, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(794,434), MinimumSize = new Size(560,320), ShowInTaskbar = false, MinimizeBox = false,
                AutoScaleDimensions = new SizeF(96,96), AutoScaleMode = AutoScaleMode.Dpi, BackColor = ExplorerColors.Surface })
            {
                var header = new Label { Dock = DockStyle.Top, Height = 46, Padding = new Padding(12,0,0,0),
                    TextAlign = ContentAlignment.MiddleLeft, Text = "同じ場所が " + groups.Count + " か所あります。閉じるタブにチェックしてください。" };
                var tools=new Panel {Dock=DockStyle.Top, Height=43,Padding=new Padding(12,0,12,8)};
                var suggest=new Button {Text="重複候補を選択", Dock=DockStyle.Left, Width=140};
                var clear=new Button {Text="チェックを解除", Dock=DockStyle.Left, Width=132,Enabled=false};
                var description=new Label {Text="同じ枠・同じ表示の通常タブだけを候補にします。",Dock=DockStyle.Fill,
                    TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(10,0,0,0),AutoEllipsis=true};
                tools.Controls.AddRange(new Control[]{description,clear,suggest});
                var list = new ListView { Dock = DockStyle.Fill, CheckBoxes = true, View = View.Details, FullRowSelect = true,
                    HideSelection = false, ShowItemToolTips = true, MultiSelect = false, AccessibleName = "閉じるタブ" };
                list.Columns.Add("枠・位置", 109);
                list.Columns.Add("タブ名", 164);
                list.Columns.Add("絞り込み", 130);
                list.Columns.Add("状態", 145);
                list.Columns.Add("表示", 100);
                list.Columns.Add("フォルダー", 116);
                var footer = new Panel { Height = 53, Dock = DockStyle.Bottom, Padding = new Padding(12,9,12,9) };
                var close = new Button { Dock = DockStyle.Right, Width = 150, Text = "選んだタブを閉じる", Enabled = false, DialogResult = DialogResult.OK };
                var cancel = new Button { Dock = DockStyle.Right, Width = 100, Text = "キャンセル", DialogResult = DialogResult.Cancel };
                var hint = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = "ピン留めは保護されます。ファイルは削除されません。", AutoEllipsis = true };
                footer.Controls.AddRange(new Control[]{ hint, close, cancel });
                dialog.Controls.AddRange(new Control[]{ list, tools, header, footer });
                dialog.CancelButton = cancel;
                var suggestions=DuplicateSuggestions();
                var positions = Panes.SelectMany((p,i) => p.State.Tabs.Select((t,j) => new { Tab=t, Pane=p, Index=i, Slot=j }))
                    .ToDictionary(x => x.Tab);
                foreach (var group in groups)
                {
                    var section = new ListViewGroup(group[0].Path);
                    list.Groups.Add(section);
                    foreach (var tab in group)
                    {
                        var pos = positions[tab];
                        string state = (tab.Pinned ? "固定 " : "") + (tab == pos.Pane.Tab ? (pos.Pane.Visible ? "表示中" : "非表示枠") : "");
                        if (tab.TabColor > 0) state += " " + TabPalette.Names[tab.TabColor];
                        if(suggestions.Contains(tab))state="重複候補";
                        else if(!String.IsNullOrEmpty(tab.Alias))state+=" 別名";
                        else if(tab.Selected.Length>0)state+=" 選択あり";
                        else if(tab.Back.Count+tab.Forward.Count>0)state+=" 履歴あり";
                        string view=tab.Pictures?"サムネイル":"詳細";
                        var row = new ListViewItem(new[] { "枠" + (pos.Index+1) + " ・ " + (pos.Slot+1), tab.Title, tab.Filter ?? "", state.Trim(), view, tab.Path }, section);
                        row.Tag = tab;
                        row.ToolTipText = tab.Path + "\n" + tab.Title + "　" + tab.Filter + "\n" + view + "　" +
                            new[]{"名前","更新日時","種類","サイズ"}[tab.SortColumn] + (tab.Descending?" ▼":" ▲");
                        if (tab.TabColor > 0 && !SystemInformation.HighContrast) row.BackColor = TabPalette.Fill(tab.TabColor, list.BackColor);
                        list.Items.Add(row);
                    }
                }
                var removed = new HashSet<FolderTab>();
                suggest.Enabled=suggestions.Count!=0;
                if(!suggest.Enabled)description.Text="自動で選べる候補はありません。手動で選べます。";
                bool bulk=false;
                Action update=()=>{
                    clear.Enabled=close.Enabled=removed.Count>0;
                    hint.Text=removed.Count==0 ? "ピン留めは保護されます。ファイルは削除されません。" :
                        removed.Count+" タブを閉じます。ファイルは削除されません。";
                };
                Action<bool> mark=useSuggestions=>{
                    if(useSuggestions && !CanRemoveTabs(suggestions))return;
                    bulk=true;
                    list.BeginUpdate();
                    try
                    {
                        removed.Clear();
                        if(useSuggestions)removed.UnionWith(suggestions);
                        foreach(ListViewItem row in list.Items)row.Checked=removed.Contains((FolderTab)row.Tag);
                    }
                    finally{list.EndUpdate();bulk=false;}
                    update();
                    if(list.CheckedItems.Count!=0)list.CheckedItems[0].EnsureVisible();
                };
                suggest.Click+=(s,e)=>mark(true);
                clear.Click+=(s,e)=>mark(false);
                list.ItemCheck += (s,e) => {
                    if(bulk)return;
                    var tab = (FolderTab)list.Items[e.Index].Tag;
                    if (e.NewValue == CheckState.Checked)
                    {
                        removed.Add(tab);
                        if (!CanRemoveTabs(removed))
                        {
                            removed.Remove(tab);
                            e.NewValue = CheckState.Unchecked;
                            hint.Text = tab.Pinned ? "ピン留めは閉じられません。" : "各枠と各フォルダーに1つは残してください。";
                            return;
                        }
                    }
                    else removed.Remove(tab);
                    update();
                };
                if (dialog.ShowDialog(this) == DialogResult.OK) RemoveTabs(removed);
            }
        }
        static bool CanCopyToPane(Pane source, Pane target, string[] files)
        {
            return target != source && target.Live && files.Length > 0 &&
                !Actions.AlreadyHere(files, target.Tab.Path) && !Actions.ContainsDestination(files, target.Tab.Path);
        }
        void CopyToPane(int index)
        {
            if (WorkspaceBusy()) return;
            var source = Active;
            var target = Panes[index];
            var files = source.Selection();
            if (!CanCopyToPane(source, target, files))
            {
                TabHint(files.Length == 0 ? "コピーする項目を選んでください" :
                    "コピー先には、選択した項目の外にある別のフォルダーの枠を指定してください");
                return;
            }
            var tab = source.Tab;
            string path = target.Tab.Path;
            // Leave the menu loop before presenting the confirmation dialog.
            BeginInvoke((Action)(() => ConfirmTransfer(source, tab, files, path, target)));
        }
        void AddPaneCopyMenu(ToolStripDropDownButton menu)
        {
            var copy = new ToolStripMenuItem("別の枠へコピー");
            menu.DropDownItems.Add(copy);
            var choices = new ToolStripMenuItem[Panes.Length];
            for (int i = 0; i < choices.Length; i++)
            {
                int index = i;
                choices[i] = AddCommand(copy, "", () => CopyToPane(index), "Ctrl+Alt+" + (i + 1));
            }
            menu.DropDownOpening += (s,e) => {
                copy.Enabled = !IsTransferring && Active.List.SelectedIndices.Count > 0 && Panes.Any(p => p != Active && p.Live);
            };
            copy.DropDownOpening += (s,e) => {
                var files = Active.Selection();
                for (int i = 0; i < choices.Length; i++)
                {
                    var target = Panes[i];
                    var item = choices[i];
                    item.Available = target.Live && target != Active;
                    if (!item.Available) continue;
                    item.Text = MenuText("枠 " + (i + 1) + "　" + target.Tab.Title);
                    item.ToolTipText = target.Tab.Path;
                    item.Enabled = CanCopyToPane(Active, target, files);
                }
            };
        }
        void ConfirmTransfer(Pane source, FolderTab tab, string[] files, string path, Pane copyTarget = null, bool moveToPane = false)
        {
            if (closing || IsDisposed || WorkspaceBusy() || source != Active || tab != source.Tab ||
                !files.SequenceEqual(source.Selection(), StringComparer.OrdinalIgnoreCase)) return;
            bool copy = copyTarget != null && !moveToPane;
            if (copyTarget != null && (!copyTarget.Live || copyTarget.Tab.Path != path)) return;
            var snapshot = source.RecycleSelection();
            string action = copy ? "コピー" : "移動";
            // Use the destination pane's complete listing, even when its display is filtered.
            // Don't synchronously scan unopened favorites or removable media to prepare this dialog.
            var folders = source.SelectedFolderNames();
            bool knownMerge = folders.Count > 0 && Panes.Any(p => SamePlace(p.Tab.Path, path) && p.ContainsFolderNames(folders));
            int extra = folders.Count > 0 ? 53 : 0;
            using (var dialog = new Form { Font = Font, Text = action + "先の確認", ClientSize = new Size(552,303 + extra),
                FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
                StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, BackColor = ExplorerColors.Surface,
                AutoScaleDimensions = new SizeF(96,96), AutoScaleMode = AutoScaleMode.Dpi })
            {
                var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel,
                    Left = 425, Top = 253 + extra, Width = 107, Height = 34, TabIndex = 0 };
                var move = new Button { Text = (knownMerge ? "結合して" : "ここに") + action, DialogResult = DialogResult.OK,
                    Left = 290, Top = 253 + extra, Width = 126, Height = 34, TabIndex = 1,
                    BackColor = ExplorerColors.Accent, ForeColor = ExplorerColors.OnAccent, FlatStyle = FlatStyle.Flat };
                move.FlatAppearance.BorderSize = 0;
                var title = new Label { Text = files.Length.ToString("N0") + " 件を" + action + "しますか？", Font = Emphasis,
                    AutoSize = true, Left = 18, Top = 14 };
                var names = new ListBox { Left = 20, Top = 42, Width = 512, Height = 78, BorderStyle = BorderStyle.None,
                    BackColor = ExplorerColors.Toolbar, HorizontalScrollbar = true, IntegralHeight = false,
                    AccessibleName = action + "する項目", TabIndex = 2 };
                names.Items.AddRange(files.Select(Path.GetFileName).ToArray());
                dialog.Controls.AddRange(new Control[] { cancel, move, title, names });
                if (folders.Count > 0)
                {
                    dialog.Controls.Add(new Label { Left = 20, Top = 244, Width = 512, Height = 52,
                        Padding = new Padding(8, 0, 4, 0), TextAlign = ContentAlignment.MiddleLeft,
                        BackColor = knownMerge ? ExplorerColors.Selected : ExplorerColors.Toolbar,
                        ForeColor = ExplorerColors.Ink,
                        Text = action + (knownMerge ? "先に同名フォルダーがあります。中身を結合します。" :
                            "先に同名フォルダーがある場合は中身を結合します。") +
                            (copy ? "\n元の項目は残ります。同名ファイルは Windows の確認に従ってください。" :
                             "\n途中で中断しても、移動済みの項目は元に戻りません。") });
                }
                for (int i = 0; i < 2; i++)
                {
                    string label = action + (i == 0 ? "元" : "先");
                    var caption = new Label { Left = 17, Top = 132 + i*56, Text = label, AutoSize = true,
                        ForeColor = i == 0 ? ExplorerColors.SecondaryInk : ExplorerColors.Accent };
                    var field = new TextBox { Left = 20, Top = 155 + i*56, Width = 512, ReadOnly = true,
                        AccessibleName = label, Text = i == 0 ? tab.Path : path, TabIndex = 3+i };
                    dialog.Controls.AddRange(new Control[] { caption, field });
                    field.Select(field.TextLength, 0);
                    field.ScrollToCaret();
                }
                dialog.CancelButton = cancel;
                dialog.ActiveControl = cancel;
                if (dialog.ShowDialog(this) != DialogResult.OK || closing || IsDisposed) return;
                if (Active != source || tab != source.Tab || !source.StillSelected(snapshot) ||
                    (copyTarget != null && (!copyTarget.Live || copyTarget.Tab.Path != path)))
                {
                    TabHint("項目か" + action + "先が変わったため中止しました。確認してもう一度お試しください");
                    return;
                }
                Transfer(files, path, !copy, false);
            }
        }
        void FillMoveMenu(ToolStripMenuItem menu)
        {
            var items = menu.DropDownItems;
            while (items.Count > 0) items[items.Count-1].Dispose();
            var source = Active;
            var tab = source.Tab;
            var files = source.Selection();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Disambiguate repeated leaf names without querying the filesystem.
            // Include the nearest parent even for a unique leaf.
            var paths=Panes.Where(p=>p!=source && p.Live).Select(p=>p.Tab.Path).Concat(Model.Favorites)
                .Select(FolderAddress.TrimEndSeparators).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var counts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            foreach(var target in paths)
                foreach(var suffix in FolderAddress.Suffixes(target))
                {
                    int n;
                    counts.TryGetValue(suffix,out n);
                    counts[suffix]=n+1;
                }
            Action<string,string> add = (label,path) => {
                if (!seen.Add(PathKey(path))) return;
                var item = AddCommand(menu, MenuText(label), () => {
                    if (WorkspaceBusy() || files.Length == 0) return;
                    // Let WinForms leave its nested menu loop before the dialog consumes Esc.
                    BeginInvoke((Action)(() => ConfirmTransfer(source, tab, files, path)));
                });
                string full=FolderAddress.TrimEndSeparators(path);
                string leaf=FolderAddress.Suffixes(full).First();
                string where=FolderAddress.Suffixes(full).Skip(1).FirstOrDefault(s=>counts[s]==1) ?? full;
                bool showParent=where!=leaf;
                if(showParent && (label.EndsWith("　"+leaf,StringComparison.OrdinalIgnoreCase) ||
                   label.StartsWith("★  ",StringComparison.Ordinal)))
                    where=Path.GetDirectoryName(where) ?? where;
                if(showParent)
                {
                    if(where.Length>48)
                    {
                        int start=where.Length-32;
                        if(Char.IsLowSurrogate(where[start]))start++;
                        where=where.Substring(0,Char.IsHighSurrogate(where[13])?13:14)+"…"+where.Substring(start);
                    }
                    item.ShortcutKeyDisplayString=MenuText(where);
                }
                item.ToolTipText = path;
                item.Enabled = files.Length > 0 && !Actions.AlreadyHere(files, path) && !Actions.ContainsDestination(files, path);
            };
            for (int i=0;i<4;i++)
                if (Panes[i] != source && Panes[i].Live) add("枠 " + (i+1) + "　" + Panes[i].Tab.Title, Panes[i].Tab.Path);
            foreach (string path in Model.Favorites) add("★  " + FolderAddress.Suffixes(path).First(), path);
            if (items.Count == 0) items.Add(new ToolStripMenuItem("別の枠を開くか、お気に入りを登録してください") { Enabled = false });
        }
        Action openSets;
        void AddOrganizers(ToolStripDropDownButton menu)
        {
            var sets = new ToolStripMenuItem("タブセット") { ShortcutKeyDisplayString = "Ctrl+Shift+O" };
            openSets = () => {
                menu.ShowDropDown();
                sets.Select();
                sets.ShowDropDown();
                var items = sets.DropDownItems.OfType<ToolStripMenuItem>();
                var choice = items.Skip(2).FirstOrDefault() ?? items.FirstOrDefault();
                if (choice != null) choice.Select();
            };
            var move = new ToolStripMenuItem("別の枠・お気に入りへ移動");
            menu.DropDownItems.Add(move);
            AddPaneCopyMenu(menu);
            menu.DropDownItems.Add(new ToolStripSeparator());
            menu.DropDownItems.Add(sets);
            move.DropDownOpening += (s,e) => FillMoveMenu(move);
            move.DropDownClosed += (s,e) => {
                if (closing || IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() => {
                    if (move.IsDisposed || move.DropDown.Visible) return;
                    while (move.DropDownItems.Count > 0) move.DropDownItems[move.DropDownItems.Count-1].Dispose();
                    move.DropDownItems.Add("移動先");
                }));
            };
            menu.DropDownOpening += (s,e) => {
                FillSets(sets);
                move.Enabled = !IsTransferring && Active.List.SelectedIndices.Count != 0;
                if (move.DropDownItems.Count == 0) move.DropDownItems.Add("移動先");
            };
        }
    }
}
