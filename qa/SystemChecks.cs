using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        static int issues;
        static void VerifySystem(bool result, string label)
        {
            Console.WriteLine((result ? "PASS " : "FAIL ") + label);
            if (!result) issues++;
        }
        static void SessionSafety(string dir)
        {
            string file = Path.Combine(dir,"session.xml");
            var s = Session.Load(file);
            foreach (var pane in s.Panes) {
                pane.Tabs.Clear();
                for (int i=0; i<16; i++)
                    pane.Tabs.Add(new FolderTab(dir) { Alias="作業"+i, TabColor=i%9, Filter="*.png", Pinned=i==0 });
                pane.Index=7;
            }
            s.TabSets.Add(TabSet.Capture(s,"作業用"));
            var bytes=s.Snapshot();
            File.WriteAllBytes(file+".tmp",bytes);
            var read=Session.Load(file);
            VerifySystem(read.Panes.Sum(p=>p.Tabs.Count)==64 && read.Panes[2].Current.Alias=="作業7" &&
                read.Panes[2].Current.Filter=="*.png" && read.Panes[2].Current.TabColor==7 &&
                read.TabSets.Count==1 && read.Panes[0].Tabs[0].Pinned,"interrupted first save recovers 64 tabs and tab set");
            read.Layout=2;
            using (File.Open(file, FileMode.Create,FileAccess.ReadWrite,FileShare.None))
            {
                try { read.Save(file); } catch(IOException) {}
                VerifySystem(bytes.SequenceEqual(File.ReadAllBytes(file+".tmp")),"failed retry preserves last readable temporary snapshot");
            }
            read.Save(file);
            VerifySystem(Session.Load(file).Panes[0].Tabs.Count==16 && Session.Load(file).Layout==2,"retry installs recovered session");
            File.WriteAllBytes(file+".bak",bytes);
            File.WriteAllText(file,"<Session><Panes><PaneState/><PaneState/><PaneState/><PaneState/><PaneState><Tabs><FolderTab><Path>C:\\ghost</Path></FolderTab></Tabs></PaneState></Panes></Session>");
            var restored=Session.Load(file);
            VerifySystem(restored.Panes.Count==4 && restored.Panes[0].Tabs.Count==16,"fifth pane alone cannot hide a valid backup");
            File.WriteAllText(file,"<broken");
            File.WriteAllText(file+".tmp","<truncated");
            VerifySystem(Session.Load(file).TabSets.Count==1,"valid backup wins over truncated temporary data");
            s.Layout=3;
            File.WriteAllBytes(file,s.Snapshot());
            File.WriteAllBytes(file+".tmp",bytes);
            VerifySystem(Session.Load(file).Layout==3,"primary wins over leftover temporary data");
        }
        static void TransferSafety(string dir,string alias)
        {
            string source=Directory.CreateDirectory(Path.Combine(dir,"album")).FullName;
            Directory.CreateDirectory(Path.Combine(source,"sub"));
            Directory.CreateDirectory(Path.Combine(dir,"album2"));
            var method=typeof(Actions).GetMethod("ValidateTransfer", BindingFlags.Static|BindingFlags.NonPublic);
            Func<string[],string,bool,bool> blocked=(paths,dest,move)=>{
                if(method==null) return Actions.ContainsDestination(paths,dest) || move && Actions.AlreadyHere(paths,dest);
                try { method.Invoke(null,new object[]{paths,dest,move}); return false; }
                catch(TargetInvocationException e) { if(e.InnerException is IOException) return true; throw; }
            };
            VerifySystem(blocked(new[]{source},Path.Combine(alias,"album","sub"),false),"aliased descendant copy blocked");
            VerifySystem(blocked(new[]{source},Path.Combine(alias,"album"),true),"aliased self move blocked");
            VerifySystem(blocked(new[]{source},alias,true),"aliased same-parent move blocked");
            VerifySystem(blocked(new[]{Path.Combine(dir,"album2"),source},Path.Combine(alias,"album","sub"),true),"unsafe second source blocks entire batch");
            VerifySystem(!blocked(new[]{source},Path.Combine(alias,"album2"),true),"sibling with common prefix allowed");
            VerifySystem(!blocked(new[]{source},alias,false),"copy beside original still allowed");
            VerifySystem(blocked(new[]{Path.Combine(alias,"album")},Path.Combine(source,"sub"),true),"reverse alias move blocked");
        }
        static async Task WatchSafety(MainWindow w,string dir)
        {
            var pane=w.Panes[0];
            var album=Directory.CreateDirectory(Path.Combine(dir,"album")).FullName;
            string later=Path.Combine(album,"2.png");
            File.WriteAllBytes(later,SolidPng(Color.Red));
            var stamp=Directory.GetLastWriteTimeUtc(album);
            pane.AddTab(dir,false);
            pane.SetView(true);
            await Until(()=>InspectTileColor(pane,"album",Color.Red),6500,"initial album");
            File.WriteAllBytes(Path.Combine(album,"1.png"),SolidPng(Color.Blue));
            Directory.SetLastWriteTimeUtc(album,stamp);
            await Task.Delay(1600);
            VerifySystem(InspectTileColor(pane,"album",Color.Blue),"changed folder cover with restored directory date");
            string empty=Directory.CreateDirectory(Path.Combine(dir,"empty")).FullName;
            string image=Path.Combine(empty,"same.png");
            byte[] red=SolidPng(Color.Red),blue=SolidPng(Color.Blue);
            int size=Math.Max(red.Length,blue.Length);
            Array.Resize(ref red,size); Array.Resize(ref blue,size);
            File.WriteAllBytes(image,red);
            var ts=File.GetLastWriteTimeUtc(image);
            Size content;
            using (var cached=w.Cache.Read(Entry.From(new FileInfo(image),ThumbnailCache.Volume(empty)),new Size(256,256),CancellationToken.None,out content)) {}
            w.Cache.Flush();
            File.Delete(image);
            pane.AddTab(empty,true);
            await Until(()=>pane.Status.Text.Contains("空です"),5000,"empty folder loaded");
            File.WriteAllBytes(image,blue);
            File.SetLastWriteTimeUtc(image,ts);
            await Until(()=>pane.List.VirtualListSize==1 && pane.List.Items[0].ImageIndex>=2,6500,"insert into empty folder");
            VerifySystem(InspectTileColor(pane,"same.png",Color.Blue),"empty folder notifications reject stale same-length same-date image");
            pane.SetView(false);
            int count=pane.List.LargeImageList.Images.Count;
            pane.ReleaseUnusedTiles();
            VerifySystem(count>2 && pane.List.LargeImageList.Images.Count==2,"inactive single thumbnail released");
        }
        [STAThread]
        internal static int SystemMain(string[] args)
        {
            root=Path.GetFullPath(args[0]);
            if (!File.Exists(Path.Combine(root,".tabexplorer-qa")) || !File.Exists(Path.Combine(args[1],".tabexplorer-qa"))) return 9;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            SessionSafety(Directory.CreateDirectory(Path.Combine(root,"recovery")).FullName);
            TransferSafety(root,args[1]);
            string file=Path.Combine(root,"profile","session.xml");
            var model=Session.Load(file);
            foreach(var p in model.Panes) p.Current.Path=root;
            model.Save(file);
            using(var w=new MainWindow(file)){
                w.Shown+=async (s,e)=>{
                    try {
                        if(!IsWindowVisible(w.Handle)) ShowWindow(w.Handle,4);
                        await WatchSafety(w,Directory.CreateDirectory(Path.Combine(root,"live")).FullName);
                    } catch(Exception ex){ Console.WriteLine(ex); issues++; }
                    finally { w.Close(); }
                };
                Application.Run(w);
            }
            Console.WriteLine("ISSUES " + issues);
            return issues;
        }
    }
    static class SystemProbe
    {
        [STAThread] static int Main(string[] args){return Check.SystemMain(args);}
    }
}


