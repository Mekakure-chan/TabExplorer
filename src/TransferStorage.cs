using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TabExplorer
{
    static partial class Actions
    {
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inputBytes,
            byte[] output, int outputBytes, out int actual, IntPtr overlapped);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] ulong[] memory);
        [DllImport("kernel32.dll")] static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint allocation, uint protect);
        [DllImport("kernel32.dll")] static extern bool VirtualFree(IntPtr address, UIntPtr size, uint type);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool ReadFile(SafeFileHandle h, IntPtr buffer, int count, out int read, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool WriteFile(SafeFileHandle h, IntPtr buffer, int count, out int written, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError=true)] static extern bool FlushFileBuffers(SafeFileHandle h);
        [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool CreateDirectoryW(string name, IntPtr security);
        [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern IntPtr FindFirstStreamW(string name,int kind,byte[] data,int flags);
        [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool FindNextStreamW(IntPtr h,byte[] data);
        [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr h);
        const int MiB = 1048576;

        // The volume query does not request raw read/write access. Unknown media
        // must not be inferred to be a different disk from the drive letter.
        internal static int DiskNumber(string root, out bool seeks)
        {
            seeks = false;
            using (var h=CreateFile(@"\\.\" + root.Substring(0,2), 0, FileShare.ReadWrite, IntPtr.Zero,
                FileMode.Open,0,IntPtr.Zero))
            {
                if(h.IsInvalid) return -1;
                byte[] data = new byte[32], query = new byte[12];
                query[0]=7; // StorageDeviceSeekPenaltyProperty
                int n;
                if(DeviceIoControl(h,0x2D1400,query,query.Length,data,data.Length,out n,IntPtr.Zero) && n>=9)
                    seeks=data[8]!=0;
                return DeviceIoControl(h,0x2D1080,null,0,data,data.Length,out n,IntPtr.Zero) && n>=12
                    ? BitConverter.ToInt32(data,4) : -1;
            }
        }

        internal static int BatchMB(long totalMB,long freeMB,long sizeMB,bool explicitBatch=false)
        {
            int cap = totalMB<12288 ? 256 : totalMB<24576 ? 512 : totalMB<49152 ? 1024 : totalMB<98304 ? 2048 : 4096;
            // Leave the automatic budget conservative. Extra RAM is opt-in.
            if(explicitBatch && totalMB>=24576) cap=(int)Math.Min(16384,totalMB/8);
            return (int)Math.Max(0,Math.Min(Math.Min(cap,sizeMB),Math.Min(freeMB/6,freeMB-1024)));
        }
        static int Budget(long bytes,bool moving,bool explicitBatch)
        {
            var m=new ulong[8]; m[0]=64;
            if(!GlobalMemoryStatusEx(m)) return 8;
            long free=(long)m[2]/MiB;
            // Reserve the large buffer for machines with spare RAM. A small
            // transfer window still allows verification on low-memory PCs.
            int limit=BatchMB((long)m[1]/MiB,free,1+(bytes-1)/MiB,explicitBatch);
            return moving && free>=128 ? Math.Max(4,limit) : limit;
        }
        static bool PlainStreams(string path,bool directory)
        {
            string reason;
            return PlainStreams(path,directory,out reason);
        }
        static bool PlainStreams(string path,bool directory,out string reason)
        {
            reason="追加データの確認不可";
            byte[] data=new byte[608];
            IntPtr h=FindFirstStreamW(path,0,data,0);
            if(h==new IntPtr(-1)) return Marshal.GetLastWin32Error()==38 && directory;
            try
            {
                if(!directory && System.Text.Encoding.Unicode.GetString(data,8,16)=="::$DATA\0" &&
                   !FindNextStreamW(h,data)) return Marshal.GetLastWin32Error()==38;
                string stream=System.Text.Encoding.Unicode.GetString(data,8,data.Length-8);
                reason=stream.StartsWith(":Zone.Identifier:$DATA\0",StringComparison.OrdinalIgnoreCase)
                    ? "ダウンロード情報付き" : "追加データ付き";
                return false;
            }
            finally { FindClose(h); }
        }

        static void IOCheck(bool success)
        {
            if(!success) throw new IOException(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
        }
        static void StreamBlock(SafeFileHandle handle,IntPtr buffer,int count,bool writing,TransferJob job,bool serial=false)
        {
            for(int offset=0;offset<count;)
            {
                if(serial) job.YieldDrive();
                job.Check();
                int piece=Math.Min(job.Limit>0 ? MiB : 4*MiB,count-offset),n;
                long start=System.Diagnostics.Stopwatch.GetTimestamp();
                bool ok = writing ? WriteFile(handle,IntPtr.Add(buffer,offset),piece,out n,IntPtr.Zero)
                    : ReadFile(handle,IntPtr.Add(buffer,offset),piece,out n,IntPtr.Zero);
                IOCheck(ok);
                if(n!=piece) throw new IOException("転送中にデータの長さが変わりました。");
                if(writing) System.Threading.Interlocked.Add(ref job.Done,n);
                job.Pace(n,System.Diagnostics.Stopwatch.GetTimestamp()-start);
                offset+=n;
            }
        }
    }
}
