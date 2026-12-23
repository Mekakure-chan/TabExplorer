using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class FolderButton
    {
        internal string FilterText { get; private set; }
        internal int PreferredFilterWidth { get; private set; }
        // Keep the wrap calculation independent of the current pane size.
        // The narrow variant can also fit a short query or a trailing sequence number.
        string compactLabel, fittedLabel;
        int fittedWidth = -1;
        internal static string CompactQuery(string text)
        {
            if (text.Length <= 3) return text;
            int start = text.Length;
            while (start > 0 && Char.IsDigit(text[start - 1])) start--;
            return start > 0 && text.Length - start <= 3 ? text.Substring(start) : "";
        }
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
        // Keep the badge in the same place when the close button appears.
        internal int FilterRight { get { return CloseSlot.IsEmpty ? Width : CloseSlot.Left; } }

        internal void SetFilter(string value, Font emphasis)
        {
            FilterText = value ?? "";
            compactLabel = CompactQuery(FilterText);
            fittedWidth = -1;
            PreferredFilterWidth = 0;
            if (FilterText.Length == 0) return;
            int width = TextRenderer.MeasureText(FilterText, emphasis, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
            PreferredFilterWidth = Math.Min(LogicalToDeviceUnits(104), width + LogicalToDeviceUnits(28));
        }

        void DrawFilter(Graphics g)
        {
            if (FilterWidth == 0) return;
            int h = Math.Min(Height - LogicalToDeviceUnits(6), Math.Max(Font.Height + 2, LogicalToDeviceUnits(20)));
            var badge = new Rectangle(FilterRight - FilterWidth, (Height - h) / 2,
                FilterWidth - LogicalToDeviceUnits(3), h);
            Chrome.Fill(g, badge, Current ? ExplorerColors.Selected : ExplorerColors.Surface, LogicalToDeviceUnits(5));
            bool compact = FilterWidth <= LogicalToDeviceUnits(42);
            var label = Rectangle.FromLTRB(badge.Left + LogicalToDeviceUnits(3), badge.Top,
                badge.Right - LogicalToDeviceUnits(18), badge.Bottom);
            if (label.Width != fittedWidth)
            {
                fittedWidth = label.Width;
                fittedLabel = compact ? (compactLabel.Length > 0 && TextRenderer.MeasureText(g, compactLabel,
                    Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                    TextFormatFlags.SingleLine).Width <= label.Width ? compactLabel : "")
                    : Entry.FitName(FilterText, Font, label.Width, true);
            }
            if (!String.IsNullOrEmpty(fittedLabel))
            {
                TextRenderer.DrawText(g, fittedLabel, Font, label, ExplorerColors.Ink,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.HorizontalCenter);
            }
            var state = g.Save();
            int x = String.IsNullOrEmpty(fittedLabel) ? badge.Left + (badge.Width - LogicalToDeviceUnits(11)) / 2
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
