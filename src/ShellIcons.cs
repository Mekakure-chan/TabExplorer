using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace TabExplorer
{
    // One STA for the application. Shell extensions must never hold up the UI,
    // directory reads or the thumbnail decoder. Each pane submits at most one job.
    static class ShellIcons
    {
        static readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>();
        static ShellIcons()
        {
            var worker = new Thread(Run) { IsBackground = true, Name = "Windows file icons" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        [DllImport("ole32.dll")] static extern int OleInitialize(IntPtr reserved);
        [DllImport("ole32.dll")] static extern void OleUninitialize();

        static void Run()
        {
            int hr = OleInitialize(IntPtr.Zero);
            try { foreach (var job in jobs.GetConsumingEnumerable()) job(); }
            finally { if (hr >= 0) OleUninitialize(); }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileInfo
        {
            public IntPtr Icon;
            public int Index;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type;
        }

        const uint IconFlag = 0x100, Small = 1, UseAttributes = 0x10, SystemIndex = 0x4000,
                   Overlays = 0x20, OverlayIndex = 0x40;
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfo(string name, uint attributes, out FileInfo info, uint size, uint flags);
        [DllImport("shell32.dll", ExactSpelling = true)]
        static extern int SHGetImageList(int size, ref Guid iid, out IntPtr list);
        [DllImport("comctl32.dll")] static extern IntPtr ImageList_GetIcon(IntPtr list, int index, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

        internal static Task<Bitmap> Load(Entry item, Size size, bool tile)
        {
            var result = new TaskCompletionSource<Bitmap>(TaskCreationOptions.RunContinuationsAsynchronously);
            jobs.Add(delegate {
                Bitmap icon = null;
                try { icon = Read(item, size, tile); }
                catch (Exception) { /* Keep the built-in file symbol if a handler is unavailable. */ }
                result.SetResult(icon);
            });
            return result.Task;
        }

        static Bitmap Read(Entry item, Size size, bool tile)
        {
            bool individual = item.OwnIcon && item.Path.Length < 260;
            string name = individual ? item.Path : "file" + System.IO.Path.GetExtension(item.Name);
            uint flags = IconFlag | SystemIndex | (individual ? Overlays | OverlayIndex : UseAttributes);
            if (!tile && size.Height < 30) flags |= Small;
            FileInfo info;
            var ok = SHGetFileInfo(name, 0x80, out info, (uint)Marshal.SizeOf(typeof(FileInfo)), flags);
            try
            {
                if (ok == IntPtr.Zero || info.Icon == IntPtr.Zero) return null;
                int side = Math.Min(size.Width, size.Height);
                if (tile) side = Math.Max(1, side * 3 / 4);
                using (var source = tile ? LargeIcon(info.Index, side) ?? Copy(info.Icon) : Copy(info.Icon))
                {
                    // Do not blur the native small icon to fill the extra row padding.
                    int edge = Math.Min(side, tile ? source.Width * 2 : source.Width);
                    var output = new Bitmap(size.Width, size.Height);
                    try
                    {
                        using (var g = Graphics.FromImage(output))
                        {
                            int x = (size.Width - edge) / 2, y = (size.Height - edge) / 2;
                            if (edge == source.Width) g.DrawImageUnscaled(source, x, y);
                            else
                            {
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                g.DrawImage(source, new Rectangle(x, y, edge, edge));
                            }
                        }
                        return output;
                    }
                    catch { output.Dispose(); throw; }
                }
            }
            finally { if (info.Icon != IntPtr.Zero) DestroyIcon(info.Icon); }
        }

        static Bitmap Copy(IntPtr handle)
        {
            using (var icon = Icon.FromHandle(handle)) return icon.ToBitmap();
        }

        static Bitmap LargeIcon(int index, int side)
        {
            // SHIL_JUMBO may contain a 32/48 px icon in a nearly empty 256 px tile.
            // Use the native extra-large icon if there is no full-size resource.
            Guid iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
            for (int size = side > 48 ? 4 : 2; size >= 2; size -= 2)
            {
                IntPtr list;
                if (SHGetImageList(size, ref iid, out list) < 0 || list == IntPtr.Zero) continue;
                try
                {
                    uint overlay = ((uint)index >> 24) & 15;
                    IntPtr h = ImageList_GetIcon(list, index & 0xffffff, 1u | (overlay << 8));
                    if (h == IntPtr.Zero) continue;
                    try
                    {
                        Bitmap icon = Copy(h);
                        if (size == 2 || HasLargeArtwork(icon)) return icon;
                        icon.Dispose();
                    }
                    finally { DestroyIcon(h); }
                }
                finally { Marshal.Release(list); }
            }
            return null;
        }

        static bool HasLargeArtwork(Bitmap image)
        {
            int minX = image.Width, maxX = 0, minY = image.Height, maxY = 0;
            for (int y = 4; y < image.Height; y += 8)
                for (int x = 4; x < image.Width; x += 8)
                {
                    if (image.GetPixel(x, y).A < 32) continue;
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                    if (maxX - minX >= 128 || maxY - minY >= 128) return true;
                }
            return false;
        }
    }
}