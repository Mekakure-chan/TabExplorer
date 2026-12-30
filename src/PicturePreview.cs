using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed class PicturePreview : Form
    {
        sealed class PreviewToolbar : ToolStrip
        {
            protected override void WndProc(ref Message message)
            {
                base.WndProc(ref message);
                // Keep the first click on a button when switching back from the file list.
                const int WM_MOUSEACTIVATE = 0x21, MA_ACTIVATEANDEAT = 2, MA_ACTIVATE = 1;
                if (message.Msg == WM_MOUSEACTIVATE && message.Result == (IntPtr)MA_ACTIVATEANDEAT)
                    message.Result = (IntPtr)MA_ACTIVATE;
            }
        }

        sealed class PreviewRenderer : ToolStripSystemRenderer
        {
            readonly ToolStripButton pick;
            public PreviewRenderer(ToolStripButton pick) { this.pick = pick; }
            protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
            {
                if (e.Item != pick || !pick.Enabled) { base.OnRenderButtonBackground(e); return; }
                Color fill = pick.Checked ? ExplorerColors.Accent :
                    pick.Selected ? ExplorerColors.Selected : ExplorerColors.Rail;
                Chrome.Fill(e.Graphics, new Rectangle(Point.Empty, pick.Size), fill,
                    e.ToolStrip.LogicalToDeviceUnits(4));
            }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                if (e.Item == pick && pick.Enabled)
                    e.TextColor = pick.Checked ? ExplorerColors.OnAccent : ExplorerColors.Ink;
                base.OnRenderItemText(e);
            }
        }

        readonly PictureBox canvas = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.FromArgb(42, 45, 49), AccessibleName = "画像プレビュー" };
        readonly PreviewToolbar bar = new PreviewToolbar { Dock = DockStyle.Bottom, GripStyle = ToolStripGripStyle.Hidden,
            BackColor = ExplorerColors.Toolbar, Font = SystemFonts.MessageBoxFont };
        readonly ToolStripLabel position = new ToolStripLabel { Margin = new Padding(8, 1, 0, 1) };
        readonly Label compactStatus = new Label { Dock = DockStyle.Bottom, TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true, UseMnemonic = false, AccessibleName = "プレビューの位置と選択枚数",
            BackColor = ExplorerColors.Rail, ForeColor = ExplorerColors.Ink, Visible = false, Font = SystemFonts.MessageBoxFont };
        int selectedImages;
        readonly ToolStripButton previous = new ToolStripButton("← 前へ"), next = new ToolStripButton("次へ →");
        readonly ToolStripButton pick = new ToolStripButton { AccessibleName = "この画像の選択を切り替える",
            ToolTipText = "仕分けする画像に追加・解除（P）", DisplayStyle = ToolStripItemDisplayStyle.Text, Overflow = ToolStripItemOverflow.Never };
        readonly ToolStripButton showSelection = new ToolStripButton("選択一覧")
            { ToolTipText = "選んだ画像を一覧で見直す（Ctrl+Shift+P）" };
        readonly ToolStripButton history = new ToolStripButton("移動履歴")
            { ToolTipText = "移動先ごとにファイル名を確認（Ctrl+Shift+H）", Visible = false };
        internal void EnableMoveHistory() { history.Visible = true; ArrangeToolbar(); }
        readonly SelectionStrip strip;
        Pane source;
        FolderTab origin;
        string imageInfo = "";
        bool selectionQueued, stripRequested;
        int wheelRemainder;
        static readonly SemaphoreSlim decoder = new SemaphoreSlim(1);
        readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        readonly System.Windows.Forms.Timer changes = new System.Windows.Forms.Timer { Interval = 350 };
        FolderWatch watcher;
        string[] files = new string[0];
        int current, revision;
        bool reading, waitingForRename, selectedOnly;

        public PicturePreview()
        {
            Text = "画像プレビュー";
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(360, 240);
            ShowInTaskbar = false;
            strip = new SelectionStrip(JumpToPick);
            previous.ToolTipText = "前の画像（← または画像上でホイールを上へ）　先頭へは Home";
            next.ToolTipText = "次の画像（→ または画像上でホイールを下へ）　最後へは End";
            showSelection.Click += (s, e) => ToggleStrip();
            previous.AccessibleName = "前の画像";
            next.AccessibleName = "次の画像";
            showSelection.Margin = new Padding(4, 1, 2, 2);
            showSelection.AccessibleName = "選択一覧の表示を切り替える";
            bar.Renderer = new PreviewRenderer(pick);
            previous.Click += (s, e) => Step(-1);
            next.Click += (s, e) => Step(1);
            var close = new ToolStripButton("閉じる") { Alignment = ToolStripItemAlignment.Right,
                ToolTipText = "閉じる（Esc / Space）" };
            pick.Click += (s, e) => TogglePick();
            history.Click += (s, e) => ((MainWindow)Owner).ShowMoveHistory(this);
            close.Click += (s, e) => Close();
            bar.Items.AddRange(new ToolStripItem[] { previous, next, new ToolStripSeparator(), pick, showSelection, history, position, close });
            Controls.Add(canvas);
            Controls.Add(strip);
            Controls.Add(compactStatus);
            Controls.Add(bar);
            bar.SizeChanged += (s, e) => ArrangeToolbar();
            changes.Tick += (s, e) => {
                changes.Stop();
                if (watcher == null || !watcher.Pending) return;
                bool restart;
                // A provider that rejects change notifications must not trigger
                // a cycle of re-decoding the image and registering the same watch.
                if (watcher.Failed) { StopWatching(); return; }
                var paths = watcher.Drain(out restart);
                if (restart) StopWatching();
                if (paths == null || paths.Contains(files[current])) RequestImage();
            };
        }

        // Keep navigation, selection and close on the same row even at the minimum width.
        bool arranging;
        void ArrangeToolbar()
        {
            if (arranging || IsDisposed || Disposing || bar.ClientSize.Width == 0) return;
            arranging = true;
            bar.SuspendLayout();
            try
            {
                bool narrow = bar.ClientSize.Width < LogicalToDeviceUnits(500);
                previous.Text = narrow ? "←" : "← 前へ";
                next.Text = narrow ? "→" : "次へ →";
                int required = bar.Padding.Horizontal + LogicalToDeviceUnits(12);
                int side = narrow ? 1 : LogicalToDeviceUnits(5);
                int vertical = LogicalToDeviceUnits(3);
                foreach (ToolStripItem item in bar.Items)
                {
                    if (item == position || !item.Available) continue;
                    if (item is ToolStripButton)
                        item.Padding = new Padding(side, vertical, side, vertical);
                    required += item.GetPreferredSize(Size.Empty).Width + item.Margin.Horizontal;
                }
                // Reserve room for image dimensions even while the decoder is still reading.
                bool separate = required + Math.Max(LogicalToDeviceUnits(315),
                    position.GetPreferredSize(Size.Empty).Width + position.Margin.Horizontal) > bar.ClientSize.Width;
                position.Available = !separate;
                compactStatus.Padding = new Padding(LogicalToDeviceUnits(7), 0, 0, 0);
                compactStatus.Height = compactStatus.Font.Height + LogicalToDeviceUnits(6);
                compactStatus.Visible = separate;
            }
            finally { bar.ResumeLayout(true); arranging = false; }
        }

        void StopWatching()
        {
            changes.Stop();
            if (watcher != null) watcher.Dispose();
            watcher = null;
        }

        void Notify(FolderWatch changed)
        {
            try
            {
                BeginInvoke((Action)(() => {
                    if (watcher == changed && changed.Pending && !changes.Enabled) changes.Start();
                }));
            }
            catch (InvalidOperationException) {} // The preview closed before the notification arrived.
        }

        async Task WatchDirectory(MainWindow host, string path)
        {
            string directory = Path.GetDirectoryName(path);
            if (watcher != null && String.Equals(watcher.Path, directory, StringComparison.OrdinalIgnoreCase)) return;
            StopWatching();
            var next = await Task.Run(() => FolderWatch.TryOpen(directory, Notify));
            if (next == null) return;
            if (lifetime.IsCancellationRequested || host.RenamePending(directory) ||
                !String.Equals(Path.GetDirectoryName(files[current]), directory, StringComparison.OrdinalIgnoreCase))
            {
                next.Dispose();
                return;
            }
            watcher = next;
            if (next.Pending) changes.Start();
        }

        internal void PauseForRename(PathRename rename)
        {
            if (watcher == null || !rename.Includes(watcher.Path)) return;
            StopWatching();
            waitingForRename = true;
        }

        public void OpenFiles(Pane pane, string[] paths, int index, bool onlySelection)
        {
            history.Visible = ((MainWindow)Owner).HasMoveHistory;
            source = pane;
            origin = pane.Tab;
            files = paths;
            current = index;
            selectedOnly = onlySelection;
            selectedImages = pane.SelectedImageCount();
            wheelRemainder = 0;
            stripRequested = onlySelection;
            RefreshStrip(true);
            RequestImage();
        }

        void ToggleStrip()
        {
            if (!showSelection.Enabled) return;
            stripRequested = !stripRequested;
            RefreshStrip(true);
        }
        void RefreshStrip(bool follow)
        {
            if (source == null) return;
            var entries = stripRequested ? source.SelectedImages(origin) : new Entry[0];
            showSelection.Checked = entries.Length > 0;
            strip.ShowEntries(entries, files[current], follow);
            showSelection.Text = entries.Length > 0 ? "一覧を隠す" : "選択一覧";
            showSelection.ToolTipText = entries.Length > 0 ? "選択一覧を隠す（Ctrl+Shift+P）" :
                selectedImages > 0 ? "選択一覧を表示（Ctrl+Shift+P）" : "画像を選ぶと一覧を表示できます";
        }
        void JumpToPick(string path)
        {
            int index = Array.FindIndex(files, file => String.Equals(file, path, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                // A tile may have been selected in the main window after this review started.
                // Keep the original candidates (including removed ones) available for stepping back.
                int row = source.PreviewRow(origin, path);
                if (row < 0 || !source.List.SelectedIndices.Contains(row)) return;
                index = files.Length;
                Array.Resize(ref files, index + 1);
                files[index] = path;
            }
            if (current == index) return;
            current = index;
            RequestImage();
        }
        internal void FollowRename(PathRename rename)
        {
            if (files.Length == 0) return;
            string displayed = files[current];
            for (int i = 0; i < files.Length; i++)
                if (!rename.IsMove || rename.Includes(Path.GetDirectoryName(files[i])))
                    files[i] = rename.Map(files[i]);
            if (files[current] != displayed) RequestImage();
            else ResumeAfterRename();
        }
        internal void ResumeAfterRename()
        {
            if (waitingForRename) RequestImage();
        }

        internal bool WheelImage(Message message)
        {
            // Use the event location, not the potentially newer cursor position.
            long point = message.LParam.ToInt64();
            long data = message.WParam.ToInt64();
            if (files.Length == 0 || (data & 0xffff) != 0 || ModifierKeys != Keys.None ||
                !canvas.RectangleToScreen(canvas.ClientRectangle).Contains((short)point, (short)(point >> 16)))
            {
                wheelRemainder = 0;
                return false;
            }
            wheelRemainder += (short)(data >> 16);
            int steps = wheelRemainder / 120;
            wheelRemainder %= 120;
            if (steps != 0)
                Step(Math.Max(0, Math.Min(files.Length - 1, current - steps)) - current);
            return true;
        }

        internal void Step(int offset)
        {
            int index = current + offset;
            if (index < 0 || index >= files.Length || index == current) return;
            current = index;
            RequestImage();
        }

        void RequestImage()
        {
            revision++;
            waitingForRename = false;
            strip.ShowCurrent(files[current]);
            previous.Enabled = current > 0;
            next.Enabled = current + 1 < files.Length;
            imageInfo = "　読み込み中…";
            UpdatePick();
            position.ToolTipText = files[current];
            ReplaceImage(null);
            if (!reading) ReadLatest();
        }
        internal void SelectionChanged(Pane pane)
        {
            // A dragged tab retains its identity, even when another list now renders it.
            if (origin != null && pane.Tab == origin) source = pane;
            if (pane != source || selectionQueued || !IsHandleCreated || Disposing) return;
            selectionQueued = true;
            BeginInvoke((Action)(() => {
                selectionQueued = false;
                if (IsDisposed) return;
                selectedImages = source.Tab == origin ? source.SelectedImageCount() : 0;
                if (stripRequested) RefreshStrip(false);
                UpdatePick();
            }));
        }
        void TogglePick()
        {
            int i = source.PreviewRow(origin, files[current]);
            if (i < 0) { UpdatePick(); return; }
            var item = source.List.Items[i];
            item.Selected = !item.Selected;
            if (item.Selected && !selectedOnly && !showSelection.Checked)
            {
                item.Focused = true;
                source.List.EnsureVisible(i);
            }
            UpdatePick();
        }
        void UpdatePick()
        {
            if (source == null || files.Length == 0) return;
            int i = source.PreviewRow(origin, files[current]);
            bool selected = i >= 0 && source.List.SelectedIndices.Contains(i);
            pick.Enabled = i >= 0;
            pick.Checked = selected;
            bool removed = i >= 0 && selectedOnly && !selected;
            Text = Path.GetFileName(files[current]) + (removed ? " — 選択から外した画像" : "") + " — 画像プレビュー";
            pick.Text = i < 0 ? "一覧の対象外" : selected ? "選択を外す" :
                removed ? "選択に戻す" : "選択に追加";
            pick.ToolTipText = i < 0 ? "元のタブにある画像だけを選択できます" : pick.Text + "（P）";
            showSelection.Enabled = selectedImages > 0;
            if (!showSelection.Checked)
                showSelection.ToolTipText = showSelection.Enabled ? "選択一覧を表示（Ctrl+Shift+P）" : "画像を選ぶと一覧を表示できます";
            string count = "";
            if (source.Tab == origin && source.Live)
            {
                int others = Math.Max(0, source.List.SelectedIndices.Count - selectedImages);
                count = "　｜　画像 " + selectedImages + " 枚選択" + (others > 0 ? "・ほか " + others + " 件" : "");
            }
            position.Text = PositionText() + count + imageInfo;
            compactStatus.Text = position.Text;
            ArrangeToolbar();
        }
        string PositionText()
        {
            return (selectedOnly ? "比較候補　" : "") + (current + 1) + " / " + files.Length;
        }

        async void ReadLatest()
        {
            reading = true;
            try
            {
                // Key repeats replace the pending request while one decode is running.
                while (!lifetime.IsCancellationRequested)
                {
                    await decoder.WaitAsync(lifetime.Token);
                    int request = revision;
                    Bitmap image = null;
                    Size originalSize = Size.Empty;
                    string error = null;
                    try
                    {
                        if (lifetime.IsCancellationRequested) return;
                        string path = files[current];
                        var host = (MainWindow)Owner;
                        if (!host.RenamePending(path))
                            await host.TrackRead(path, WatchDirectory(host, path));
                        if (lifetime.IsCancellationRequested || request != revision) continue;
                        if (host.RenamePending(path))
                        {
                            waitingForRename = true;
                            imageInfo = host.MovePending(path) ? "　移動中…" : "　名前変更中…";
                            UpdatePick();
                            return;
                        }
                        var read = Task.Run(() => Pictures.ReadImage(path, new Size(1600, 1200), out originalSize));
                        await host.TrackRead(path, read);
                        image = read.Result;
                    }
                    catch (Exception ex) { error = ex.Message; }
                    finally { decoder.Release(); }

                    if (lifetime.IsCancellationRequested || revision != request)
                    {
                        if (image != null) image.Dispose();
                        continue;
                    }
                    ReplaceImage(image);
                    imageInfo = error == null ? String.Format("　{0} × {1} px", originalSize.Width, originalSize.Height) : "　読み込めません";
                    UpdatePick();
                    position.ToolTipText = error ?? files[current];
                    return;
                }
            }
            catch (OperationCanceledException) {}
            finally { reading = false; }
        }

        void ReplaceImage(Image image)
        {
            var old = canvas.Image;
            canvas.Image = image;
            if (old != null) old.Dispose();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            switch (key)
            {
                case Keys.Control | Keys.Shift | Keys.H: ((MainWindow)Owner).ShowMoveHistory(this); return true;
                case Keys.Control | Keys.Shift | Keys.P:
                    // Held keys follow focus into the preview that this shortcut just opened.
                    if ((msg.LParam.ToInt64() & 0x40000000L) == 0) ToggleStrip();
                    return true;
                case Keys.P:
                    if ((msg.LParam.ToInt64() & 0x40000000L) == 0 && source != null) TogglePick();
                    return true;
                case Keys.Home: Step(-current); return true;
                case Keys.End: Step(files.Length - 1 - current); return true;
                case Keys.PageUp: if (!strip.StepPage(-1)) Step(-1); return true;
                case Keys.PageDown: if (!strip.StepPage(1)) Step(1); return true;
                case Keys.Left: Step(-1); return true;
                case Keys.Right: Step(1); return true;
                case Keys.Space:
                    if ((msg.LParam.ToInt64() & 0x40000000L) == 0) Close();
                    return true;
                case Keys.Escape: Close(); return true;
            }
            return base.ProcessCmdKey(ref msg, key);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                lifetime.Cancel();
                StopWatching();
                changes.Dispose();
                ReplaceImage(null);
                lifetime.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
