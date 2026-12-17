using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        void BrowseFavorites()
        {
            FlushFilter();
            if (Model.Favorites.Count == 0)
            {
                TabHint("お気に入りはまだありません。Ctrl+D で今の場所を登録できます", "Ctrl+D でお気に入りに登録");
                return;
            }
            var pane = Active;
            var source = pane.Tab;
            using (var chooser = new FavoritePicker(Font, Model.Favorites.ToArray()))
            {
                if (chooser.ShowDialog(this) != DialogResult.OK || closing || pane != Active || pane.Tab != source) return;
                if (chooser.Action == FavoriteAction.Promote || chooser.Action == FavoriteAction.Remove)
                {
                    if (!Model.Favorites.Remove(chooser.LocationPath)) return;
                    bool promote = chooser.Action == FavoriteAction.Promote;
                    if (promote) Model.Favorites.Insert(0, chooser.LocationPath);
                    Dirty();
                    TabHint(promote ? "お気に入りの先頭に表示します" : "お気に入りの登録を解除しました");
                    return;
                }
                if (chooser.Action == FavoriteAction.NewTab) pane.AddTab(chooser.LocationPath, true);
                else pane.Navigate(chooser.LocationPath);
                pane.FocusFiles();
            }
        }
    }

    enum FavoriteAction { Open, NewTab, Promote, Remove }
    sealed class FavoritePicker : Form
    {
        readonly SearchField search = new SearchField("名前や場所で検索　　↑ ↓ で選択", "お気に入りを検索", "検索をクリア")
            { Dock = DockStyle.Top, AccessibleName = "お気に入りを検索", TabIndex = 0 };
        readonly ListBox list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false,
            HorizontalScrollbar = true, BorderStyle = BorderStyle.FixedSingle, AccessibleName = "登録した場所", TabIndex = 1 };
        readonly Label count = new Label { Dock = DockStyle.Top, TextAlign = ContentAlignment.MiddleLeft };
        readonly Button open = new Button { Text = "開く", AutoSize = true, TabIndex = 0 };
        readonly Button add = new Button { Text = "別タブで開く  Ctrl+Enter", AutoSize = true, TabIndex = 1 };
        readonly string[] paths;
        internal string LocationPath { get; private set; }
        readonly Button promote = new Button { Text = "先頭に表示", AutoSize = true, TabIndex = 3 };
        readonly Button remove = new Button { Text = "登録を解除…", AutoSize = true, TabIndex = 4 };
        internal FavoriteAction Action { get; private set; }

        public FavoritePicker(Font font, string[] locations)
        {
            paths = locations;
            Text = "お気に入りを開く";
            Font = font;
            BackColor = ExplorerColors.Surface;
            ForeColor = ExplorerColors.Ink;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = MinimizeBox = false;
            AutoScaleDimensions = new SizeF(96,96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(660,340);
            MinimumSize = new Size(430,250);
            Padding = new Padding(12);
            count.Height = Font.Height + 14;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, TabIndex = 2,
                FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0,6,0,0) };
            var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel, TabIndex = 2 };
            buttons.Controls.AddRange(new Control[]{cancel, add, open, remove, promote});
            promote.Click += (s,e) => Choose(FavoriteAction.Promote);
            remove.Click += (s,e) => Choose(FavoriteAction.Remove);
            list.SelectedIndexChanged += (s,e) => promote.Enabled = list.SelectedItem != null &&
                paths.Length > 0 && (string)list.SelectedItem != paths[0];
            Controls.AddRange(new Control[]{list, buttons, count, search});
            CancelButton = cancel;
            AcceptButton = open;
            open.Click += (s,e) => Choose(FavoriteAction.Open);
            add.Click += (s,e) => Choose(FavoriteAction.NewTab);
            list.FormattingEnabled = true;
            list.Format += (s,e) => {
                string path = (string)e.ListItem;
                e.Value = new FolderTab(path).FolderName + "　　" + path;
            };
            list.MouseDoubleClick += (s,e) => { if (list.IndexFromPoint(e.Location) >= 0) Choose(FavoriteAction.Open); };
            search.TextChanged += (s,e) => RefreshResults();
            search.KeyDown += (s,e) => {
                if (e.KeyData != Keys.Down && e.KeyData != Keys.Up) return;
                if (list.Items.Count != 0)
                    list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, list.SelectedIndex + (e.KeyData == Keys.Down ? 1 : -1)));
                e.SuppressKeyPress = true;
            };
            Shown += (s,e) => search.Focus();
            RefreshResults();
        }

        void RefreshResults()
        {
            var words = SearchTerms.Split(search.Text);
            var keep = (string)list.SelectedItem;
            var matches = paths.Where(p => words.All(word => p.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0)).ToArray();
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                list.Items.AddRange(matches);
                if (matches.Length > 0) list.SelectedIndex = Math.Max(0, Array.IndexOf(matches, keep));
            }
            finally { list.EndUpdate(); }
            open.Enabled = add.Enabled = remove.Enabled = matches.Length != 0;
            promote.Enabled = matches.Length > 0 && (string)list.SelectedItem != paths[0];
            count.Text = matches.Length == 0 ? "一致する場所がありません。Esc で検索を解除できます" :
                matches.Length + " / " + paths.Length + " 件　　Enter で開く　｜　先頭5件は「場所・ドライブ」に表示";
        }

        void Choose(FavoriteAction action)
        {
            if (list.SelectedIndex < 0) return;
            LocationPath = (string)list.SelectedItem;
            if (action == FavoriteAction.Remove && MessageBox.Show(this,
                "お気に入りの登録を解除しますか？\nフォルダーと中身は残ります。\n\n" + LocationPath,
                "お気に入りの解除", MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            Action = action;
            DialogResult = DialogResult.OK;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == (Keys.Control | Keys.Enter)) { Choose(FavoriteAction.NewTab); return true; }
            if (key == Keys.Escape && search.TextLength != 0) { search.Clear(); search.Focus(); return true; }
            if (key == (Keys.Control | Keys.F)) { search.Focus(); search.SelectAll(); return true; }
            return base.ProcessCmdKey(ref msg,key);
        }
    }
}
