using System;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed class TabSearch : Form
    {
        readonly Pane[] panes;
        readonly bool hasAliases;
        readonly Label resultCount = new Label { UseMnemonic = false };
        int totalTabs;
        bool fitPending;
        readonly Label selectedInfo = new Label { Dock = DockStyle.Bottom, AutoEllipsis = true,
            UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, Visible = false };
        readonly FolderTab initial;
        readonly Dictionary<FolderTab, string> locations;
        readonly TextBox selectedPath = new TextBox { Dock = DockStyle.Bottom, ReadOnly = true,
            AccessibleName = "選択したタブのフルパス", BackColor = SystemColors.Window, Visible = false };
        readonly SearchField query = new SearchField("タブ名・パス・色などを空白で組み合わせて検索　　↑ ↓ で選択、Enter で切り替え", "タブ名・パス・色などで検索", "タブ検索の入力をクリア")
            { Dock = DockStyle.Top, AccessibleName = "名前またはパス" };
        readonly ListView results = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            HideSelection = false, MultiSelect = false, ShowItemToolTips = true, AccessibleName = "一致するタブ",
            HeaderStyle = ColumnHeaderStyle.Nonclickable };
        readonly Button open = new Button { Text = "このタブに切り替え", AutoSize = true, DialogResult = DialogResult.OK };
        readonly Label empty = new Label { Text = "一致するタブがありません。条件を減らすか、リセットしてください。", Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter, Visible = false };
        public FolderTab Choice { get; private set; }
        FolderTab SelectedTab
        {
            get { return results.SelectedItems.Count == 0 ? null : (FolderTab)results.SelectedItems[0].Tag; }
        }

        readonly ComboBox scope = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "検索する枠", TabIndex = 0 };
        readonly ComboBox status = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "タブの色・状態", TabIndex = 1, DrawMode = DrawMode.OwnerDrawFixed };
        readonly Button reset = new Button { Enabled = false, Text = "リセット", AccessibleName = "検索条件をすべてリセット", TabIndex = 2 };
        const int NoColor = 3;
        bool resetting;

        Control SearchOptions()
        {
            scope.Items.Add("すべての枠");
            for (int i = 0; i < panes.Length; i++) scope.Items.Add(PaneName(i));
            status.Items.AddRange(new[] { "色・状態", "ピン留め", "絞り込み中", "色なし" });
            for (int i = 1; i < TabPalette.Names.Length; i++) status.Items.Add(TabPalette.Names[i]);
            status.ItemHeight = Font.Height;
            status.MaxDropDownItems = status.Items.Count;
            status.DrawItem += DrawStatus;
            scope.SelectedIndex = status.SelectedIndex = 0;
            scope.SelectedIndexChanged += (s,e) => Fill();
            status.SelectedIndexChanged += (s,e) => Fill();
            reset.Click += (s,e) => {
                resetting = true;
                try { scope.SelectedIndex = status.SelectedIndex = 0; query.Clear(); }
                finally { resetting = false; }
                Fill();
                query.Focus();
            };
            var options = new Panel { Dock = DockStyle.Top, TabIndex = 1, Height = Font.Height + 16 };
            options.Controls.AddRange(new Control[] { scope, status, reset, resultCount });
            options.Layout += (s,e) => {
                int gap = LogicalToDeviceUnits(6);
                int h = Math.Max(scope.PreferredHeight, status.PreferredHeight);
                int count = TextRenderer.MeasureText(totalTabs + " / " + totalTabs + " タブ", Font).Width;
                int available = options.ClientSize.Width - count - 3 * gap;
                int clearWidth = Math.Min(LogicalToDeviceUnits(84), Math.Max(0, available / 4));
                int field = Math.Max(0, Math.Min(LogicalToDeviceUnits(132), (available - clearWidth) / 2));
                scope.SetBounds(0, 1, field, h);
                status.SetBounds(scope.Right + gap, 1, field, h);
                reset.SetBounds(status.Right + gap, 0, clearWidth, h + 2);
                resultCount.SetBounds(reset.Right + gap, 0, Math.Max(0, options.ClientSize.Width - reset.Right - gap), h + 2);
            };
            return options;
        }

        void DrawStatus(object sender, DrawItemEventArgs e)
        {
            e.DrawBackground();
            if (e.Index < 0) return;
            var box = e.Bounds;
            box.X += LogicalToDeviceUnits(3);
            if (e.Index >= NoColor)
            {
                int d = LogicalToDeviceUnits(12);
                TabPalette.Dot(e.Graphics, new Rectangle(box.X, box.Y + (box.Height - d) / 2, d, d), e.Index - NoColor);
                box.X += d + LogicalToDeviceUnits(4);
            }
            box.Width = Math.Max(0, e.Bounds.Right - box.X);
            TextRenderer.DrawText(e.Graphics, status.Items[e.Index].ToString(), e.Font, box, e.ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            e.DrawFocusRectangle();
        }

        bool MatchesStatus(FolderTab tab)
        {
            switch (status.SelectedIndex)
            {
                case 0: return true;
                case 1: return tab.Pinned;
                case 2: return !String.IsNullOrEmpty(tab.Filter);
                default: return tab.TabColor == status.SelectedIndex - NoColor;
            }
        }

        // Keep the keyboard target distinct even while the search field has focus.
        void DrawResult(object sender, DrawListViewSubItemEventArgs e)
        {
            if (SystemInformation.HighContrast)
            {
                e.DrawDefault = true;
                return;
            }
            var box = e.Bounds;
            if (box.Width <= 0) return;
            var cell = box;
            box.Inflate(-LogicalToDeviceUnits(e.ColumnIndex == 0 ? 3 : 5), 0);
            // Keep the actual subitem text intact for accessibility and selection details.
            string original = e.SubItem.Text;
            string fitted = e.ColumnIndex == 0 || box.Width <= 0 || original.Length == 0
                ? original : Entry.FitName(original, results.Font, box.Width);
            if (!e.Item.Selected && fitted == original)
            {
                e.DrawDefault = true;
                return;
            }
            var style = e.Item.UseItemStyleForSubItems ? e.Item.SubItems[0] : e.SubItem;
            var back = e.Item.Selected ? ExplorerColors.Accent : style.BackColor;
            var ink = e.Item.Selected ? ExplorerColors.OnAccent : style.ForeColor;
            using (var fill = new SolidBrush(back)) e.Graphics.FillRectangle(fill, cell);
            if (box.Width > 0)
                TextRenderer.DrawText(e.Graphics, fitted, results.Font, box, ink,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                    TextFormatFlags.NoPrefix);
        }

        public TabSearch(Pane[] panes, FolderTab initial)
        {
            this.panes = panes;
            this.initial = initial;
            locations = LocationLabels(panes);
            hasAliases = panes.Any(p => p.State.Tabs.Any(t => !String.IsNullOrEmpty(t.Alias)));
            totalTabs = panes.Sum(p => p.State.Tabs.Count);
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "開いているタブを検索";
            StartPosition = FormStartPosition.CenterParent;
            Font = panes[0].Font;
            BackColor = ExplorerColors.Surface;
            ForeColor = ExplorerColors.Ink;
            resultCount.TextAlign = ContentAlignment.MiddleRight;
            query.TabIndex = 0;
            results.OwnerDraw = !SystemInformation.HighContrast;
            results.DrawColumnHeader += (s,e) => e.DrawDefault = true;
            results.DrawSubItem += DrawResult;
            results.BorderStyle = BorderStyle.FixedSingle;
            results.BackColor = ExplorerColors.Surface;
            results.ForeColor = ExplorerColors.Ink;
            resultCount.ForeColor = ExplorerColors.SecondaryInk;
            selectedInfo.Height = Font.Height + LogicalToDeviceUnits(8);
            selectedInfo.BackColor = ExplorerColors.Badge;
            selectedInfo.ForeColor = ExplorerColors.BadgeInk;
            selectedPath.BorderStyle = BorderStyle.None;
            if (!SystemInformation.HighContrast)
            {
                open.FlatStyle = FlatStyle.Flat;
                open.BackColor = ExplorerColors.Accent;
                open.ForeColor = ExplorerColors.OnAccent;
                open.FlatAppearance.BorderSize = 0;
                open.FlatAppearance.MouseOverBackColor = ExplorerColors.BadgeInk;
            }
            selectedPath.ForeColor = ExplorerColors.BadgeInk;
            selectedPath.BackColor = ExplorerColors.Badge;
            ClientSize = new Size(730, 398);
            MinimumSize = new Size(400, 280);
            Padding = new Padding(10);
            MinimizeBox = false;
            ShowInTaskbar = false;
            var options = SearchOptions();
            var body = new Panel { TabIndex = 2, Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 0) };
            body.Controls.Add(results);
            body.Controls.Add(empty);
            body.Controls.Add(selectedInfo);
            body.Controls.Add(selectedPath);
            empty.BringToFront();
            var footer = new FlowLayoutPanel { TabIndex = 3, Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel };
            footer.Controls.Add(cancel);
            footer.Controls.Add(open);
            AcceptButton = open;
            CancelButton = cancel;
            Controls.Add(body);
            Controls.Add(footer);
            Controls.Add(query);
            Controls.Add(options);
            results.Columns.Add("枠");
            results.Columns.Add("タブ名");
            results.Columns.Add("親フォルダー");
            results.Columns.Add("状態");
            results.SizeChanged += (s, e) => {
                // Wait for the native list to finish resizing. Fitting inside WM_SIZE
                // leaves a stale horizontal scrollbar when the status column collapses.
                if (fitPending || !IsHandleCreated || Disposing || IsDisposed) return;
                fitPending = true;
                BeginInvoke((Action)(() => {
                    fitPending = false;
                    if (IsDisposed || Disposing || !Visible) return;
                    FitColumns();
                    if (results.SelectedIndices.Count != 0) results.EnsureVisible(results.SelectedIndices[0]);
                }));
            };
            results.SelectedIndexChanged += (s, e) => ShowSelection();
            results.MouseDoubleClick += (s, e) => {
                if (e.Button == MouseButtons.Left && results.GetItemAt(e.X, e.Y) != null) open.PerformClick();
            };
            query.TextChanged += (s, e) => Fill();
            query.KeyDown += (s, e) => {
                if (e.KeyData != Keys.Down && e.KeyData != Keys.Up &&
                    e.KeyData != Keys.PageUp && e.KeyData != Keys.PageDown) return;
                e.SuppressKeyPress = true;
                if (results.Items.Count == 0) return;
                int index = results.SelectedIndices.Count == 0 ? 0 : results.SelectedIndices[0];
                int step = e.KeyData == Keys.Down || e.KeyData == Keys.PageDown ? 1 : -1;
                if (e.KeyData == Keys.PageUp || e.KeyData == Keys.PageDown)
                    step *= Math.Max(1, results.ClientSize.Height / Math.Max(1, results.Items[0].Bounds.Height) - 2);
                SelectRow(results.Items[Math.Max(0, Math.Min(results.Items.Count - 1, index + step))]);
            };
            Load += (s, e) => Fill();
            Shown += (s, e) => query.Focus();
            FormClosing += (s, e) => { if (DialogResult == DialogResult.OK) Choice = SelectedTab; };
            ResumeLayout(true);
        }

        void FitColumns()
        {
            int width = Math.Max(0, results.Width - SystemInformation.VerticalScrollBarWidth -
                SystemInformation.BorderSize.Width * 2 - LogicalToDeviceUnits(4));
            bool small = width < LogicalToDeviceUnits(510);
            int pane = LogicalToDeviceUnits(small ? 76 : 86);
            int state = small ? 0 : Math.Min(LogicalToDeviceUnits(224), width * 30 / 100);
            int rest = Math.Max(0, width - pane - state);
            int title = Math.Min(LogicalToDeviceUnits(266), rest * 56 / 100);
            int[] sizes = { pane, title, rest - title, state };
            // Shrink before growing to avoid a transient horizontal scroll bar.
            for (int pass=0; pass<2; pass++)
                for (int i=0; i<sizes.Length; i++)
                {
                    var col = results.Columns[i];
                    if (pass==0 ? col.Width > sizes[i] : col.Width < sizes[i]) col.Width = sizes[i];
                }
            string header = rest - title < LogicalToDeviceUnits(105) ? "場所" : hasAliases ? "フォルダーの場所" : "親フォルダー";
            if (results.Columns[2].Text != header) results.Columns[2].Text = header;
        }

        string PaneName(int index)
        {
            var pane = panes[index];
            string number = "枠" + (index + 1);
            if (!pane.Visible) return number + "  非表示";
            var visible = panes.Where(p => p.Visible).ToArray();
            if (visible.Length <= 1) return number;
            bool stacked = visible.Any(p => p.Left == pane.Left && p.Top != pane.Top);
            bool columns = visible.Any(p => p.Left != pane.Left);
            string side = columns ? (pane.Left == visible.Min(p => p.Left) ? "左" : "右") : "";
            string row = stacked ? (pane.Top == visible.Min(p => p.Top) ? "上" : "下") : "";
            return number + "  " + side + row;
        }

        static void SelectRow(ListViewItem row)
        {
            row.Selected = true;
            row.Focused = true;
            row.EnsureVisible();
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == (Keys.Control | Keys.F))
            {
                query.Focus();
                query.SelectAll();
                return true;
            }
            if (selectedPath.Focused && key == (Keys.Control | Keys.A))
            {
                selectedPath.SelectAll();
                return true;
            }
            return base.ProcessCmdKey(ref msg, key);
        }

        // Within each set of same-name tabs, show only as much of the parent path as distinguishes it.
        internal static Dictionary<FolderTab, string> LocationLabels(Pane[] panes)
        {
            return LocationLabelsForTabs(panes.SelectMany(p => p.State.Tabs));
        }

        internal static Dictionary<FolderTab, string> LocationLabelsForTabs(IEnumerable<FolderTab> tabs)
        {
            var labels = new Dictionary<FolderTab, string>();
            var comparer = StringComparer.OrdinalIgnoreCase;
            foreach (var group in tabs.GroupBy(t => t.Title, comparer))
            {
                var parents = group.ToDictionary(t => t, t =>
                    String.IsNullOrEmpty(t.Alias) ? Path.GetDirectoryName(FolderAddress.TrimEndSeparators(t.Path)) ?? t.Path :
                    FolderAddress.TrimEndSeparators(t.Path));
                var counts = new Dictionary<string, int>(comparer);
                foreach (var parent in parents.Values.Distinct(comparer))
                    foreach (string suffix in FolderAddress.Suffixes(parent))
                    {
                        int count;
                        counts.TryGetValue(suffix, out count);
                        counts[suffix] = count + 1;
                    }
                foreach (var entry in parents)
                    labels[entry.Key] = FolderAddress.Suffixes(entry.Value).First(s => counts[s] == 1 || comparer.Equals(s, entry.Value));
            }
            return labels;
        }

        void ShowSelection()
        {
            var tab = SelectedTab;
            open.Enabled = selectedInfo.Visible = selectedPath.Visible = tab != null;
            if (!SystemInformation.HighContrast)
                open.BackColor = tab == null ? ExplorerColors.Rail : ExplorerColors.Accent;
            if (tab != null)
            {
                var row = results.SelectedItems[0];
                string flags = row.SubItems[3].Text;
                selectedInfo.Text = row.Text + "　" + tab.Title + (flags.Length == 0 ? "" : "　｜　" + flags);
                int pane = Array.FindIndex(panes, p => p.State.Tabs.Contains(tab));
                open.Text = pane >= 0 && !panes[pane].Visible ? "枠" + (pane + 1) + "を表示して切り替え" :
                    "枠" + (pane + 1) + "のタブに切り替え";
            }
            else open.Text = "このタブに切り替え";
            selectedPath.Text = tab == null ? "" : tab.Path;
            selectedPath.Select(selectedPath.TextLength, 0);
            selectedPath.ScrollToCaret();
        }
        void Fill()
        {
            if (resetting) return;
            reset.Enabled = query.TextLength > 0 || scope.SelectedIndex != 0 || status.SelectedIndex != 0;
            string term = query.Text.Trim();
            var words = SearchTerms.Split(term);
            const StringComparison match = StringComparison.CurrentCultureIgnoreCase;
            var preferred = term.Length == 0 ? initial : SelectedTab;
            var matches = new List<KeyValuePair<int, ListViewItem>>();
            for (int i = 0; i < panes.Length; i++)
            {
                if (scope.SelectedIndex != 0 && scope.SelectedIndex != i + 1) continue;
                string pane = PaneName(i);
                foreach (var tab in panes[i].State.Tabs)
                {
                    if (!MatchesStatus(tab)) continue;
                    string title = tab.Title;
                    bool byState=false;
                    bool include=true;
                    foreach(string word in words)
                    {
                        if(tab.Path.IndexOf(word,match)>=0 || title.IndexOf(word,match)>=0 || (tab.GroupName ?? "").IndexOf(word,match)>=0) continue;
                        if((word.StartsWith("枠") && pane.StartsWith(word,StringComparison.Ordinal)) ||
                           pane.EndsWith("  "+word,StringComparison.Ordinal) ||
                           (tab == initial && word=="操作中") ||
                           (tab.TabColor != 0 && word == TabPalette.Names[tab.TabColor]) ||
                           (tab.Pinned && (word=="ピン" || word=="ピン留め")) ||
                           (!String.IsNullOrEmpty(tab.Filter) && (word=="絞り込み" || word=="絞り込み中" || tab.Filter.IndexOf(word,match)>=0)))
                            byState=true;
                        else {include=false;break;}
                    }
                    if(!include)continue;
                    int rank = words.Length == 0 ? 0 : byState ? 4 :
                        words.Length == 1 && (String.Equals(title, words[0], match) ||
                            String.Equals(tab.FolderName, words[0], match)) ? 0 :
                        words.All(word => title.IndexOf(word, match) >= 0) ? 1 :
                        words.Any(word => title.IndexOf(word, match) >= 0) ? 2 : 3;
                    var flags = new List<string>();
                    if (tab == initial) flags.Add("操作中");
                    if (!String.IsNullOrEmpty(tab.GroupName)) flags.Add(tab.GroupName);
                    if (tab.Pinned) flags.Add("ピン留め");
                    if (tab.TabColor != 0) flags.Add(TabPalette.Names[tab.TabColor]);
                    if (!String.IsNullOrEmpty(tab.Filter)) flags.Add("絞り込み「" + tab.Filter + "」");
                    string state = String.Join("・", flags);
                    var row = new ListViewItem(new[]{pane, title, locations[tab], state}) {
                        Tag = tab, ToolTipText = tab.Path + (state.Length == 0 ? "" : "\n" + state)
                    };
                    if (tab == initial) row.ForeColor = ExplorerColors.Accent;
                    if (tab.TabColor != 0)
                    {
                        row.UseItemStyleForSubItems = false;
                        row.SubItems[1].BackColor = TabPalette.Fill(tab.TabColor, ExplorerColors.Surface);
                        row.SubItems[1].ForeColor = ExplorerColors.Ink;
                    }
                    matches.Add(new KeyValuePair<int, ListViewItem>(rank, row));
                }
            }
            // Keep the physical tab order within a rank, including when the query is empty.
            ListViewItem selected = null;
            results.BeginUpdate();
            try
            {
                results.Items.Clear();
                int best = -1;
                foreach (var hit in matches.OrderBy(m => m.Key))
                {
                    results.Items.Add(hit.Value);
                    if (best < 0) best = hit.Key;
                    if (selected == null || (hit.Key == best && hit.Value.Tag == preferred)) selected = hit.Value;
                }
            }
            finally { results.EndUpdate(); }
            FitColumns();
            if (selected != null) SelectRow(selected);
            resultCount.Text = String.Format("{0} / {1} タブ", results.Items.Count, totalTabs);
            empty.Visible = results.Items.Count == 0;
            ShowSelection();
        }
    }
}
