using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        void BrowseSets()
        {
            if (WorkspaceBusy()) return;
            FlushFilter();
            using (var picker = new SetPicker(Font, Emphasis, Model.TabSets, Model.PreviousSet, Dirty))
            {
                if (picker.ShowDialog(this) != DialogResult.OK || closing) return;
                if (picker.SaveCurrent) SaveSetDialog();
                else if (picker.Choice == Model.PreviousSet || Model.TabSets.Contains(picker.Choice))
                    ApplySet(picker.Choice);
            }
        }
    }

    // Use only the saved tab descriptions. Previewing a set never opens its folders.
    sealed class SetPicker : Form
    {
        static readonly string[] Layouts = { "", "1画面", "左右2枠", "上下2枠", "4枠", "左2枠・右1枠", "左1枠・右2枠" };
        internal static string Summary(TabSet set)
        {
            return Summary(set.Layout, set.Panes.Sum(p => p.Tabs.Count));
        }
        internal static string Summary(int layout, int total)
        {
            return Layouts[layout] + "　" + total + " タブ";
        }
        readonly SearchField search = new SearchField("セット名で絞り込み", "セット名", "絞り込みを解除")
            { AccessibleName = "セット名で絞り込み", TabIndex = 0 };
        readonly ListBox list = new ListBox { DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false,
            BorderStyle = BorderStyle.FixedSingle, AccessibleName = "保存したタブセット", TabIndex = 1 };
        readonly Label count = Caption(), title = Caption(), summary = Caption(), current = Caption(), path = Caption();
        readonly Button open = new Button { Text = "切り替える", TabIndex = 2 };
        readonly Button cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, TabIndex = 3 };
        readonly Button save = new Button { Text = "現在の配置を保存…", TabIndex = 4 };
        readonly Button previous = new Button { Text = "切り替え前に戻す", TabIndex = 5 };
        readonly Button remove = new Button { Text = "削除…", TabIndex = 6, ForeColor = ExplorerColors.ErrorInk };
        readonly Panel diagram = new Panel();
        readonly List<TabSet> sets;
        readonly Font emphasis;
        internal TabSet Choice { get; private set; }
        internal bool SaveCurrent { get; private set; }

        static Label Caption()
        {
            return new Label { UseMnemonic = false, AutoEllipsis = true, ForeColor = ExplorerColors.SecondaryInk,
                TextAlign = ContentAlignment.MiddleLeft };
        }

        public SetPicker(Font font, Font bold, List<TabSet> saved, TabSet last, Action changed)
        {
            sets = saved;
            emphasis = bold;
            Font = font;
            Text = "タブセットを開く";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = MinimizeBox = false;
            BackColor = ExplorerColors.Surface;
            ForeColor = ExplorerColors.Ink;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(860, 472);
            MinimumSize = new Size(670, 426);
            title.Font = current.Font = emphasis;
            title.ForeColor = current.ForeColor = ExplorerColors.Ink;
            open.FlatStyle = FlatStyle.Flat;
            open.FlatAppearance.BorderSize = 0;
            open.BackColor = ExplorerColors.Accent;
            open.ForeColor = ExplorerColors.OnAccent;
            previous.Enabled = last != null;
            Controls.AddRange(new Control[]{ search, list, count, title, summary, diagram, current, path,
                open, cancel, remove, previous, save });
            AcceptButton = open;
            CancelButton = cancel;
            list.FormattingEnabled = true;
            list.Format += (s,e) => e.Value = ((TabSet)e.ListItem).Name;
            list.DrawItem += DrawRow;
            list.SelectedIndexChanged += (s,e) => Preview();
            list.MouseDoubleClick += (s,e) => {
                if (e.Button == MouseButtons.Left && list.IndexFromPoint(e.Location) >= 0) open.PerformClick();
            };
            diagram.Paint += DrawLayout;
            search.TextChanged += (s,e) => RefreshSets();
            search.KeyDown += (s,e) => {
                if (e.KeyData != Keys.Down && e.KeyData != Keys.Up) return;
                if (list.Items.Count > 0)
                    list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, list.SelectedIndex + (e.KeyData == Keys.Down ? 1 : -1)));
                e.SuppressKeyPress = true;
            };
            open.Click += (s,e) => {
                Choice = list.SelectedItem as TabSet;
                if (Choice != null) DialogResult = DialogResult.OK;
            };
            previous.Click += (s,e) => { Choice = last; DialogResult = DialogResult.OK; };
            save.Click += (s,e) => { SaveCurrent = true; DialogResult = DialogResult.OK; };
            remove.Click += (s,e) => {
                var target = list.SelectedItem as TabSet;
                if (target == null) return;
                if (MessageBox.Show(this, "保存したセット「" + target.Name + "」を削除しますか？\n" +
                    Summary(target) + "\n\n開いているタブやファイルは残ります。", "セットを削除",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                int index = list.SelectedIndex;
                if (sets.Remove(target)) changed();
                RefreshSets();
                if (list.Items.Count > 0) list.SelectedIndex = Math.Min(index, list.Items.Count - 1);
                search.Focus();
            };
            SizeChanged += (s,e) => Arrange();
            Shown += (s,e) => { Arrange(); search.Focus(); };
            Arrange();
            RefreshSets();
        }

        void Arrange()
        {
            int gap = LogicalToDeviceUnits(16), height = ClientSize.Height, width = ClientSize.Width;
            int left = (width - 3 * gap) * 53 / 100, x = left + 2 * gap, right = width - x - gap;
            int h = Font.Height + LogicalToDeviceUnits(7), buttons = Math.Max(h, LogicalToDeviceUnits(34));
            int bottom = height - gap - buttons, end = bottom - gap;
            count.SetBounds(gap, gap, left, h);
            search.SetBounds(gap, gap + h + 4, left, h);
            int top = search.Bottom + gap / 2;
            list.SetBounds(gap, top, left, end - top);
            int row = 2 * Font.Height + gap;
            int rows = Math.Max(1, list.ClientSize.Height / row);
            list.ItemHeight = Math.Min(255, Math.Max(row, list.ClientSize.Height / rows));
            int btn = LogicalToDeviceUnits(106);
            cancel.SetBounds(width - gap - btn, bottom, btn, buttons);
            open.SetBounds(cancel.Left - btn - gap / 2, bottom, btn, buttons);
            save.SetBounds(gap, bottom, LogicalToDeviceUnits(144), buttons);
            previous.SetBounds(save.Right + gap / 2, bottom, LogicalToDeviceUnits(138), buttons);
            remove.SetBounds(previous.Right + gap / 2, bottom, LogicalToDeviceUnits(76), buttons);
            title.SetBounds(x, gap, right, h * 2);
            summary.SetBounds(x, title.Bottom, right, h);
            path.SetBounds(x, end - 2 * h, right, 2 * h);
            path.TextAlign = ContentAlignment.TopLeft;
            current.SetBounds(x, path.Top - h, right, h);
            int y = summary.Bottom + gap / 2;
            diagram.SetBounds(x, y, right, Math.Max(1, current.Top - y - gap / 2));
            diagram.Invalidate();
            list.Invalidate();
        }

        void RefreshSets()
        {
            var words = SearchTerms.Split(search.Text);
            var keep = list.SelectedItem as TabSet;
            var matches = sets.Where(t => words.All(w => t.Name.IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0)).ToArray();
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                list.Items.AddRange(matches);
                if (matches.Length > 0) list.SelectedIndex = Math.Max(0, Array.IndexOf(matches, keep));
            }
            finally { list.EndUpdate(); }
            count.Text = "保存したセット　" + matches.Length + " / " + sets.Count + " 件" +
                (matches.Length > 1 ? "　　↑ ↓ で選択" : "");
            Preview();
        }

        void Preview()
        {
            var set = list.SelectedItem as TabSet;
            open.Enabled = remove.Enabled = set != null;
            open.BackColor = set != null ? ExplorerColors.Accent : SystemColors.Control;
            if (set == null)
            {
                title.Text = sets.Count == 0 ? "保存したセットはありません" : "一致するセットはありません";
                summary.Text = sets.Count == 0 ? "「現在の配置を保存」で登録できます。" : "Esc で絞り込みを解除できます。";
                current.Text = path.Text = diagram.AccessibleName = "";
            }
            else
            {
                title.Text = set.Name;
                int visible = PaneLayout.VisibleCount(set.Layout);
                int hidden = set.Panes.Skip(visible).Sum(p => p.Tabs.Count);
                summary.Text = Summary(set) + (hidden == 0 ? "" : "（うち非表示 " + hidden + " タブ）");
                var tab = set.Panes[set.Active].Current;
                current.Text = "開始位置　枠 " + (set.Active + 1) + "　" + tab.Title;
                path.Text = tab.Path;
                diagram.AccessibleName = String.Join("、", set.Panes.Take(visible).Select((p,i) =>
                    "枠 " + (i + 1) + "　" + p.Current.Title + "　" + p.Tabs.Count + " タブ"));
            }
            diagram.Invalidate();
        }

        const TextFormatFlags Line = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        void DrawRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= list.Items.Count) return;
            var set = (TabSet)list.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var r = e.Bounds;
            using (var fill = new SolidBrush(selected ? ExplorerColors.Badge : ExplorerColors.Field))
                e.Graphics.FillRectangle(fill, r);
            if (selected) using (var ink = new SolidBrush(ExplorerColors.Accent))
                e.Graphics.FillRectangle(ink, r.Left, r.Top, LogicalToDeviceUnits(3), r.Height);
            r.Inflate(-LogicalToDeviceUnits(10), -LogicalToDeviceUnits(5));
            r.Height /= 2;
            TextRenderer.DrawText(e.Graphics, Entry.FitName(set.Name, emphasis, r.Width), emphasis, r,
                selected ? ExplorerColors.BadgeInk : ExplorerColors.Ink, Line);
            r.Y += r.Height;
            TextRenderer.DrawText(e.Graphics, Summary(set) + "　｜　" + set.Panes[set.Active].Current.Title,
                Font, r, selected ? ExplorerColors.BadgeInk : ExplorerColors.SecondaryInk, Line);
            if (list.Focused) e.DrawFocusRectangle();
        }

        void DrawLayout(object sender, PaintEventArgs e)
        {
            var set = list.SelectedItem as TabSet;
            if (set == null) return;
            int gap = LogicalToDeviceUnits(6);
            var grid = new PaneLayout(set.Layout, diagram.Width, diagram.Height, gap, set.Across, set.Down);
            for (int i = 0; i < grid.Count; i++)
            {
                var p = set.Panes[i];
                var r = grid.Bounds(i);
                bool active = i == set.Active;
                if (active)
                {
                    Chrome.Fill(e.Graphics, r, ExplorerColors.Accent, gap);
                    int border = LogicalToDeviceUnits(2);
                    r.Inflate(-border, -border);
                }
                Chrome.Fill(e.Graphics, r, active ? ExplorerColors.Badge : ExplorerColors.Rail, gap);
                r.Inflate(-gap, -gap);
                if (r.Width <= 0 || r.Height < Font.Height) continue;
                var color = active ? ExplorerColors.BadgeInk : ExplorerColors.SecondaryInk;
                int h = Font.Height + 3;
                bool detail = r.Height >= 2 * h;
                bool location = r.Height >= 3 * h;
                r.Y += (r.Height - (location ? 3 : detail ? 2 : 1) * h) / 2;
                r.Height = h;
                string label = "枠 " + (i + 1) + "　" + p.Tabs.Count + " タブ";
                TextRenderer.DrawText(e.Graphics, label, Font, r, color, Line | TextFormatFlags.HorizontalCenter);
                if (!detail) continue;
                r.Y += h;
                TextRenderer.DrawText(e.Graphics, Entry.FitName(p.Current.Title, emphasis, r.Width),
                    emphasis, r, active ? color : ExplorerColors.Ink, Line | TextFormatFlags.HorizontalCenter);
                if (!location) continue;
                string place = FolderAddress.Suffixes(FolderAddress.TrimEndSeparators(p.Current.Path))
                    .Skip(1).FirstOrDefault() ?? p.Current.Path;
                r.Y += h;
                TextRenderer.DrawText(e.Graphics, Entry.FitName(place, Font, r.Width), Font, r, color,
                    Line | TextFormatFlags.HorizontalCenter);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == Keys.Escape && search.TextLength != 0) { search.Clear(); search.Focus(); return true; }
            if (key == (Keys.Control | Keys.F)) { search.Focus(); search.SelectAll(); return true; }
            return base.ProcessCmdKey(ref msg, key);
        }
    }
}
