using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class FolderButton
    {
        internal Action ClearFilter;
        internal string FilterText { get; private set; }
        internal int PreferredFilterWidth { get; private set; }
        // Keep the wrap calculation independent of the current pane size.
        // A compact badge shows a funnel instead of an unreadable fragment.
        internal bool CompactFilter;
        internal int FilterWidth
        {
            get
            {
                if (CompactFilter && PreferredFilterWidth > 0 && Width >= Padding.Left + LogicalToDeviceUnits(82)) return LogicalToDeviceUnits(42);
                if (PreferredFilterWidth == 0 || Width >= PreferredTabWidth) return PreferredFilterWidth;
                int room = Width - Padding.Left;
                int available = room - LogicalToDeviceUnits(76); // title and close target
                if (available >= PreferredFilterWidth) return PreferredFilterWidth;
                if (available >= LogicalToDeviceUnits(66)) return available;
                if (room >= LogicalToDeviceUnits(82)) return LogicalToDeviceUnits(42);
                return room >= LogicalToDeviceUnits(45) ? LogicalToDeviceUnits(23) : 0;
            }
        }
        internal int FilterRight { get { return CloseBox.IsEmpty ? Width : CloseBox.Left; } }
        bool ShowReset { get { return Current && FilterWidth >= LogicalToDeviceUnits(42); } }
        sealed class ClearTabFilter : Button
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                bool hot = ClientRectangle.Contains(PointToClient(MousePosition));
                e.Graphics.Clear(Parent.BackColor);
                Chrome.Fill(e.Graphics, ClientRectangle, hot ? FlatAppearance.MouseOverBackColor : BackColor,
                    LogicalToDeviceUnits(4));
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
        }
        Button reset;

        // The badge stays with its tab. Reserve the same space for the reset
        // button and the inactive funnel so that switching tabs never moves them.
        internal void SetFilter(string value, Font emphasis)
        {
            FilterText = value ?? "";
            PreferredFilterWidth = 0;
            if (FilterText.Length == 0) return;
            int width = TextRenderer.MeasureText(FilterText, emphasis, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
            PreferredFilterWidth = Math.Min(LogicalToDeviceUnits(104), width + LogicalToDeviceUnits(48));
            if (reset == null)
            {
                reset = new ClearTabFilter { Text = "解除", FlatStyle = FlatStyle.Flat, TabStop = false,
                    Visible = false, AccessibleName = "絞り込み解除", Cursor = Cursors.Hand };
                reset.FlatAppearance.BorderSize = 0;
                reset.Click += (s,e) => { if (Current && ClearFilter != null) ClearFilter(); };
                Controls.Add(reset);
            }
            reset.AccessibleDescription = FilterText;
        }

        internal void PlaceFilterReset()
        {
            if (reset == null) return;
            int height = Math.Min(Height, Math.Max(Font.Height + 4, LogicalToDeviceUnits(22)));
            int side = LogicalToDeviceUnits(38);
            reset.SetBounds(FilterRight - side - LogicalToDeviceUnits(4), (Height - height) / 2, side, height);
            reset.BackColor = ExplorerColors.Selected;
            reset.ForeColor = ExplorerColors.Ink;
            reset.FlatAppearance.MouseOverBackColor = ExplorerColors.Line;
            reset.Visible = ShowReset;
        }

        void DrawFilter(Graphics g)
        {
            if (FilterWidth == 0) return;
            int h = Math.Min(Height - LogicalToDeviceUnits(6), Math.Max(Font.Height + 2, LogicalToDeviceUnits(20)));
            var badge = new Rectangle(FilterRight - FilterWidth, (Height - h) / 2,
                FilterWidth - LogicalToDeviceUnits(3), h);
            Chrome.Fill(g, badge, Current ? ExplorerColors.Selected : ExplorerColors.Surface, LogicalToDeviceUnits(5));
            bool compact = FilterWidth <= LogicalToDeviceUnits(42) || (ShowReset && FilterWidth < LogicalToDeviceUnits(66));
            if (compact && ShowReset) return;
            if (!compact)
            {
                var label = Rectangle.FromLTRB(badge.Left + LogicalToDeviceUnits(5), badge.Top,
                    badge.Right - LogicalToDeviceUnits(ShowReset ? 40 : 20), badge.Bottom);
                TextRenderer.DrawText(g, FilterText, Font, label, ExplorerColors.Ink,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.HorizontalCenter);
                if (ShowReset) return;
            }
            var state = g.Save();
            int x = compact ? badge.Left + (badge.Width - LogicalToDeviceUnits(11)) / 2
                            : badge.Right - LogicalToDeviceUnits(16);
            g.TranslateTransform(x, Height / 2 - LogicalToDeviceUnits(5));
            float scale = LogicalToDeviceUnits(11) / 12f;
            g.ScaleTransform(scale, scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(ExplorerColors.SecondaryInk))
                g.FillPolygon(brush, new[] { new Point(0,0), new Point(12,0), new Point(7,6),
                    new Point(7,10), new Point(5,12), new Point(5,6) });
            g.Restore(state);
        }
    }
}
