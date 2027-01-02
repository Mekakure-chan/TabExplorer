using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Drawing;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow : Form, IMessageFilter
    {
        internal readonly TransferActivity Activity = new TransferActivity();
        readonly string file;
        internal readonly Session Model;
        internal readonly ThumbnailCache Cache;
        internal readonly Pane[] Panes = new Pane[4];
        internal Pane Active;
        readonly Icon applicationIcon;
        internal readonly Font Symbols, Emphasis;
        readonly Font uiFont;
        readonly Button detailsButton = new StatusViewButton(false), picturesButton = new StatusViewButton(true);
        readonly Button expandButton = new Button { Dock = DockStyle.Right, FlatStyle = FlatStyle.Flat,
            TabStop = false, UseMnemonic = false, Visible = false };
        // A temporary focus view should never change the saved split or unload the other lists.
        Pane expanded;
        bool placing, changingLayout;
        Pane hiddenWorkPane;
        internal void BeginPaneAction()
        {
            if (!changingLayout && !placing) hiddenWorkPane = null;
        }
        readonly ToolTip viewTips = new ToolTip();
        internal readonly bool HasSymbols;
        readonly System.ComponentModel.Container popupMenus = new System.ComponentModel.Container();
        readonly Panel area = new Panel { Dock = DockStyle.Fill };
        Action cancelDividerDrag;
        readonly Panel vertical = new Panel { Cursor = Cursors.VSplit },
                       horizontal = new Panel { Cursor = Cursors.HSplit };
        readonly ToolStrip bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top,
            Padding = new Padding(5, 4, 5, 4), RenderMode = ToolStripRenderMode.System, CanOverflow = false };
        readonly ToolStripDropDownButton drives, order;
        int orderStyle, shownOrder = -1;
        readonly ToolStripButton back, forward, up;
        readonly FolderTrail trail;
        readonly TextBox address = new WordTextBox { AccessibleName = "フォルダーのアドレス",
            AccessibleDescription = "ファイルのパスを入力すると、そのファイルを一覧で選択します" };
        readonly SearchField filter = new SearchField("名前で絞り込み", "絞り込み", "入力欄の絞り込みを解除")
            { AccessibleName = "名前で絞り込み" };
        const int SaveDelay = 650, SaveRetryDelay = 10000;
        readonly Timer save = new Timer { Interval = SaveDelay }, pictures = new Timer { Interval = 30 },
                       filterDelay = new Timer { Interval = 160 };
        readonly Button historyButton = new Button { Text = "移動履歴", FlatStyle = FlatStyle.Flat,
            Dock = DockStyle.Right, TabStop = false, Visible = false, AccessibleName = "移動履歴" };
        sealed class FooterLabel : Label
        {
            protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
            {
                // Label can briefly restore its original width (100 px) on TextChanged.
                // Keep the bottom dock's width even between layout passes.
                if (Dock == DockStyle.Bottom && Parent != null)
                    width = Parent.DisplayRectangle.Width;
                base.SetBoundsCore(x, y, width, height, specified);
            }
        }
        readonly Label notice =
            new FooterLabel { Dock = DockStyle.Bottom, Height = 22, Visible = false, AutoEllipsis = true,
                        UseMnemonic = false, Padding = new Padding(6, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft };
        bool updating, ready, closing, canClose, summaryQueued;
        // Accessed only by UI continuations. One ordinary reader, with a spare
        // for another pane if the first reader has been blocked for several ticks.
        readonly Dictionary<Pane, Stopwatch> pictureReads = new Dictionary<Pane, Stopwatch>();
        bool CanReadPicture()
        {
            return !closing && !IsDisposed && WindowState != FormWindowState.Minimized &&
                (pictureReads.Count == 0 ||
                 (pictureReads.Count == 1 && pictureReads.Values.First().ElapsedMilliseconds >= (BusyReading ? 500 : 120)));
        }
        int turn, operations;
        internal bool IsTransferring { get { return operations > 0; } }
        Task pendingSave = Task.FromResult(true);
        string saveError, operationMessage;
        uint? retrySequence;

        [DllImport("user32.dll")]
        static extern bool AddClipboardFormatListener(IntPtr handle);
        [DllImport("user32.dll")]
        static extern bool RemoveClipboardFormatListener(IntPtr handle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool SetProp(IntPtr handle, string name, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr RemoveProp(IntPtr handle, string name);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Program.WindowMarker != null) SetProp(Handle, Program.WindowMarker, new IntPtr(1));
            AddClipboardFormatListener(Handle);
            Application.AddMessageFilter(this);
        }
        protected override void OnHandleDestroyed(EventArgs e)
        {
            Application.RemoveMessageFilter(this);
            if (Program.WindowMarker != null) RemoveProp(Handle, Program.WindowMarker);
            RemoveClipboardFormatListener(Handle);
            base.OnHandleDestroyed(e);
        }
        // Child controls receive XButtons before the form. Consume both halves so
        // DefWindowProc cannot translate the same press into another navigation.
        bool IMessageFilter.PreFilterMessage(ref Message m)
        {
            const int KeyDownMessage = 0x0100;
            // The normal UI queue already receives these. Ignore mouse motion,
            // background refreshes and messages to the progress dialog itself.
            if (operations != 0 && (m.Msg == KeyDownMessage || m.Msg == 0x0104 ||
                m.Msg == 0x0201 || m.Msg == 0x0204 || m.Msg == 0x0207 ||
                m.Msg == 0x020A || m.Msg == 0x020B || m.Msg == 0x020E))
            {
                var inputControl = Control.FromChildHandle(m.HWnd);
                if (inputControl != null && inputControl.FindForm() == this)
                    Activity.Input(Stopwatch.GetTimestamp());
            }
            if ((m.Msg == 0x0201 || m.Msg == 0x0204 || m.Msg == 0x0207) &&
                Active != null && Active.EditingName && !(Control.FromHandle(m.HWnd) is TextBoxBase))
                Active.SubmitName(false);
            if (pendingFavorite == placeRequest &&
                (m.Msg == KeyDownMessage || m.Msg == 0x0201 || m.Msg == 0x0204 || m.Msg == 0x0207))
                ++placeRequest;
            if (m.Msg == KeyDownMessage && m.WParam.ToInt32() == (int)Keys.Enter &&
                ModifierKeys == Keys.Control && drives != null && drives.DropDown.Visible)
            {
                var item = drives.DropDownItems.OfType<ToolStripMenuItem>()
                    .FirstOrDefault(x => x.Selected && x.Tag is FavoriteEntry);
                if (item != null)
                {
                    drives.HideDropDown();
                    item.PerformClick();
                    return true;
                }
            }
            const int MouseWheel = 0x020A;
            if (m.Msg == MouseWheel && preview != null && !preview.IsDisposed && preview.Enabled)
            {
                var control = Control.FromChildHandle(m.HWnd);
                if (control != null && control.FindForm() == preview) return preview.WheelImage(m);
            }
            const int XDown = 0x020B, XUp = 0x020C, XDoubleClick = 0x020D;
            if (hiddenWorkPane != null && (m.Msg == 0x0100 || m.Msg == MouseWheel || m.Msg == 0x0201 ||
                m.Msg == 0x0204 || m.Msg == 0x0207))
            {
                // Only activity inside a pane counts. Picking another layout from
                // the toolbar must not consume the return destination.
                var control = Control.FromChildHandle(m.HWnd);
                if (control != null && area.Contains(control) &&
                    (control is FileList || control is FolderButton || control is TabStrip))
                    BeginPaneAction();
            }
            if (m.Msg != XDown && m.Msg != XUp && m.Msg != XDoubleClick) return false;
            int button = (int)((m.WParam.ToInt64() >> 16) & 0xffff);
            if (button != 1 && button != 2) return false;
            var target = Control.FromChildHandle(m.HWnd);
            if (target == null || target.FindForm() != this) return false;
            if (m.Msg != XUp && (m.WParam.ToInt64() & 0x13) == 0)
            {
                Pane pane = null;
                for (var c = target; c != null && pane == null; c = c.Parent)
                    pane = c as Pane;
                NavigateHistory(pane ?? Active, button == 2);
            }
            return true;
        }
        void ShowParents()
        {
            var pane = Active;
            if (!ready || closing || pane == null) return;
            FlushFilter();
            var tab = pane.Tab;
            string origin = tab.Path;
            string child = FolderAddress.TrimEndSeparators(origin);
            if (child.Length <= Path.GetPathRoot(child).Length) return;
            var menu = CreatePopupMenu();
            menu.ShowImageMargin = false;
            menu.Font = Font;
            while (child.Length > Path.GetPathRoot(child).Length)
            {
                string parent = Path.GetDirectoryName(child);
                if (String.IsNullOrEmpty(parent)) break;
                string select = child;
                string name = Path.GetFileName(parent);
                string label = String.IsNullOrEmpty(name) ? parent : name;
                label = Entry.FitName(label, Font, LogicalToDeviceUnits(320));
                var item = new ToolStripMenuItem(MenuText(label), null, (s,e) => {
                    if (Active == pane && pane.Tab == tab && tab.Path == origin)
                        pane.OpenAncestor(parent, select, (ModifierKeys & Keys.Control) != 0);
                });
                int levels = menu.Items.Count + 1;
                item.ShortcutKeyDisplayString = levels == 1 ? "1 つ上" : levels + " 階層上";
                item.ToolTipText = parent + "\nCtrl+クリックで隣のタブに開く";
                menu.Items.Add(item);
                child = parent;
            }
            if (menu.Items.Count == 0) { menu.Dispose(); return; }
            viewTips.Hide(trail);
            menu.Show(trail, new Point(0, trail.Height));
            menu.Items[0].Select();
        }
        void ShowVisits(bool ahead)
        {
            var pane = Active;
            if (!ready || closing || pane == null) return;
            FlushFilter();
            var tab = pane.Tab;
            var visits = ahead ? tab.Forward : tab.Back;
            if (visits.Count == 0) return;
            var menu = CreatePopupMenu();
            menu.ShowImageMargin = false;
            menu.Font = Font;
            int count = Math.Min(15, visits.Count);
            var labels = FolderAddress.HistoryLabels(visits.Skip(visits.Count - count)
                .Select(v => v.Path).Concat(new[]{tab.Path}),
                name => Entry.FitName(name, Font, LogicalToDeviceUnits(160)),
                name => Entry.FitName(name, Font, LogicalToDeviceUnits(280)));
            for (int i = 1; i <= count; i++)
            {
                int steps = i;
                var visit = visits[visits.Count - steps];
                string path = visit.Path;
                var item = new ToolStripMenuItem(MenuText(labels[path]), null, (s, e) => {
                    if (Active != pane || pane.Tab != tab || visits.Count < steps ||
                        visits[visits.Count - steps] != visit) return;
                    pane.History(ahead, steps, (ModifierKeys & Keys.Control) != 0);
                });
                item.ToolTipText = path + "\nCtrl+クリックで隣のタブに開く";
                item.ShortcutKeyDisplayString = steps + (ahead ? " つ進む" : " つ戻る");
                menu.Items.Add(item);
            }
            var bounds = (ahead ? forward : back).Bounds;
            bar.ShowItemToolTips = false;
            menu.Closed += (s,e) => { if (!bar.IsDisposed) bar.ShowItemToolTips = true; };
            menu.Show(bar, new Point(bounds.Left, bounds.Bottom));
        }
        void NavigateHistory(Pane pane, bool forwardDirection)
        {
            if (!ready || closing || !Enabled || pane == null || !pane.Live) return;
            if ((forwardDirection ? pane.Tab.Forward : pane.Tab.Back).Count == 0) return;
            FlushFilter();
            pane.History(forwardDirection);
        }
        protected override void WndProc(ref Message message)
        {
            const int ClipboardUpdated = 0x031D, AppCommand = 0x0319;
            if (message.Msg == AppCommand)
            {
                int command = (int)((message.LParam.ToInt64() >> 16) & 0xfff);
                if (command == 1 || command == 2)
                {
                    NavigateHistory(Active, command == 2);
                    message.Result = new IntPtr(1);
                    return;
                }
            }
            if (message.Msg == 0x0219) DeviceChanged(message.WParam, message.LParam);
            base.WndProc(ref message);
            if (message.Msg == ClipboardUpdated) ClipboardChanged();
        }

        readonly Timer resultTimeout = new Timer { Interval = 10000 };
        string compactResult;
        string OperationMessage
        {
            get { return operationMessage; }
            set { SetResult(value, null); }
        }
        bool tabHintVisible;
        bool renameHintVisible;
        uint? pasteHintSequence;
        internal void TabHint(string message, string compact = null, uint? clipboardSequence = null)
        {
            // Do not hide an interrupted cut/paste or an ongoing transfer.
            if (retrySequence.HasValue || IsTransferring || saveError != null) return;
            SetResult(message, compact ?? message);
            tabHintVisible = true;
            pasteHintSequence = clipboardSequence;
            resultTimeout.Interval = 4500;
        }
        void SetResult(string message, string compact)
        {
            resultTimeout.Stop();
            recentMove = null;
            tabHintVisible = false;
            pasteHintSequence = null;
            renameHintVisible = false;
            resultTimeout.Interval = 10000;
            retrySequence = null;
            operationMessage = message;
            compactResult = compact;
            if (compact != null) resultTimeout.Start();
            RefreshSummary();
        }
        internal static string ResultLine(string full, string compact, string summary, Font font, int width, int selected = 0)
        {
            // Keep the verb and the destination visible even when four panes share a small window.
            const string divider = "　｜　";
            string line = full + divider + summary;
            if (line.Length <= 180 && TextRenderer.MeasureText(line, font).Width <= width) return line;
            line = compact + divider + summary;
            if (line.Length <= 180 && TextRenderer.MeasureText(line, font).Width <= width) return line;
            if (selected > 0)
            {
                line = compact + divider + selected.ToString("N0") + " 件選択";
                if (line.Length <= 180 && TextRenderer.MeasureText(line, font).Width <= width) return line;
            }
            return compact;
        }
        PicturePreview preview;
        readonly HashSet<uint> activeCuts = new HashSet<uint>();
        readonly Queue<string> movedPaths = new Queue<string>();
        MoveHistory history;
        internal bool HasMoveHistory { get { return movedPaths.Count > 0; } }
        internal void ShowMoveHistory(Form owner)
        {
            using (var dialog = new MoveHistory(Font, Model.Active + 1))
            {
                history = dialog;
                try
                {
                    dialog.ShowMoves(movedPaths);
                    if (dialog.ShowDialog(owner) == DialogResult.OK && dialog.Destination != null)
                    {
                        FlushFilter();
                        Active.AddTab(dialog.Destination, true, dialog.Visit());
                    }
                }
                finally { history = null; }
            }
        }
        void RememberMoves(MoveReceipt receipt)
        {
            if (receipt == null || receipt.Paths.Count == 0) return;
            foreach (string path in receipt.Paths)
            {
                if (movedPaths.Count == MoveReceipt.Limit) movedPaths.Dequeue();
                movedPaths.Enqueue(path);
            }
            RefreshSummary();
            if (history != null) history.ShowMoves(movedPaths);
            if (preview != null && !preview.IsDisposed) preview.EnableMoveHistory();
        }
        readonly Dictionary<Task, string> localReads = new Dictionary<Task, string>();
        readonly System.Threading.SemaphoreSlim renameLock = new System.Threading.SemaphoreSlim(1);
        PathRename pendingRename;
        readonly List<PathRename> pendingMoves = new List<PathRename>();
        internal bool MovePending(string path)
        {
            foreach (var batch in pendingMoves)
                if (batch.Includes(path)) return true;
            return false;
        }

        internal bool RenamePending(string path)
        {
            return MovePending(path) || pendingRename != null && pendingRename.Includes(path);
        }
        internal bool ListingRenamePending(string path)
        {
            return MovePending(path) || pendingRename != null && pendingRename.AffectsListing(path);
        }

        // Registration and removal run on the UI thread. A directory rename must
        // wait for descendant enumeration, thumbnail and preview handles to close.
        internal async Task TrackRead(string path, Task read)
        {
            if (read.IsCompleted) { await read; return; }
            localReads.Add(read, path);
            try { await read; }
            finally { localReads.Remove(read); }
        }
        Pane filterOwner;
        FolderTab filterTab;
        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateDirectory(string name, IntPtr security);
        public MainWindow(string sessionFile, Session saved = null)
        {
            file = sessionFile;
            Model = saved ?? Session.Load(file);
            Cache = new ThumbnailCache(Path.GetDirectoryName(Path.GetFullPath(file)), Model.Cache ?? (Model.Cache = new CacheSettings()));
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "TabExplorer v" + Application.ProductVersion;
            Icon = applicationIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Width = 1230;
            Height = 820;
            MinimumSize = new Size(680, 440);
            uiFont = new Font(SystemFonts.MessageBoxFont.FontFamily, Math.Max(10f, SystemFonts.MessageBoxFont.SizeInPoints));
            Font = uiFont;
            Emphasis = new Font(Font, FontStyle.Bold);
            Symbols = new Font("Segoe MDL2 Assets", 10f);
            HasSymbols = Symbols.Name == "Segoe MDL2 Assets";
            StartPosition = FormStartPosition.CenterScreen;
            Controls.Add(area);
            Controls.Add(notice);
            Controls.Add(bar);
            bar.Font = Font;
            address.Font = filter.Font = Font;
            address.BorderStyle = filter.BorderStyle = BorderStyle.None;
            foreach (TextBox field in new[] { address, filter })
            {
                field.Enter += (s, e) => bar.Invalidate();
                field.Leave += (s, e) => bar.Invalidate();
            }
            ApplyColors();
            notice.Visible = true;
            dimensionDelay.Tick += ReadFocusDimensions;
            resultTimeout.Tick += (s, e) => OperationMessage = "";
            notice.Height = Math.Max(28, Font.Height + 8);
            notice.Padding = new Padding(10, 0, 78, 0);
            foreach (var toggle in new[] {picturesButton, detailsButton})
            {
                bool picturesMode = toggle == picturesButton;
                toggle.Text = picturesMode ? "サムネイル" : "詳細一覧";
                toggle.Font = Font;
                toggle.FlatStyle = FlatStyle.Flat;
                toggle.FlatAppearance.BorderSize = 0;
                toggle.Width = picturesMode ? 88 : 74;
                toggle.Dock = DockStyle.Right;
                toggle.TabStop = false;
                toggle.AccessibleName = picturesMode ? "サムネイル表示" : "詳細一覧";
                viewTips.SetToolTip(toggle, toggle.AccessibleName);
                toggle.Click += (s, e) => {
                    var pane = Active;
                    if (pane == null) return;
                    if (pane.Tab.Pictures != picturesMode) pane.SetView(picturesMode);
                    pane.FocusFiles();
                };
                notice.Controls.Add(toggle);
            }
            driveListButton.FlatAppearance.BorderSize = 0;
            driveListButton.Click += (s,e) => ToggleDriveList();
            viewTips.SetToolTip(driveListButton, "ドライブの使用量と空き容量を一覧表示  F8");
            notice.Controls.Add(driveListButton);
            historyButton.FlatAppearance.BorderSize = 0;
            historyButton.Click += (s, e) => RevealRecentMove();
            viewTips.SetToolTip(historyButton, "移動した項目を探す  Ctrl+Shift+H");
            notice.Controls.Add(historyButton);
            expandButton.FlatAppearance.BorderSize = 0;
            expandButton.Click += (s, e) => ToggleExpandedPane();
            notice.Controls.Add(expandButton);
            helpButton.FlatAppearance.BorderSize = 0;
            helpButton.Click += (s,e) => ShowGuide();
            viewTips.SetToolTip(helpButton, "基本の使い方を開く  F1");
            notice.Controls.Add(helpButton);
            // Updating label text during its own size event can reset the docked width.
            notice.SizeChanged += (s,e) => {
                if (!ready || closing || summaryQueued || !IsHandleCreated) return;
                summaryQueued = true;
                BeginInvoke((Action)(() => {
                    summaryQueued = false;
                    if (!IsDisposed && !closing) RefreshSummary();
                }));
            };
            transferSpace.Tick += (s,e) => { transferSpace.Stop(); RefreshChangedDrive(); };
            notice.MouseDown += (s, e) => { if (Active != null && e.Button == MouseButtons.Left) Active.FocusFiles(); };
            back = Button("←", "戻る", "Alt+←", () => Active.History(false));
            forward = Button("→", "進む", "Alt+→", () => Active.History(true));
            back.ToolTipText += "　右クリックで戻る履歴";
            forward.ToolTipText += "　右クリックで進む履歴";
            back.MouseUp += (s,e) => { if (e.Button == MouseButtons.Right) ShowVisits(false); };
            forward.MouseUp += (s,e) => { if (e.Button == MouseButtons.Right) ShowVisits(true); };
            up = Button("↑", "上へ", "Alt+↑", () => Active.Up());
            var refresh = Button("↻", "このフォルダーを更新", "F5", () => Active.RefreshFolder());
            if (HasSymbols)
            {
                refresh.Tag = "\uE72C";
                back.Tag = "\uE72B";
                forward.Tag = "\uE72A";
                up.Tag = "\uE74A";
            }
            bar.Renderer = new NavigationRenderer(Symbols);
            bar.Items.Add(new ToolStripSeparator());
            drives = Drop("場所");
            drives.AccessibleName = "場所・ドライブ";
            drives.ToolTipText = "ダウンロード、デスクトップ、ドライブなどを開く  F4";
            drives.DropDownItems.Add("ドライブ");
            driveLetters.Tick += (s, e) => SyncLetters();
            drives.DropDownOpening += (s, e) => PopulateDrives();
            drives.DropDownOpened += (s, e) => { driveMenuOpen = true; UpdateLetterWatch(); };
            drives.DropDownClosed += (s, e) => { driveMenuOpen = false; UpdateLetterWatch(); };
            trail = new FolderTrail((parent, child) => {
                if (Active == null || Active.Tab.Path != trail.CurrentPath) return;
                FlushFilter();
                Active.OpenAncestor(parent, child, (ModifierKeys & Keys.Control) != 0);
            }, () => { address.Focus(); address.SelectAll(); });
            trail.ShowParents = ShowParents;
            address.Controls.Add(trail);
            address.GotFocus += (s, e) => trail.Visible = false;
            address.TextChanged += (s, e) => CancelAddressCheck();
            address.LostFocus += (s, e) => {
                CancelAddressCheck();
                if (closing || Active == null || IsDisposed) return;
                address.Text = Active.Tab.Path;
                trail.Visible = true;
            };
            var addressHost = new ToolStripControlHost(address) { AutoSize = false, Margin = new Padding(5, 4, 5, 4) };
            bar.Items.Add(addressHost);
            // ToolStrip can invoke the hovered command on Enter even while an editor has focus.
            PreviewKeyDownEventHandler editKey = (s, e) => {
                if (e.KeyData == Keys.Escape || e.KeyData == Keys.Enter || e.KeyData == (Keys.Control | Keys.Enter))
                    e.IsInputKey = true;
            };
            address.PreviewKeyDown += editKey;
            filter.PreviewKeyDown += editKey;
            address.KeyDown += async (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    await NavigateAddress(address.Text, e.Control);
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    ShowAddress(Active.Tab.Path);
                    Active.List.Focus();
                }
            };
            filter.ResetSearch = () => ClearPaneFilter(Active);
            viewTips.SetToolTip(filter, "このタブのファイル名・フォルダー名を絞り込み  Ctrl+F\n例　旅行 春　　*.jpg;*.png（どちらか）　　Esc で解除");
            var filterHost = new ToolStripControlHost(filter) { AutoSize = false, Margin = new Padding(5, 4, 5, 4) };
            bar.Items.Add(filterHost);
            bar.Items.Add(new ToolStripSeparator());
            var findTabs = Button("タブ検索", "開いているタブを検索", "Ctrl+Shift+A", FindTab);
            filter.TextChanged += (s, e) =>
            {
                bar.Invalidate(Rectangle.Inflate(filterHost.Bounds, LogicalToDeviceUnits(4), LogicalToDeviceUnits(4)));
                if (!updating && Active != null && Active == filterOwner && Active.Tab == filterTab)
                {
                    BeginPaneAction();
                    if (renameHintVisible) OperationMessage = "";
                    filterTab.PendingRenameReveal = null;
                    // Persist the edit on its tab immediately. Only rebuilding the list is deferred.
                    filterTab.Filter = filter.Text.Trim();
                    Dirty();
                    filterDelay.Stop();
                    filterDelay.Start();
                }
            };
            filter.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Escape && e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                if (e.KeyCode == Keys.Escape)
                {
                    ClearPaneFilter(Active);
                    return;
                }
                FlushFilter();
                Active.FocusFilterResults();
            };
            filterDelay.Tick += (s, e) => FlushFilter();
            var layout = Drop("分割");
            var splitMenu = (ToolStripDropDownMenu)layout.DropDown;
            splitMenu.ShowCheckMargin = true;
            splitMenu.ShowImageMargin = true;
            var choices = new[] {
                new LayoutChoice(1, "1画面", LayoutMode),
                new LayoutChoice(2, "左右2枠", LayoutMode),
                new LayoutChoice(3, "上下2枠", LayoutMode),
                new LayoutChoice(PaneLayout.SplitLeft, "左2枠・右1枠", LayoutMode),
                new LayoutChoice(PaneLayout.SplitRight, "左1枠・右2枠", LayoutMode),
                new LayoutChoice(4, "4枠", LayoutMode)
            };
            splitMenu.Items.AddRange(choices);
            var splitActions = new ToolStripSeparator();
            splitMenu.Items.Add(splitActions);
            var expand = AddCommand(layout, "この枠を広げる", ToggleExpandedPane, "F11");
            var jump = new ToolStripMenuItem("枠を切り替える");
            layout.DropDownItems.Add(jump);
            AddCommand(jump, "次の枠へ", () => CyclePane(1), "F6");
            AddCommand(jump, "前の枠へ", () => CyclePane(-1), "Shift+F6");
            jump.DropDownItems.Add(new ToolStripSeparator());
            var targets = new ToolStripMenuItem[Panes.Length];
            for (int i = 0; i < targets.Length; i++)
            {
                int index = i;
                targets[i] = AddCommand(jump, "枠 " + (i + 1), () => JumpPane(index), "Alt+" + (i + 1));
            }
            var ratioDivider = new ToolStripSeparator();
            layout.DropDownItems.Add(ratioDivider);
            var equal = AddCommand(layout, "均等に分割", Equalize);
            var ratios = new ToolStripMenuItem("分割比率");
            layout.DropDownItems.Add(ratios);
            var axisDivider = new ToolStripSeparator();
            var ratioItems = new ToolStripMenuItem[6];
            string[] ratioNames = { "左を広く　2：1", "左右を均等に", "右を広く　1：2",
                                    "上を広く　2：1", "上下を均等に", "下を広く　1：2" };
            double[] presets = { 2.0/3, .5, 1.0/3 };
            for (int i = 0; i < ratioItems.Length; i++)
            {
                int index = i;
                if (index == 3) ratios.DropDownItems.Add(axisDivider);
                ratioItems[i] = AddCommand(ratios, ratioNames[i], () => {
                    bool acrossAxis = index < 3;
                    if (expanded != null || !(acrossAxis ? vertical : horizontal).Visible) return;
                    if (acrossAxis) Model.Across = presets[index % 3];
                    else Model.Down = presets[index % 3];
                    Place();
                    Dirty();
                });
            }
            layout.DropDownOpening += (s, e) =>
            {
                foreach (var choice in choices)
                    choice.UpdateDiagram(choice.Mode == Model.Layout, bar.LogicalToDeviceUnits(16));
                expand.Text = expanded == null ? "この枠を広げる" : "分割に戻す";
                expand.Enabled = jump.Enabled = Model.Layout != 1;
                expand.Available = jump.Available = splitActions.Available = expand.Enabled;
                equal.Enabled = Model.Layout != 1 && expanded == null;
                ratios.Enabled = equal.Enabled;
                ratioDivider.Available = ratios.Available = equal.Available = equal.Enabled;
                axisDivider.Available = vertical.Visible && horizontal.Visible;
                for (int i=0; i<ratioItems.Length; i++)
                {
                    ratioItems[i].Available = ratioItems[i].Enabled = (i < 3 ? vertical : horizontal).Visible;
                    double current = i < 3 ? Model.Across : Model.Down;
                    ratioItems[i].Checked = ratioItems[i].Enabled && Math.Abs(current - presets[i % 3]) < .001;
                }
                for(int i=0;i<Panes.Length;i++)
                {
                    var item=targets[i];
                    var p=Panes[i];
                    item.Available=p.Live;
                    if(!p.Live)continue;
                    string title=p.Tab.Title;
                    if(title.Length>30)title=title.Substring(0,Char.IsHighSurrogate(title[29])?29:30)+"…";
                    item.Text=PanePosition(i)+"　"+MenuText(title);
                    item.Checked=p==Active;
                    item.ToolTipText=p.Tab.Path;
                }
            };
            var view = Drop("表示");
            view.AccessibleName = "表示形式";
            view.ToolTipText = "表示形式・隠し項目・サムネイル";
            view.AccessibleDescription = "操作中のタブの表示形式を変更";
            var detailOption = AddCommand(view, "詳細一覧", () => { Active.SetView(false); Active.FocusFiles(); }, "Ctrl+Shift+4");
            var thumbnails = new ToolStripMenuItem[3];
            foreach (int size in new[] { 0, 1, 2 })
            {
                var label = new[] { "小", "標準", "大" }[size];
                thumbnails[size] = AddCommand(view, "サムネイル　" + label, () => {
                    Active.SetThumbnailSize(size);
                    Active.FocusFiles();
                }, "Ctrl+Shift+" + (3 - size));
            }
            view.DropDownItems.Add(new ToolStripSeparator());
            var hidden = AddCommand(view, "隠し項目を表示", () => Active.ToggleHidden(), "Ctrl+H");
            hidden.ToolTipText = "このタブだけに表示します。システム属性の項目は表示しません";
            var square = AddCommand(view, "サムネイル枠を正方形にする", () => Active.ToggleSquareThumbnails());
            square.ToolTipText = "縦長や正方形の写真を大きく表示します。オフにすると行間が詰まります";
            var reset = AddCommand(view, "列幅を自動調整に戻す", () => Active.ResetColumns());
            var rebuildDivider = new ToolStripSeparator();
            view.DropDownItems.Add(rebuildDivider);
            var rebuild = AddCommand(view, "サムネイルを再作成", () => Active.RefreshFolder(true), "Ctrl+F5");
            view.DropDownDirection = ToolStripDropDownDirection.BelowLeft;
            view.DropDownOpening += (s, e) =>
            {
                hidden.Checked = Active.Tab.ShowHidden;
                square.Checked = Active.Tab.SquareThumbnails;
                square.Available = rebuild.Available = rebuildDivider.Available = Active.Tab.Pictures;
                detailOption.Checked = reset.Available = reset.Enabled = !Active.Tab.Pictures;
                for (int i = 0; i < thumbnails.Length; i++)
                    thumbnails[i].Checked = Active.Tab.Pictures && i == Active.Tab.ThumbnailSize;
            };
            order = Drop("並べ替え");
            order.Name = "SortOrder";
            order.AccessibleName = "並べ替え";
            order.AutoSize = false;
            order.MouseUp += (s, e) => {
                if (e.Button == MouseButtons.Right && !order.DropDown.Visible) ReverseOrder();
            };
            order.DropDownDirection = ToolStripDropDownDirection.BelowLeft;
            AddOrders(order);
            enhanceHost = InstallSumi();
            audioHost = InstallAudio();
            var ops = Drop("操作");
            // Resolve pending filters before the transfer and edit menus look at the selection.
            ops.DropDownOpening += (s, e) => FlushFilter();
            AddOrganizers(ops);
            var foldersCommand = AddCommand(ops, "別タブで開く", OpenSelectedFolders, "Ctrl+Enter");
            foldersCommand.ToolTipText = "選択したフォルダーを右隣のタブに開きます";
            var transferDivider = new ToolStripSeparator();
            ops.DropDownItems.Add(transferDivider);
            AddCommand(ops, "新しいフォルダー", NewFolder, "Ctrl+Shift+N");
            var edit = new ToolStripMenuItem("編集");
            ops.DropDownItems.Add(edit);
            var undoCommand = AddCommand(edit, "削除を元に戻す", UndoLast, "Ctrl+Z");
            var copyCommand = AddCommand(edit, "コピー", () => Copy(false), "Ctrl+C");
            var cutCommand = AddCommand(edit, "切り取り", () => Copy(true), "Ctrl+X");
            Action pasteFromMenu = null;
            var pasteCommand = AddCommand(edit, "貼り付け", () => {
                if (pasteFromMenu != null) pasteFromMenu();
            }, "Ctrl+V");
            AddCommand(edit, "パスをコピー", CopyPaths, "Ctrl+Shift+C");
            var editDivider = new ToolStripSeparator();
            edit.DropDownItems.Add(editDivider);
            var renameCommand = AddCommand(edit, "名前の変更", RenameSelection, "F2");
            Entry[] singleAtOpen = null;
            var deleteCommand = AddCommand(edit, "ごみ箱へ", () => {
                // Never turn a changed selection into an unreviewed single-file delete.
                if (Active.List.SelectedIndices.Count == 1 && (singleAtOpen == null || !Active.StillSelected(singleAtOpen)))
                {
                    TabHint("一覧が変わりました。対象を確認して選び直してください");
                    return;
                }
                Delete();
            }, "Delete");
            var selection = new ToolStripMenuItem("選択");
            ops.DropDownItems.Add(selection);
            var invertCommand = AddCommand(selection, "選択を反転", () => { Active.InvertSelection(); Active.FocusFiles(); }, "Ctrl+I");
            var nextSelection = AddCommand(selection, "次の選択項目", () => Active.WalkSelection(1), "F7");
            var prevSelection = AddCommand(selection, "前の選択項目", () => Active.WalkSelection(-1), "Shift+F7");
            ops.DropDownItems.Add(new ToolStripSeparator());
            var tabs = new ToolStripMenuItem("タブの操作");
            ops.DropDownItems.Add(tabs);
            AddCommand(tabs, "新しいタブ", () => Active.AddTab(Active.Tab.Path, true), "Ctrl+T");
            var previousTab = AddCommand(tabs, "直前のタブに切り替え", () => Active.SwitchPrevious(), "Alt+Q");
            var pinCommand = AddCommand(tabs, "タブをピン留め", () => Active.TogglePin(Active.Tab), "Ctrl+Shift+K");
            var closeCommand = AddCommand(tabs, "タブを閉じる", () => Active.CloseTab(Active.Tab), "Ctrl+W");
            var reopenCommand = AddCommand(tabs, "閉じたタブを戻す", () => Active.ReopenTab(), "Ctrl+Shift+T");
            tabs.DropDownItems.Add(new ToolStripSeparator());
            AddCommand(tabs, "重複タブの整理…", ShowDuplicates, "Ctrl+Shift+D");
            AddSetMenu(ops);
            AddCommand(ops, "移動履歴", () => ShowMoveHistory(this), "Ctrl+Shift+H");
            ops.DropDownDirection = ToolStripDropDownDirection.BelowLeft;
            var guide = AddCommand(ops, "基本の使い方", ShowGuide, "F1");
            ops.DropDownOpening += (s, e) =>
            {
                guide.Available = Model.HideHelp;
                int selected = Active.List.SelectedIndices.Count;
                undoCommand.Text = (recycling || LastUndo == null ? "削除" : LastUndo.Action) + "を元に戻す";
                var latestPath = LastUndo as PathUndo;
                bool blocked = LastUndo is UndoBoundary || (latestPath != null && latestPath.CrossDrive && latestPath.Count == 0);
                undoCommand.Available = recycling || (LastUndo != null && !blocked);
                undoCommand.Enabled = undoCommand.Available && !restoring && (recycling || !IsTransferring);
                singleAtOpen = selected == 1 ? Active.RecycleSelection() : null;
                var previous = Active.PreviousTab;
                previousTab.Enabled = previous != null;
                previousTab.ToolTipText = previous == null ? "この枠でまだ別のタブを開いていません" : previous.Title + "\n" + previous.Path;
                int folderCount = Active.SelectedFolders().Take(33).Count();
                foldersCommand.Text = FolderOpenLabel(folderCount, selected);
                foldersCommand.Available = folderCount > 0;
                foldersCommand.Enabled = folderCount > 0 && folderCount <= 32;
                transferDivider.Available = editDivider.Available = selected > 0;
                pinCommand.Text = Active.Tab.Pinned ? "ピン留めを解除" : "タブをピン留め";
                closeCommand.Enabled = !Active.Tab.Pinned;
                reopenCommand.Enabled = Active.CanReopenTab;
                selection.Available = selection.Enabled = Active.List.VirtualListSize > 0;
                nextSelection.Enabled = prevSelection.Enabled = selected > 0;
                invertCommand.Enabled=Active.List.VirtualListSize>0;
                pasteCommand.Text = PasteLabel("貼り付け");
                pasteCommand.Enabled = CanPasteFiles();
                pasteFromMenu = pasteCommand.Enabled ? MenuPaste(Active, Active.Tab, Active.Tab.Path) : null;
                renameCommand.Available = renameCommand.Enabled = selected == 1;
                copyCommand.Available = cutCommand.Available = deleteCommand.Available = selected > 0;
                copyCommand.Enabled = cutCommand.Enabled = selected > 0;
                deleteCommand.Enabled = selected > 0 && !recycling && !restoring;
            };
            ops.ToolTipText = "タブ、ファイルの操作と移動履歴";
            ops.AccessibleName = "操作";
            ops.Padding = new Padding(1, 1, 1, 1);
            var preferences = Button("設定", "設定", "Ctrl+,", () => ShowSettings());
            if (HasSymbols)
            {
                preferences.AutoSize = false;
                preferences.Tag = "\uE713";
                preferences.Size = new Size(LogicalToDeviceUnits(32), LogicalToDeviceUnits(26));
            }
            bar.LayoutStyle = ToolStripLayoutStyle.Table;
            var columns = (TableLayoutSettings)bar.LayoutSettings;
            columns.RowCount = 1;
            columns.ColumnCount = bar.Items.Count;
            foreach (ToolStripItem item in bar.Items)
            {
                bool field = item == addressHost || item == filterHost;
                columns.ColumnStyles.Add(field ? new ColumnStyle(SizeType.Percent, item == addressHost ? 76 : 24)
                                                : new ColumnStyle(SizeType.AutoSize));
                if (field) item.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            }
            ApplyMediaButtons();
            var filterColumn = columns.ColumnStyles[bar.Items.IndexOf(filterHost)];
            filterColumn.SizeType = SizeType.Absolute;
            Action adapt = () => {
                int width = ClientSize.Width * 100 / LogicalToDeviceUnits(100);
                bool narrow = width < 780;
                bool compact = width < 900;
                var icon = new Padding(LogicalToDeviceUnits(21), 1, 4, 1);
                bar.SuspendLayout();
                try
                {
                    // Expand groups separately. Keep the path flexible and the query independent of menu widths.
                    addressHost.Margin = filterHost.Margin = new Padding(narrow ? 2 : 5, 4, narrow ? 2 : 5, 4);
                    int queryWidth = Math.Min(270, Math.Max(104, 92 + (width - 800) / 5));
                    filterColumn.Width = LogicalToDeviceUnits(queryWidth) + filterHost.Margin.Horizontal;
                    audioHost.Size = new Size(LogicalToDeviceUnits(width >= 1350 ? 100 : narrow ? 30 : 34), LogicalToDeviceUnits(26));
                    enhanceHost.Size = new Size(LogicalToDeviceUnits(width >= 1350 ? 94 : narrow ? 30 : 34), LogicalToDeviceUnits(26));
                    foreach (var item in new[] { back, forward, up, refresh })
                        item.Padding = compact ? new Padding(0, 3, 0, 3) : new Padding(3);
                    findTabs.Text = narrow ? (HasSymbols ? "⌕" : "検索") : "タブ検索";
                    findTabs.Tag = narrow && HasSymbols ? "\uE721" : null;
                    findTabs.Padding = HasSymbols && width >= 1150 ? icon : Padding.Empty;
                    layout.Padding = width >= 1190 ? icon : Padding.Empty;
                    view.Padding = Padding.Empty;
                    drives.ShowDropDownArrow = layout.ShowDropDownArrow = view.ShowDropDownArrow =
                        ops.ShowDropDownArrow = !narrow;
                    order.ShowDropDownArrow = !compact;
                    // Keep the path, filter and menu hit targets stationary when changing tabs.
                    orderStyle = compact ? 0 : width >= 1440 ? 2 : 1;
                    order.Size = new Size(LogicalToDeviceUnits(compact ? 44 : orderStyle == 2 ? 128 : 72),
                                          LogicalToDeviceUnits(24));
                    shownOrder = -1;
                    UpdateOrder();
                }
                finally { bar.ResumeLayout(true); }
            };
            SizeChanged += (s, e) => adapt();
            adapt();
            addressHost.Height = address.PreferredHeight;
            filterHost.Height = filter.PreferredHeight;
            foreach (var sep in new[] { vertical, horizontal })
            {
                area.Controls.Add(sep);
                sep.MouseEnter += (s, e) => sep.BackColor = ExplorerColors.Accent;
                sep.MouseLeave += (s, e) => { if (!sep.Capture) sep.BackColor = ExplorerColors.Rail; };
                int grabOffset = 0;
                bool moving = false;
                sep.MouseCaptureChanged += (s, e) => {
                    if (sep.Capture) return;
                    if (moving) cancelDividerDrag = null;
                    moving = false;
                    sep.BackColor = sep.ClientRectangle.Contains(sep.PointToClient(Cursor.Position))
                        ? ExplorerColors.Accent : ExplorerColors.Rail;
                };
                sep.MouseDown += (s, e) =>
                {
                    if (e.Button != MouseButtons.Left) return;
                    grabOffset = sep == vertical ? e.X : e.Y;
                    double original = sep == vertical ? Model.Across : Model.Down;
                    moving = true;
                    cancelDividerDrag = () => {
                        sep.Capture = false;
                        if (sep == vertical) Model.Across = original;
                        else Model.Down = original;
                        Place();
                        Dirty();
                    };
                    sep.BackColor = ExplorerColors.Accent;
                    sep.Capture = true;
                };
                sep.MouseMove += (s, e) =>
                {
                    if (moving && sep.Capture && e.Button == MouseButtons.Left)
                    {
                        var p = area.PointToClient(Cursor.Position);
                        bool column = sep == vertical;
                        int range = column ? area.ClientSize.Width - sep.Width : area.ClientSize.Height - sep.Height;
                        if (range <= 0) return;
                        int position = (column ? p.X : p.Y) - grabOffset;
                        if (position == (column ? sep.Left : sep.Top)) return;
                        double ratio = Math.Abs(position - range / 2) <= LogicalToDeviceUnits(5)
                            ? .5 : Clamp((position + .5) / range);
                        if (column) Model.Across = ratio;
                        else Model.Down = ratio;
                        Place();
                        Dirty();
                    }
                };
                sep.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) sep.Capture = false; };
                sep.MouseDoubleClick += (s, e) =>
                {
                    if (e.Button != MouseButtons.Left) return;
                    sep.Capture = false;
                    if (sep == vertical) Model.Across = .5;
                    else Model.Down = .5;
                    Place();
                    Dirty();
                };
            }
            for (int i = 0; i < 4; i++)
            {
                Panes[i] = new Pane(this, Model.Panes[i]);
                area.Controls.Add(Panes[i]);
            }
            area.SizeChanged += (s, e) =>
            {
                if (ready)
                    Place();
            };
            save.Tick += (s, e) =>
            {
                save.Stop();
                if (pendingSave.IsCompleted)
                    pendingSave = SaveState();
                else
                    save.Start();
            };
            pictures.Tick += async (s, e) =>
            {
                if (WindowState == FormWindowState.Minimized) { pictures.Stop(); return; }
                if (!CanReadPicture() || Active == null)
                    return;
                try
                {
                    // Fast hits need not wait 30 ms each.
                    var elapsed = Stopwatch.StartNew();
                    for (int pass = 0; pass < (BusyReading ? 1 : 4) && CanReadPicture(); pass++)
                    {
                        int start = (turn++ % 2 == 0) ? Model.Active : (turn / 2) % 4;
                        bool worked = false;
                        for (int j = 0; j < 4 && !closing; j++)
                        {
                            var pane = Panes[(start + j) % 4];
                            if (expanded != null && expanded != pane) continue;
                            if (pictureReads.ContainsKey(pane) || !pane.HasPendingPictures) continue;
                            pictureReads.Add(pane, Stopwatch.StartNew());
                            try { if (!await pane.Picture()) continue; }
                            finally
                            {
                                if (pictureReads[pane].ElapsedMilliseconds >= 120)
                                {
                                    seenSlowRead = true;
                                    lastSlowRead = Environment.TickCount;
                                }
                                pictureReads.Remove(pane);
                            }
                            worked = true;
                            break;
                        }
                        if (!worked || elapsed.ElapsedMilliseconds >= 65 || IsDisposed) break;
                    }
                }
                catch (Exception ex)
                {
                    if (!closing)
                        OperationMessage = ex.Message;
                }
                finally
                {
                    if (!IsDisposed && !Panes.Any(p => (expanded == null || expanded == p) && p.HasPendingPictures)) pictures.Stop();
                }
            };
            Load += (s, e) => RestorePlacement();
            LocationChanged += (s, e) => RememberPlacement();
            SizeChanged += (s, e) => RememberPlacement();
            SizeChanged += (s, e) => { if (ready && WindowState != FormWindowState.Minimized) WakePictures(); };
            Shown += (s, e) =>
            {
                foreach (var pane in Panes) pane.FitTabMetrics();
                ready = true;
                ConfigureMonitor();
                RememberPlacement();
                LayoutMode(Model.Layout);
                ActiveControl = Active.List;
            };
            DpiChanged += (s, e) => BeginInvoke((Action)(() => {
                foreach (var pane in Panes) pane.FitTabMetrics();
            }));
            FormClosing += async (s, e) =>
            {
                if (canClose)
                    return;
                e.Cancel = true;
                if (closing)
                    return;
                if (IsTransferring)
                {
                    OperationMessage = "ファイル操作の完了後に閉じてください。";
                    return;
                }
                if (cancelClosing) return;
                if (audioStop != null)
                {
                    if (MessageBox.Show(this,"音量調整を中止して終了しますか？　保存済みの動画は残ります。","動画の音量調整",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    if (audioStop != null)
                    {
                        cancelClosing = true;
                        audioStop.Cancel();
                        await audioTask;
                        cancelClosing = false;
                        if (IsTransferring) return;
                    }
                }
                if (sumiStop != null)
                {
                    if (MessageBox.Show(this, "高画質化を中止して終了しますか？\n保存済みの画像は残ります。", "高画質化を実行中",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    if (sumiStop != null)
                    {
                        cancelClosing = true;
                        sumiStop.Cancel();
                        await sumiTask;
                        cancelClosing = false;
                        if (IsTransferring) return;
                    }
                }
                closing = true;
                FlushFilter();
                Enabled = false;
                save.Stop();
                pictures.Stop();
                await pendingSave;
                if (installing != null)
                {
                    if (!await InstallOnClose()) return;
                }
                else if (!await SaveState())
                {
                    var discard = MessageBox.Show(this, saveError +
                        "\n\n現在のタブ配置を保存せずに終了しますか？\n「いいえ」で作業に戻ります。",
                        "配置を保存できません", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);
                    if (discard != DialogResult.Yes)
                    {
                        closing = false;
                        Enabled = true;
                        if (Panes.Any(p => p.HasPendingPictures)) WakePictures();
                        ScheduleSave(SaveRetryDelay);
                        return;
                    }
                }
                await Task.WhenAny(Task.Run(() => Cache.Dispose()), Task.Delay(1200));
                canClose = true;
                BeginInvoke((Action)Close);
            };
            ResumeLayout(true);
        }
        void RestorePlacement()
        {
            var saved = new Rectangle(Model.WindowLeft, Model.WindowTop, Model.WindowWidth, Model.WindowHeight);
            bool valid = saved.Width >= 320 && saved.Height >= 200 && saved.Width <= 65536 && saved.Height <= 65536;
            var screen = valid ? Screen.FromRectangle(saved) : Screen.FromControl(this);
            var work = screen.WorkingArea;
            if (!valid || !work.IntersectsWith(saved))
            {
                var size = new Size(Math.Min(Width, work.Width), Math.Min(Height, work.Height));
                saved = new Rectangle(work.Left + (work.Width - size.Width) / 2,
                                      work.Top + (work.Height - size.Height) / 2, size.Width, size.Height);
            }
            int width = Math.Min(work.Width, Math.Max(MinimumSize.Width, saved.Width));
            int height = Math.Min(work.Height, Math.Max(MinimumSize.Height, saved.Height));
            SetBounds(Math.Max(work.Left, Math.Min(saved.Left, work.Right - width)),
                      Math.Max(work.Top, Math.Min(saved.Top, work.Bottom - height)), width, height);
            if (Model.Maximized) WindowState = FormWindowState.Maximized;
        }

        void RememberPlacement()
        {
            if (!ready || closing || WindowState == FormWindowState.Minimized) return;
            Model.Maximized = WindowState == FormWindowState.Maximized;
            var bounds = Model.Maximized ? RestoreBounds : Bounds;
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                Model.WindowLeft = bounds.Left;
                Model.WindowTop = bounds.Top;
                Model.WindowWidth = bounds.Width;
                Model.WindowHeight = bounds.Height;
            }
            Dirty();
        }

        void ApplyColors()
        {
            bar.BackColor = ExplorerColors.Toolbar;
            bar.ForeColor = ExplorerColors.ToolbarText;
            address.BackColor = filter.BackColor = ExplorerColors.Field;
            address.ForeColor = filter.ForeColor = ExplorerColors.Ink;
            notice.BackColor = ExplorerColors.Surface;
            notice.ForeColor = ExplorerColors.SecondaryInk;
            vertical.BackColor = horizontal.BackColor = ExplorerColors.Rail;
        }
        protected override void OnSystemColorsChanged(EventArgs e)
        {
            base.OnSystemColorsChanged(e);
            if (bar != null && horizontal != null) ApplyColors();
        }
        internal void PreviewSelectionChanged(Pane pane)
        {
            if (preview != null && !preview.IsDisposed) preview.SelectionChanged(pane);
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr handle, int command);

        internal void ShowPreview(Pane pane, string[] files, int index, bool selectedOnly)
        {
            if (index < 0 || index >= files.Length) return;
            if (preview == null || preview.IsDisposed)
            {
                var area = Screen.FromControl(this).WorkingArea;
                preview = new PicturePreview { Size = new Size(Math.Min(960, area.Width), Math.Min(720, area.Height)) };
                preview.Location = new Point(
                    Math.Max(area.Left, Math.Min(area.Right - preview.Width, Left + (Width - preview.Width) / 2)),
                    Math.Max(area.Top, Math.Min(area.Bottom - preview.Height, Top + (Height - preview.Height) / 2)));
                // Do not keep a closed preview and its file array alive until the next one opens.
                preview.Disposed += (sender, e) => { if (sender == preview) preview = null; };
                preview.Show(this);
            }
            // An owned preview has no taskbar button. Restore its previous
            // normal or maximized placement before requesting focus.
            if (preview.WindowState == FormWindowState.Minimized) ShowWindow(preview.Handle, 9); // SW_RESTORE
            preview.OpenFiles(pane, files, index, selectedOnly);
            preview.Activate();
        }
        internal void WakePictures()
        {
            if (ready && !closing && !pictures.Enabled) pictures.Start();
        }
        ToolStripButton Button(string text, string name, string shortcut, Action action)
        {
            var b = new ToolStripButton(text) { AccessibleName = name, ToolTipText = name + "  " + shortcut };
            b.Click += (s, e) => action();
            bar.Items.Add(b);
            return b;
        }
        ToolStripDropDownButton Drop(string text)
        {
            var b = new ToolStripDropDownButton(text) { AutoToolTip = false };
            b.DropDownOpened += (s, e) => bar.ShowItemToolTips = false;
            b.DropDownClosed += (s, e) => bar.ShowItemToolTips = true;
            b.DropDown.Font = Font;
            if (!SystemInformation.HighContrast)
                b.DropDown.Renderer = new ToolStripProfessionalRenderer(new LightMenuColors()) { RoundedEdges = false };
            bar.Items.Add(b);
            return b;
        }
        static ToolStripMenuItem AddCommand(ToolStripDropDownItem root, string label, Action act, string shortcut = null)
        {
            var item = new ToolStripMenuItem(label, null, (s, e) => act()) { ShortcutKeyDisplayString = shortcut };
            item.Padding = new Padding(0, 4, 0, 4);
            root.DropDownItems.Add(item);
            return item;
        }
        void PopulateDrives()
        {
            var items = drives.DropDownItems;
            while (items.Count > 0) items[items.Count - 1].Dispose();
            var pane = Active;
            if (pane == null) return;
            string currentRoot = Path.GetPathRoot(pane.Tab.Path);
            try
            {
                SyncLetters();
                // Listing drive letters does not query media, free space or network volumes.
                foreach (string root in Environment.GetLogicalDrives())
                {
                    var item = new ToolStripMenuItem("&" + root) {
                        Checked = String.Equals(root, currentRoot, StringComparison.OrdinalIgnoreCase)
                    };
                    item.Click += (s, e) => {
                        FlushFilter();
                        pane.Navigate(root);
                        pane.FocusFiles();
                    };
                    Space cached;
                    volumes.TryGetValue(root, out cached);
                    item.Tag = root;
                    item.ShortcutKeyDisplayString = SpaceInfo(cached);
                    items.Add(item);
                    QuerySpace(root, false);
                }
            }
            catch (IOException) { }
            if (items.Count == 0) items.Add(new ToolStripMenuItem("ドライブを取得できません") { Enabled = false });
            AddCommonPlaces(pane);
            FavoriteMenu(pane);
        }
        public void Error(Exception e)
        {
            if (!closing)
                MessageBox.Show(this, e.Message, "操作を完了できません", MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
        }
        public void Dirty()
        {
            if (!ready || closing)
                return;
            ScheduleSave(SaveDelay);
        }
        void ScheduleSave(int delay)
        {
            save.Stop();
            save.Interval = delay;
            save.Start();
        }
        async Task<bool> SaveState()
        {
            try
            {
                var data = Model.Snapshot();
                await Task.Run(() => Model.WriteSnapshot(file, data));
                if (saveError != null && OperationMessage == saveError) OperationMessage = "";
                saveError = null;
                return true;
            }
            catch (Exception e)
            {
                saveError = "配置を保存できません　" + e.Message;
                OperationMessage = saveError;
                if (!closing && !save.Enabled) ScheduleSave(SaveRetryDelay);
                return false;
            }
        }
        static double Clamp(double n)
        {
            return Double.IsNaN(n) ? .5 : Math.Max(.15, Math.Min(.85, n));
        }
        void ToggleExpandedPane()
        {
            if (Active == null || Model.Layout == 1 || dropPane != null) return;
            if (overview != null)
            {
                HideDriveList();
                expanded = null;
            }
            else expanded = expanded == null ? Active : null;
            Place();
            Active.FocusFiles();
        }
        internal void LayoutMode(int mode)
        {
            int n = PaneLayout.VisibleCount(mode);
            if (n == 0) return;
            FlushFilter();
            HideDriveList();
            expanded = null;
            Model.Layout = mode;
            bar.Invalidate();
            // Remember the actual working pane, not each successive fallback
            // during 4 -> 3 -> 2 -> 1. An explicit action elsewhere supersedes it.
            if (hiddenWorkPane == null && Active != null && Model.Active >= n)
                hiddenWorkPane = Active;
            int wanted = hiddenWorkPane == null ? Model.Active : Array.IndexOf(Panes, hiddenWorkPane);
            bool returning = hiddenWorkPane != null && wanted < n;
            int index = returning ? wanted : Math.Min(Model.Active, n - 1);
            if (returning) hiddenWorkPane = null;
            bool hidingFocus = Panes.Skip(n).Any(p => p.ContainsFocus);
            changingLayout = true;
            try
            {
                Place();
                for (int i = 0; i < 4; i++)
                    Panes[i].SetLive(i < n);
                if (returning || hidingFocus || (Active != Panes[index] && Panes.Any(p => p.ContainsFocus)))
                    Panes[index].FocusFiles();
                else ActivatePane(Panes[index]);
            }
            finally { changingLayout = false; }
            Dirty();
        }
        void JumpPane(int index)
        {
            if(index<0 || index>=Panes.Length || !Panes[index].Live || MovingTab!=null || dropPane!=null)return;
            Panes[index].FocusFiles();
        }
        void CyclePane(int step)
        {
            int count = Panes.Count(p => p.Live);
            if (count > 0) Panes[(Model.Active + count + step) % count].FocusFiles();
        }

        void Equalize()
        {
            if (vertical.Visible) Model.Across = .5;
            if (horizontal.Visible) Model.Down = .5;
            Place();
            Dirty();
        }

        void FindTab()
        {
            using (var dialog = new TabSearch(Panes, Active.Tab))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Choice == null) return;
                var tab = dialog.Choice;
                int index = Array.FindIndex(Panes, p => p.State.Tabs.Contains(tab));
                if (index < 0) return;
                if (!Panes[index].Live) LayoutMode(index == 1 ? 2 : 4);
                Panes[index].SelectTab(tab);
            }
        }
        void Place()
        {
            var grid = new PaneLayout(Model.Layout, area.ClientSize.Width, area.ClientSize.Height, 5,
                                      Clamp(Model.Across), Clamp(Model.Down));
            placing = true;
            area.SuspendLayout();
            try
            {
                var focusBounds = area.ClientRectangle;
                if (overview != null)
                {
                    focusBounds.Width /= 2;
                    overview.Bounds = new Rectangle(focusBounds.Width, 0, area.ClientSize.Width-focusBounds.Width, focusBounds.Height);
                }
                for (int i = 0; i < Panes.Length; i++)
                {
                    var p = Panes[i];
                    bool show = expanded == null ? i < grid.Count : p == expanded;
                    p.Visible = show;
                    if (!show) continue;
                    var bounds = expanded == null ? grid.Bounds(i) : focusBounds;
                    if (p.Size != bounds.Size) p.BeforeGridResize();
                    p.Bounds = bounds;
                    if (p.HasPendingPictures) WakePictures();
                }
                vertical.Visible = expanded == null && grid.Vertical.Width > 0;
                horizontal.Visible = expanded == null && grid.Horizontal.Height > 0;
                vertical.Bounds = grid.Vertical;
                horizontal.Bounds = grid.Horizontal;
            }
            finally
            {
                area.ResumeLayout();
                placing = false;
            }
            UpdatePaneTitles();
        }
        public void ActivatePane(Pane p)
        {
            if (!ready || placing)
                return;
            if (expanded != null && p != expanded && p.Live)
            {
                expanded = p;
                Place();
            }
            FlushFilter();
            bool changed = Active != p;
            if (tabHintVisible && (changed || filterTab != p.Tab || trail.CurrentPath != p.Tab.Path)) OperationMessage = "";
            if (changed) BeginPaneAction();
            Active = p;
            Model.Active = Array.IndexOf(Panes, p);
            back.Enabled = p.Tab.Back.Count > 0;
            forward.Enabled = p.Tab.Forward.Count > 0;
            up.Enabled = !String.Equals(p.Tab.Path.TrimEnd('\\','/'), Path.GetPathRoot(p.Tab.Path).TrimEnd('\\','/'),
                                       StringComparison.OrdinalIgnoreCase);
            foreach (var other in Panes)
                other.Highlight(other == p);
            updating = true;
            try
            {
                ShowAddress(p.Tab.Path);
                filterOwner = p;
                filterTab = p.Tab;
                filter.Text = filterTab.Filter ?? "";
            }
            finally { updating = false; }
            ShowDriveSpace(p);
            if (overview != null) overview.Highlight(DriveRoot(p));
            RefreshSummary();
            if (changed)
                Dirty();
        }
        Pane dropPane;
        FolderTab dropTab;
        int dropRow = -1;
        string dropPath;
        internal bool RightFileDrag;
        bool askOnDrop;
        DragDropEffects dropEffect;
        internal void ShowFileDrop(Pane pane, FolderTab tab, string path, int row, DragDropEffects effect, bool ask)
        {
            if (effect == DragDropEffects.None) { EndFileDrop(pane); return; }
            if (dropPane == pane && dropTab == tab && dropRow == row && dropPath == path && dropEffect == effect && askOnDrop == ask) return;
            if (dropPane != null && dropPane != pane) dropPane.PaintFileDrop(null, -1);
            dropPane = pane;
            dropTab = tab;
            dropRow = row;
            dropPath = path;
            dropEffect = effect;
            askOnDrop = ask;
            pane.PaintFileDrop(tab, row);
            RefreshSummary();
        }
        internal DragDropEffects FileDropPreview(Pane pane, string destination)
        {
            return dropPane == pane && dropPath == destination && !askOnDrop ? dropEffect : DragDropEffects.None;
        }
        internal void EndFileDrop(Pane pane)
        {
            if (dropPane == null || (pane != null && dropPane != pane)) return;
            dropPane.PaintFileDrop(null, -1);
            dropPane = null;
            dropTab = null;
            dropPath = null;
            dropRow = -1;
            RefreshSummary();
        }
        internal void RefreshSummary()
        {
            UpdateOrder();
            notice.BackColor = dropPane == null ? ExplorerColors.Surface : ExplorerColors.Drop;
            foreach (var button in new[] { detailsButton, picturesButton })
            {
                button.Visible = dropPane == null;
                button.Width = LogicalToDeviceUnits(notice.Width < LogicalToDeviceUnits(980) ? 36 : (button == picturesButton ? 88 : 74));
                bool selected = Active != null && Active.Tab.Pictures == (button == picturesButton);
                button.BackColor = selected ? ExplorerColors.Accent : ExplorerColors.Surface;
                button.ForeColor = selected ? ExplorerColors.OnAccent : ExplorerColors.Ink;
                button.FlatAppearance.MouseOverBackColor = selected || SystemInformation.HighContrast
                    ? button.BackColor : ExplorerColors.ToolbarHover;
                button.FlatAppearance.MouseDownBackColor = button.FlatAppearance.MouseOverBackColor;
                button.AccessibleDescription = selected ? "現在の表示形式" : "このタブの表示形式を変更";
            }
            driveListButton.Visible = dropPane == null;
            driveListButton.Width = LogicalToDeviceUnits(96);
            driveListButton.BackColor = overview == null ? ExplorerColors.Surface : ExplorerColors.Badge;
            driveListButton.ForeColor = overview == null ? ExplorerColors.Ink : ExplorerColors.BadgeInk;
            driveListButton.FlatAppearance.MouseOverBackColor = overview == null ? ExplorerColors.ToolbarHover : ExplorerColors.Badge;
            bool canExpand = dropPane == null && Model.Layout != 1;
            expandButton.Visible = canExpand;
            string caption = expanded == null ? "枠を広げる" : "分割に戻す";
            if (expandButton.Text != caption)
            {
                expandButton.Text = expandButton.AccessibleName = caption;
                viewTips.SetToolTip(expandButton, caption + "  F11");
            }
            expandButton.BackColor = expanded == null ? ExplorerColors.Surface : ExplorerColors.Badge;
            expandButton.ForeColor = expanded == null ? ExplorerColors.SecondaryInk : ExplorerColors.BadgeInk;
            int buttonWidth = LogicalToDeviceUnits(90);
            if (expandButton.Width != buttonWidth) expandButton.Width = buttonWidth;
            bool showHistory = dropPane == null && HasMoveHistory;
            historyButton.Visible = showHistory;
            string historyLabel = recentMove == null ? "移動履歴" :
                "移動した" + recentMove.Selected.Length.ToString("N0") + "件を表示";
            if (historyButton.Text != historyLabel)
            {
                historyButton.Text = historyButton.AccessibleName = historyLabel;
                viewTips.SetToolTip(historyButton, recentMove == null ? "移動した項目を探す  Ctrl+Shift+H" :
                    "移動先で選択します。移動履歴は Ctrl+Shift+H");
            }
            historyButton.Width = recentMove == null ? LogicalToDeviceUnits(80) :
                TextRenderer.MeasureText(historyLabel, Font).Width + LogicalToDeviceUnits(18);
            historyButton.BackColor = ExplorerColors.Surface;
            historyButton.ForeColor = ExplorerColors.Accent;
            bool showHelp = !Model.HideHelp && dropPane == null;
            helpButton.Visible = showHelp;
            helpButton.Width = LogicalToDeviceUnits(32);
            helpButton.BackColor = ExplorerColors.Surface;
            helpButton.ForeColor = ExplorerColors.Accent;
            int inset = dropPane != null ? 10 : detailsButton.Width + picturesButton.Width + driveListButton.Width +
                        (canExpand ? expandButton.Width : 0) + (showHistory ? historyButton.Width : 0) +
                        (showHelp ? helpButton.Width : 0) + 8;
            if (notice.Padding.Right != inset)
                notice.Padding = new Padding(notice.Padding.Left, 0, inset, 0);
            notice.ForeColor = dropPane == null ? ExplorerColors.SecondaryInk : ExplorerColors.OnDrop;
            string tip = compactResult != null && dropPane == null && TabDestination == null ? operationMessage : "";
            bool normal = dropPane == null && TabDestination == null && !enhance.Busy && DateTime.UtcNow >= sumiNoticeUntil;
            string names = normal && Active != null && String.IsNullOrEmpty(operationMessage) ? Active.SelectionNames : null;
            if (!String.IsNullOrEmpty(names)) tip = names;
            string pixels = FocusDimensions();
            if (normal && String.IsNullOrEmpty(operationMessage) && pixels.Length > 0)
            {
                if (Active.List.SelectedIndices.Count != 1 || !Active.List.SelectedIndices.Contains(Active.List.FocusIndex))
                    pixels = "フォーカス " + pixels;
                tip = dimensionTarget.Name + "　" + pixels + (String.IsNullOrEmpty(tip) ? "" : "\n" + tip);
            }
            if (viewTips.GetToolTip(notice) != tip) viewTips.SetToolTip(notice, tip);
            if (dropPane != null)
            {
                string leaf = Path.GetFileName(dropPath.TrimEnd(Path.DirectorySeparatorChar));
                notice.Text = (askOnDrop ? "ドロップして操作を選択" : dropEffect == DragDropEffects.Link ? "ショートカット作成先" : dropEffect == DragDropEffects.Move ? "移動先" : "コピー先") +
                    "　枠 " + (Array.IndexOf(Panes, dropPane) + 1) + "　" +
                    (String.IsNullOrEmpty(leaf) ? dropPath : leaf) + "　｜　" + dropPath;
                return;
            }
            if (TabDestination != null && MovingTab != null)
            {
                var tabs = TabDestination.State.Tabs;
                string position = TabSlot == tabs.Count ? "末尾" : "「" + tabs[TabSlot].Title + "」の前";
                notice.ForeColor = ExplorerColors.Accent;
                string label = MovingGroupCount > 0 ? MovingTab.GroupName + "（" + MovingGroupCount + "タブ）" : MovingTab.Title;
                notice.Text = (MovingGroupCount > 0 ? "グループを移動" : "タブを移動") + "　→　枠 " + (Array.IndexOf(Panes, TabDestination) + 1) +
                    "　" + position + "　｜　" + label + "　　Esc でキャンセル";
                return;
            }
            if ((enhance.Busy || DateTime.UtcNow<sumiNoticeUntil) && !retrySequence.HasValue && !IsTransferring)
            {
                notice.ForeColor=ExplorerColors.Accent;
                notice.Text=DateTime.UtcNow<sumiNoticeUntil ? sumiNotice : sumiMessage;
                return;
            }
            string summary = Active == null ? "" : ActivePosition() + "　" +
                (Active.Status.Visible ? "フォルダーを開けません" : Active.Status.Text);
            if (pixels.Length != 0 && String.IsNullOrEmpty(operationMessage))
            {
                string line = summary + "　" + pixels;
                if (TextRenderer.MeasureText(line, Font).Width > notice.ClientSize.Width - inset - notice.Padding.Left)
                {
                    int selected = Active.List.SelectedIndices.Count;
                    line = ActivePosition() + "　" + (selected > 0 ? selected.ToString("N0") + " 件選択　" : "") + pixels;
                }
                summary = line;
            }
            string pending = cutPaths == null || IsTransferring ? "" : cutPaths.Count.ToString("N0") + "件を移動待ち　｜　";
            if (retrySequence.HasValue)
                notice.Text = pending + operationMessage + "　｜　残りは移動先で Ctrl+V　｜　" + summary;
            else if (compactResult != null)
            {
                string line = ResultLine(pending + operationMessage, pending + compactResult, summary, Font,
                    notice.ClientSize.Width - inset - notice.Padding.Left, Active == null ? 0 : Active.List.SelectedIndices.Count);
                notice.Text = WithCapacity(line, inset);
                notice.ForeColor = ExplorerColors.Accent;
            }
            else
            {
                if (pending.Length > 0) notice.ForeColor = ExplorerColors.Accent;
                string line = WithCapacity(pending + (String.IsNullOrEmpty(operationMessage) ? summary : operationMessage + "　｜　" + summary), inset);
                // Show whole names only. The selection count, total and cached free space take priority.
                if (!String.IsNullOrEmpty(names))
                {
                    string longer = line + "　｜　" + names.Replace("\n", "、");
                    if (longer.Length <= 180 && TextRenderer.MeasureText(longer, Font).Width <= notice.ClientSize.Width - inset - notice.Padding.Left)
                        line = longer;
                }
                notice.Text = line;
            }
        }
        void UpdateTrail(string path)
        {
            if (path == trail.CurrentPath) return;
            trail.ShowPath(path);
            viewTips.SetToolTip(trail, path + "\n上位階層の一覧  Alt+↓　パスを編集  Ctrl+L\n上位フォルダーを Ctrl+クリックで隣のタブに開く");
        }
        int addressRequest;
        string addressHint;
        void CancelAddressCheck()
        {
            addressRequest++;
            if (!closing && !IsDisposed && tabHintVisible && addressHint != null && OperationMessage == addressHint)
                OperationMessage = "";
            addressHint = null;
        }
        internal async Task NavigateAddress(string input, bool newTab)
        {
            CancelAddressCheck();
            int request = addressRequest;
            var pane = Active;
            var tab = pane.Tab;
            string origin = tab.Path;
            string path = null, error = null;
            FileAttributes attributes = FileAttributes.Directory;
            try
            {
                path = FolderAddress.Resolve(input, origin);
                if (path == null) error = "フォルダーかファイルの場所を入力してください";
                // Enter on the current folder only returns focus to the list.
                else if (newTab || !String.Equals(path, FolderAddress.TrimEndSeparators(origin), StringComparison.OrdinalIgnoreCase))
                {
                    await Task.Yield();
                    if (request != addressRequest || closing || IsDisposed) return;
                    attributes = await Task.Run(() => {
                        // Bare UNC shares can be listed even when attribute lookup fails.
                        if (path.StartsWith(@"\\") && path.Length == Path.GetPathRoot(path).Length)
                        {
                            Directory.EnumerateFileSystemEntries(path).Any();
                            return FileAttributes.Directory;
                        }
                        return File.GetAttributes(path);
                    });
                }
            }
            catch (UnauthorizedAccessException) { error = "この場所にアクセスできません"; }
            catch (PathTooLongException) { error = "パスが長すぎます"; }
            catch (IOException) { error = "場所が見つからないか、読み取れません"; }
            catch (ArgumentException) { error = "パスの形式を確認してください"; }
            catch (NotSupportedException) { error = "パスの形式を確認してください"; }
            catch (System.Security.SecurityException) { error = "この場所にアクセスできません"; }

            // A slow drive must never take focus back after editing or switching tabs.
            if (closing || IsDisposed || request != addressRequest || pane != Active ||
                !pane.Live || pane.Tab != tab || origin != tab.Path) return;
            bool file = (attributes & FileAttributes.Directory) == 0;
            if (file && (attributes & FileAttributes.System) != 0)
                error = "システムファイルは一覧に表示できません";
            else if (file && !tab.ShowHidden && (attributes & FileAttributes.Hidden) != 0)
                error = "「表示」で「隠し項目を表示」を有効にしてください";
            if (error != null)
            {
                addressHint = error + "　Esc で元の場所に戻る";
                TabHint(addressHint, error);
                return;
            }
            FlushFilter();
            string child = file ? null : FolderAddress.ChildOnPath(path, origin);
            if (file) pane.RevealAddressFile(path, newTab);
            else if (child != null) pane.OpenAncestor(path, child, newTab);
            else if (newTab) pane.AddTab(path, true);
            else pane.Navigate(path);
            if (pane.Tab == tab && origin == tab.Path) pane.FocusFiles();
        }

        void ShowAddress(string path)
        {
            UpdateTrail(path);
            address.Text = path;
            trail.Visible = !address.Focused;
            address.Select(address.TextLength, 0);
            address.ScrollToCaret();
        }

        internal void ClearPaneFilter(Pane pane)
        {
            FlushFilter();
            // Keep the reveal on the originating tab, independently of the short status notice.
            string reveal = pane.List.SelectedIndices.Count == 0 ? pane.Tab.PendingRenameReveal : null;
            if (pane == Active && renameHintVisible) OperationMessage = "";
            pane.Filter("", reveal);
            pane.FocusFiles();
            var focused = pane.List.FocusedItem;
            if (focused != null && focused.Selected)
                pane.List.EnsureVisible(focused.Index);
            else if (pane.List.SelectedIndices.Count > 0)
                pane.List.EnsureVisible(pane.List.SelectedIndices[0]);
        }
        internal void FlushFilter()
        {
            if (!filterDelay.Enabled)
                return;
            filterDelay.Stop();
            if (filterOwner.Tab == filterTab)
                filterOwner.Filter(filterTab.Filter);
        }
        static readonly string[] SortNames = { "名前", "更新日", "種類", "サイズ" };
        static readonly string[] ShortSortNames = { "名前", "更新", "種類", "容量" };
        internal void UpdateOrder()
        {
            if (order == null) return;
            var tab = Active == null ? null : Active.Tab;
            int column = tab == null ? 0 : tab.SortColumn;
            bool descending = tab != null && tab.Descending;
            int index = column * 2 + (descending ? 1 : 0);
            if (shownOrder == index) return;
            shownOrder = index;
            string name = orderStyle == 0 ? ShortSortNames[column] : SortNames[column];
            order.Text = (descending ? "↓" : "↑") + (orderStyle == 2 ? "並べ替え  " : "") + name;
            order.AccessibleDescription = order.ToolTipText = "並べ替え　" + OrderLabels[index] +
                "\n右クリックで逆順にする  Ctrl+Shift+R";
        }
        void ReverseOrder()
        {
            if (!ready || closing || Active == null || !Active.Live || MovingTab != null || dropPane != null) return;
            FlushFilter();
            Active.SortRows(Active.Tab.SortColumn, !Active.Tab.Descending);
            Active.FocusFiles();
        }
        static readonly string[] OrderLabels = {
            "名前　昇順", "名前　降順", "更新日時　古い順", "更新日時　新しい順",
            "種類　昇順", "種類　降順", "サイズ　小さい順", "サイズ　大きい順"
        };
        // The toolbar follows the active pane. A background menu belongs to the pane
        // where it was opened, even if the user switches panes before it closes.
        void AddOrders(ToolStripDropDownItem menu, Pane owner = null)
        {
            var choices = new ToolStripMenuItem[OrderLabels.Length];
            for (int i = 0; i < choices.Length; i++)
            {
                int index = i;
                if (i > 0 && i % 2 == 0) menu.DropDownItems.Add(new ToolStripSeparator());
                string[] parts = OrderLabels[i].Split('　');
                choices[i] = AddCommand(menu, parts[0], () => {
                    var pane = owner ?? Active;
                    if (closing || pane == null || !pane.Live) return;
                    pane.SortRows(index / 2, index % 2 != 0);
                    pane.FocusFiles();
                }, (index % 2 == 0 ? "↑  " : "↓  ") + parts[1]);
                choices[i].AccessibleName = OrderLabels[i];
            }
            menu.DropDownOpening += (s, e) => {
                FlushFilter();
                var tab = (owner ?? Active).Tab;
                int current = tab.SortColumn * 2 + (tab.Descending ? 1 : 0);
                for (int i = 0; i < choices.Length; i++) choices[i].Checked = i == current;
            };
        }
        internal ContextMenuStrip CreatePopupMenu(bool contextual = false)
        {
            var menu = new ContextMenuStrip(popupMenus);
            if (contextual) ConfigureContextMenu(menu);
            menu.Closed += (s, e) => {
                // WinForms still uses the popup handle after Closed returns.
                if (IsHandleCreated && !Disposing && !IsDisposed)
                    BeginInvoke((Action)menu.Dispose);
            };
            return menu;
        }
        void ConfigureContextMenu(ContextMenuStrip menu)
        {
            menu.Font = Font;
            menu.ShowImageMargin = false;
            if (!SystemInformation.HighContrast)
                menu.Renderer = new ToolStripProfessionalRenderer(new LightMenuColors()) { RoundedEdges = false };
            menu.Opening += (s,e) => {
                foreach (var item in menu.Items.OfType<ToolStripMenuItem>())
                {
                    item.ShowShortcutKeys = false;
                    item.AccessibleDescription = item.ShortcutKeyDisplayString;
                    item.Padding = new Padding(3, 3, 3, 3);
                }
            };
        }
        readonly Dictionary<string, int> propertyHelpers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        internal static string PropertySelectionKey(string[] paths)
        {
            // NUL is not legal in a Windows path. Keep the original order for the shell.
            return paths.Length == 1 ? paths[0] :
                String.Join("\0", paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
        }

        void ShowProperties()
        {
            var pane = Active;
            var paths = pane.Selection();
            if (paths.Length == 0) paths = new[] { pane.Tab.Path };
            Shell(pane, paths, pane.List.PointToScreen(new Point(24, 32)), true);
        }
        public async void Shell(Pane pane, string[] paths, Point point, bool properties = false,
                                Action archiveMenu = null, Action archiveDelete = null, Action archivePaste = null)
        {
            var tab = pane.Tab;
            string origin = tab.Path;
            var info = new ProcessStartInfo(Application.ExecutablePath,
                                            "--shell " + point.X + " " + point.Y +
                                                (properties ? " properties" : archivePaste != null ? " archive-paste" : archiveMenu != null ? " archive" : (ModifierKeys & Keys.Shift) != 0 ? " shift" : "")) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardError = true
            };
            string key = properties ? PropertySelectionKey(paths) : null;
            bool registered = false;
            try
            {
                int previous;
                if (key != null && propertyHelpers.TryGetValue(key, out previous))
                {
                    if (ShellMenu.ShowExistingProperties(previous)) return;
                    // The helper may still be starting or finishing its 150 ms close check.
                    // Allow an immediate reopen after close, without waiting on the UI thread.
                    await Task.Delay(250);
                    if (closing || IsDisposed || propertyHelpers.ContainsKey(key)) return;
                }
                using (var proc = Process.Start(info))
                {
                    if (key != null)
                    {
                        propertyHelpers.Add(key, proc.Id);
                        registered = true;
                    }
                    AllowSetForegroundWindow(proc.Id);
            await Task.Run(delegate{using(var w=new StreamWriter(proc.StandardInput.BaseStream,new UTF8Encoding(false))){foreach(string path in paths)w.WriteLine(path);
                }
            });
            string err = await proc.StandardError.ReadToEndAsync();
            await Task.Run(() => proc.WaitForExit());
            if (IsDisposed || closing)
                return;
            switch (proc.ExitCode)
            {
            case 2:
                if (paths.Length == 1 && pane == Active && pane.Tab == tab && tab.Path == origin && !restoring) pane.StartRename(paths[0]);
                break;
            case 3:
                PublishFiles(paths, false);
                break;
            case 4:
                PublishFiles(paths, true);
                break;
            case 5:
                if (pane.Tab == tab && tab.Path == origin)
            pane.Navigate(paths[0]);
                break;
            case ShellMenu.AppMenu:
                if (archiveMenu != null) archiveMenu();
                break;
            case ShellMenu.AppPaste:
                if (archivePaste != null) archivePaste();
                break;
            case ShellMenu.AppDelete:
                if (archiveDelete != null) archiveDelete();
                break;
            case 9:
                throw new IOException(err.Trim());
            }
        }
    }
    catch (Exception e)
    {
        Error(e);
    }
    finally
    {
        if (registered) propertyHelpers.Remove(key);
    }
}
readonly TransferQueue transfers = new TransferQueue();
internal void TransferRoute(string message)
{
    if (operations == 1 && !closing && !IsDisposed) OperationMessage = message;
}
internal async void Transfer(string[] files, string dest, bool move, bool recycle, Pane destinationPane = null, bool link = false)
{
    await TransferAsync(files, dest, move, recycle, destinationPane: destinationPane, link: link);
}
internal async Task<bool> TransferAsync(string[] files, string dest, bool move, bool recycle, MoveReceipt receipt = null,
                                        Entry singleFile = null, RecycleBatch deleted = null, Pane destinationPane = null, bool link = false, bool memoryMove = false)
{
    if (!move && !recycle && !link && moveUndo != null)
    {
        // Keep the captured copy sources and destination, not the next selection.
        while (moveUndo != null) await moveUndo.Task;
        if (closing || IsDisposed) return false;
    }
    if (restoring || files.Length == 0)
        return false;
    if (move && !recycle && receipt == null) receipt = new MoveReceipt(files.Length);
    var batch = move && !recycle ? new PathRename(files) : null;
    // A drop starts before the destination list receives focus. Only reveal
    // results if the user is still at this destination when the shell returns.
    var pane = destinationPane ?? Active;
    var tab = !recycle && pane != null && String.Equals(pane.Tab.Path, dest, StringComparison.OrdinalIgnoreCase) &&
        (destinationPane != null || (!move && Actions.AlreadyHere(files, dest))) ? pane.Tab : null;
    var previous = tab == null ? null : pane.Selection();
    var copies = tab == null || move ? null : new string[files.Length];
    // Same-drive shell moves still use the non-activating queue for progress.
    bool windowsOnly = Model.TransferMode == 3 && !memoryMove;
    TransferJob job = recycle || link || (windowsOnly && (!move || files.Any(p => Actions.DifferentDrive(p, dest)))) ? null :
        new TransferJob(this, Model.TransferMode, files[0], move, memoryMove);
    PathUndo completedMove = null;
    operations++;
    OperationMessage = recycle ? "ごみ箱へ移動中…" : link ? "ショートカット作成中…" : move ?
        (memoryMove ? "メモリを使って移動中…" : Model.TransferMode == 3 ? "設定によりWindows標準で移動中…" : "移動中…") : "コピー中…";
    try
    {
        if (job != null && !await transfers.Enqueue(this, job, files, dest))
        {
            if (receipt != null) receipt.WasInterrupted = true;
            OperationMessage = "待機中の転送を中止しました";
            return false;
        }
        bool ok;
        if (batch == null)
        {
            ok = await Actions.Transfer(files, dest, move, recycle, receipt, singleFile, deleted, copies, link, job);
            if (ok && !recycle && !move)
                RememberUndo(new UndoBoundary(link ? "ショートカットの作成" : "コピー"));
        }
        else
        {
            receipt.TrackUndo = true;
            pendingMoves.Add(batch);
            try
            {
                // A watcher on a descendant can block Windows from moving its parent.
                await PausePathReads(batch);
                ok = await Actions.Transfer(files, dest, move, recycle, receipt, job: job);
            }
            finally
            {
                pendingMoves.Remove(batch);
                if (receipt.Completed > 0 || receipt.PartialChildren > 0)
                {
                    completedMove = new PathUndo(files, dest, receipt);
                    RememberUndo(completedMove);
                }
                batch.Complete(files, dest, receipt);
                FollowPathChange(batch);
            }
        }
        if (ok && tab != null && !IsDisposed && Active == pane && pane.Tab == tab &&
            String.Equals(tab.Path, dest, StringComparison.OrdinalIgnoreCase) && !pane.EditingName &&
            !pane.EditingFolder && pane.Selection().SequenceEqual(previous))
        {
            var results = move ? Enumerable.Range(0, files.Length).Select(receipt.DestinationAt).ToArray() : copies;
            // Never select a conflicting destination guessed from the source name.
            if (results.All(p => !String.IsNullOrEmpty(p)) && Actions.AlreadyHere(results, dest))
            {
                tab.Selected = results;
                tab.FocusedPath = tab.RangeOrigin = tab.Anchor = results[0];
                tab.AnchorY = 0;
                pane.Reload(false);
            }
        }
        if (job != null && job.Refused)
        {
            OperationMessage = "移動を開始できません　" + (job.WindowsReason ?? "別ドライブへの移動専用です");
            return false;
        }
        if (receipt != null && (!ok || receipt.Completed < files.Length))
        {
            int left = files.Length - receipt.Completed;
            if (job != null && job.KeptCopy)
                OperationMessage = "照合を中止しました。確認中の項目は移動元と移動先の両方に残しました";
            else if (receipt.LocalIssue != null)
                OperationMessage = String.Format("移動を中断　{0:N0} 件移動・{1:N0} 件未移動　{2}",
                    receipt.Completed, left, receipt.LocalIssue);
            else if (receipt.HasUnfinishedMerge)
                OperationMessage = receipt.UnfinishedSummary(ok);
            else
                OperationMessage = ok ? String.Format("{0:N0} 件移動・{1:N0} 件スキップ", receipt.Completed, left)
                                      : String.Format("移動を中断　{0:N0} 件移動・{1:N0} 件未移動", receipt.Completed, left);
        }
        else if (!ok) OperationMessage = "操作を中断しました";
        else if (recycle) SetResult("ごみ箱への移動処理が終了しました", "ごみ箱への移動処理が終了しました");
        else
        {
            string action = link ? String.Format("ショートカット {0:N0} 件作成", files.Length) :
                move ? String.Format("{0:N0} 件移動", files.Length) : "コピー処理終了";
            string leaf = ResultDestination(dest, files);
            string hint = completedMove != null ?
                (completedMove.CrossDrive && completedMove.Count == 0 ? "　ドライブ間の移動は取り消せません" :
                 completedMove.Unavailable > 0 ? "　結合など一部は取り消し対象外" : "　Ctrl+Z で戻す") : "";
            string route = job == null ? null : job.Route;
            if (route != null) action += "　" + route;
            SetResult(action + " → " + dest + hint, action + " → " + leaf + hint);
            if (move) recentMove = MovedVisit(receipt, files.Length, dest);
        }
        return ok;
    }
    catch (Exception e)
    {
        OperationMessage = e.Message;
        Error(e);
        return false;
    }
    finally
    {
        if (job != null) transfers.Remove(job);
        operations--;
        if (job == null || job.Running) CapacityAfterTransfer(files, dest, move, recycle);
        RememberMoves(receipt);
        if (batch != null && requestedMove == batch)
        {
            requestedMove = null;
            if (completedMove != null && completedMove.Count > 0 && LastUndo == completedMove && !IsTransferring)
                UndoLast();
            // No undo runs when the move was cancelled or had no eligible items.
            if (!restoring) EndMoveUndo();
        }
    }
}
internal void CopyText(string value)
{
    try
    {
        Clipboard.SetText(value);
        OperationMessage = "パスをコピーしました";
    }
    catch (Exception e) { Error(e); }
}
void OpenSelectedFolders()
{
    var pane = Active;
    var tab = pane.Tab;
    var folders = pane.SelectedFolders().Take(33).ToArray();
    var paths = folders.Select(item => item.Path).ToArray();
    if (paths.Length == 0 || paths.Length > 32)
    {
        TabHint(paths.Length == 0 ? "一覧でフォルダーを選んでください" : "一度に開けるフォルダーは32件までです");
        return;
    }
    if (paths.Length > 8 && MessageBox.Show(this, paths.Length + " 個のフォルダーを別々のタブで開きますか？",
        "フォルダーを開く", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
    // The dialog pumps watcher notifications. Never open obsolete locations,
    // or silently substitute a different batch for the one just confirmed.
    if (paths.Length > 8 && (pane != Active || tab != pane.Tab || !pane.SameFolderSelection(folders)))
    {
        TabHint("一覧が変わったため開きませんでした。フォルダーを選び直してください",
                "一覧が変わりました。選び直してください");
        return;
    }
    int ignored = pane.List.SelectedIndices.Count - paths.Length;
    pane.OpenFolders(paths);
    string message = paths.Length + " 個のフォルダーを開きました";
    TabHint(message + (ignored > 0 ? "（ファイル " + ignored + " 件は対象外）" : ""), message);
}
void CopyPaths()
{
    var selected = Active.Selection();
    CopyText(selected.Length == 0 ? Active.Tab.Path : String.Join(Environment.NewLine, selected));
}
void Copy(bool cut)
{
    try
    {
        PublishFiles(Active.Selection(), cut);
    }
    catch (Exception e)
    {
        Error(e);
    }
}
// Query CF_HDROP without opening the clipboard or fetching delayed file data on menu open.
[System.Runtime.InteropServices.DllImport("user32.dll")]
static extern bool IsClipboardFormatAvailable(uint format);
static bool CanPasteFiles()
{
    const uint CF_HDROP = 15;
    return IsClipboardFormatAvailable(CF_HDROP);
}
void Paste()
{
    if (CanPasteFiles()) MenuPaste(Active, Active.Tab, Active.Tab.Path)();
}
async void PasteInto(string destination, Pane pane, uint sequence, Func<bool> stillCurrent, bool memoryMove)
{
    try
    {
        var data = Clipboard.GetDataObject();
        var paths = data == null ? null : data.GetData(DataFormats.FileDrop) as string[];
        bool cut = paths != null && Actions.Cut(data);
        // A delayed data provider can yield to another application during the read.
        if (closing || IsDisposed) return;
        if (!stillCurrent())
        {
            PasteChanged();
            return;
        }
        if (paths == null || paths.Length == 0) return;
        if (memoryMove && (!cut || cutPaths == null || cutSequence != sequence || IsTransferring ||
            !cutPaths.SetEquals(paths)))
        {
            PasteChanged();
            return;
        }
        if (Actions.ContainsDestination(paths, destination))
        {
            TabHint("自身やその中には貼り付けできません。別のフォルダーを選んでください。",
                clipboardSequence: sequence);
            return;
        }
        if (!cut)
        {
            await TransferAsync(paths, destination, false, false, destinationPane: pane);
            return;
        }
        if (Actions.AlreadyHere(paths, destination))
        {
            TabHint("切り取った項目はすでにこのフォルダーにあります。移動先で Ctrl+V を押してください。",
                "すでにこの場所にあります。移動先で Ctrl+V", sequence);
            return;
        }
        if (!activeCuts.Add(sequence)) return;
        try
        {
            var receipt = new MoveReceipt(paths.Length);
            bool finished = await TransferAsync(paths, destination, true, false, receipt, destinationPane: pane, memoryMove: memoryMove);
            if (sequence != Actions.GetClipboardSequenceNumber()) return;
            if (receipt.Completed == paths.Length)
                Clipboard.Clear();
            else
            {
                if (receipt.Completed > 0)
                    PublishFiles(receipt.Remaining(paths), true);
                if (finished || receipt.Completed > 0 || receipt.WasInterrupted)
                {
                    retrySequence = Actions.GetClipboardSequenceNumber();
                    RefreshSummary();
                }
            }
        }
        finally { activeCuts.Remove(sequence); }
    }
    catch (Exception e)
    {
        Error(e);
    }
}
async void Delete()
{
    if (recycling || restoring) return;
    var pane = Active;
    var tab = pane.Tab;
    string origin = tab.Path;
    var items = pane.RecycleSelection();
    if (items.Length == 0) return;
    bool reviewNeeded = RecycleReview.Required(items);
    if (reviewNeeded)
    {
        using (var review = new RecycleReview(Font, origin, items))
            if (review.ShowDialog(this) != DialogResult.OK) return;
    }
    if (closing || Active != pane || pane.Tab != tab || origin != tab.Path || !pane.StillSelected(items))
    {
        TabHint("一覧が変わったため中止しました。対象を確認して選び直してください");
        return;
    }
    await RecycleItems(items, reviewNeeded ? null : items[0]);
}
        void RenameSelection()
        {
            int count = Active.List.SelectedIndices.Count;
            if (count != 1)
            {
                TabHint(count == 0 ? "名前を変更する項目を選んでください" :
                    String.Format("{0:N0} 件選択中です。名前を変更する項目を 1 件だけ選んでください", count),
                    "名前の変更は 1 件ずつです");
                return;
            }
            var paths = Active.Selection();
            if (!restoring && paths.Length == 1) Active.StartRename(paths[0]);
        }
        internal async Task ApplyNameAsync(Pane pane, FolderTab tab, string src, string updated, Task<string> identity)
        {
            if (restoring || closing) throw new InvalidOperationException("ファイル操作が終わってから変更してください。");
            operations++;
            try { await RenameItemAsync(src, Path.Combine(Path.GetDirectoryName(src), updated), identity); }
            finally { operations--; }
            if (Active == pane && pane.Tab == tab &&
                String.Equals(Path.GetDirectoryName(src), tab.Path, StringComparison.OrdinalIgnoreCase) &&
                !String.IsNullOrEmpty(tab.Filter) && !SearchTerms.NameFilter(tab.Filter)(updated))
            {
                tab.PendingRenameReveal = Path.Combine(tab.Path, updated);
                TabHint("「" + updated + "」に変更しました　Esc で絞り込みを解除して表示", "名前を変更しました　Esc で表示");
                renameHintVisible = tabHintVisible;
            }
        }
        async Task PausePathReads(PathRename change)
        {
            foreach (var pane in Panes) pane.PauseForRename(change);
            if (preview != null && !preview.IsDisposed) preview.PauseForRename(change);
            var reads = localReads.Where(item => change.Includes(item.Value)).Select(item => item.Key).ToArray();
            // The owner handles read failures. Here we only need its handles closed.
            if (reads.Length > 0) await Task.WhenAll(reads).ContinueWith(t => { }, TaskScheduler.Default);
        }
        void FollowPathChange(PathRename change)
        {
            foreach (var job in queue) job.Path = change.Map(job.Path);
            lastOutput = change.Map(lastOutput);
            foreach(var result in sumiResults)
            {
                result.Input=change.Map(result.Input);
                result.Output=change.Map(result.Output);
            }
            if(queue.Count>0)SumiProgress();
            else if(refreshSumiPopup!=null)refreshSumiPopup();
            string displayed = Active.Tab.Path;
            // Publish the new exclusions before any pane starts reading the new paths.
            Model.Cache.FollowPaths(change);
            foreach (var dialog in OwnedForms.OfType<SettingsDialog>())
                dialog.FollowPaths(change);
            foreach (var pane in Panes) pane.FollowRename(change);
            UpdateSavedPaths(change);
            if (preview != null && !preview.IsDisposed) preview.FollowRename(change);
            if (displayed != Active.Tab.Path)
            {
                if (address.Text == displayed) ShowAddress(Active.Tab.Path);
                else UpdateTrail(Active.Tab.Path);
            }
            if (!change.IsMove || change.Relocated) Dirty();
        }
        internal async Task RenameItemAsync(string source, string destination, Task<string> snapshot = null)
        {
            var expected = await (snapshot ?? Task.Run(() => Actions.ItemIdentity(source)));
            if (expected == null)
                throw new InvalidOperationException("変更元を確認できません。一覧を更新して選び直してください。");
            await renameLock.WaitAsync();
            try
            {
                bool directory = await Task.Run(() => (File.GetAttributes(source) & FileAttributes.Directory) != 0);
                var rename = new PathRename(source, destination, directory);
                bool moved = false;
                string identity = null;
                pendingRename = rename;
                try
                {
                    await PausePathReads(rename);
                    identity = await Task.Run(() => Actions.RenameChecked(source, destination, expected, directory));
                    moved = true;
                }
                finally
                {
                    pendingRename = null;
                    if (moved)
                    {
                        RememberUndo(new PathUndo(source, destination, identity, directory));
                        FollowPathChange(rename);
                        OperationMessage = identity == null ? "名前を変更しました　取り消し対象外" : "名前を変更しました　Ctrl+Z で戻す";
                    }
                    else ResumeUnchangedPaths(rename);
                }
            }
            finally { renameLock.Release(); }
        }
        void NewFolder()
        {
            FlushFilter();
            Active.BeginFolder();
        }

        internal async Task CreateFolderAsync(string path, string name)
        {
            operations++;
            try
            {
                await Task.Run(() => {
                    // Only CreateDirectory decides whether the name is still free.
                    if (!CreateDirectory(Path.Combine(path, name), IntPtr.Zero))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                });
                RememberUndo(new UndoBoundary("フォルダーの作成"));
            }
            finally { operations--; }
        }
protected override bool ProcessCmdKey(ref Message msg, Keys key)
{
    if (key == Keys.Escape && cancelDividerDrag != null)
    {
        cancelDividerDrag();
        return true;
    }
    if (Active == null || Active.EditingName || Active.EditingFolder)
        return base.ProcessCmdKey(ref msg, key);
    if (key == Keys.F8 || (key == Keys.Escape && overview != null && !address.Focused && !filter.Focused))
    {
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0) ToggleDriveList();
        return true;
    }
    // These commands are independent of the focused drive or file selection.
    if (key == Keys.F1 || key == (Keys.Control | Keys.Oemcomma) || key == (Keys.Control | Keys.Shift | Keys.A))
    {
        if ((msg.LParam.ToInt64() & 0x40000000L) != 0) return true;
        if (key == Keys.F1) ShowGuide();
        else if (key == (Keys.Control | Keys.Oemcomma)) ShowSettings();
        else FindTab();
        return true;
    }
    if ((key & Keys.Modifiers)==Keys.Alt && (key & Keys.KeyCode)>=Keys.D1 && (key & Keys.KeyCode)<=Keys.D4)
    {
        JumpPane((int)(key & Keys.KeyCode)-(int)Keys.D1);
        return true;
    }
    if (overview != null && overview.ContainsFocus)
    {
        if (overview.HandleKey(key)) return true;
        // List shortcuts such as Delete must not target files behind a focused drive.
        if (key != Keys.F6 && key != (Keys.Shift | Keys.F6) && key != Keys.F11 && key != Keys.F4 &&
            key != (Keys.Control | Keys.L) && key != (Keys.Control | Keys.F) && key != (Keys.Control | Keys.Tab) &&
            key != (Keys.Control | Keys.Shift | Keys.Tab))
            return base.ProcessCmdKey(ref msg, key);
    }
    // Holding a shortcut must not close a whole group or start duplicate transfers.
    if ((msg.LParam.ToInt64() & 0x40000000L) != 0 &&
        (key == (Keys.Control | Keys.W) || key == (Keys.Control | Keys.T) ||
         key == (Keys.Control | Keys.Shift | Keys.T) || key == (Keys.Control | Keys.D) ||
         (!address.Focused && !filter.Focused && (key == Keys.Delete || key == (Keys.Control | Keys.V) ||
          key == (Keys.Shift | Keys.Insert) || key == (Keys.Control | Keys.Enter)))))
        return true;
    if (key == (Keys.Control | Keys.Shift | Keys.K))
    {
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0) Active.TogglePin(Active.Tab);
        return true;
    }
    if (key == (Keys.Alt | Keys.Q))
    {
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0 && MovingTab == null && dropPane == null)
        {
            FlushFilter();
            Active.SwitchPrevious();
        }
        return true;
    }
    if (key == (Keys.Control | Keys.Shift | Keys.B)) { BrowseFavorites(); return true; }
    if (key == (Keys.Control | Keys.D)) { ToggleFavorite(); return true; }
    if (key == (Keys.Control | Keys.Shift | Keys.S)) { SaveSetDialog(); return true; }
    if (key == (Keys.Control | Keys.Shift | Keys.O)) { BrowseSets(); return true; }
    if (key == (Keys.Control | Keys.Shift | Keys.D)) { ShowDuplicates(); return true; }
    if (key == (Keys.Control | Keys.Shift | Keys.H)) { ShowMoveHistory(this); return true; }
    if (key == Keys.F11)
    {
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0) ToggleExpandedPane();
        return true;
    }
    if (key == Keys.F6 || key == (Keys.Shift | Keys.F6))
    {
        CyclePane(key == Keys.F6 ? 1 : -1);
        return true;
    }
    if (key == Keys.F4)
    {
        drives.ShowDropDown();
        var choices = drives.DropDownItems.OfType<ToolStripMenuItem>();
        var current = choices.FirstOrDefault(item => item.Checked) ?? choices.FirstOrDefault();
        if (current != null) current.Select();
        return true;
    }
    if (key == (Keys.Control | Keys.L) || key == (Keys.Alt | Keys.D))
    {
        address.Focus();
        address.SelectAll();
        return true;
    }
    if (key == (Keys.Control | Keys.F))
    {
        filter.Focus();
        filter.SelectAll();
        return true;
    }
    var digitKey = key & Keys.KeyCode;
    bool keypad = digitKey >= Keys.NumPad1 && digitKey <= Keys.NumPad9;
    if ((key & Keys.Modifiers) == Keys.Control && (keypad || (digitKey >= Keys.D1 && digitKey <= Keys.D9)) &&
        !address.Focused && !filter.Focused)
    {
        var tabs = Active.State.Tabs;
        int slot = (int)digitKey - (int)(keypad ? Keys.NumPad1 : Keys.D1);
        if (slot == 8) slot = tabs.Count - 1;
        if (slot < tabs.Count) Active.SelectTab(tabs[slot]);
        return true;
    }
    if (key == (Keys.Control | Keys.Shift | Keys.PageUp) || key == (Keys.Control | Keys.Shift | Keys.PageDown))
    {
        if (MovingTab==null && dropPane==null)
        {
            FlushFilter();
            Active.ShiftTab(Active.Tab,(key & Keys.KeyCode)==Keys.PageUp ? -1 : 1);
        }
        return true;
    }
    if (key == (Keys.Control | Keys.Tab) || key == (Keys.Control | Keys.Shift | Keys.Tab) ||
        key == (Keys.Control | Keys.PageDown) || key == (Keys.Control | Keys.PageUp))
    {
        var state = Active.State;
        int step = (key & Keys.Shift) != 0 || (key & Keys.KeyCode) == Keys.PageUp ? -1 : 1;
        Active.SelectTab(state.Tabs[(state.Index + state.Tabs.Count + step) % state.Tabs.Count]);
        return true;
    }
    switch (key)
    {
    case Keys.Alt | Keys.Up:
        if ((msg.LParam.ToInt64() & 0x40000000L) != 0) return true;
        FlushFilter();
        Active.Up();
        return true;
    case Keys.BrowserBack:
    case Keys.BrowserForward:
    case Keys.Alt | Keys.Left:
    case Keys.Alt | Keys.Right:
        if ((msg.LParam.ToInt64() & 0x40000000L) != 0) return true;
        NavigateHistory(Active, key == Keys.BrowserForward || key == (Keys.Alt | Keys.Right));
        return true;
    }
    // Tab commands also work inside the toolbar. Commit the pending filter
    // before the pane snapshots the current selection or changes its tab.
    if (key == (Keys.Control | Keys.T) || key == (Keys.Control | Keys.W) ||
        key == (Keys.Control | Keys.Shift | Keys.T))
    {
        FlushFilter();
        if (key == (Keys.Control | Keys.T)) Active.AddTab(Active.Tab.Path, true);
        else if (key == (Keys.Control | Keys.W)) Active.CloseTab(Active.Tab);
        else Active.ReopenTab();
        return true;
    }
    if (!address.Focused && key == (Keys.Control | Keys.Shift | Keys.N))
    {
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0) NewFolder();
        return true;
    }
    if (address.Focused || filter.Focused)
        return base.ProcessCmdKey(ref msg, key);
    if (key == (Keys.Control | Keys.Z))
    {
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0) UndoLast();
        return true;
    }
    if (key == Keys.Back && Active.List.Focused)
    {
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0)
        {
            FlushFilter();
            Active.Up();
        }
        return true;
    }
    if (key == Keys.Escape && Active.List.Focused)
    {
        if (Active.CancelDeferredPreview()) return true;
        if (cutPaths != null && !IsTransferring && cutSequence == Actions.GetClipboardSequenceNumber())
        {
            if (Actions.CancelCut(Handle, cutSequence)) ClipboardChanged();
            else if (cutSequence == Actions.GetClipboardSequenceNumber())
                OperationMessage = "切り取りを解除できません。もう一度 Esc を押してください。";
            return true;
        }
        if (!String.IsNullOrEmpty(Active.Tab.Filter))
        {
            ClearPaneFilter(Active);
            return true;
        }
    }
    switch (key)
    {
    case Keys.Alt | Keys.Down:
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0) ShowParents();
        break;
    case Keys.Control | Keys.Shift | Keys.R:
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0) ReverseOrder();
        break;
    case Keys.Control | Keys.Shift | Keys.D1:
    case Keys.Control | Keys.Shift | Keys.D2:
    case Keys.Control | Keys.Shift | Keys.D3:
        Active.SetThumbnailSize((int)Keys.D3 - (int)(key & Keys.KeyCode));
        break;
    case Keys.Control | Keys.Shift | Keys.D4:
        if (Active.Tab.Pictures) Active.SetView(false);
        break;
    case Keys.Control | Keys.H:
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0) Active.ToggleHidden();
        break;
    case Keys.Control | Keys.Enter:
        OpenSelectedFolders();
        break;
    case Keys.Alt | Keys.Enter:
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0) ShowProperties();
        break;
    case Keys.Control | Keys.Shift | Keys.P:
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0) Active.PreviewSelection(true);
        break;
    case Keys.Control | Keys.Shift | Keys.C:
        CopyPaths();
        break;
    case Keys.Control | Keys.Alt | Keys.D1:
    case Keys.Control | Keys.Alt | Keys.D2:
    case Keys.Control | Keys.Alt | Keys.D3:
    case Keys.Control | Keys.Alt | Keys.D4:
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0) CopyToPane((int)(key & Keys.KeyCode) - (int)Keys.D1);
        break;
    case Keys.Control | Keys.Insert:
    case Keys.Control | Keys.C:
        Copy(false);
        break;
    case Keys.Control | Keys.X:
        Copy(true);
        break;
    case Keys.Shift | Keys.Insert:
    case Keys.Control | Keys.V:
        Paste();
        break;
    case Keys.F7:
    case Keys.Shift | Keys.F7:
        Active.WalkSelection(key == Keys.F7 ? 1 : -1);
        break;
    case Keys.Control | Keys.I:
        if ((msg.LParam.ToInt64() & 0x40000000L) == 0) Active.InvertSelection();
        break;
    case Keys.Control | Keys.A:
        Active.List.SelectAllRows();
        break;
    case Keys.Delete:
        Delete();
        break;
    case Keys.Shift | Keys.F2:
        Active.EditTab(Active.Tab);
        break;
    case Keys.F2:
        RenameSelection();
        break;
    case Keys.F5:
        Active.RefreshFolder();
        break;
    case Keys.Control | Keys.F5:
        Active.RefreshFolder(true);
        break;
    case Keys.Apps:
    case Keys.Shift | Keys.F10:
        Active.ContextAt(Active.KeyboardMenuPoint());
        break;
    default:
        return base.ProcessCmdKey(ref msg, key);
    }
    return true;
}
protected override void Dispose(bool disposing)
{
    if (disposing)
    {
        if(audioStop!=null)audioStop.Cancel();
        if(sumiStop!=null)sumiStop.Cancel();
        viewTips.Dispose();
        popupMenus.Dispose();
        save.Dispose();
        pictures.Dispose();
        driveLetters.Dispose();
        foreach (var read in reads.Values) read.Stop();
        transferSpace.Dispose();
        dimensionDelay.Dispose();
        resultTimeout.Dispose();
        if (delayProbe != null) delayProbe.Dispose();
        filterDelay.Dispose();
        if (!canClose) Task.Run(() => Cache.Dispose());
    }
    base.Dispose(disposing);
    if (disposing) { Symbols.Dispose(); Emphasis.Dispose(); uiFont.Dispose(); if (applicationIcon != null) applicationIcon.Dispose(); }
}
}
}
