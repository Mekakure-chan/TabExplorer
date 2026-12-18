using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TabExplorer
{
    static class Chrome
    {
        public static void Fill(Graphics g, Rectangle box, Color color, int radius)
        {
            if (box.Width < 2 || box.Height < 2) return;
            int d = Math.Max(1, Math.Min(2 * radius, Math.Min(box.Width, box.Height)));
            using (var path = new GraphicsPath())
            using (var fill = new SolidBrush(color))
            {
                path.AddArc(box.Left, box.Top, d, d, 180, 90);
                path.AddArc(box.Right - d, box.Top, d, d, 270, 90);
                path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
                path.AddArc(box.Left, box.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                var mode = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(fill, path);
                g.SmoothingMode = mode;
            }
        }
    }

    // Use the same rectangles as the real panes, including the two T layouts.
    sealed class LayoutChoice : ToolStripMenuItem
    {
        internal readonly int Mode;
        public LayoutChoice(int mode, string name, Action<int> choose) : base(name)
        {
            Mode = mode;
            Padding = new Padding(0, 4, 0, 4);
            Click += (s, e) => choose(Mode);
        }

        public void UpdateDiagram(bool current, int dpiSize)
        {
            Checked = current;
            var previous = Image;
            var image = new Bitmap(dpiSize, dpiSize);
            int gap = Math.Max(2, dpiSize / 8);
            var grid = new PaneLayout(Mode, dpiSize, dpiSize - gap * 2, gap, .5, .5);
            using (var g = Graphics.FromImage(image))
            using (var fill = new SolidBrush(current ? ExplorerColors.Accent : ExplorerColors.SecondaryInk))
            {
                g.TranslateTransform(0, gap);
                for (int i = 0; i < grid.Count; i++)
                    g.FillRectangle(fill, grid.Bounds(i));
            }
            ImageScaling = ToolStripItemImageScaling.None;
            Image = image;
            if (previous != null) previous.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Image != null)
            {
                var old = Image;
                Image = null;
                old.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    sealed class PaneLabel : ToolStripLabel
    {
        int layout, index;
        public PaneLabel() : base("枠 1") { Padding = new Padding(22, 0, 5, 0); }

        public void SetPosition(int mode, int pane)
        {
            if (mode == layout && pane == index) return;
            layout = mode;
            index = pane;
            Text = "枠 " + (index + 1);
            Invalidate();
        }
        internal void DrawPosition(Graphics g)
        {
            int side = Owner.LogicalToDeviceUnits(13), gap = Owner.LogicalToDeviceUnits(1);
            var grid = new PaneLayout(layout, side, side, gap, .5, .5);
            var origin = new Point(Owner.LogicalToDeviceUnits(5), (Height - side) / 2);
            using (var pen = new Pen(ForeColor))
            using (var ink = new SolidBrush(ForeColor))
            {
                for (int i = 0; i < grid.Count; i++)
                {
                    var cell = grid.Bounds(i);
                    cell.Offset(origin);
                    if (i == index) g.FillRectangle(ink, cell);
                    else g.DrawRectangle(pen, cell.X, cell.Y, cell.Width - 1, cell.Height - 1);
                }
            }
        }
    }

    sealed class LightMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return ExplorerColors.Surface; } }
        public override Color ImageMarginGradientBegin { get { return ExplorerColors.Surface; } }
        public override Color ImageMarginGradientMiddle { get { return ExplorerColors.Surface; } }
        public override Color ImageMarginGradientEnd { get { return ExplorerColors.Surface; } }
        public override Color MenuBorder { get { return ExplorerColors.Line; } }
        public override Color MenuItemBorder { get { return ExplorerColors.Selected; } }
        public override Color MenuItemSelected { get { return ExplorerColors.Selected; } }
        public override Color CheckBackground { get { return ExplorerColors.Selected; } }
        public override Color CheckSelectedBackground { get { return ExplorerColors.Selected; } }
    }

    // Keep the native button name, keyboard handling and tooltips at compact widths.
    sealed class StatusViewButton : Button
    {
        readonly bool grid;
        internal StatusViewButton(bool grid) { this.grid = grid; }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < LogicalToDeviceUnits(60))
            {
                bool hot = ClientRectangle.Contains(PointToClient(MousePosition));
                e.Graphics.Clear(hot ? FlatAppearance.MouseOverBackColor : BackColor);
                int unit = Math.Max(1, LogicalToDeviceUnits(2));
                int x = (Width - 7 * unit) / 2;
                int y = (Height - 7 * unit) / 2;
                using (var ink = new SolidBrush(ForeColor))
                {
                    if (grid)
                    {
                        for (int i = 0; i < 4; i++)
                            e.Graphics.FillRectangle(ink, x + i % 2 * 4 * unit, y + i / 2 * 4 * unit, 3 * unit, 3 * unit);
                    }
                    else
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            e.Graphics.FillRectangle(ink, x, y + i * 3 * unit, unit, unit);
                            e.Graphics.FillRectangle(ink, x + 2 * unit, y + i * 3 * unit, 5 * unit, unit);
                        }
                    }
                }
            }
            else base.OnPaint(e);
        }
    }

    sealed class NavigationRenderer : ToolStripSystemRenderer
    {
        readonly Font symbols;
        public NavigationRenderer(Font symbols) { this.symbols = symbols; }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown) { base.OnRenderToolStripBackground(e); return; }
            e.Graphics.Clear(ExplorerColors.Toolbar);
            int pad = e.ToolStrip.LogicalToDeviceUnits(3);
            foreach (ToolStripItem item in e.ToolStrip.Items)
            {
                var host = item as ToolStripControlHost;
                if (host == null || host.Control is SumiButton) continue;
                var r = host.Bounds;
                r.Inflate(pad, pad);
                bool focused = host.Control.Focused;
                bool filtered = host.Control is SearchField && host.Control.Text.Length != 0;
                Chrome.Fill(e.Graphics, r, focused || filtered ? ExplorerColors.Accent : ExplorerColors.Line, pad + 1);
                int border = focused ? 2 : 1;
                r.Inflate(-border, -border);
                Chrome.Fill(e.Graphics, r, ExplorerColors.Field, pad);
            }
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown) base.OnRenderToolStripBorder(e);
            else using (var pen = new Pen(ExplorerColors.Line))
                e.Graphics.DrawLine(pen, 0, e.ToolStrip.Height - 1, e.ToolStrip.Width, e.ToolStrip.Height - 1);
        }

        static void PaintButton(ToolStripItemRenderEventArgs e)
        {
            if (e.Item.Selected || e.Item.Pressed)
                Chrome.Fill(e.Graphics, new Rectangle(Point.Empty, e.Item.Size), ExplorerColors.ToolbarHover,
                    e.ToolStrip.LogicalToDeviceUnits(4));
        }
        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e) { PaintButton(e); }
        protected override void OnRenderDropDownButtonBackground(ToolStripItemRenderEventArgs e) { PaintButton(e); }
        protected override void OnRenderLabelBackground(ToolStripItemRenderEventArgs e)
        {
            var badge = e.Item as PaneLabel;
            if (badge == null) return;
            Chrome.Fill(e.Graphics, new Rectangle(Point.Empty, e.Item.Size), ExplorerColors.Badge,
                            e.ToolStrip.LogicalToDeviceUnits(4));
            if (badge.Padding.Left >= e.ToolStrip.LogicalToDeviceUnits(19)) badge.DrawPosition(e.Graphics);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown) { base.OnRenderSeparator(e); return; }
            using (var pen = new Pen(ExplorerColors.ToolbarHover))
                e.Graphics.DrawLine(pen, e.Item.Width / 2, e.Item.Height / 4, e.Item.Width / 2, e.Item.Height * 3 / 4);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            if (!(e.Item.Owner is ToolStripDropDown))
                e.ArrowColor = SystemInformation.HighContrast && e.Item.Selected ? SystemColors.HighlightText : ExplorerColors.ToolbarText;
            base.OnRenderArrow(e);
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown) { base.OnRenderItemText(e); return; }
            if (e.Item is PaneLabel)
            {
                int start = e.Item.Padding.Left;
                var box = Rectangle.FromLTRB(start, 0, e.Item.Width, e.Item.Height);
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, box, ExplorerColors.BadgeInk,
                    TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                return;
            }
            string glyph = e.Item.Tag as string;
            var font = glyph == null ? e.TextFont : symbols;
            Color color = !e.Item.Enabled ? ExplorerColors.ToolbarMuted : e.Item.BackColor == ExplorerColors.Badge ?
                ExplorerColors.BadgeInk : SystemInformation.HighContrast && e.Item.Selected ?
                SystemColors.HighlightText : ExplorerColors.ToolbarText;
            if (e.Item.Name == "ImagePreview")
            {
                var g = e.Graphics;
                var state = g.Save();
                float scale = e.ToolStrip.LogicalToDeviceUnits(20) / 20f;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform(e.Item.Width / 2f, e.Item.Height / 2f);
                g.ScaleTransform(scale, scale);
                using (var pen = new Pen(color, 1.5f))
                using (var pupil = new SolidBrush(color))
                {
                    g.DrawBezier(pen, -9, 0, -4, -8, 4, -8, 9, 0);
                    g.DrawBezier(pen, -9, 0, -4, 8, 4, 8, 9, 0);
                    g.FillEllipse(pupil, -3, -3, 6, 6);
                }
                g.Restore(state);
                return;
            }
            if (e.Item.Name == "SortOrder" && e.Text.Length > 0)
            {
                // Separate the direction indicator from the dropdown marker on the right.
                var strip = e.ToolStrip;
                int x = strip.LogicalToDeviceUnits(7), y = e.Item.Height / 2;
                int d = strip.LogicalToDeviceUnits(5) * (e.Text[0] == '↓' ? 1 : -1);
                int wing = strip.LogicalToDeviceUnits(4);
                using (var pen = new Pen(SystemInformation.HighContrast ? color : ExplorerColors.Accent,
                    strip.LogicalToDeviceUnits(2)))
                {
                    e.Graphics.DrawLine(pen, x, y - d, x, y + d);
                    e.Graphics.DrawLines(pen, new[] { new Point(x - wing, y), new Point(x, y + d),
                        new Point(x + wing, y) });
                }
                var label = new Rectangle(strip.LogicalToDeviceUnits(15), 0,
                    e.Item.Width - strip.LogicalToDeviceUnits(((ToolStripDropDownButton)e.Item).ShowDropDownArrow ? 26 : 15),
                    e.Item.Height);
                TextRenderer.DrawText(e.Graphics, e.Text.Substring(1), font, label, color,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.HorizontalCenter);
                return;
            }
            if (e.Item.Padding.Left >= e.ToolStrip.LogicalToDeviceUnits(19))
            {
                var box = new Rectangle(0, 0, e.Item.Padding.Left, e.Item.Height);
                if (e.Text == "分割")
                {
                    int half = e.ToolStrip.LogicalToDeviceUnits(6);
                    int x = box.Width / 2, y = box.Height / 2;
                    using (var pen = new Pen(color, e.ToolStrip.LogicalToDeviceUnits(1)))
                    {
                        e.Graphics.DrawRectangle(pen, x - half, y - half, half * 2, half * 2);
                        var window = e.ToolStrip.FindForm() as MainWindow;
                        int mode = window == null ? 4 : window.Model.Layout;
                        if (mode != 1 && mode != 3)
                            e.Graphics.DrawLine(pen, x, y - half, x, y + half);
                        if (mode >= 3)
                            e.Graphics.DrawLine(pen, mode == PaneLayout.SplitRight ? x : x - half, y,
                                                mode == PaneLayout.SplitLeft ? x : x + half, y);
                    }
                }
                else
                {
                    const string icon = "\uE721";
                    TextRenderer.DrawText(e.Graphics, icon, symbols, box, color,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                }
                int start = e.Item.Padding.Left + e.ToolStrip.LogicalToDeviceUnits(3);
                var label = Rectangle.FromLTRB(start, 0, e.Item.Width, e.Item.Height);
                TextRenderer.DrawText(e.Graphics, e.Text, font, label, color, TextFormatFlags.VerticalCenter |
                    TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            }
            else TextRenderer.DrawText(e.Graphics, glyph ?? e.Text, font, e.TextRectangle, color, e.TextFormat);
        }
    }

    sealed partial class FolderButton : Button
    {
        public bool Current, Operating;
        internal int PreferredTabWidth;
        internal int InsertEdge;
        internal Action CloseTab;
        bool pressingClose, hoverClose;
        string drawnCaption, previousCaption;
        int previousWidth;
        Font previousFont;
        string CaptionFor(Graphics g, int width)
        {
            if (width <= 0) return "";
            if (previousCaption == Text && previousWidth == width && previousFont == Font) return drawnCaption;
            previousCaption = drawnCaption = Text;
            previousWidth = width;
            previousFont = Font;
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            if (TextRenderer.MeasureText(g, Text, Font, Size.Empty, flags).Width <= width) return Text;
            // Keep suffixes such as dates or serial numbers distinct. Never cut a surrogate pair.
            int[] starts = System.Globalization.StringInfo.ParseCombiningCharacters(Text);
            int separator = Text.LastIndexOfAny(new[] { '_', '-', ' ', '　' });
            int suffix = Array.IndexOf(starts, separator + 1);
            for (int total = Math.Min(22, starts.Length - 1); total >= 2; total--)
            {
                int tail = Math.Min(5, total / 2);
                if (suffix > 0 && starts.Length - suffix <= tail) tail = starts.Length - suffix;
                string name = Text.Substring(0, starts[total-tail]).TrimEnd('_', '-', ' ', '　') + "…" + Text.Substring(starts[starts.Length-tail]);
                if (TextRenderer.MeasureText(g, name, Font, Size.Empty, flags).Width <= width)
                    return drawnCaption = name;
            }
            return Text;
        }


        internal Rectangle CloseBox { get { return Operating ? CloseSlot : Rectangle.Empty; } }
        Rectangle CloseSlot
        {
            get
            {
                var tab = Tag as FolderTab;
                if (tab == null || tab.Pinned || BackColor == ExplorerColors.Drop)
                    return Rectangle.Empty;
                int side = LogicalToDeviceUnits(18);
                int left = Width - side - LogicalToDeviceUnits(2);
                if (left - FilterWidth < Padding.Left + LogicalToDeviceUnits(34)) return Rectangle.Empty;
                return new Rectangle(left, (Height - side) / 2, side, side);
            }
        }

        int? selectionDown;
        Point selectionPoint;

        protected override void OnMouseDown(MouseEventArgs e)
        {
            // The second half of a double-click must not hit a newly revealed ×.
            bool repeat = false;
            if (e.Button == MouseButtons.Left)
            {
                int now = Environment.TickCount;
                if (Operating && selectionDown.HasValue && CloseBox.Contains(e.Location))
                {
                    var tolerance = SystemInformation.DoubleClickSize;
                    repeat = unchecked((uint)(now - selectionDown.Value)) <= SystemInformation.DoubleClickTime &&
                        Math.Abs(e.X - selectionPoint.X) <= tolerance.Width / 2 &&
                        Math.Abs(e.Y - selectionPoint.Y) <= tolerance.Height / 2;
                }
                selectionDown = !Operating || repeat ? (int?)now : null;
                selectionPoint = e.Location;
            }
            if (e.Button == MouseButtons.Left && !repeat && CloseBox.Contains(e.Location))
            {
                pressingClose = true;
                Capture = true;
                return;
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (pressingClose && e.Button == MouseButtons.Left)
            {
                pressingClose = false;
                Capture = false;
                if (CloseBox.Contains(e.Location) && CloseTab != null) CloseTab();
                return;
            }
            base.OnMouseUp(e);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) pressingClose = false;
            base.OnMouseCaptureChanged(e);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool over = CloseBox.Contains(e.Location);
            if (hoverClose != over) { hoverClose = over; Invalidate(); }
            if (!pressingClose) base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            hoverClose = false;
            base.OnMouseLeave(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var tab = (FolderTab)Tag;
            Color rail = Parent == null ? ExplorerColors.Rail : Parent.BackColor;
            g.Clear(rail);
            bool hot = ClientRectangle.Contains(PointToClient(MousePosition));
            Color fill = hot ? FlatAppearance.MouseOverBackColor : BackColor;
            if (fill != rail)
            {
                var body = ClientRectangle;
                if (!Current && tab != null && tab.TabColor != 0 && fill != ExplorerColors.Drop)
                    body.Width -= LogicalToDeviceUnits(1);
                Chrome.Fill(g, body, fill, LogicalToDeviceUnits(5));
            }
            if (!Current && !hot && fill == rail)
            {
                using (var divider = new Pen(ExplorerColors.Line))
                    g.DrawLine(divider, Width - 1, Height / 5, Width - 1, Height * 4 / 5);
            }
            // A white keyline keeps the user colour legible on the operating tab.
            if (Operating && tab != null && tab.TabColor != 0 && fill == ExplorerColors.Accent)
            {
                int d = LogicalToDeviceUnits(9), halo = LogicalToDeviceUnits(1);
                using (var rim = new SolidBrush(ExplorerColors.OnAccent))
                    g.FillEllipse(rim, LogicalToDeviceUnits(6) - halo, (Height - d) / 2 - halo,
                        d + halo * 2, d + halo * 2);
            }
            DrawFilter(g);
            int end = FilterWidth > 0 ? FilterRight - FilterWidth : Width - Padding.Right;
            var text = Rectangle.FromLTRB(Padding.Left, 0, end, Height);
            var close = CloseBox;
            if (!close.IsEmpty)
            {
                text.Width = Math.Max(0, close.Left - FilterWidth - text.Left);
                bool over = hot && hoverClose;
                if (over) Chrome.Fill(g, close, ExplorerColors.ErrorInk, LogicalToDeviceUnits(4));
                int x = close.Left + close.Width / 2, y = close.Top + close.Height / 2;
                int r = LogicalToDeviceUnits(4);
                var state = g.Save();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(over && !SystemInformation.HighContrast ? Color.White : ForeColor,
                    Math.Max(1.3f, LogicalToDeviceUnits(1))))
                {
                    g.DrawLine(pen, x-r, y-r, x+r, y+r);
                    g.DrawLine(pen, x-r, y+r, x+r, y-r);
                }
                g.Restore(state);
            }
            int marker = tab != null && tab.TabColor != 0 ? LogicalToDeviceUnits(13) : 0;
            if (marker > 0)
            {
                int diameter = LogicalToDeviceUnits(9);
                TabPalette.Dot(g, new Rectangle(LogicalToDeviceUnits(6), (Height - diameter) / 2,
                    diameter, diameter), tab.TabColor);
            }
            if (tab != null && tab.Pinned)
            {
                int side = LogicalToDeviceUnits(12);
                var state = g.Save();
                g.TranslateTransform(marker + LogicalToDeviceUnits(4), (Height - side) / 2);
                g.ScaleTransform(side / 16f, side / 16f);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(ForeColor, 1.6f))
                {
                    pen.LineJoin = LineJoin.Round;
                    g.DrawPolygon(pen, new Point[] { new Point(8,2), new Point(14,8), new Point(12,9),
                        new Point(10,8), new Point(7,11), new Point(4,8), new Point(7,5), new Point(6,3) });
                    g.DrawLine(pen, 5, 10, 2, 14);
                }
                g.Restore(state);
            }
            if (Current && !Operating && fill != ExplorerColors.Drop)
            {
                int line = LogicalToDeviceUnits(2);
                using (var brush = new SolidBrush(ExplorerColors.Accent))
                    g.FillRectangle(brush, line, Height-line, Width-2*line, line);
            }
            TextRenderer.DrawText(g, CaptionFor(g, text.Width), Font, text, ForeColor, TextFormatFlags.VerticalCenter |
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding |
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if (InsertEdge != 0)
            {
                int w = LogicalToDeviceUnits(3);
                using (var edge = new SolidBrush(ExplorerColors.Accent))
                    g.FillRectangle(edge, InsertEdge < 0 ? 0 : Width - w, 0, w, Height);
            }
            if (Focused && ShowFocusCues || (SystemInformation.HighContrast && Current))
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2), ForeColor, fill);
        }
    }
}
