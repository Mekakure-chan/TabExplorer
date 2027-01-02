using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Globalization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class Entry
    {
        public string Path, Name, Kind, Key;
        public bool Folder, Image, Cover, OwnIcon, Hidden, Offline;
        internal System.Drawing.Size? Pixels;
        public string Caption { get { return (Hidden ? "〔隠し〕" : "") + (Offline ? "〔オフライン〕" : "") + Name; } }
        internal bool AutoThumbnail { get { return !Offline && (Image || Cover); } }
        // Preserve the underlying sort key even when no extension was supplied.
        public string TypeLabel { get { return Kind == "" ? "拡張子なし" : Kind; } }
        public string IconKey;
        public string Volume;
        public long Modified, Created;
        public bool ForcePicture;
        public long Size;
        public DateTime Date;
        public static Entry From(FileSystemInfo f, string volume = null)
        {
            bool folder = (f.Attributes & FileAttributes.Directory) != 0;
            string ext = f.Extension.ToLowerInvariant();
            long size = folder ? 0 : ((FileInfo)f).Length;
            DateTime date = f.LastWriteTime;
            bool own = !folder && (ext == ".exe" || ext == ".lnk" || ext == ".ico" ||
                ext == ".cur" || ext == ".url" || ext == ".scr" || ext == ".cpl" || ext == ".appref-ms") &&
                (f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0 &&
                !f.FullName.StartsWith(@"\\", StringComparison.Ordinal);
            bool offline = (f.Attributes & FileAttributes.Offline) != 0;
            // A placeholder may change availability without changing length or timestamps.
            string key = f.FullName + "|" + date.Ticks + "|" + size + (offline ? "|O" : "") + (folder ? "|D" : "");
            return new Entry { Path = f.FullName,
                               Modified = f.LastWriteTimeUtc.Ticks,
                               Created = f.CreationTimeUtc.ToFileTimeUtc(),
                               Offline = offline,
                               Hidden = (f.Attributes & FileAttributes.Hidden) != 0,
                               Volume = (f.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint | FileAttributes.Hidden)) == 0 ? volume : null,
                               OwnIcon = own, IconKey = own ? key + "|I" : "|A" + ext,
                               Name = f.Name,
                               Folder = folder,
                               Cover = folder && (f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0,
                               Image = !folder && Pictures.IsImageExtension(ext),
                               Size = size,
                               Date = date,
                               Kind = folder ? "フォルダー" : ext.TrimStart('.').ToUpperInvariant(),
                               Key = key };
        }
    }
    class FileNameList : ListView
    {
        [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
        static extern IntPtr TipMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        // The native ListView will otherwise show the name of whichever row
        // scrolls under the stationary pointer, even when editing another row.
        Point? pausedPointer;
        void SetItemTips(bool enabled)
        {
            if (!IsHandleCreated || !ShowItemToolTips || (!enabled && pausedPointer.HasValue)) return;
            const int GetToolTips = 0x104E, ActivateTip = 0x0401;
            IntPtr tip = TipMessage(Handle, GetToolTips, IntPtr.Zero, IntPtr.Zero);
            if (tip == IntPtr.Zero) return;
            pausedPointer = enabled ? (Point?)null : Cursor.Position;
            TipMessage(tip, ActivateTip, enabled ? new IntPtr(1) : IntPtr.Zero, IntPtr.Zero);
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            SetItemTips(false);
            return base.ProcessCmdKey(ref msg, keys);
        }
        protected override void WndProc(ref Message m)
        {
            const int KeyDown = 0x0100, MouseWheel = 0x020A, VerticalScroll = 0x0115;
            const int MouseMoveMessage = 0x0200, KillFocus = 0x0008;
            if (m.Msg == KeyDown || m.Msg == MouseWheel || m.Msg == VerticalScroll || m.Msg == KillFocus)
                SetItemTips(false);
            else if (m.Msg == MouseMoveMessage && pausedPointer.HasValue && Cursor.Position != pausedPointer.Value)
                SetItemTips(true);
            base.WndProc(ref m);
        }
    }

    sealed partial class FileList : FileNameList
    {
        // LVM_SETITEMSTATE with index -1 updates the entire virtual list in one notification.
        [StructLayout(LayoutKind.Sequential)]
        struct NativeListItem
        {
            public uint Mask;
            public int Item, SubItem;
            public uint State, StateMask;
            public IntPtr Text;
            public int TextCapacity, Image;
            public IntPtr Param;
            public int Indent, GroupId;
            public uint ColumnCount;
            public IntPtr Columns, ColumnFormats;
            public int Group;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr index, ref NativeListItem item);
        bool protectAll;
        int allSince;
        public void SelectAllRows()
        {
            if (CancelNameClick != null) CancelNameClick();
            protectAll = true;
            allSince = Environment.TickCount;
            SelectEveryRow();
        }
        void SelectEveryRow()
        {
            if (VirtualListSize == 0) return;
            const uint Selected = 2;
            var item = new NativeListItem { StateMask = Selected, State = Selected };
            SendMessage(Handle, 0x102B, new IntPtr(-1), ref item);
        }
        internal void InvertRows()
        {
            int total=VirtualListSize, count=SelectedIndices.Count;
            if(total==0)return;
            if(count==0){SelectAllRows();return;}
            if(count==total){SelectedIndices.Clear();return;}
            // Change the whole list once, then correct only the smaller set.
            bool startSelected=count<=total/2;
            var selected=new System.Collections.BitArray(total);
            foreach(int i in SelectedIndices)selected[i]=true;
            if(startSelected)SelectAllRows();
            else SelectedIndices.Clear();
            var item=new NativeListItem {StateMask=2,State=startSelected ? 0u : 2u};
            for(int i=0;i<total;i++)
                if(selected[i]==startSelected)SendMessage(Handle,0x102B,(IntPtr)i,ref item);
        }
        public event Action<int> Zoom;
        public event Action BeforeScroll;
        internal int ScrollOffset { get { return IsHandleCreated ? GetScrollPos(Handle, 1) : 0; } }
        public event Func<bool> PreviewRequested;
        int wheelRemainder;
        internal void ResetZoomInput() { wheelRemainder = 0; }
        [DllImport("user32.dll")]
        static extern int GetScrollPos(IntPtr window, int bar);
        // Native icon view spans the outer columns when a Shift range wraps to
        // the left. Keep native navigation and scrolling, trim only the excess
        // at the two ends, and leave earlier Ctrl selections alone.
        int shiftOrigin = -1;
        HashSet<int> additiveSelection;
        internal int NextSelected(int after)
        {
            return SendMessage(Handle, 0x100C, (IntPtr)after, (IntPtr)2).ToInt32();
        }
        void FinishRange()
        {
            int start = shiftOrigin;
            if (start < 0 || !IsHandleCreated || IsDisposed) return;
            int end = FocusIndex;
            if (end < 0 || start >= VirtualListSize || end >= VirtualListSize) return;
            int lo = Math.Min(start,end), hi = Math.Max(start,end);
            // Ctrl+Shift can also clear items outside the range, especially
            // when the user just toggled the origin off or navigated by key.
            if (additiveSelection != null)
                foreach (int i in additiveSelection)
                    if ((i < lo || i > hi) && i < VirtualListSize) SetRow(i, true);
            if (View == View.LargeIcon) TrimRange(lo, hi);
        }
        void TrimRange(int lo, int hi)
        {
            var clear = new NativeListItem { StateMask=2 };
            for (int i = NextSelected(-1); i >= 0; i = NextSelected(i))
            {
                if (i >= lo && i <= hi) { i = hi; continue; }
                if (additiveSelection == null || !additiveSelection.Contains(i))
                    SendMessage(Handle, 0x102B, (IntPtr)i, ref clear);
            }
        }
        // LargeIcon stops at the edge of each physical row. Explorer continues
        // in display order. Leave movement within the row to the native control.
        bool CrossThumbnailRow(Keys arrow)
        {
            int from = FocusIndex;
            int next = from + (arrow == Keys.Left ? -1 : 1);
            if (from < 0 || next < 0 || next >= VirtualListSize ||
                GetItemRect(from, ItemBoundsPortion.Icon).Top == GetItemRect(next, ItemBoundsPortion.Icon).Top)
                return false;

            var modifiers = ModifierKeys;
            var key = new KeyEventArgs(arrow | modifiers);
            OnKeyDown(key);
            if (key.Handled) return true;
            bool extend = (modifiers & Keys.Shift) != 0;
            bool keep = (modifiers & Keys.Control) != 0;
            int mark = SendMessage(Handle, 0x1042, IntPtr.Zero, IntPtr.Zero).ToInt32();
            if (mark < 0 || mark >= VirtualListSize) mark = from;
            if (!extend && !keep)
            {
                SelectedIndices.Clear();
                SetRow(next, true);
                mark = next;
            }
            else if (extend)
            {
                int lo = Math.Min(mark, next), hi = Math.Max(mark, next);
                SetRow(next, true);
                if (!keep) TrimRange(lo, hi);
                // Normally the range is already contiguous. Fill any holes if
                // Ctrl moved focus independently or toggled earlier items.
                if (keep || SelectedIndices.Count != hi - lo + 1)
                    for (int i = lo; i <= hi; ++i) SetRow(i, true);
            }
            Items[next].Focused = true;
            SendMessage(Handle, 0x1043, IntPtr.Zero, (IntPtr)mark);
            EnsureVisible(next);
            return true;
        }
        protected override void OnItemDrag(ItemDragEventArgs e)
        {
            if (e.Button == MouseButtons.Left && pendingPress != null)
            {
                StartRows(pendingPress);
                return;
            }
            // Drag can start inside the native mouse-down loop.
            FinishRange();
            base.OnItemDrag(e);
        }
        // The native details control asks for each cell separately. Reuse
        // the previous row only inside one paint, never across a refresh.
        internal ListViewItem PaintedItem;
        internal Entry PaintedEntry;
        internal bool PaintingDetails;
        bool paintHighContrast;
        int lastThumbnailClick;
        bool scrolledAfterClick;
        bool RecentThumbnailClick
        {
            get { return unchecked((uint)(Environment.TickCount - lastThumbnailClick)) <
                         (uint)(SystemInformation.DoubleClickTime + 250); }
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            if (rowDrag != null)
            {
                if ((keys & Keys.KeyCode) == Keys.Escape) EndRows(true);
                return true;
            }
            if (keys == Keys.Space && PreviewRequested != null)
            {
                // After Space closes a preview, Windows sends subsequent repeats to this list.
                if ((msg.LParam.ToInt64() & 0x40000000L) != 0 || PreviewRequested()) return true;
            }
            return base.ProcessCmdKey(ref msg, keys);
        }
        protected override void WndProc(ref Message m)
        {
            // A native delayed click can collapse a more recent Ctrl+A when
            // the user clicked the already selected label. Let the timer run
            // and preserve only a still-complete selection, never a new click.
            if (m.Msg == 0x0201 || m.Msg == 0x0204 || m.Msg == 0x0203 || m.Msg == 0x0008)
                protectAll = false;
            if (m.Msg == 0x0113 && protectAll && MouseButtons == MouseButtons.None)
            {
                if (unchecked((uint)(Environment.TickCount-allSince)) > (uint)(SystemInformation.DoubleClickTime+250))
                    protectAll = false;
                else if (VirtualListSize > 1 && SelectedIndices.Count == VirtualListSize)
                {
                    int count = VirtualListSize;
                    HandleListMessage(ref m);
                    if (protectAll && IsHandleCreated && Handle == m.HWnd &&
                        count == VirtualListSize && SelectedIndices.Count == 1) SelectEveryRow();
                    return;
                }
            }
            HandleListMessage(ref m);
        }
        void HandleListMessage(ref Message m)
        {
            if (rowDrag != null)
            {
                if (m.Msg == 0x0200 || m.Msg == 0x0202)
                {
                    TrackRows(false);
                    if (m.Msg == 0x0202) EndRows(false);
                    return;
                }
                if (m.Msg == 0x0002 || m.Msg == 0x0008 || m.Msg == 0x001F ||
                    m.Msg == 0x0201 || (m.Msg == 0x0215 && rowScroll != null)) EndRows(false);
            }
            ObserveNamePress(ref m);
            if (m.Msg == 0x004E && PaintColumnHeader(ref m)) return;
            const int MouseWheel = 0x020A, ControlDown = 8;
            long data = m.WParam.ToInt64();
            const int KeyDown = 0x0100, VerticalScroll = 0x0115;
            // Commit the pending resize before the native control applies a new
            // scroll. Otherwise the debounce timer restores the earlier viewport.
            if (BeforeScroll != null &&
                (m.Msg == MouseWheel || m.Msg == VerticalScroll ||
                 (m.Msg == KeyDown && data >= (int)Keys.PageUp && data <= (int)Keys.Down)))
                BeforeScroll();
            if (m.Msg == MouseWheel && (data & ControlDown) != 0 && View == View.LargeIcon && Zoom != null)
            {
                wheelRemainder += (short)(data >> 16);
                int steps = wheelRemainder / 120;
                wheelRemainder %= 120;
                if (steps != 0) Zoom(steps);
                return;
            }
            const int LeftDown = 0x0201, Timer = 0x0113;
            if (m.Msg == MouseWheel) wheelRemainder = 0;
            if (m.Msg == LeftDown && View == View.LargeIcon)
            {
                lastThumbnailClick = Environment.TickCount;
                scrolledAfterClick = false;
            }
            else if (m.Msg == MouseWheel || m.Msg == VerticalScroll)
                scrolledAfterClick = View == View.LargeIcon && RecentThumbnailClick;
            else if (m.Msg == Timer && scrolledAfterClick && RecentThumbnailClick &&
                     View == View.LargeIcon && MouseButtons == MouseButtons.None)
            {
                // Native icon view can reveal the previous click after a double-click
                // interval. Let the timer finish, but keep the user's newer viewport.
                const int VerticalBar = 1, ScrollList = 0x1014;
                int top = GetScrollPos(m.HWnd, VerticalBar);
                base.WndProc(ref m);
                if (IsHandleCreated && Handle == m.HWnd && View == View.LargeIcon)
                {
                    int delta = top - GetScrollPos(m.HWnd, VerticalBar);
                    if (delta != 0) SendMessage(m.HWnd, ScrollList, IntPtr.Zero, (IntPtr)delta);
                }
                return;
            }
            // A freshly populated virtual list can have no caret. Establish
            // Explorer's first-row origin on keyboard use only, without selecting
            // a file or requesting image metadata while merely opening a folder.
            if (m.Msg == KeyDown && (data >= (int)Keys.PageUp && data <= (int)Keys.Down ||
                data == (int)Keys.Space && (ModifierKeys & Keys.Control) != 0) &&
                VirtualListSize > 0 && FocusIndex < 0 && SelectedIndices.Count == 0)
            {
                Items[0].Focused = true;
                SendMessage(Handle, 0x1043, IntPtr.Zero, IntPtr.Zero);
            }
            if (m.Msg == KeyDown && View == View.LargeIcon &&
                (data == (int)Keys.Left || data == (int)Keys.Right) && CrossThumbnailRow((Keys)data))
                return;
            bool rangeClick = m.Msg == LeftDown && (data & 4) != 0;
            bool rangeKey = m.Msg == KeyDown && data >= (int)Keys.PageUp && data <= (int)Keys.Down &&
                (ModifierKeys & Keys.Shift) != 0;
            if ((m.Msg == LeftDown || rangeKey) && pendingPress == null && shiftOrigin < 0)
            {
                var point = new Point(unchecked((int)m.LParam.ToInt64()));
                bool additive = rangeKey ? (ModifierKeys & Keys.Control) != 0 : (data & ControlDown) != 0;
                bool range = (rangeKey && (View == View.LargeIcon || additive)) ||
                    (rangeClick && View == View.LargeIcon && GetItemAt(point.X, point.Y) != null);
                try
                {
                    if (m.Msg == LeftDown && (View == View.LargeIcon || View == View.Details && Columns.Count != 0))
                        pendingPress = SpacePress(point, data);
                    if (range)
                    {
                        shiftOrigin = SendMessage(Handle, 0x1042, IntPtr.Zero, IntPtr.Zero).ToInt32();
                        if (shiftOrigin < 0) shiftOrigin = FocusIndex;
                        if (additive)
                            additiveSelection = pendingPress == null ? new HashSet<int>(SelectedIndices.Cast<int>()) : pendingPress.Previous;
                    }
                    base.WndProc(ref m);
                    // A press in the gutter is still a normal Shift click until
                    // Windows detects a drag and hands it to the marquee.
                    if (range && (pendingPress == null || !pendingPress.Dragged)) FinishRange();
                }
                finally { pendingPress = null; shiftOrigin = -1; additiveSelection = null; }
                return;
            }

            if (m.Msg == 0x000F && View == View.Details && !PaintingDetails)
            {
                paintHighContrast = SystemInformation.HighContrast;
                PaintingDetails = true;
                try { base.WndProc(ref m); }
                finally { PaintingDetails = false; PaintedEntry = null; PaintedItem = null; }
            }
            else base.WndProc(ref m);
            if (m.Msg == 0x204E && m.LParam != IntPtr.Zero && IsHandleCreated && !IsDisposed)
            {
                ObserveFocus(m.LParam);
                // Only NM_CUSTOMDRAW needs colour information, not the frequent
                // virtual cell requests. Re-read the setting on every new paint.
                if (Marshal.ReadInt32(m.LParam, 2 * IntPtr.Size) == -12 &&
                    !(PaintingDetails ? paintHighContrast : SystemInformation.HighContrast))
                    PaintFileItem(ref m);
            }
            if (m.Msg == 0x000F && rowDrag != null && !rowDrag.Box.IsEmpty)
            {
                using (var g = CreateGraphics())
                    ControlPaint.DrawFocusRectangle(g, rowDrag.Box, ForeColor, BackColor);
            }
            if (m.Msg == 0x000F && dropRow >= 0)
            {
                var box = DropBounds(dropRow);
                if (box.Width <= 2 || box.Height <= 2) return;
                using (var g = CreateGraphics())
                using (var pen = new Pen(ExplorerColors.DropEdge, Math.Max(1, LogicalToDeviceUnits(2))))
                {
                    pen.Alignment = System.Drawing.Drawing2D.PenAlignment.Inset;
                    g.DrawRectangle(pen, box.X, box.Y, box.Width - 1, box.Height - 1);
                }
            }
        }
        int dropRow = -1;
        Rectangle DropBounds(int index)
        {
            if (!IsHandleCreated || index < 0 || index >= VirtualListSize) return Rectangle.Empty;
            var box = GetItemRect(index);
            if (View == View.Details) { box.X = 0; box.Width = ClientSize.Width; }
            return box;
        }
        public void MarkDropRow(int index)
        {
            if (index == dropRow) return;
            var old = DropBounds(dropRow);
            dropRow = index;
            if (!old.IsEmpty) Invalidate(old);
            var next = DropBounds(index);
            if (!next.IsEmpty) Invalidate(next);
        }
        public FileList()
        {
            DoubleBuffered = true;
        }
    }
    sealed class TabStrip : FlowLayoutPanel
    {
        public int RowHeight { get; set; }

        protected override void WndProc(ref Message m)
        {
            const int VerticalScrollMessage = 0x115, MouseWheelMessage = 0x20A;
            if ((m.Msg != VerticalScrollMessage && m.Msg != MouseWheelMessage) || RowHeight < 1)
            {
                base.WndProc(ref m);
                return;
            }
            int before = -AutoScrollPosition.Y;
            base.WndProc(ref m);
            int after = -AutoScrollPosition.Y;
            if (after == before || !VerticalScroll.Visible) return;
            int row = after > before ? (after + RowHeight - 1) / RowHeight : after / RowHeight;
            AutoScrollPosition = new Point(-AutoScrollPosition.X, row * RowHeight);
        }
    }

    sealed partial class Pane : Panel
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l);
        [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling=true)]
        static extern int StrCmpLogicalW(string left, string right);
        internal static readonly IComparer<string> FileNames = Comparer<string>.Create(StrCmpLogicalW);
        readonly ToolTip paths = new ToolTip();
        public readonly PaneState State;
        public FolderTab Tab
        {
            get {
                return State.Current;
            }
        }
        readonly MainWindow host;
        readonly List<KeyValuePair<int, FolderTab>> recentlyClosed = new List<KeyValuePair<int, FolderTab>>();
        readonly TabStrip strip =
            new TabStrip { Dock = DockStyle.Top, WrapContents = true, AutoScroll = true, Height = 30,
                                  Margin = Padding.Empty };
        readonly Button addTab = new Button { Text = "+", AccessibleName = "新しいタブ", Height = 25,
                                              Width = 30, Margin = new Padding(0,1,0,1), TabStop = false };
        public readonly FileList List = new FileList();
        // Treat the empty message as part of the list background for clicks and drops.
        sealed class EmptyMessage : Label
        {
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x84) { m.Result = new IntPtr(-1); return; }
                base.WndProc(ref m);
            }
        }
        readonly Label emptyMessage = new EmptyMessage { Visible = false, TabStop = false,
            TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = true,
            Text = "このフォルダーは空です" };
        readonly LinkLabel noMatches = new LinkLabel { Visible = false, TabStop = false, UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleCenter, AccessibleName = "該当なし・絞り込みを解除",
            LinkBehavior = LinkBehavior.AlwaysUnderline };
        internal readonly Label Status = new Label { Dock = DockStyle.Bottom, Visible = false,
                                            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        ImageList small = Pictures.Icons(16, 16);
        ImageList large = Pictures.Icons(Pictures.Width, Pictures.Height);
        readonly Dictionary<string, int> slots =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Queue<string> cached = new Queue<string>();
        readonly Stack<int> freeSlots = new Stack<int>();
        readonly HashSet<string> failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Queue<int> pending = new Queue<int>();
        readonly HashSet<int> queued = new HashSet<int>();
        int hiddenItems;
        Entry[] all = new Entry[0], rows = new Entry[0];
        CancellationTokenSource cancel;
        FolderWatch watcher;
        readonly System.Windows.Forms.Timer change = new System.Windows.Forms.Timer { Interval = 450 };
        readonly System.Windows.Forms.Timer resizeGrid = new System.Windows.Forms.Timer { Interval = 140 };
        CancellationTokenSource coverRead;
        int version;
        bool live, loaded, refreshAgain;
        public bool Live
        {
            get {
                return live;
            }
        }
        // A slow drive letter must not consume the read slots for other letters.
        // UNC paths share the last lane. No handles are opened on the volumes.
        static readonly SemaphoreSlim[] directoryReaders = Enumerable.Range(0, 27)
            .Select(i => new SemaphoreSlim(2)).ToArray();
        internal static SemaphoreSlim ReadersFor(string path)
        {
            int letter = path.Length > 1 && path[1] == ':' ? Char.ToUpperInvariant(path[0]) - 'A' : -1;
            return directoryReaders[letter >= 0 && letter < 26 ? letter : 26];
        }
        public Pane(MainWindow owner, PaneState state)
        {
            host = owner;
            State = state;
            Font = owner.Font;
            Padding = new Padding(2);
            strip.Padding = new Padding(3, 1, 3, 1);
            addTab.FlatStyle = FlatStyle.Flat;
            addTab.Height = Math.Max(25, Font.Height + 9);
            Status.Height = Math.Max(22, Font.Height + 7);
            Status.Padding = new Padding(6, 0, 4, 0);
            Status.UseMnemonic = false;
            MouseEventHandler focusPane = (s, e) => {
                if (e.Button == MouseButtons.Left) FocusFiles();
            };
            Status.MouseDown += focusPane;
            strip.MouseDown += focusPane;
            MouseDown += focusPane;
            ApplyColors();
            List.Dock = DockStyle.Fill;
            List.BorderStyle = BorderStyle.None;
            List.FullRowSelect = true;
            List.HideSelection = false;
            List.VirtualMode = true;
            List.LabelWrap = false;
            List.ShowItemToolTips = true;
            List.View = View.Details;
            List.SmallImageList = small;
            List.LargeImageList = large;
            List.Zoom += steps =>
            {
                SetThumbnailSize(Math.Max(0, Math.Min(2, Tab.ThumbnailSize + steps)));
            };
            List.AllowDrop = true;
            List.AccessibleName = "ファイル一覧";
            List.Columns.Add("名前", LogicalToDeviceUnits(245));
            List.Columns.Add("更新日時", LogicalToDeviceUnits(135));
            List.Columns.Add("種類", LogicalToDeviceUnits(85));
            List.Columns.Add("サイズ", LogicalToDeviceUnits(90), HorizontalAlignment.Right);
            List.ColumnWidthChanging += (s, e) => {
                if (fittingColumns) return;
                if (e.ColumnIndex == 0 && e.NewWidth < MinimumNameWidth)
                {
                    e.NewWidth = MinimumNameWidth;
                    e.Cancel = true;
                }
                if (e.ColumnIndex == 1) SetDateWidth(e.NewWidth);
                var widths = manualWidths[detailProfile];
                if (widths == null)
                    widths = manualWidths[detailProfile] = List.Columns.Cast<ColumnHeader>().Select(c => c.Width).ToArray();
                widths[e.ColumnIndex] = e.NewWidth;
            };
            // Updating the header inside WM_SIZE can leave a stale horizontal
            // scrollbar after a wide details list returns to a narrow pane.
            bool fitQueued = false;
            List.SizeChanged += (s, e) => {
                if (!live || List.Width <= 0) return;
                if (!fitQueued && List.View == View.Details && List.IsHandleCreated)
                {
                    fitQueued = true;
                    List.BeginInvoke((Action)(() => {
                        fitQueued = false;
                        if (!IsDisposed && !Disposing && live) FitDetailColumns();
                    }));
                }
                resizeGrid.Stop();
                resizeGrid.Start();
            };
            totalTimer.Tick += (s, e) => ContinueTotal();
            resizeGrid.Tick += (s, e) => FinishResize();
            releaseTiles.Tick += (s,e) => ReleaseUnusedTiles();
            EnableNameEditing();
            List.BeforeScroll += () => {
                if (EditingName) SubmitName(false);
                if (resizeGrid.Enabled && !applyingRows) FinishResize();
                if (Tab.Pictures)
                {
                    previousScroll = List.ScrollOffset;
                    lastScroll = Environment.TickCount;
                    pictureDirection = 1;
                }
            };
            Controls.Add(List);
            List.Controls.Add(emptyMessage);
            List.Controls.Add(noMatches);
            noMatches.LinkClicked += (s, e) => {
                if (Object.Equals(e.Link.LinkData, "retry"))
                {
                    if (!loaded && live && cancel == null && noMatches.Visible)
                    {
                        FocusFiles();
                        RefreshFolder();
                    }
                }
                else if (Object.Equals(e.Link.LinkData, "hidden")) ToggleHidden();
                else host.ClearPaneFilter(this);
            };
            List.SizeChanged += (s, e) => {
                if (noMatches.Visible) PlaceNoMatches();
                if (emptyMessage.Visible) PlaceEmptyMessage();
            };
            Controls.Add(Status);
            Controls.Add(strip);
            List.SearchForVirtualItem += (s,e) => {
                if (e.IsTextSearch && loaded && !applyingRows && rows.Length == List.VirtualListSize)
                    e.Index = PrefixIndex(rows, e.Text, e.StartIndex);
            };
            List.IsCutRow = i => i >= 0 && i < rows.Length && host.IsCut(rows[i].Path);
            List.RetrieveVirtualItem += (s, e) =>
            {
                if (e.ItemIndex >= rows.Length)
                {
                    e.Item = new ListViewItem("");
                    return;
                }
                Entry r = rows[e.ItemIndex];
                if (List.PaintingDetails && List.PaintedEntry == r)
                {
                    e.Item = List.PaintedItem;
                    return;
                }
                int image = r.Folder ? 0 : !Tab.Pictures && r.Image ? 2 : 1, slot;
                if (Tab.Pictures && r.AutoThumbnail)
                {
                    if (slots.TryGetValue(r.Key, out slot))
                        image = slot;
                    else if (!failed.Contains(r.Key) && queued.Add(e.ItemIndex))
                    {
                        pending.Enqueue(e.ItemIndex);
                        host.WakePictures();
                    }
                }
                if (!r.Folder && (!Tab.Pictures || !r.AutoThumbnail || failed.Contains(r.Key)))
                    image = FileSlot(r, e.ItemIndex, image);
                int width = Tab.Pictures ? List.ThumbnailLabelWidth :
                    List.Columns[0].Width - small.ImageSize.Width - LogicalToDeviceUnits(13);
                string label = r.VisibleName(List, width);
                e.Item = new ListViewItem(
                    new[] { label, r.Date.ToString(dateOnly ? "yyyy/MM/dd" : showSeconds ? "yyyy/MM/dd HH:mm:ss" : "yyyy/MM/dd HH:mm"), r.TypeLabel,
                            r.Folder ? "" : DisplaySize(r.Size) },
                    image);
                if (r.Offline || Tab.Pictures || !showSeconds || List.Columns[2].Width == 0 || List.Columns[3].Width == 0)
                    e.Item.ToolTipText = (r.Offline ? r.Caption : r.Name) + "\n" + r.TypeLabel + "　更新 " +
                        r.Date.ToString("yyyy/MM/dd HH:mm:ss") +
                        (r.Folder ? "" : "　" + e.Item.SubItems[3].Text);
                else if (label != r.Caption) e.Item.ToolTipText = r.Name;
                if (List.PaintingDetails)
                {
                    List.PaintedItem = e.Item;
                    List.PaintedEntry = r;
                }
            };
            List.Enter += (s, e) => { host.ActivatePane(this); RevealTab(); };
            List.Leave += (s, e) => CancelDeferredPreview();
            List.PreviewRequested += () =>
            {
                if (afterFilterLoad == FilterAction.None) return PreviewSelection();
                afterFilterLoad = FilterAction.Preview;
                return true;
            };
            List.RowFocusChanged += () => { if (host.Active == this && !host.IsDisposed) host.RefreshSummary(); };
            List.SelectedIndexChanged += (s, e) => { review = null; UpdateStatus(); };
            List.VirtualItemsSelectionRangeChanged += (s, e) => { review = null; UpdateStatus(); };
            List.KeyDown += (s, e) => {
                EndReview();
                if ((e.KeyData == Keys.Down || e.KeyData == Keys.Up) && ResumeAfterRemoval(e.KeyData == Keys.Down))
                    e.Handled = true;
                else if (e.KeyCode >= Keys.PageUp && e.KeyCode <= Keys.Down)
                    Tab.ClearRemovalPosition();
            };
            string middleFolder=null;
            bool rightClick = false;
            List.MouseDown += (s, e) =>
            {
                rightClick = e.Button == MouseButtons.Right;
                middleFolder=e.Button==MouseButtons.Middle?FolderAt(e.Location):null;
                EndReview();
                Tab.ClearRemovalPosition();
                host.ActivatePane(this);
                RevealTab();
                if (e.Button == MouseButtons.Right)
                {
                    var hit = List.GetItemAt(e.X, e.Y);
                    if (hit == null)
                        List.SelectedIndices.Clear();
                    else if (!hit.Selected)
                    {
                        List.SelectedIndices.Clear();
                        hit.Selected = true;
                    }
                }
            };
            List.MouseUp += (s, e) =>
            {
                string path=middleFolder;
                middleFolder=null;
                if(e.Button==MouseButtons.Middle && path!=null && path==FolderAt(e.Location))
                    OpenInBackground(path);
                // The native list can report a trailing MouseUp at the drag origin.
                // Only a press that never started a drag is a context click.
                bool showMenu = rightClick && e.Button == MouseButtons.Right;
                rightClick = false;
                if (showMenu) ContextAt(List.PointToScreen(e.Location), (ModifierKeys & Keys.Shift) != 0);
            };
            List.ItemActivate += (s, e) => OpenSelection();
            List.ColumnClick += (s, e) => SortRows(e.Column,Tab.SortColumn == e.Column && !Tab.Descending);
            List.ItemDrag += (s, e) =>
            {
                rightClick = false;
                var items = RecycleSelection();
                if (items.Length > 0)
                {
                    var data = new DataObject(DataFormats.FileDrop, items.Select(item => item.Path).ToArray());
                    try
                    {
                        host.RightFileDrag = e.Button == MouseButtons.Right;
                        host.BeginImageDrag(items);
                        List.DoDragDrop(data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
                    }
                    finally { host.RightFileDrag = false; host.EndImageDrag(); host.EndFileDrop(null); }
                }
            };
            RegisterTabTarget(List);
            RegisterTabTarget(strip);
            RegisterTabTarget(addTab);
            RegisterTabTarget(noMatches);
            change.Tick += (s, e) =>
            {
                change.Stop();
                if (!live)
                    return;
                if (cancel != null)
                    refreshAgain = true;
                else
                    Reload(true, background: true);
            };
            strip.SizeChanged += (s, e) => { FitStrip(); RevealTab(); };
            SizeChanged += (s, e) => { FitStrip(); RevealTab(); };
            strip.VisibleChanged += (s, e) => { if (strip.Visible) { FitStrip(); RevealTab(); } };
            paths.SetToolTip(addTab, "このフォルダーを新しいタブで開く  Ctrl+T");
            addTab.Click += (s, e) => { host.ActivatePane(this); AddTab(Tab.Path, true); };
            strip.Controls.Add(addTab);
            InstallOverflowTools();
            RenderTabs();
        }
        string FolderAt(Point point)
        {
            var item=List.GetItemAt(point.X,point.Y);
            return item!=null && item.Index>=0 && item.Index<rows.Length && rows[item.Index].Folder
                ? rows[item.Index].Path : null;
        }
        int DropFolder(DragEventArgs e)
        {
            var p = List.PointToClient(new Point(e.X, e.Y));
            var item = List.GetItemAt(p.X, p.Y);
            return item != null && item.Index >= 0 && item.Index < rows.Length && rows[item.Index].Folder ? item.Index : -1;
        }
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        DragDropEffects Effect(DragEventArgs e, string[] files, string dest)
        {
            if (files.Length == 0) return DragDropEffects.None;
            bool same = true;
            try
            {
                string root = Path.GetPathRoot(dest);
                foreach (string path in files)
                {
                    // Reject the complete drop if an external source included a bad path,
                    // even after an item from another drive. Do not contact disks on hover.
                    string from = Actions.TransferRoot(path);
                    if (from == null) return DragDropEffects.None;
                    if (!String.Equals(from, root, StringComparison.OrdinalIgnoreCase))
                        same = false;
                }
            }
            catch (ArgumentException) { return DragDropEffects.None; }
            catch (PathTooLongException) { return DragDropEffects.None; }
            if (Actions.ContainsDestination(files, dest)) return DragDropEffects.None;
            if ((e.KeyState & 2) != 0 || host.RightFileDrag)
            {
                var choices = DropChoices(e, files, dest);
                if ((choices & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
                return (choices & DragDropEffects.Move) != 0 ? DragDropEffects.Move : choices;
            }
            // Both gestures request a shortcut. Never silently move the source
            // if an external provider does not support links.
            const int AltKey = 32, CtrlShift = 8 | 4;
            if ((e.KeyState & AltKey) != 0 || (e.KeyState & CtrlShift) == CtrlShift)
                return DragDropEffects.Link & e.AllowedEffect;
            bool preferMove = (e.KeyState & 4) != 0 || same || host.Model.MoveAcrossDrives;
            var effect = (e.KeyState & 8) != 0 || !preferMove ? DragDropEffects.Copy : DragDropEffects.Move;
            if ((e.KeyState & (4 | 8)) == 0 && effect == DragDropEffects.Move &&
                (e.AllowedEffect & DragDropEffects.Move) == 0)
                effect = DragDropEffects.Copy;
            // OLE may send one more DragOver with Ctrl up and a stale left
            // button flag after the physical release. Keep the last safe
            // preview for this destination, but allow changes while dragging.
            if (effect == DragDropEffects.Move)
            {
                var previous = host.FileDropPreview(this, dest);
                if ((previous == DragDropEffects.Copy || previous == DragDropEffects.Link) &&
                    GetAsyncKeyState(SystemInformation.MouseButtonsSwapped ? 2 : 1) >= 0)
                    return previous & e.AllowedEffect;
            }
            if (effect == DragDropEffects.Move && Actions.AlreadyHere(files, dest))
                return DragDropEffects.None;
            return effect & e.AllowedEffect;
        }
        static DragDropEffects DropChoices(DragEventArgs e, string[] files, string destination)
        {
            var choices = e.AllowedEffect & (DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
            if (Actions.AlreadyHere(files, destination)) choices &= ~DragDropEffects.Move;
            return choices;
        }
        void DragOverFiles(object s, DragEventArgs e, bool ask)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            int row = DropFolder(e);
            string dest = row < 0 ? Tab.Path : rows[row].Path;
            e.Effect = files == null ? BrowserImage.Preview(e, ask) : Effect(e, files, dest);
            host.ShowFileDrop(this, Tab, dest, row, e.Effect, ask);
        }
        bool AcceptFiles(DragEventArgs e, string destination, bool ask, DragDropEffects preview)
        {
            e.Effect = DragDropEffects.None;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null) return host.DropBrowserImage(e, destination, ask);
            if (files.Length == 0) return false;
            var effect = Effect(e, files, destination);
            // OLE can deliver Drop just after the modifier was released. A
            // displayed copy or shortcut must never become an implicit move.
            if (!ask && effect == DragDropEffects.Move &&
                (preview == DragDropEffects.Copy || preview == DragDropEffects.Link))
                effect = preview & e.AllowedEffect;
            if (effect == DragDropEffects.None) return false;
            if (ask)
            {
                effect = ShellMenu.ChooseDrop(host.Handle, e.X, e.Y, DropChoices(e, files, destination));
                if (effect == DragDropEffects.None || IsDisposed || host.IsDisposed) return false;
            }
            // The asynchronous shell move owns source removal.
            e.Effect = effect == DragDropEffects.Move ? DragDropEffects.None : effect;
            host.Transfer(files, destination, effect == DragDropEffects.Move, false, this, effect == DragDropEffects.Link);
            return true;
        }
        bool activePane;
        FolderTab dropTarget;
        internal void PaintFileDrop(FolderTab tab, int row)
        {
            if (dropTarget != tab)
            {
                var previous = dropTarget;
                dropTarget = tab;
                BackColor = tab == null ? ExplorerColors.Line : ExplorerColors.DropEdge;
                foreach (Button b in strip.Controls)
                    if (b.Tag is FolderTab && (b.Tag == tab || b.Tag == previous)) StyleTab(b, (FolderTab)b.Tag);
                Invalidate();
            }
            List.MarkDropRow(row);
        }
        void StyleTab(Button b, FolderTab t)
        {
            bool selected = t == Tab;
            var tab = (FolderButton)b;
            tab.Current = selected;
            b.Font = selected ? host.Emphasis : Font;
            tab.Operating = selected && activePane;
            b.BackColor = t == dropTarget ? ExplorerColors.Drop : selected ? (activePane ? ExplorerColors.Accent : ExplorerColors.CurrentTab) : TabPalette.Fill(t.TabColor, strip.BackColor);
            b.ForeColor = t == dropTarget ? ExplorerColors.OnDrop :
                selected ? (activePane ? ExplorerColors.OnAccent : ExplorerColors.CurrentTabInk) : ExplorerColors.Ink;
            b.FlatAppearance.MouseOverBackColor = selected || t == dropTarget ? b.BackColor : ExplorerColors.Badge;
            b.Invalidate();
        }
        public void Highlight(bool active)
        {
            if (activePane == active) return;
            activePane = active;
            ApplyColors();
        }
        void ApplyColors()
        {
            BackColor = dropTarget == null ? ExplorerColors.Line : ExplorerColors.DropEdge;
            List.ForeColor = ExplorerColors.Ink;
            List.BackColor = List.View == View.LargeIcon ? ExplorerColors.Matte : ExplorerColors.Surface;
            strip.BackColor = activePane ? ExplorerColors.ActiveRail : ExplorerColors.Rail;
            Invalidate();
            Status.BackColor = activePane ? ExplorerColors.Selected : ExplorerColors.Rail;
            Status.ForeColor = ExplorerColors.Ink;
            addTab.BackColor = strip.BackColor;
            addTab.ForeColor = ExplorerColors.SecondaryInk;
            addTab.FlatAppearance.BorderSize = SystemInformation.HighContrast ? 1 : 0;
            addTab.FlatAppearance.BorderColor = ExplorerColors.Line;
            addTab.FlatAppearance.MouseOverBackColor = ExplorerColors.Selected;
            ColorOverflowTools();
            foreach (Button b in strip.Controls)
                if (b.Tag is FolderTab)
                {
                    StyleTab(b, (FolderTab)b.Tag);
                    if (b.Tag == Tab) b.Invalidate();
                }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!activePane || dropTarget != null) return;
            using (var edge = new SolidBrush(ExplorerColors.Accent))
                e.Graphics.FillRectangle(edge, 0, 0, ClientSize.Width, Padding.Top);
        }
        protected override void OnSystemColorsChanged(EventArgs e)
        {
            base.OnSystemColorsChanged(e);
            if (strip != null && Status != null && addTab != null) ApplyColors();
        }
        static string TabDescription(FolderTab tab)
        {
            return String.Join("　", new[] { tab.GroupName, tab.Alias, tab.TabColor == 0 ? "" : TabPalette.Names[tab.TabColor],
                tab.Pinned ? "ピン留め" : "", tab.ShowHidden ? "隠し項目を表示中" : "", String.IsNullOrEmpty(tab.Filter) ? "" : "絞り込み「" + tab.Filter + "」" }
                .Where(part => !String.IsNullOrEmpty(part)));
        }
        void SetTabCaption(Button button, FolderTab tab, string caption = null)
        {
            if (caption != null) button.Text = caption;
            button.AccessibleDescription = TabDescription(tab);
            int extra = LogicalToDeviceUnits((tab.Pinned ? 14 : 0) + (tab.TabColor == 0 ? 0 : 13));
            button.Padding = new Padding(LogicalToDeviceUnits(5) + extra, 0, LogicalToDeviceUnits(3), 0);
            var folder = (FolderButton)button;
            folder.SetFilter(tab.Filter, host.Emphasis);
            folder.PreferredTabWidth = folder.PreferredFilterWidth + Math.Max(LogicalToDeviceUnits(60), Math.Min(LogicalToDeviceUnits(168),
                Math.Max(TextRenderer.MeasureText(button.Text, Font).Width, TextRenderer.MeasureText(button.Text, host.Emphasis).Width) + LogicalToDeviceUnits(21) + extra));
            button.Width = folder.PreferredTabWidth;
            folder.Invalidate();
            button.AccessibleName = tab.Path;
            paths.SetToolTip(button, (String.IsNullOrEmpty(button.AccessibleDescription) ? "" : button.AccessibleDescription + "\n") + tab.Path);
        }
        internal void EditTab(FolderTab tab)
        {
            using (var editor = new TabAppearance(host.Font, tab))
            {
                if (editor.ShowDialog(host) != DialogResult.OK || !State.Tabs.Contains(tab)) return;
                if (tab.Alias == editor.Alias && tab.TabColor == editor.ColorIndex) return;
                tab.Alias = editor.Alias;
                tab.TabColor = editor.ColorIndex;
                RenderTabs();
                host.Dirty();
            }
        }
        internal void FitTabMetrics()
        {
            int side = LogicalToDeviceUnits(22);
            if (small.ImageSize.Width != side)
            {
                var previous = small;
                ClearDetailIcons(true);
                small = Pictures.Icons(side, side);
                List.SmallImageList = small;
                previous.Dispose();
            }
            FitDetailColumns();
            strip.SuspendLayout();
            try
            {
                addTab.Height = Math.Max(LogicalToDeviceUnits(28), Font.Height + LogicalToDeviceUnits(7));
                Status.Height = Math.Max(LogicalToDeviceUnits(22), Font.Height + LogicalToDeviceUnits(5));
                foreach (Button button in strip.Controls)
                {
                    var tab = button.Tag as FolderTab;
                    if (tab == null)
                    {
                        var group=button as GroupButton;
                        if(group!=null)
                        {
                            group.Height=addTab.Height;
                            group.Margin=addTab.Margin;
                            group.Ideal=TextRenderer.MeasureText(group.Text,group.Font).Width+LogicalToDeviceUnits(14);
                        }
                        continue;
                    }
                    button.Height = addTab.Height;
                    button.Margin = addTab.Margin;
                    SetTabCaption(button, tab);
                }
            }
            finally { strip.ResumeLayout(true); }
            FitStrip();
            RevealTab();
        }
        void FinishResize()
        {
            resizeGrid.Stop();
            if (!live || !loaded || !List.IsHandleCreated || IsDisposed || Disposing) return;
            if (strip.HorizontalScroll.Visible || strip.VerticalScroll.Visible)
            {
                strip.PerformLayout();
                // A docked strip can finish laying out after its parent's SizeChanged.
                if (strip.HorizontalScroll.Visible) FitStrip();
                RevealTab();
            }
            if (Tab.Pictures) ReflowPictures();
            else
            {
                int focus = resizeFocus;
                resizeFocus = -1;
                FitDetailColumns();
                if (focus >= 0 && focus < rows.Length && List.SelectedIndices.Contains(focus))
                {
                    var current = List.FocusedItem;
                    if (current != null && current.Index == focus) List.EnsureVisible(focus);
                }
            }
        }
        // A drag in a folders-only view must not permanently hide file metadata.
        readonly int[][] manualWidths = new int[2][];
        int detailProfile;
        bool fittingColumns, dateOnly, showSeconds;
        int DateWidth(string template)
        {
            return TextRenderer.MeasureText(template, List.Font).Width + LogicalToDeviceUnits(10);
        }
        void SetDateWidth(int width)
        {
            bool day = width < DateWidth("0000/00/00 00:00");
            bool seconds = width >= DateWidth("0000/00/00 00:00:00");
            if (day == dateOnly && seconds == showSeconds) return;
            dateOnly = day;
            showSeconds = seconds;
            List.Invalidate();
        }
        void FitDetailColumns()
        {
            if (fittingColumns || List.View != View.Details ||
                List.Columns.Count != 4 || List.ClientSize.Width <= 0) return;
            fittingColumns = true;
            try
            {
                // Folders sort first, so the last item identifies an all-folder list.
                bool folders = rows.Length > 0 && rows[rows.Length - 1].Folder;
                int profile = folders ? 1 : 0;
                if (manualWidths[profile] != null)
                {
                    if (profile != detailProfile)
                    {
                        SetDateWidth(manualWidths[profile][1]);
                        for (int i = 0; i < 4; i++) List.Columns[i].Width = manualWidths[profile][i];
                        List.Invalidate();
                    }
                    detailProfile = profile;
                    return;
                }
                detailProfile = profile;
                // The vertical scroll bar can appear after a virtual list is populated.
                int available = Math.Min(List.ClientSize.Width, List.Width - SystemInformation.VerticalScrollBarWidth);
                bool compact = available < LogicalToDeviceUnits(490);
                bool narrow = available < LogicalToDeviceUnits(Tab.SortColumn == 1 ? 395 : 465);
                bool tight = available < LogicalToDeviceUnits(395);
                int date = DateWidth(narrow ? "0000/00/00" : available >= LogicalToDeviceUnits(700)
                    ? "0000/00/00 00:00:00" : "0000/00/00 00:00");
                // Preserve the active sort key. Redundant metadata should not squeeze out the name.
                int kind = tight && Tab.SortColumn != 2 ? 0 : LogicalToDeviceUnits(compact ? 64 : 85);
                int size = LogicalToDeviceUnits(narrow ? 74 : compact ? 78 : 86);
                if (folders)
                {
                    if (Tab.SortColumn != 2) kind = 0;
                    if (Tab.SortColumn != 3) size = 0;
                }
                if (((available < LogicalToDeviceUnits(305) && size != 0) || (tight && Tab.SortColumn == 2)) &&
                    Tab.SortColumn != 1) date = 0;
                if (available < LogicalToDeviceUnits(230) && Tab.SortColumn != 3) size = 0;
                SetDateWidth(date);
                int name = Math.Max(MinimumNameWidth, available - date - kind - size - 3);
                int[] widths = { name, date, kind, size };
                for (int i = 0; i < widths.Length; i++)
                    if (List.Columns[i].Width != widths[i]) List.Columns[i].Width = widths[i];
            }
            finally { fittingColumns = false; }
        }
        int MinimumNameWidth { get { return LogicalToDeviceUnits(86); } }
        internal void ResetColumns()
        {
            manualWidths[0] = manualWidths[1] = null;
            FitDetailColumns();
        }
        // Only retain live tabs in this pane. Position and path are not identities.
        readonly List<FolderTab> recentTabs = new List<FolderTab>();
        void TrackCurrentTab()
        {
            if (recentTabs.Count != 0 && recentTabs[0] == Tab) return;
            backgroundTabs.Clear();
            recentTabs.Remove(Tab);
            recentTabs.Insert(0, Tab);
            if (recentTabs.Count > 16) recentTabs.RemoveAt(16);
        }
        internal FolderTab PreviousTab
        {
            get { return recentTabs.FirstOrDefault(t => t != Tab && State.Tabs.Contains(t)); }
        }
        internal void SwitchPrevious()
        {
            var previous = PreviousTab;
            if (previous == null) host.TabHint("この枠でほかのタブを開くと、Alt+Q で交互に切り替えられます");
            else SelectTab(previous);
        }
        internal void UpdateContextTitle(string title)
        {
            bool changed = false;
            foreach (var button in strip.Controls.OfType<FolderButton>())
            {
                var t = (FolderTab)button.Tag;
                bool context = t == Tab && title != t.Title;
                string caption = context ? title : button.LocalTitle;
                if (caption == null || (button.Text == caption && button.HasContextTitle == context)) continue;
                button.HasContextTitle = context;
                SetTabCaption(button, t, caption);
                changed = true;
            }
            if (changed) { FitStrip(); RevealTab(); }
        }

        public void RenderTabs()
        {
            strip.SuspendLayout();
            try
            {
                var buttons = strip.Controls.OfType<Button>().Where(b => b.Tag is FolderTab)
                                   .ToDictionary(b => (FolderTab)b.Tag);
                var places = DistinctPlaces(State.Tabs, true);
                ResetGroups();
                int position = 0;
                var existingTabs = new HashSet<FolderTab>(State.Tabs);
                recentTabs.RemoveAll(t => !existingTabs.Contains(t));
                backgroundTabs.RemoveAll(t => !existingTabs.Contains(t) || !String.IsNullOrEmpty(t.GroupName));
                TrackCurrentTab();
                foreach (var entry in buttons)
                    if (!existingTabs.Contains(entry.Key))
                    {
                        paths.SetToolTip(entry.Value, null);
                        entry.Value.Dispose();
                    }
                for (int i = 0; i < State.Tabs.Count; i++)
                {
                    var tab = State.Tabs[i];
                    Button button;
                    if (!buttons.TryGetValue(tab, out button))
                    {
                        button = CreateTabButton(tab);
                        strip.Controls.Add(button);
                    }
                    string place;
                    string caption = places.TryGetValue(tab, out place) ? tab.Title + " · " + place : tab.Title;
                    var folderButton = (FolderButton)button;
                    folderButton.LocalTitle = caption;
                    folderButton.HasContextTitle = false;
                    if (button.AccessibleName != tab.Path || button.Text != caption ||
                        button.AccessibleDescription != TabDescription(tab))
                        SetTabCaption(button, tab, caption);
                    StyleTab(button, tab);
                    PlaceGroup(tab,ref position);
                    button.Visible = !HiddenByGroup(tab);
                    if (strip.Controls.GetChildIndex(button) != position) strip.Controls.SetChildIndex(button, position);
                    position++;
                }
            }
            finally { strip.ResumeLayout(true); }
            host.UpdatePaneTitles();
            FitStrip();
            RevealTab();
        }
        void RevealTab()
        {
            if (!strip.Visible || !strip.IsHandleCreated || !strip.VerticalScroll.Visible) return;
            var current = strip.Controls.OfType<Button>().FirstOrDefault(b => b.Tag == Tab);
            if (current == null || strip.RowHeight < 1) return;
            // FlowLayoutPanel can leave a fractional row offset when a resize
            // rewraps the tabs. Keep the active row visible on a whole-row boundary.
            int row = strip.RowHeight;
            int offset = -strip.AutoScrollPosition.Y;
            int index = Math.Max(0, (current.Top + offset - strip.Padding.Top) / row);
            int visible = Math.Max(1, (strip.ClientSize.Height - strip.Padding.Vertical) / row);
            int first = Math.Max(index - visible + 1, Math.Min(index, (offset + row / 2) / row));
            if (offset != first * row) strip.AutoScrollPosition = new Point(0, first * row);
        }
        Button CreateTabButton(FolderTab t)
        {
            var b = new FolderButton {
                Height = addTab.Height,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(3, 0, 1, 0),
                AutoEllipsis = true,
                Margin = addTab.Margin,
                FlatStyle = FlatStyle.Flat,
                TabStop = false,
                AllowDrop = true
            };
            b.CloseTab = () => CloseTab(t);
            b.Tag = t;
            b.UseMnemonic = false;
            b.Click += (s, e) => SelectTab(t);
            Point start = Point.Empty;
            bool armed = false;
            b.MouseDown += (s, e) =>
            {
                start = e.Location;
                armed = e.Button == MouseButtons.Left;
                // A drag may be cancelled. Commit a left click only in SelectTab.
                if (!armed) host.ActivatePane(this);
                if (e.Button == MouseButtons.Middle)
                    CloseTab(t);
                if (e.Button == MouseButtons.Right)
                    TabMenu(b, t);
            };
            b.MouseCaptureChanged += (s,e) => { if (!b.Capture) armed = false; };
            b.MouseMove += (s, e) =>
            {
                if (armed && e.Button == MouseButtons.Left && b.Capture &&
                    (Math.Abs(e.X - start.X) > SystemInformation.DragSize.Width ||
                     Math.Abs(e.Y - start.Y) > SystemInformation.DragSize.Height))
                {
                    armed = false;
                    b.Capture = false;
                    host.StartTabMove(this, b, t);
                }
            };
            RegisterTabTarget(b);
            return b;
        }
        void TabMenu(Control b, FolderTab t)
        {
            var m = host.CreatePopupMenu(true);
            m.Items.Add("タブを複製", null, (s, e) => InsertCopy(t));
            m.Items.Add(new ToolStripMenuItem(t.Pinned ? "ピン留めを解除" : "ピン留め", null, (s,e) => TogglePin(t))
                { ShortcutKeyDisplayString = t == Tab ? "Ctrl+Shift+K" : "" });
            var organize = new ToolStripMenuItem("タブの整理");
            organize.DropDownItems.Add(new ToolStripMenuItem("色と別名…", null, (s, e) => EditTab(t))
                { ShortcutKeyDisplayString = t == Tab ? "Shift+F2" : "" });
            m.Items.Add("パスをコピー", null, (s, e) => host.CopyText(t.Path));
            if (!String.IsNullOrEmpty(t.Filter))
            {
                m.Items.Add("絞り込みを解除", null, (s, e) => {
                    if (!State.Tabs.Contains(t)) return;
                    if (t == Tab) host.ClearPaneFilter(this);
                    else
                    {
                        t.PendingRenameReveal = null;
                        t.Filter = "";
                        RenderTabs();
                        host.Dirty();
                    }
                });
            }
            if (State.Tabs.Count > 1)
            {
                organize.DropDownItems.Add(new ToolStripSeparator());
                AddReorderCommands(organize, t);
            }
            m.Items.Add(GroupMenu(t));
            m.Items.Add(organize);
            var move = new ToolStripMenuItem("別の枠へ移動");
            var copy = new ToolStripMenuItem("別の枠へ複製");
            for (int i = 0; i < host.Panes.Length; i++)
            {
                var destination = host.Panes[i];
                if (destination == this || !destination.Live) continue;
                string label = host.ContextDestination(i);
                var target = move.DropDownItems.Add(label, null, (s, e) => {
                    if (host.MovingTab == null) destination.MoveTabHere(this, t, destination.State.Index + 1);
                });
                var duplicate = copy.DropDownItems.Add(label, null, (s, e) => {
                    if (!State.Tabs.Contains(t) || !destination.Live) return;
                    if (t == Tab) Remember();
                    destination.InsertCopy(t);
                });
                target.ToolTipText = duplicate.ToolTipText = destination.Tab.Path;
            }
            if (move.DropDownItems.Count > 0) m.Items.AddRange(new ToolStripItem[] { new ToolStripSeparator(), move, copy });
            else { copy.Dispose(); move.Dispose(); }
            host.AddTabPaste(m, this, t);
            if (CanReopenTab || !t.Pinned) m.Items.Add(new ToolStripSeparator());
            if(CanReopenTab)
            {
                var history=new ToolStripMenuItem("閉じたタブを戻す");
                var labels = ClosedTabLabels(recentlyClosed.Select(pair => pair.Value));
                for(int i=recentlyClosed.Count-1;i>=0;i--)
                {
                    var tab=recentlyClosed[i].Value;
                    string label=labels[tab];
                    var item=new ToolStripMenuItem(label.Replace("&","&&"),null,(s,e)=>ReopenClosed(tab));
                    item.ToolTipText=tab.Path+(String.IsNullOrEmpty(tab.Filter)?"":"\n絞り込み「"+tab.Filter+"」");
                    if(i==recentlyClosed.Count-1)item.ShortcutKeyDisplayString="Ctrl+Shift+T";
                    history.DropDownItems.Add(item);
                }
                m.Items.Add(history);
            }
            if (!t.Pinned) m.Items.Add(new ToolStripMenuItem("タブを閉じる", null, (s, e) => CloseTab(t)) {
                ShortcutKeyDisplayString = t == Tab ? "Ctrl+W" : ""
            });
            m.Show(b, new Point(0, b.Height));
        }
        internal Dictionary<FolderTab, string> ClosedTabLabels(IEnumerable<FolderTab> tabs)
        {
            var items = tabs.ToArray();
            var paths = FolderAddress.HistoryLabels(items.Select(t => t.Path),
                name => Entry.FitName(name, Font, LogicalToDeviceUnits(144)),
                name => Entry.FitName(name, Font, LogicalToDeviceUnits(168)));
            return items.ToDictionary(t => t, t => {
                string label = paths[t.Path];
                if (!String.IsNullOrEmpty(t.Alias))
                    label = Entry.FitName(t.Alias, Font, LogicalToDeviceUnits(148)) + "　｜　" + label;
                if (!String.IsNullOrEmpty(t.Filter))
                    label += "　絞り込み「" + Entry.FitName(t.Filter, Font, LogicalToDeviceUnits(120)) + "」";
                return label;
            });
        }
        public void SelectTab(FolderTab t)
        {
            if (t == Tab)
            {
                RevealTab();
                FocusFiles();
                return;
            }
            // Commit any pending filter on the old tab without updating
            // the same pane's address and summary again before switching.
            if (host.Active == this) host.FlushFilter();
            else host.ActivatePane(this);
            Remember();
            var previous = Tab;
            bool folded = previous.GroupFolded || t.GroupFolded;
            State.Index = State.Tabs.IndexOf(t);
            if (folded) { Switched(); return; }
            TrackCurrentTab();
            foreach (Button b in strip.Controls)
            {
                if (b.Tag == previous || b.Tag == t) StyleTab(b, (FolderTab)b.Tag);
            }
            RevealTab();
            Switched(false);
        }
        // Each saved slot is relative to the tabs present at that close. Project
        // subsequent edits backwards through the (at most ten) later closes.
        void AdjustClosedSlots(int index, int delta)
        {
            // Opening another tab or moving this one makes the home a normal tab.
            if (State.Tabs.Count == 1) State.Tabs[0].TemporaryHome = false;
            for (int i = recentlyClosed.Count - 1; i >= 0; --i)
            {
                var closed = recentlyClosed[i];
                if (index < closed.Key || (index == closed.Key && delta > 0))
                    recentlyClosed[i] = new KeyValuePair<int, FolderTab>(closed.Key + delta, closed.Value);
                else
                    index++;
            }
        }
        void InsertOpenTab(int index, FolderTab tab)
        {
            AdjustClosedSlots(index, 1);
            State.Tabs.Insert(index, tab);
        }
        void DetachOpenTab(int index)
        {
            backgroundTabs.Clear();
            AdjustClosedSlots(index, -1);
            State.Tabs.RemoveAt(index);
        }
        internal void InsertCopy(FolderTab source)
        {
            Remember();
            var copy = source.NewWithView(source.Path);
            copy.Alias = source.Alias;
            copy.GroupName = source.GroupName;
            copy.GroupFolded = source.GroupFolded;
            copy.TabColor = source.TabColor;
            copy.Back.AddRange(source.Back.Select(visit => visit.Copy()));
            copy.Forward.AddRange(source.Forward.Select(visit => visit.Copy()));
            int sourceIndex = State.Tabs.IndexOf(source);
            copy.Opener = new WeakReference<FolderTab>(sourceIndex >= 0 ? source : Tab);
            State.Index = (sourceIndex >= 0 ? sourceIndex : State.Index) + 1;
            InsertOpenTab(State.Index, copy);
            Switched();
        }
        public void AddTab(string path, bool copyView, FolderVisit visit = null)
        {
            Remember();
            var t = copyView ? Tab.NewWithView(path) : new FolderTab(path);
            if (visit != null) visit.Restore(t);
            t.Opener = new WeakReference<FolderTab>(Tab);
            InsertOpenTab(++State.Index, t);
            Switched();
        }
        void Switched(bool rebuild = true)
        {
            if (rebuild) RenderTabs();
            else host.UpdatePaneTitles();
            Reload(false);
            FocusFiles();
            host.Dirty();
        }
        internal void FocusFiles()
        {
            host.BeginPaneAction();
            host.ActivatePane(this);
            List.Focus();
        }
        internal void TogglePin(FolderTab tab)
        {
            if (!State.Tabs.Contains(tab)) return;
            tab.Pinned = !tab.Pinned;
            RenderTabs();
            host.Dirty();
            string action = tab.Pinned ? "ピン留めしました" : "ピン留めを解除しました";
            host.TabHint(action + "　" + tab.Title, action);
        }
        // Call after Remember(). Never replace a home the user started working in.
        bool UnusedHome()
        {
            var t = Tab;
            return State.Tabs.Count == 1 && t.TemporaryHome && t.Path == Session.Home &&
                !t.Pinned && !t.Pictures && !t.ShowHidden && !t.Descending && t.SortColumn == 0 &&
                t.ThumbnailSize == 1 && !t.SquareThumbnails && String.IsNullOrEmpty(t.GroupName) && String.IsNullOrEmpty(t.Alias) &&
                t.TabColor == 0 && String.IsNullOrEmpty(t.Filter) && t.PendingRenameReveal == null &&
                t.Back.Count == 0 && t.Forward.Count == 0 && t.Selected.Length == 0 &&
                (!loaded || List.TopItem == null || List.TopItem.Index == 0);
        }
        public void CloseTab(FolderTab t)
        {
            if (t.Pinned)
            {
                host.TabHint(t == Tab && host.Active == this ?
                    "ピン留め中です。Ctrl+Shift+K で解除してから閉じてください" :
                    "ピン留め中です。タブを右クリックして解除できます");
                return;
            }
            var current = Tab;
            int i = State.Tabs.IndexOf(t);
            if (i < 0) return;
            if (t == current) Remember();
            if (UnusedHome())
            {
                host.TabHint("最後のタブを閉じました。Ctrl+Shift+T で戻せます");
                return;
            }
            t.TemporaryHome = false;
            recentlyClosed.Add(new KeyValuePair<int, FolderTab>(i, t));
            if (recentlyClosed.Count > 10) recentlyClosed.RemoveAt(0);
            State.Tabs.Remove(t);
            if (State.Tabs.Count == 0)
                State.Tabs.Add(new FolderTab(Session.Home) { TemporaryHome = true });
            FolderTab preferred = current;
            if (t == current && t.Opener != null) t.Opener.TryGetTarget(out preferred);
            int reopen = State.Tabs.IndexOf(preferred);
            State.Index = reopen >= 0 ? reopen : Math.Min(i, State.Tabs.Count - 1);
            if (t == current)
                Switched();
            else
            {
                RenderTabs();
                host.Dirty();
            }
        }
        internal bool CanReopenTab { get { return recentlyClosed.Count > 0; } }
        public void ReopenTab()
        {
            if (CanReopenTab)
            {
                ReopenClosed(recentlyClosed[recentlyClosed.Count - 1].Value);
                return;
            }
            var others = host.Panes.Where(p => p.Live && p.CanReopenTab).ToArray();
            if (others.Length == 1)
                host.TabHint("この枠に履歴はありません。Alt+" + (Array.IndexOf(host.Panes, others[0]) + 1) +
                             " で枠を切り替えて Ctrl+Shift+T で戻せます");
            else host.TabHint("この枠に戻せるタブはありません");
        }

        internal void ReopenClosed(FolderTab wanted)
        {
            int target=recentlyClosed.FindIndex(pair=>pair.Value==wanted);
            if(target<0)return;
            Remember();
            if (UnusedHome()) State.Tabs.Clear();
            else Tab.TemporaryHome = false;
            // Replay at most ten closes in reverse, then close all but the chosen
            // tab in their original order. Each stored index belongs to that step.
            var order=new List<FolderTab>(State.Tabs);
            for(int i=recentlyClosed.Count-1;i>=0;i--)
            {
                var entry=recentlyClosed[i];
                order.Insert(Math.Min(entry.Key,order.Count),entry.Value);
            }
            recentlyClosed.RemoveAt(target);
            for(int i=0;i<recentlyClosed.Count;i++)
            {
                var tab=recentlyClosed[i].Value;
                int slot=order.IndexOf(tab);
                recentlyClosed[i]=new KeyValuePair<int,FolderTab>(slot,tab);
                order.RemoveAt(slot);
            }
            // Returning from a restored tab should resume the work interrupted by Reopen.
            // A temporary home disappears on restore and is not a return target.
            wanted.Opener = State.Tabs.Count == 0 ? null : new WeakReference<FolderTab>(Tab);
            int position=order.IndexOf(wanted);
            State.Tabs.Insert(position,wanted);
            State.Index=position;
            Switched();
        }
        internal void RevealAddressFile(string path, bool newTab)
        {
            string parent = Path.GetDirectoryName(path);
            bool same = String.Equals(parent, FolderAddress.TrimEndSeparators(Tab.Path), StringComparison.OrdinalIgnoreCase);
            bool excluded = same && !String.IsNullOrEmpty(Tab.Filter) && !SearchTerms.NameFilter(Tab.Filter)(Path.GetFileName(path));
            if (same && !newTab && !excluded)
            {
                // Reuse the visible list. A newly created file may precede the watcher event.
                int index = Array.FindIndex(rows, row => String.Equals(row.Path, path, StringComparison.OrdinalIgnoreCase));
                if (!loaded || index < 0 || index >= List.VirtualListSize)
                    RevealCreatedFolder(path, false);
                else
                {
                    List.SelectedIndices.Clear();
                    List.Items[index].Selected = true;
                    List.Items[index].Focused = true;
                    List.EnsureVisible(index);
                }
                return;
            }
            var visit = new FolderVisit(parent) { Anchor = path, FocusedPath = path, Selected = new[] { path } };
            OpenLocation(visit, newTab || excluded);
            if (excluded && !newTab) host.TabHint("絞り込みを残して、隣のタブで表示します");
        }
        public void Navigate(string folder)
        {
            string path = FolderAddress.TrimEndSeparators(folder);
            if (!String.Equals(path, FolderAddress.TrimEndSeparators(Tab.Path), StringComparison.OrdinalIgnoreCase))
                OpenLocation(new FolderVisit(path));
        }
        void RecordVisit(List<FolderVisit> history)
        {
            Remember();
            Tab.RecordHistory(history);
        }
        void OpenLocation(FolderVisit visit, bool newTab = false)
        {
            if (Tab.Pinned || newTab)
            {
                AddTab(visit.Path, true, visit);
                return;
            }
            RecordVisit(Tab.Back);
            Tab.Forward.Clear();
            visit.Restore(Tab);
            Switched();
        }
        public void History(bool forward, int steps = 1, bool newTab = false)
        {
            var from = forward ? Tab.Forward : Tab.Back;
            var to = forward ? Tab.Back : Tab.Forward;
            if (steps < 1 || steps > from.Count) return;
            if (Tab.Pinned || newTab)
            {
                var target = from[from.Count - steps];
                AddTab(target.Path, true, target);
                return;
            }
            // Capture the visible list only once. Intermediate visits never reload the pane.
            Remember();
            for (int i = 0; i < steps; i++)
            {
                Tab.RecordHistory(to);
                from[from.Count - 1].Restore(Tab);
                from.RemoveAt(from.Count - 1);
            }
            Switched();
        }
        public void Up()
        {
            string child = FolderAddress.TrimEndSeparators(Tab.Path);
            string parent = Path.GetDirectoryName(child);
            if (!String.IsNullOrEmpty(parent))
            {
                OpenAncestor(parent, child);
            }
        }
        internal void OpenAncestor(string parent, string child, bool newTab = false)
        {
            OpenLocation(new FolderVisit(parent) { Anchor = child, FocusedPath = child, Selected = new[]{child} }, newTab);
        }
        void SetListView(bool pictures)
        {
            ScheduleTileRelease();
            if (!pictures) List.ResetZoomInput();
            List.View = pictures ? View.LargeIcon : View.Details;
            if (pictures && List.IsHandleCreated)
            {
                int width = List.ThumbnailPitch;
                int height = TileHeight(large.ImageSize);
                const int SetIconSpacing = 0x1035;
                SendMessage(List.Handle, SetIconSpacing, IntPtr.Zero, new IntPtr(width | (height << 16)));
            }
            List.BackColor = pictures ? ExplorerColors.Matte : ExplorerColors.Surface;
        }
        internal void SortRows(int column, bool descending)
        {
            if(column<0 || column>3 || (Tab.SortColumn==column && Tab.Descending==descending))return;
            Remember();
            Tab.ClearRemovalPosition();
            Tab.SortColumn=column;
            Tab.Descending=descending;
            if (host.Active == this) host.UpdateOrder();
            if(loaded)
            {
                // A former top item can become the very last item after reversing.
                // Follow the selection, otherwise start at the new first row.
                Tab.Anchor=Tab.Selected.Contains(Tab.FocusedPath) ? Tab.FocusedPath : Tab.Selected.FirstOrDefault();
                Tab.AnchorY=0;
                Apply();
                if(Tab.Anchor==null && List.VirtualListSize>0)List.EnsureVisible(0);
            }
            host.Dirty();
        }
        internal void ToggleHidden()
        {
            Remember();
            Tab.ClearRemovalPosition();
            Tab.ShowHidden = !Tab.ShowHidden;
            RenderTabs();
            // Remove hidden selections immediately, before another file command can run.
            Reload(false);
            FocusFiles();
            host.Dirty();
        }
        // Keep the working item in sight when a larger tile moves it below the viewport.
        // A selection scrolled away on purpose should never pull the viewport back.
        void ChangeView(bool pictures, int size, bool square)
        {
            Remember();
            var current = List.FocusedItem;
            int index = current == null ? -1 : current.Index;
            bool follow = loaded && index >= 0 && index < rows.Length && current.Selected &&
                List.ClientRectangle.IntersectsWith(List.GetItemRect(index));
            Tab.Pictures = pictures;
            Tab.ThumbnailSize = size;
            Tab.SquareThumbnails = square;
            Apply();
            if (follow && index < List.VirtualListSize && List.SelectedIndices.Contains(index) &&
                !List.ClientRectangle.Contains(List.GetItemRect(index)))
                List.EnsureVisible(index);
            host.Dirty();
        }
        public void SetView(bool pics)
        {
            ChangeView(pics, Tab.ThumbnailSize, Tab.SquareThumbnails);
        }
        public void PauseForRename(PathRename rename)
        {
            if (live && rename.AffectsListing(Tab.Path)) Stop();
        }
        Task renameListing;
        public async void FollowRename(PathRename rename)
        {
            string currentPath = Tab.Path;
            bool refresh = live && rename.AffectsListing(currentPath);
            if (refresh)
            {
                Remember();
                // If sorting sends the renamed item across the list, follow it by path.
                if (!rename.IsMove && host.Active == this && !rename.Includes(currentPath) &&
                    Tab.Selected.Length == 1 && rename.Includes(Tab.Selected[0]))
                {
                    Tab.Anchor = Tab.FocusedPath = Tab.Selected[0];
                    Tab.AnchorY = 0;
                }
            }
            foreach (var tab in State.Tabs) rename.Update(tab);
            foreach (var closed in recentlyClosed) rename.Update(closed.Value);
            // Renaming a parent can change multiple captions. Rewrap once and reveal the active row.
            if (strip.Controls.OfType<FolderButton>().Any(b => b.AccessibleName != ((FolderTab)b.Tag).Path))
                RenderTabs();
            if (refresh)
            {
                renameListing = ReloadAsync(false, false);
                await renameListing;
            }
        }
        public void SetThumbnailSize(int setting)
        {
            if (setting < 0 || setting > 2 || (Tab.Pictures && Tab.ThumbnailSize == setting)) return;
            ChangeView(true, setting, Tab.SquareThumbnails);
        }
        public void ToggleSquareThumbnails()
        {
            ChangeView(true, Tab.ThumbnailSize, !Tab.SquareThumbnails);
            FocusFiles();
        }
        int TileHeight(Size size)
        {
            return size.Height + List.Font.Height + LogicalToDeviceUnits(16);
        }
        Size GridSize(out int pitch, int count)
        {
            // Use the outer width so showing a scrollbar cannot trigger a resize loop.
            // Predict whether the full-width grid needs a gutter, then fit it once.
            int width = Math.Max(1, List.Width - 2);
            int gap = LogicalToDeviceUnits(14);
            int setting = Tab.ThumbnailSize;
            var basis = Pictures.TileSize(setting, Tab.SquareThumbnails);
            int target = setting == 0 ? LogicalToDeviceUnits(104) :
                         setting == 1 ? LogicalToDeviceUnits(160) : basis.Width + gap;
            int reserve = SystemInformation.VerticalScrollBarWidth;
            for (int pass = 0; ; pass++)
            {
                int columns = Math.Max(1, (width + target / 2) / target);
                if (setting == 1) columns = Math.Min(columns,
                    Math.Max(1, width / LogicalToDeviceUnits(columns == 3 ? 136 : 140)));
                pitch = Math.Max(1, width / columns);
                int w = Math.Max(1, Math.Min(256, pitch - gap));
                int h = Math.Max(1, (w * basis.Height + basis.Width / 2) / basis.Width);
                var size = new Size(w, h);
                if (pass != 0 || (long)((count + columns - 1) / columns) * TileHeight(size) <= List.Height)
                    return size;
                width = Math.Max(1, width - reserve);
            }
        }
        int resizeAnchor = -1, resizeOffset, resizeFocus = -1;
        // Win32 rewraps icons during WM_SIZE, even before the new spacing is set.
        // Take one snapshot at the start of the drag, while the old rows still exist.
        internal void BeforeGridResize()
        {
            if (resizeAnchor >= 0 || resizeFocus >= 0 || !live || !loaded || !List.IsHandleCreated ||
                applyingRows || rows.Length == 0 || List.VirtualListSize != rows.Length ||
                List.ClientSize.Height <= 0) return;
            // Only follow a selected item that the user could actually see before
            // shrinking the list. Never pull a deliberately scrolled-away row back.
            var focus = List.FocusedItem;
            resizeFocus = focus != null && focus.Selected && List.ClientRectangle.IntersectsWith(List.GetItemRect(focus.Index))
                          ? focus.Index : -1;
            resizeGrid.Stop();
            resizeGrid.Start();
            if (List.View != View.LargeIcon) return;
            int lo = 0, hi = rows.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (List.GetItemRect(mid).Bottom <= 0) lo = mid + 1;
                else hi = mid;
            }
            if (lo >= rows.Length) return;
            resizeAnchor = lo;
            resizeOffset = List.GetItemRect(lo).Top;
        }
        void ReflowPictures()
        {
            int anchor = resizeAnchor, top = resizeOffset, focus = resizeFocus;
            // A click or keyboard selection made while the resize timer was waiting
            // takes priority over the file that was focused before the drag.
            var current = List.FocusedItem;
            if (current != null && current.Index != focus && current.Selected &&
                List.ClientRectangle.IntersectsWith(List.GetItemRect(current.Index)))
                focus = current.Index;
            resizeAnchor = resizeFocus = -1;
            int pitch;
            var size = GridSize(out pitch, rows.Length);
            if (anchor < 0 && pitch == List.ThumbnailPitch && size == large.ImageSize) return;
            List.BeginUpdate();
            try
            {
                ConfigureTiles();
                SetListView(true);
            }
            finally { List.EndUpdate(); }
            if (anchor >= 0 && anchor < rows.Length)
            {
                List.EnsureVisible(anchor);
                int delta = List.GetItemRect(anchor).Top - Math.Max(top, 1 - TileHeight(size));
                if (delta != 0) SendMessage(List.Handle, 0x1014, IntPtr.Zero, (IntPtr)delta);
                if (focus >= 0 && focus < rows.Length && List.SelectedIndices.Contains(focus) &&
                    !List.ClientRectangle.Contains(List.GetItemRect(focus)))
                    List.EnsureVisible(focus);
            }
            List.Invalidate();
        }
        void ConfigureTiles()
        {
            if (!Tab.Pictures) return;
            int pitch;
            Size size = GridSize(out pitch, rows.Length);
            List.ThumbnailPitch = pitch;
            if (size == large.ImageSize) return;
            ReplaceTiles(size);
        }
        void ReplaceTiles(Size size)
        {
            var previous = large;
            large = Pictures.Icons(size.Width, size.Height);
            List.ImageBounds.Clear();
            slots.Clear();
            cached.Clear();
            freeSlots.Clear();
            failed.Clear();
            ResetPictureQueue();
            List.LargeImageList = large;
            previous.Dispose();
        }
        internal int SelectedImageCount()
        {
            if (!live || !loaded) return 0;
            int count = 0;
            foreach (int i in List.SelectedIndices)
                if (i >= 0 && i < rows.Length && rows[i].Image) count++;
            return count;
        }
        public bool PreviewSelection(bool selectedOnly = false)
        {
            var focused = List.FocusedItem;
            var selected = List.SelectedIndices.Cast<int>().Where(i => i >= 0 && i < rows.Length && rows[i].Image)
                               .OrderBy(i => i).ToArray();
            if (selected.Length < (selectedOnly ? 2 : 1)) return false;
            int first = focused != null && Array.IndexOf(selected, focused.Index) >= 0 ? focused.Index : selected[0];
            var files = selectedOnly ? selected.Select(i => rows[i].Path).ToArray()
                                     : rows.Where(r => r.Image).Select(r => r.Path).ToArray();
            host.ShowPreview(this, files, Array.IndexOf(files, rows[first].Path), selectedOnly);
            return true;
        }
        internal Entry[] SelectedImages(FolderTab origin)
        {
            if (!live || !loaded || Tab != origin) return new Entry[0];
            return List.SelectedIndices.Cast<int>().Where(i => i >= 0 && i < rows.Length && rows[i].Image)
                .Select(i => rows[i]).ToArray();
        }
        internal int PreviewRow(FolderTab origin, string path)
        {
            if (!live || !loaded || Tab != origin) return -1;
            return Array.FindIndex(rows, r => r.Image && String.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        }
        enum FilterAction { None, Select, Preview }
        FilterAction afterFilterLoad;
        public bool CancelDeferredPreview()
        {
            if (afterFilterLoad != FilterAction.Preview) return false;
            afterFilterLoad = FilterAction.Select;
            return true;
        }
        public void FocusFilterResults()
        {
            // Leave the caret in the input so a failed query can be corrected immediately.
            if (loaded && rows.Length == 0 && !String.IsNullOrEmpty(Tab.Filter)) return;
            List.Focus();
            if (String.IsNullOrEmpty(Tab.Filter)) return;
            if (loaded) SelectFilterResult();
            else afterFilterLoad = FilterAction.Select;
        }
        void SelectFilterResult()
        {
            if (rows.Length == 0) return;
            var focused = List.FocusedItem;
            int index = focused != null && focused.Selected ? focused.Index :
                List.SelectedIndices.Count > 0 ? List.SelectedIndices[0] : 0;
            List.Items[index].Selected = true;
            List.Items[index].Focused = true;
            List.EnsureVisible(index);
        }
        public void Filter(string value, string reveal = null)
        {
            afterFilterLoad = FilterAction.None;
            // A typo may briefly hide every row. Reuse the last visible selection
            // during editing only. Reload and tab changes still take a fresh snapshot.
            if (rows.Length != 0 || all.Length == 0) Remember();
            if (reveal != null)
            {
                Tab.Selected = new[] { reveal };
                Tab.Anchor = Tab.FocusedPath = reveal;
                Tab.AnchorY = 0;
            }
            if (reveal != null || String.IsNullOrEmpty(value) || value != Tab.Filter)
                Tab.PendingRenameReveal = null;
            Tab.ClearRemovalPosition();
            Tab.Filter = value;
            UpdateFilterCaption();
            Apply();
            host.Dirty();
        }
        // The native list supplies its incremental search buffer and starting row.
        // Match the actual name, never badges, columns or a previously displayed tab.
        internal static int PrefixIndex(Entry[] visible, string prefix, int start)
        {
            if (String.IsNullOrEmpty(prefix) || visible.Length == 0) return -1;
            if (start < 0 || start >= visible.Length) start = 0;
            int i = start;
            var compare = CultureInfo.CurrentCulture.CompareInfo;
            const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;
            do
            {
                if (compare.IsPrefix(visible[i].Name, prefix, options)) return i;
                if (++i == visible.Length) i = 0;
            } while (i != start);
            return -1;
        }
        public string[] Selection()
        {
            return List.SelectedIndices.Cast<int>()
                .Where(i => i >= 0 && i < rows.Length)
                .Select(i => rows[i].Path)
                .ToArray();
        }
        internal IEnumerable<Entry> SelectedFolders()
        {
            return List.SelectedIndices.Cast<int>()
                .Where(i => i >= 0 && i < rows.Length && rows[i].Folder)
                .Select(i => rows[i]);
        }

        internal bool SameFolderSelection(Entry[] expected)
        {
            if (!live || !loaded || applyingRows || ListingChanging || List.VirtualListSize != rows.Length) return false;
            int index = 0;
            foreach (var item in SelectedFolders())
            {
                if (index >= expected.Length || item.Path != expected[index].Path ||
                    item.Created != expected[index].Created) return false;
                index++;
            }
            return index == expected.Length;
        }
        // Closing the latest middle-clicked tab must not reverse the remaining batch.
        readonly List<FolderTab> backgroundTabs = new List<FolderTab>();
        internal void OpenInBackground(string path)
        {
            if(!Live || EditingName || EditingFolder || host.MovingTab!=null)return;
            var source=Tab;
            int slot=State.Index+1;
            // Do not split adjacent members of a group or hide the new tab inside a fold.
            if(!String.IsNullOrEmpty(source.GroupName))
                while(slot<State.Tabs.Count && State.Tabs[slot].GroupName==source.GroupName)slot++;
            if (backgroundTabs.Count != 0)
            {
                int tail = State.Tabs.IndexOf(backgroundTabs[backgroundTabs.Count - 1]);
                if (tail >= slot) slot = tail + 1;
            }
            var tab=source.NewWithView(path);
            tab.Opener=new WeakReference<FolderTab>(source);
            InsertOpenTab(slot,tab);
            backgroundTabs.Add(tab);
            RenderTabs();
            host.Dirty();
            host.TabHint("背面のタブで開きました　"+tab.Title,"背面のタブで開きました");
        }
        internal void OpenFolders(string[] paths)
        {
            if (paths.Length == 0) return;
            Remember();
            var source = Tab;
            var opener = new WeakReference<FolderTab>(source);
            var tabs = paths.Select(path => {
                var tab = source.NewWithView(path);
                tab.Opener = opener;
                return tab;
            }).ToList();
            AdjustClosedSlots(State.Index + 1, tabs.Count);
            State.Tabs.InsertRange(State.Index + 1, tabs);
            State.Index++;
            Switched();
        }
        public void OpenSelection()
        {
            var focused = List.FocusedItem;
            if (focused != null && focused.Selected && focused.Index >= 0 && focused.Index < rows.Length)
            {
                Open(rows[focused.Index].Path);
                return;
            }
            var selected = Selection();
            if (selected.Length > 0)
                Open(selected[0]);
        }
        public void Open(string path)
        {
            var r = rows.FirstOrDefault(x => x.Path == path);
            if (r != null && r.Folder)
            {
                Navigate(path);
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception e)
            {
                host.Error(e);
            }
        }
        internal Point KeyboardMenuPoint()
        {
            var selected = List.SelectedIndices;
            if (selected.Count > 0)
            {
                var focus = List.FocusedItem;
                int index = focus != null && focus.Selected ? focus.Index : selected[0];
                if (index >= 0 && index < List.VirtualListSize)
                {
                    List.EnsureVisible(index);
                    var box = Rectangle.Intersect(List.ClientRectangle, List.GetItemRect(index));
                    if (box.Width > 0 && box.Height > 0)
                        return List.PointToScreen(new Point(box.Left + Math.Min(box.Width / 2, LogicalToDeviceUnits(16)), box.Bottom));
                }
            }
            return List.PointToScreen(new Point(LogicalToDeviceUnits(25), LogicalToDeviceUnits(40)));
        }

        public void ContextAt(Point point, bool windowsMenu = false)
        {
            if (List.SelectedIndices.Count == 0)
            {
                host.BackgroundMenu(this, point);
                return;
            }
            if (windowsMenu)
                host.Shell(this, Selection(), point);
            else host.SelectionMenu(this, point);
        }
        void RememberTop(int index, int offset)
        {
            var t = Tab;
            t.Anchor = t.SavedTop = rows[index].Path;
            t.AnchorY = offset;
            t.TopIndex = index;
            t.TopFilter = t.Filter;
            t.NextRow = index + 1 < rows.Length ? rows[index + 1].Path : null;
            t.PreviousRow = index > 0 ? rows[index - 1].Path : null;
        }

        public void Remember()
        {
            if (!loaded)
                return;
            Tab.Selected = Selection();
            int mark = List.IsHandleCreated ? (int)SendMessage(List.Handle, GetSelectionMark, IntPtr.Zero, IntPtr.Zero) : -1;
            Tab.RangeOrigin = mark >= 0 && mark < rows.Length ? rows[mark].Path : null;
            var focused = List.FocusedItem;
            Tab.FocusedPath = focused != null && focused.Index >= 0 && focused.Index < rows.Length
                ? rows[focused.Index].Path : null;
            if (rows.Length == 0)
                return;
            if (List.View == View.Details && List.TopItem != null)
            {
                RememberTop(List.TopItem.Index, 0);
            }
            else
            {
                Size tile = large.ImageSize;
                int probeX = Math.Min(tile.Width / 2, Math.Max(0, List.ClientSize.Width - 1));
                for (int y = 2; y < Math.Min(tile.Height + Font.Height * 3 + 16, List.Height); y += 8)
                {
                    var it = List.GetItemAt(probeX, y);
                    if (it != null)
                    {
                        RememberTop(it.Index, List.GetItemRect(it.Index).Top);
                        break;
                    }
                }
            }
        }
        public void SetLive(bool value)
        {
            if (value == live)
                return;
            if (!value)
                Remember();
            live = value;
            ScheduleTileRelease();
            if (value)
                Reload(false);
            else
            {
                Stop();
                ClearRows();
                host.UpdateLetterWatch();
            }
        }

        bool disconnected;
        internal void DriveChanged(bool present)
        {
            if (!live || IsDisposed || Disposing) return;
            if (present)
            {
                if (disconnected) Reload(false);
                return;
            }
            if (disconnected) return;
            Remember();
            PauseDrive();
        }

        internal void PauseShare()
        {
            if (IsDisposed || Disposing) return;
            Remember();
            PauseDrive(true);
        }

        void PauseDrive(bool network = false)
        {
            disconnected = true;
            Stop(disconnect: true);
            listingVolume = null;
            forcePaths = null;
            ClearRows();
            InvalidateThumbnails(null);
            SetStatus(network ? "ネットワーク未接続　復旧後に F5 で再読み込み" :
                Tab.Path.Substring(0, 2) + " は未接続です。再接続すると自動更新します。", true);
        }

        HashSet<string> Stop(bool keepWatch = false, bool disconnect = false)
        {
            HashSet<string> changes = null;
            resizeGrid.Stop();
            resizeAnchor = resizeFocus = -1;
            if (coverRead != null) coverRead.Cancel();
            afterFilterLoad = FilterAction.None;
            version++;
            if (cancel != null)
            {
                cancel.Cancel();
                cancel = null;
            }
            if (!disconnect && watcher != null && watcher.Pending)
            {
                bool restart;
                var changed = watcher.Drain(out restart);
                changes = changed;
                host.Cache.Changed(watcher.Path, changed, listingVolume);
                InvalidateThumbnails(changed);
                if (restart) keepWatch = false;
            }
            if (!keepWatch && watcher != null)
            {
                var retired = watcher;
                watcher = null;
                if (disconnect || retired.Failed) Task.Run(() => retired.Dispose());
                else retired.Dispose();
            }
            change.Stop();
            refreshAgain = false;
            return changes;
        }
        void ClearRows()
        {
            totalTimer.Stop();
            backgroundTabs.Clear();
            CloseFolderBar();
            CancelNameClick();
            CloseNameBox(EditingName);
            host.EndFileDrop(this);
            loaded = false;
            emptyMessage.Visible = false;
            noMatches.Visible = false;
            host.PreviewSelectionChanged(this);
            List.VirtualListSize = 0;
            suggestedFolderName = FolderStem;
            hiddenItems = 0;
            all = rows = new Entry[0];
            ResetQueue();
        }
        void ResetQueue()
        {
            ResetIconRequests();
            ResetPictureQueue();
        }
        void ResetPictureQueue()
        {
            if (coverRead != null) coverRead.Cancel();
            pending.Clear();
            queued.Clear();
            pictureDirection = 0;
        }
        public async void Reload(bool remember, bool background = false, bool retryShare = false)
        {
            await ReloadAsync(remember, background, retryShare);
        }
        internal async Task ReloadAsync(bool remember, bool background, bool retryShare = false)
        {
            // The control is reused across tabs. Carry partial wheel input only
            // through refreshes of the same listing.
            if (!remember) List.ResetZoomInput();
            if (!live) return;
            UpdateFilterCaption();
            host.UpdateLetterWatch();
            if (host.DriveMissing(this))
            {
                if (remember) Remember();
                PauseDrive();
                return;
            }
            if (!retryShare && host.ShareOffline(Tab.Path))
            {
                if (remember) Remember();
                PauseDrive(true);
                return;
            }
            disconnected = false;
            string path = Tab.Path;
            if (host.ListingRenamePending(path))
            {
                if (remember) Remember();
                Stop();
                if (!remember || !loaded) ClearRows();
                SetStatus(host.MovePending(path) ? "移動中…" : "名前変更中…");
                return;
            }
            long started = background || !host.IsTransferring ? 0 : host.Activity.StartListing(Stopwatch.GetTimestamp());
            try { await host.TrackRead(path, ReadDirectory(remember, background)); }
            finally
            {
                if (started != 0) host.Activity.Listed(started, Stopwatch.GetTimestamp());
            }
        }
        const string FolderStem = "新しいフォルダー";
        string suggestedFolderName = FolderStem;
        internal string SuggestedFolderName { get { return suggestedFolderName; } }
        static string SuggestFolderName(HashSet<string> names)
        {
            if (!names.Contains(FolderStem)) return FolderStem;
            for (int i = 2; ; i++)
            {
                string candidate = FolderStem + " (" + i + ")";
                if (!names.Contains(candidate)) return candidate;
            }
        }

        internal void RevealCreatedFolder(string path, bool keepSelection)
        {
            // Replace the old list before accepting another command (notably F2).
            // Anchor by path because sorting and a watcher notification can both move the row.
            Tab.PendingRenameReveal = null;
            if (keepSelection) Remember();
            else
            {
                Tab.Selected = new[] { path };
                Tab.FocusedPath = path;
            }
            Tab.Anchor = path;
            Tab.AnchorY = 0;
            if (!String.IsNullOrEmpty(Tab.Filter) && !SearchTerms.NameFilter(Tab.Filter)(Path.GetFileName(path)))
            {
                Tab.Filter = "";
                host.Dirty();
            }
            Reload(false);
            FocusFiles();
        }

        string listingVolume;
        int lastScroll = unchecked(Environment.TickCount - 500);
        public void RefreshFolder(bool force = false)
        {
            // Do not queue more explicit reconnect attempts while this one is blocked.
            if (cancel != null && host.ShareOffline(Tab.Path)) return;
            if (force && Tab.Pictures && List.IsHandleCreated)
            {
                // Tag just the current viewport. Never queue the entire directory.
                forcePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // Native icon view is arranged in rows, including a possible partial top row.
                int lo = 0, hi = Math.Min(rows.Length,List.VirtualListSize);
                while (lo < hi)
                {
                    int middle = lo + (hi - lo) / 2;
                    if (List.GetItemRect(middle).Bottom <= 0) lo = middle + 1;
                    else hi = middle;
                }
                for (int i = lo; i < rows.Length && i < List.VirtualListSize; i++)
                {
                    var rect = List.GetItemRect(i);
                    if (rect.Top >= List.ClientSize.Height) break;
                    if (List.ClientRectangle.IntersectsWith(rect)) forcePaths.Add(rows[i].Path);
                }
            }
            if (this == host.Active && !host.ShareOffline(Tab.Path)) host.UpdateCapacity();
            Stop();
            ClearDetailIcons(false);
            InvalidateThumbnails(null);
            Reload(true, retryShare: true);
        }
        HashSet<string> forcePaths;
        void InvalidateThumbnails(HashSet<string> paths, bool coversOnly = false)
        {
            // Keys contain a path followed by metadata, separated by an invalid filename character.
            Predicate<string> changed = key => (!coversOnly || key.EndsWith("|D", StringComparison.Ordinal)) &&
                (paths == null || paths.Contains(key.Substring(0, key.IndexOf('|'))));
            failed.RemoveWhere(changed);
            int count = cached.Count;
            for (int i = 0; i < count; i++)
            {
                string key = cached.Dequeue();
                if (changed(key))
                {
                    freeSlots.Push(slots[key]);
                    slots.Remove(key);
                }
                else cached.Enqueue(key);
            }
        }
        async Task ReadDirectory(bool remember, bool background)
        {
            if (!live)
                return;
            if (remember)
                Remember();
            // Rescan once after a watcher failure. Recreating it in the error
            // callback can loop forever, even on a healthy WebDAV share.
            bool failedWatch = background && watcher != null && watcher.Failed;
            var changes = Stop(remember && watcher != null && watcher.Path == Tab.Path);
            if (!remember) changes = null;
            if (watcher == null) listingVolume = null;
            // Overwriting a child image need not update the directory timestamp.
            // Recheck covers (including misses) when returning after a watch gap.
            if (watcher == null) InvalidateThumbnails(null, true);
            var my = ++version;
            cancel = new CancellationTokenSource();
            var source = cancel;
            var token = source.Token;
            string path = Tab.Path;
            bool showHidden = Tab.ShowHidden;
            bool preserve = remember && loaded;
            if (!preserve)
                ClearRows();
            // A watcher refresh keeps the old rows on screen. Keep their summary
            // until the new snapshot is ready, including during continuous writes.
            if (!background || !preserve) SetStatus("読み込み中…");
            if (!Tab.Pictures) SetListView(false);
            FitDetailColumns();
            // Open the watch before scanning, without a round trip to the UI
            // between those two disk operations. Pending changes are replayed
            // when the new watch is adopted on the UI thread.
            bool openWatch = watcher == null && !failedWatch;
            FolderWatch opened = null;
            string filter = Tab.Filter;
            int column = Tab.SortColumn;
            bool descending = Tab.Descending;
            Entry[] ordered = null;
            try
            {
                string currentVolume = null;
                int hidden = 0;
                string suggestion = FolderStem;
                var readers = ReadersFor(path);
                var data = await Task.Run(async delegate {
                    if (openWatch) opened = FolderWatch.TryOpen(path, Notify);
                    await readers.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        var entries = new List<Entry>();
                        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        token.ThrowIfCancellationRequested();
                        currentVolume = ThumbnailCache.Volume(path);
                        token.ThrowIfCancellationRequested();
                        var changedCovers = new List<string>();
                        foreach (var f in new DirectoryInfo(path).EnumerateFileSystemInfos())
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                if (f.Name.StartsWith(".te-",StringComparison.OrdinalIgnoreCase) && Actions.Staging(f.FullName)) continue;
                                // Hidden and system entries also occupy names. Keep only potential
                                // collisions during this scan, never a second directory listing.
                                if (f.Name.StartsWith(FolderStem, StringComparison.Ordinal)) usedNames.Add(f.Name);
                                if ((f.Attributes & FileAttributes.System) == 0)
                                {
                                    if (!showHidden && (f.Attributes & FileAttributes.Hidden) != 0)
                                    {
                                        hidden++;
                                        continue;
                                    }
                                    var entry = Entry.From(f, currentVolume);
                                    // A directory can be replaced while retaining its old timestamp.
                                    // Only recheck notified covers, and only read pixels on demand.
                                    if (entry.Cover && changes != null && changes.Contains(entry.Path))
                                    {
                                        entry.ForcePicture = true;
                                        changedCovers.Add(entry.Path);
                                    }
                                    entries.Add(entry);
                                }
                            }
                            catch (FileNotFoundException)
                            {
                            }
                            catch (DirectoryNotFoundException)
                            {
                            }
                            catch (UnauthorizedAccessException)
                            {
                            }
                        }
                        suggestion = SuggestFolderName(usedNames);
                        if (changedCovers.Count > 0)
                            host.Cache.CoversChanged(path, changedCovers, currentVolume);
                        var items = entries.ToArray();
                        token.ThrowIfCancellationRequested();
                        ordered = OrderedRows(items, filter, column, descending);
                        return items;
                    }
                    finally
                    {
                        readers.Release();
                    }
                }, token);
                if (my != version || IsDisposed)
                    return;
                if (opened != null)
                {
                    watcher = opened;
                    opened = null;
                    if (watcher.Pending) change.Start();
                }
                if (preserve)
                    Remember();
                // An unrelated write must not blank and re-read the focused image's
                // dimensions. A direct notification invalidates even identical metadata.
                var focused = background && preserve && changes != null ? FocusedImage() : null;
                if (focused != null && focused.Pixels.HasValue && !focused.Pixels.Value.IsEmpty &&
                    !changes.Contains(focused.Path) && listingVolume == currentVolume)
                {
                    var same = data.FirstOrDefault(row => row.Key == focused.Key && row.Modified == focused.Modified);
                    if (same != null) same.Pixels = focused.Pixels;
                }
                host.ShareRestored(path, this);
                suggestedFolderName = suggestion;
                hiddenItems = hidden;
                all = data;
                // Even an empty folder needs an identity for incoming file notifications.
                listingVolume = currentVolume;
                if (forcePaths != null)
                {
                    foreach (var row in data) row.ForcePicture |= forcePaths.Contains(row.Path);
                    forcePaths = null;
                }
                loaded = true;
                // Sorting or filtering can change while this scan is in flight.
                bool sameView = Tab.Filter == filter && Tab.SortColumn == column && Tab.Descending == descending;
                Apply(background && preserve, sameView ? ordered : null, preserve && sameView);
                var requested = afterFilterLoad;
                afterFilterLoad = FilterAction.None;
                if (requested != FilterAction.None && List.Focused)
                {
                    SelectFilterResult();
                    if (requested == FilterAction.Preview) PreviewSelection();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                if (my == version && !IsDisposed)
                {
                    afterFilterLoad = FilterAction.None;
                    if (MainWindow.NetworkLoss(e))
                    {
                        host.ShareLost(path);
                        return;
                    }
                    ClearRows();
                    SetStatus("開けません　" + e.Message, true);
                    // If the parent is also missing no watcher can announce recovery.
                    PlaceNoMatches();
                    noMatches.Visible = true;
                }
            }
            finally
            {
                if (opened != null)
                {
                    if (my == version && !IsDisposed && !token.IsCancellationRequested)
                    {
                        // Keep the parent watch even if the directory disappeared.
                        watcher = opened;
                        if (watcher.Pending) change.Start();
                    }
                    else opened.Dispose();
                }
                if (cancel == source)
                {
                    cancel = null;
                    if (refreshAgain && live && !IsDisposed)
                    {
                        refreshAgain = false;
                        change.Start();
                    }
                }
                source.Dispose();
            }
        }
        void Notify(FolderWatch w)
        {
            try
            {
                BeginInvoke((Action)delegate {
                    if (w == watcher && w.Pending && !IsDisposed && !change.Enabled)
                        change.Start();
                });
            }
            catch (InvalidOperationException)
            {
            }
        }
        bool applyingRows;
        static Entry[] OrderedRows(Entry[] items, string filter, int column, bool descending)
        {
            var matches = String.IsNullOrEmpty(filter) ? null : SearchTerms.NameFilter(filter);
            var q = items.Where(r => matches == null || matches(r.Name)).OrderByDescending(r => r.Folder);
            Func<Entry, IComparable> key = r =>
            {
                switch (column)
                {
                case 1:
                    return r.Date;
                case 2:
                    return r.Kind;
                case 3:
                    return r.Size;
                default:
                    return r.Name;
                }
            };
            if (column == 0)
                return (descending ? q.ThenByDescending(r => r.Name, FileNames)
                                     : q.ThenBy(r => r.Name, FileNames)).ToArray();
            return (descending ? q.ThenByDescending(key) : q.ThenBy(key))
                       .ThenBy(r => r.Name, FileNames).ToArray();
        }

        // Preserve the native viewport and Shift range when a write only changes
        // metadata or rows after the user's position. A changed grid needs reflow.
        bool CanRefreshInPlace(Entry[] next, int mark)
        {
            if (rows.Length == 0 || rows.Length != List.VirtualListSize ||
                List.View != (Tab.Pictures ? View.LargeIcon : View.Details)) return false;
            if (Tab.Pictures)
            {
                int pitch;
                if (GridSize(out pitch, next.Length) != large.ImageSize || pitch != List.ThumbnailPitch)
                    return false;
            }
            int limit = Math.Min(rows.Length, next.Length);
            int first = 0;
            while (first < limit && rows[first].Path == next[first].Path && rows[first].Folder == next[first].Folder)
                first++;
            if (first == 0 || mark >= first) return false;
            var focus = List.FocusedItem;
            if (focus != null && focus.Index >= first) return false;
            foreach (int i in List.SelectedIndices)
                if (i >= first) return false;
            // Keep the usual path-based restoration for insertions above the viewport.
            return first == rows.Length || List.GetItemRect(first).Top >= 0;
        }

        // Wait for an explicit arrow press: another Delete must never silently
        // recycle the neighbour. Store paths so later writes cannot shift the target.
        bool ResumeAfterRemoval(bool forward)
        {
            string target = forward ? Tab.NextAfterRemoval : Tab.PreviousAfterRemoval;
            string alternate = forward ? Tab.PreviousAfterRemoval : Tab.NextAfterRemoval;
            Tab.ClearRemovalPosition();
            if (!loaded || applyingRows || (target == null && alternate == null) ||
                List.SelectedIndices.Count != 0 || List.VirtualListSize != rows.Length) return false;
            int index = Array.FindIndex(rows, r => String.Equals(r.Path, target, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                index = Array.FindIndex(rows, r => String.Equals(r.Path, alternate, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return false;
            List.Items[index].Selected = true;
            List.Items[index].Focused = true;
            SendMessage(List.Handle, SetSelectionMark, IntPtr.Zero, (IntPtr)index);
            List.EnsureVisible(index);
            return true;
        }

        const int GetSelectionMark = 0x1042, SetSelectionMark = 0x1043;
        void Apply(bool background = false, Entry[] ordered = null, bool trackRemoval = false)
        {
            List.EndRows(false);
            resizeAnchor = resizeFocus = -1;
            host.EndFileDrop(this);
            ResetQueue();
            var t = Tab;
            if (t.Selected.Length != 0) t.ClearRemovalPosition();
            int mark = background && List.IsHandleCreated ?
                (int)SendMessage(List.Handle, GetSelectionMark, IntPtr.Zero, IntPtr.Zero) : -1;
            // Ctrl+arrows can move the focus away from a single selected anchor.
            bool keepOrigin = t.Selected.Length > 1 || (t.Selected.Length == 1 && t.Selected[0] == t.RangeOrigin);
            string origin = mark >= 0 && mark < rows.Length ? rows[mark].Path : keepOrigin ? t.RangeOrigin : null;
            var next = ordered ?? OrderedRows(all, t.Filter, t.SortColumn, t.Descending);
            if (background && CanRefreshInPlace(next, mark))
            {
                applyingRows = true;
                try
                {
                    rows = next;
                    if (List.VirtualListSize != rows.Length) List.VirtualListSize = rows.Length;
                    FitDetailColumns();
                }
                finally { applyingRows = false; }
                UpdateStatus();
                List.Invalidate();
                return;
            }
            var old = rows;
            // F5 can observe a deletion before the watcher. Use the old row
            // only for a rescan of the same view, never for a new filter.
            int removed = trackRemoval && List.SelectedIndices.Count > 0 ? List.SelectedIndices[0] : -1;
            int anchor = -1, restoredMark = -1;
            review = null;
            applyingRows = true;
            List.BeginUpdate();
            try
            {
                List.SelectedIndices.Clear();
                List.VirtualListSize = 0;
                rows = next;
                ConfigureTiles();
                SetListView(t.Pictures);
                FitDetailColumns();
                string[] columns = {"名前", "更新日時", "種類", "サイズ"};
                for (int column = 0; column < columns.Length; column++)
                {
                    string title = columns[column] + (column == t.SortColumn ? (t.Descending ? " ▼" : " ▲") : "");
                    if (List.Columns[column].Text != title) List.Columns[column].Text = title;
                }
                List.VirtualListSize = rows.Length;
                var selected = new HashSet<string>(t.Selected, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < rows.Length; i++)
                {
                    if (selected.Contains(rows[i].Path))
                        List.SelectedIndices.Add(i);
                    if (String.Equals(rows[i].Path, t.FocusedPath, StringComparison.OrdinalIgnoreCase))
                        List.Items[i].Focused = true;
                    if (String.Equals(rows[i].Path, t.Anchor, StringComparison.OrdinalIgnoreCase))
                        anchor = i;
                    if (origin != null && String.Equals(rows[i].Path, origin, StringComparison.OrdinalIgnoreCase))
                        restoredMark = i;
                }
                // Only recover a missing viewport on a rescan of the same view.
                // Navigation targets, filter changes and selection are independent.
                if (anchor < 0 && ordered != null && rows.Length != 0 && t.Anchor != null &&
                    t.Anchor == t.SavedTop && t.Filter == t.TopFilter)
                {
                    anchor = Array.FindIndex(rows, row => String.Equals(row.Path, t.NextRow, StringComparison.OrdinalIgnoreCase));
                    if (anchor < 0)
                        anchor = Array.FindIndex(rows, row => String.Equals(row.Path, t.PreviousRow, StringComparison.OrdinalIgnoreCase));
                    if (anchor < 0) anchor = Math.Min(t.TopIndex, rows.Length - 1);
                }
                if (origin != null)
                    SendMessage(List.Handle, SetSelectionMark, IntPtr.Zero, (IntPtr)restoredMark);
                if (rows.Length == 0)
                    Tab.ClearRemovalPosition();
                else if (removed >= 0 && List.SelectedIndices.Count == 0)
                {
                    // Walk the old visible order, including filtering and descending sorts.
                    int following = removed + 1;
                    while (following < old.Length && selected.Contains(old[following].Path)) following++;
                    Tab.NextAfterRemoval = following < old.Length ? old[following].Path : null;
                    Tab.PreviousAfterRemoval = removed > 0 ? old[removed - 1].Path : null;
                    if (anchor < 0) anchor = Math.Min(removed, rows.Length - 1);
                }
            }
            finally
            {
                List.EndUpdate();
                applyingRows = false;
                FitDetailColumns();
            }
            // Changing views can defer native icon layout until WM_SETREDRAW is restored.
            if (anchor >= 0)
            {
                if (List.View == View.Details)
                    List.TopItem = List.Items[anchor];
                else
                {
                    List.EnsureVisible(anchor);
                    int offset = t.AnchorY <= -TileHeight(large.ImageSize) ? 0 : t.AnchorY;
                    int delta = List.GetItemRect(anchor).Top - offset;
                    if (delta != 0)
                        SendMessage(List.Handle, 0x1014, IntPtr.Zero, (IntPtr)delta);
                }
            }
            PositionNameBox();
            UpdateStatus();
            List.Invalidate();
        }
        void PlaceEmptyMessage()
        {
            int top = List.View == View.Details ? Font.Height + LogicalToDeviceUnits(10) : 0;
            int room = Math.Max(0, List.ClientSize.Height - top);
            int height = Math.Min(room, Font.Height + LogicalToDeviceUnits(10));
            emptyMessage.BackColor = List.BackColor;
            emptyMessage.ForeColor = ExplorerColors.SecondaryInk;
            emptyMessage.SetBounds(0, top + (room - height) / 2, List.ClientSize.Width, height);
        }
        void PlaceNoMatches()
        {
            int top = List.View == View.Details ? Font.Height + LogicalToDeviceUnits(10) : 0;
            int room = Math.Max(0, List.ClientSize.Height - top);
            int height = Math.Min(room, Font.Height * 2 + LogicalToDeviceUnits(12));
            int width = Math.Min(List.ClientSize.Width, LogicalToDeviceUnits(280));
            noMatches.BackColor = List.BackColor;
            noMatches.ForeColor = ExplorerColors.SecondaryInk;
            noMatches.LinkColor = ExplorerColors.Accent;
            noMatches.Links.Clear();
            noMatches.SetBounds((List.ClientSize.Width - width) / 2, top + (room - height) / 2, width, height);
            if (!loaded)
            {
                noMatches.AccessibleName = "フォルダーを再読み込み";
                noMatches.Text = "再読み込み（F5）";
                noMatches.Links.Add(0, noMatches.Text.Length, "retry");
                return;
            }
            bool hiddenOnly = all.Length == 0 && hiddenItems > 0;
            string reason = hiddenOnly ? String.Format("隠し項目が {0:N0} 件あります", hiddenItems) :
                all.Length == 0 ? emptyMessage.Text : "一致する項目がありません";
            string hint = height >= Font.Height * 2 + 3 && width >= LogicalToDeviceUnits(206)
                ? reason + "\n" : "";
            const string reset = "絞り込みを解除", show = "隠し項目を表示";
            string actions = hiddenOnly ? show : reset;
            bool both = hiddenOnly && !String.IsNullOrEmpty(Tab.Filter) &&
                TextRenderer.MeasureText(show + "　" + reset, Font).Width + LogicalToDeviceUnits(8) <= width;
            if (both) actions += "　" + reset;
            noMatches.AccessibleName = reason + "　" + actions;
            noMatches.Text = hint + actions;
            noMatches.Links.Add(hint.Length, hiddenOnly ? show.Length : reset.Length, hiddenOnly ? "hidden" : "reset");
            if (both) noMatches.Links.Add(hint.Length + show.Length + 1, reset.Length, "reset");
        }
        void UpdateFilterCaption()
        {
            var current = strip.Controls.OfType<FolderButton>().FirstOrDefault(b => b.Tag == Tab);
            if (current == null || current.FilterText == (Tab.Filter ?? "")) return;
            SetTabCaption(current, Tab);
            FitStrip();
            RevealTab();
        }
        internal string SelectionNames { get; private set; }
        void SetStatus(string text, bool showInPane = false, string selectionNames = null)
        {
            SelectionNames = selectionNames;
            Status.Text = text;
            Status.Visible = showInPane;
            if (host.Active == this) host.RefreshSummary();
        }
        internal static string DisplaySize(long bytes)
        {
            if (bytes < 1024) return bytes.ToString("N0") + " B";
            if (bytes < 1048576) return (bytes / 1024.0).ToString("0.#") + " KB";
            if (bytes < 1073741824) return (bytes / 1048576.0).ToString("0.#") + " MB";
            return (bytes / 1073741824.0).ToString("0.##") + " GB";
        }
        string review;
        void EndReview()
        {
            if (review == null) return;
            review = null;
            UpdateStatus();
        }
        internal void WalkSelection(int step)
        {
            FocusFiles();
            if (!loaded || applyingRows || rows.Length != List.VirtualListSize) return;
            int count = List.SelectedIndices.Count;
            if (count == 0)
            {
                if (rows.Length > 0)
                {
                    review = "一覧で項目を選んでから F7 を押してください";
                    UpdateStatus();
                }
                return;
            }
            var focus = List.FocusedItem;
            int current = focus == null ? -1 : focus.Index;
            // Enumerate once. Indexing the virtual selection repeatedly can be quadratic.
            int index = -1, position = 0, seen = 0;
            foreach (int i in List.SelectedIndices)
            {
                seen++;
                if (step > 0)
                {
                    // The first row is the wrap target when no later selection exists.
                    if (seen == 1) { index = i; position = seen; }
                    if (i <= current) continue;
                    index = i;
                    position = seen;
                    break;
                }
                // Keep the last match before focus, or the very last row when wrapping.
                if (i >= current && index >= 0 && index < current) break;
                index = i;
                position = seen;
            }
            if (index < 0 || index >= rows.Length) return;
            List.Items[index].Focused = true;
            List.EnsureVisible(index);
            review = String.Format("選択 {0:N0} / {1:N0}　{2}", position, count, rows[index].Name);
            UpdateStatus();
            List.Invalidate();
        }
        internal void InvertSelection()
        {
            if(!loaded || applyingRows || rows.Length==0 || rows.Length!=List.VirtualListSize)return;
            applyingRows=true;
            List.BeginUpdate();
            try{List.InvertRows();}
            finally{List.EndUpdate();applyingRows=false;}
            UpdateStatus();
            List.Invalidate();
        }
        // Combine rapid selection notifications. Read only the displayed snapshot,
        // yielding to the message loop between batches. No folder enumeration.
        readonly System.Windows.Forms.Timer totalTimer = new System.Windows.Forms.Timer();
        int totalSelected, totalDone, totalIndex, totalFiles;
        long totalBytes;
        static string TotalLabel(int files, int selected, long bytes)
        {
            return files == 0 ? "" : (files == selected ? "　" : "　ファイルのみ ") + DisplaySize(bytes);
        }
        void ContinueTotal()
        {
            totalTimer.Stop();
            if (!loaded || applyingRows || !List.IsHandleCreated || List.VirtualListSize != rows.Length ||
                List.SelectedIndices.Count != totalSelected) return;
            bool allRows = totalSelected == rows.Length;
            int end = Math.Min(totalSelected, totalDone + (allRows ? 16384 : 1024));
            while (totalDone < end)
            {
                totalIndex = allRows ? totalDone : List.NextSelected(totalIndex);
                if (totalIndex < 0 || totalIndex >= rows.Length) return;
                var item = rows[totalIndex];
                if (!item.Folder) { totalBytes += item.Size; totalFiles++; }
                totalDone++;
            }
            if (totalDone == totalSelected)
                UpdateStatus(TotalLabel(totalFiles, totalSelected, totalBytes));
            else
            {
                totalTimer.Interval = 16;
                totalTimer.Start();
            }
        }
        void UpdateStatus(string completedTotal = null)
        {
            if (applyingRows || IsDisposed || Disposing) return;
            totalTimer.Stop();
            if (completedTotal == null) host.PreviewSelectionChanged(this);
            if (!loaded) return;
            string count = String.IsNullOrEmpty(Tab.Filter)
                ? String.Format("{0:N0} 項目", rows.Length)
                : String.Format("{0:N0} / {1:N0} 項目", rows.Length, all.Length);
            int selected = List.SelectedIndices.Count;
            if (selected > 0)
            {
                Tab.PendingRenameReveal = null;
                Tab.ClearRemovalPosition();
                count += String.Format("　{0:N0} 件選択", selected);
            }
            if (completedTotal != null) count += completedTotal;
            else if (selected > 500 && review == null && List.VirtualListSize == rows.Length)
            {
                totalSelected = selected;
                totalIndex = -1;
                totalFiles = totalDone = 0;
                totalBytes = 0;
                totalTimer.Interval = 120;
                totalTimer.Start();
            }
            else if (selected > 0 && selected <= 500 && List.VirtualListSize == rows.Length)
            {
                long bytes = 0;
                int files = 0;
                foreach (int index in List.SelectedIndices)
                {
                    if (rows[index].Folder) continue;
                    bytes += rows[index].Size;
                    files++;
                }
                count += TotalLabel(files, selected, bytes);
            }
            string selectionNames = null;
            if (review == null && Tab.Pictures && selected >= 2 && List.VirtualListSize == rows.Length)
            {
                var names = new List<string>(3);
                for (int i = 0; i < Math.Min(3, selected); i++)
                    names.Add(rows[List.SelectedIndices[i]].Name);
                selectionNames = String.Join("\n", names) + (selected > 3 ? "\nほか" + (selected - 3) + "件" : "");
            }
            if (review != null) count = review;
            bool hiddenOnly = all.Length == 0 && hiddenItems > 0;
            bool noMatch = rows.Length == 0 && (hiddenOnly || !String.IsNullOrEmpty(Tab.Filter));
            if (noMatch) PlaceNoMatches();
            noMatches.Visible = noMatch;
            bool empty = !noMatch && rows.Length == 0;
            if (empty) PlaceEmptyMessage();
            emptyMessage.Visible = empty;
            if (all.Length == 0)
            {
                count = hiddenOnly ? String.Format("隠し項目 {0:N0} 件", hiddenItems) : emptyMessage.Text;
                if (!String.IsNullOrEmpty(Tab.Filter)) count += "　絞り込み中　Esc で解除";
            }
            else if (rows.Length == 0)
                count += "　該当なし　Esc で絞り込み解除";
            SetStatus(Tab.ShowHidden ? "隠し項目を表示中　" + count : count, false, selectionNames);
        }
        void StoreTile(string key, Bitmap b, Size visibleSize)
        {
            Size dimensions = b.Size;
            int slot;
            // A large viewport can exceed the normal budget. Keep its visible rows
            // plus one partial row so repainting does not evict a tile still on screen.
            int capacity = Pictures.ThumbnailCapacity(dimensions, List.ClientSize,
                                                       List.ThumbnailPitch, TileHeight(dimensions));
            if (freeSlots.Count > 0)
            {
                slot = freeSlots.Pop();
                large.Images[slot] = b;
            }
            else if (cached.Count < capacity)
            {
                slot = large.Images.Count;
                large.Images.Add(b);
            }
            else
            {
                string old = cached.Dequeue();
                slot = slots[old];
                slots.Remove(old);
                large.Images[slot] = b;
            }
            List.ImageBounds[slot] = visibleSize;
            slots[key] = slot;
            cached.Enqueue(key);
        }
        public bool HasPendingPictures { get { return live && Tab.Pictures && pending.Count != 0; } }
        internal string ReadingPicture { get; private set; }
        public async Task<bool> Picture()
        {
            if (!live || !Tab.Pictures || !List.IsHandleCreated || unchecked((uint)(Environment.TickCount - lastScroll)) < 180)
                return false;
            // GetItemRect can synchronously request this same virtual item again.
            // Keep it marked queued through the bounds check and bound work per tick.
            if (pictureDirection != 0)
            {
                pictureDirection = List.ScrollOffset >= previousScroll ? 1 : -1;
                PrioritizeScroll();
            }
            int remaining = Math.Min(12, pending.Count);
            while (remaining > 0 && pending.Count > 0)
            {
                remaining--;
                int i = pending.Dequeue();
                if (i >= rows.Length)
                {
                    queued.Remove(i);
                    continue;
                }
                var r = rows[i];
                bool visible = !slots.ContainsKey(r.Key) && !failed.Contains(r.Key) &&
                               List.ClientRectangle.IntersectsWith(List.GetItemRect(i));
                queued.Remove(i);
                if (!visible || !r.AutoThumbnail || host.RenamePending(r.Path))
                    continue;
                // If two panes show the same slow source, reserve the spare
                // reader for a different item instead of waiting twice.
                if (host.Panes.Any(p => p != this && String.Equals(p.ReadingPicture,r.Path,StringComparison.OrdinalIgnoreCase)))
                {
                    if (queued.Add(i)) pending.Enqueue(i);
                    continue;
                }
                int my = version;
                var target = large;
                Size dimensions = target.ImageSize;
                Bitmap b = null;
                Size visibleSize = Size.Empty;
                ReadingPicture = r.Path;
                try
                {
                    if (r.Cover)
                    {
                        using (var job = new CancellationTokenSource())
                        {
                            coverRead = job;
                            try
                            {
                                var read = Task.Run(() => host.Cache.Read(r, dimensions, job.Token, out visibleSize));
                                await host.TrackRead(r.Path, read);
                                b = read.Result;
                            }
                            finally { coverRead = null; }
                        }
                    }
                    else
                    {
                        var read = Task.Run(() => host.Cache.Read(r, dimensions, CancellationToken.None, out visibleSize));
                        await host.TrackRead(r.Path, read);
                        b = read.Result;
                    }
                }
                catch (OperationCanceledException) { return true; }
                catch (Exception)
                {
                }
                finally { ReadingPicture = null; }
                try
                {
                    if (my != version || target != large || IsDisposed || !live || !Tab.Pictures)
                        return true;
                    if (b == null)
                    {
                        if (failed.Count >= 512)
                            failed.Clear();
                        failed.Add(r.Key);
                        if (r.Image && i < rows.Length && rows[i] == r) List.RedrawItems(i, i, false);
                        return true;
                    }
                    StoreTile(r.Key, b, visibleSize);
                    if (i < rows.Length && rows[i].Key == r.Key)
                        List.RedrawItems(i, i, false);
                }
                finally
                {
                    if (b != null)
                        b.Dispose();
                }
                return true;
            }
            return false;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CloseNameBox(false);
                renameDelay.Dispose();
                Stop();
                totalTimer.Dispose();
                resizeGrid.Dispose();
                releaseTiles.Dispose();
                change.Dispose();
                small.Dispose();
                paths.Dispose();
                large.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
