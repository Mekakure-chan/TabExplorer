using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed class SelectionStrip : Panel
    {
        sealed class Tile : Button
        {
            public Entry File;
            public bool Attempted;
            public void ClearImage()
            {
                var old = Image;
                Image = null;
                if (old != null) old.Dispose();
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing) ClearImage();
                base.Dispose(disposing);
            }
        }

        readonly Button back = new Button { Text = "‹", AccessibleName = "選択一覧の前のページ" };
        readonly Button next = new Button { Text = "›", AccessibleName = "選択一覧の次のページ" };
        readonly ToolTip tips = new ToolTip();
        readonly Label pageSummary = new Label { TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true, UseMnemonic = false, AccessibleName = "残す画像の表示範囲" };
        readonly Button[] pages = new Button[5];
        readonly Tile[] tiles = new Tile[8];
        readonly Action<string> choose;
        static readonly SemaphoreSlim reader = new SemaphoreSlim(1);
        Entry[] entries = new Entry[0];
        string current;
        int first, perPage = 1;
        bool loading;
        public SelectionStrip(Action<string> choose)
        {
            this.choose = choose;
            Dock = DockStyle.Bottom;
            Font = SystemFonts.MessageBoxFont;
            Visible = false;
            AccessibleName = "選択画像の一覧";
            foreach (var b in new[] {back, next})
            {
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
                Controls.Add(b);
            }
            back.Click += (s, e) => TurnPage(first / perPage - 1);
            next.Click += (s, e) => TurnPage(first / perPage + 1);
            tips.SetToolTip(back, "前のページ（Page Up）");
            tips.SetToolTip(next, "次のページ（Page Down）");
            Controls.Add(pageSummary);
            for (int i = 0; i < pages.Length; i++)
            {
                var button = new Button { FlatStyle = FlatStyle.Flat, TabStop = true, UseVisualStyleBackColor = false };
                button.FlatAppearance.BorderSize = 0;
                button.Click += (s, e) => TurnPage((int)button.Tag);
                pages[i] = button;
                Controls.Add(button);
            }
            for (int i = 0; i < tiles.Length; i++)
            {
                var tile = new Tile { FlatStyle = FlatStyle.Flat, AutoEllipsis = true, UseMnemonic = false,
                    TextImageRelation = TextImageRelation.ImageAboveText, TextAlign = ContentAlignment.BottomCenter,
                    ImageAlign = ContentAlignment.TopCenter, Padding = new Padding(0, 2, 0, 1) };
                tile.FlatAppearance.BorderSize = 1;
                tile.Click += (s, e) => { if (tile.File != null) this.choose(tile.File.Path); };
                Controls.Add(tile);
                tiles[i] = tile;
            }
            int lastWidth = -1;
            Resize += (s, e) => {
                if (ClientSize.Width == lastWidth) return;
                lastWidth = ClientSize.Width;
                Arrange(true);
            };
        }

        public void ShowEntries(Entry[] value, string displayed, bool follow)
        {
            entries = value;
            current = displayed;
            Visible = entries.Length > 0;
            Arrange(follow);
        }
        public void ShowCurrent(string displayed)
        {
            if (current == displayed) return;
            current = displayed;
            Arrange(true);
        }
        internal bool StepPage(int direction)
        {
            if (!Visible || entries.Length <= perPage) return false;
            TurnPage(first / perPage + direction);
            return true;
        }
        void TurnPage(int page)
        {
            int index = page * perPage;
            if (index < 0 || index >= entries.Length || index == first) return;
            first = index;
            Arrange(false);
            choose(entries[first].Path);
        }
        void ArrangePages(int headerHeight)
        {
            bool paged = headerHeight > 0;
            pageSummary.Visible = paged;
            int total = (entries.Length + perPage - 1) / perPage;
            int currentPage = first / perPage;
            int width = LogicalToDeviceUnits(27);
            int visible = paged ? Math.Max(1, Math.Min(Math.Min(total, pages.Length),
                (ClientSize.Width - LogicalToDeviceUnits(190)) / width)) : 0;
            int start = Math.Max(0, Math.Min(currentPage - visible / 2, total - visible));
            int inset = LogicalToDeviceUnits(5);
            int right = ClientSize.Width - inset - visible * width;
            if (paged)
            {
                pageSummary.Text = String.Format("残す画像 {0}枚　{1} / {2} ページ", entries.Length, currentPage + 1, total);
                pageSummary.ForeColor = ExplorerColors.Ink;
                pageSummary.SetBounds(inset, 0, Math.Max(0, right - inset), headerHeight);
            }
            for (int i = 0; i < pages.Length; i++)
            {
                var b = pages[i];
                b.Visible = i < visible;
                if (i >= visible) continue;
                int page = start + i;
                b.Tag = page;
                b.Text = (page + 1).ToString();
                b.AccessibleName = "選択一覧の" + b.Text + "ページ目";
                bool here = page == currentPage;
                b.AccessibleDescription = here ? "現在のページ" : null;
                b.BackColor = here ? ExplorerColors.Accent : ExplorerColors.Surface;
                b.ForeColor = here ? ExplorerColors.OnAccent : ExplorerColors.SecondaryInk;
                b.FlatAppearance.MouseOverBackColor = here ? ExplorerColors.Accent : ExplorerColors.Selected;
                b.SetBounds(right + i * width, 1, width - 2, headerHeight - 2);
            }
        }
        void Arrange(bool follow)
        {
            int arrow = LogicalToDeviceUnits(22);
            int width = Math.Max(1, LogicalToDeviceUnits(93));
            int noArrows = Math.Max(1, Math.Min(tiles.Length, ClientSize.Width / width));
            bool paged = entries.Length > noArrows;
            int left = paged ? arrow : 0;
            int available = Math.Max(1, ClientSize.Width - left * 2);
            perPage = paged ? Math.Max(1, Math.Min(tiles.Length, available / width)) : noArrows;
            int index = follow ? Array.FindIndex(entries, r => r.Path == current) : -1;
            first = Math.Max(0, Math.Min(index >= 0 ? index : first, entries.Length - 1)) / perPage * perPage;
            int header = paged ? Font.Height + LogicalToDeviceUnits(6) : 0;
            Height = header + Font.Height + LogicalToDeviceUnits(61);
            ArrangePages(header);
            back.Visible = next.Visible = paged;
            back.Enabled = first > 0;
            next.Enabled = first + perPage < entries.Length;
            back.SetBounds(0, header, arrow, Height - header);
            next.SetBounds(ClientSize.Width - arrow, header, arrow, Height - header);
            int slot = Math.Min(available / perPage, LogicalToDeviceUnits(130));
            BackColor = ExplorerColors.Rail;
            for (int i = 0; i < tiles.Length; i++)
            {
                var tile = tiles[i];
                var entry = i < perPage && first+i < entries.Length ? entries[first+i] : null;
                if (tile.File == null || entry == null || tile.File.Key != entry.Key)
                {
                    tile.ClearImage();
                    tile.Attempted = false;
                }
                tile.File = entry;
                tile.Visible = entry != null;
                if (entry == null) continue;
                tile.Text = entry.Offline ? entry.Caption : entry.Name;
                bool clipped = TextRenderer.MeasureText(tile.Text, tile.Font).Width > slot - LogicalToDeviceUnits(10);
                tips.SetToolTip(tile, clipped ? tile.Text : null);
                bool active = entry.Path == current;
                tile.BackColor = active ? ExplorerColors.Selected : ExplorerColors.Surface;
                tile.ForeColor = ExplorerColors.Ink;
                tile.FlatAppearance.BorderColor = active ? ExplorerColors.Accent : ExplorerColors.Line;
                tile.FlatAppearance.BorderSize = active ? 2 : 1;
                tile.SetBounds(left + i*slot + 2, header + 2, Math.Max(1, slot-4), Math.Max(1, Height-header-4));
            }
            if (!loading && Visible && IsHandleCreated) LoadVisible();
        }
        async void LoadVisible()
        {
            var preview = FindForm();
            var host = preview == null ? null : preview.Owner as MainWindow;
            if (host == null) return;
            loading = true;
            try
            {
                while (Visible && !IsDisposed && !host.IsDisposed)
                {
                    var tile = Array.Find(tiles, t => t.File != null && !t.Attempted);
                    if (tile == null) break;
                    var entry = tile.File;
                    tile.Attempted = true;
                    if (entry.Offline) continue;
                    var size = new Size(LogicalToDeviceUnits(76), LogicalToDeviceUnits(43));
                    await reader.WaitAsync();
                    Bitmap result = null;
                    try
                    {
                        if (IsDisposed || !Visible || tile.File == null || tile.File.Key != entry.Key ||
                            host.RenamePending(entry.Path)) continue;
                        var job = Task.Run(() => {
                            Size content;
                            return host.Cache.Read(entry, size, System.Threading.CancellationToken.None, out content);
                        });
                        await host.TrackRead(entry.Path, job);
                        result = job.Result;
                        if (!IsDisposed && tile.File != null && tile.File.Key == entry.Key)
                        {
                            tile.ClearImage();
                            tile.Image = result;
                            result = null;
                        }
                    }
                    catch (Exception) { /* The file name remains usable when a thumbnail cannot be decoded. */ }
                    finally { if (result != null) result.Dispose(); reader.Release(); }
                }
            }
            finally { loading = false; }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }
}
