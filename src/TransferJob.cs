using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace TabExplorer
{
    // UI writes timestamps only. The transfer thread checks them at existing
    // I/O boundaries. No disk counters, polling timer or global input hooks.
    sealed class TransferActivity
    {
        long input, slowListing, listing;
        static bool Recent(long now, long stamp, int ms)
        {
            return stamp != 0 && now - stamp < Stopwatch.Frequency * ms / 1000;
        }
        internal void Input(long now) { Interlocked.Exchange(ref input, now); }
        internal long StartListing(long now)
        {
            if (!Recent(now, Interlocked.Read(ref input), 500)) return 0;
            Interlocked.Exchange(ref listing, now);
            return now;
        }
        internal bool Loading(long now)
        {
            // Never let a slow share or a cancelled load stall a transfer.
            return Recent(now, Interlocked.Read(ref listing), 80);
        }
        internal void Listed(long start, long now)
        {
            // Finishing an old tab must not clear a newer tab's request.
            if (Interlocked.CompareExchange(ref listing, 0, start) != start) return;
            if (now - start >= Stopwatch.Frequency * 120 / 1000)
                Interlocked.Exchange(ref slowListing, now);
        }
        internal int Level(long now)
        {
            long last = Interlocked.Read(ref input);
            if (!Recent(now, last, 1800)) return 0;
            if (!Recent(now, last, 650)) return 1;
            return Recent(now, Interlocked.Read(ref slowListing), 1200) ? 3 : 2;
        }
    }

    // A single copy pipeline per process. No polling or retained buffers between jobs.
    sealed class TransferJob
    {
        static readonly SemaphoreSlim lane = new SemaphoreSlim(1, 1);
        readonly System.Windows.Forms.Timer timer;
        readonly MainWindow owner;
        internal volatile string Caption;
        readonly TransferActivity activity;
        readonly bool moving;
        Form window;
        Label detail, speed;
        ProgressBar progress;
        Button pause, cancel;
        ComboBox rate;
        internal readonly int Mode;
        internal readonly bool MemoryMove;
        internal bool Refused;
        internal volatile bool Cancelled, Paused, Finalizing, KeptCopy;
        internal volatile int Limit;
        internal long Done, Total;
        internal volatile string Stage;
        internal volatile string WindowsReason;
        internal volatile int WindowsCount;
        bool routeShown;
        internal bool UseWindows(string reason, string path = null)
        {
            WindowsReason = reason + (path == null ? "" : "　" + Path.GetFileName(path));
            return false;
        }
        internal string Route
        {
            get
            {
                if (!moving || MemoryMove || WindowsReason == null) return null;
                return (WindowsCount > 0 ? WindowsCount + "件は" : "") + "Windows標準で移動　" + WindowsReason;
            }
        }
        internal volatile int BufferMB;
        bool acquired;
        readonly Stopwatch age = Stopwatch.StartNew(), active = new Stopwatch();
        long lastBytes, lastMs;
        double rateNow, delayCredit;
        int lastLimit;
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] static extern bool SetThreadPriority(IntPtr thread, int priority);
        internal TransferJob(MainWindow host, int mode, string path, bool move, bool memoryMove = false)
        {
            owner = host;
            MemoryMove = memoryMove;
            Mode = memoryMove ? 2 : mode;
            moving = move;
            Limit = mode == 1 ? 30 : 0;
            activity = host != null && (mode == 0 || memoryMove) ? host.Activity : null;
            Caption = Path.GetFileName(path.TrimEnd('\\'));
            Stage = move ? "移動の準備中" : "コピーの準備中";
            if (owner == null) return;
            timer = new System.Windows.Forms.Timer { Interval = 250 };
            timer.Tick += (s,e) => PaintStatus();
            timer.Start();
        }
        internal void SetItem(string path, int index, int count)
        {
            string name = Path.GetFileName(path);
            Caption = count > 1 ? String.Format("{0}件中 {1}件目　{2}", count, index + 1, name) : name;
        }
        internal void Enter()
        {
            if (!lane.Wait(0))
            {
                Stage = "ほかの転送の完了待ち";
                while (!lane.Wait(100)) Check();
            }
            acquired = true;
            Stage = "転送の準備中";
            Check();
        }
        internal void Shell(bool crossVolumeMove)
        {
            Check();
            Stage = null;
            if (Mode == 1 || crossVolumeMove) SetThreadPriority(GetCurrentThread(), 0x10000);
        }
        internal void Leave()
        {
            if (acquired) { acquired = false; lane.Release(); }
        }
        internal void Check()
        {
            while (Paused && !Cancelled) Thread.Sleep(50);
            if (Cancelled) throw new OperationCanceledException();
        }
        internal void Begin(long bytes, int buffer, string label)
        {
            BufferMB = buffer;
            Interlocked.Exchange(ref Total, bytes);
            active.Start();
            Stage = label;
        }
        // Do not queue more I/O after a slow request or while a rate cap is active.
        // Check on demand. No idle timer and no extra probes to the drive.
        long retryAfter, lastYield, slowFlushUntil;
        // Flush time is not included in the WriteFile timings. A slow commit
        // can block foreground I/O even when every buffered write was fast.
        internal void Flushed(long elapsedTicks)
        {
            if (Limit!=0 || elapsedTicks < Stopwatch.Frequency * 60 / 1000) return;
            slowFlushUntil=Stopwatch.GetTimestamp()+Stopwatch.Frequency;
            Pace(0,elapsedTicks);
        }
        // Yield with no pending I/O. After a stall we suppress read ahead. The
        // explicit rate limiter already supplies its own idle periods.
        internal void YieldDrive(bool pipeline = false)
        {
            if(Limit!=0) return;
            long now=Stopwatch.GetTimestamp();
            if (activity != null && activity.Loading(now) &&
                now - lastYield >= Stopwatch.Frequency / 25)
            {
                // Yield immediately when a foreground listing actually needs
                // I/O. Recheck between slices, never wait for the UI to signal.
                long until = now + Stopwatch.Frequency * 48 / 1000;
                do
                {
                    Check();
                    Thread.Sleep(6);
                    now = Stopwatch.GetTimestamp();
                }
                while (now < until && Limit == 0 && activity.Loading(now));
                lastYield = now;
                return;
            }
            int level = activity == null ? 0 : activity.Level(now);
            if (level == 0 && !pipeline) return;
            int interval = level == 3 ? 42 : level == 2 ? 78 : level == 1 ? 95 : 100;
            if (now - lastYield < Stopwatch.Frequency * interval / 1000) return;
            // A delayed request already yielded in Pace. Keep parallel reads
            // paired and joined before sleeping, also during verification.
            if (lastYield != 0 && MayReadAhead)
                Thread.Sleep(level == 3 ? 28 : level == 2 ? 14 : level == 1 ? 8 : 6);
            lastYield=Stopwatch.GetTimestamp();
        }
        // Bound write-back bursts even when the foreground work belongs to
        // another process. No global input hooks or drive polling are needed.
        internal static int FlushIntervalMiB(int limit, int activityLevel)
        {
            if (limit != 0) return 64;
            return activityLevel >= 2 ? 8 : 16;
        }
        internal int FlushMiB
        {
            get
            {
                long now=Stopwatch.GetTimestamp();
                int limit=Limit;
                if (limit==0 && now<slowFlushUntil) return 8;
                return FlushIntervalMiB(limit, activity == null ? 0 : activity.Level(now));
            }
        }
        internal bool MayReadAhead
        {
            get { return Limit==0 && Stopwatch.GetTimestamp()>=Interlocked.Read(ref retryAfter); }
        }
        // Split each batch into short requests. Pace both halves of the transfer
        // so a large RAM buffer cannot turn a speed limit into a long write burst.
        internal void Pace(int bytes, long elapsedTicks)
        {
            int limit = Limit;
            double elapsed = elapsedTicks * 1000.0 / Stopwatch.Frequency;
            if (limit == 0)
            {
                if (elapsed >= 60)
                {
                    Interlocked.Exchange(ref retryAfter,Stopwatch.GetTimestamp()+Stopwatch.Frequency/4);
                    Thread.Sleep((int)Math.Min(32,elapsed / 4));
                }
                return;
            }
            // In limited mode reads and writes run in order. An in-flight
            // read may still finish just as a user selects a limit.
            lock(pacing) PaceLimited(bytes,limit,elapsed);
        }
        readonly object pacing=new object();
        void PaceLimited(int bytes,int limit,double elapsed)
        {
            if (limit != lastLimit) { delayCredit = 0; lastLimit = limit; }
            delayCredit = Math.Max(0, delayCredit + bytes * 500.0 / (1048576.0 * limit) - elapsed);
            while (delayCredit >= 10 && limit == Limit)
            {
                Check();
                long then = Stopwatch.GetTimestamp();
                Thread.Sleep(Math.Min(40, (int)delayCredit));
                delayCredit -= (Stopwatch.GetTimestamp() - then) * 1000.0 / Stopwatch.Frequency;
            }
        }
        internal void Finish()
        {
            if (timer != null) timer.Dispose();
            if (window != null) window.Dispose();
        }
        sealed class ProgressWindow : Form
        {
            protected override bool ShowWithoutActivation { get { return true; } }
        }
        void PaintStatus()
        {
            string stage = Stage;
            if (!routeShown && !owner.IsDisposed && (stage == null || WindowsCount > 0) && Route != null)
            {
                routeShown = true;
                owner.TransferRoute(Route);
            }
            if (stage == null) { if (window != null) window.Hide(); timer.Stop(); return; }
            if (owner.IsDisposed || age.ElapsedMilliseconds < 750 || !owner.Visible) return;
            if (window == null)
            {
                window = new ProgressWindow { Text = "ファイル転送", Font = owner.Font, AutoScaleDimensions = new SizeF(96,96),
                    AutoScaleMode = AutoScaleMode.Dpi, ClientSize = new Size(458,164), BackColor = ExplorerColors.Surface,
                    MaximizeBox = false, MinimizeBox = false, FormBorderStyle = FormBorderStyle.FixedDialog,
                    StartPosition = FormStartPosition.Manual, ShowInTaskbar = false };
                detail = new Label { Left=18,Top=12,Width=422,Height=24,AutoEllipsis=true,UseMnemonic=false,Font=owner.Emphasis };
                progress = new ProgressBar { Left=18,Top=43,Width=422,Height=13,Maximum=1000 };
                speed = new Label { Left=18,Top=65,Width=425,Height=29,AutoEllipsis=true };
                rate = new ComboBox { Left=18,Top=111,Width=151,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="速度上限" };
                int[] values = { 0, 10, 30, 50, 100, 200 };
                foreach (int n in values) rate.Items.Add(n == 0 ? "速度　自動" : "上限 " + n + " MiB/s");
                rate.SelectedIndex = Array.IndexOf(values, Limit);
                rate.SelectedIndexChanged += (s,e) => Limit = values[rate.SelectedIndex];
                pause = new Button { Left=223,Top=106,Width=106,Height=34,Text="一時停止" };
                cancel = new Button { Left=338,Top=106,Width=102,Height=34,Text="中止" };
                pause.Click += (s,e) => { Paused = !Paused; pause.Text = Paused ? "再開" : "一時停止"; };
                cancel.Click += (s,e) => { Cancelled = true; cancel.Enabled = pause.Enabled = false; };
                window.FormClosing += (s,e) => { if(e.CloseReason==CloseReason.UserClosing) { e.Cancel = true; if (Stage != null) cancel.PerformClick(); } };
                window.Controls.AddRange(new Control[] { detail,progress,speed,rate,pause,cancel });
                var area = Screen.FromControl(owner).WorkingArea;
                window.Location = new Point(Math.Max(area.Left,Math.Min(owner.Right,area.Right)-window.Width-26),
                    Math.Max(area.Top,Math.Min(owner.Bottom,area.Bottom)-window.Height-60));
                window.Show(owner);
            }
            long done = Interlocked.Read(ref Done), total = Interlocked.Read(ref Total), ms = active.ElapsedMilliseconds;
            if (ms - lastMs >= 750)
            {
                rateNow = (done - lastBytes) * 1000.0 / (ms - lastMs) / 1048576;
                lastBytes = done; lastMs = ms;
            }
            detail.Text = (Finalizing ? stage : Cancelled ? "中止処理中" : Paused ? "一時停止中・" + stage : stage) + "　" + Caption;
            progress.Value = total == 0 ? 0 : (int)Math.Min(1000, done * 1000.0 / total);
            cancel.Enabled = !Cancelled && !Finalizing;
            pause.Enabled = rate.Enabled = total > 0 && !Cancelled && !Finalizing;
            speed.Text = total == 0 ? "準備が終わると転送を開始します。" :
                moving ? String.Format("{0:0.0}%　{1:N0} MiB　{2:N1} MiB/s　バッファ {3} MiB",
                    Math.Min(100,done*100.0/total),total/2097152.0,Paused ? 0 : rateNow,BufferMB) :
                String.Format("{0:N0} / {1:N0} MiB　{2:N1} MiB/s　バッファ {3} MiB",done/1048576.0,total/1048576.0,Paused ? 0 : rateNow,BufferMB);
        }
    }
}
