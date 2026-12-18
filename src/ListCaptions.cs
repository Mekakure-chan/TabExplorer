using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class Entry
    {
        // The native icon view scrolls the full focused label into view even when
        // the custom painter draws a single line. Give both the same fitted text.
        int labelWidth, labelDpi;
        string label;
        Font labelFont;
        internal string VisibleName(FileList list, int width)
        {
            if (width <= 0) return Caption;
            if (label != null && labelWidth == width && labelDpi == list.DeviceDpi && labelFont == list.Font)
                return label;
            labelWidth = width;
            labelDpi = list.DeviceDpi;
            labelFont = list.Font;
            return label = FitName(Caption, labelFont, width);
        }
        internal static string FitName(string text, Font font, int width, bool noPadding = false)
        {
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            if (noPadding) flags |= TextFormatFlags.NoPadding;
            if (TextRenderer.MeasureText(text, font, System.Drawing.Size.Empty, flags).Width <= width) return text;
            // Keep the sequence number next to the extension. Avoid breaking a
            // surrogate pair or detaching a combining mark at either cut.
            int[] starts = StringInfo.ParseCombiningCharacters(text);
            int suffix = Math.Min(9, starts.Length - 1);
            // Prefer a clean boundary such as "_001.png" or "_第012回".
            for (int n = 5; n <= suffix; n++)
            {
                char c = text[starts[starts.Length - n]];
                if (c == '_' || c == '-' || c == ' ') { suffix = n; break; }
            }
            int lo = 1, hi = starts.Length - 1;
            string best = "…";
            while (lo <= hi)
            {
                int count = (lo + hi) / 2;
                int tail = Math.Min(suffix, Math.Max(1, count - 1));
                string value = text.Substring(0, starts[count - tail]) + "…" +
                               text.Substring(starts[starts.Length - tail]);
                if (TextRenderer.MeasureText(value, font, System.Drawing.Size.Empty, flags).Width <= width)
                {
                    best = value;
                    lo = count + 1;
                }
                else hi = count - 1;
            }
            return best;
        }
        public bool CaptionClipped(FileList list)
        {
            return VisibleName(list, list.ThumbnailLabelWidth) != Caption;
        }
    }
    sealed partial class FileList
    {
        internal int ThumbnailLabelWidth { get { return ThumbnailPitch - LogicalToDeviceUnits(12); } }
    }
}
