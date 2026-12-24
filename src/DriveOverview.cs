using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        readonly Button driveListButton = new Button { Text = "ドライブ容量", AccessibleName = "ドライブ容量",
            FlatStyle = FlatStyle.Flat, Dock = DockStyle.Right, TabStop = false };
        DriveOverview overview;
        bool restoreExpanded;

        void ToggleDriveList()
        {
            if (Active == null || closing || MovingTab != null || dropPane != null ||
                Active.EditingName || Active.EditingFolder) return;
            if (overview != null)
            {
                HideDriveList();
                Place();
                Active.FocusFiles();
                return;
            }
            FlushFilter();
            SyncLetters();
            restoreExpanded = expanded != null;
            expanded = Active;
            overview = new DriveOverview(this);
            area.Controls.Add(overview);
            Place();
            UpdateLetterWatch();
            RefreshSummary();
            overview.Sync(knownLetters);
            overview.FocusCurrent();
        }

        void HideDriveList()
        {
            if (overview == null) return;
            var panel = overview;
            overview = null;
            expanded = restoreExpanded ? Active : null;
            panel.Dispose();
            UpdateLetterWatch();
        }

        void OpenDriveTab(string root)
        {
            if (overview == null || (LetterMask() & LetterBit(root)) == 0 ||
                (removedMedia & LetterBit(root)) != 0 || Active == null) return;
            HideDriveList();
            Place();
            FlushFilter();
            if (String.Equals(Active.Tab.Path, root, StringComparison.OrdinalIgnoreCase)) Active.FocusFiles();
            else Active.AddTab(root, false);
        }

        sealed class DriveOverview : Panel
        {
            readonly MainWindow host;
            readonly Panel list = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            readonly Panel header = new Panel { Dock = DockStyle.Top };
            readonly Label title = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            readonly Button refresh = new Button { Text = "更新", AccessibleName = "ドライブの容量を更新" };
            readonly Button close = new Button { Text = "×", AccessibleName = "ドライブ容量を閉じる" };
            readonly Dictionary<string,DriveRow> rows = new Dictionary<string,DriveRow>(StringComparer.OrdinalIgnoreCase);
            string current;
            int request;
            async void RefreshHealth()
            {
                int id=++request;
                foreach(var row in rows.Values)row.SetHealth(null,true);
                var values=await DriveHealth.Read();
                if(IsDisposed || Disposing || id!=request || host.overview!=this)return;
                foreach(var pair in rows)
                {
                    DriveHealth health=null;
                    if(values!=null)values.TryGetValue(pair.Key,out health);
                    pair.Value.SetHealth(health,false);
                }
            }
            public DriveOverview(MainWindow owner)
            {
                host = owner;
                AccessibleName = "ドライブの容量";
                Font = owner.Font;
                Padding = new Padding(1,0,0,0);
                BackColor = ExplorerColors.Line;
                list.BackColor = ExplorerColors.Surface;
                header.BackColor = ExplorerColors.Heading;
                header.Height = owner.LogicalToDeviceUnits(44);
                title.Font = owner.Emphasis;
                title.ForeColor = ExplorerColors.Ink;
                title.Padding = new Padding(owner.LogicalToDeviceUnits(16),0,0,0);
                header.Controls.Add(title);
                foreach (var b in new[] { refresh, close })
                {
                    b.Dock = DockStyle.Right;
                    b.Width = owner.LogicalToDeviceUnits(b == close ? 44 : 66);
                    b.FlatStyle = FlatStyle.Flat;
                    b.FlatAppearance.BorderSize = 0;
                    b.ForeColor = b == close ? ExplorerColors.SecondaryInk : ExplorerColors.Accent;
                    b.FlatAppearance.MouseOverBackColor = ExplorerColors.Selected;
                    header.Controls.Add(b);
                }
                close.Click += (s,e) => host.ToggleDriveList();
                refresh.Click += (s,e) => RefreshValues();
                Controls.Add(list);
                Controls.Add(header);
            }
            internal void FocusCurrent()
            {
                DriveRow row;
                if (!rows.TryGetValue(current, out row) || !row.Enabled)
                    row = rows.Values.FirstOrDefault(r => r.Enabled);
                if (row != null) row.Focus();
                else refresh.Focus();
            }
            internal bool HandleKey(Keys key)
            {
                if (key == Keys.F5) { RefreshValues(); return true; }
                if (key == Keys.Enter)
                {
                    var button = rows.Values.FirstOrDefault(r => r.Focused);
                    if (button == null) return false;
                    button.PerformClick();
                    return true;
                }
                if (key != Keys.Up && key != Keys.Down && key != Keys.Home && key != Keys.End &&
                    key != Keys.PageUp && key != Keys.PageDown) return false;
                var options = rows.Values.Where(r => r.Enabled).OrderBy(r => r.TabIndex).ToList();
                if (options.Count == 0) return true;
                int index = options.FindIndex(r => r.Focused);
                int page = Math.Max(1, list.ClientSize.Height / options[0].Height);
                if (key == Keys.Home) index = 0;
                else if (key == Keys.End) index = options.Count-1;
                else index += key == Keys.PageUp ? -page : key == Keys.PageDown ? page : key == Keys.Up ? -1 : 1;
                var next = options[Math.Max(0,Math.Min(index,options.Count-1))];
                next.Focus();
                list.ScrollControlIntoView(next);
                return true;
            }
            internal void Highlight(string root)
            {
                if (current == root) return;
                current = root;
                foreach (var pair in rows) pair.Value.MarkCurrent(pair.Key == root);
            }
            internal void RefreshValues()
            {
                string[] before = rows.Keys.ToArray();
                int previous=request;
                host.SyncLetters();
                if(previous==request)RefreshHealth();
                foreach (string root in before)
                    if (rows.ContainsKey(root)) host.QuerySpace(root, true);
            }
            internal void Sync(uint mask)
            {
                bool refocus = rows.Any(p => p.Value.Focused && (mask & LetterBit(p.Key)) == 0);
                list.SuspendLayout();
                try
                {
                    foreach (var key in rows.Keys.Where(k => (mask & LetterBit(k)) == 0).ToArray())
                    {
                        rows[key].Dispose();
                        rows.Remove(key);
                    }
                    current = DriveRoot(host.Active);
                    for (int i = 0; i < 26; i++)
                    {
                        if ((mask & (1u << i)) == 0) continue;
                        string root = (char)('A'+i) + @":\";
                        DriveRow row;
                        if (!rows.TryGetValue(root, out row))
                        {
                            row = new DriveRow(host, root) { TabIndex = i };
                            rows.Add(root, row);
                            list.Controls.Add(row);
                            Space sample;
                            host.volumes.TryGetValue(root, out sample);
                            row.UpdateValue(sample);
                            host.QuerySpace(root, false);
                        }
                        row.MarkCurrent(root == current);
                        row.BringToFront();
                    }
                    title.Text = "ドライブ容量　" + rows.Count + " 件";
                }
                finally { list.ResumeLayout(); }
                RefreshHealth();
                if (refocus) FocusCurrent();
            }
            internal void Report(string root, Space sample)
            {
                DriveRow row;
                if (rows.TryGetValue(root, out row)) row.UpdateValue(sample);
            }
        }

        sealed class DriveRow : Button
        {
            readonly MainWindow host;
            readonly string root;
            bool current;
            Space sample;
            DriveHealth health;
            bool checking;
            internal void SetHealth(DriveHealth data,bool loading)
            {
                health=data;checking=loading;UpdateValue(sample);
            }
            string HealthText(Space value)
            {
                if(value==null || value.Free==null || (value.Type!=DriveType.Fixed && value.Type!=DriveType.Removable))return "";
                return "健康状態　"+(checking?"確認中…":health==null?"取得不可":health.State+health.Detail);
            }
            int D(int n) { return LogicalToDeviceUnits(n); }
            public DriveRow(MainWindow owner, string drive)
            {
                host = owner;
                root = drive;
                Dock = DockStyle.Top;
                Height = Math.Max(owner.LogicalToDeviceUnits(84), owner.Font.Height * 3 + owner.LogicalToDeviceUnits(28));
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                Cursor = Cursors.Hand;
                BackColor = ExplorerColors.Surface;
                AccessibleName = drive + " を新しいタブで開く";
                SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
                Click += (s,e) => host.OpenDriveTab(root);
            }
            internal void MarkCurrent(bool active)
            {
                if (current == active) return;
                current = active;
                Invalidate();
            }
            internal void UpdateValue(Space value)
            {
                sample = value;
                if (value != null)
                {
                    Height = value.Free == null || value.DiscSizeOnly ? Math.Max(D(46), Font.Height+D(18)) :
                        Math.Max(D(84), Font.Height*3+D(28)) + (HealthText(value)==""?0:Font.Height+D(4));
                    Enabled = value.Free != null || (value.Type != DriveType.CDRom && value.Type != DriveType.Removable &&
                        value.Unavailable != "取り外し済み");
                }
                string healthText=HealthText(value);
                AccessibleDescription = SpaceInfo(value) + (healthText==""?"":"　"+healthText) +
                    (value != null && value.Free != null && !value.DiscSizeOnly ? "　使用率 " + value.Percent + "%" : "");
                Invalidate();
            }
            static string Kind(DriveType type)
            {
                switch (type)
                {
                    case DriveType.Fixed: return "ローカル ディスク";
                    case DriveType.Network: return "ネットワーク";
                    case DriveType.Removable: return "リムーバブル";
                    case DriveType.CDRom: return "光学ドライブ";
                    case DriveType.Ram: return "RAM ディスク";
                    default: return "";
                }
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                bool hot = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
                bool contrast = SystemInformation.HighContrast && (hot || current);
                var ink = contrast ? ExplorerColors.OnAccent : ExplorerColors.Ink;
                var muted = contrast ? ink : ExplorerColors.SecondaryInk;
                var accent = contrast ? ink : ExplorerColors.Accent;
                var bg = contrast ? ExplorerColors.Accent : hot ? ExplorerColors.ToolbarHover :
                    current ? ExplorerColors.ActiveRail : ExplorerColors.Surface;
                g.Clear(bg);
                int margin = D(16), left = margin, right = Width-margin;
                int line = Font.Height + D(4), y = (Height-2*line-D(18))/2;
                using (var pen = new Pen(ExplorerColors.Rail))
                    g.DrawLine(pen, 0, Height-1, Width, Height-1);
                if (current) using (var fill = new SolidBrush(accent)) g.FillRectangle(fill, 0, D(8), D(3), Height-D(16));
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
                var value = sample;
                bool showMeter = value != null && value.Free != null && !value.DiscSizeOnly;
                string status=HealthText(value);
                if(status!="")y-=line/2;
                if (!showMeter) y = (Height-line)/2;
                var first = new Rectangle(left, y, right-left, line);
                string free = showMeter ? value.CapacityLabel : SpaceInfo(value);
                int freeWidth = TextRenderer.MeasureText(g,free,host.Emphasis,Size.Empty,flags).Width + D(6);
                var meter = showMeter && value.Low ? ExplorerColors.ErrorInk : ExplorerColors.Accent;
                if (contrast) meter = ink;
                TextRenderer.DrawText(g, free, host.Emphasis, first, showMeter ? meter : muted, flags | TextFormatFlags.Right);
                var name = first;
                int icon = first.Width >= D(310) ? D(26) : 0;
                if (icon > 0)
                {
                    var mark = current ? accent : muted;
                    int t = y+(line-D(14))/2;
                    using (var pen = new Pen(mark, Math.Max(1,D(1))))
                    {
                        if (value != null && value.Type == DriveType.CDRom)
                        {
                            g.DrawEllipse(pen,left+D(2),t,D(14),D(14));
                            g.DrawEllipse(pen,left+D(7),t+D(5),D(4),D(4));
                        }
                        else
                        {
                            g.DrawRectangle(pen,left,t+D(7),D(17),D(6));
                            g.DrawLines(pen,new[]{new Point(left,t+D(7)),new Point(left+D(3),t),
                                new Point(left+D(14),t), new Point(left+D(17),t+D(7))});
                            g.DrawLine(pen,left+D(11),t+D(10),left+D(14),t+D(10));
                        }
                    }
                    name.X += icon;
                    name.Width -= icon;
                }
                TextRenderer.DrawText(g, root.Substring(0,2), host.Emphasis, name, ink, flags);
                string kind = value == null ? "" : Kind(value.Type);
                var desc = new Rectangle(name.X+D(30), y, Math.Max(0, name.Width-freeWidth-D(30)), line);
                if (desc.Width > D(40)) TextRenderer.DrawText(g, kind, Font, desc, muted, flags);
                int top = first.Bottom+D(6);
                if (showMeter)
                {
                    int h = D(7);
                    var track = new Rectangle(left, top, first.Width, h);
                    Chrome.Fill(g, track, SystemInformation.HighContrast ? SystemColors.GrayText : ExplorerColors.Line, h/2);
                    track.Width = (int)Math.Round(track.Width*value.Fraction);
                    Chrome.Fill(g, track, meter, h/2);
                    var detail = new Rectangle(left, top+h+D(5), first.Width, line);
                    TextRenderer.DrawText(g, "使用 " + value.Used + " / " + value.Total, Font, detail, muted, flags);
                    TextRenderer.DrawText(g, value.Percent + "%", Font, detail, muted, flags | TextFormatFlags.Right);
                }
                if(status!="")
                {
                    var box=new Rectangle(left,top+D(12)+line,first.Width,line);
                    var color=contrast?ink:health!=null && health.Alert?ExplorerColors.ErrorInk:ink;
                    TextRenderer.DrawText(g,status,health!=null && health.Alert?host.Emphasis:Font,box,color,flags);
                }
                if (Focused && (ShowFocusCues || !current)) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-D(4),-D(4)),ink,bg);
            }
        }
    }
}
