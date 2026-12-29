using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TabExplorer
{
    static partial class Actions
    {
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> staging =
            new System.Collections.Concurrent.ConcurrentDictionary<string,byte>(StringComparer.OrdinalIgnoreCase);
        internal static bool Staging(string path) { return staging.ContainsKey(path); }

        sealed class CopyNode
        {
            internal string Source, Path, Identity, Original;
            internal FileAttributes Attributes;
            internal long Size, Offset, ZoneSize=-1;
            internal DateTime Created, Modified;
            internal bool Folder { get { return (Attributes & FileAttributes.Directory)!=0; } }
        }
        sealed class CopyTree
        {
            internal string Final, Temporary;
            internal bool Moving, SeparateFile;
            internal int Index;
            internal List<CopyNode> Nodes = new List<CopyNode>();
        }

        // Keep the shell responsible for merges, unknown streams, links, cloud
        // placeholders, encryption and filesystems with different semantics.
        static bool EligiblePath(string path,bool moving,TransferJob job)
        {
            string root = Path.GetPathRoot(path);
            if(root.Length!=3 || root[1]!=':') return job.UseWindows("ローカルドライブ以外");
            if(path.Length>242 || path.IndexOf(':',2)>=0) return job.UseWindows("長いパスまたは特殊な場所");
            var drive = new DriveInfo(root);
            var type=drive.DriveType;
            if(type!=DriveType.Fixed && !(moving && type==DriveType.Removable))
                return job.UseWindows(root+" はローカルディスク以外");
            string format=drive.DriveFormat;
            if(format!="NTFS") return job.UseWindows(root+" は "+format);
            for(var dir = new DirectoryInfo(path); dir!=null; dir=dir.Parent)
                if(!dir.Exists || (dir.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Encrypted|FileAttributes.Compressed))!=0)
                    return job.UseWindows("リンク・暗号化・圧縮または参照できない場所",dir.FullName);
            return true;
        }
        static bool PlanNode(CopyTree tree, FileSystemInfo file, string output, TransferJob job,
                             ref long bytes, ref int entries)
        {
            job.Check();
            if(++entries>100000) return job.UseWindows("件数上限を超過");
            if(file.FullName.Length>242 || output.Length>242 ||
                tree.Final.Length+output.Length-tree.Temporary.Length>242 || file.Name.EndsWith(".") ||
                file.Name.EndsWith(" ")) return job.UseWindows("長いパスまたは特殊な名前",file.FullName);
            var attr=file.Attributes;
            const FileAttributes allowed=FileAttributes.Directory|FileAttributes.ReadOnly|FileAttributes.Archive|
                FileAttributes.Normal|FileAttributes.Hidden|FileAttributes.NotContentIndexed;
            if((attr & ~allowed)!=0) return job.UseWindows("特殊なファイル属性",file.FullName);
            bool folder=(attr & FileAttributes.Directory)!=0;
            string reason;
            long zoneSize;
            if(!InspectStreams(file.FullName,folder,tree.Moving,out zoneSize,out reason))
            {
                tree.SeparateFile=!folder && tree.Nodes.Count==0;
                return job.UseWindows(reason,file.FullName);
            }
            // A parent directory's index can still contain the timestamp from
            // before the last child was created. Query the directory itself.
            if(folder) file.Refresh();
            var node=new CopyNode { Source=file.FullName, Path=output, Attributes=attr, ZoneSize=zoneSize,
                Created=file.CreationTimeUtc, Modified=file.LastWriteTimeUtc };
            if(tree.Moving)
            {
                if((attr & FileAttributes.ReadOnly)!=0)
                {
                    tree.SeparateFile=!folder && tree.Nodes.Count==0;
                    return job.UseWindows("読み取り専用",file.FullName);
                }
                if(tree.Nodes.Count>=8192) return job.UseWindows("フォルダー内の件数上限を超過");
                node.Original=ItemIdentity(node.Source);
                if(node.Original==null) return job.UseWindows("ファイルの識別情報を確認できません",file.FullName);
            }
            tree.Nodes.Add(node);
            if(folder)
            {
                foreach(var child in new DirectoryInfo(file.FullName).EnumerateFileSystemInfos())
                    if(!PlanNode(tree,child,Path.Combine(output,child.Name),job,ref bytes,ref entries)) return false;
            }
            else
            {
                node.Size=((FileInfo)file).Length;
                bytes=checked(bytes+node.Size);
            }
            return true;
        }

        static bool TryBuffered(string[] files,string destination,string[] copies,TransferJob job,MoveReceipt movement,
                                out bool[] shellItems)
        {
            shellItems=null;
            bool moving=movement!=null;
            bool[] deferred=null;
            int pending=0;
            bool flat=true;
            if(files.Length>100000) return job.UseWindows("件数上限を超過");
            if(files.Length==0 || AlreadyHere(files,destination)) return false;
            var trees=new List<CopyTree>();
            long bytes=0;
            int count=0;
            string root=Path.GetPathRoot(files[0]),target=Path.GetPathRoot(destination);
            try
            {
                if(!EligiblePath(destination,moving,job)) return false;
                if(root.Length!=3) return job.UseWindows("移動元がローカルドライブ以外");
                if(!moving && files.Length==1 && File.Exists(files[0]) && new FileInfo(files[0]).Length<32*MiB) return false;
                var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var parents=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for(int index=0;index<files.Length;index++)
                {
                    string source=files[index];
                    if(!String.Equals(root,Path.GetPathRoot(source),StringComparison.OrdinalIgnoreCase)) return job.UseWindows("複数ドライブからの選択");
                    string parent=Path.GetDirectoryName(source);
                    if(parents.Add(parent) && !EligiblePath(parent,moving,job)) return false;
                    string name=Path.GetFileName(source),final=Path.Combine(destination,name);
                    if(name.Length==0 || !names.Add(name) || Directory.Exists(final) || File.Exists(final)) return job.UseWindows("同名の項目あり",source);
                    var tree=new CopyTree { Index=index, Moving=moving, Final=final, Temporary=Path.Combine(destination,".te-"+Guid.NewGuid().ToString("N")+".part") };
                    FileSystemInfo item = Directory.Exists(source) ? (FileSystemInfo)new DirectoryInfo(source) : new FileInfo(source);
                    // Only split independent files. Never break up a directory,
                    // a merge or a mixed set of roots. Plan everything before writing.
                    if(item is DirectoryInfo)
                    {
                        flat=false;
                        if(deferred!=null) return false;
                    }
                    if(!PlanNode(tree,item,tree.Temporary,job,ref bytes,ref count))
                    {
                        if(!moving || job.MemoryMove || !flat || !tree.SeparateFile) return false;
                        if(deferred==null) deferred=new bool[files.Length];
                        deferred[index]=true;
                        pending++;
                        continue;
                    }
                    trees.Add(tree);
                }
            }
            catch(IOException){return job.UseWindows("転送条件を確認できません");}
            catch(UnauthorizedAccessException){return job.UseWindows("転送条件を確認できません");}
            catch(NotSupportedException){return job.UseWindows("転送条件を確認できません");}
            if(trees.Count==0 || (!moving && bytes<32*MiB)) return false;
            bool seek1,seek2;
            int first=DiskNumber(root,out seek1);
            bool sameRoot=String.Equals(root,target,StringComparison.OrdinalIgnoreCase);
            int second=sameRoot ? first : DiskNumber(target,out seek2);
            bool batch = job.Mode==2 || (seek1 && (sameRoot || first>=0 && first==second));
            // The buffer is reused for each top-level item. A selection of many
            // independent files should not reserve the sum of their sizes.
            long largest=batch ? trees.Max(tree=>tree.Nodes.Sum(node=>node.Size)) : bytes;
            int budget=Budget(Math.Max(largest,4*MiB),moving,job.Mode==2);
            if(budget<4) return job.UseWindows("空きメモリ不足");
            bool parallel=moving && !batch && first>=0 && second>=0 && first!=second && job.Mode==0;
            int size=batch ? budget : 4;
            IntPtr buffer=IntPtr.Zero;
            while(size>=4)
            {
                buffer=VirtualAlloc(IntPtr.Zero,(UIntPtr)((ulong)size*MiB),0x3000,4);
                if(buffer!=IntPtr.Zero)break;
                size/=2;
            }
            if(buffer==IntPtr.Zero)return job.UseWindows("バッファを確保できません");
            try
            {
                string stage=moving ? (batch ? "まとめて移動中" : "移動中") : (batch ? "まとめてコピー中" : "コピー中");
                job.WindowsCount=pending;
                job.Begin(moving ? checked(bytes*2) : bytes,size,stage);
                for(int i=0;i<trees.Count;i++)
                {
                    job.Check();
                    CopyTree tree=trees[i];
                    bool committed=false;
                    staging.TryAdd(tree.Temporary,0);
                    try
                    {
                        job.SetItem(tree.Final,i,trees.Count);
                        job.Stage=stage;
                        FillTree(tree,buffer,(long)job.BufferMB*MiB,job,batch,parallel);
                        job.Check();
                        var top=tree.Nodes[0];
                        using(var h=OpenUndoItem(tree.Temporary,0x10000))
                        {
                            if(top.Identity==null || IdentityOf(h)!=top.Identity) throw new IOException("一時ファイルが変更されました。");
                            int error=RenameHandle(h,tree.Final);
                            if(error!=0) throw new IOException(new System.ComponentModel.Win32Exception(error).Message);
                        }
                        committed=true;
                        if(moving) VerifyAndRemove(tree,buffer,job,movement,tree.Index,parallel,
                                                   i==trees.Count-1 && pending==0);
                        else if(copies!=null)copies[tree.Index]=tree.Final;
                    }
                    finally
                    {
                        try { if(!committed) Discard(tree); }
                        finally { byte unused; staging.TryRemove(tree.Temporary,out unused); }
                    }
                }
                // Only hand off after every planned move has been verified.
                // An exception or cancellation never starts a second operation.
                if(deferred!=null) job.Check();
                shellItems=deferred;
                return true;
            }
            finally { VirtualFree(buffer,UIntPtr.Zero,0x8000); }
        }

        static SafeFileHandle ReadNode(CopyNode n,bool direct)
        {
            var h=CreateFile(n.Source,0x80000000,FileShare.Read,IntPtr.Zero,FileMode.Open,
                0x00200000u | (direct ? 0x20000000u : 0x08000000u),IntPtr.Zero);
            try
            {
                IOCheck(!h.IsInvalid);
                FileInformation info;
                IOCheck(GetFileInformationByHandle(h,out info));
                if((n.Original!=null && FileIdentity(info)!=n.Original) || (long)info.SizeHigh*4294967296L+info.SizeLow!=n.Size || info.Attributes!=(uint)n.Attributes ||
                    ((long)info.WriteHigh<<32 | info.WriteLow)!=n.Modified.ToFileTimeUtc())
                    throw new IOException("コピー元が変更されました。");
                return h;
            }
            catch { h.Dispose(); throw; }
        }
        static SafeFileHandle CreateNode(CopyNode n,bool direct)
        {
            var h=CreateFile(n.Path,0x40000000,FileShare.Read,IntPtr.Zero,FileMode.CreateNew,
                direct ? 0x20000000u : 0x08000000u,IntPtr.Zero);
            try
            {
                IOCheck(!h.IsInvalid);
                n.Identity=IdentityOf(h);
                if(n.Identity==null)throw new IOException("コピー先を確認できません。");
                return h;
            }
            catch{h.Dispose();throw;}
        }
        // FileBasicInfo sets both UTC timestamps and optional attributes on
        // the exact staging object. No delete sharing until the update ends.
        // Set timestamps after the zone stream closes or a directory is filled.
        static void CompleteMoveNode(CopyNode n)
        {
            const uint readWriteAttributes=0x80 | 0x100;
            using(var h=CreateFile(n.Path,readWriteAttributes,FileShare.ReadWrite,IntPtr.Zero,
                                   FileMode.Open,0x02200000,IntPtr.Zero))
            {
                FileInformation info;
                if(n.Identity==null || h.IsInvalid || !GetFileInformationByHandle(h,out info) ||
                   FileIdentity(info)!=n.Identity || ((FileAttributes)info.Attributes &
                       (FileAttributes.Directory|FileAttributes.ReparsePoint))!=(n.Attributes & FileAttributes.Directory))
                    throw new IOException("転送先が変更されました。");
                if(n.ZoneSize>=0) CopyZone(n);
                SetMoveMetadata(n,h);
            }
        }

        static void SetMoveMetadata(CopyNode n,SafeFileHandle h)
        {
            byte[] basic=new byte[40];
            BitConverter.GetBytes(n.Created.ToFileTimeUtc()).CopyTo(basic,0);
            BitConverter.GetBytes(n.Modified.ToFileTimeUtc()).CopyTo(basic,16);
            var attr=n.Attributes & ~FileAttributes.Directory;
            if(attr!=FileAttributes.Archive) BitConverter.GetBytes((uint)attr).CopyTo(basic,32);
            IOCheck(SetFileInformationByHandle(h,0,basic,40));
        }

        static void CompleteNode(CopyNode n)
        {
            if(n.Original!=null) { CompleteMoveNode(n); return; }
            if(n.Identity==null || n.Identity!=ItemIdentity(n.Path)) throw new IOException("転送先が変更されました。");
            if(n.Folder)
            {
                Directory.SetCreationTimeUtc(n.Path,n.Created);
                Directory.SetLastWriteTimeUtc(n.Path,n.Modified);
            }
            else
            {
                File.SetCreationTimeUtc(n.Path,n.Created);
                File.SetLastWriteTimeUtc(n.Path,n.Modified);
            }
            var attr=n.Attributes & ~FileAttributes.Directory;
            if(attr!=0 && attr!=FileAttributes.Archive) File.SetAttributes(n.Path,attr);
        }
        static void Drain(List<CopyNode> batch,IntPtr buf,TransferJob job)
        {
            foreach(var n in batch)
            {
                job.Check();
                using(var output=CreateNode(n,false))
                {
                    job.YieldDrive();
                    StreamBlock(output,new IntPtr(buf.ToInt64()+n.Offset),(int)n.Size,true,job);
                    if(n.Original!=null)
                    {
                        long start=System.Diagnostics.Stopwatch.GetTimestamp();
                        IOCheck(FlushFileBuffers(output));
                        job.Flushed(System.Diagnostics.Stopwatch.GetTimestamp()-start);
                        // As before, flush the data first. A new, unshared-for-delete
                        // output handle still identifies our file. Files with zone
                        // data get their timestamps only after that stream closes.
                        if(n.ZoneSize<0)
                        {
                            SetMoveMetadata(n,output);
                            continue;
                        }
                    }
                }
                CompleteNode(n);
            }
            batch.Clear();
        }
        static long TrimBuffer(IntPtr buffer,long capacity,TransferJob job)
        {
            if(capacity<=16*MiB) return capacity;
            long keep=(long)Math.Max(4,Budget(capacity,false,job.Mode==2))*MiB;
            if(keep>=capacity || !VirtualFree(new IntPtr(buffer.ToInt64()+keep),(UIntPtr)(ulong)(capacity-keep),0x4000))
                return capacity;
            job.BufferMB=(int)(keep/MiB);
            return keep;
        }

        // At most one read ahead. Never release or reuse its handle or buffer
        // until the read has stopped, including cancellation and write errors.
        static void PipeMove(SafeFileHandle input,SafeFileHandle output,IntPtr buffer,
                             int capacity,long remaining,TransferJob job)
        {
            long pending=0;
            int part=capacity/2;
            IntPtr current=buffer, next=IntPtr.Add(buffer,part);
            int length=(int)Math.Min(part,remaining);
            StreamBlock(input,current,length,false,job);
            while(remaining>0)
            {
                remaining-=length;
                int take=(int)Math.Min(part,remaining);
                IntPtr readAt=next;
                var read=take==0 || !job.MayReadAhead ? null : System.Threading.Tasks.Task.Run(
                    () => StreamBlock(input,readAt,take,false,job));
                try
                {
                    StreamBlock(output,current,length,true,job);
                    pending+=length;
                    if(remaining>0 && pending>=job.FlushMiB*MiB)
                    {
                        long start=System.Diagnostics.Stopwatch.GetTimestamp();
                        IOCheck(FlushFileBuffers(output));
                        job.Flushed(System.Diagnostics.Stopwatch.GetTimestamp()-start);
                        pending=0;
                    }
                }
                finally { if(read!=null) read.GetAwaiter().GetResult(); }
                if(read==null && take>0) StreamBlock(input,readAt,take,false,job);
                if(remaining>0) job.YieldDrive(true);
                next=current; current=readAt; length=take;
            }
            IOCheck(FlushFileBuffers(output));
        }

        static void FillTree(CopyTree tree,IntPtr buffer,long capacity,TransferJob job,bool batch,bool parallel)
        {
            var small=new List<CopyNode>();
            long used=0;
            foreach(var n in tree.Nodes)
            {
                job.Check();
                job.YieldDrive();
                if(n.Folder)
                {
                    IOCheck(CreateDirectoryW(n.Path,IntPtr.Zero));
                    n.Identity=ItemIdentity(n.Path);
                    if(n.Identity==null)throw new IOException("一時フォルダーを確認できません。");
                    continue;
                }
                long threshold=batch ? Math.Max(4*MiB,Math.Min(capacity/2,32*MiB)) : 4*MiB;
                if(used+n.Size>capacity || small.Count>=512 || n.Size>=threshold)
                {
                    Drain(small,buffer,job);used=0;
                    capacity=TrimBuffer(buffer,capacity,job);
                }
                if(n.Size<threshold && n.Size<=capacity)
                {
                    n.Offset=used;
                    using(var input=ReadNode(n,false))
                        StreamBlock(input,new IntPtr(buffer.ToInt64()+used),(int)n.Size,false,job);
                    small.Add(n); used+=n.Size;
                    continue;
                }
                bool piped=parallel && n.Size>=32*MiB;
                bool direct=n.Size%4096==0;
                // Let Windows prefetch sequential reads on SSDs. Keep HDD read and write phases separate.
                using(var input=ReadNode(n,direct && batch))
                using(var output=CreateNode(n,direct && !piped))
                {
                    if(piped)
                    {
                        // Preallocation is only a hint. Keep the real file length
                        // at zero until written and flush before publishing.
                        SetFileInformationByHandle(output,5,BitConverter.GetBytes(n.Size),8);
                        PipeMove(input,output,buffer,(int)capacity,n.Size,job);
                    }
                    else
                    {
                        long left=n.Size, pending=0;
                        while(left>0)
                        {
                            long length=Math.Min(left,capacity);
                            for(long offset=0;offset<length;offset+=64*MiB)
                                StreamBlock(input,new IntPtr(buffer.ToInt64()+offset),(int)Math.Min(64*MiB,length-offset),false,job,true);
                            for(long offset=0;offset<length;offset+=64*MiB)
                                StreamBlock(output,new IntPtr(buffer.ToInt64()+offset),(int)Math.Min(64*MiB,length-offset),true,job,true);
                            left-=length;
                            pending+=length;
                            if(!direct && left>0 && (pending>=16*MiB || capacity>16*MiB))
                            {
                                IOCheck(FlushFileBuffers(output));
                                pending=0;
                            }
                            capacity=TrimBuffer(buffer,capacity,job);
                        }
                        IOCheck(FlushFileBuffers(output));
                    }
                }
                CompleteNode(n);
            }
            Drain(small,buffer,job);
            for(int i=tree.Nodes.Count-1;i>=0;i--)
                if(tree.Nodes[i].Folder) CompleteNode(tree.Nodes[i]);
        }

        // Only dispose the handles of objects created by this attempt. No recursive
        // delete: a replacement or a foreign child must survive cancellation.
        static void Discard(CopyTree tree)
        {
            bool leftovers=false;
            for(int i=tree.Nodes.Count-1;i>=0;i--)
            {
                var n=tree.Nodes[i];
                if(n.Identity==null)continue;
                using(var h=OpenUndoItem(n.Path,0x10000|0x100))
                {
                    if(IdentityOf(h)!=n.Identity) {leftovers=true;continue;}
                    if((n.Attributes & FileAttributes.ReadOnly)!=0)
                    {
                        byte[] basic=new byte[40];
                        basic[32]=(byte)FileAttributes.Normal;
                        SetFileInformationByHandle(h,0,basic,40);
                    }
                    if(!SetFileInformationByHandle(h,4,new byte[]{1},1))leftovers=true;
                }
            }
            if(leftovers)throw new IOException("転送を中断しました。一時データを確認してください。\r\n"+tree.Temporary);
        }
    }
}
