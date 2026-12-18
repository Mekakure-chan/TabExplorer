using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace TabExplorer
{
    // Hosts only the read-only view. The original text box handles keyboard input and selection.
    sealed class FolderTrail : Control
    {
        sealed class Part
        {
            internal string Label, Path, Child;
            internal Rectangle Box;
        }
        readonly List<Part> parts = new List<Part>();
        readonly Action<string, string> open;
        readonly Action edit;
        internal Action ShowParents;
        Part hot, pressed;
        string folder;
        internal string CurrentPath { get { return folder; } }
        bool dirty = true;
        int gap, editWidth;
        const TextFormatFlags Format = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter;

        public FolderTrail(Action<string, string> open, Action edit)
        {
            this.open = open;
            this.edit = edit;
            Dock = DockStyle.Fill;
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            DoubleBuffered = true;
            Cursor = Cursors.IBeam;
            SizeChanged += (s, e) => ResetParts();
            FontChanged += (s, e) => ResetParts();
        }

        public void ShowPath(string path)
        {
            if (folder == path) return;
            folder = path;
            AccessibleName = path;
            ResetParts();
        }

        void ResetParts()
        {
            dirty = true;
            hot = pressed = null;
            Cursor = Cursors.IBeam;
            Invalidate();
        }

        void Arrange()
        {
            if (!dirty) return;
            dirty = false;
            parts.Clear();
            if (String.IsNullOrEmpty(folder) || Width < 1) return;
            bool compact = Width < LogicalToDeviceUnits(150);
            gap = LogicalToDeviceUnits(compact ? 6 : 12);
            editWidth = Width >= LogicalToDeviceUnits(95) ? LogicalToDeviceUnits(compact ? 18 : 21) : 0;
            int available = Width - editWidth;
            int pad = LogicalToDeviceUnits(compact ? 4 : 8);
            int moreWidth = LogicalToDeviceUnits(compact ? 20 : 24);
            // Keep the leaf and nearest parents. UNC server and share form one indivisible root.
            string root = Path.GetPathRoot(folder);
            string path = FolderAddress.TrimEndSeparators(folder);
            string child = null;
            int used = 0;
            while (!String.IsNullOrEmpty(path))
            {
                bool atRoot = path.Length <= root.Length;
                string label = atRoot ? root : Path.GetFileName(path);
                int natural = TextRenderer.MeasureText(label, Font, Size.Empty, Format).Width + pad;
                int width = natural;
                if (parts.Count == 0 && !atRoot && available >= moreWidth + gap * 2)
                    width = Math.Min(width, available - moreWidth - gap);
                int need = width + (parts.Count == 0 ? 0 : gap);
                if (parts.Count > 0 && used + need + (atRoot ? 0 : moreWidth + gap) > available)
                {
                    if (used + moreWidth + gap <= available)
                        parts.Insert(0, new Part { Label = "…", Box = new Rectangle(0, 0, moreWidth, Height) });
                    break;
                }
                int boxWidth = Math.Min(available, width);
                if (boxWidth < natural)
                    label = Entry.FitName(label, Font, Math.Max(1, boxWidth - 2), true);
                var part = new Part { Label = label, Path = path, Child = child,
                    Box = new Rectangle(0, 0, boxWidth, Height) };
                parts.Insert(0, part);
                used += need;
                if (atRoot || used >= available) break;
                child = path;
                path = Path.GetDirectoryName(path);
            }
            int left = 0;
            foreach (var p in parts)
            {
                p.Box.X = left;
                left += p.Box.Width + gap;
            }
        }

        Part Hit(Point location)
        {
            Arrange();
            return parts.Find(p => (p.Child != null || (p.Path == null && ShowParents != null)) && p.Box.Contains(location));
        }

        void Hover(Part part)
        {
            if (hot == part) return;
            hot = part;
            Cursor = hot == null ? Cursors.IBeam : Cursors.Hand;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Hover(Hit(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Hover(null); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) pressed = Hit(e.Location);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            var start = pressed;
            pressed = null;
            if (e.Button != MouseButtons.Left || !ClientRectangle.Contains(e.Location)) return;
            var end = Hit(e.Location);
            if (start != end) return;
            if (end == null) edit();
            else if (end.Path == null) ShowParents();
            else open(end.Path, end.Child);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Arrange();
            var g = e.Graphics;
            g.Clear(ExplorerColors.Field);
            foreach (var part in parts)
            {
                var box = part.Box;
                if (box.Left != 0)
                    TextRenderer.DrawText(g, "›", Font, new Rectangle(box.Left - gap, 0, gap, Height),
                        ExplorerColors.SecondaryInk, Format);
                if (part == hot) Chrome.Fill(g, box, ExplorerColors.Badge, LogicalToDeviceUnits(3));
                TextRenderer.DrawText(g, part.Label, Font, box,
                    part == hot ? ExplorerColors.BadgeInk : part.Child == null ? ExplorerColors.Ink : ExplorerColors.SecondaryInk,
                    Format | TextFormatFlags.EndEllipsis);
            }
            if (editWidth > 0)
            {
                int x = Width - editWidth / 2, y = Height / 2, r = LogicalToDeviceUnits(5);
                using (var pen = new Pen(ExplorerColors.SecondaryInk, LogicalToDeviceUnits(1)))
                    g.DrawPolygon(pen, new[]{new Point(x-r, y+r), new Point(x-r+1, y+r-3),
                        new Point(x+r-2, y-r), new Point(x+r, y-r+2), new Point(x-r+3, y+r-1)});
            }
        }
    }
}
