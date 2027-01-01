using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Ole = System.Runtime.InteropServices.ComTypes;

namespace TabExplorer
{
    // Chromium can supply a virtual file without a path. Never resolve a URL
    // or trust HTML, link text or a filename as evidence of image content.
    static class BrowserImage
    {
        const string Descriptor = "FileGroupDescriptorW";
        const int Limit = 64 * 1024 * 1024;
        [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref Ole.STGMEDIUM medium);
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr memory);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr memory);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr memory);

        internal static DragDropEffects Preview(DragEventArgs e, bool ask)
        {
            if (ask || (e.KeyState & (4 | 32)) != 0 || (e.AllowedEffect & DragDropEffects.Copy) == 0)
                return DragDropEffects.None;
            try
            {
                if (e.Data is Ole.IDataObject && e.Data.GetDataPresent(Descriptor, false) &&
                    (e.Data.GetDataPresent(DataFormats.Html, false) || e.Data.GetDataPresent("chromium/x-drag-id", false)))
                    return DragDropEffects.Copy;
            }
            catch (ExternalException) { }
            return DragDropEffects.None;
        }

        static InvalidDataException Invalid()
        {
            return new InvalidDataException("ブラウザーから画像データを受け取れませんでした。");
        }

        static Ole.STGMEDIUM Request(Ole.IDataObject data, string format, int index, Ole.TYMED type)
        {
            var f = new Ole.FORMATETC { cfFormat = unchecked((short)DataFormats.GetFormat(format).Id),
                dwAspect = Ole.DVASPECT.DVASPECT_CONTENT, lindex = index, tymed = type };
            Ole.STGMEDIUM medium;
            data.GetData(ref f, out medium);
            return medium;
        }

        internal static string ReadName(byte[] header, out long size)
        {
            // FILEGROUPDESCRIPTORW followed by one FILEDESCRIPTORW.
            if (header.Length < 596 || BitConverter.ToUInt32(header, 0) != 1) throw Invalid();
            size = -1;
            if ((BitConverter.ToUInt32(header, 4) & 64) != 0)
            {
                size = BitConverter.ToUInt32(header, 72);
                if (BitConverter.ToUInt32(header, 68) != 0 || size > Limit)
                    throw new InvalidDataException("画像は64 MBまで保存できます。");
            }
            string name = Encoding.Unicode.GetString(header, 76, 520);
            int end = name.IndexOf('\0');
            if (end <= 0) throw Invalid();
            name = name.Substring(0, end);
            if (Actions.NameError(name) != "") throw Invalid();
            foreach (char ch in name)
                if (Char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format) throw Invalid();
            return name;
        }

        internal static string ImageName(string name, byte[] b)
        {
            if (b.Length < 12) throw Invalid();
            string ext = Path.GetExtension(name).ToLowerInvariant();
            string kind = Encoding.ASCII.GetString(b, 0, 12);
            string expected;
            if (b[0] == 137 && kind.Substring(1, 7) == "PNG\r\n\u001a\n") expected = ".png";
            else if (b[0] == 255 && b[1] == 216 && b[2] == 255)
                expected = ext == ".jpeg" || ext == ".jfif" ? ext : ".jpg";
            else if (kind.Substring(0, 6) == "GIF89a" || kind.Substring(0, 6) == "GIF87a") expected = ".gif";
            else if (kind.Substring(0, 4) == "RIFF" && kind.Substring(8) == "WEBP") expected = ".webp";
            else if (kind.Substring(0, 2) == "BM") expected = ".bmp";
            else if (kind.Substring(4) == "ftypavif" || kind.Substring(4) == "ftypavis") expected = ".avif";
            else throw Invalid();
            if (ext == expected) return name;
            string stem = Path.GetFileNameWithoutExtension(name);
            if (String.IsNullOrWhiteSpace(stem) || Actions.NameError(stem + expected) != "") throw Invalid();
            return stem + expected;
        }

        // The provider owns the data object only during Drop. Read index 0 on
        // the OLE thread, then pass plain bytes to the background disk writer.
        internal static byte[] Receive(Ole.IDataObject data, out string name)
        {
            long size;
            var desc = Request(data, Descriptor, -1, Ole.TYMED.TYMED_HGLOBAL);
            try
            {
                if (desc.tymed != Ole.TYMED.TYMED_HGLOBAL || GlobalSize(desc.unionmember).ToUInt64() < 596) throw Invalid();
                var p = GlobalLock(desc.unionmember);
                if (p == IntPtr.Zero) throw Invalid();
                var header = new byte[596];
                try { Marshal.Copy(p, header, 0, header.Length); }
                finally { GlobalUnlock(desc.unionmember); }
                name = ReadName(header, out size);
            }
            finally { ReleaseStgMedium(ref desc); }

            var content = Request(data, "FileContents", 0, Ole.TYMED.TYMED_ISTREAM);
            try
            {
                if (content.tymed != Ole.TYMED.TYMED_ISTREAM || content.unionmember == IntPtr.Zero) throw Invalid();
                var stream = (Ole.IStream)Marshal.GetObjectForIUnknown(content.unionmember);
                try
                {
                    using (var output = new MemoryStream())
                    {
                        var chunk = new byte[65536];
                        var count = Marshal.AllocCoTaskMem(4);
                        try
                        {
                            for (;;)
                            {
                                Marshal.WriteInt32(count, 0);
                                stream.Read(chunk, chunk.Length, count);
                                int n = Marshal.ReadInt32(count);
                                if (n == 0) break;
                                if (n < 0 || n > chunk.Length) throw Invalid();
                                if (output.Length + n > Limit) throw new IOException("画像は64 MBまで保存できます。");
                                output.Write(chunk, 0, n);
                            }
                        }
                        finally { Marshal.FreeCoTaskMem(count); }
                        if (size >= 0 && size != output.Length) throw Invalid();
                        byte[] bytes = output.ToArray();
                        name = ImageName(name, bytes);
                        return bytes;
                    }
                }
                finally { if (Marshal.IsComObject(stream)) Marshal.ReleaseComObject(stream); }
            }
            finally { ReleaseStgMedium(ref content); }
        }
    }

    static partial class Actions
    {
        // Keep the staging handle through the non-replacing rename. Even the
        // failure path can remove only the new file, never an existing one.
        internal static string StoreBrowserImage(string destination, string name, byte[] bytes)
        {
            if (Actions.NameError(name) != "" || BrowserImage.ImageName(name, bytes) != name)
                throw new InvalidDataException("画像のファイル名を確認できません。");
            string temp = Path.Combine(destination, Guid.NewGuid().ToString("N") + ".part");
            staging.TryAdd(temp, 0);
            try
            {
                using (var h = CreateFile(temp, 0x40010000u, FileShare.Read, IntPtr.Zero,
                    FileMode.CreateNew, 0, IntPtr.Zero))
                {
                    IOCheck(!h.IsInvalid);
                    bool saved = false;
                    try
                    {
                        // The open staging handle has DELETE access for the final rename.
                        using (var zone = OpenZone(temp, IdentityOf(h), create: true, source: true))
                        {
                            byte[] mark = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
                            zone.Write(mark, 0, mark.Length);
                            zone.Flush(true);
                        }
                        // Disposing the stream must leave the original handle open.
                        using (var borrowed = new Microsoft.Win32.SafeHandles.SafeFileHandle(h.DangerousGetHandle(), false))
                        using (var output = new FileStream(borrowed, FileAccess.Write))
                        {
                            output.Write(bytes, 0, bytes.Length);
                            output.Flush(true);
                        }
                        for (int i = 1; i <= 1000; i++)
                        {
                            string candidate = i == 1 ? name : Path.GetFileNameWithoutExtension(name) +
                                " (" + i + ")" + Path.GetExtension(name);
                            int error = RenameHandle(h, Path.Combine(destination, candidate));
                            if (error == 0) { saved = true; return candidate; }
                            if (error != 80 && error != 183) throw new System.ComponentModel.Win32Exception(error);
                        }
                        throw new IOException("同じ名前の画像が多すぎます。");
                    }
                    finally
                    {
                        if (!saved) IOCheck(SetFileInformationByHandle(h, 4, new byte[] { 1 }, 1));
                    }
                }
            }
            finally { byte unused; staging.TryRemove(temp, out unused); }
        }
    }

    sealed partial class MainWindow
    {
        internal bool DropBrowserImage(DragEventArgs e, string destination, bool ask)
        {
            if (BrowserImage.Preview(e, ask) != DragDropEffects.Copy) return false;
            try
            {
                string name;
                var bytes = BrowserImage.Receive((Ole.IDataObject)e.Data, out name);
                e.Effect = DragDropEffects.Copy;
                SaveBrowserImage(destination, name, bytes);
                return true;
            }
            catch (Exception ex)
            {
                OperationMessage = "画像を受け取れません　" + ex.Message;
                return false;
            }
        }

        async void SaveBrowserImage(string destination, string name, byte[] bytes)
        {
            operations++;
            try
            {
                string saved = await Task.Run(() => Actions.StoreBrowserImage(destination, name, bytes));
                RememberUndo(new UndoBoundary("画像の保存"));
                SetResult("画像を保存しました　" + Path.Combine(destination, saved), "画像を保存　" + saved);
            }
            catch (Exception ex) { OperationMessage = "画像を保存できません　" + ex.Message; }
            finally { operations--; }
        }
    }
}
