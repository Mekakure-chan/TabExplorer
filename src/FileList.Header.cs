using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class FileList
    {
        [StructLayout(LayoutKind.Sequential)]
        struct NoticeHeader
        {
            public IntPtr From, Id;
            public int Code;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct HeaderDraw
        {
            public NoticeHeader Header;
            public uint Stage;
            public IntPtr Dc;
            public int Left, Top, Right, Bottom;
            public UIntPtr Column;
            public uint State;
            public IntPtr Data;
        }

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        internal int ThumbnailPitch;
        internal readonly System.Collections.Generic.Dictionary<int, Size> ImageBounds =
            new System.Collections.Generic.Dictionary<int, Size>();

        // Reuse the bounded ImageList. Never decode an image or allocate a copy on the UI thread.
        internal Func<int,bool> IsCutRow;
        void PaintCut(Graphics g, Rectangle icon)
        {
            if (icon.Width <= 0 || icon.Height <= 0) return;
            using (var shade = new SolidBrush(Color.FromArgb(158, BackColor)))
                g.FillRectangle(shade, icon);
            int side = Math.Min(LogicalToDeviceUnits(22), Math.Min(icon.Width, icon.Height));
            var mark = new Rectangle(icon.Right - side, icon.Bottom - side, side, side);
            TextRenderer.DrawText(g, "✂", Font, mark, ExplorerColors.Accent,
                TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct LineRect { public int Left, Top, Right, Bottom; }
        [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int index);
        [DllImport("gdi32.dll")] static extern uint SetDCBrushColor(IntPtr dc, uint color);
        [DllImport("user32.dll")] static extern int FillRect(IntPtr dc, ref LineRect rect, IntPtr brush);

        void PaintFileItem(ref Message message)
        {
            var header = (NoticeHeader)Marshal.PtrToStructure(message.LParam, typeof(NoticeHeader));
            if (header.Code != -12 || header.From != Handle) return;
            var draw = (HeaderDraw)Marshal.PtrToStructure(message.LParam, typeof(HeaderDraw));
            if (draw.Stage == 1)
            {
                message.Result = new IntPtr(message.Result.ToInt64() | 0x20);
                return;
            }
            if (draw.Column.ToUInt64() >= (ulong)VirtualListSize) return;
            int index = (int)draw.Column.ToUInt64();
            if (View == View.Details)
            {
                if (draw.Stage == 0x10001)
                    message.Result = new IntPtr(message.Result.ToInt64() | 0x10);
                else if (draw.Stage == 0x10002 && draw.Bottom > draw.Top)
                {
                    // Keep ordinary rows on the native drawing path. Only the
                    // custom cut and selection overlays need a GDI+ surface.
                    var line = new LineRect { Left=draw.Left, Top=draw.Bottom-1,
                        Right=draw.Right, Bottom=draw.Bottom };
                    var brush = GetStockObject(18); // DC_BRUSH
                    uint prior = SetDCBrushColor(draw.Dc, (uint)ColorTranslator.ToWin32(ExplorerColors.Rail));
                    FillRect(draw.Dc, ref line, brush);
                    SetDCBrushColor(draw.Dc, prior);
                    bool cut = IsCutRow != null && IsCutRow(index);
                    bool detailSelected = SelectedIndices.Contains(index);
                    if (!cut && !detailSelected) return;
                    using (var g = Graphics.FromHdc(draw.Dc))
                    {
                        if (cut) PaintCut(g, GetItemRect(index, ItemBoundsPortion.Icon));
                        if (detailSelected)
                        {
                            bool current = Focused && FocusIndex == index;
                            // Retain the native text, icons and focus cue. Windows 11's
                            // default selected background is almost white in some themes.
                            int alpha = current ? 55 : Focused ? 34 : 19;
                            using (var tint = new SolidBrush(Color.FromArgb(alpha, ExplorerColors.Accent)))
                                g.FillRectangle(tint, draw.Left, draw.Top, draw.Right - draw.Left,
                                                draw.Bottom - draw.Top - 1);
                            using (var mark = new SolidBrush(ExplorerColors.Accent))
                                g.FillRectangle(mark, draw.Left, draw.Top, LogicalToDeviceUnits(current ? 4 : 2),
                                                draw.Bottom - draw.Top - 1);
                        }
                    }
                }
                return;
            }
            if (View != View.LargeIcon || draw.Stage != 0x10001 || LargeImageList == null) return;
            var tile = GetItemRect(index);
            if (tile.Width <= 4 || tile.Height <= 4 || !ClientRectangle.IntersectsWith(tile)) return;
            var item = Items[index];
            int slot = item.ImageIndex;
            if (slot < 0 || slot >= LargeImageList.Images.Count) return;
            bool selected = SelectedIndices.Contains(index);
            bool primary = Focused && item.Focused;
            var icon = GetItemRect(index, ItemBoundsPortion.Icon);
            // A focused ListView label may expand over its neighbours. In particular
            // the native bounds include the whole name even with LabelWrap off.
            // Use the icon centre as the stable origin for both clearing and painting.
            if (ThumbnailPitch > 0)
                tile = new Rectangle(icon.Left + (icon.Width - ThumbnailPitch) / 2, tile.Top,
                                     ThumbnailPitch, tile.Height);
            var size = LargeImageList.ImageSize;
            Size content;
            if (slot < 2 || !ImageBounds.TryGetValue(slot, out content)) content = size;
            int x = icon.Left + (icon.Width - size.Width) / 2;
            // Keep the image and its caption inside the native hit target. Centre the
            // original aspect ratio in a shallow row without moving the next caption.
            int gap = Math.Max(2, LogicalToDeviceUnits(3));
            int y = icon.Top + (icon.Height - size.Height) / 2;
            var frame = new Rectangle(x + (size.Width - content.Width) / 2,
                y + (size.Height - content.Height) / 2, content.Width, content.Height);
            if (content.Width < 32 || content.Height < 32)
                frame = new Rectangle(x, y, size.Width, size.Height);
            int outline = Math.Max(2, LogicalToDeviceUnits(2));
            frame.Inflate(outline, outline);
            frame = Rectangle.Intersect(frame, tile);
            int captionTop = Math.Min(tile.Bottom - Font.Height - 1, y + size.Height + gap + 1);
            var label = new Rectangle(tile.Left + gap, captionTop, tile.Width - gap * 2, Font.Height + 1);
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis |
                        TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;
            using (var g = Graphics.FromHdc(draw.Dc))
            {
                using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, tile);
                LargeImageList.Draw(g, x, y, slot);
                if (IsCutRow != null && IsCutRow(index)) PaintCut(g, frame);
                if (selected)
                {
                    int border = outline;
                    using (var edge = new Pen(ExplorerColors.Accent, border))
                    {
                        edge.Alignment = System.Drawing.Drawing2D.PenAlignment.Inset;
                        g.DrawRectangle(edge, frame.X, frame.Y, frame.Width - 1, frame.Height - 1);
                    }
                    Chrome.Fill(g, label, primary ? ExplorerColors.Accent : ExplorerColors.Selected, gap);
                    int side = LogicalToDeviceUnits(19);
                    int left = frame.Left + gap + 2, top = frame.Top + gap + 2;
                    var check = new Rectangle(left, top, side, side);
                    Chrome.Fill(g, Rectangle.Inflate(check, 1, 1), ExplorerColors.OnAccent, gap + 1);
                    Chrome.Fill(g, check, ExplorerColors.Accent, gap);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (var pen = new Pen(ExplorerColors.OnAccent, border))
                        g.DrawLines(pen, new Point[] { new Point(left+side/5, top+side/2),
                            new Point(left+side*5/12, top+side*8/12), new Point(left+side*4/5, top+side/3) });
                }
                TextRenderer.DrawText(g, item.Text, Font, label, primary && selected ? ExplorerColors.OnAccent : ExplorerColors.Ink, flags);
                if (primary && !selected)
                    ControlPaint.DrawFocusRectangle(g, label);
            }
            message.Result = new IntPtr(4);
        }
        bool PaintColumnHeader(ref Message message)
        {
            if (message.LParam == IntPtr.Zero || SystemInformation.HighContrast || View != View.Details) return false;
            var header = (NoticeHeader)Marshal.PtrToStructure(message.LParam, typeof(NoticeHeader));
            if (header.Code != -12 || header.From != SendMessage(Handle, 0x101F, IntPtr.Zero, IntPtr.Zero))
                return false; // NM_CUSTOMDRAW from LVM_GETHEADER
            var draw = (HeaderDraw)Marshal.PtrToStructure(message.LParam, typeof(HeaderDraw));
            if (draw.Stage == 1) { message.Result = new IntPtr(0x20); return true; } // Request each item.
            if (draw.Stage != 0x10001 || draw.Column.ToUInt64() >= (ulong)Columns.Count) return false;
            var column = Columns[(int)draw.Column.ToUInt64()];
            var box = Rectangle.FromLTRB(draw.Left, draw.Top, draw.Right, draw.Bottom);
            if (box.Width <= 0 || box.Height <= 0) return false;
            string title = column.Text;
            bool descending = title.EndsWith(" ▼", StringComparison.Ordinal);
            bool sorted = descending || title.EndsWith(" ▲", StringComparison.Ordinal);
            using (var g = Graphics.FromHdc(draw.Dc))
            using (var fill = new SolidBrush((draw.State & 0x41) != 0 ? ExplorerColors.Selected :
                sorted ? ExplorerColors.Badge : ExplorerColors.Heading))
            using (var edge = new Pen(ExplorerColors.Line))
            {
                g.FillRectangle(fill, box);
                g.DrawLine(edge, box.Left, box.Bottom - 1, box.Right - 1, box.Bottom - 1);
                g.DrawLine(edge, box.Right - 1, box.Top + box.Height / 4, box.Right - 1, box.Bottom - box.Height / 4);
                box.Inflate(-LogicalToDeviceUnits(5), 0);
                var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                if (sorted && box.Width > 0)
                {
                    title = title.Substring(0, title.Length - 2);
                    int arrow = LogicalToDeviceUnits(6), gap = LogicalToDeviceUnits(4);
                    int labelWidth = TextRenderer.MeasureText(g, title, Font, box.Size, flags).Width;
                    if (box.Width >= labelWidth + gap + arrow)
                    {
                        int x = column.TextAlign == HorizontalAlignment.Right ? box.Right - arrow : box.Left + labelWidth + gap;
                        int y = box.Top + box.Height / 2, dy = Math.Max(2, arrow / 3);
                        if (!descending) dy = -dy;
                        using (var pen = new Pen(ExplorerColors.Accent, Math.Max(1, LogicalToDeviceUnits(1))))
                            g.DrawLines(pen, new Point[] { new Point(x, y - dy / 2), new Point(x + arrow / 2, y + dy / 2),
                                                          new Point(x + arrow, y - dy / 2) });
                        box.Width -= arrow + gap;
                    }
                }
                if (box.Width > 0)
                    TextRenderer.DrawText(g, title, Font, box, sorted ? ExplorerColors.BadgeInk : ExplorerColors.Ink, flags |
                        (column.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left));
            }
            message.Result = new IntPtr(4); // CDRF_SKIPDEFAULT
            return true;
        }
    }
}
