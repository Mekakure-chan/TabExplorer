using System;
using System.IO;
using System.Drawing;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        // One shot only, armed after transfers. There is no idle poll.
        readonly Timer transferSpace = new Timer { Interval = 1200 };
        string displayedRoot;
        readonly HashSet<string> changedDrives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        sealed class Space
        {
            internal string Free, Total, Unavailable = "取得できません";
            internal DateTime ReadAt;
            internal bool Pending;
        }
        readonly Dictionary<string,Space> volumes = new Dictionary<string,Space>(StringComparer.OrdinalIgnoreCase);
        static string DriveRoot(Pane pane)
        {
            if (pane == null) return "";
            string root = Path.GetPathRoot(pane.Tab.Path);
            return root != null && root.Length == 3 && root[1] == ':' ? root.ToUpperInvariant() : "";
        }
        internal static string CapacityText(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB", "PB", "EB" };
            int unit = 0;
            double value = bytes;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            return value.ToString(unit == 0 ? "0" : "0.#") + " " + units[unit];
        }
        static Space ReadSpace(string root)
        {
            var result = new Space();
            try
            {
                var disk = new DriveInfo(root);
                if (!disk.IsReady)
                {
                    if (disk.DriveType == DriveType.CDRom) result.Unavailable = "ディスクなし";
                    else if (disk.DriveType == DriveType.Removable) result.Unavailable = "メディアなし";
                }
                else
                {
                    long total = disk.TotalSize, free = disk.AvailableFreeSpace;
                    if (total > 0)
                    {
                        result.Total = CapacityText(total);
                        result.Free = CapacityText(free);
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
            result.ReadAt = DateTime.UtcNow;
            return result;
        }
        void ShowDriveSpace(Pane pane)
        {
            string root = DriveRoot(pane);
            if (root == displayedRoot) return;
            displayedRoot = root;
            QuerySpace(root, false);
        }
        void MarkDriveChanged(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length < 3 || path[1] != ':') return;
            string drive = path.Substring(0, 2) + "\\";
            if (volumes.ContainsKey(drive)) changedDrives.Add(drive);
        }
        void CapacityAfterTransfer(string[] paths, string destination, bool move, bool recycle)
        {
            if (closing || IsDisposed) return;
            MarkDriveChanged(destination);
            if (move || recycle)
            {
                // Large multi-selections usually share one drive.
                char last = default(char);
                foreach (string path in paths)
                    if (!String.IsNullOrEmpty(path) && last != path[0])
                    {
                        last = path[0];
                        MarkDriveChanged(path);
                    }
            }
            if (!changedDrives.Contains(displayedRoot)) return;
            transferSpace.Stop();
            transferSpace.Start();
        }
        void RefreshChangedDrive()
        {
            if (changedDrives.Contains(displayedRoot)) UpdateCapacity();
        }
        // No disk I/O on the UI thread. Reuse one in-flight read per letter, even
        // if the user switches tabs or opens the menu repeatedly during a slow read.
        async void QuerySpace(string root, bool force)
        {
            if (root.Length == 0 || closing || IsDisposed || !ready) return;
            Space space;
            if (!volumes.TryGetValue(root, out space)) volumes[root] = space = new Space();
            if (space.Pending || (!force && !changedDrives.Contains(root) &&
                DateTime.UtcNow - space.ReadAt < TimeSpan.FromSeconds(15))) return;
            changedDrives.Remove(root);
            space.Pending = true;
            var sample = await Task.Run(() => ReadSpace(root));
            if (IsDisposed || Disposing) return;
            volumes[root] = sample;
            if (closing) return;
            if (DriveRoot(Active) == root)
            {
                RefreshSummary();
                // A slow media request may have overlapped the transfer.
                if (changedDrives.Contains(root) && !transferSpace.Enabled) transferSpace.Start();
            }
            // Reopening the menu replaces its items. Never retain one while waiting for media.
            foreach (ToolStripItem item in drives.DropDownItems)
            {
                var choice = item as ToolStripMenuItem;
                if (choice != null && String.Equals(choice.Tag as string, root, StringComparison.OrdinalIgnoreCase))
                    choice.ShortcutKeyDisplayString = SpaceInfo(sample);
            }
        }
        static string SpaceInfo(Space value)
        {
            if (value == null || value.ReadAt == default(DateTime)) return "空き容量を確認中…";
            return value.Free == null ? value.Unavailable : "空き " + value.Free + " / " + value.Total;
        }
        internal void UpdateCapacity()
        {
            QuerySpace(DriveRoot(Active), true);
        }
        string WithCapacity(string summary, int inset)
        {
            string root = DriveRoot(Active);
            Space value;
            if (root.Length == 0 || !volumes.TryGetValue(root, out value) || value.Free == null)
                return summary;
            string text = summary + "　｜　" + root.Substring(0, 2) + " 空き " + value.Free;
            if (text.Length > 180 || TextRenderer.MeasureText(text, Font).Width + inset + notice.Padding.Left >
                notice.ClientSize.Width) return summary;
            return text;
        }
    }
}
