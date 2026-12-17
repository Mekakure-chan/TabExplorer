using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class Pane
    {
        internal Entry FocusedImage()
        {
            if (!loaded || applyingRows || !List.IsHandleCreated || List.IsDisposed ||
                List.VirtualListSize != rows.Length || rows.Length == 0) return null;
            int index = List.FocusIndex;
            if (index < 0 || index >= rows.Length) return null;
            var item = rows[index];
            if (item.Folder || item.Offline) return null;
            if (item.Image) return item;
            switch (Path.GetExtension(item.Name).ToLowerInvariant())
            {
                case ".bmp": case ".gif": case ".tif": case ".tiff": return item;
                default: return null;
            }
        }
    }

    sealed partial class FileList
    {
        // LVM_GETNEXTITEM / LVNI_FOCUSED does not materialize a virtual ListViewItem.
        internal int FocusIndex { get { return SendMessage(Handle, 0x100C, new IntPtr(-1), new IntPtr(1)).ToInt32(); } }
        internal event Action RowFocusChanged;
        bool focusQueued;
        void ObserveFocus(IntPtr notification)
        {
            // Reflected LVN_ITEMCHANGED. Ctrl+arrow can move focus without changing selection.
            if (focusQueued || RowFocusChanged == null || Marshal.ReadInt32(notification, IntPtr.Size * 2) != -101) return;
            int state = Marshal.SizeOf(typeof(NoticeHeader)) + 8;
            if (((Marshal.ReadInt32(notification, state) ^
                  Marshal.ReadInt32(notification, state + 4)) & 1) == 0) return;
            focusQueued = true;
            BeginInvoke((Action)(() => {
                focusQueued = false;
                if (!IsDisposed && RowFocusChanged != null) RowFocusChanged();
            }));
        }
    }

    sealed partial class MainWindow
    {
        readonly Timer dimensionDelay = new Timer { Interval = 140 };
        Entry dimensionTarget;
        bool readingSize;

        string FocusDimensions()
        {
            Entry item = Active == null ? null : Active.FocusedImage();
            if (dimensionTarget != item)
            {
                dimensionTarget = item;
                dimensionDelay.Stop();
                if (item != null && !item.Pixels.HasValue && !readingSize && !closing)
                    dimensionDelay.Start();
            }
            if (item == null || !item.Pixels.HasValue) return "";
            Size size = item.Pixels.Value;
            return size.IsEmpty ? "" : size.Width + " × " + size.Height + " px";
        }

        async void ReadFocusDimensions(object sender, EventArgs args)
        {
            dimensionDelay.Stop();
            var item = dimensionTarget;
            if (readingSize || item == null || item.Pixels.HasValue || closing) return;
            readingSize = true;
            try
            {
                // The entry belongs to one directory snapshot. A reload replaces it, even at the same path.
                item.Pixels = await Task.Run(() => Pictures.ReadDimensions(item.Path));
            }
            catch (Exception) { item.Pixels = Size.Empty; } // unreadable or replaced while navigating
            finally { readingSize = false; }
            if (IsDisposed || Disposing || closing) return;
            RefreshSummary();
            if (dimensionTarget != null && !dimensionTarget.Pixels.HasValue)
                dimensionDelay.Start();
        }
    }
}
