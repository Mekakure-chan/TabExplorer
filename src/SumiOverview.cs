using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        // One line per image. Reserve the same slot when a pending file completes.
        sealed class SumiLine : ToolStripMenuItem
        {
            internal string State, NameText, Detail;
            internal Color Ink;
            internal string LocationPath;
            internal int Meter=-1;
            internal bool Heading;
            internal SumiLine(MainWindow owner, bool heading)
            {
                Heading=heading;
                AutoSize=false;
                Size=new Size(owner.LogicalToDeviceUnits(374),Math.Max(owner.Font.Height*2+owner.LogicalToDeviceUnits(8),
                    owner.LogicalToDeviceUnits(heading?52:43)));
                Enabled=!heading;
            }
            public override bool CanSelect { get { return !Heading && base.CanSelect; } }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g=e.Graphics;
                bool hot=Enabled && Selected;
                bool contrast=hot && SystemInformation.HighContrast;
                g.Clear(hot ? (contrast?SystemColors.Highlight:ExplorerColors.Selected) :
                    Heading ? ExplorerColors.Heading : ExplorerColors.Surface);
                int pad=Owner.LogicalToDeviceUnits(10), h=Font.Height, y=(Height-2*h)/2;
                int x=Heading ? pad : pad+Math.Max(Owner.LogicalToDeviceUnits(52),h*3);
                var flags=TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter;
                if(!Heading)TextRenderer.DrawText(g,State,Font,new Rectangle(pad,y,x-pad,h),
                    contrast?SystemColors.HighlightText:Ink,flags);
                TextRenderer.DrawText(g,NameText,Font,new Rectangle(x,y,Width-x-pad,h),
                    contrast?SystemColors.HighlightText:Heading?Ink:ExplorerColors.Ink,flags);
                TextRenderer.DrawText(g,Detail,Font,new Rectangle(x,y+h,Width-x-pad,h),
                    contrast?SystemColors.HighlightText:ExplorerColors.SecondaryInk,flags);
                if(Meter>=0)
                {
                    int band=Owner.LogicalToDeviceUnits(3);
                    using(var track=new SolidBrush(ExplorerColors.Line))g.FillRectangle(track,pad,Height-band,Width-2*pad,band);
                    using(var bar=new SolidBrush(ExplorerColors.Accent))g.FillRectangle(bar,pad,Height-band,(Width-2*pad)*Meter/100,band);
                }
            }
            internal void ShowLine(string state,string name,string detail,Color ink,string path,string tip)
            {
                State=state;NameText=name;Detail=detail;Ink=ink;LocationPath=path;
                AccessibleName=state+" "+name+" "+detail;
                ToolTipText=tip;
                Invalidate();
            }
        }

        void AddSumiOverview(ContextMenuStrip menu)
        {
            var head=new SumiLine(this,true);
            menu.MinimumSize=new Size(head.Width+LogicalToDeviceUnits(2),0);
            menu.Items.Add(head);
            var running=sumiStop;
            ToolStripItem cancel=null;
            if(running!=null)
                cancel=menu.Items.Add("処理と待機中の画像を中止",null,(s,e)=>{
                    if(sumiStop==running)running.Cancel();
                });
            int count=Math.Min(10,sumiResults.Count+queue.Count);
            var rows=new SumiLine[count];
            for(int i=0;i<count;i++)
            {
                var line=rows[i]=new SumiLine(this,false);
                line.Click+=(s,e)=>{
                    string path=line.LocationPath;
                    if(path==null || Active==null)return;
                    var folder=Path.GetDirectoryName(path);
                    Active.AddTab(folder,false,new FolderVisit(folder){Selected=new[]{path},FocusedPath=path,Anchor=path});
                };
                menu.Items.Add(line);
            }
            Func<string[]> retryPaths=()=>sumiResults.AsEnumerable().Reverse()
                .GroupBy(r=>r.Input,StringComparer.OrdinalIgnoreCase).Select(group=>group.First())
                .Where(r=>r.Output==null).Select(r=>r.Input).Reverse().ToArray();
            var retry=new ToolStripMenuItem();
            retry.Click+=(s,e)=>{
                if(sumiStop!=null)return;
                var failed=retryPaths();
                if(failed.Length>0)OfferSumi(failed);
            };
            menu.Items.Add(retry);
            Action update=()=>{
                bool busy=sumiStop!=null && queue.Count>0;
                head.Meter=busy && !enhance.Preparing ? (int)(((enhance.Number-1)+enhance.Progress/100.0)*100/enhance.Total) : -1;
                string title=busy && enhance.Preparing ? sumiMessage : busy ? "高画質化　"+enhance.Number+" / "+enhance.Total+" 枚目　　待機 "+(queue.Count-1)+" 枚"
                    : sumiMessage??"画像をここにドロップ";
                bool recent=sumiDone+sumiFailed+sumiCancelled+queue.Count>count;
                head.ShowLine("",title,count==0 ? "元画像と同じ場所に別名で保存　｜　"+SumiSettings :
                    (recent?"直近10枚　":"")+"クリックでファイルの場所を新しいタブに表示",
                    !busy && sumiFailed>0?ExplorerColors.ErrorInk:ExplorerColors.Accent,null,"");
                if(cancel!=null)
                {
                    cancel.Enabled=busy && !running.IsCancellationRequested;
                    if(!busy)cancel.Text="処理終了";
                }
                int start=Math.Max(0,sumiResults.Count+queue.Count-count);
                for(int i=0;i<count;i++)
                {
                    var line=rows[i];
                    int j=start+i-sumiResults.Count;
                    if(j<0)
                    {
                        var result=sumiResults[start+i];
                        bool ok=result.Output!=null;
                        string path=result.Output??result.Input;
                        string detail=result.Detail;
                        if(detail=="元画像が変更されたため保存を中止しました。")detail="処理中に元画像が変更されました。";
                        if(detail=="待機中に元画像が変更されたため処理を中止しました。")detail="待機中に元画像が変更されました。";
                        line.ShowLine(ok?"保存":result.Cancelled?"中止":"失敗",Path.GetFileName(path),detail,
                            ok?ExplorerColors.Accent:result.Cancelled?ExplorerColors.SecondaryInk:ExplorerColors.ErrorInk,path,
                            result.Input+(ok?"\n→ "+path:"")+"\n"+result.Detail);
                    }
                    else if(j<queue.Count)
                    {
                        var job=queue[j];
                        string mode=methodNames[Array.IndexOf(modes,job.Mode)]+"　"+job.Scale+"倍　"+job.Type.ToUpperInvariant();
                        if(j==0 && job.Cpu) mode+="　CPUで処理中　"+job.Percent.ToString("0.##")+"%";
                        line.ShowLine(j==0 && !enhance.Preparing?enhance.Progress+"%":"待機",Path.GetFileName(job.Path),mode,
                            j==0?ExplorerColors.Accent:ExplorerColors.SecondaryInk,job.Path,job.Path);
                    }
                    else line.Available=false;
                }
                if(!busy)
                {
                    int pending=retryPaths().Length;
                    string kind=sumiCancelled==0?"失敗した":sumiFailed==0?"中止した":"未保存の";
                    retry.Text=kind+" "+pending+" 枚だけ再試行（現在の画像を使用）";
                    retry.ToolTipText="現在のファイルと次の処理の設定を使います。保存済みの画像は対象外です。";
                    retry.Available=pending>0;
                }
                else retry.Available=false;
            };
            update();
            refreshSumiPopup=update;
            menu.Closed+=(s,e)=>{if(refreshSumiPopup==update)refreshSumiPopup=null;};
        }
    }
}
