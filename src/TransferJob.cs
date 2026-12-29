using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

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

    sealed class TransferJob
    {
        internal volatile string Caption;
        readonly TransferActivity activity;
        internal readonly bool Moving;
        internal string[] Files;
        internal string Destination;
        internal bool Running, Probed;
        internal readonly System.Threading.Tasks.TaskCompletionSource<bool> Turn =
            new System.Threading.Tasks.TaskCompletionSource<bool>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly int Mode;
        internal readonly bool MemoryMove;
        internal bool Refused;
        internal volatile bool Cancelled, Paused, Finalizing, KeptCopy;
        internal volatile int Limit;
        internal long Done, Total;
        internal volatile string Stage;
        internal volatile string WindowsReason;
        internal volatile int WindowsCount;
        internal bool RouteShown;
        internal bool UseWindows(string reason, string path = null)
        {
            WindowsReason = reason + (path == null ? "" : "　" + Path.GetFileName(path));
            return false;
        }
        internal string Route
        {
            get
            {
                if (!Moving || MemoryMove || WindowsReason == null) return null;
                return (WindowsCount > 0 ? WindowsCount + "件は" : "") + "Windows標準で移動　" + WindowsReason;
            }
        }
        internal volatile int BufferMB;
        internal readonly Stopwatch Age = Stopwatch.StartNew();
        readonly Stopwatch active = new Stopwatch();
        long lastBytes, lastMs;
        double rateNow, delayCredit;
        int lastLimit;
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
        [DllImport("kernel32.dll")] static extern bool SetThreadPriority(IntPtr thread, int priority);
        internal TransferJob(MainWindow host, int mode, string path, bool move, bool memoryMove = false)
        {
            MemoryMove = memoryMove;
            Mode = memoryMove ? 2 : mode;
            Moving = move;
            Limit = mode == 1 ? 30 : 0;
            activity = host != null && (mode == 0 || memoryMove) ? host.Activity : null;
            Caption = Path.GetFileName(path.TrimEnd('\\'));
            Stage = move ? "移動の準備中" : "コピーの準備中";
        }
        internal void SetItem(string path, int index, int count)
        {
            string name = Path.GetFileName(path);
            Caption = count > 1 ? String.Format("{0}件中 {1}件目　{2}", count, index + 1, name) : name;
        }
        internal volatile bool LocalMove, UndoPending;
        internal void BeginLocalMove(int count)
        {
            Check();
            LocalMove = true;
            Interlocked.Exchange(ref Total, count);
            Stage = "移動中";
            if (Mode == 1) SetThreadPriority(GetCurrentThread(), 0x10000);
        }
        internal void Shell(bool crossVolumeMove)
        {
            Check();
            Stage = null;
            if (Mode == 1 || crossVolumeMove) SetThreadPriority(GetCurrentThread(), 0x10000);
        }
        internal void BeginMoveCommit(bool lastItem)
        {
            // Disable controls only at the final point of no return. During
            // earlier commits, the next Check observes the user's request.
            Finalizing=lastItem;
        }
        internal void Cancel()
        {
            if (Finalizing || Stage == null) return;
            Cancelled = true;
            Turn.TrySetResult(false);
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
        internal int Progress
        {
            get
            {
                long total=Interlocked.Read(ref Total);
                return total==0 ? 0 : (int)Math.Min(1000,Interlocked.Read(ref Done)*1000.0/total);
            }
        }
        internal string DisplayStage
        {
            get
            {
                string stage=Stage;
                if (stage==null) return "Windows 標準";
                if (LocalMove && UndoPending) return "取り消し受付済み";
                if (Finalizing) return stage;
                if (Cancelled) return "中止処理中";
                if (!Running) return "待機中";
                return Paused ? "一時停止中" : stage;
            }
        }
        internal string Statistics(int progress)
        {
            if (Stage==null) return "Windows の転送画面で操作できます。";
            if (!Running) return "転送先　" + Destination;
            long done = Interlocked.Read(ref Done), total = Interlocked.Read(ref Total), ms = active.ElapsedMilliseconds;
            if (LocalMove && UndoPending) return "Windows の移動処理が終わると、元の場所に戻します。";
            if (LocalMove) return String.Format("{0:N0} / {1:N0} 件移動済み", done, total);
            if (ms - lastMs >= 750)
            {
                rateNow = (done - lastBytes) * 1000.0 / (ms - lastMs) / 1048576;
                lastBytes = done; lastMs = ms;
            }
            return total == 0 ? "準備が終わると転送を開始します。" :
                Moving ? String.Format("{0:0.0}%　{1:N0} MiB　{2:N1} MiB/s　バッファ {3} MiB",
                    progress/10.0,total/2097152.0,Paused ? 0 : rateNow,BufferMB) :
                String.Format("{0:N0} / {1:N0} MiB　{2:N1} MiB/s　バッファ {3} MiB",done/1048576.0,total/1048576.0,Paused ? 0 : rateNow,BufferMB);
        }
    }
}
