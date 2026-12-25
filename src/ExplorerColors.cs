using System.Drawing;
using System.Windows.Forms;

namespace TabExplorer
{
    static class ExplorerColors
    {
        static Color Choose(int rgb, Color contrast)
        {
            return SystemInformation.HighContrast ? contrast : Color.FromArgb(255, Color.FromArgb(rgb));
        }
        public static Color Toolbar { get { return Choose(0xFBFBFD, SystemColors.Window); } }
        public static Color ToolbarText { get { return Choose(0x181E28, SystemColors.WindowText); } }
        public static Color ToolbarMuted { get { return Choose(0x858D9B, SystemColors.GrayText); } }
        public static Color ToolbarHover { get { return Choose(0xE7EDF6, SystemColors.Highlight); } }
        public static Color Field { get { return Choose(0xFFFFFF, SystemColors.Window); } }
        public static Color Badge { get { return Choose(0xE6F0FF, SystemColors.Highlight); } }
        public static Color BadgeInk { get { return Choose(0x064DAD, SystemColors.HighlightText); } }
        public static Color Matte { get { return Choose(0xFFFFFF, SystemColors.Window); } }
        public static Color Accent { get { return Choose(0x075AD3, SystemColors.Highlight); } }
        public static Color OnAccent { get { return Choose(0xFFFFFF, SystemColors.HighlightText); } }
        public static Color Ink { get { return Choose(0x141923, SystemColors.WindowText); } }
        public static Color ErrorInk { get { return Choose(0xAC2922, SystemColors.WindowText); } }
        public static Color SecondaryInk { get { return Choose(0x384252, SystemColors.WindowText); } }
        public static Color Surface { get { return Choose(0xFFFFFF, SystemColors.Window); } }
        public static Color CurrentTab { get { return Choose(0xC9E3FF, SystemColors.Window); } }
        public static Color CurrentTabInk { get { return Choose(0x093D80, SystemColors.WindowText); } }
        public static Color TabEdge { get { return Choose(0x96A9C1, SystemColors.WindowText); } }
        public static Color ActiveRail { get { return Choose(0xE4EEFC, SystemColors.Window); } }
        public static Color Rail { get { return Choose(0xEEF0F4, SystemColors.Window); } }
        public static Color Heading { get { return Choose(0xF6F8FB, SystemColors.Window); } }
        public static Color Line { get { return Choose(0xC7CDD7, SystemColors.WindowFrame); } }
        public static Color Selected { get { return Choose(0xD9EBFF, SystemColors.Window); } }
        public static Color DropEdge { get { return Choose(0xA86212, SystemColors.Highlight); } }
        public static Color Drop { get { return Choose(0xFFE291, SystemColors.Highlight); } }
        public static Color OnDrop { get { return Choose(0x332600, SystemColors.HighlightText); } }
    }
}
