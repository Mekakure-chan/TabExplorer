using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        async void BrowseFavorites()
        {
            FlushFilter();
            if (Model.Favorites.Count == 0)
            {
                TabHint("お気に入りはまだありません。Ctrl+D で今の場所を登録できます", "Ctrl+D でお気に入りに登録");
                return;
            }
            var pane = Active;
            var source = pane.Tab;
            var favorites = Model.Favorites;
            using (var chooser = new FavoritePicker(Font, Emphasis, favorites, Dirty))
            {
                if (chooser.ShowDialog(this) != DialogResult.OK || closing || pane != Active || pane.Tab != source ||
                    favorites != Model.Favorites || !favorites.Contains(chooser.LocationPath)) return;
                await OpenFavorite(pane, chooser.LocationPath, chooser.NewTab);
            }
        }

        int? pendingFavorite;
        internal async Task OpenFavorite(Pane pane, string path, bool newTab)
        {
            if (closing || pane != Active || !Model.Favorites.Contains(path)) return;
            FlushFilter();
            var tab = pane.Tab;
            string origin = tab.Path;
            int request = ++placeRequest;
            pendingFavorite = request;
            bool available = false;
            try
            {
                // Probe only the chosen folder and stop at the first entry, even on a slow volume.
                available = await Task.Run(() => {
                    using (var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator())
                        entries.MoveNext();
                    return true;
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (System.Security.SecurityException) { }
            finally { if (pendingFavorite == request) pendingFavorite = null; }
            if (closing || IsDisposed || !Enabled || request != placeRequest || pane != Active ||
                !pane.Live || pane.Tab != tab || tab.Path != origin || !Model.Favorites.Contains(path)) return;
            if (!available)
            {
                TabHint("お気に入りを開けません。保存先や接続を確認してください　" + path,
                    "お気に入りを開けません。保存先や接続を確認してください");
                return;
            }
            if (newTab) pane.AddTab(path, true);
            else pane.Navigate(path);
            pane.FocusFiles();
        }
    }

    sealed class FavoriteEntry
    {
        internal readonly string Location, Name;
        internal readonly int Rank;
        internal string Branch;
        readonly string[] parents;

        FavoriteEntry(string location, int index)
        {
            Location = location;
            Rank = index + 1;
            string path = FolderAddress.TrimEndSeparators(location);
            string root = Path.GetPathRoot(path);
            var parts = path.Substring(root.Length).Split(new[]{ '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            Name = parts.Length == 0 ? root : parts.Last();
            parents = parts.Length == 0 ? new string[0] : parts.Take(parts.Length - 1).Reverse().Concat(new[]{root}).ToArray();
            Branch = parents.FirstOrDefault() ?? "";
        }

        // Compare from the leaf towards the root, once per registration, not on every keystroke.
        internal static FavoriteEntry[] Describe(IEnumerable<string> paths)
        {
            var entries = paths.Select((p,i) => new FavoriteEntry(p,i)).ToArray();
            foreach (var group in entries.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (group.Count() < 2) continue;
                var sample = group.First().parents;
                var varies = new bool[group.Max(e => e.parents.Length)];
                foreach (var entry in group)
                {
                    for (int i = 0; i < entry.parents.Length; i++)
                        if (i >= sample.Length || !String.Equals(entry.parents[i], sample[i], StringComparison.OrdinalIgnoreCase))
                            varies[i] = true;
                }
                foreach (var entry in group)
                {
                    var branch = entry.parents.Where((p,i) => varies[i]).Reverse();
                    string hint = String.Join("  ›  ", branch);
                    if (hint.Length > 0) entry.Branch = hint;
                }
            }
            return entries;
        }
        public override string ToString() { return Name + "　" + Location; }
    }

    sealed class FavoritePicker : Form
    {
        readonly SearchField search = new SearchField("名前や場所で検索　　↑ ↓ で選択", "お気に入りを検索", "検索をクリア")
            { AccessibleName = "お気に入りを検索", TabIndex = 0 };
        readonly ListBox list = new ListBox { IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed,
            BorderStyle = BorderStyle.FixedSingle, AccessibleName = "登録した場所", TabIndex = 1 };
        readonly Label count = new Label { TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
            ForeColor = ExplorerColors.SecondaryInk, UseMnemonic = false };
        readonly TextBox path = new TextBox { ReadOnly = true, BorderStyle = BorderStyle.None, Multiline = true,
            BackColor = ExplorerColors.Surface, ForeColor = ExplorerColors.SecondaryInk, TabStop = false,
            AccessibleName = "選択したお気に入りのフルパス" };
        readonly Button open = new Button { Text = "開く", TabIndex = 2 };
        readonly Button add = new Button { Text = "別タブで開く", TabIndex = 3 };
        readonly Button close = new Button { Text = "閉じる", DialogResult = DialogResult.Cancel, TabIndex = 4 };
        readonly Button promote = new Button { Text = "先頭に表示", TabIndex = 5 };
        readonly Button up = new Button { Text = "↑ 上へ", TabIndex = 6 };
        readonly Button down = new Button { Text = "↓ 下へ", TabIndex = 7 };
        readonly Button remove = new Button { Text = "登録を解除…", TabIndex = 8, ForeColor = ExplorerColors.ErrorInk };
        readonly List<string> paths;
        readonly Action changed;
        readonly Font emphasis;
        FavoriteEntry[] entries;
        internal string LocationPath { get; private set; }
        internal bool NewTab { get; private set; }
        FavoriteEntry Current { get { return list.SelectedItem as FavoriteEntry; } }

        public FavoritePicker(Font font, Font bold, List<string> locations, Action onChange)
        {
            paths = locations;
            changed = onChange;
            emphasis = bold;
            Text = "お気に入りを開く";
            Font = font;
            BackColor = ExplorerColors.Surface;
            ForeColor = ExplorerColors.Ink;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = MinimizeBox = false;
            AutoScaleDimensions = new SizeF(96,96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(764, 468);
            MinimumSize = new Size(430, 390);
            open.FlatStyle = FlatStyle.Flat;
            open.FlatAppearance.BorderSize = 0;
            open.ForeColor = ExplorerColors.OnAccent;
            Controls.AddRange(new Control[]{ search, list, count, path, open, add, close, promote, up, down, remove });
            CancelButton = close;
            AcceptButton = open;
            open.Click += (s,e) => Choose(false);
            add.Click += (s,e) => Choose(true);
            promote.Click += (s,e) => Reorder(0);
            up.Click += (s,e) => Reorder(-1);
            down.Click += (s,e) => Reorder(1);
            remove.Click += (s,e) => Unregister();
            list.SelectedIndexChanged += (s,e) => UpdateSelection();
            list.DrawItem += DrawRow;
            list.MouseDoubleClick += (s,e) => {
                if (e.Button == MouseButtons.Left && list.IndexFromPoint(e.Location) >= 0) Choose(false);
            };
            search.TextChanged += (s,e) => RefreshResults();
            search.NavigateResults(list);
            SizeChanged += (s,e) => Arrange();
            Shown += (s,e) => { Arrange(); search.Focus(); };
            entries = FavoriteEntry.Describe(paths);
            Arrange();
            RefreshResults();
        }

        void Arrange()
        {
            int pad = LogicalToDeviceUnits(14), gap = LogicalToDeviceUnits(6);
            int w = ClientSize.Width - pad * 2, h = Math.Max(Font.Height + gap, LogicalToDeviceUnits(32));
            bool narrow = w < LogicalToDeviceUnits(700);
            search.SetBounds(pad, pad, w, search.PreferredHeight);
            count.SetBounds(pad, search.Bottom, w, h);
            int y = ClientSize.Height - pad - h;
            close.SetBounds(pad + w - LogicalToDeviceUnits(80), y, LogicalToDeviceUnits(80), h);
            add.Width = LogicalToDeviceUnits(narrow ? 118 : 168);
            add.Text = narrow ? "別タブで開く" : "別タブで開く  Ctrl+Enter";
            add.SetBounds(close.Left - gap - add.Width, y, add.Width, h);
            open.SetBounds(add.Left - gap - LogicalToDeviceUnits(80), y, LogicalToDeviceUnits(80), h);
            if (narrow) y -= h + gap;
            promote.SetBounds(pad, y, LogicalToDeviceUnits(92), h);
            up.SetBounds(promote.Right + gap, y, LogicalToDeviceUnits(66), h);
            down.SetBounds(up.Right + gap, y, up.Width, h);
            remove.SetBounds(down.Right + gap, y, LogicalToDeviceUnits(110), h);
            int lines = narrow ? 3 : 2;
            path.Height = Font.Height * lines + gap;
            path.SetBounds(pad, y - gap - path.Height, w, path.Height);
            FitPath();
            int row = Font.Height + LogicalToDeviceUnits(10);
            list.SetBounds(pad, count.Bottom, w, Math.Max(row, path.Top - gap - count.Bottom));
            int rows = Math.Max(1, list.ClientSize.Height / row);
            list.ItemHeight = Math.Min(255, Math.Max(row, list.ClientSize.Height / rows));
            // Native list boxes keep their old top row when the window shrinks.
            SearchField.KeepSelectionVisible(list, rows);
            list.Invalidate();
        }

        void FitPath()
        {
            if (!path.IsHandleCreated) return;
            bool overflow = path.TextLength != 0 &&
                (path.GetLineFromCharIndex(path.TextLength - 1) + 1) * Font.Height > path.ClientSize.Height;
            path.ScrollBars = overflow ? ScrollBars.Vertical : ScrollBars.None;
        }

        void DrawRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= list.Items.Count) return;
            var item = (FavoriteEntry)list.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var r = e.Bounds;
            using (var fill = new SolidBrush(selected ? ExplorerColors.Badge : ExplorerColors.Surface))
                e.Graphics.FillRectangle(fill, r);
            if (selected) using (var brush = new SolidBrush(ExplorerColors.Accent))
                e.Graphics.FillRectangle(brush, r.Left, r.Top, LogicalToDeviceUnits(3), r.Height);
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
            Color ink = selected ? ExplorerColors.BadgeInk : ExplorerColors.Ink;
            Color muted = selected ? ink : ExplorerColors.SecondaryInk;
            int gap = LogicalToDeviceUnits(10);
            r.Inflate(-gap, 0);
            var rank = new Rectangle(r.X, r.Y, LogicalToDeviceUnits(40), r.Height);
            bool quick = item.Rank <= 5;
            TextRenderer.DrawText(e.Graphics, (quick ? "★ " : "") + item.Rank, Font, rank,
                quick && !selected && !SystemInformation.HighContrast ? ExplorerColors.Accent : muted, flags);
            int start = rank.Right + gap;
            int width = r.Right - start;
            if (!String.IsNullOrEmpty(item.Branch))
                width = Math.Min(width * 39 / 100, LogicalToDeviceUnits(210));
            TextRenderer.DrawText(e.Graphics, Entry.FitName(item.Name, emphasis, width), emphasis,
                new Rectangle(start, r.Y, width, r.Height), ink, flags);
            start += width + gap;
            if (start < r.Right)
                TextRenderer.DrawText(e.Graphics, Entry.FitName(item.Branch, Font, r.Right - start), Font,
                    new Rectangle(start, r.Y, r.Right - start, r.Height), muted, flags);
            if (list.Focused) e.DrawFocusRectangle();
        }

        string lastLocation;
        void RefreshResults(int fallback = 0)
        {
            var words = SearchTerms.Split(search.Text);
            if (Current != null) lastLocation = Current.Location;
            var matches = entries.Where(p => words.All(word =>
                p.Location.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0)).ToArray();
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                list.Items.AddRange(matches);
                int index = Array.FindIndex(matches, p => p.Location == lastLocation);
                if (matches.Length > 0) list.SelectedIndex = index >= 0 ? index : Math.Min(fallback, matches.Length - 1);
            }
            finally { list.EndUpdate(); }
            count.Text = matches.Length == 0 ? (paths.Count == 0 ? "お気に入りはありません" : "一致する場所がありません。Esc で検索を解除できます") :
                matches.Length + " / " + paths.Count + " 件　　" + (words.Length == 0 ?
                "★ は F4 の先頭5件　｜　Alt+↑ ↓ で移動" : "Esc で検索解除後、順番を変更できます");
            UpdateSelection();
        }

        void UpdateSelection()
        {
            var item = Current;
            open.Enabled = add.Enabled = remove.Enabled = item != null;
            open.BackColor = item == null ? SystemColors.Control : ExplorerColors.Accent;
            promote.Enabled = item != null && item.Rank > 1;
            up.Enabled = promote.Enabled && String.IsNullOrWhiteSpace(search.Text);
            down.Enabled = item != null && item.Rank < paths.Count && String.IsNullOrWhiteSpace(search.Text);
            path.Text = item == null ? "" : item.Location;
            FitPath();
        }

        void Reorder(int delta)
        {
            var item = Current;
            if (item == null || (delta != 0 && !String.IsNullOrWhiteSpace(search.Text))) return;
            int from = paths.IndexOf(item.Location);
            int to = delta == 0 ? 0 : from + delta;
            if (from < 0 || from == to || to < 0 || to >= paths.Count) return;
            paths.RemoveAt(from);
            paths.Insert(to, item.Location);
            Changed(0);
        }

        void Unregister()
        {
            var item = Current;
            if (item == null || MessageBox.Show(this,
                "お気に入りの登録を解除しますか？\nフォルダーと中身は残ります。\n\n" + item.Location,
                "お気に入りの解除", MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            int next = list.SelectedIndex;
            if (paths.Remove(item.Location)) Changed(next);
        }

        void Changed(int next)
        {
            changed();
            entries = FavoriteEntry.Describe(paths);
            RefreshResults(next);
            search.Focus();
        }

        void Choose(bool newTab)
        {
            if (Current == null) return;
            LocationPath = Current.Location;
            NewTab = newTab;
            DialogResult = DialogResult.OK;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == (Keys.Alt | Keys.Up)) { Reorder(-1); return true; }
            if (key == (Keys.Alt | Keys.Down)) { Reorder(1); return true; }
            if (key == (Keys.Control | Keys.Enter)) { Choose(true); return true; }
            if (key == Keys.Escape && search.TextLength != 0) { search.Clear(); search.Focus(); return true; }
            if (key == (Keys.Control | Keys.F)) { search.Focus(); search.SelectAll(); return true; }
            return base.ProcessCmdKey(ref msg,key);
        }
    }
}
