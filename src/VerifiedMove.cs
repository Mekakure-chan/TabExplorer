using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace TabExplorer
{
    static partial class Actions
    {
        [DllImport("msvcrt.dll", CallingConvention=CallingConvention.Cdecl)]
        static extern int memcmp(IntPtr a, IntPtr b, UIntPtr count);

        // Verify the published name, not just the temporary output. Pin both
        // identities until deletion. Never delete by path or recursively.
        static SafeFileHandle PinMoveNode(CopyNode n,string path,bool original)
        {
            uint access=(n.Folder ? 0x80u : 0x80000000u) | (original ? 0x10000u : 0u);
            var h=CreateFile(path,access,n.Folder ? FileShare.ReadWrite : FileShare.Read,IntPtr.Zero,
                FileMode.Open,n.Folder ? 0x02200000u : 0x08200000u,IntPtr.Zero);
            try
            {
                IOCheck(!h.IsInvalid);
                FileInformation f;
                IOCheck(GetFileInformationByHandle(h,out f));
                var attr=(FileAttributes)f.Attributes;
                if(FileIdentity(f)!=(original ? n.Original : n.Identity) ||
                   (attr & FileAttributes.ReparsePoint)!=0 || ((attr & FileAttributes.Directory)!=0)!=n.Folder ||
                   (!n.Folder && (long)f.SizeHigh*4294967296L+f.SizeLow!=n.Size) ||
                   (original && (attr!=n.Attributes || !SameStreams(n,path) ||
                     (!n.Folder && ((long)f.WriteHigh<<32 | f.WriteLow)!=n.Modified.ToFileTimeUtc()))))
                    throw new IOException("移動中に項目が変更されました。");
                return h;
            }
            catch { h.Dispose(); throw; }
        }

        // Clamp in MiB before converting to bytes. Half a 4 GiB buffer
        // already exceeds Int32.MaxValue.
        internal static int VerifyBlockBytes(int bufferMB)
        {
            return Math.Min(4,bufferMB/2)*MiB;
        }

        // Give interactive reads precedence over the two sequential verification
        // streams. This hint is local to the open handle, including reads issued
        // by the worker pool. An unsupported hint never skips a data check.
        static readonly byte[] lowPriority = BitConverter.GetBytes(1); // IoPriorityHintLow
        static bool PreferInteractiveIO(SafeFileHandle file)
        {
            const int FileIoPriorityHintInfo = 12;
            return SetFileInformationByHandle(file,FileIoPriorityHintInfo,lowPriority,4);
        }

        static void VerifyAndRemove(CopyTree tree,IntPtr buffer,TransferJob job,MoveReceipt receipt,int index,bool parallel,bool lastItem=true)
        {
            var originals=new SafeFileHandle[tree.Nodes.Count];
            var targets=new SafeFileHandle[tree.Nodes.Count];
            int removed=0;
            job.KeptCopy=true;
            try
            {
                job.Stage="移動先を照合中";
                int block=VerifyBlockBytes(job.BufferMB);
                IntPtr other=IntPtr.Add(buffer,block);
                for(int i=0;i<tree.Nodes.Count;i++)
                {
                    job.Check();
                    var node=tree.Nodes[i];
                    string path=tree.Final+node.Path.Substring(tree.Temporary.Length);
                    targets[i]=PinMoveNode(node,path,false);
                    originals[i]=PinMoveNode(node,node.Source,true);
                    if(node.ZoneSize>=0) VerifyZone(node,path);
                    if(node.Size>=32*MiB)
                    {
                        PreferInteractiveIO(targets[i]);
                        PreferInteractiveIO(originals[i]);
                    }
                    for(long left=node.Size;left>0;)
                    {
                        int n=(int)Math.Min(block,left);
                        var target=targets[i];
                        var read=parallel && node.Size>=32*MiB && job.MayReadAhead ?
                            System.Threading.Tasks.Task.Run(() => StreamBlock(target,other,n,false,job)) : null;
                        try { StreamBlock(originals[i],buffer,n,false,job); }
                        finally { if(read!=null) read.GetAwaiter().GetResult(); }
                        if(read==null) StreamBlock(target,other,n,false,job);
                        if(memcmp(buffer,other,(UIntPtr)(uint)n)!=0)
                            throw new IOException("移動先の内容が一致しません。");
                        Interlocked.Add(ref job.Done,n);
                        left-=n;
                        job.YieldDrive();
                    }
                }

                // Cancellation is honored up to the commit boundary. The short
                // deletion phase cannot cancel half a selected folder by request.
                job.Check();
                // Keep accepting pause/cancel while there is more work. No
                // interruption is allowed inside the deletion loop itself.
                job.BeginMoveCommit(lastItem);
                job.Stage="移動を確定中";
                for(int i=originals.Length-1;i>=0;i--)
                {
                    // Refuse to discard a newly added stream, including on a directory.
                    var item=tree.Nodes[i];
                    if(!SameStreams(item,item.Source) || ItemIdentity(item.Source)!=item.Original)
                        throw new IOException("確定前に移動元が変更されました。");
                    // The default stream lock does not prevent writes to a named
                    // stream. Reopen and hold both markers across the delete.
                    string target=tree.Final+item.Path.Substring(tree.Temporary.Length);
                    if(item.ZoneSize>=0)
                    {
                        using(var a=OpenZone(item.Source,item.Original,false,true))
                        using(var b=OpenZone(target,item.Identity,false,false))
                        {
                            CompareZone(a,b,item.ZoneSize);
                            IOCheck(SetFileInformationByHandle(originals[i],4,new byte[]{1},1));
                        }
                    }
                    else IOCheck(SetFileInformationByHandle(originals[i],4,new byte[]{1},1));
                    originals[i].Dispose();
                    removed++;
                }
                receipt.Record(index,tree.Final);
                job.KeptCopy=false;
            }
            catch(OperationCanceledException) { throw; }
            catch(Exception e)
            {
                if(removed>0)
                {
                    receipt.BeginMerge(index);
                    for(int i=tree.Nodes.Count-removed;i<tree.Nodes.Count;i++)
                        receipt.Record(index,tree.Final+tree.Nodes[i].Path.Substring(tree.Temporary.Length));
                    receipt.PartialMove(removed);
                }
                throw new IOException((removed==0 ? "原本は削除していません。" :
                    "照合済みの移動先を残しました。移動元に未削除の項目があります。")+
                    "\r\n"+tree.Final+"\r\n"+e.Message,e);
            }
            finally
            {
                for(int i=originals.Length-1;i>=0;i--)
                {
                    if(originals[i]!=null) originals[i].Dispose();
                    if(targets[i]!=null) targets[i].Dispose();
                }
                job.Finalizing=false;
            }
        }
    }
}
