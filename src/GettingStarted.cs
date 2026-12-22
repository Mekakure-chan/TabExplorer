using System;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        readonly Button helpButton = new Button { Text = "?", AccessibleName = "基本の使い方",
            FlatStyle = FlatStyle.Flat, TabStop = false, Dock = DockStyle.Right };

        string ActivePosition()
        {
            return expanded==null ? PanePosition(Model.Active) : "枠 "+(Model.Active+1);
        }
        internal string PanePosition(int i)
        {
            string name = "枠 " + (i + 1);
            if (Model.Layout == 1) return name;
            var grid = new PaneLayout(Model.Layout, 100, 100, 2, .5, .5);
            if (i < 0 || i >= grid.Count) return name;
            var rect = grid.Bounds(i);
            string side = rect.Width == 100 ? "" : rect.Left == 0 ? "左" : "右";
            string row = rect.Height == 100 ? "" : rect.Top == 0 ? "上" : "下";
            return name + "（" + side + row + "）";
        }

        [DllImport("shell32.dll", ExactSpelling = true)]
        static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

        static string DownloadsFolder()
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr path;
            int hr = SHGetKnownFolderPath(ref id, 0x4000, IntPtr.Zero, out path); // KF_FLAG_DONT_VERIFY
            try
            {
                Marshal.ThrowExceptionForHR(hr);
                return Marshal.PtrToStringUni(path);
            }
            finally { Marshal.FreeCoTaskMem(path); }
        }

        void AddCommonPlaces(Pane pane)
        {
            drives.DropDownItems.Add(new ToolStripSeparator());
            AddPlace(pane, "ダウンロード", DownloadsFolder);
            AddPlace(pane, "デスクトップ", () => SpecialPath(Environment.SpecialFolder.DesktopDirectory));
            AddPlace(pane, "ドキュメント", () => SpecialPath(Environment.SpecialFolder.MyDocuments));
            AddPlace(pane, "ピクチャ", () => SpecialPath(Environment.SpecialFolder.MyPictures));
            AddPlace(pane, "ユーザーフォルダー", () => Session.Home);
        }
        static string SpecialPath(Environment.SpecialFolder folder)
        {
            return Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        }
        int placeRequest;
        void AddPlace(Pane pane, string title, Func<string> resolve)
        {
            // Resolve only on demand. A redirected folder can be slow or unavailable.
            var item = new ToolStripMenuItem(title);
            item.Click += async (s,e) => {
                FlushFilter();
                int request = ++placeRequest;
                var tab = pane.Tab;
                string oldPath = tab.Path;
                string path = null;
                try { path = await Task.Run(resolve); }
                catch (Exception) { /* Use a readable error and keep the current tab. */ }
                if (closing || IsDisposed || request != placeRequest || pane != Active ||
                    tab != pane.Tab || tab.Path != oldPath) return;
                if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                {
                    Error(new IOException("「" + title + "」の場所を取得できませんでした。"));
                    return;
                }
                FlushFilter();
                pane.Navigate(path);
                pane.FocusFiles();
            };
            drives.DropDownItems.Add(item);
        }

        void ShowGuide()
        {
            if (closing || Active == null) return;
            using (var guide = new Form { Text = "基本の使い方", ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, Font = Font, AutoScaleMode = AutoScaleMode.None,
                BackColor = ExplorerColors.Surface, ForeColor = ExplorerColors.Ink })
            {
                int pad = LogicalToDeviceUnits(18);
                int line = Font.Height + LogicalToDeviceUnits(5);
                var work = Screen.FromControl(this).WorkingArea;
                int width = Math.Min(LogicalToDeviceUnits(558), work.Width - 2 * pad);
                var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
                var footer = new Panel { Dock = DockStyle.Bottom, Height = line + 2 * pad,
                    BackColor = ExplorerColors.Toolbar };
                var close = new Button { Text = "閉じる", DialogResult = DialogResult.OK,
                    Width = LogicalToDeviceUnits(94), Height = line + LogicalToDeviceUnits(9),
                    FlatStyle = FlatStyle.Flat, BackColor = ExplorerColors.Accent, ForeColor = ExplorerColors.OnAccent };
                close.FlatAppearance.BorderSize = 0;
                footer.Controls.Add(close);
                footer.Resize += (s,e) => close.Location = new Point(footer.ClientSize.Width - pad - close.Width,
                                                                      (footer.Height - close.Height) / 2);
                guide.Controls.Add(body);
                guide.Controls.Add(footer);
                var search = new SearchField("使い方を検索　例　ピン留め、Ctrl+Enter", "使い方を検索", "使い方の検索をクリア")
                    { Dock = DockStyle.Top, TabIndex = 0, AccessibleName = "使い方を検索" };
                var header = new Panel { Dock = DockStyle.Top, Height = search.Height + pad, TabIndex = 0,
                    Padding = new Padding(pad, pad / 2, pad, 0), BackColor = ExplorerColors.Toolbar };
                header.Controls.Add(search);
                guide.Controls.Add(header);
                guide.CancelButton = close;
                var count = new Label { AutoSize = true, Left = pad, Top = (footer.Height - line) / 2,
                    ForeColor = ExplorerColors.SecondaryInk };
                footer.Controls.Add(count);
                var entries = new List<Action<string[]>>();
                int y = pad, matches = 0;
                int textWidth = width - 2 * pad - SystemInformation.VerticalScrollBarWidth;
                Action<string,string> row = (title, info) => {
                    var heading = new Label { Text = title, UseMnemonic = false, Font = Emphasis,
                        ForeColor = ExplorerColors.Accent, TextAlign = ContentAlignment.MiddleLeft };
                    heading.SetBounds(pad,0,textWidth,line);
                    body.Controls.Add(heading);
                    int height = TextRenderer.MeasureText(info,Font,new Size(textWidth,Int32.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + LogicalToDeviceUnits(6);
                    var description = new Label { Text = info, UseMnemonic = false };
                    description.SetBounds(pad,0,textWidth,height);
                    body.Controls.Add(description);
                    string text = title + " " + info;
                    entries.Add(words => {
                        bool hit = words.All(word => text.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0);
                        heading.Visible = description.Visible = hit;
                        if (!hit) return;
                        heading.Top = y;
                        description.Top = y + line;
                        y += line + height + LogicalToDeviceUnits(10);
                        matches++;
                    });
                };
                row("操作中の枠　" + ActivePosition(),
                    "青地のタブが操作中です。枠の中をクリックすると、アドレスと絞り込みも切り替わります。");
                row("フォルダーを開く",
                    "左上の「" + drives.Text + "」からダウンロードなどへ移動できます。\n一覧のフォルダーはダブルクリックで開きます。");
                row("今の場所を残して別の場所を開く",
                    "「＋」でタブを追加します。タブの右クリックで別の枠に移動・複製できます。タブが多いときは「16 ﹀」などの数字で、その枠のタブ一覧を開けます。\n閉じたタブは「操作」→「タブの操作」→「閉じたタブを戻す」で開き直せます。");
                row("設定をまとめて変更する",
                    "右上の歯車か Ctrl＋, で開きます。基本設定・高画質化・サムネイル・管理と診断を切り替えて「保存」で反映します。\n一覧の表示形式や隠し項目は「表示」でタブごとに変更できます。");
                row("タブを見分ける",
                    "ほかの枠で開いているタブには青い下線が付きます。長い名前は中央を省略します。\n漏斗は絞り込み中の印です。絞り込みは上部の入力欄の×か一覧で Esc、タブを閉じるにはタブ右端の×を使います。");
                row("画像の解像度を確認する",
                    "画像をクリックするか矢印キーで移ると、左下に幅 × 高さがピクセル単位で表示されます。\nCtrl＋矢印で選択を変えずにフォーカスだけを移動できます。");
                row("サムネイルや詳細一覧を並べ替える",
                    "上部の「↑ 名前」などをクリックして並び順を選びます。↑ は昇順、↓ は降順です。\n右クリックか Ctrl+Shift+R で逆順にできます。並び順はタブごとに記憶します。");
                row("親フォルダーへ移動する",
                    "一覧で Backspace を押すと、1つ上に移動して元のフォルダーを選択します。\nアドレス欄や絞り込み欄の入力中は Alt+↑ で移動できます。");
                row("フォルダーごと移動する",
                    "右クリック →「別の枠へ移動」で移動先を選べます。「操作」からはお気に入りも選べます。\n右上の歯車で別ドライブへのドロップをコピーか移動に設定できます。Ctrl でコピー、Shift で移動します。");
                row("編集とファイル操作",
                    "「操作」→「編集」でコピー・切り取り・貼り付け・パスのコピー・名前の変更・ごみ箱を使えます。\n別の枠への移動・コピーは、項目を選ぶと「操作」の先頭に表示されます。");
                row("新しいフォルダー",
                    "Ctrl+Shift+N でタブの下に名前を入力します。Enter で作成、Esc でキャンセル。\nCtrl+Enter で作成すると、右隣のタブに開きます。");
                row("名前の変更",
                    "項目を選び、少し待ってから名前をもう一度クリックするか、F2 を押します。\nEnter で確定、Esc でキャンセル。編集中に F2 を押すと拡張子も選べます。");
                row("削除と取り消し",
                    "ファイルを1件だけ選んで Delete を押すと、そのままごみ箱へ移動します。\n複数やフォルダーは確認後に削除します。一覧で Ctrl+Z を押すと移動・名前変更・削除を戻せます。");
                row("タブの配置を保存する",
                    "Ctrl+Shift+S で名前を付けて保存し、Ctrl+Shift+O で呼び出せます。\n同じ場所を開いたタブの整理は Ctrl+Shift+D です。");
                row("画像を見比べる",
                    "右下の「サムネイル」（狭いときは四角が4つのボタン）で画像を並べ、Ctrl を押しながら複数枚を選びます。\nSpace でプレビュー、Ctrl+Shift+P で選んだ画像だけを見比べられます。");
                row("下部の表示と選択件数",
                    "右下の青いボタンが現在の表示です。狭いときは四角が4つでサムネイル、横線が3本で詳細一覧です。\nサムネイルで複数選んだときは、左下の件数にマウスを置くと先頭3件までの名前を確認できます。");
                row("ファイルとタブを探し分ける",
                    "「絞り込み」は今のタブの中だけが対象です。Esc で解除できます。\n「タブ検索」（狭いときは虫眼鏡か「検索」）はすべての枠のタブを探します。");
                row("作業する枠を広げる",
                    "「分割」で枠の数と配置を選べます。\n分割中は F11 で今の枠だけを広げ、もう一度押すと元に戻ります。");
                row("複数のフォルダーをまとめて開く",
                    "一覧で選択し Ctrl+Enter で右隣に開きます。ファイルは開きません。\n9件以上は確認があり、一度に開けるのは32件までです。");
                row("前に見たフォルダーへ戻る・進む",
                    "← または → を右クリックし、履歴から場所を選びます。\n1つずつ移動するときは Alt+← または Alt+→ です。");
                row("タブセットを保存・切り替え",
                    "Ctrl+Shift+S で全枠をまとめて保存。Ctrl+Shift+O でセット名を絞り込み、分割と開始位置を確認できます。\n↑ ↓ で選び、Enter で切り替えます。直前の配置には「切り替え前に戻す」で戻れます。");
                row("お気に入りを探す",
                    "Ctrl+Shift+B で名前や場所を検索。★ は F4 に表示する先頭5件です。検索を消すと Alt+↑ ↓ で順番を変更できます。\nEnter で開き、Ctrl+Enter なら別タブに開きます。");
                row("タブのピン留めと解除",
                    "Ctrl+Shift+K で切り替えます。固定した場所からの移動は別タブに開きます。\n閉じるにはピン留めを解除してから Ctrl+W を押します。");
                row("タブの色と別名",
                    "タブを右クリック →「タブの整理 → 色と別名…」または Shift+F2 で設定します。元のフォルダー名は変わりません。");
                var nothing = new Label { Text = "一致する説明がありません。検索語を減らしてください。",
                    AutoSize = true, Left = pad, Top = pad, Visible = false };
                body.Controls.Add(nothing);
                Action refresh = () => {
                    var words = SearchTerms.Split(search.Text);
                    guide.CancelButton = search.TextLength == 0 ? close : null;
                    body.SuspendLayout();
                    try
                    {
                        body.AutoScrollPosition = Point.Empty;
                        y = pad;
                        matches = 0;
                        foreach (var layout in entries) layout(words);
                        nothing.Visible = matches == 0;
                        count.Text = matches + " / " + entries.Count + " 項目　　" +
                            (search.TextLength == 0 ? "PgUp・PgDn で移動" : "Esc で検索を解除");
                    }
                    finally { body.ResumeLayout(true); }
                };
                search.TextChanged += (s,e) => refresh();
                guide.KeyPreview = true;
                guide.KeyDown += (s,e) => {
                    if (e.KeyData == Keys.Escape && search.TextLength > 0) { search.Clear(); search.Focus(); }
                    else if (e.KeyData == (Keys.Control | Keys.F)) { search.Focus(); search.SelectAll(); }
                    else if (e.KeyData == Keys.PageDown || e.KeyData == Keys.PageUp)
                    {
                        int step = Math.Max(line, body.ClientSize.Height - 2 * line);
                        int top = -body.AutoScrollPosition.Y + (e.KeyData == Keys.PageDown ? step : -step);
                        body.AutoScrollPosition = new Point(0, Math.Max(0, top));
                    }
                    else return;
                    e.SuppressKeyPress = true;
                };
                refresh();
                guide.ClientSize = new Size(width, Math.Min(LogicalToDeviceUnits(620), work.Height - 4 * pad));
                guide.Shown += (s,e) => search.Focus();
                guide.ShowDialog(this);
            }
        }
    }
}
