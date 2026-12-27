using System;
using System.IO;
using System.Linq;

namespace TabExplorer
{
    static partial class Actions
    {
        // NTFS alternate streams have their own sharing modes. The original
        // has an open DELETE handle during verification, so permit that handle
        // but deny writers. Only ever create a marker on our own staging file.
        static FileStream OpenZone(string path,string expected,bool create,bool source)
        {
            var h=CreateFile(path+ZoneSuffix,create ? 0xc0000000u : 0x80000000u,
                source ? FileShare.Read|FileShare.Delete : FileShare.Read,IntPtr.Zero,
                create ? FileMode.CreateNew : FileMode.Open,0x00200000u,IntPtr.Zero);
            try
            {
                IOCheck(!h.IsInvalid);
                if(expected==null || IdentityOf(h)!=expected)
                    throw new IOException("ダウンロード情報のファイルが変わりました。");
                return new FileStream(h,create ? FileAccess.ReadWrite : FileAccess.Read);
            }
            catch { h.Dispose(); throw; }
        }

        // Do not parse, normalize or log the marker. Preserve every byte,
        // including a BOM, non-ASCII URL, unknown fields or an empty stream.
        static byte[] ReadZone(FileStream input,long size)
        {
            if(size<0 || size>MiB || input.Length!=size)
                throw new IOException("ダウンロード情報の長さが変わりました。");
            byte[] bytes=new byte[(int)size];
            int n;
            for(int offset=0;offset<bytes.Length;offset+=n)
            {
                n=input.Read(bytes,offset,bytes.Length-offset);
                if(n==0) throw new EndOfStreamException();
            }
            return bytes;
        }

        static void CompareZone(FileStream a,FileStream b,long size)
        {
            if(!ReadZone(a,size).SequenceEqual(ReadZone(b,size)))
                throw new IOException("ダウンロード情報が一致しません。");
        }

        static void CopyZone(CopyNode node)
        {
            using(var a=OpenZone(node.Source,node.Original,false,true))
            using(var b=OpenZone(node.Path,node.Identity,true,false))
            {
                var data=ReadZone(a,node.ZoneSize);
                b.Write(data,0,data.Length);
                b.Flush(true);
                b.Position=0;
                if(!data.SequenceEqual(ReadZone(b,node.ZoneSize)))
                    throw new IOException("ダウンロード情報を保存できませんでした。");
            }
        }

        static void VerifyZone(CopyNode node,string path)
        {
            if(!SameStreams(node,path)) throw new IOException("移動先の追加データが変わりました。");
            using(var a=OpenZone(node.Source,node.Original,false,true))
            using(var b=OpenZone(path,node.Identity,false,false))
                CompareZone(a,b,node.ZoneSize);
        }
    }
}
