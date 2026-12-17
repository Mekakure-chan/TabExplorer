using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        // A delayed message pump can also mean that the computer was asleep.
        // Log on recovery only. Never serialize the session, filenames or window text.
        Timer delayProbe;
        readonly Stopwatch probe = new Stopwatch();
        Task delayWrite = Task.FromResult(true);
        internal void ConfigureMonitor()
        {
            if (!Model.MonitorDelays)
            {
                if (delayProbe != null) delayProbe.Stop();
                probe.Reset();
                return;
            }
            if (delayProbe == null)
            {
                delayProbe = new Timer { Interval = 1000 };
                delayProbe.Tick += (s,e) => {
                    long gap = probe.ElapsedMilliseconds;
                    probe.Restart();
                    if (gap < 3000 || !delayWrite.IsCompleted || closing) return;
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " gap_ms=" + gap +
                        " tabs=" + Panes.Sum(p => p.State.Tabs.Count) + " panes=" + PaneLayout.VisibleCount(Model.Layout) +
                        " transfers=" + operations + " reads=" + localReads.Count + Environment.NewLine;
                    delayWrite = Task.Run(() => WriteDelay(file, line));
                };
            }
            probe.Restart();
            delayProbe.Start();
        }
        internal static void WriteDelay(string profile, string line)
        {
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(profile));
                Directory.CreateDirectory(dir);
                string log = Path.Combine(dir, "ui-delays.log");
                if (File.Exists(log) && new FileInfo(log).Length >= 262144) File.WriteAllText(log, line);
                else File.AppendAllText(log, line);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        int lastSlowRead;
        bool seenSlowRead;
        bool BusyReading
        {
            get { return IsTransferring || (seenSlowRead && unchecked((uint)(Environment.TickCount - lastSlowRead)) < 1500); }
        }
    }

    sealed partial class Pane
    {
        // A short round trip to another tab should reuse the existing tiles.
        readonly Timer releaseTiles = new Timer { Interval = 30000 };
        void ScheduleTileRelease()
        {
            if (live && Tab.Pictures) releaseTiles.Stop();
            else if (!releaseTiles.Enabled && cached.Count + freeSlots.Count != 0) releaseTiles.Start();
        }
        internal void ReleaseUnusedTiles()
        {
            releaseTiles.Stop();
            if ((live && Tab.Pictures) || cached.Count + freeSlots.Count == 0) return;
            ReplaceTiles(large.ImageSize);
        }
        // Prefer the requested edge after a scroll. Do not enumerate or read outside the viewport.
        int previousScroll, pictureDirection;
        void PrioritizeScroll()
        {
            if (pictureDirection == 0) return;
            if (pending.Count > 1 && pending.Count <= 256)
            {
                var ordered = pending.ToArray();
                Array.Sort(ordered);
                if (pictureDirection > 0) Array.Reverse(ordered);
                pending.Clear();
                foreach (int i in ordered) pending.Enqueue(i);
            }
            pictureDirection = 0;
        }
    }
}
