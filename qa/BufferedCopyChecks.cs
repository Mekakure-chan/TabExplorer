using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace TabExplorer
{
    static partial class Actions
    {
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
