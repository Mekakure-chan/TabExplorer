using System;
using System.Drawing;

namespace TabExplorer
{
    // Layout numbers are persisted in session.xml. Slots 1 and 2 stay on their
    // respective sides when the lower pane switches columns.
    internal struct PaneLayout
    {
        internal const int SplitLeft = 5, SplitRight = 6;
        internal static int VisibleCount(int mode)
        {
            switch (mode)
            {
                case 1: return 1;
                case 2: case 3: return 2;
                case SplitLeft: case SplitRight: return 3;
                case 4: return 4;
                default: return 0;
            }
        }

        internal readonly Rectangle Vertical, Horizontal;
        internal readonly int Count;
        readonly int mode, width, height;

        internal PaneLayout(int mode, int width, int height, int gap, double across, double down)
        {
            this.mode = mode;
            this.width = width;
            this.height = height;
            Count = VisibleCount(mode);
            bool columns = mode == 2 || Count >= 3;
            bool rows = mode == 3 || Count >= 3;
            int dx = columns ? Math.Min(width, gap) : 0, dy = rows ? Math.Min(height, gap) : 0;
            int x = columns ? (int)((width - dx) * across) : width;
            int y = rows ? (int)((height - dy) * down) : height;
            Vertical = new Rectangle(x, 0, dx, height);
            Horizontal = Rectangle.FromLTRB(mode == SplitRight ? x + dx : 0, y,
                                            mode == SplitLeft ? x : width, y + dy);
        }

        internal Rectangle Bounds(int index)
        {
            bool right = mode != 3 && (index == 1 || index == 3 || (index == 2 && mode == SplitRight));
            bool bottom = index >= 2 || (mode == 3 && index == 1);
            bool fullHeight = right ? mode == SplitLeft : mode == SplitRight;
            return Rectangle.FromLTRB(right ? Vertical.Right : 0, bottom ? Horizontal.Bottom : 0,
                                       right ? width : Vertical.Left, bottom || fullHeight ? height : Horizontal.Top);
        }
    }
}
