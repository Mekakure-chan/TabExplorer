using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed class AudioButton : Button
    {
        internal bool Hot, Busy;
        internal AudioButton()
        {
            Text=AccessibleName="音量調整";
            AllowDrop=true;TabStop=false;FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;Cursor=Cursors.Hand;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.Clear(ExplorerColors.Toolbar);
            var fill=Hot?ExplorerColors.Drop:Busy?ExplorerColors.Accent:
                ClientRectangle.Contains(PointToClient(MousePosition))?ExplorerColors.Selected:ExplorerColors.Badge;
            var ink=Hot?ExplorerColors.OnDrop:Busy?ExplorerColors.OnAccent:ExplorerColors.BadgeInk;
            Chrome.Fill(g,ClientRectangle,fill,LogicalToDeviceUnits(5));
            bool label=Width>=LogicalToDeviceUnits(84);
            int split=label?LogicalToDeviceUnits(26):Width;
            var saved=g.Save();
            float s=LogicalToDeviceUnits(20)/20f;
            g.TranslateTransform(split/2f-10*s,Height/2f-10*s);
            g.ScaleTransform(s,s);
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using(var pen=new Pen(ink,1.7f))
            {
                g.DrawPolygon(pen,new[]{new Point(2,7),new Point(6,7),new Point(10,3),new Point(10,17),new Point(6,13),new Point(2,13)});
                g.DrawArc(pen,7,5,8,10,-50,100);
                g.DrawArc(pen,4,2,15,16,-48,96);
            }
            g.Restore(saved);
            if(label)TextRenderer.DrawText(g,Text,Font,new Rectangle(split-1,0,Width-split,Height),ink,
                TextFormatFlags.VerticalCenter|TextFormatFlags.HorizontalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
        }
    }
    sealed partial class MainWindow
    {
        readonly AudioButton audioButton=new AudioButton();
        CancellationTokenSource audioStop;
        Task audioTask;
        string audioStatus;
        const string AudioTip="動画をドロップ、または選択してクリック　音量をそろえて同じ場所に別名保存（−16 LUFS）";
        ToolStripControlHost InstallAudio()
        {
            var host=new ToolStripControlHost(audioButton){AutoSize=false,Margin=new Padding(2,0,2,0),AccessibleName="動画の音量調整"};
            bar.Items.Add(host);
            viewTips.SetToolTip(audioButton,AudioTip);
            audioButton.DragEnter+=(s,e)=>{
                var paths=e.Data.GetData(DataFormats.FileDrop) as string[];
                audioButton.Hot=audioStop==null && !closing && paths!=null && paths.Any(VideoVolume.Accept) &&
                    (e.AllowedEffect&DragDropEffects.Copy)!=0;
                e.Effect=audioButton.Hot?DragDropEffects.Copy:DragDropEffects.None;
                audioButton.Invalidate();
            };
            audioButton.DragOver+=(s,e)=>e.Effect=audioButton.Hot?DragDropEffects.Copy:DragDropEffects.None;
            audioButton.DragLeave+=(s,e)=>{audioButton.Hot=false;audioButton.Invalidate();};
            audioButton.DragDrop+=(s,e)=>{
                var paths=e.Data.GetData(DataFormats.FileDrop) as string[];
                e.Effect=audioButton.Hot?DragDropEffects.Copy:DragDropEffects.None;
                audioButton.Hot=false;audioButton.Invalidate();
                if(paths!=null && e.Effect==DragDropEffects.Copy)BeginInvoke((Action)(()=>OfferAudio(paths)));
            };
            audioButton.Click+=(s,e)=>{
                if(audioStop!=null)
                {
                    var stop=audioStop;
                    if(MessageBox.Show(this,audioStatus+"\n\n処理を中止しますか？　保存済みの動画は残ります。","動画の音量調整",
                        MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes && audioStop==stop)
                        stop.Cancel();
                    return;
                }
                if(Active!=null)
                {
                    var items=Active.RecycleSelection();
                    if(items.Any(i=>!i.Folder && VideoVolume.Accept(i.Path)))
                    { OfferAudio(items.Where(i=>!i.Folder).Select(i=>i.Path).ToArray());return; }
                }
                using(var d=new OpenFileDialog{Title="音量をそろえる動画を選択",Filter="動画|*.mp4;*.mov;*.mkv;*.m4v",Multiselect=true,RestoreDirectory=true})
                    if(d.ShowDialog(this)==DialogResult.OK)OfferAudio(d.FileNames);
            };
            return host;
        }
        void OfferAudio(string[] inputs)
        {
            if(closing||cancelClosing||IsDisposed||audioStop!=null)return;
            var files=inputs.Where(VideoVolume.Accept).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(files.Length==0)return;
            if(inputs.Length>1 && MessageBox.Show(this,files.Length+" 本の音量をそろえますか？\n\n先頭の音声を調整し、映像はそのまま、元と同じ場所に別名保存します。\n目標 −16 LUFS　音割れ防止を優先します。",
                "動画の音量調整",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
            string engine=Path.Combine(Path.GetDirectoryName(file),"Tools","FFmpeg-9.1","ffmpeg.exe");
            if(!File.Exists(engine) && MessageBox.Show(this,"初回のみ FFmpeg 9.1（約114 MB）を www.gyan.dev から取得しますか？\n\nこのアプリ専用に保存します。動画は送信しません。\n映像は再圧縮せず、先頭の音声だけ調整して別名保存します。",
                "音量調整の準備",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
            audioStop=new CancellationTokenSource();
            audioTask=ProcessVideos(files,engine,audioStop);
        }
        async Task ProcessVideos(string[] files,string engine,CancellationTokenSource stop)
        {
            int count=0,failed=0;
            string detail="",last="";
            audioButton.Busy=true;
            audioButton.Text="準備中";audioStatus="音量調整の準備中";
            var progress=new Progress<string>(s=>{
                if(audioStop!=stop||IsDisposed)return;
                var parts=s.Split('|');
                audioButton.Text=parts[0];
                audioStatus=parts.Last();
                viewTips.SetToolTip(audioButton,audioStatus+"\nクリックで中止");
            });
            Action<string> report=s=>((IProgress<string>)progress).Report(s);
            try
            {
                await Task.Run(()=>{
                    VideoVolume.Prepare(engine,stop.Token,report);
                    for(int i=0;i<files.Length;i++)
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        string path=files[i],number=(i+1)+"/"+files.Length;
                        try
                        {
                            last=VideoVolume.ConvertVideo(engine,path,stop.Token,
                                phase=>report((files.Length>1?number+" "+phase.Substring(0,2):phase)+"|"+number+"　"+phase+"　"+Path.GetFileName(path)));
                            count++;
                        }
                        catch(Exception ex)
                        {
                            stop.Token.ThrowIfCancellationRequested();
                            if(failed++<4)detail+="\n"+Path.GetFileName(path)+"　"+ex.Message;
                        }
                    }
                });
            }
            catch(Exception ex){if(!stop.IsCancellationRequested){failed=files.Length;detail="FFmpeg の準備に失敗しました。\n"+ex.Message;}}
            finally
            {
                bool cancelled=stop.IsCancellationRequested;
                audioStop=null;stop.Dispose();
                if(!IsDisposed)
                {
                    audioButton.Busy=false;audioButton.Text="音量調整";audioButton.Invalidate();
                    ApplyMediaButtons();
                    viewTips.SetToolTip(audioButton,AudioTip);
                    string result=(cancelled?"音量調整を中止":"音量調整")+"　"+count+" 本保存"+(failed>0?"　"+failed+" 本失敗":"");
                    if(!cancelClosing&&!closing)
                    {
                        SumiNotice(result+(count==1?"　"+last:""));
                        if(failed>0)MessageBox.Show(this,result+"\n"+detail,"動画の音量調整",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                    }
                }
            }
        }
    }
}
