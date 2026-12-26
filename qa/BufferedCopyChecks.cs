using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace TabExplorer
{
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
            var adaptive=new TransferJob(null,0,root,true);
            Assert(adaptive.MayReadAhead, "bulk initial read ahead");
            adaptive.Pace(4096,System.Diagnostics.Stopwatch.Frequency/10);
            Assert(!adaptive.MayReadAhead && !new TransferJob(null,1,root,true).MayReadAhead,
                "bulk slow storage and limits suppress read ahead");
            string path=Directory.CreateDirectory(Path.Combine(root,"bulk")).FullName;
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
