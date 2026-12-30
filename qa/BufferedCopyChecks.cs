using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace TabExplorer
{
    static partial class Actions
    {
        // Call the cross-volume worker with isolated files, without asking
        // Windows to show prompts for the items we expect it to handle.
        internal static bool SeparateMoves(string path)
        {
            string src=Directory.CreateDirectory(Path.Combine(path,"mixed")).FullName;
            string dst=Directory.CreateDirectory(Path.Combine(path,"mixed-out")).FullName;
            string[] files=Enumerable.Range(0,4).Select(i=>Path.Combine(src,"f"+i+".txt")).ToArray();
            for(int i=0;i<4;i++) File.WriteAllText(files[i],"content"+i);
            File.SetAttributes(files[0],FileAttributes.ReadOnly);
            File.SetAttributes(files[2],FileAttributes.ReadOnly);
            try
            {
                bool[] shell;
                string conflict=Path.Combine(dst,"f3.txt");
                File.WriteAllText(conflict,"keep");
                var job=new TransferJob(null,0,files[0],true);
                var receipt=new MoveReceipt(4);
                if(TryBuffered(files,dst,null,job,receipt,out shell) || shell!=null || receipt.Completed!=0 ||
                    !files.All(File.Exists) || File.ReadAllText(conflict)!="keep" || !job.Route.Contains("同名")) return false;
                File.Delete(conflict);
                string folder=Directory.CreateDirectory(Path.Combine(src,"folder")).FullName;
                if(TryBuffered(new[]{files[0],folder},dst,null,job,receipt,out shell) ||
                   !Directory.Exists(folder) || Directory.EnumerateFileSystemEntries(dst).Any()) return false;
                var strict=new TransferJob(null,3,files[0],true,true);
                if(strict.Mode!=2 || TryBuffered(files,dst,null,strict,receipt,out shell) || shell!=null ||
                    !strict.WindowsReason.Contains("読み取り専用") || !files.All(File.Exists) ||
                    Directory.EnumerateFileSystemEntries(dst).Any()) return false;
                var cancel=new TransferJob(null,0,files[0],true){Cancelled=true};
                try { TryBuffered(files,dst,null,cancel,receipt,out shell); return false; }
                catch(OperationCanceledException)
                {
                    if(receipt.Completed!=0 || !files.All(File.Exists) || Directory.EnumerateFileSystemEntries(dst).Any()) return false;
                }
                job=new TransferJob(null,0,files[0],true);
                if(!TryBuffered(files,dst,null,job,receipt,out shell) || shell==null ||
                    !shell.SequenceEqual(new[]{true,false,true,false}) || receipt.Completed!=2 ||
                    !receipt.Remaining(files).SequenceEqual(new[]{files[0],files[2]}) ||
                    !job.Route.Contains("2件はWindows標準") || !job.Route.Contains("読み取り専用")) return false;
                for(int i=0;i<4;i++)
                {
                    string target=Path.Combine(dst,Path.GetFileName(files[i]));
                    if(File.Exists(files[i])!=shell[i] || File.Exists(target)==shell[i] ||
                        receipt.DestinationAt(i)!=(shell[i]?null:target) ||
                        File.ReadAllText(shell[i]?files[i]:target)!="content"+i) return false;
                }
                return job.Done==job.Total && job.Done>0;
            }
            finally
            {
                foreach(string f in files) if(File.Exists(f)) File.SetAttributes(f,FileAttributes.Normal);
            }
        }

        // Call the real movement and commit paths against isolated NTFS files.
        static void SetTestStream(string path,string stream,byte[] data)
        {
            using(var h=CreateFile(path+stream,0x40000000,FileShare.Read,IntPtr.Zero,
                                    FileMode.Create,0,IntPtr.Zero))
            {
                IOCheck(!h.IsInvalid);
                using(var file=new FileStream(h,FileAccess.Write)) file.Write(data,0,data.Length);
            }
        }

        internal static bool CheckMoveMetadata(string root)
        {
            string folder=Directory.CreateDirectory(Path.Combine(root,"move-stamps")).FullName;
            string src=Directory.CreateDirectory(Path.Combine(folder,"in")).FullName;
            string dst=Directory.CreateDirectory(Path.Combine(folder,"out")).FullName;
            var stamp=new DateTime(2025,1,10,1,2,3,DateTimeKind.Utc).AddTicks(1234);
            var attr=FileAttributes.Hidden|FileAttributes.NotContentIndexed|FileAttributes.Archive;
            string file=Path.Combine(src,"data.bin");
            File.WriteAllText(file,"check");
            SetTestStream(file,ZoneSuffix,new byte[]{1,2,3});
            File.SetAttributes(file,attr);
            File.SetCreationTimeUtc(file,stamp);
            File.SetLastWriteTimeUtc(file,stamp.AddMinutes(2));
            Directory.SetCreationTimeUtc(src,stamp);
            Directory.SetLastWriteTimeUtc(src,stamp.AddMinutes(3));
            var job=new TransferJob(null,0,src,true);
            var receipt=new MoveReceipt(1);
            bool[] shell;
            if(!TryBuffered(new[]{src},dst,null,job,receipt,out shell) || shell!=null ||
               receipt.Completed!=1 || Directory.Exists(src)) return false;
            string dir=Path.Combine(dst,"in"), final=Path.Combine(dir,"data.bin");
            if(File.GetCreationTimeUtc(final)!=stamp || File.GetLastWriteTimeUtc(final)!=stamp.AddMinutes(2) ||
               Directory.GetCreationTimeUtc(dir)!=stamp || Directory.GetLastWriteTimeUtc(dir)!=stamp.AddMinutes(3) ||
               (File.GetAttributes(final)&attr)!=attr || File.ReadAllText(final)!="check") return false;
            using(var z=OpenZone(final,ItemIdentity(final),false,false))
                if(!ReadZone(z,3).SequenceEqual(new byte[]{1,2,3})) return false;

            string other=Path.Combine(folder,"other.bin");
            File.WriteAllText(other,"keep");
            var node=new CopyNode{Path=other,Identity=ItemIdentity(final),Created=stamp,Modified=stamp,Attributes=attr};
            var before=File.GetLastWriteTimeUtc(other);
            try { CompleteMoveNode(node); }
            catch(IOException)
            {
                return File.GetLastWriteTimeUtc(other)==before &&
                       (File.GetAttributes(other)&FileAttributes.Hidden)==0 && File.ReadAllText(other)=="keep";
            }
            return false;
        }


        internal static bool CheckZoneMove(string root,string scenario)
        {
            string src=Directory.CreateDirectory(Path.Combine(root,"zone-"+scenario)).FullName;
            string dst=Directory.CreateDirectory(Path.Combine(src,"dest")).FullName;
            string dir=Directory.CreateDirectory(Path.Combine(src,"sub")).FullName;
            string source=Path.Combine(dir,"video.avi");
            File.WriteAllText(source,"video");
            var zone=scenario=="empty" ? new byte[0] : new byte[]{239,187,191,91,97,93,13,10,65,0,255};
            SetTestStream(source,ZoneSuffix,zone);
            bool folder=scenario=="folder";
            var job=new TransferJob(null,2,source,true,true);
            var receipt=new MoveReceipt(1);
            string final=Path.Combine(dst,"video.avi");
            if(scenario=="tamper" || scenario=="lost" || scenario=="changed")
            {
                var tree=new CopyTree{Moving=true,Temporary=final,Final=final};
                long bytes=0;
                int count=0;
                if(!PlanNode(tree,new FileInfo(source),final,job,ref bytes,ref count)) return false;
                File.WriteAllText(final,"video");
                tree.Nodes[0].Identity=ItemIdentity(final);
                var altered=(byte[])zone.Clone();
                altered[0]^=1;
                if(scenario!="lost") SetTestStream(final,ZoneSuffix,scenario=="tamper" ? altered : zone);
                if(scenario=="changed")
                {
                    SetTestStream(source,ZoneSuffix,altered);
                    File.SetLastWriteTimeUtc(source,tree.Nodes[0].Modified);
                }
                IntPtr ptr=Marshal.AllocHGlobal(4*MiB);
                try
                {
                    job.Begin(2*bytes,4,"verification");
                    try { VerifyAndRemove(tree,ptr,job,receipt,0,false); }
                    catch(IOException ex)
                    {
                        return receipt.Completed==0 && job.KeptCopy && File.Exists(source) && File.Exists(final)
                            && ex.InnerException!=null && (ex.InnerException.Message.Contains("ダウンロード情報") ||
                               ex.InnerException.Message.Contains("追加データ"));
                    }
                    return false;
                }
                finally { Marshal.FreeHGlobal(ptr); }
            }
            if(scenario=="other") SetTestStream(source,":other",zone);
            if(scenario=="oversize") SetTestStream(source,ZoneSuffix,new byte[MiB+1]);
            bool[] shell;
            bool moved=TryBuffered(new[]{folder ? dir : source},dst,null,job,receipt,out shell);
            if(scenario=="other" || scenario=="oversize")
                return !moved && shell==null && receipt.Completed==0 && File.Exists(source)
                    && !Directory.EnumerateFileSystemEntries(dst).Any();
            if(folder) final=Path.Combine(dst,"sub","video.avi");
            if(!moved || shell!=null || receipt.Completed!=1 || File.Exists(source) ||
               File.ReadAllText(final)!="video") return false;
            using(var h=OpenZone(final,ItemIdentity(final),false,false))
                return ReadZone(h,zone.Length).SequenceEqual(zone);
        }


        // Test the actual commit boundary using only two fresh fixture files.
        internal static bool RejectDamagedTail(string root)
        {
            string source=Path.Combine(root,"verify-source.bin");
            string dest=Path.Combine(root,"verify-target.bin");
            using(var stream=new FileStream(source,FileMode.CreateNew,FileAccess.Write))
            {
                stream.SetLength(32*MiB+1);
                stream.Position=stream.Length-1;
                stream.WriteByte(42);
            }
            File.Copy(source,dest);
            var job=new TransferJob(null,0,source,true);
            var receipt=new MoveReceipt(1);
            var tree=new CopyTree{Moving=true, Temporary=dest, Final=dest};
            long bytes=0;
            int count=0;
            if(!PlanNode(tree,new FileInfo(source),dest,job,ref bytes,ref count)) return false;
            tree.Nodes[0].Identity=ItemIdentity(dest);
            using(var stream=File.OpenWrite(dest))
            {
                stream.Position=bytes-1;
                stream.WriteByte(43);
            }
            using(var h=PinMoveNode(tree.Nodes[0],dest,false))
                Console.WriteLine("Verification low priority accepted: "+PreferInteractiveIO(h));
            var buffer=Marshal.AllocHGlobal(4*MiB);
            try
            {
                job.Begin(bytes,4,"verification");
                try { VerifyAndRemove(tree,buffer,job,receipt,0,true); }
                catch(IOException ex)
                {
                    return ex.InnerException is IOException && ex.InnerException.Message.Contains("内容が一致しません") &&
                        receipt.Completed==0 && job.KeptCopy && job.Done==bytes-1 &&
                        File.Exists(source) && File.Exists(dest);
                }
                return false;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    static partial class Check
    {
        static async Task CheckQueue(string path)
        {
            string src=Directory.CreateDirectory(Path.Combine(path,"queue-src")).FullName;
            string dst=Directory.CreateDirectory(Path.Combine(path,"queue-dst")).FullName;
            var names=new[]{"large","a","b","c","d"}.Select(n=>Path.Combine(src,n+".bin")).ToArray();
            long[] sizes={5000001,3000000,2000000,2000001,1};
            for(int i=0;i<names.Length;i++)
                using(var f=File.Open(names[i],FileMode.CreateNew,FileAccess.Write)) f.SetLength(sizes[i]);
            Func<bool,string[],TransferJob> job=(move,files)=>new TransferJob(null,0,files[0],move)
                { Files=files, Destination=dst };
            var main=job(false,new[]{names[0]});
            var other=job(true,new[]{names[1],names[2]});
            var previous=new[]{main};
            Assert(Actions.CanPass(other,previous) &&
                !Actions.CanPass(job(true,new[]{names[1],names[3]}),previous) &&
                !Actions.CanPass(job(false,other.Files),previous),
                "bulk queue respects total size, 5000000 boundary and copy exclusion");
            Assert(!Actions.CanPass(job(true,new[]{src}),previous) &&
                !Actions.CanPass(other,new[]{job(false,new[]{src})}) &&
                !Actions.CanPass(other,new[]{job(false,new[]{names[1]})}),
                "bulk queue blocks folders, ancestors and same source");
            var alias=job(false,new[]{Path.Combine(src,"sub","a.bin")});
            Directory.CreateDirectory(Path.GetDirectoryName(alias.Files[0]));
            File.WriteAllText(alias.Files[0],"collision");
            Assert(!Actions.CanPass(other,new[]{alias}),"bulk queue blocks same output name");
            string existing=Path.Combine(dst,"a.bin");
            File.WriteAllText(existing,"keep");
            Assert(!Actions.CanPass(other,previous) && File.ReadAllText(existing)=="keep",
                "bulk queue blocks an existing target");
            File.Delete(existing);
            var north = Path.Combine(src, "North", "Pending");
            var south = Path.Combine(src, "South", "Pending");
            var labels = TransferWindow.DestinationLabels(new[] { north, south, north, Path.GetPathRoot(src) });
            Assert(labels[north] == Path.Combine("North","Pending") && labels[south] == Path.Combine("South","Pending") &&
                labels[Path.GetPathRoot(src)] == Path.GetPathRoot(src), "transfer destinations disambiguate identical folder names");
            Assert(TransferWindow.DestinationLabels(new[] { north, north })[north] == "Pending",
                "repeat transfers to the same folder keep a short caption");
            var q=new TransferQueue();
            Assert(await q.Enqueue(null,main,main.Files,dst),"bulk queue starts head");
            var first=job(false,new[]{names[0]});
            var next=job(false,new[]{names[0]});
            var extra=job(true,new[]{names[4]});
            var firstTurn=q.Enqueue(null,first,first.Files,dst);
            var nextTurn=q.Enqueue(null,next,next.Files,dst);
            var side=q.Enqueue(null,other,other.Files,dst);
            var tail=q.Enqueue(null,extra,extra.Files,dst);
            Assert(await Task.WhenAny(side,Task.Delay(5000))==side && await side &&
                !firstTurn.IsCompleted && !nextTurn.IsCompleted && !tail.IsCompleted,
                "bulk queue one independent small move only");
            extra.Cancel();
            Assert(!await tail,"bulk queue cancel pending job before any file operations");
            q.Remove(extra);
            q.Remove(other);
            q.Remove(main);
            Assert(firstTurn.IsCompleted && await firstTurn && !nextTurn.IsCompleted,
                "bulk queue resumes in submission order");
            q.Remove(first);
            Assert(nextTurn.IsCompleted && await nextTurn,"bulk queue drains last request");
            q.Remove(next);
        }

        static async Task CheckBufferedCopy()
        {
            Assert(Actions.BatchMB(8192,4096,5000)==256 && Actions.BatchMB(16384,8000,5000)==512 &&
                Actions.BatchMB(32768,14000,5000)==1024 && Actions.BatchMB(65536,32000,5000)==2048 &&
                Actions.BatchMB(131072,64000,5000)==4096 && Actions.BatchMB(8192,900,5000)==0 &&
                Actions.BatchMB(16384,1200,5000)==176, "bulk memory limits and reserve");
            Assert(Actions.BatchMB(65536,52000,20000,true)==8192 &&
                Actions.BatchMB(131072,110000,20000,true)==16384 &&
                Actions.BatchMB(65536,6000,20000,true)==1000 &&
                Actions.BatchMB(65536,52000,72,true)==72, "bulk explicit batch respects physical, free and item limits");
            Assert(Actions.VerifyBlockBytes(4)==2*1024*1024 &&
                Actions.VerifyBlockBytes(4096)==4*1024*1024 &&
                Actions.VerifyBlockBytes(16384)==4*1024*1024, "bulk verification block does not overflow at 4 or 16 GiB");
            Assert(TransferJob.FlushIntervalMiB(0, 3)==8 && TransferJob.FlushIntervalMiB(0, 2)==8 &&
                TransferJob.FlushIntervalMiB(0, 1)==16 && TransferJob.FlushIntervalMiB(0, 0)==16 &&
                TransferJob.FlushIntervalMiB(30, 2)==64, "bulk checkpoints preserve manual limits and ease write bursts");
            var activity = new TransferActivity();
            long second = System.Diagnostics.Stopwatch.Frequency;
            long at = second * 10;
            Assert(activity.Level(at) == 0, "automatic transfer starts unrestricted");
            activity.Input(at);
            long firstListing = activity.StartListing(at);
            long nextListing = activity.StartListing(at + second/100);
            activity.Listed(firstListing, at + second/50);
            Assert(activity.Loading(at + second/40), "previous listing cannot end current priority");
            activity.Listed(nextListing, at + second/20);
            Assert(!activity.Loading(at + second/20), "priority ends when listing completes");
            Assert(activity.Level(at + second/10) == 2, "automatic transfer leaves room for interaction");
            long slow = activity.StartListing(at + second/16);
            Assert(!activity.Loading(at + second/6), "slow listing cannot block transfer indefinitely");
            activity.Listed(slow, at + second/5);
            Assert(activity.Level(at + second/4) == 3 && activity.Level(at + second) == 1 &&
                activity.Level(at + second*2) == 0, "slow listing yields more, then returns to idle");
            activity.Input(at + second*3);
            Assert(activity.Level(at + second*3) == 2, "previous listing does not throttle later input");
            for (int i=4; i<=20; i+=4)
            {
                long press = at + i*second;
                activity.Input(press);
                Assert(activity.Level(press + second/2)==2 && activity.Level(press + second)==1 &&
                    activity.Level(press + second*179/100)==1 && activity.Level(press + second*18/10)==0,
                    "automatic transfer releases on repeated idle cycle " + i/4);
            }
            var between=new TransferJob(null,0,root,true);
            between.BeginMoveCommit(false);
            between.Cancel();
            Assert(!between.Finalizing && between.Cancelled,"bulk cancel accepted while committing a nonfinal folder");
            bool stopped=false;
            try { between.Check(); } catch(OperationCanceledException) { stopped=true; }
            Assert(stopped,"bulk stop before next item or shell fallback");
            var ending=new TransferJob(null,0,root,true);
            ending.BeginMoveCommit(true);
            ending.Cancel();
            Assert(ending.Finalizing && !ending.Cancelled,"bulk last commit remains protected");
            var stalled=new TransferJob(null,0,root,true);
            stalled.Flushed(second/100);
            Assert(stalled.FlushMiB==16 && stalled.MayReadAhead,"bulk fast flush keeps normal pacing");
            stalled.Flushed(second/10);
            Assert(stalled.FlushMiB==8 && !stalled.MayReadAhead,"bulk slow flush reduces burst and pauses read ahead");
            stalled.Limit=30;
            Assert(stalled.FlushMiB==64,"bulk manual rate suppresses automatic flush changes");
            var snapshot=new TransferJob(null,0,root,true) { Running=true, Total=1600, Done=150 };
            int progress=snapshot.Progress;
            snapshot.Done=300;
            Assert(snapshot.Statistics(progress).StartsWith((progress/10.0).ToString("0.0")+"%"),
                "bulk queue progress label uses the selected row snapshot");
            var adaptive=new TransferJob(null,0,root,true);
            adaptive.SetItem(Path.Combine(root,"次の項目"),1,3);
            Assert(adaptive.Caption=="3件中 2件目　次の項目", "progress shows current folder");
            adaptive.SetItem(Path.Combine(root,"one"),0,1);
            Assert(adaptive.Caption=="one", "single item progress keeps full name");
            Assert(adaptive.MayReadAhead, "bulk initial read ahead");
            adaptive.Pace(4096,System.Diagnostics.Stopwatch.Frequency/10);
            Assert(!adaptive.MayReadAhead && !new TransferJob(null,1,root,true).MayReadAhead,
                "bulk slow storage and limits suppress read ahead");
            string path=Directory.CreateDirectory(Path.Combine(root,"bulk")).FullName;
            await CheckQueue(path);
            foreach(string scenario in new[]{"file","empty","folder","tamper","lost","changed","other","oversize"})
                Assert(Actions.CheckZoneMove(path,scenario),"bulk download marker "+scenario);
            Assert(Actions.CheckMoveMetadata(path),"bulk move preserves times, flags and marker and refuses replaced staging files");
            Assert(Actions.SeparateMoves(path),"bulk mixed files isolate exceptions and preserve original indices, conflicts and cancellation");
            Assert(Actions.RejectDamagedTail(path),"verification rejects a changed final byte and retains both files");
            string source=Directory.CreateDirectory(Path.Combine(path,"原本")).FullName;
            string sub=Directory.CreateDirectory(Path.Combine(source,"sub")).FullName;
            Directory.CreateDirectory(Path.Combine(sub,"empty"));
            string to=Directory.CreateDirectory(Path.Combine(path,"out")).FullName;
            string file=Path.Combine(sub,"odd.bin");
            var bytes=new byte[1024*1024];
            new Random(428).NextBytes(bytes);
            using(var f=File.Create(file))
            {
                for(int i=0;i<33;i++){ bytes[0]=(byte)i; f.Write(bytes,0,bytes.Length); }
                f.Write(bytes,0,983);
            }
            File.WriteAllText(Path.Combine(sub,"name.dat"),"チェック");
            var cancel=new TransferJob(null,0,source,false){Cancelled=true};
            Assert(!await Actions.Transfer(new[]{source},to,false,false,job:cancel) &&
                !Directory.EnumerateFileSystemEntries(to).Any(), "bulk cancellation leaves no copy");
            var job=new TransferJob(null,2,source,false);
            string[] copies=new string[1];
            Assert(await Actions.Transfer(new[]{source},to,false,false,copies:copies,job:job) &&
                copies[0]==Path.Combine(to,"原本"), "bulk nested folder committed by name");
            string dest=Path.Combine(copies[0],"sub");
            string output=Path.Combine(dest,"odd.bin");
            using(var hash=System.Security.Cryptography.SHA256.Create())
            using(var a=File.OpenRead(file))
            using(var b=File.OpenRead(output))
                Assert(hash.ComputeHash(a).SequenceEqual(hash.ComputeHash(b)), "bulk odd byte length and hash");
            Assert(File.GetLastWriteTimeUtc(output)==File.GetLastWriteTimeUtc(file), "bulk file timestamp");
            Assert(Directory.GetLastWriteTimeUtc(sub)==Directory.GetLastWriteTimeUtc(dest), "bulk folder timestamp");
            Assert(Directory.Exists(Path.Combine(dest,"empty")), "bulk empty directory");
            Assert(File.ReadAllText(Path.Combine(dest,"name.dat"))=="チェック", "bulk small file");
            Assert(Directory.GetFileSystemEntries(to).Length==1, "bulk no temporary files");
            if(job.Total!=0) Assert(job.BufferMB>0 && job.Done==job.Total, "bulk progress counts writes once");
            else Console.WriteLine("SKIP bulk buffer unavailable on this volume or memory budget");
        }
    }
}
