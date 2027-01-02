using System;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        // Snapshot new requests in the background, with one sequential reader
        // even when a second batch is dropped during inference.
        readonly SemaphoreSlim sumiReader=new SemaphoreSlim(1);
        internal sealed class SumiStamp
        {
            internal long Length, Modified;
            internal string Digest;
        }
        static string SumiDigest(Stream file)
        {
            using(var sha=SHA256.Create())return Convert.ToBase64String(sha.ComputeHash(file));
        }
        internal static SumiStamp ReadSumiStamp(string path)
        {
            using(var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan))
            {
                if(source.Length>20*1024*1024)throw new IOException("入力画像は20 MBまでです。");
                return new SumiStamp{Length=source.Length,Modified=File.GetLastWriteTimeUtc(path).Ticks,Digest=SumiDigest(source)};
            }
        }
        async Task WaitSumiPath(SumiJob job,CancellationToken token)
        {
            while(RenamePending(job.Path))await Task.Delay(50,token);
            token.ThrowIfCancellationRequested();
        }
        async Task CaptureSumi(SumiJob job,CancellationToken token)
        {
            try
            {
                await sumiReader.WaitAsync(token);
                try
                {
                    await WaitSumiPath(job,token);
                    string path=job.Path;
                    var stamp=Task.Run(()=>ReadSumiStamp(path),token);
                    await TrackRead(path,stamp);
                    job.Stamp=stamp.Result;
                }
                finally{sumiReader.Release();}
            }
            catch(Exception ex){job.ReadError=ex;}
        }
        Task<Exception> setupTask;
        void SetupStatus(string text)
        {
            sumiMessage=text;
            enhance.Preparing=true;
            SumiProgress(0);
        }
        async Task<bool> PrepareSumi(CancellationToken token)
        {
            SetupStatus("WebView2 を確認中…");
            if(await Task.Run(()=>WebViewSetup.Available(),token))return true;
            token.ThrowIfCancellationRequested();
            if(setupTask==null || setupTask.IsCompleted)
            {
                if(MessageBox.Show(this,
                    "高画質化には Microsoft Edge WebView2 Runtime が必要です。\n"+
                    "Microsoft からダウンロードしてインストールしますか？\n\n"+
                    "完了後に高画質化を開始します。画像は送信しません。",
                    "高画質化の準備",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return false;
                token.ThrowIfCancellationRequested();
                SetupStatus("WebView2 をダウンロード中…");
                var progress=new Progress<string>(s=>{
                    if(!token.IsCancellationRequested && enhance.Preparing && !IsDisposed && sumiStop!=null && token==sumiStop.Token)SetupStatus(s);
                });
                setupTask=Task.Run<Exception>(()=>{
                    try {WebViewSetup.Install(token,progress);return null;}
                    catch(Exception ex){return ex;}
                });
            }
            else SetupStatus("WebView2 のインストール完了を待機中…");
            // Cancelling the images does not interrupt a running system installer.
            var cancelled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using(token.Register(()=>cancelled.TrySetResult(true)))
                await Task.WhenAny(setupTask,cancelled.Task);
            token.ThrowIfCancellationRequested();
            var error=await setupTask;
            if(error!=null)throw error;
            return true;
        }
        internal static bool AdvanceSumi(string value, ref decimal previous)
        {
            decimal next;
            if (!Decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out next) ||
                next <= previous || next > 100 || next < 0) return false;
            previous = next;
            return true;
        }
        void SumiProgress(decimal percent, bool cpu=false)
        {
            queue[0].Percent=percent;
            queue[0].Cpu=cpu;
            SumiProgress();
        }
        void SumiProgress()
        {
            var job=queue[0];
            int done=sumiDone+sumiFailed;
            enhance.Progress=(int)job.Percent;
            enhance.Number=done+1;
            enhance.Total=done+queue.Count;
            enhance.Invalidate();
            if(refreshSumiPopup!=null)refreshSumiPopup();
            if(!enhance.Preparing)sumiMessage=String.Format("高画質化　{0}/{1} 枚　{2}{3:0.##}%　{4}",done+1,done+queue.Count,job.Cpu?"CPU ":"",job.Percent,Path.GetFileName(job.Path));
            RefreshSummary();
        }
        void RecordCancelled(SumiJob job,bool started)
        {
            sumiCancelled++;
            sumiResults.Add(new SumiResult{Input=job.Path,Cancelled=true,
                Detail=started?"処理を中止しました。":"待機中に中止しました。"});
        }
        async Task RunSumi()
        {
            sumiNoticeUntil=DateTime.MinValue;
            var token=sumiStop.Token;
            enhance.Busy=true;
            sumiDone=sumiFailed=sumiCancelled=0;
            sumiResults.Clear();
            lastOutput=null;
            string error=null;
            bool setupFailed=false;
            try
            {
                try
                {
                    if(!await PrepareSumi(token))sumiStop.Cancel();
                }
                catch(Exception ex)
                {
                    if(!token.IsCancellationRequested)
                    {
                        setupFailed=true;
                        error=ex is IOException ? ex.Message :
                            "WebView2 を準備できませんでした。インターネット接続と Sumi フォルダーを確認してください。";
                        sumiStop.Cancel();
                        MessageBox.Show(this,error+"\n\n高画質化メニューから再試行できます。",
                            "高画質化の準備",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                    }
                }
                finally {enhance.Preparing=false;}
                while(queue.Count!=0 && !token.IsCancellationRequested)
                {
                    var job=queue[0];
                    SumiProgress(0);
                    string temp=Path.Combine(Path.GetTempPath(),"TabExplorer-"+Guid.NewGuid().ToString("N")+".tmp");
                    try
                    {
                        await job.Snapshot;
                        if(job.ReadError!=null)throw job.ReadError;
                        await WaitSumiPath(job,token);
                        await Compute(job,temp,token);
                        await WaitSumiPath(job,token);
                        string input=job.Path;
                        var saving=Task.Run(()=>PublishSumi(input,temp,job.Scale,job.Type,job.Stamp,token));
                        await TrackRead(input,saving);
                        lastOutput=saving.Result;
                        sumiResults.Add(new SumiResult{Input=job.Path,Output=lastOutput,Detail=job.Detail});
                        sumiDone++;
                    }
                    catch(Exception ex)
                    {
                        if(token.IsCancellationRequested){RecordCancelled(job,true);break;}
                        error=ex.Message;
                        sumiResults.Add(new SumiResult{Input=job.Path,Detail=error});
                        sumiFailed++;
                    }
                    finally
                    {
                        queue.RemoveAt(0);
                        // Further drops can extend one run indefinitely. Keep only the latest ten results.
                        if(sumiResults.Count>10)sumiResults.RemoveAt(0);
                        try{ File.Delete(temp); }catch(IOException){}catch(UnauthorizedAccessException){}
                    }
                }
                await Task.WhenAll(queue.Select(j=>j.Snapshot));
            }
            finally
            {
                if(token.IsCancellationRequested)
                    foreach(var waiting in queue)
                    {
                        if(!setupFailed)RecordCancelled(waiting,false);
                        else
                        {
                            sumiFailed++;
                            sumiResults.Add(new SumiResult{Input=waiting.Path,Detail=error});
                        }
                    }
                if(sumiResults.Count>10)sumiResults.RemoveRange(0,sumiResults.Count-10);
                queue.Clear();
                bool stopped=sumiCancelled>0;
                sumiStop.Dispose(); sumiStop=null;
                enhance.Busy=false;
                sumiNoticeUntil=DateTime.MinValue;
                if(!IsDisposed && !Disposing)
                {
                    ApplyMediaButtons();
                    enhance.Invalidate();
                    sumiMessage=(stopped?"高画質化を中止":"高画質化")+"　"+sumiDone+" 枚保存"+
                        (sumiFailed==0?"":"・"+sumiFailed+" 枚失敗")+
                        (stopped?"・"+sumiCancelled+" 枚中止":"");
                    if(refreshSumiPopup!=null)refreshSumiPopup();
                    string detail=error??(sumiDone>0?lastOutput:"");
                    if(retrySequence.HasValue || IsTransferring)RefreshSummary();
                    else SetResult(sumiMessage+"　"+detail,sumiMessage+(error!=null?"　"+error:""));
                }
            }
        }
        async Task Compute(SumiJob job,string temp,CancellationToken token)
        {
            string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Sumi");
            var start=new ProcessStartInfo(Path.Combine(folder,"SumiWorker.exe")){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,WorkingDirectory=folder
            };
            var vars=start.EnvironmentVariables;
            vars["TE_SUMI_INPUT"]=job.Path;
            vars["TE_SUMI_DIGEST"]=job.Stamp.Digest;
            vars["TE_SUMI_RESULT"]=temp;
            vars["TE_SUMI_MODE"]=job.Mode;
            vars["TE_SUMI_SCALE"]=job.Scale.ToString();
            vars["TE_SUMI_TYPE"]=job.Type;
            vars["TE_SUMI_PROFILE"]=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file)),"SumiWebView");
            using(var parent=Process.GetCurrentProcess())vars["TE_SUMI_OWNER"]=parent.Id.ToString();
            using(var p=new Process{StartInfo=start})
            using(var limit=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var clock=Stopwatch.StartNew();
                var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var read=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                string backend="",size="",reason=null;
                limit.CancelAfter(TimeSpan.FromMinutes(3));
                decimal previous=-1;
                IProgress<decimal> progress=new Progress<decimal>(n=>{
                    if(!IsDisposed && queue.Count>0 && queue[0]==job) SumiProgress(n,(backend=="cpu" || backend=="cpu-simd"));
                });
                p.OutputDataReceived+=(s,e)=>{
                    string line=e.Data;
                    if(line==null){done.TrySetResult(true);return;}
                    if(line=="READ")read.TrySetResult(true);
                    else if(line.StartsWith("P "))
                    {
                        if(AdvanceSumi(line.Substring(2),ref previous))
                        {
                            limit.CancelAfter(TimeSpan.FromMinutes(3));
                            progress.Report(previous);
                        }
                    }
                    else if(line.StartsWith("BACKEND "))
                    {
                        backend=line.Substring(8);
                        if((backend=="cpu" || backend=="cpu-simd") && previous>=0) progress.Report(previous);
                    }
                    else if(line.StartsWith("DONE "))size=line.Substring(5);
                    else if(line.StartsWith("ERR "))
                    {
                        try{reason=Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(4)));}
                        catch(FormatException){reason="画像処理に失敗しました。";}
                    }
                };
                token.ThrowIfCancellationRequested();
                var reading=TrackRead(job.Path,Task.WhenAny(read.Task,done.Task));
                try {await Task.Run(()=>p.Start());}
                catch {done.TrySetResult(true);throw;}
                try
                {
                    p.BeginOutputReadLine();
                    using(limit.Token.Register(()=>{try{if(!p.HasExited)p.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}}))
                    {
                        await reading;
                        await done.Task;
                        await Task.Run(()=>p.WaitForExit());
                    }
                    token.ThrowIfCancellationRequested();
                    if(limit.IsCancellationRequested)throw new TimeoutException("3分間進捗がないため中止しました。");
                    if(p.ExitCode!=0 || size.Length==0)throw new IOException(reason??"高画質化に失敗しました。Sumi フォルダーと WebView2 を確認してください。");
                    job.Detail=methodNames[Array.IndexOf(modes,job.Mode)]+" "+backend+" "+size+"　"+clock.Elapsed.TotalSeconds.ToString("0.0")+" 秒";
                }
                finally
                {
                    done.TrySetResult(true);
                    if(!p.HasExited)try{p.Kill();}catch(InvalidOperationException){}
                }
            }
        }

        // Publish only complete results. A competing writer winning a name never
        // causes an overwrite, including when the original and output stems match.
        internal static string PublishSumi(string input,string temp,int scale,string type,SumiStamp stamp,CancellationToken token)
        {
            string dir=Path.GetDirectoryName(input);
            string ext=type=="jpeg"?"jpg":type;
            string suffix="_sumi_"+scale+"x";
            string stem=Path.GetFileNameWithoutExtension(input);
            int cap=Math.Min(216,246-dir.Length-suffix.Length-ext.Length);
            if(cap<1)throw new IOException("保存先のパスが長すぎます。");
            if(stem.Length>cap)stem=stem.Substring(0,Char.IsHighSurrogate(stem[cap-1])?cap-1:cap);
            string staged=Path.Combine(dir,".sumi-"+Guid.NewGuid().ToString("N")+".tmp");
            bool owned=false;
            try
            {
                using(var src=File.OpenRead(temp))
                using(var dst=new FileStream(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    owned=true;
                    if(src.Length==0)throw new InvalidDataException("出力が空です。");
                    src.CopyToAsync(dst,81920,token).GetAwaiter().GetResult();
                    dst.Flush(true);
                }
                // Prevent replacement between the final digest check and the atomic rename.
                using(var current=new FileStream(input,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan))
                {
                    if(current.Length!=stamp.Length || File.GetLastWriteTimeUtc(input).Ticks!=stamp.Modified || SumiDigest(current)!=stamp.Digest)
                        throw new IOException("元画像が変更されたため保存を中止しました。");
                    for(int n=1;n<=10000;n++)
                    {
                        token.ThrowIfCancellationRequested();
                        string name=Path.Combine(dir,stem+suffix+(n==1?"":" ("+n+")")+"."+ext);
                        try{ File.Move(staged,name); owned=false; return name; }
                        catch(IOException){if(!File.Exists(name) && !Directory.Exists(name))throw;}
                    }
                    throw new IOException("保存名の空きがありません。");
                }
            }
            finally{if(owned)File.Delete(staged);}
        }
    }
}
