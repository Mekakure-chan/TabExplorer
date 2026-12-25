using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class FileList
    {
        // Native large-icon hit boxes touch across columns even where the
        // painted thumbnails have a gap. Do not start a shell drop there.
        bool InGutter(Point p, int index)
        {
            if (ThumbnailPitch <= 0 || LargeImageList == null) return false;
            var icon = GetItemRect(index, ItemBoundsPortion.Icon);
            int margin = (icon.Width - LargeImageList.ImageSize.Width) / 2 - LogicalToDeviceUnits(2);
            return p.X < icon.Left + margin || p.X >= icon.Right - margin;
        }

        void TrackGrid(RowPress press, bool scroll)
        {
            Point p = PointToClient(Cursor.Position);
            if (scroll && (p.Y < 0 || p.Y >= ClientSize.Height))
                SendMessage(Handle, 0x1014, IntPtr.Zero, (IntPtr)(p.Y < 0 ? -Font.Height : Font.Height));
            var first = GetItemRect(0, ItemBoundsPortion.Icon);
            int columns = press.Columns;
            int height = VirtualListSize > columns
                ? GetItemRect(columns, ItemBoundsPortion.Icon).Top - first.Top
                : GetItemRect(0).Height;
            if (height <= 0 || ThumbnailPitch <= 0) { EndRows(false); return; }
            var start = new Point(press.Origin.X, press.Origin.Y + first.Top);
            var box = Rectangle.FromLTRB(Math.Min(start.X,p.X), Math.Min(start.Y,p.Y),
                                         Math.Max(start.X,p.X)+1, Math.Max(start.Y,p.Y)+1);
            if (press.Box == box) return;
            if (press.Box.IsEmpty) RestoreRows(press, press.Add || press.Toggle);
            int margin = Math.Max(0, (ThumbnailPitch - LargeImageList.ImageSize.Width) / 2 - LogicalToDeviceUnits(2));
            int rowGap = Math.Max(0, height - GetItemRect(0).Height);
            // Cell coordinates, exclusive right/bottom. A drag along a gutter
            // can cover no cells at all. Skip the empty tail of the final row.
            int left = Math.Max(0, (box.Left - first.Left + margin) / ThumbnailPitch);
            int right = Math.Min(columns, (box.Right - first.Left - margin + ThumbnailPitch - 1) / ThumbnailPitch);
            int top = Math.Max(0, (box.Top - first.Top + rowGap) / height);
            int bottom = Math.Min((VirtualListSize + columns - 1)/columns,
                                  (box.Bottom - first.Top + height - 1)/height);
            if (bottom > top && (bottom-1)*columns+left >= VirtualListSize) --bottom;
            var next = right <= left || bottom <= top ? Rectangle.Empty : Rectangle.FromLTRB(left,top,right,bottom);
            if (next != press.Covered)
            {
                ChangeCells(press, press.Covered, next, false);
                ChangeCells(press, next, press.Covered, true);
                press.Covered = next;
                if (!next.IsEmpty)
                {
                    int near = top*columns+left;
                    int far = Math.Min(VirtualListSize-1, (bottom-1)*columns+right-1);
                    bool forward = top == bottom-1 ? p.X >= start.X : p.Y >= start.Y;
                    Items[forward ? far : near].Focused = true;
                    SendMessage(Handle, 0x1043, IntPtr.Zero, (IntPtr)(forward ? near : far));
                }
            }
            if (!press.Box.IsEmpty) Invalidate(Rectangle.Inflate(press.Box,2,2));
            press.Box = box;
            Invalidate(Rectangle.Inflate(box,2,2));
        }

        // Change only the strips entering or leaving the marquee.
        void ChangeCells(RowPress press, Rectangle area, Rectangle skip, bool entering)
        {
            for (int r = area.Top; r < area.Bottom; ++r)
            {
                if (skip.Left <= area.Left && skip.Right >= area.Right && r >= skip.Top && r < skip.Bottom)
                { r = skip.Bottom-1; continue; }
                for (int c = area.Left; c < area.Right; ++c)
                {
                    if (skip.Contains(c,r)) continue;
                    int i = r*press.Columns+c;
                    if (i >= VirtualListSize) break;
                    bool was = press.Previous.Contains(i);
                    SetRow(i, entering ? !(press.Toggle && was) : (press.Add || press.Toggle) && was);
                }
            }
        }

        sealed class RowPress
        {
            public int Start, End, Mark, Focus;
            public bool Toggle, Add, Dragged;
            public HashSet<int> Previous;
            public int Columns;
            public Point Origin;
            public Rectangle Box, Covered;
        }
        RowPress pendingPress, rowDrag;
        Timer rowScroll;

        // FullRowSelect treats the unused part of Name as a draggable file.
        // Keep its normal click behaviour, changing only a real left drag.
        RowPress SpacePress(Point p, long keys)
        {
            var item = GetItemAt(p.X, p.Y);
            if (item == null) return null;
            if (View == View.LargeIcon)
            {
                if (!InGutter(p, item.Index)) return null;
            }
            else
            {
                var label = GetItemRect(item.Index, ItemBoundsPortion.Label);
                if (!label.Contains(p) || p.X >= GetItemRect(item.Index).Left + Columns[0].Width ||
                    p.X < label.Left + TextRenderer.MeasureText(item.Text, Font, Size.Empty,
                        TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width + LogicalToDeviceUnits(6)) return null;
            }
            var press = new RowPress {
                Start = item.Index, End = -1, Focus = FocusIndex,
                Mark = (int)SendMessage(Handle, 0x1042, IntPtr.Zero, IntPtr.Zero),
                Toggle = (keys & 8) != 0, Add = (keys & 4) != 0,
                Previous = new HashSet<int>(SelectedIndices.Cast<int>())
            };
            if (View == View.LargeIcon)
            {
                int y = GetItemRect(0, ItemBoundsPortion.Icon).Top;
                press.Origin = new Point(p.X, p.Y-y);
                press.Columns = 1;
                while (press.Columns < VirtualListSize && GetItemRect(press.Columns, ItemBoundsPortion.Icon).Top == y)
                    ++press.Columns;
            }
            return press;
        }

        void StartRows(RowPress press)
        {
            if (CancelNameClick != null) CancelNameClick();
            press.Dragged = true;
            rowDrag = press;
            BeginInvoke((Action)(() => {
                if (rowDrag != press || IsDisposed) return;
                Capture = true;
                rowScroll = new Timer { Interval = 70 };
                rowScroll.Tick += (s,e) => TrackRows(true);
                rowScroll.Start();
                TrackRows(false);
            }));
        }

        void SetRow(int index, bool selected)
        {
            if (index < 0 || index >= VirtualListSize || SelectedIndices.Contains(index) == selected) return;
            var item = new NativeListItem { StateMask = 2, State = selected ? 2u : 0u };
            SendMessage(Handle, 0x102B, (IntPtr)index, ref item);
        }

        void RestoreRows(RowPress press, bool keep)
        {
            if (!keep) { SelectedIndices.Clear(); return; }
            foreach (int i in SelectedIndices.Cast<int>().ToArray())
                if (!press.Previous.Contains(i)) SetRow(i, false);
            foreach (int i in press.Previous) SetRow(i, true);
        }

        void TrackRows(bool scroll)
        {
            var press = rowDrag;
            if (press == null) return;
            if (press.Columns > 0 && View == View.LargeIcon && IsHandleCreated && VirtualListSize > press.Start)
            {
                TrackGrid(press, scroll);
                if ((MouseButtons & MouseButtons.Left) == 0) EndRows(false);
                return;
            }
            if (press.Columns > 0 || View != View.Details || !IsHandleCreated || VirtualListSize <= press.Start || TopItem == null)
            { EndRows(false); return; }
            int y = PointToClient(Cursor.Position).Y;
            int top = TopItem.Index;
            var first = GetItemRect(top);
            int height = Math.Max(1, first.Height);
            if (scroll && (y < first.Top || y >= ClientSize.Height))
            {
                SendMessage(Handle, 0x1014, IntPtr.Zero, (IntPtr)(y < first.Top ? -height : height));
                top = TopItem.Index;
            }
            int end = Math.Min(VirtualListSize - 1, top + Math.Max(0, Math.Min(y, ClientSize.Height - 1) - first.Top) / height);
            if (end != press.End)
            {
                if (press.End < 0) RestoreRows(press, press.Add || press.Toggle);
                int last = press.End < 0 ? press.Start : press.End;
                // Only visit the rows crossed since the previous pointer event.
                for (int i = Math.Min(last, end); i <= Math.Max(last, end); ++i)
                {
                    bool inside = i >= Math.Min(press.Start, end) && i <= Math.Max(press.Start, end);
                    bool was = press.Previous.Contains(i);
                    SetRow(i, inside ? !(press.Toggle && was) : (press.Add || press.Toggle) && was);
                }
                press.End = end;
                Items[end].Focused = true;
                SendMessage(Handle, 0x1043, IntPtr.Zero, (IntPtr)press.Start);
            }
            if ((MouseButtons & MouseButtons.Left) == 0) EndRows(false);
        }

        internal void EndRows(bool cancel)
        {
            var press = rowDrag;
            if (press == null) return;
            rowDrag = null;
            if (rowScroll != null) { rowScroll.Dispose(); rowScroll = null; }
            if (IsDisposed || !IsHandleCreated) return;
            if (!press.Box.IsEmpty) Invalidate();
            Capture = false;
            if (!cancel) return;
            RestoreRows(press, true);
            if (press.Focus >= 0 && press.Focus < VirtualListSize) Items[press.Focus].Focused = true;
            else if (FocusedItem != null) FocusedItem.Focused = false;
            SendMessage(Handle, 0x1043, IntPtr.Zero, (IntPtr)press.Mark);
        }
    }
}
