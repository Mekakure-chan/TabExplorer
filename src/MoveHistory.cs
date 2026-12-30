using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed class MoveHistory : Form
    {
        readonly SearchField query = new SearchField("ファイル名や移動先で絞り込み　Ctrl+F", "名前や移動先で絞り込み", "履歴の絞り込みを解除")
            { Dock = DockStyle.Fill, AccessibleName = "移動履歴を絞り込み", TabIndex = 0 };
        readonly ListBox folders = new ListBox { AccessibleName = "移動先", TabIndex = 1 };
        readonly ListBox names = new ListBox { AccessibleName = "移動した項目", SelectionMode = SelectionMode.MultiExtended, TabIndex = 2 };
        readonly Label total = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight };
        readonly Label heading = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        readonly LinkLabel empty = new LinkLabel { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            LinkColor = ExplorerColors.Accent, ActiveLinkColor = ExplorerColors.Accent, TabStop = false };
        readonly LocationLabel pathCaption = new LocationLabel { Dock = DockStyle.Fill,
            UseMnemonic = false, Cursor = Cursors.IBeam, AccessibleName = "移動先の表示" };
        readonly TextBox location = new TextBox { ReadOnly = true, Dock = DockStyle.Fill, TabIndex = 3,
            BorderStyle = BorderStyle.None, AccessibleName = "移動先のフルパス" };
        readonly Button copy = new Button { Text = "パスをコピー", AccessibleName = "移動先のパスをコピー", Width = 108 };
        readonly Button open = new Button { AccessibleName = "移動先を新しいタブで開く", DialogResult = DialogResult.OK, Width = 184 };
        readonly ToolTip tips = new ToolTip();
        readonly string target;
        static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
        readonly Dictionary<string, string> labels = new Dictionary<string, string>(Paths);
        string[] moves = new string[0];
        List<IGrouping<string, string>> groups = new List<IGrouping<string, string>>();
        bool rebuilding, automaticSelection;
        string lastDestination;
        int tipRow = -1;

        internal string Destination
        {
            get { return folders.SelectedIndex < 0 ? null : groups[folders.SelectedIndex].Key; }
        }
        internal FolderVisit Visit()
        {
            if (Destination == null) return null;
            var selected = names.SelectedItems.Cast<string>().Select(name => Path.Combine(Destination, name))
                .Distinct(Paths).ToArray();
            var first = selected.FirstOrDefault();
            return new FolderVisit(Destination) { Selected = selected, FocusedPath = first, Anchor = first };
        }

        public MoveHistory(Font font, int pane = 0)
        {
            SuspendLayout();
            Text = "移動履歴";
            target = pane > 0 ? "枠" + pane : "";
            Font = font;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MinimumSize = new Size(450, 324);
            ClientSize = new Size(684, 396);
            BackColor = ExplorerColors.Surface;
            ForeColor = ExplorerColors.Ink;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(13, 12, 13, 10),
                ColumnCount = 2, RowCount = 5 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            var searchBar = new Panel { Dock = DockStyle.Fill, TabIndex = 0 };
            total.Dock = DockStyle.Right;
            total.Width = 156;
            total.ForeColor = ExplorerColors.SecondaryInk;
            searchBar.Controls.Add(query);
            searchBar.Controls.Add(total);
            layout.Controls.Add(searchBar, 0, 0);
            layout.SetColumnSpan(searchBar, 2);
            layout.Controls.Add(new Label { Text = "移動先", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 1);
            layout.Controls.Add(heading, 1, 1);
            layout.Controls.Add(folders, 0, 2);
            layout.Controls.Add(names, 1, 2);
            foreach (var list in new[] { folders, names })
            {
                list.Dock = DockStyle.Fill;
                list.IntegralHeight = false;
                list.BorderStyle = BorderStyle.None;
                list.BackColor = list == folders ? ExplorerColors.Toolbar : ExplorerColors.Surface;
                list.DrawMode = DrawMode.OwnerDrawFixed;
                list.ItemHeight = Font.Height + 13;
                list.DrawItem += DrawRow;
                // Native list boxes normally repaint only the newly exposed area.
                // The count badges and ellipses depend on the entire row width.
                list.SizeChanged += (s, e) => {
                    if (list == names) ClearNameTip();
                    list.Invalidate();
                };
                list.MouseDoubleClick += (s, e) => {
                    if (e.Button == MouseButtons.Left && list.IndexFromPoint(e.Location) >= 0) open.PerformClick();
                };
                list.MouseMove += (s, e) => {
                    if (rebuilding) return;
                    int i = list.IndexFromPoint(e.Location);
                    string text = i < 0 ? "" : list == folders ? groups[i].Key : (string)names.Items[i];
                    if (list == names)
                    {
                        if (tipRow == i) return;
                        tipRow = i;
                        if (i >= 0 && TextRenderer.MeasureText(text, Font).Width <=
                            list.ClientSize.Width - 2 * LogicalToDeviceUnits(8)) text = "";
                    }
                    if (tips.GetToolTip(list) != text) tips.SetToolTip(list, text);
                };
            }
            var pathBar = new Panel { BackColor = ExplorerColors.Rail, Padding = new Padding(8, 6, 8, 0),
                Dock = DockStyle.Fill, TabIndex = 3, Margin = new Padding(3, 6, 3, 3) };
            location.BackColor = pathBar.BackColor;
            location.ForeColor = ExplorerColors.Ink;
            pathBar.Controls.Add(pathCaption);
            pathBar.Controls.Add(location);
            pathCaption.MouseDown += (s, e) => {
                if (e.Button == MouseButtons.Left) { location.Focus(); location.SelectAll(); }
            };
            location.GotFocus += (s, e) => pathCaption.Visible = false;
            location.LostFocus += (s, e) => pathCaption.Visible = Destination != null;
            layout.Controls.Add(pathBar, 0, 3);
            layout.SetColumnSpan(pathBar, 2);
            empty.ForeColor = ExplorerColors.SecondaryInk;
            empty.LinkClicked += (s, e) => ClearQuery();
            pathBar.Controls.Add(empty);
            var bottom = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 0, 0), TabIndex = 4 };
            var close = new Button { Text = "閉じる", Width = 82, DialogResult = DialogResult.Cancel };
            foreach (var button in new[] { copy, open, close })
            {
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = ExplorerColors.Line;
                button.Dock = button == copy ? DockStyle.Left : DockStyle.Right;
                bottom.Controls.Add(button);
            }
            open.FlatAppearance.BorderSize = 0;
            open.ForeColor = ExplorerColors.OnAccent;
            open.BackColor = ExplorerColors.Accent;
            open.EnabledChanged += (s, e) => open.BackColor = open.Enabled ? ExplorerColors.Accent : ExplorerColors.Rail;
            tips.SetToolTip(open, "移動先を開き、右の一覧で選んだ項目を選択します（Enter）");
            tips.SetToolTip(copy, "移動先フォルダーのフルパスをコピー");
            AcceptButton = open;
            CancelButton = close;
            layout.Controls.Add(bottom, 0, 4);
            layout.SetColumnSpan(bottom, 2);
            copy.Click += (s, e) => {
                if (location.TextLength == 0) return;
                try { Clipboard.SetText(location.Text); copy.Text = "コピー済み"; }
                catch (System.Runtime.InteropServices.ExternalException ex)
                { MessageBox.Show(this, ex.Message, "コピーできません"); }
            };
            Controls.Add(layout);
            folders.SelectedIndexChanged += (s, e) => { if (!rebuilding) UpdateNames(null); };
            names.SelectedIndexChanged += (s, e) => {
                if (rebuilding) return;
                automaticSelection = false;
                UpdateAction();
            };
            query.TextChanged += (s, e) => Rebuild();
            query.KeyDown += (s, e) => {
                if (e.KeyData != Keys.Down && e.KeyData != Keys.Up) return;
                e.SuppressKeyPress = true;
                if (groups.Count > 0) folders.SelectedIndex = Math.Max(0, Math.Min(groups.Count - 1,
                    folders.SelectedIndex + (e.KeyData == Keys.Down ? 1 : -1)));
            };
            ActiveControl = folders;
            ResumeLayout(true);
        }

        void DrawRow(object sender, DrawItemEventArgs e)
        {
            var list = (ListBox)sender;
            if (e.Index < 0 || e.Index >= list.Items.Count || (list == folders && e.Index >= groups.Count)) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var bounds = e.Bounds;
            int pad = LogicalToDeviceUnits(8);
            var ink = selected ? ExplorerColors.BadgeInk : ExplorerColors.Ink;
            using (var fill = new SolidBrush(selected ? ExplorerColors.Badge : list.BackColor))
                e.Graphics.FillRectangle(fill, bounds);
            if (selected)
                using (var edge = new SolidBrush(ExplorerColors.Accent))
                    e.Graphics.FillRectangle(edge, bounds.Left, bounds.Top, LogicalToDeviceUnits(3), bounds.Height);
            bounds.Inflate(-pad, 0);
            string text = (string)list.Items[e.Index];
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            if (list == folders)
            {
                string count = groups[e.Index].Count().ToString("N0");
                int width = TextRenderer.MeasureText(count, Font).Width + pad;
                var badge = new Rectangle(bounds.Right - width, bounds.Top + (bounds.Height - Font.Height) / 2, width, Font.Height);
                Chrome.Fill(e.Graphics, badge, selected ? ExplorerColors.Accent : ExplorerColors.Rail, badge.Height / 2);
                TextRenderer.DrawText(e.Graphics, count, Font, badge, selected ? ExplorerColors.OnAccent : ExplorerColors.SecondaryInk,
                    flags | TextFormatFlags.HorizontalCenter);
                bounds.Width -= width + pad;
                text = labels[groups[e.Index].Key];
            }
            TextRenderer.DrawText(e.Graphics, text, Font, bounds, ink, flags | TextFormatFlags.EndEllipsis);
            if (list.Focused) e.DrawFocusRectangle();
        }

        internal void ShowMoves(IEnumerable<string> paths)
        {
            moves = paths.Reverse().ToArray();
            // Compute the shortest unambiguous labels once. A filter must not
            // make two identically named destinations look interchangeable.
            var destinations = moves.Select(Path.GetDirectoryName).Distinct(Paths).ToArray();
            var counts = new Dictionary<string, int>(Paths);
            foreach (string path in destinations)
                foreach (string suffix in FolderAddress.Suffixes(path))
                {
                    int n;
                    counts.TryGetValue(suffix, out n);
                    counts[suffix] = n + 1;
                }
            labels.Clear();
            foreach (string path in destinations)
                labels[path] = FolderAddress.Suffixes(path).First(s => s == path || counts[s] == 1);
            Rebuild();
        }

        void Rebuild()
        {
            string previous = Destination ?? lastDestination;
            // Carry only explicit, still visible choices. A repeated move can produce
            // multiple rows for one path, so remember how many rows were selected.
            var selected = automaticSelection ? null : names.SelectedItems.Cast<string>()
                .GroupBy(name => name, Paths).ToDictionary(g => g.Key, g => g.Count(), Paths);
            var words = SearchTerms.Split(query.Text);
            var patterns = words.Where(w => w.Contains("*") || w.Contains("?")).Select(SearchTerms.NameFilter).ToArray();
            var terms = words.Where(w => !w.Contains("*") && !w.Contains("?")).ToArray();
            var matches = moves.Where(path => terms.All(word =>
                path.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0) &&
                patterns.All(match => match(Path.GetFileName(path)))).ToArray();
            rebuilding = true;
            folders.BeginUpdate();
            try
            {
                folders.Items.Clear();
                groups = matches.GroupBy(Path.GetDirectoryName, Paths).ToList();
                foreach (var group in groups)
                    folders.Items.Add(labels[group.Key] + "　(" + group.Count() + ")");
                if (groups.Count > 0)
                    folders.SelectedIndex = Math.Max(0, groups.FindIndex(g => Paths.Equals(g.Key, previous)));
                total.Text = groups.Count + " か所　" + matches.Length + (words.Length == 0 ? "" : " / " + moves.Length) + " 件";
            }
            finally { folders.EndUpdate(); rebuilding = false; }
            UpdateNames(Paths.Equals(previous, Destination) ? selected : null);
        }

        void ClearNameTip()
        {
            tipRow = -1;
            tips.SetToolTip(names, "");
        }

        void UpdateNames(Dictionary<string, int> selected)
        {
            ClearNameTip();
            if (Destination != null) lastDestination = Destination;
            rebuilding = true;
            names.BeginUpdate();
            try
            {
                names.Items.Clear();
                automaticSelection = false;
                if (Destination != null)
                {
                    foreach (string name in groups[folders.SelectedIndex].Select(Path.GetFileName).OrderBy(n => n, Pane.FileNames))
                    {
                        int row = names.Items.Add(name);
                        int remaining;
                        if (selected != null && selected.TryGetValue(name, out remaining) && remaining > 0)
                        {
                            names.SetSelected(row, true);
                            selected[name] = remaining - 1;
                        }
                    }
                    if (names.Items.Count == 1 && query.Text.Trim().Length > 0 && !names.GetSelected(0))
                    {
                        automaticSelection = true;
                        names.SetSelected(0, true);
                    }
                }
            }
            finally { names.EndUpdate(); rebuilding = false; }
            copy.Enabled = Destination != null;
            copy.Text = "パスをコピー";
            location.Text = pathCaption.Text = Destination ?? "";
            pathCaption.Visible = Destination != null && !location.Focused;
            tips.SetToolTip(pathCaption, location.Text);
            location.Visible = Destination != null;
            const string reset = "絞り込みを解除（Esc）";
            bool noHits = moves.Length != 0 && Destination == null;
            empty.Text = noHits ? "該当する履歴なし　" + reset : "この起動中に記録した移動はありません。";
            empty.LinkArea = noHits ? new LinkArea(empty.Text.Length - reset.Length, reset.Length) : new LinkArea(0, 0);
            empty.TabStop = noHits;
            empty.Visible = Destination == null;
            UpdateAction();
        }

        void UpdateAction()
        {
            int n = names.SelectedIndices.Count;
            heading.Text = "移動した項目　" + (n == 0 ? names.Items.Count + " 件" :
                n + " / " + names.Items.Count + " 件選択");
            open.Enabled = Destination != null;
            open.Text = n == 0 ? (target == "" ? "" : target + "に") + "新しいタブで開く" :
                (target == "" ? "" : target + "の") + "新しいタブで選択";
        }

        void ClearQuery()
        {
            query.Clear();
            query.Focus();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == Keys.Escape && query.TextLength != 0) { ClearQuery(); return true; }
            if (key == (Keys.Control | Keys.F)) { query.Focus(); query.SelectAll(); return true; }
            if (key == (Keys.Control | Keys.A) && location.Focused) { location.SelectAll(); return true; }
            if (key == (Keys.Control | Keys.A) && names.Focused)
            {
                rebuilding = true;
                names.BeginUpdate();
                automaticSelection = false;
                try { for (int i = 0; i < names.Items.Count; i++) names.SetSelected(i, true); }
                finally { names.EndUpdate(); rebuilding = false; }
                UpdateAction();
                return true;
            }
            if (key == (Keys.Control | Keys.C) && names.Focused && names.SelectedItems.Count > 0)
            {
                try { Clipboard.SetText(String.Join(Environment.NewLine, names.SelectedItems.Cast<string>())); }
                catch (System.Runtime.InteropServices.ExternalException ex)
                { MessageBox.Show(this, ex.Message, "コピーできません"); }
                return true;
            }
            return base.ProcessCmdKey(ref msg, key);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }
}
