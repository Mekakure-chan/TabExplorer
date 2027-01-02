using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Actions
    {
        internal static void TrackAudio(string path, bool writing)
        {
            if (writing) staging.TryAdd(path,0);
            else { byte ignored; staging.TryRemove(path,out ignored); }
        }
    }
    internal static class VideoVolume
    {
        const string Archive = "https://www.gyan.dev/ffmpeg/builds/packages/ffmpeg-9.1-essentials_build.zip";
        const string ArchiveHash = "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd";
        const string EngineHash = "ed8f66cb877087a96f5bbb40a2944f0e764f2ad8870d5cb647360d912e62bc07";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        internal static bool Accept(string path)
        {
            return path != null && Regex.IsMatch(path, @"\.(mp4|m4v|mov|mkv)\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        }
        static string Hash(string path)
        {
            using(var f=File.OpenRead(path)) return ReleaseUpdate.Hash(f);
        }
        internal static void Prepare(string engine, CancellationToken token, Action<string> report)
        {
            if(File.Exists(engine))
            {
                if(Hash(engine)!=EngineHash) throw new IOException("FFmpeg の整合性を確認できません。");
                return;
            }
            string dir=Path.GetDirectoryName(engine);
            Directory.CreateDirectory(dir);
            string part=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                var req=(HttpWebRequest)WebRequest.Create(Archive);
                req.AllowAutoRedirect=false;
                req.Timeout=req.ReadWriteTimeout=30000;
                using(token.Register(req.Abort))
                using(var response=(HttpWebResponse)req.GetResponse())
                using(var stream=response.GetResponseStream())
                using(var zip=new FileStream(part+".zip",FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose))
                {
                    if(response.StatusCode!=HttpStatusCode.OK) throw new IOException("FFmpeg を取得できません。");
                    var buf=new byte[65536];
                    int n, last=-1;
                    while((n=stream.Read(buf,0,buf.Length))>0)
                    {
                        token.ThrowIfCancellationRequested();
                        if(zip.Length+n>119467219)throw new InvalidDataException();
                        zip.Write(buf,0,n);
                        int pct=(int)(zip.Length*100/119467219);
                        if(pct!=last){last=pct;report("準備 "+pct+"%");}
                    }
                    zip.Position=0;
                    if(ReleaseUpdate.Hash(zip)!=ArchiveHash)throw new InvalidDataException();
                    zip.Position=0;
                    using(var z=new ZipArchive(zip,ZipArchiveMode.Read))
                    using(var input=z.GetEntry("ffmpeg-9.1-essentials_build/bin/ffmpeg.exe").Open())
                    using(var output=new FileStream(part,FileMode.CreateNew,FileAccess.Write))
                        input.CopyTo(output);
                }
                token.ThrowIfCancellationRequested();
                if(Hash(part)!=EngineHash)throw new InvalidDataException();
                File.Move(part,engine);
            }
            finally { if(File.Exists(part))File.Delete(part); }
        }
        static string Run(string engine,string args,CancellationToken token)
        {
            var info=new ProcessStartInfo(engine,"-hide_banner -nostdin -nostats -xerror -n -filter_threads 1 "+args){
                WorkingDirectory=Path.GetDirectoryName(engine),UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardError=true,StandardErrorEncoding=Encoding.UTF8};
            info.EnvironmentVariables.Remove("FFREPORT");
            using(var p=new Process{StartInfo=info})
            {
                token.ThrowIfCancellationRequested();
                p.Start();
                using(token.Register(delegate {
                    try { if(!p.HasExited)p.Kill(); } catch(InvalidOperationException){} catch(System.ComponentModel.Win32Exception){}
                }))
                {
                    try {p.PriorityClass=ProcessPriorityClass.BelowNormal;}
                    catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                    var log=new StringBuilder();
                    char[] buf=new char[4096];int n;
                    while((n=p.StandardError.Read(buf,0,buf.Length))>0)
                    {
                        log.Append(buf,0,n);
                        if(log.Length>32768)log.Remove(0,16384);
                    }
                    p.WaitForExit();
                    token.ThrowIfCancellationRequested();
                    if(p.ExitCode!=0)throw new IOException("音声なし、未対応形式、破損、または書き込みエラー");
                    return log.ToString();
                }
            }
        }
        static double Value(string log,string name)
        {
            var matches=Regex.Matches(log,"\""+name+"\"\\s*:\\s*\"(-?[0-9]+(?:\\.[0-9]+)?)\"");
            if(matches.Count==0)throw new InvalidDataException("無音または短すぎるため測定できません。");
            return double.Parse(matches[matches.Count-1].Groups[1].Value,Inv);
        }
        internal static string ConvertVideo(string engine,string source,CancellationToken token, Action<string> report)
        {
            if(!Accept(source)||!Path.IsPathRooted(source)||source.Contains("\""))throw new InvalidDataException();
            string folder=Path.GetDirectoryName(source), ext=Path.GetExtension(source).ToLowerInvariant();
            string format=ext==".mkv"?"matroska":ext==".mov"?"mov":"mp4";
            string input="-protocol_whitelist file -threads 1 -f "+(format=="matroska"?"matroska":"mov")+" -i \""+source+"\" ";
            string temp=Path.Combine(folder,".te-audio-"+Guid.NewGuid().ToString("N")+".tmp");
            using(var guard=File.Open(source,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                report("測定中");
                string log=Run(engine,input+"-map 0:a:0 -af loudnorm=I=-16:TP=-1.5:LRA=50:print_format=json -f null -",token);
                double loudness=Value(log,"input_i"), peak=Value(log,"input_tp");
                // A single gain preserves the dynamics of speech and music within this video.
                double gain=Math.Min(-16-loudness,-1.5-peak);
                token.ThrowIfCancellationRequested();
                report("保存中");
                Actions.TrackAudio(temp,true);
                try
                {
                    // An explicit no-op keeps the input flags and prevents FFmpeg from
                    // marking the first of several unselected subtitle tracks as default.
                    Run(engine,input+"-map 0 -map_metadata 0 -map_chapters 0 -disposition +0 -c copy -c:a:0 aac -threads:a:0 1 -b:a:0 256k -filter:a:0 volume="+
                        gain.ToString("0.00",Inv)+"dB -f "+format+" \""+temp+"\"",token);
                    if(new FileInfo(temp).Length==0)throw new InvalidDataException();
                    token.ThrowIfCancellationRequested();
                    string stem=Path.Combine(folder,Path.GetFileNameWithoutExtension(source)+"_音量調整");
                    for(int i=1;i<=999;i++)
                    {
                        string dest=stem+(i==1?"":" ("+i+")")+ext;
                        if(File.Exists(dest)||Directory.Exists(dest))continue;
                        File.Move(temp,dest);
                        return Path.GetFileName(dest)+"  "+gain.ToString("+0.0;-0.0;0.0",Inv)+" dB";
                    }
                    throw new IOException("同名ファイルが多すぎます。");
                }
                finally
                {
                    try { if(File.Exists(temp))File.Delete(temp); }
                    finally { Actions.TrackAudio(temp,false); }
                }
            }
        }
    }
}
