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
            readonly Button refresh = new Button { Text = "更新", AccessibleName = "容量と健康状態を更新（F5）" };
            readonly Button close = new Button { Text = "×", AccessibleName = "ドライブ容量を閉じる" };
            readonly Dictionary<string,DriveRow> rows = new Dictionary<string,DriveRow>(StringComparer.OrdinalIgnoreCase);
            string current;
            int request;
            readonly System.Diagnostics.Stopwatch lastRefresh=new System.Diagnostics.Stopwatch();
            async void RefreshHealth(bool refreshNow=false)
            {
                int id=++request;
                var read=DriveHealth.Read(refreshNow);
                if(!read.IsCompleted)foreach(var row in rows.Values)row.SetHealth(null,true);
                var values=await read;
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
                header.SizeChanged += (s,e) => UpdateHeader();
                close.Click += (s,e) => host.ToggleDriveList();
                refresh.Click += (s,e) => RefreshValues();
                Controls.Add(list);
                Controls.Add(header);
            }
            void UpdateHeader()
            {
                bool wide=header.Width>=host.LogicalToDeviceUnits(550);
                refresh.Width=host.LogicalToDeviceUnits(wide?90:66);
                refresh.Text=wide?"更新 (F5)":"更新";
                title.Text="ドライブ容量　"+rows.Count+" 件"+(wide?"　　 行をクリックして開く":"");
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
                if(lastRefresh.IsRunning && lastRefresh.ElapsedMilliseconds<2000)return;
                lastRefresh.Restart();
                string[] before = rows.Keys.ToArray();
                int previous=request;
                host.SyncLetters();
                if(previous==request)RefreshHealth(true);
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
                    UpdateHeader();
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
            string HealthLabel { get { return checking?"確認中…":health==null?"取得不可":health.State; } }
            string DiskText { get { return health!=null && health.DiskNumber>=0 ? "ディスク "+health.DiskNumber : ""; } }
            string HealthText(Space value)
            {
                if(value==null || value.Free==null || (value.Type!=DriveType.Fixed && value.Type!=DriveType.Removable))return "";
                return "健康状態　"+HealthLabel+(health==null?"":health.Detail)+(DiskText==""?"":"　"+DiskText);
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
            bool Stacked { get { return Width<D(550) && HealthText(sample)!=""; } }
            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                FitHeight();
            }
            void FitHeight()
            {
                if(sample==null)return;
                int line=Font.Height+D(4);
                int height=sample.Free==null || sample.DiscSizeOnly ? Math.Max(D(46),line+D(14)) :
                    Math.Max(D(84),line*2+D(40))+(Stacked?line+D(4):0);
                if(Height!=height)Height=height;
            }
            internal void UpdateValue(Space value)
            {
                sample = value;
                if (value != null)
                {
                    FitHeight();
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
            static int LabelWidth(Graphics g, string text, Font font, TextFormatFlags flags)
            {
                return TextRenderer.MeasureText(g,text,font,new Size(Int32.MaxValue,Int32.MaxValue),
                    flags & ~TextFormatFlags.EndEllipsis).Width+2;
            }
            void DrawHealth(Graphics g, Rectangle box, Color muted, TextFormatFlags flags)
            {
                string label=HealthLabel;
                const string caption="健康状態";
                int gap=D(8);
                int prefix=LabelWidth(g,caption,Font,flags)+gap;
                int width=LabelWidth(g,label,host.Emphasis,flags)+D(18);
                if(box.Width<prefix+width)return;
                string extra=health==null?"":health.Detail.Trim();
                int info=extra.Length==0?0:Math.Min(box.Width-prefix-width,
                    LabelWidth(g,extra,Font,flags)+gap);
                int x=Stacked?box.Left:box.Right-prefix-width-info;
                TextRenderer.DrawText(g,caption,Font,new Rectangle(x,box.Y,prefix,box.Height),muted,flags);
                var badge=new Rectangle(x+prefix,box.Y,width,box.Height);
                bool alert=health!=null && health.Alert, ok=label=="正常";
                Color bg=alert?Color.FromArgb(255,229,225):ok?Color.FromArgb(211,243,226):ExplorerColors.Rail;
                Color fg=alert?ExplorerColors.ErrorInk:ok?Color.FromArgb(10,99,66):ExplorerColors.SecondaryInk;
                if(SystemInformation.HighContrast){bg=SystemColors.Window;fg=SystemColors.WindowText;}
                Chrome.Fill(g,badge,bg,D(5));
                TextRenderer.DrawText(g,label,host.Emphasis,badge,fg,flags|TextFormatFlags.HorizontalCenter);
                if(info>gap)TextRenderer.DrawText(g,extra,Font,new Rectangle(badge.Right+gap,box.Y,info-gap,box.Height),muted,flags);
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
                if(Stacked)y-=(line+D(4))/2;
                if (!showMeter) y = (Height-line)/2;
                var first = new Rectangle(left, y, right-left, line);
                string free = showMeter ? value.CapacityLabel : SpaceInfo(value);
                if(showMeter && value.Low && first.Width>=D(360))free+="（残り10%以下）";
                int freeWidth = LabelWidth(g,free,host.Emphasis,flags) + D(6);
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
                if(status!="" && DiskText!="")kind=desc.Width>D(215)?kind+"　·　"+DiskText:DiskText;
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
                    string usage="使用 "+value.Percent+"%　"+value.Used+" / "+value.Total;
                    if(status!="")
                    {
                        var box=detail;
                        if(Stacked)box.Y+=line+D(4);
                        else
                        {
                            int used=LabelWidth(g,usage,Font,flags)+D(18);
                            box.X+=used;
                            box.Width=Math.Max(0,box.Width-used);
                            detail.Width=used;
                        }
                        DrawHealth(g,box,muted,flags);
                    }
                    TextRenderer.DrawText(g,usage,Font,detail,value.Low?meter:muted,flags);
                }
                if (Focused && (ShowFocusCues || !current)) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-D(4),-D(4)),ink,bg);
            }
        }
    }
}
