using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed class TransferWindow : Form
    {
        sealed class Rows : ListView
        {
            internal Rows() { DoubleBuffered=true; }
        }
        readonly Rows rows=new Rows { View=View.Details, FullRowSelect=true,
            MultiSelect=false, HideSelection=false, HeaderStyle=ColumnHeaderStyle.Nonclickable,
            AccessibleName="転送一覧", BorderStyle=BorderStyle.FixedSingle,
            Visible=false, TabIndex=0 };
        readonly Label detail=new Label { AutoEllipsis=true, UseMnemonic=false };
        readonly LocationLabel destination = new LocationLabel { UseMnemonic=false, AccessibleName="選択した転送先" };
        readonly ToolTip paths = new ToolTip();
        readonly Label speed=new Label { AutoEllipsis=true, UseMnemonic=false };
        readonly ProgressBar progress=new ProgressBar { Maximum=1000 };
        readonly ComboBox rate=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList, AccessibleName="速度上限", TabIndex=1 };
        readonly Button pause=new Button { Text="一時停止", TabIndex=2 };
        readonly Button cancel=new Button { Text="中止", TabIndex=3 };
        static readonly int[] limits={0,10,30,50,100,200};
        TransferJob selected;
        bool changing, expanded;
        readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
        long protectUntil;
        protected override bool ShowWithoutActivation { get { return true; } }

        internal TransferWindow(MainWindow owner)
        {
            Text="ファイル転送";
            Font=owner.Font;
            AutoScaleMode=AutoScaleMode.None;
            BackColor=ExplorerColors.Surface;
            ForeColor=ExplorerColors.Ink;
            MaximizeBox=false;
            FormBorderStyle=FormBorderStyle.FixedDialog;
            StartPosition=FormStartPosition.Manual;
            ShowInTaskbar=true;
            detail.Font=owner.Emphasis;
            speed.ForeColor=ExplorerColors.SecondaryInk;
            foreach (int n in limits) rate.Items.Add(n==0 ? "速度　自動" : "上限 "+n+" MiB/s");
            rate.SelectionChangeCommitted+=(s,e)=>{
                if (selected!=null && rate.SelectedIndex>=0) selected.Limit=limits[rate.SelectedIndex];
            };
            pause.Click+=(s,e)=>{
                var job=selected;
                if (job==null || !CanControl() || !job.Running || job.Stage==null || job.Finalizing || job.Cancelled) return;
                job.Paused=!job.Paused;
                UpdateDetails();
            };
            cancel.Click+=(s,e)=>{
                if (selected!=null && CanControl()) selected.Cancel();
                UpdateDetails();
            };
            rows.SelectedIndexChanged+=(s,e)=>{
                if (changing || rows.SelectedItems.Count==0) return;
                selected=(TransferJob)rows.SelectedItems[0].Tag;
                protectUntil=0;
                UpdateDetails();
            };
            // Closing a shared window must never cancel an unrelated job.
            FormClosing+=(s,e)=>{
                if (e.CloseReason!=CloseReason.UserClosing) return;
                e.Cancel=true;
                WindowState=FormWindowState.Minimized;
            };
            Controls.AddRange(new Control[]{rows,detail,destination,progress,speed,rate,pause,cancel});
            rows.Columns.Add("状態");
            rows.Columns.Add("項目");
            rows.Columns.Add("転送先");
            rows.Columns.Add("進捗",60,HorizontalAlignment.Right);
            LayoutFor(owner.DeviceDpi);
            var area=Screen.FromControl(owner).WorkingArea;
            Location=new Point(Math.Max(area.Left,Math.Min(owner.Right,area.Right)-Width-26),
                Math.Max(area.Top,Math.Min(owner.Bottom,area.Bottom)-Height-60));
            DpiChanged+=(s,e)=>LayoutFor(e.DeviceDpiNew);
        }

        void LayoutFor(int dpi)
        {
            Func<int,int> px=n=>(int)Math.Round(n*dpi/96.0);
            int top=expanded ? 158 : 0;
            ClientSize=new Size(px(548),px(top+172));
            rows.SetBounds(px(14),px(12),px(520),px(140));
            int[] widths={107,164,156,68};
            for (int i=0;i<widths.Length;i++) rows.Columns[i].Width=px(widths[i]);
            detail.SetBounds(px(16),px(top+10),px(516),px(25));
            destination.SetBounds(px(16),px(top+35),px(516),px(22));
            top += 24;
            progress.SetBounds(px(16),px(top+39),px(516),px(11));
            speed.SetBounds(px(16),px(top+59),px(516),px(28));
            rate.SetBounds(px(16),px(top+101),px(164),px(28));
            pause.SetBounds(px(304),px(top+95),px(108),px(36));
            cancel.SetBounds(px(424),px(top+95),px(108),px(36));
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) paths.Dispose();
            base.Dispose(disposing);
        }

        // Group only the queued destinations, not their directory contents.
        // Recalculate labels on a queue change, never on progress alone.
        internal static Dictionary<string,string> DestinationLabels(IEnumerable<string> destinations)
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            var counts = new Dictionary<string,int>(comparer);
            var labels = new Dictionary<string,string>(comparer);
            var unique = destinations.Select(FolderAddress.TrimEndSeparators).Distinct(comparer).ToArray();
            foreach (var path in unique)
                foreach (var suffix in FolderAddress.Suffixes(path))
                {
                    int count;
                    counts.TryGetValue(suffix, out count);
                    counts[suffix] = count + 1;
                }
            foreach (var path in unique)
                labels[path] = FolderAddress.Suffixes(path).First(s => counts[s] == 1 || comparer.Equals(s, path));
            return labels;
        }

        internal void UpdateJobs(List<TransferJob> jobs)
        {
            if (!expanded && jobs.Count>1)
            {
                expanded=true;
                int bottom=Bottom;
                LayoutFor(DeviceDpi);
                if (WindowState==FormWindowState.Normal)
                    Top=Math.Max(Screen.FromControl(this).WorkingArea.Top,bottom-Height);
                rows.Visible=true;
            }
            bool reset=selected==null || !jobs.Contains(selected);
            if (reset)
            {
                // A double click on Stop must not cancel the next transfer.
                if (selected!=null) protectUntil=clock.ElapsedMilliseconds+SystemInformation.DoubleClickTime;
                selected=jobs[0];
            }
            if (expanded)
            {
                changing=true;
                try
                {
                    // Rows stay in submission order. Preserve the actual selection
                    // and scroll offset when an earlier job leaves.
                    int before=rows.Items.Count, keep=0;
                    while (keep<rows.Items.Count)
                    {
                        if (keep<jobs.Count && rows.Items[keep].Tag==jobs[keep]) keep++;
                        else rows.Items.RemoveAt(keep);
                    }
                    var labels = before == rows.Items.Count && rows.Items.Count == jobs.Count ? null : DestinationLabels(jobs.Select(j => j.Destination));
                    bool mark=reset || rows.SelectedIndices.Count==0;
                    int waiting=0;
                    for (int i=0;i<jobs.Count;i++)
                    {
                        var job=jobs[i];
                        if (rows.Items.Count==i)
                        {
                            var item=new ListViewItem(new[]{"","","",""}){Tag=job};
                            rows.Items.Add(item);
                        }
                        var row=rows.Items[i];
                        string stage=job.DisplayStage;
                        if (!job.Running && !job.Cancelled) stage="待機 "+(++waiting);
                        Set(row,0,stage);
                        Set(row,1,(job.Moving ? "移動　" : "コピー　")+job.Caption);
                        if (labels != null)
                            Set(row,2,labels[FolderAddress.TrimEndSeparators(job.Destination)]);
                        if (job!=selected) Set(row,3,Percent(job,job.Progress));
                        Color ink=job.Running ? ExplorerColors.Ink : ExplorerColors.SecondaryInk;
                        if (row.ForeColor!=ink) row.ForeColor=ink;
                        if (mark && job==selected) {row.Selected=true; row.Focused=true; row.EnsureVisible();}
                    }
                }
                finally { changing=false; }
            }
            UpdateDetails();
        }
        static void Set(ListViewItem row,int index,string value)
        {
            if (row.SubItems[index].Text!=value) row.SubItems[index].Text=value;
        }
        static string Percent(TransferJob job,int value)
        {
            return job.Total>0 && job.Stage!=null ? (value/10.0).ToString("0.0")+"%" : "—";
        }
        bool CanControl()
        {
            return clock.ElapsedMilliseconds>=protectUntil &&
                (!expanded || (rows.SelectedItems.Count==1 && rows.SelectedItems[0].Tag==selected));
        }
        void UpdateDetails()
        {
            var job=selected;
            if (job==null) return;
            string name=job.DisplayStage+"　"+job.Caption;
            if (detail.Text!=name) detail.Text=name;
            // Use one snapshot for all three indicators, even while I/O advances.
            int value=job.Progress;
            if (expanded && rows.SelectedItems.Count==1 && rows.SelectedItems[0].Tag==job)
                Set(rows.SelectedItems[0],3,Percent(job,value));
            string path = "転送先　" + job.Destination;
            if (destination.Text != path)
            {
                destination.Text = path;
                paths.SetToolTip(destination, job.Destination);
            }
            string stats = !job.Running && job.Stage != null ? "順番が来ると自動で開始します。" : job.Statistics(value);
            if (speed.Text!=stats) speed.Text=stats;
            progress.Value=value;
            if (!rate.DroppedDown) rate.SelectedIndex=Array.IndexOf(limits,job.Limit);
            cancel.Enabled=CanControl() && job.Stage!=null && !job.Cancelled && !job.Finalizing;
            pause.Enabled=cancel.Enabled && job.Running && job.Total>0;
            rate.Enabled=pause.Enabled && !job.LocalMove;
            pause.Text=job.Paused ? "再開" : "一時停止";
        }
    }
}
