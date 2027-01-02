using System;
using System.Collections.Generic;
using System.IO;

namespace TabExplorer
{
    // Each watcher owns its notifications, including those still queued when a tab switches.
    sealed class FolderWatch : IDisposable
    {
        readonly object gate = new object();
        readonly Action<FolderWatch> notify;
        HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool pending, all, restart;
        internal volatile bool Failed;

        FileSystemWatcher contents, parent;
        public string Path { get; private set; }

        FolderWatch(string path, Action<FolderWatch> notify)
        {
            Path = path;
            this.notify = notify;
        }

        void Record(string path, string oldPath, bool lost)
        {
            // Do not refresh the listing for each write to our private work file.
            // The rename to the finished video must always reach the pane.
            if (!lost && oldPath == null && path != null &&
                System.IO.Path.GetFileName(path).StartsWith(".te-audio-",StringComparison.OrdinalIgnoreCase) &&
                Actions.Staging(path)) return;
            lock (gate)
            {
                restart |= lost;
                if (lost) all = true;
                if (!all)
                {
                    paths.Add(path);
                    if (oldPath != null) paths.Add(oldPath);
                    if (paths.Count >= 512) all = true;
                }
                if (pending) return;
                pending = true;
            }
            notify(this);
        }

        public bool Pending { get { lock (gate) return pending; } }

        public static FolderWatch TryOpen(string path, Action<FolderWatch> notify)
        {
            var watch = new FolderWatch(path, notify);
            var directory = new DirectoryInfo(path);
            // The contents handle follows a moved directory. Its parent reports changes to the name at this path.
            if (directory.Parent != null)
                watch.parent = watch.Open(directory.Parent.FullName, directory.Name, true);
            watch.contents = watch.Open(path, "*", false);
            return watch.contents == null && watch.parent == null ? null : watch;
        }

        FileSystemWatcher Open(string directory, string filter, bool watchName)
        {
            FileSystemWatcher watch = null;
            try
            {
                watch = new FileSystemWatcher(directory, filter);
                watch.Error += (s, e) => {
                    // An unsupported provider may immediately fail every new watcher.
                    // Buffer overflow, in contrast, needs a normal rescan and restart.
                    if (!(e.GetException() is InternalBufferOverflowException)) Failed = true;
                    Record(null, null, true);
                };
                if (watchName)
                {
                    watch.NotifyFilter = NotifyFilters.DirectoryName;
                    watch.Created += (s, e) => Record(null, null, true);
                    watch.Deleted += (s, e) => Record(null, null, true);
                    watch.Renamed += (s, e) => Record(null, null, true);
                }
                else
                {
                    watch.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite |
                                         NotifyFilters.Size | NotifyFilters.Attributes;
                    watch.Changed += (s, e) => Record(e.FullPath, null, false);
                    watch.Created += (s, e) => Record(e.FullPath, null, false);
                    watch.Deleted += (s, e) => Record(e.FullPath, null, false);
                    watch.Renamed += (s, e) => Record(e.FullPath, e.OldFullPath, false);
                }
                watch.EnableRaisingEvents = true;
                return watch;
            }
            catch (IOException) {}
            catch (UnauthorizedAccessException) {}
            catch (ArgumentException) {}
            if (watch != null) watch.Dispose();
            return null;
        }

        public void Dispose()
        {
            if (contents != null) contents.Dispose();
            if (parent != null) parent.Dispose();
        }

        // A null set means the batch was too large to invalidate images individually.
        public HashSet<string> Drain(out bool restartWatcher)
        {
            lock (gate)
            {
                restartWatcher = restart;
                var changed = all ? null : paths;
                paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                pending = all = restart = false;
                return changed;
            }
        }
    }
}

