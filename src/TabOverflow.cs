using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class Pane
    {
        // Siblings of the scroller stay put even when the first row leaves the viewport.
        readonly Button fixedAdd = new StripCommand(false, "新しいタブ");
        readonly StripCommand tabList = new StripCommand(true, "この枠のタブ一覧");
        bool fittingTabs;
        sealed class StripCommand : Button
        {
            readonly bool list;
            internal int Count;
            public StripCommand(bool list, string name)
            {
                this.list = list;
                AccessibleName = name;
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                TabStop = false;
                Visible = false;
                Cursor = Cursors.Hand;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                int x = Width / 2, y = Height / 2, r = LogicalToDeviceUnits(5);
                using (var pen = new Pen(ForeColor, Math.Max(1.6f, LogicalToDeviceUnits(2))))
                {
                    if (list)
                    {
                        if (Count > 0)
                        {
                            int span = LogicalToDeviceUnits(14);
                            TextRenderer.DrawText(e.Graphics, Count > 99 ? "99+" : Count.ToString(), Font,
                                new Rectangle(0,0,Width-span,Height), ForeColor, TextFormatFlags.HorizontalCenter |
                                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);
                            x = Width - span / 2;
                            r = LogicalToDeviceUnits(4);
                        }
                        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        e.Graphics.DrawLines(pen, new[]{new Point(x-r,y-r/2),new Point(x,y+r/2),new Point(x+r,y-r/2)});
                    }
                    else
                    {
                        e.Graphics.DrawLine(pen,x-r,y,x+r,y);
                        e.Graphics.DrawLine(pen,x,y-r,x,y+r);
                    }
                }
            }
        }
        void ColorOverflowTools()
        {
            foreach (var b in new[]{fixedAdd,tabList})
            {
                b.BackColor = ExplorerColors.Surface;
                b.ForeColor = ExplorerColors.BadgeInk;
                b.FlatAppearance.MouseOverBackColor = ExplorerColors.Selected;
                b.FlatAppearance.MouseDownBackColor = ExplorerColors.Line;
                b.FlatAppearance.BorderSize = SystemInformation.HighContrast ? 1 : 0;
            }
        }
        void InstallOverflowTools()
        {
            Controls.Add(fixedAdd);
            Controls.Add(tabList);
            fixedAdd.BringToFront();
            tabList.BringToFront();
            RegisterTabTarget(fixedAdd);
            fixedAdd.Click += (s,e) => { host.ActivatePane(this); AddTab(Tab.Path, true); };
            tabList.Click += (s,e) => ShowPaneTabs();
            paths.SetToolTip(fixedAdd,"このフォルダーを新しいタブで開く  Ctrl+T");
            paths.SetToolTip(tabList,"この枠のタブを一覧から選ぶ");
        }
        internal static string ShortLabel(string value, int length)
        {
            if (value.Length <= length) return value;
            if (Char.IsHighSurrogate(value[length-1])) length--;
            return value.Substring(0,length) + "…";
        }
        void ShowPaneTabs()
        {
            host.ActivatePane(this);
            var menu = host.CreatePopupMenu();
            menu.Font = Font;
            menu.ShowImageMargin = false;
            menu.ShowCheckMargin = true;
            var locations = TabSearch.LocationLabels(new[]{this});
            var names = State.Tabs.ToLookup(t => t.Title, StringComparer.OrdinalIgnoreCase);
            int limit = Math.Max(100, Screen.FromControl(tabList).WorkingArea.Width - LogicalToDeviceUnits(170));
            int slot = 0;
            foreach (var tab in State.Tabs)
            {
                slot++;
                string caption = ShortLabel(tab.Title, 32);
                if (names[tab.Title].Count() > 1)
                    caption += "　—　" + ShortLabel(locations[tab], 22);
                string extra = String.IsNullOrEmpty(tab.Filter) ? "" : "　[" + ShortLabel(tab.Filter, 14) + "]";
                string hint = tab.Pinned ? "ピン留め" : "";
                int key = slot <= 8 ? slot : slot == State.Tabs.Count ? 9 : 0;
                if (key > 0) hint += (hint == "" ? "" : "　") + "Ctrl+" + key;
                string label = caption + extra;
                while (label.Length > 2 && TextRenderer.MeasureText(label, Font).Width > limit)
                    label = ShortLabel(label, label.Length - 2);
                var item = new ToolStripMenuItem(label.Replace("&","&&")) {
                    Checked = tab == Tab, ToolTipText = tab.Path + (extra.Length == 0 ? "" : "\n絞り込み　" + tab.Filter), ShortcutKeyDisplayString = hint,
                    BackColor = TabPalette.Fill(tab.TabColor, ExplorerColors.Surface), ForeColor = ExplorerColors.Ink
                };
                item.Click += (s,e) => { if (State.Tabs.Contains(tab)) SelectTab(tab); };
                menu.Items.Add(item);
            }
            menu.Show(tabList,new Point(tabList.Width, tabList.Height),ToolStripDropDownDirection.BelowLeft);
        }
        void FitStrip()
        {
            if (fittingTabs || strip.Width <= 60 || IsDisposed || Disposing) return;
            fittingTabs = true;
            try
            {
                int row = addTab.Height + addTab.Margin.Vertical;
                strip.RowHeight = row;
                int space = ClientSize.Height - Padding.Vertical - (Status.Visible ? Status.Height : 0);
                int maxRows = Math.Max(1, Math.Min(4, (space * 2 / 5 - strip.Padding.Vertical) / row));
                int gap = LogicalToDeviceUnits(3), side = LogicalToDeviceUnits(38);
                int width = strip.Width - 2 * gap;
                var buttons = strip.Controls.OfType<FolderButton>().ToArray();
                // Measure against the unclipped strip, not the previous layout's scrollbar.
                int plus = LogicalToDeviceUnits(30);
                bool hasRoom = width >= LogicalToDeviceUnits(172);
                bool fixedTools = hasRoom && buttons.Length >= 8;
                bool horizontal = maxRows == 1;
                int reserve = fixedTools ? side + gap + (horizontal ? plus + gap : 0) : 0;
                int[] widths = new int[buttons.Length];
                int used = 0;
                int fitWidth = Int32.MaxValue;
                Func<bool, bool, int> measure = (compact, funnels) => {
                    int available = width - reserve;
                    int rowsNeeded = 1;
                    used = 0;
                    for (int i = 0; i < buttons.Length; i++)
                    {
                        var b = buttons[i];
                        int body = b.PreferredTabWidth - b.PreferredFilterWidth;
                        if (compact)
                        {
                            int cap = Math.Min(LogicalToDeviceUnits(91) + b.Padding.Left, fitWidth);
                            body = Math.Min(body, Math.Max(LogicalToDeviceUnits(76) + b.Padding.Left, cap));
                        }
                        int badge = funnels ? Math.Min(b.PreferredFilterWidth, LogicalToDeviceUnits(42)) : b.PreferredFilterWidth;
                        widths[i] = body + badge;
                        int w = widths[i] + b.Margin.Horizontal;
                        if (used > 0 && used + w > available) { rowsNeeded++; used = 0; }
                        used += w;
                    }
                    if (!fixedTools && used + plus > width) rowsNeeded++;
                    return rowsNeeded;
                };
                int lines = measure(false, false);
                bool compactFilters = false;
                if (lines > maxRows && hasRoom)
                {
                    fixedTools = true;
                    reserve = side + gap + (horizontal ? plus + gap : 0);
                    lines = measure(true, false);
                    if (lines > maxRows)
                    {
                        int folded = measure(true, true);
                        // Don't sacrifice filter details unless this actually frees a row.
                        compactFilters = folded < lines;
                        lines = compactFilters ? folded : measure(true, false);
                    }
                    if (lines > maxRows && buttons.Length > 0)
                    {
                        // Avoid a scrollbar for a single extra tab if equal columns fit with readable titles.
                        int columns = (buttons.Length + maxRows - 1) / maxRows;
                        int cell = (width - reserve) / columns;
                        if (cell >= LogicalToDeviceUnits(82))
                        {
                            fitWidth = cell;
                            lines = measure(true, compactFilters);
                        }
                    }
                }
                if (fixedTools && !horizontal && lines == 1 && used + side + gap + plus + gap <= width)
                {
                    horizontal = true;
                    reserve = side + gap + plus + gap;
                }
                bool full = lines == 1 && buttons.Length <= 3 && used + LogicalToDeviceUnits(108) <= width;
                int limit = Math.Max(1, width - reserve -
                    (lines > maxRows ? SystemInformation.VerticalScrollBarWidth : 0));
                strip.SuspendLayout();
                try
                {
                    // If the rows fit, an old vertical scrollbar can steal enough
                    // width to force a second wrap before our explicit row break.
                    bool scroll = lines > maxRows;
                    if (strip.AutoScroll != scroll) strip.AutoScroll = scroll;
                    var pad = strip.Padding;
                    pad.Left = gap;
                    pad.Right = reserve + gap;
                    if (strip.Padding != pad) strip.Padding = pad;
                    addTab.Visible = !fixedTools;
                    string label = full ? "＋ 新しいタブ" : "+";
                    if (addTab.Text != label) addTab.Text = label;
                    addTab.Width = full ? LogicalToDeviceUnits(108) : plus;
                    // AutoScroll can retain the old, wide display rectangle across a resize
                    // or session restore. Break rows against the actual viewport instead.
                    used = 0;
                    for (int i = 0; i < buttons.Length; i++)
                    {
                        var b = buttons[i];
                        b.CompactFilter = compactFilters;
                        int w = Math.Min(widths[i], limit);
                        if (b.Width != w) b.Width = w;
                        b.PlaceFilterReset();
                        used += w + b.Margin.Horizontal;
                        int next = i + 1 < buttons.Length ? Math.Min(widths[i+1], limit)
                            + buttons[i+1].Margin.Horizontal : (fixedTools ? 0 : addTab.Width);
                        bool wrap = used + next > limit;
                        if (strip.GetFlowBreak(b) != wrap) strip.SetFlowBreak(b, wrap);
                        if (wrap) used = 0;
                    }
                    strip.Height = Math.Min(lines, maxRows)*row + strip.Padding.Vertical;
                }
                finally { strip.ResumeLayout(true); }
                if (strip.AutoScroll && strip.HorizontalScroll.Visible)
                {
                    // Discard stale horizontal extent after a very large reduction in width.
                    strip.AutoScroll = false;
                    strip.PerformLayout();
                    strip.AutoScroll = true;
                    strip.PerformLayout();
                }
                int x = strip.Left + strip.ClientSize.Width - side - gap;
                int y = strip.Top + strip.Padding.Top + addTab.Margin.Top;
                fixedAdd.SetBounds(horizontal ? x - plus - gap : x, y, horizontal ? plus : side, addTab.Height);
                tabList.SetBounds(x, horizontal ? y : y+row, side, addTab.Height);
                fixedAdd.Visible = fixedTools;
                tabList.Visible = fixedTools && (horizontal || lines > 1);
                if (tabList.Count != buttons.Length)
                {
                    tabList.Count = buttons.Length;
                    tabList.AccessibleDescription = buttons.Length + " タブ";
                    paths.SetToolTip(tabList, "この枠のタブ一覧　" + buttons.Length + " 件");
                    tabList.Invalidate();
                }
            }
            finally { fittingTabs = false; }
        }
    }
}
