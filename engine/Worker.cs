using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

internal static class Worker
{
    const string Origin = "https://sumi.example/";
    static CoreWebView2Controller controller;
    static FileStream output;
    static bool finished;
    static int code = 1;
    static string Arg(string key) { return Environment.GetEnvironmentVariable("TE_SUMI_" + key); }
    static void Send(string line) { Console.WriteLine(line); Console.Out.Flush(); }
    static void Fail(string error)
    {
        if (finished) return;
        Send("ERR " + Convert.ToBase64String(Encoding.UTF8.GetBytes(error)));
        Finish(1);
    }
    static void Finish(int status)
    {
        if (finished) return;
        finished = true;
        code = status;
        Application.ExitThread();
    }

    static async void Start(Form host)
    {
        try
        {
            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
            var parent = Process.GetProcessById(Int32.Parse(Arg("OWNER")));
            var monitor = new Timer { Interval = 1000 };
            monitor.Tick += (s,e) => { if (parent.HasExited) Finish(2); };
            monitor.Start();
            string scale = Arg("SCALE"), mode = Arg("MODE"), type = Arg("TYPE");
            if ((scale != "2" && scale != "3" && scale != "4") ||
                (mode != "fast" && mode != "quality" && mode != "resize") ||
                (type != "png" && type != "jpeg" && type != "webp")) throw new InvalidDataException();
            byte[] input;
            using (var stream = new FileStream(Arg("INPUT"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (stream.Length > 20*1024*1024) throw new IOException("入力画像は20 MBまでです。");
                input = new byte[(int)stream.Length];
                for (int pos=0;pos<input.Length;)
                {
                    int n=stream.Read(input,pos,input.Length-pos);
                    if (n==0) throw new EndOfStreamException();
                    pos+=n;
                }
            }
            Send("READ");
            string expected=Arg("DIGEST");
            if(!String.IsNullOrEmpty(expected))
            {
                using(var sha=System.Security.Cryptography.SHA256.Create())
                    if(Convert.ToBase64String(sha.ComputeHash(input))!=expected)
                        throw new IOException("待機中に元画像が変更されたため処理を中止しました。");
            }
            var env = await CoreWebView2Environment.CreateAsync(null,Arg("PROFILE"));
            controller = await env.CreateCoreWebView2ControllerAsync(host.Handle);
            controller.Bounds = new System.Drawing.Rectangle(0,0,96,96);
            var web = controller.CoreWebView2;
            Send("BROWSER "+web.BrowserProcessId);
            web.Settings.AreDevToolsEnabled=false;
            web.Settings.AreDefaultContextMenusEnabled=false;
            web.Settings.AreHostObjectsAllowed=false;
            web.Settings.AreDefaultScriptDialogsEnabled=false;
            web.Settings.IsPasswordAutosaveEnabled=false;
            web.NewWindowRequested += (s,e)=>e.Handled=true;
            web.PermissionRequested += (s,e)=>e.State=CoreWebView2PermissionState.Deny;
            string page = Origin+"index.html?scale="+scale+"&mode="+mode+"&type="+type;
            web.NavigationStarting += (s,e)=>{ if(e.Uri!=page)e.Cancel=true; };
            web.SetVirtualHostNameToFolderMapping("sumi.example",Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"web"),CoreWebView2HostResourceAccessKind.Deny);
            web.ProcessFailed += (s,e)=>Fail("画像処理プロセスが停止しました。"+e.ProcessFailedKind);
            web.NavigationCompleted += (s,e)=>{ Send("PAGE"); if(!e.IsSuccess)Fail("処理ページの読み込み失敗 "+e.WebErrorStatus); };
            web.WebMessageReceived += (s,e)=>{
                if(finished || e.Source!=page)return;
                try
                {
                    string m=e.TryGetWebMessageAsString();
                    if(m=="READY" && input!=null)
                    {
                        Send("READY");
                        const int chunk=196608;
                        for(int pos=0;pos<input.Length;pos+=chunk)
                            web.PostWebMessageAsString(Convert.ToBase64String(input,pos,Math.Min(chunk,input.Length-pos)));
                        web.PostWebMessageAsString("END");
                        input=null;
                    }
                    else if(m.StartsWith("DATA "))
                    {
                        if(output==null)output=new FileStream(Arg("RESULT"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                        if(m.Length>270000 || output.Length>80*1024*1024)throw new InvalidDataException();
                        var bytes=Convert.FromBase64String(m.Substring(5));
                        output.Write(bytes,0,bytes.Length);
                    }
                    else if(m.StartsWith("ERROR "))Fail(m.Substring(6));
                    else if(m.StartsWith("DONE "))
                    {
                        if(output==null || output.Length==0)throw new InvalidDataException();
                        output.Flush(true); output.Dispose(); output=null;
                        Send(m); Finish(0);
                    }
                    else if(m.StartsWith("P ") || m.StartsWith("BACKEND "))Send(m);
                }
                catch(Exception ex){ Fail(ex.Message); }
            };
            web.Navigate(page);
        }
        catch(WebView2RuntimeNotFoundException){ Fail("Microsoft Edge WebView2 Runtime が必要です。"); }
        catch(Exception ex){Fail(ex.Message);}
    }
    [STAThread] public static int Main()
    {
        if(String.IsNullOrEmpty(Arg("OWNER")))return 1;
        using(var host=new Form())
        {
            Application.ThreadException += (s,e)=>Fail(e.Exception.Message);
            var handle=host.Handle;
            host.BeginInvoke((Action)(()=>Start(host)));
            Application.Run();
            if(output!=null)output.Dispose();
            if(controller!=null)controller.Close();
        }
        return code;
    }
}
