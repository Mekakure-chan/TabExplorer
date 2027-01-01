using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        internal FolderTab MovingTab;
        internal Pane TabDestination;
        internal int TabSlot;
        internal int MovingGroupCount;
        internal void StartTabMove(Pane source, Button button, FolderTab tab, int groupCount = 0)
        {
            if (MovingTab != null || closing || !source.State.Tabs.Contains(tab)) return;
            FlushFilter();
            MovingTab = tab;
            MovingGroupCount = groupCount;
            try
            {
                // Never put a folder path or a serializable tab on the system drag object.
                // Commit only after the OLE loop has released the source button.
                var data = new DataObject("TabExplorer.TabMove", "tab");
                var result = button.DoDragDrop(data, DragDropEffects.Move);
                var destination = TabDestination;
                int slot = TabSlot;
                if (result == DragDropEffects.Move && destination != null && !closing && !IsDisposed)
                {
                    ClearTabTarget();
                    destination.MoveTabHere(source, tab, slot, groupCount > 0);
                }
            }
            finally
            {
                MovingTab = null;
                MovingGroupCount = 0;
                if (!IsDisposed && !closing)
                {
                    ClearTabTarget();
                    if (ContainsFocus && Active != null && !Active.List.Focused) Active.List.Focus();
                }
            }
        }

        internal void ClearTabTarget()
        {
            if (TabDestination == null) return;
            TabDestination.MarkTabSlot(-1);
            TabDestination = null;
            RefreshSummary();
        }
    }

    sealed partial class Pane
    {
        FolderButton marker;
        internal void MarkTabSlot(int slot, bool after = false)
        {
            if (marker != null)
            {
                marker.InsertEdge = 0;
                marker.Invalidate();
                marker = null;
            }
            BackColor = slot < 0 ? ExplorerColors.Line : ExplorerColors.Accent;
            if (slot < 0) return;
            bool end = slot == State.Tabs.Count || (after && slot > 0);
            int index=end ? slot-1 : slot;
            while(index>=0 && index<State.Tabs.Count && HiddenByGroup(State.Tabs[index]))index+=end?-1:1;
            if(index<0 || index>=State.Tabs.Count)return;
            var target = State.Tabs[index];
            marker = strip.Controls.OfType<FolderButton>().FirstOrDefault(b => b.Tag == target);
            if (marker != null)
            {
                marker.InsertEdge = end ? 1 : -1;
                marker.Invalidate();
            }
        }
        // On wrapped rows the blank area after the last button belongs to that row.
        int InsertionSlot(Point at)
        {
            int index = 0;
            foreach (var b in strip.Controls.OfType<FolderButton>())
            {
                if (HiddenByGroup((FolderTab)b.Tag)) { index++; continue; }
                if (at.Y < b.Top - b.Margin.Top ||
                    (at.Y < b.Bottom + b.Margin.Bottom && at.X < b.Left + b.Width / 2)) break;
                index++;
            }
            return index;
        }
        int scrollDirection;
        DateTime nextScroll;
        void ScrollDuringDrag(Point at)
        {
            int edge = LogicalToDeviceUnits(7);
            int direction = at.Y < edge ? -1 : at.Y >= strip.ClientSize.Height - edge ? 1 : 0;
            if (scrollDirection != direction)
            {
                scrollDirection = direction;
                nextScroll = DateTime.UtcNow.AddMilliseconds(420);
            }
            if (direction == 0 || DateTime.UtcNow < nextScroll || !strip.VerticalScroll.Visible) return;
            int row = Math.Max(1, strip.RowHeight);
            int first = (-strip.AutoScrollPosition.Y + row / 2) / row;
            strip.AutoScrollPosition = new Point(0, Math.Max(0, first + direction) * row);
            nextScroll = DateTime.UtcNow.AddMilliseconds(300);
        }
        internal int ListDropSlot(FolderTab moving)
        {
            if (!String.IsNullOrEmpty(moving.GroupName))
            {
                int last = State.Tabs.FindLastIndex(t => t.GroupName == moving.GroupName);
                if (last >= 0) return last + 1;
            }
            return State.Tabs.Count;
        }
        void TabHover(object sender, DragEventArgs e, bool commit = false)
        {
            e.Effect = DragDropEffects.None;
            var moving = host.MovingTab;
            if (moving == null) return;
            bool append = sender == List || sender == noMatches || sender == addTab || sender == fixedAdd;
            var point = strip.PointToClient(new Point(e.X, e.Y));
            if (!append && !commit) ScrollDuringDrag(point);
            int slot = !append ? InsertionSlot(point) :
                (sender == List || sender == noMatches) ? ListDropSlot(moving) : State.Tabs.Count;
            int from = State.Tabs.IndexOf(moving);
            if (from >= 0 && (host.MovingGroupCount > 0 || sender == List || sender == noMatches || slot == from || slot == from + 1))
            {
                host.ClearTabTarget();
                return;
            }
            e.Effect = DragDropEffects.Move;
            if (host.TabDestination == this && host.TabSlot == slot) return;
            host.ClearTabTarget();
            host.TabDestination = this;
            host.TabSlot = slot;
            // At a line break mark the edge under the pointer, not the next row.
            var previous = slot > 0 && !append ? strip.Controls.OfType<FolderButton>()
                .FirstOrDefault(b => b.Tag == State.Tabs[slot - 1]) : null;
            MarkTabSlot(slot, previous != null && point.Y < previous.Bottom + previous.Margin.Bottom);
            host.RefreshSummary();
        }
        void RegisterTabTarget(Control control)
        {
            control.AllowDrop = true;
            // Button flags can be gone by the time OLE sends Drop.
            bool ask = false;
            control.DragEnter += (s,e) => { ask = host.RightFileDrag || (e.KeyState & 2) != 0; };
            DragEventHandler hover = (s,e) => {
                if (host.MovingTab != null) TabHover(s, e);
                else if (s == List) DragOverFiles(s, e, ask);
                else if (s is FolderButton)
                {
                    var tab = (FolderTab)((FolderButton)s).Tag;
                    var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    e.Effect = files == null ? BrowserImage.Preview(e, ask) : Effect(e, files, tab.Path);
                    host.ShowFileDrop(this, tab, tab.Path, -1, e.Effect, ask);
                }
                else e.Effect = DragDropEffects.None;
            };
            control.DragEnter += hover;
            control.DragOver += hover;
            control.DragLeave += (s,e) => {
                ask = false;
                scrollDirection = 0;
                if (host.TabDestination == this) host.ClearTabTarget();
                host.EndFileDrop(this);
            };
            control.DragDrop += (s,e) => {
                bool choose = ask || host.RightFileDrag || (e.KeyState & 2) != 0;
                ask = false;
                if (host.MovingTab != null) { scrollDirection = 0; TabHover(s, e, true); return; }
                int row = s == List ? DropFolder(e) : -1;
                string path = s == List ? (row < 0 ? Tab.Path : rows[row].Path) :
                    s is FolderButton ? ((FolderTab)((FolderButton)s).Tag).Path : null;
                var preview = host.FileDropPreview(this, path);
                host.EndFileDrop(this);
                if (path == null) e.Effect = DragDropEffects.None;
                else if (AcceptFiles(e, path, choose, preview) && s == List) FocusFiles();
            };
        }
        internal void ShiftTab(FolderTab tab, int offset)
        {
            int from=State.Tabs.IndexOf(tab);
            if(from<0 || host.MovingTab!=null)return;
            int to=Math.Max(0,Math.Min(State.Tabs.Count-1,from+offset));
            if (to == from)
            {
                host.TabHint(offset < 0 ? "先頭のタブです" : "最後のタブです");
                return;
            }
            MoveTabHere(this, tab, to > from ? to + 1 : to);
            if (Live && State.Tabs.IndexOf(tab) == to)
                host.TabHint(String.Format("タブの位置　{0} / {1}", to + 1, State.Tabs.Count));
        }

        void AddReorderCommands(ToolStripMenuItem menu, FolderTab tab)
        {
            int index=State.Tabs.IndexOf(tab), count=State.Tabs.Count;
            Action<string,int,string> add=(label,offset,keys)=>{
                var option=new ToolStripMenuItem(label,null,(s,e)=>ShiftTab(tab,offset));
                option.Enabled=offset<0 ? index>0 : index<count-1;
                if(tab==Tab)option.ShortcutKeyDisplayString=keys;
                menu.DropDownItems.Add(option);
            };
            add("1つ前へ",-1,"Ctrl+Shift+Page Up");
            add("1つ後ろへ",1,"Ctrl+Shift+Page Down");
            add("先頭へ",-count,"");
            add("末尾へ",count,"");
        }

        internal void MoveTabHere(Pane source, FolderTab tab, int slot, bool wholeGroup = false)
        {
            int from = source.State.Tabs.IndexOf(tab);
            if (from < 0 || slot < 0 || slot > State.Tabs.Count || !source.Live || !Live) return;
            if (wholeGroup && (source == this || String.IsNullOrEmpty(tab.GroupName))) return;
            var current = source.Tab;
            if (source == this)
            {
                if (slot > from) slot--;
                if (slot == from) return;
                DetachOpenTab(from);
                InsertOpenTab(slot, tab);
                State.Index = State.Tabs.IndexOf(current);
                RenderTabs();
                FocusFiles();
                host.Dirty();
                return;
            }
            // Move a snapshot in source order, including hidden and non-adjacent members.
            // Rebuild each pane once, without loading intermediate selections.
            var batch = wholeGroup ? source.State.Tabs.Where(t => t.GroupName == tab.GroupName).ToArray()
                                   : new[] { tab };
            var peer = String.IsNullOrEmpty(tab.GroupName) ? null :
                State.Tabs.FirstOrDefault(t => t.GroupName == tab.GroupName);
            bool takingCurrent = batch.Contains(current);
            int next = source.State.Index;
            if (takingCurrent) source.Remember();
            Remember();
            var previous = Tab;
            for (int i = batch.Length - 1; i >= 0; --i)
            {
                int index = source.State.Tabs.IndexOf(batch[i]);
                if (index < next) next--;
                source.DetachOpenTab(index);
            }
            if (source.State.Tabs.Count == 0) source.State.Tabs.Add(new FolderTab(Session.Home));
            source.State.Index = Math.Min(next, source.State.Tabs.Count - 1);
            foreach (var item in batch)
            {
                if (peer != null) item.GroupFolded = peer.GroupFolded;
                item.Opener = new WeakReference<FolderTab>(previous);
                InsertOpenTab(slot++, item);
            }
            State.Index = State.Tabs.IndexOf(takingCurrent ? current : tab);
            source.RenderTabs();
            if (takingCurrent) source.Reload(false);
            Switched();
        }
    }
}