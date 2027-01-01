using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;

namespace TabExplorer
{
    static class CacheChecks
    {
        static string volume;
        static readonly Size tile = new Size(192,120);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct Io { public ulong Reads,Writes,Other,ReadBytes,WriteBytes,OtherBytes; }
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool GetProcessIoCounters(IntPtr process, out Io io);
        static void Compare(string root, string path, bool warm)
        {
            var inputs = new DirectoryInfo(path).GetDirectories().OrderBy(d => d.Name).ToArray();
            Test(inputs.Length == 1000, "1000 folders");
            var proc = Process.GetCurrentProcess();
            Io start, end;
            GetProcessIoCounters(proc.Handle,out start);
            var watch = Stopwatch.StartNew();
            using (var c = new ThumbnailCache(root,new CacheSettings()))
            {
                foreach (var d in inputs)
                {
                    Size visible;
                    using (var image = c.Read(Entry.From(d,volume),tile,CancellationToken.None,out visible))
                        if (image == null) throw new Exception("missing cover " + d.Name);
                }
                c.Flush();
                watch.Stop();
                GetProcessIoCounters(proc.Handle,out end);
                Console.WriteLine("{0} ms={1} scans={2} originals={3} hits={4} metadata={5} process_read={6} process_write={7}",
                    warm ? "warm" : "cold",watch.ElapsedMilliseconds,c.Scans,c.Originals,c.DiskHits,c.Checks,
                    end.ReadBytes-start.ReadBytes,end.WriteBytes-start.WriteBytes);
                Console.WriteLine(c.Status());
                Test(warm ? c.Originals==0 && c.Scans==0 && c.DiskHits==2000 :
                     c.Originals==1000 && c.Scans==1000, "cover source I/O matched expected count");
            }
        }
        static void Test(bool result, string label)
        {
            if (!result) throw new Exception("FAIL " + label);
            Console.WriteLine("PASS " + label);
        }
        static Bitmap Read(ThumbnailCache c, string path, bool force = false)
        {
            var entry = Entry.From(Directory.Exists(path) ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path),volume);
            entry.ForcePicture = force;
            Size size;
            return c.Read(entry, tile, CancellationToken.None, out size);
        }
        static int Pixel(ThumbnailCache c, string path, bool force = false)
        {
            using (var image = Read(c,path,force)) return image.GetPixel(96,65).ToArgb();
        }
        static void Paint(string path, Color color)
        {
            using (var image = new Bitmap(320,220))
            using (var g = Graphics.FromImage(image))
            {
                g.Clear(color);
                image.Save(path, ImageFormat.Png);
            }
        }
        public static int Main(string[] args)
        {
            try
            {
                string root = Path.GetFullPath(args[0]);
                Directory.CreateDirectory(root);
                volume = ThumbnailCache.Volume(root);
                Test(volume != null,"local volume ID");
                Test(ThumbnailCache.Within(@"C:\Test\child",@"c:\test\") &&
                     !ThumbnailCache.Within(@"C:\Test2",@"C:\Test"),"exclusion honors case and separator boundaries");
                if (args.Length==3) { Compare(root,args[2],args[1]=="warm"); return 0; }
                string album = Directory.CreateDirectory(Path.Combine(root,"album")).FullName;
                string alpha = Path.Combine(root,"alpha.png");
                string empty = Directory.CreateDirectory(Path.Combine(root,"empty")).FullName;
                string first = Path.Combine(album,"2.png"), next = Path.Combine(album,"10.png");
                string file;
                var options = new CacheSettings();
                // Compare a small, unscaled PNG with asymmetric alpha over a restart.
                string pattern = Path.Combine(root,"corners.png");
                if (args[1]=="cold")
                {
                    using(var bitmap = new Bitmap(39,27))
                    {
                        bitmap.SetPixel(0,0,Color.Red);
                        bitmap.SetPixel(38,26,Color.FromArgb(128,0,0,255));
                        bitmap.SetPixel(18,14,Color.Lime);
                        bitmap.Save(pattern,ImageFormat.Png);
                    }
                }
                using (var c = new ThumbnailCache(Path.Combine(root,"pattern-test"),options))
                {
                    Size actual;
                    var offline = Entry.From(new FileInfo(pattern));
                    offline.Offline = offline.ForcePicture = true;
                    using (var skipped = c.Read(offline,tile,CancellationToken.None,out actual))
                        Test(offline.Image && !offline.AutoThumbnail && skipped == null && actual.IsEmpty &&
                             offline.ForcePicture, "offline image bypasses automatic and forced reads " + args[1]);
                    var entry = Entry.From(new FileInfo(pattern),volume);
                    for(int run=0;run<2;run++)
                    using(var output = c.Read(entry,new Size(39,27),CancellationToken.None,out actual))
                    {
                        var half = output.GetPixel(38,26);
                        Test(actual==new Size(39,27) && output.GetPixel(0,0).ToArgb()==Color.Red.ToArgb() &&
                             half.A==128 && half.B>=253 && output.GetPixel(1,20).A==0 &&
                             output.GetPixel(18,14).ToArgb()==Color.Lime.ToArgb(),"PNG corners, channel order and alpha " + args[1] + " " + run);
                    }
                    Test(c.Originals==(args[1]=="cold"?1:0) && c.DiskHits==(args[1]=="cold"?0:1) &&
                         c.MemoryHits==1, "PNG cache hits " + args[1]);
                }
                if (args[1] == "cold")
                {
                    Paint(first,Color.Red);
                    Paint(next,Color.Blue);
                    using (var c = new ThumbnailCache(root,options))
                    {
                        c.Changed(album,new HashSet<string>{first},volume);
                        c.Flush();
                        Test(!File.Exists(c.DatabasePath),"details-only notifications create no database");
                        Test(Pixel(c,album)==Color.Red.ToArgb() && c.Scans==1 && c.Originals==1,"first cover");
                        Test(Pixel(c,first)==Color.Red.ToArgb() && c.Originals==1,"same pixels in cover and image");
                        Test(Read(c,empty)==null && Read(c,empty)==null && c.Scans==2,"empty folder memoized");
                        Paint(alpha,Color.FromArgb(105,90,120,180));
                        Pixel(c,alpha);
                        c.Flush();
                        Console.WriteLine(c.Status());
                        Test(c.Writes>=3 && File.Exists(c.DatabasePath),"persistent database committed");
                    }
                    return 0;
                }
                using (var c = new ThumbnailCache(root,options))
                {
                    file = c.DatabasePath;
                    Test(Pixel(c,album)==Color.Red.ToArgb() && Read(c,empty)==null &&
                        c.Scans==0 && c.Originals==0 && c.DiskHits==3,"restart hits including empty folder");
                    Test(Math.Abs(Color.FromArgb(Pixel(c,alpha)).A-105)<=1 && c.Originals==0,"transparent PNG restored from disk");
                    Size drawn;
                    var large = Entry.From(new FileInfo(alpha),volume);
                    using(var b=c.Read(large,new Size(256,256),CancellationToken.None,out drawn))
                        Test(drawn.Width==256 && c.Originals==1 && Math.Abs(b.GetPixel(128,128).A-105)<=1,
                             "upgrade standard thumbnail to large without stretching");
                    using(var b=c.Read(large,new Size(200,200),CancellationToken.None,out drawn))
                        Test(drawn.Width==200 && c.Originals==1,"new large thumbnail reusable before flush");
                    using(var b=c.Read(large,new Size(54,54),CancellationToken.None,out drawn))
                        Test(drawn.Width==54 && c.Originals==1 && Math.Abs(b.GetPixel(27,27).A-105)<=1,
                             "selection size reuses large image and preserves alpha");
                    var stamp = Directory.GetLastWriteTimeUtc(album);
                    Paint(first, Color.Green);
                    File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddMinutes(-2));
                    Directory.SetLastWriteTimeUtc(album,stamp);
                    Test(Pixel(c,album)==Color.Green.ToArgb() && c.Scans==0,"changed child, unchanged directory timestamp");
                    File.Delete(first);
                    Test(Pixel(c,album)==Color.Blue.ToArgb(),"deleted first image replaced");
                    Paint(first,Color.Red);
                    Directory.SetLastWriteTimeUtc(album,DateTime.UtcNow.AddMinutes(-1));
                    Test(Pixel(c,album)==Color.Red.ToArgb(),"earlier file appears in natural order");
                    long n = c.Originals;
                    Test(Pixel(c,album,true)==Color.Red.ToArgb() && c.Originals>n,"force regeneration");
                    n = c.Originals;
                    c.Changed(album,new HashSet<string>{first},volume);
                    Test(Pixel(c,first)==Color.Red.ToArgb() && c.Originals>n,"watcher overrides identical timestamps");
                    c.Flush();
                    c.ClearFolder(album);
                    n=c.Originals;
                    Pixel(c,alpha);
                    Test(c.Originals==n && Pixel(c,album)==Color.Red.ToArgb() && c.Originals==n+1,
                        "clear only selected folder, preserve unrelated disk thumbnails");
                }
                File.WriteAllText(file,"broken-test-db");
                using (var c = new ThumbnailCache(root,options))
                {
                    Test(Pixel(c,album)==Color.Red.ToArgb(),"damaged store still displays");
                    c.Flush();
                    Test(c.Writes>=2,"damaged database rebuilt");
                    c.Clear();
                    Test(!File.Exists(file) && File.Exists(first),"clear does not touch source");
                    Pixel(c,first);
                    c.Clear();
                    c.Flush();
                    Test(!File.Exists(file),"clear cannot be undone by deferred encoding");
                    c.Configure(new CacheSettings { Excluded = new[]{root} });
                    long before=c.Writes;
                    Test(Pixel(c,album)==Color.Red.ToArgb(),"excluded image still displays");
                    c.Flush();
                    Test(c.Writes==before,"excluded folder and children do not persist");
                    c.Configure(new CacheSettings { Disk = false },true);
                    Pixel(c,album);
                    c.Flush();
                    Test(!File.Exists(file),"memory-only mode");
                    string dest = Directory.CreateDirectory(Path.Combine(root,"custom")).FullName;
                    c.Configure(new CacheSettings { Location = dest });
                    Pixel(c,album);
                    c.Flush();
                    Test(c.DatabasePath.StartsWith(dest) && File.Exists(c.DatabasePath),"relocated cache");
                }
                string unwritable = Path.Combine(root,"blocked");
                string damaged = Directory.CreateDirectory(Path.Combine(root,"several-damaged")).FullName;
                for(int i=1;i<=6;i++) File.WriteAllBytes(Path.Combine(damaged,i+".jpg"),new byte[]{1,2,3});
                Paint(Path.Combine(damaged,"7.png"),Color.Gold);
                string gifAlbum=Directory.CreateDirectory(Path.Combine(root,"gif-cover")).FullName;
                string gifPath=Path.Combine(gifAlbum,"01.GIF");
                using (var image=new Bitmap(320,220))
                {
                    using (var g=Graphics.FromImage(image)) g.Clear(Color.Red);
                    image.Save(gifPath,ImageFormat.Gif);
                }
                string legacy=Path.Combine(root,"legacy");
                string legacyFile;
                using(var c = new ThumbnailCache(legacy,options))
                {
                    legacyFile=c.DatabasePath;
                    Pixel(c,alpha);
                    c.Flush();
                }
                using(var store=new ThumbnailStore(legacyFile,2048))
                {
                    var keyMethod=typeof(ThumbnailCache).GetMethod("Key", System.Reflection.BindingFlags.NonPublic |
                        System.Reflection.BindingFlags.Static);
                    string key=(string)keyMethod.Invoke(null,new object[]{volume,damaged});
                    string parent=(string)keyMethod.Invoke(null,new object[]{volume,root});
                    string gifKey=(string)keyMethod.Invoke(null,new object[]{volume,gifAlbum});
                    store.Put(gifKey,parent,Directory.GetLastWriteTimeUtc(gifAlbum).Ticks,-1,new byte[]{10});
                    store.Put(key,parent,Directory.GetLastWriteTimeUtc(damaged).Ticks,-1,
                        System.Text.Encoding.UTF8.GetBytes("1.jpg\n2.jpg\n3.jpg\n4.jpg\n"));
                }
                using(var c = new ThumbnailCache(legacy,options))
                {
                    Test(Pixel(c,damaged)==Color.Gold.ToArgb() && c.Scans==1 && c.DiskHits==1,
                        "refresh old cover list and skip broken files");
                    Test(Pixel(c,damaged)==Color.Gold.ToArgb() && c.Scans==1,"reuse extended cover");
                    Test(Color.FromArgb(Pixel(c,gifAlbum)).R > 220 && c.Scans == 2,"old empty cover now finds GIF");
                    Test(Color.FromArgb(Pixel(c,gifAlbum)).R > 220 && c.Scans == 2,"GIF cover list cached");
                }
                using(var c=new ThumbnailCache(Path.Combine(root,"busy"),options))
                {
                    Pixel(c,alpha);
                    c.Flush();
                    using(var other=new ThumbnailStore(c.DatabasePath,2048))
                    {
                        other.Batch(()=>{
                            Pixel(c,first);
                            c.Flush();
                            Test(c.Problem.Length>0,"database busy triggers temporary pause");
                        });
                    }
                    long orig=c.Originals, count=c.Writes;
                    Thread.Sleep(5300);
                    Pixel(c,first);
                    c.Flush();
                    Test(c.Problem.Length==0 && c.Originals==orig && c.Writes>count,"retry failed transaction without another image read");
                }
                using(var c=new ThumbnailCache(Path.Combine(root,"busy"),options))
                    Test(Pixel(c,first)==Color.Red.ToArgb() && c.DiskHits==1,"retry persisted after restart");
                using(var c = new ThumbnailCache(Path.Combine(root,"more"),options))
                {
                    Test(Pixel(c,damaged)==Color.Gold.ToArgb(),"folder displays the seventh image after six damaged files");
                    long decodes=c.Originals;
                    Test(Pixel(c,damaged)==Color.Gold.ToArgb() && c.Originals==decodes,"second pane skips known damaged candidates");
                    Test(Pixel(c,damaged,true)==Color.Gold.ToArgb() && c.Originals==decodes+7,"forced refresh retries damaged candidates");
                    c.Clear();
                    long before=c.Originals;
                    var readers=Enumerable.Range(0,6).Select(i=>System.Threading.Tasks.Task.Run(()=>Pixel(c,alpha))).ToArray();
                    System.Threading.Tasks.Task.WaitAll(readers);
                    Test(c.Originals==before+1 && readers.All(t=>t.Result==readers[0].Result),"six concurrent requests decode a source once");
                }
                File.WriteAllText(unwritable,"preserve");
                using (var c = new ThumbnailCache(unwritable,options))
                    Test(Pixel(c,album)==Color.Red.ToArgb() && File.ReadAllText(unwritable)=="preserve" &&
                        c.Problem.Length>0,"unavailable cache falls back without overwriting user files");
                byte[] wrapped=null;
                byte[] plain = { 3,5,7,9 };
                byte[] packet;
                using(var cipher=new ThumbnailCipher(null, b => wrapped=b))
                {
                    packet=cipher.Transform("A", 1,4,plain,true);
                    Test(!packet.SequenceEqual(cipher.Transform("A",1,4,plain,true)), "fresh nonce per record");
                }
                using(var cipher=new ThumbnailCipher(wrapped, b => {throw new Exception();}))
                {
                    Test(plain.SequenceEqual(cipher.Transform("A",1,4,packet,false)),"wrapped key survives reopen");
                    bool rejected=false;
                    try { cipher.Transform("B",1,4,packet,false); }
                    catch(System.Security.Cryptography.CryptographicException) { rejected=true; }
                    Test(rejected,"record cannot be swapped to another path");
                    packet[packet.Length-1]^=1;
                    rejected=false;
                    try { cipher.Transform("A",1,4,packet,false); }
                    catch(System.Security.Cryptography.CryptographicException) { rejected=true; }
                    Test(rejected,"corrupt payload rejected");
                }
                using (var store = new ThumbnailStore(Path.Combine(root,"quota.db"),4))
                {
                    var bytes = new byte[86000];
                    new Random(4).NextBytes(bytes);
                    for(int i=0;i<120;i++)
                    {
                        store.Put(i.ToString("X8"),"A",i,0,bytes);
                        store.Trim(false);
                        if (store.FileBytes>4194304) throw new Exception("capacity");
                    }
                    long born,used;
                    Test(store.Count<50 && store.Get("00000077",119,0,out born,out used)!=null,"bounded eviction retains recent items");
                }
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
