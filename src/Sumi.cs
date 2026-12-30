using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed class SumiButton : Button
    {
        internal bool Hot, Busy, Preparing;
        internal int Progress, Number, Total;
        public SumiButton()
        {
            Text = AccessibleName = "高画質化";
            AllowDrop = true; TabStop = false; FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.Clear(ExplorerColors.Toolbar);
            bool hover=ClientRectangle.Contains(PointToClient(MousePosition));
            var fill=Hot ? ExplorerColors.Drop : Busy ? ExplorerColors.Accent : hover ? ExplorerColors.Selected : ExplorerColors.Badge;
            var ink=Hot ? ExplorerColors.OnDrop : Busy ? ExplorerColors.OnAccent : ExplorerColors.BadgeInk;
            Chrome.Fill(g,ClientRectangle,fill,LogicalToDeviceUnits(5));
            bool label=Width>=LogicalToDeviceUnits(84);
            int split=label ? LogicalToDeviceUnits(26) : Width;
            float s=LogicalToDeviceUnits(20)/20f;
            var saved=g.Save();
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TranslateTransform(split/2f-10*s,Height/2f-10*s);
            g.ScaleTransform(s,s);
            using(var pen=new Pen(ink,1.5f))
            using(var b=new SolidBrush(ink))
            {
                g.DrawLines(pen,new[]{new Point(9,4),new Point(2,4),new Point(2,18),new Point(17,18),new Point(17,11)});
                g.DrawLines(pen,new[]{new Point(2,15),new Point(7,10),new Point(10,13),new Point(12,11),new Point(17,16)});
                g.FillPolygon(b,new[]{new Point(14,0),new Point(16,4),new Point(20,6),new Point(16,7),new Point(14,11),new Point(13,7),new Point(9,6),new Point(13,4)});
            }
            g.Restore(saved);
            string caption=Preparing ? "準備中" : Busy ? Progress+"%" : Text;
            if(Busy && !Preparing && Total>1)
            {
                string count=Number+"/"+Total;
                string both=count+" "+caption;
                caption=TextRenderer.MeasureText(g,both,Font,Size.Empty,TextFormatFlags.NoPadding|TextFormatFlags.SingleLine).Width<=Width-split ? both : count;
            }
            if(label) TextRenderer.DrawText(g,caption,Font,new Rectangle(split-1,0,Width-split,Height),ink,
                TextFormatFlags.VerticalCenter|TextFormatFlags.HorizontalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine);
            if(Busy && Total>0)using(var b=new SolidBrush(ink))
                g.FillRectangle(b,2,Height-3,(Width-4)*((Number-1)+Progress/100f)/Total,2);
        }
    }

    sealed partial class MainWindow
    {
        sealed class SumiJob
        {
            internal string Path, Mode, Type, Detail;
            internal int Scale;
            internal Task Snapshot;
            internal SumiStamp Stamp;
            internal decimal Percent;
            internal bool Cpu;
            internal Exception ReadError;
        }
        internal static readonly string[] modes = {"fast","quality","resize"};
        internal static readonly string[] methodNames = {"高速AI","高品質AI","輪郭保持"};
        internal static readonly string[] formats = {"png","jpeg","webp"};
        readonly SumiButton enhance = new SumiButton();
        readonly List<SumiJob> queue = new List<SumiJob>();
        sealed class SumiResult
        {
            internal string Input, Output, Detail;
            internal bool Cancelled;
        }
        readonly List<SumiResult> sumiResults = new List<SumiResult>();
        Action refreshSumiPopup;
        CancellationTokenSource sumiStop;
        Task sumiTask;
        string sumiMessage, lastOutput;
        int sumiDone, sumiFailed, sumiCancelled;
        bool cancelClosing;
        string SumiSettings { get { return methodNames[Array.IndexOf(modes,Model.SumiMode)]+"　"+Model.SumiScale+"倍　"+Model.SumiType.ToUpperInvariant(); } }

        static bool AcceptSumi(string path)
        {
            return !String.IsNullOrEmpty(path) && path.IndexOfAny(Path.GetInvalidPathChars())<0 &&
                new[]{".png",".jpg",".jpeg",".webp"}.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);
        }
        // A separate, temporary drop surface leaves the toolbar and the original
        // button in place even at the minimum window width.
        readonly Button sumiDropHint = new Button { Text = "ここで高画質化", AccessibleName = "ここで高画質化",
            Visible = false, AllowDrop = true, TabStop = false, FlatStyle = FlatStyle.Flat };
        // The list already knows which paths are directories. Never probe
        // the drive on the UI thread just to show a menu or a drop target.
        string[] dragImages;
        int dragCount;
        bool draggingImages { get { return dragImages != null && dragImages.Length != 0; } }
        internal static string[] ImageInputs(Entry[] items)
        {
            return items.Where(item => !item.Folder && AcceptSumi(item.Path)).Select(item => item.Path).ToArray();
        }
        internal void BeginImageDrag(Entry[] items)
        {
            dragImages = ImageInputs(items);
            dragCount = items.Length;
            ShowImageHint(draggingImages);
        }
        internal void EndImageDrag()
        {
            dragImages = null;
            dragCount = 0;
            ShowImageHint(false);
        }
        void ShowImageHint(bool show)
        {
            if (closing || IsDisposed) return;
            if (!show) { sumiDropHint.Visible = false; return; }
            sumiDropHint.BackColor = enhance.Hot ? ExplorerColors.Drop : ExplorerColors.Accent;
            sumiDropHint.ForeColor = enhance.Hot ? ExplorerColors.OnDrop : ExplorerColors.OnAccent;
            if (sumiDropHint.Visible || !enhance.Visible) return;
            var icon = PointToClient(enhance.PointToScreen(Point.Empty));
            int width = TextRenderer.MeasureText(sumiDropHint.Text, Emphasis).Width + LogicalToDeviceUnits(18);
            // Keep the temporary edge between commands, never through their text.
            var edge = bar.PointToClient(PointToScreen(new Point(icon.X - width, icon.Y + enhance.Height / 2)));
            var item = bar.GetItemAt(edge);
            if (item != null) width += edge.X - item.Bounds.Left;
            sumiDropHint.SetBounds(icon.X - width, icon.Y, width, enhance.Height);
            sumiDropHint.BringToFront();
            sumiDropHint.Visible = true;
        }
        void SumiTip()
        {
            viewTips.SetToolTip(enhance,"画像をドロップして高画質化　"+SumiSettings+
                "\n元画像と同じ場所に別名で保存　｜　左クリックで状況、右クリックで設定");
        }
        ToolStripControlHost InstallSumi()
        {
            if (!modes.Contains(Model.SumiMode)) Model.SumiMode="fast";
            if (!formats.Contains(Model.SumiType)) Model.SumiType="png";
            if (Model.SumiScale<2 || Model.SumiScale>4) Model.SumiScale=2;
            var host=new ToolStripControlHost(enhance){AutoSize=false,Margin=new Padding(2,0,2,0),AccessibleName="高画質化"};
            bar.Items.Add(host);
            sumiDropHint.Font = Emphasis;
            sumiDropHint.FlatAppearance.BorderSize = 0;
            Controls.Add(sumiDropHint);
            InstallImageTarget(enhance);
            InstallImageTarget(sumiDropHint);
            enhance.Click+=(s,e)=>SumiMenu();
            enhance.MouseUp+=(s,e)=>{if(e.Button==MouseButtons.Right)ShowSettings(true);};
            SumiTip();
            return host;
        }
        void InstallImageTarget(Control target)
        {
            target.DragEnter += (s,e)=>{
                var paths=e.Data.GetData(DataFormats.FileDrop) as string[];
                enhance.Hot=!closing && !cancelClosing && paths!=null && (dragImages != null ? draggingImages : paths.Any(AcceptSumi)) && (e.AllowedEffect&DragDropEffects.Copy)!=0;
                e.Effect=enhance.Hot?DragDropEffects.Copy:DragDropEffects.None;
                if (enhance.Hot) ShowImageHint(true);
                enhance.Invalidate();
            };
            target.DragOver += (s,e)=>e.Effect=enhance.Hot?DragDropEffects.Copy:DragDropEffects.None;
            target.DragLeave += (s,e)=>{
                enhance.Hot=false;
                enhance.Invalidate();
                if (draggingImages) ShowImageHint(true);
                else if (!closing && IsHandleCreated)
                    BeginInvoke((Action)(() => { if (!draggingImages && !enhance.Hot) ShowImageHint(false); }));
            };
            target.DragDrop += (s,e)=>{
                e.Effect=DragDropEffects.None;
                if(!enhance.Hot)return;
                enhance.Hot=false; enhance.Invalidate();
                ShowImageHint(false);
                var paths=e.Data.GetData(DataFormats.FileDrop) as string[];
                if(paths==null)return;
                e.Effect=DragDropEffects.Copy;
                var images = dragImages;
                int count = dragCount;
                BeginInvoke((Action)(() => {
                    if (images != null) OfferSumi(images, count);
                    else OfferExternalImages(paths);
                }));
            };
        }
        async void OfferExternalImages(string[] paths)
        {
            if (closing || IsDisposed) return;
            // External FileDrop data supplies paths only. Check after the drop,
            // never on DragOver, and leave the original multi-file count intact.
            // Eleven distinct files already exceed the ten-image limit, even
            // if some also appear in the queue. Do not probe the rest.
            var images = await Task.Run(() => paths.Where(AcceptSumi).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(path => !Directory.Exists(path)).Take(11).ToArray());
            OfferSumi(images, paths.Length);
        }

        void SumiMenu()
        {
            var menu=CreatePopupMenu();
            menu.Font=Font;
            AddSumiOverview(menu);
            menu.Items.Add(new ToolStripSeparator());
            if (Active != null)
            {
                var selection = Active.RecycleSelection();
                var images = ImageInputs(selection);
                int count = selection.Length;
                if (images.Length != 0)
                    menu.Items.Add("選択した画像を高画質化", null, (s,e) => OfferSumi(images, count));
            }
            menu.Items.Add("高画質化の設定…",null,(s,e)=>ShowSettings(true)).ToolTipText = SumiSettings;
            menu.Show(enhance, new Point(enhance.Width, enhance.Height), ToolStripDropDownDirection.BelowLeft);
        }

        DateTime sumiNoticeUntil;
        string sumiNotice;
        async void SumiNotice(string message)
        {
            if(!enhance.Busy && !retrySequence.HasValue && !IsTransferring) { SetResult(message,message); return; }
            sumiNotice=message;
            var expires=DateTime.UtcNow.AddSeconds(4);
            sumiNoticeUntil=expires;
            RefreshSummary();
            await Task.Delay(4000);
            if(!IsDisposed && !Disposing && sumiNoticeUntil==expires)
            {
                sumiNoticeUntil=DateTime.MinValue;
                RefreshSummary();
            }
        }
        void OfferSumi(string[] paths, int submitted = 0)
        {
            if (submitted == 0) submitted = paths.Length;
            if (closing || cancelClosing || IsDisposed || (sumiStop!=null && sumiStop.IsCancellationRequested))return;
            var accepted=paths.Where(AcceptSumi).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(p=>!queue.Any(j=>String.Equals(j.Path,p,StringComparison.OrdinalIgnoreCase))).ToArray();
            if(accepted.Length==0){SumiNotice("処理待ちの画像、または対象外の形式です。");return;}
            if(queue.Count+accepted.Length>10){SumiNotice("処理中を含め10枚までです。枚数を減らして再度お試しください。");return;}
            if(submitted>1 && MessageBox.Show(this,accepted.Length+" 枚を高画質化しますか？\n\n"+SumiSettings+
                "\n元画像と同じフォルダーに別名で保存します。"+
                (submitted==accepted.Length?"":"\n重複・対象外 "+(submitted-accepted.Length)+" 件を除外します。"),
                "高画質化の確認",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
            bool start=sumiStop==null;
            if(start)sumiStop=new CancellationTokenSource();
            foreach(string path in accepted)
            {
                var job=new SumiJob{Path=path,Scale=Model.SumiScale,Mode=Model.SumiMode,Type=Model.SumiType};
                queue.Add(job);
                job.Snapshot=CaptureSumi(job,sumiStop.Token);
            }
            if(start)sumiTask=RunSumi();
            else SumiProgress();
        }
    }
}
