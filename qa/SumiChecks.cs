using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TabExplorer
{
    static partial class Check
    {
        static void CheckSumiSave()
        {
            decimal last=-1;
            Assert(MainWindow.AdvanceSumi("12",ref last) && MainWindow.AdvanceSumi("12.39",ref last) &&
                MainWindow.AdvanceSumi("12.79",ref last) && last==12.79m,
                "completed tiles count as progress within one percent");
            Assert(!MainWindow.AdvanceSumi("12.79",ref last) && !MainWindow.AdvanceSumi("12",ref last) &&
                !MainWindow.AdvanceSumi("78,9",ref last) && !MainWindow.AdvanceSumi("101",ref last) &&
                last==12.79m && MainWindow.AdvanceSumi("95",ref last),
                "stale or invalid updates do not keep the worker alive");
            Assert(WebViewSetup.Official(new Uri("https://go.microsoft.com/fwlink/")) &&
                !WebViewSetup.Official(new Uri("http://go.microsoft.com/fwlink/")) &&
                !WebViewSetup.Official(new Uri("https://fake-microsoft.com/")) &&
                !WebViewSetup.Official(new Uri("https://go.microsoft.com.example.org/")) &&
                !WebViewSetup.Official(new Uri("https://go.microsoft.com:8888/")),
                "SUMI accepts only Microsoft HTTPS distribution hosts and default ports");
            Assert(!WebViewSetup.Trusted(typeof(Check).Assembly.Location),
                "SUMI rejects the unsigned test application as an installer");
            var dir=Directory.CreateDirectory(Path.Combine(root,"sumi")).FullName;
            var input=Path.Combine(dir,"朝.png");
            var temp=Path.Combine(dir,"output.tmp");
            File.WriteAllText(input,"source");
            File.WriteAllText(temp,"converted");
            var stamp=MainWindow.ReadSumiStamp(input);
            string existing=Path.Combine(dir,"朝_sumi_2x.png");
            File.WriteAllText(existing,"keep");
            Func<string> save=()=>MainWindow.PublishSumi(input,temp,2,"png",stamp,CancellationToken.None);
            var writes=new[]{Task.Run(save),Task.Run(save)};
            Task.WaitAll(writes);
            Assert(writes.Select(t=>Path.GetFileName(t.Result)).OrderBy(n=>n).SequenceEqual(
                new[]{"朝_sumi_2x (2).png","朝_sumi_2x (3).png"}) &&
                writes.All(t=>File.ReadAllText(t.Result)=="converted") &&
                File.ReadAllText(existing)=="keep" && File.ReadAllText(input)=="source","SUMI concurrent save preserves originals and uses distinct serials");
            Assert(MainWindow.PublishSumi(input,temp,3,"jpeg",stamp,CancellationToken.None)==Path.Combine(dir,"朝_sumi_3x.jpg"),"SUMI JPEG suffix");
            bool cancel=false,stale=false,empty=false;
            try{MainWindow.PublishSumi(input,temp,2,"png",stamp,new CancellationToken(true));}
            catch(OperationCanceledException){cancel=true;}
            File.WriteAllText(input,"edited");
            File.SetLastWriteTimeUtc(input,new DateTime(stamp.Modified,DateTimeKind.Utc));
            try{save();throw new Exception("same-length changed image was published");}
            catch(IOException){Assert(!File.Exists(Path.Combine(dir,"朝_sumi_2x (4).png")),"SUMI rejects different contents even when length and timestamp match");}
            File.AppendAllText(input,"changed");
            try{save();}catch(IOException){stale=true;}
            File.WriteAllText(temp,"");
            try{save();}catch(InvalidDataException){empty=true;}
            Assert(cancel && stale && empty && Directory.GetFiles(dir).Length==6 &&
                !Directory.EnumerateFiles(dir,".sumi-*").Any(),"SUMI rejects cancelled, stale and empty saves without leaving partial files");
        }
    }
}
