using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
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
        internal sealed class Space
        {
            internal string Free, Total, Unavailable = "取得できません";
            internal DateTime ReadAt;
            internal bool TimedOut;
            internal DriveType Type;
            internal string Used;
            internal double Fraction;
            internal int Percent { get { return (int)Math.Round(Fraction*100); } }
            // Mounted ISO images normally report zero free bytes. Show their size without a low-space warning.
            internal bool DiscSizeOnly { get { return Type == DriveType.CDRom && Free != null && Fraction == 1; } }
            internal bool Low { get { return !DiscSizeOnly && Fraction >= .9; } }
            internal string CapacityLabel { get { return DiscSizeOnly ? "容量 " + Total : "空き " + Free; } }
            internal void SetCapacity(long total, long free)
            {
                if (total <= 0) return;
                free = Math.Max(0, Math.Min(total, free));
                Free = CapacityText(free);
                Total = CapacityText(total);
                Used = CapacityText(total-free);
                Fraction = (double)(total-free)/total;
            }
        }
        readonly Dictionary<string,Space> volumes = new Dictionary<string,Space>(StringComparer.OrdinalIgnoreCase);
        static string DriveRoot(Pane pane)
        {
            if (pane == null) return "";
            string root = Path.GetPathRoot(pane.Tab.Path);
            return root != null && root.Length == 3 && root[1] == ':' ? root.ToUpperInvariant() : "";
        }
        // Network mappings can outlive a lost connection. Share the failure across
        // panes on the same drive letter (or UNC share), not across all network tabs.
        readonly HashSet<string> offlineShares = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal static bool NetworkLoss(Exception error)
        {
            // Only Win32 network failures. A missing folder or denied access must
            // not suspend the other tabs on a reachable drive.
            if (!(error is IOException) || ((uint)error.HResult >> 16) != 0x8007) return false;
            switch (error.HResult & 0xffff)
            {
                case 53: case 58: case 59: case 64: case 67: // bad path, server error, share dropped
                case 1201: case 1222: case 1231: case 1232: case 1236: case 2250:
                    return true;
                default: return false;
            }
        }
        internal bool ShareOffline(string path)
        {
            return offlineShares.Count != 0 && offlineShares.Contains(Path.GetPathRoot(path));
        }
        internal void ShareLost(string path)
        {
            string root = Path.GetPathRoot(path);
            offlineShares.Add(root);
            SpaceRead pending;
            if (reads.TryGetValue(root, out pending)) pending.Stop();
            volumes.Remove(root);
            changedDrives.Remove(root);
            SetSpaceLabel(root, OfflineSpace());
            foreach (var pane in Panes)
                if (pane.Live && String.Equals(Path.GetPathRoot(pane.Tab.Path), root, StringComparison.OrdinalIgnoreCase))
                    pane.PauseShare();
        }
        internal void ShareRestored(string path, Pane source)
        {
            if (offlineShares.Count == 0) return;
            string root = Path.GetPathRoot(path);
            if (!offlineShares.Remove(root)) return;
            foreach (var pane in Panes)
                if (pane != source && pane.Live && String.Equals(Path.GetPathRoot(pane.Tab.Path), root, StringComparison.OrdinalIgnoreCase))
                    pane.DriveChanged(true);
            if (root.Length == 3 && (root == displayedRoot || driveMenuOpen || overview != null))
            {
                SpaceRead pending;
                if (reads.TryGetValue(root, out pending) && pending.Stopped) pending.Reconnected = true;
                else QuerySpace(root, true);
            }
        }
        static Space OfflineSpace()
        {
            return new Space { Unavailable = "未接続", ReadAt = DateTime.UtcNow };
        }

        internal static string CapacityText(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB", "PB", "EB" };
            int unit = 0;
            double value = bytes;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            return value.ToString(unit == 0 ? "0" : "0.#") + " " + units[unit];
        }
        // A blocked filesystem call cannot be abandoned on a shared pool thread:
        // cancellation must target only this read, never a later operation on that thread.
        internal sealed class SpaceRead
        {
            [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
            [DllImport("kernel32.dll")] static extern SafeWaitHandle OpenThread(uint access, bool inherit, uint id);
            [DllImport("kernel32.dll")] static extern bool CancelSynchronousIo(SafeWaitHandle thread);
            readonly object gate = new object();
            SafeWaitHandle worker;
            internal volatile bool Stopped;
            internal bool Reconnected;

            internal Space Run(string root, Func<string,SpaceRead,Space> reader)
            {
                using (var handle = OpenThread(1 /* THREAD_TERMINATE required by CancelSynchronousIo */, false, GetCurrentThreadId()))
                {
                    lock (gate) worker = handle;
                    try { return Stopped ? null : reader(root, this); }
                    finally { lock (gate) worker = null; }
                }
            }
            internal void Stop()
            {
                if (Stopped) return;
                Stopped = true;
                Task.Run(() => {
                    lock (gate)
                        if (worker != null && !worker.IsInvalid) CancelSynchronousIo(worker);
                });
            }
        }
        readonly Dictionary<string,SpaceRead> reads = new Dictionary<string,SpaceRead>(StringComparer.OrdinalIgnoreCase);
        internal Func<string,SpaceRead,Space> CapacityReader = ReadSpace;
        static Space ReadSpace(string root, SpaceRead read)
        {
            var result = new Space();
            try
            {
                var disk = new DriveInfo(root);
                bool ready = disk.IsReady;
                if (read.Stopped) return null;
                var type = result.Type = disk.DriveType;
                if (read.Stopped) return null;
                if (!ready)
                {
                    if (type == DriveType.CDRom) result.Unavailable = "ディスクなし";
                    else if (type == DriveType.Removable) result.Unavailable = "メディアなし";
                    else if (type == DriveType.Network) result.Unavailable = "未接続";
                }
                else
                {
                    long total = disk.TotalSize;
                    if (read.Stopped) return null;
                    if (total > 0)
                    {
                        result.SetCapacity(total, disk.AvailableFreeSpace);
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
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
            if (volumes.ContainsKey(drive) || reads.ContainsKey(drive)) changedDrives.Add(drive);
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
            if (changedDrives.Count == 0 || (overview == null && !changedDrives.Contains(displayedRoot))) return;
            transferSpace.Stop();
            transferSpace.Start();
        }
        void RefreshChangedDrive()
        {
            if (overview != null)
            {
                foreach (string root in new List<string>(changedDrives)) QuerySpace(root, true);
            }
            else if (changedDrives.Contains(displayedRoot)) UpdateCapacity();
        }
        [DllImport("kernel32.dll", EntryPoint = "GetLogicalDrives")]
        static extern uint LetterMask();
        static uint LetterBit(string root) { return 1u << (Char.ToUpperInvariant(root[0]) - 'A'); }

        // Some mappings disappear without a volume notification. This reads only
        // the local drive-letter mask, never a folder, network share or capacity.
        readonly Timer driveLetters = new Timer { Interval = 500 };
        readonly string systemDrive = Path.GetPathRoot(Environment.SystemDirectory);
        uint knownLetters = LetterMask(), removedMedia;
        bool driveMenuOpen;

        internal void UpdateLetterWatch()
        {
            if (!ready || closing || Disposing || IsDisposed) return;
            bool needed = driveMenuOpen || overview != null;
            if (!needed)
                foreach (var pane in Panes)
                {
                    if (pane == null || !pane.Live) continue;
                    string root = DriveRoot(pane);
                    if (root.Length != 0 && !String.Equals(root, systemDrive, StringComparison.OrdinalIgnoreCase))
                    {
                        needed = true;
                        break;
                    }
                }
            driveLetters.Interval = driveMenuOpen ? 500 : 1200;
            driveLetters.Enabled = needed;
        }

        internal bool DriveMissing(Pane pane)
        {
            string root = DriveRoot(pane);
            if (root.Length == 0) return false;
            uint bit = LetterBit(root);
            uint mask = LetterMask();
            return (removedMedia & bit) != 0 || (mask != 0 && (mask & bit) == 0);
        }
        void DeviceChanged(IntPtr action, IntPtr data)
        {
            if (!ready || closing || IsDisposed || Disposing) return;
            const int arrival = 0x8000, removal = 0x8004, volume = 2;
            long change = action.ToInt64();
            if (change == 7) { SyncLetters(); return; } // DBT_DEVNODES_CHANGED
            if ((change != arrival && change != removal) || data == IntPtr.Zero) return;
            if (Marshal.ReadInt32(data) < 18 || Marshal.ReadInt32(data, 4) != volume) return;
            uint units = (uint)Marshal.ReadInt32(data, 12);
            SyncLetters(change == removal ? units : 0, change == arrival ? units : 0);
        }
        void SyncLetters(uint removed = 0, uint added = 0)
        {
            uint mask = LetterMask();
            if (mask == 0) return;
            removed |= knownLetters & ~mask;
            added |= mask & ~knownLetters;
            knownLetters = mask;
            // A card reader can keep its letter while the medium is absent.
            removedMedia = (removedMedia | removed) & mask & ~added;
            if ((removed | added) == 0) return;
            DriveHealth.InvalidateDevices();
            for (int index = 0; index < 26; index++)
            {
                uint bit = 1u << index;
                if (((removed | added) & bit) == 0) continue;
                string root = (char)('A' + index) + ":\\";
                SpaceRead read;
                bool present = (mask & bit) != 0 && (removed & bit) == 0;
                if (reads.TryGetValue(root, out read))
                {
                    read.Stop();
                    read.Reconnected = present;
                }
                offlineShares.Remove(root);
                changedDrives.Remove(root);
                volumes.Remove(root);
                foreach (var pane in Panes)
                    if (pane != null && pane.Live && DriveRoot(pane) == root) pane.DriveChanged(present);
                if (root == displayedRoot) RefreshSummary();
                bool listed = SetSpaceLabel(root, present ? null : new Space { Unavailable = "取り外し済み", ReadAt = DateTime.UtcNow }, present);
                if (present && (root == displayedRoot || (listed && driveMenuOpen) || overview != null)) QuerySpace(root, false);
            }
            if (overview != null) overview.Sync(mask);
        }
        bool SetSpaceLabel(string root, Space value, bool present = true)
        {
            if (overview != null) overview.Report(root, value);
            foreach (ToolStripItem item in drives.DropDownItems)
            {
                var choice = item as ToolStripMenuItem;
                if (choice == null || !String.Equals(choice.Tag as string, root, StringComparison.OrdinalIgnoreCase)) continue;
                choice.Enabled = present;
                choice.ShortcutKeyDisplayString = present ? SpaceInfo(value) : value.Unavailable;
                return true;
            }
            return false;
        }
        void PublishSpace(string root, Space sample)
        {
            sample.ReadAt = DateTime.UtcNow;
            volumes[root] = sample;
            SetSpaceLabel(root, sample);
            if (DriveRoot(Active) == root) RefreshSummary();
            else if (overview == null) return;
            if (sample.Free != null && changedDrives.Contains(root) && !transferSpace.Enabled) transferSpace.Start();
        }
        // The deadline bounds the display even when a driver ignores cancellation.
        // Keep the slot until the call exits so repeated F4/F5 never pile up reads.
        async void QuerySpace(string root, bool force)
        {
            if (root.Length == 0 || closing || IsDisposed || !ready) return;
            uint bit = LetterBit(root);
            if ((LetterMask() & bit) == 0) { SyncLetters(); return; }
            if ((removedMedia & bit) != 0)
            {
                SetSpaceLabel(root, new Space { Unavailable = "取り外し済み", ReadAt = DateTime.UtcNow }, false);
                return;
            }
            if (offlineShares.Contains(root))
            {
                SetSpaceLabel(root, OfflineSpace());
                return;
            }
            SpaceRead running;
            if (reads.TryGetValue(root, out running))
            {
                if (running.Stopped) SetSpaceLabel(root, TimedOutSpace());
                return;
            }
            Space space;
            if (volumes.TryGetValue(root, out space) && !force && !changedDrives.Contains(root))
            {
                if (space.TimedOut && root != displayedRoot) return;
                int seconds = space.Free == null ? 120 : 15;
                if (DateTime.UtcNow - space.ReadAt < TimeSpan.FromSeconds(seconds)) return;
            }
            changedDrives.Remove(root);
            var read = new SpaceRead();
            reads[root] = read;
            if (space == null || space.Free == null) SetSpaceLabel(root, null);
            var reader = CapacityReader;
            var task = Task.Factory.StartNew(() => read.Run(root, reader), System.Threading.CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (await Task.WhenAny(task, Task.Delay(3000)) != task && !read.Stopped && !IsDisposed && !Disposing && !closing)
            {
                read.Stop();
                PublishSpace(root, TimedOutSpace());
            }
            var sample = await task;
            reads.Remove(root);
            if (IsDisposed || Disposing || closing) return;
            if (read.Stopped)
            {
                if (read.Reconnected && (root == displayedRoot || driveMenuOpen || overview != null)) QuerySpace(root, false);
                return;
            }
            if ((LetterMask() & bit) == 0) { SyncLetters(); return; }
            PublishSpace(root, sample);
        }
        static Space TimedOutSpace()
        {
            return new Space { TimedOut = true, Unavailable = "応答なし", ReadAt = DateTime.UtcNow };
        }
        static string SpaceInfo(Space value)
        {
            if (value == null || value.ReadAt == default(DateTime)) return "空き容量を確認中…";
            if (value.Free == null) return value.Unavailable;
            return value.CapacityLabel + (value.DiscSizeOnly ? "" : " / " + value.Total);
        }
        internal bool ReadingSpace(string root) { return reads.ContainsKey(root); }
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
            string text = summary + "　｜　" + root.Substring(0, 2) + " " + value.CapacityLabel;
            if (text.Length > 180 || TextRenderer.MeasureText(text, Font).Width + inset + notice.Padding.Left >
                notice.ClientSize.Width) return summary;
            return text;
        }
    }
}
