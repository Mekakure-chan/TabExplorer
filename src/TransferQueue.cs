using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Actions
    {
        // This probe runs only when a move would otherwise wait. Never enumerate
        // a folder or contact a network share to calculate its size.
        internal const long SmallMoveBytes = 5000000;
        static string LocalParent(string path, Dictionary<string,string> parents)
        {
            string result;
            if (parents.TryGetValue(path,out result)) return result;
            string root=Path.GetPathRoot(path);
            if (parents.Count>=8 || root.Length!=3 || root[1]!=':' ||
                new DriveInfo(root).DriveType!=DriveType.Fixed) return null;
            for (var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)
                if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint)!=0) return null;
            result=ResolvedDirectory(path);
            parents[path]=result;
            return result;
        }
        static bool Overlap(string a,string b)
        {
            return Inside(a,b) || Inside(b,a);
        }
        internal static bool CanPass(TransferJob candidate, TransferJob[] earlier)
        {
            try
            {
                if (!candidate.Moving || candidate.Files.Length==0 || candidate.Files.Length>64) return false;
                var parents=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                string dest=LocalParent(candidate.Destination,parents);
                if (dest==null) return false;
                var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long left=SmallMoveBytes;
                foreach (string path in candidate.Files)
                {
                    if (candidate.Cancelled) return false;
                    var file=new FileInfo(path);
                    string parent=LocalParent(file.DirectoryName,parents);
                    if (parent==null || !file.Exists || file.Length>left ||
                        (file.Attributes & ~(FileAttributes.Archive|FileAttributes.Normal|FileAttributes.NotContentIndexed))!=0)
                        return false;
                    left-=file.Length;
                    string output=Path.Combine(candidate.Destination,file.Name);
                    if (!paths.Add(Path.Combine(parent,file.Name)) || !paths.Add(Path.Combine(dest,file.Name)) ||
                        File.Exists(output) || Directory.Exists(output) || !PlainStreams(path,false)) return false;
                }
                // Include queued work as well as both ends of the active transfer.
                // Bound the work even if the previous selection has 100,000 files.
                int budget=2048;
                foreach (var job in earlier)
                {
                    if ((budget-=job.Files.Length)<0 || candidate.Cancelled) return false;
                    string target=LocalParent(job.Destination,parents);
                    if (target==null) return false;
                    foreach (var path in job.Files)
                    {
                        string parent=LocalParent(Path.GetDirectoryName(path),parents);
                        if (parent==null) return false;
                        string name=Path.GetFileName(path);
                        string source=Path.Combine(parent,name), output=Path.Combine(target,name);
                        foreach (var p in paths)
                            if (Overlap(p,source) || Overlap(p,output)) return false;
                    }
                }
                return true;
            }
            catch (Exception) { return false; } // A failed optional probe always means FIFO.
        }
    }

    // Owned by the UI thread. A waiting job holds no transfer thread, open
    // handles, or copy buffers. Only one optional size probe can run at a time.
    sealed class TransferQueue
    {
        readonly List<TransferJob> jobs=new List<TransferJob>();
        TransferJob main, small;
        bool checking;
        Timer timer;
        TransferWindow window;
        MainWindow owner;

        internal Task<bool> Enqueue(MainWindow host,TransferJob job,string[] files,string destination)
        {
            owner=host;
            job.Files=files;
            job.Destination=destination;
            if (files.Length>1) job.Caption=files.Length.ToString("N0")+"件　"+job.Caption;
            jobs.Add(job);
            if (timer==null && host!=null)
            {
                timer=new Timer { Interval=250 };
                timer.Tick+=(s,e)=>Refresh();
                timer.Start();
            }
            Dispatch();
            return job.Turn.Task;
        }

        void Dispatch()
        {
            if (main==null && small==null)
            {
                main=jobs.FirstOrDefault(j=>!j.Cancelled);
                if (main==null) return;
                main.Running=true;
                main.Turn.TrySetResult(true);
            }
            if (checking || main==null || small!=null) return;
            var next=jobs.FirstOrDefault(j=>!j.Running && !j.Cancelled && j.Moving && !j.Probed);
            if (next==null) return;
            checking=true;
            next.Probed=true;
            Probe(next,jobs.TakeWhile(j=>j!=next).ToArray());
        }
        async void Probe(TransferJob job,TransferJob[] earlier)
        {
            bool allowed=await Task.Run(()=>Actions.CanPass(job,earlier));
            checking=false;
            if (allowed && !job.Cancelled && !job.Running && jobs.Contains(job) &&
                main!=null && small==null && Array.IndexOf(earlier,main)>=0)
            {
                small=job;
                job.Running=true;
                job.Turn.TrySetResult(true);
            }
            Dispatch();
        }

        internal bool RequestLocalUndo()
        {
            if (jobs.Count != 1 || !jobs[0].LocalMove) return false;
            jobs[0].UndoPending = true;
            return true;
        }

        internal void Remove(TransferJob job)
        {
            jobs.Remove(job);
            if (main==job) main=null;
            if (small==job) small=null;
            Dispatch();
            if (jobs.Count==0)
            {
                if (timer!=null) timer.Dispose();
                if (window!=null) window.Dispose();
                timer=null; window=null;
            }
            else Refresh();
        }
        void Refresh()
        {
            if (owner==null || owner.IsDisposed) return;
            foreach (var job in jobs)
                if (!job.RouteShown && (job.Stage==null || job.WindowsCount>0) && job.Route!=null)
                {
                    job.RouteShown=true;
                    owner.TransferRoute(job.Route);
                }
            if (!jobs.Any(j=>j.Stage!=null && !j.Cancelled))
            {
                if (window!=null) window.Hide();
                return;
            }
            if (!Environment.UserInteractive || !owner.Visible || (window==null && !jobs.Any(j=>j.Stage!=null && j.Age.ElapsedMilliseconds>=750))) return;
            if (window==null || window.IsDisposed) window=new TransferWindow(owner);
            window.UpdateJobs(jobs);
            if (!window.Visible) window.Show(owner);
        }
    }
}
