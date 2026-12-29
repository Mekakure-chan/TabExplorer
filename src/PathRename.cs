using System;
using System.Collections.Generic;
using System.IO;

namespace TabExplorer
{
    // Paths held by tabs, history and previews can refer to descendants of a renamed folder.
    sealed class PathRename
    {
        readonly string before, after, prefix;
        readonly bool directory;
        readonly string parent;

        // Batch moves have one outcome per selected source. Match whole components in
        // one pass over the tabs, even when thousands of items were selected.
        readonly Dictionary<string,string> batch;
        readonly string singleSource;
        readonly int shortest = Int32.MaxValue;
        internal bool Relocated { get; private set; }
        internal PathRename(string[] sources)
        {
            batch = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (string source in sources)
            {
                if (String.IsNullOrEmpty(source)) continue;
                string key = MainWindow.PathKey(source);
                if (key.Length <= 2) continue;
                shortest = Math.Min(shortest, key.Length);
                batch[key] = null;
                if (sources.Length == 1) singleSource = key;
            }
        }

        internal void Complete(string[] sources, string destination, MoveReceipt receipt)
        {
            string parentKey = MainWindow.PathKey(destination);
            for (int i = 0; i < sources.Length; i++)
            {
                string target = receipt.DestinationAt(i);
                if (String.IsNullOrEmpty(target) || String.IsNullOrEmpty(sources[i])) continue;
                string actual = MainWindow.PathKey(target);
                int separator = actual.LastIndexOf('\\');
                // Never adopt a child callback as the root of a merged folder.
                if (separator != parentKey.Length || !actual.StartsWith(parentKey, StringComparison.OrdinalIgnoreCase)) continue;
                batch[MainWindow.PathKey(sources[i])] = actual;
            }
        }

        // Undo can return a selection to several different original parents.
        internal void SetMove(string source, string target)
        {
            batch[MainWindow.PathKey(source)] = MainWindow.PathKey(target);
        }

        int Match(string path, out string target)
        {
            target = null;
            if (path == null || path.Length < shortest) return -1;
            if (singleSource != null)
            {
                if (path.Length > shortest && path[shortest] != '\\' && path[shortest] != '/') return -1;
                if (!path.Replace('/', '\\').StartsWith(singleSource, StringComparison.OrdinalIgnoreCase)) return -1;
                target = batch[singleSource];
                return shortest;
            }
            string key = MainWindow.PathKey(path);
            while (key.Length >= shortest)
            {
                if (batch.TryGetValue(key, out target)) return key.Length;
                int end = key.LastIndexOf('\\');
                if (end <= 2) break;
                key = key.Substring(0, end);
            }
            return -1;
        }
        internal bool IsMove { get { return batch != null; } }

        public PathRename(string before, string after, bool directory)
        {
            this.before = before;
            this.after = after;
            this.directory = directory;
            prefix = before + Path.DirectorySeparatorChar;
            parent = Path.GetDirectoryName(before).TrimEnd(Path.DirectorySeparatorChar);
        }

        public bool Includes(string path)
        {
            string target;
            if (IsMove) return Match(path, out target) >= 0;
            return path != null && (String.Equals(path, before, StringComparison.OrdinalIgnoreCase) ||
                (directory && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
        }

        public bool AffectsListing(string directoryPath)
        {
            return Includes(directoryPath) || !IsMove && String.Equals(directoryPath.TrimEnd(Path.DirectorySeparatorChar),
                                                            parent, StringComparison.OrdinalIgnoreCase);
        }

        public string Map(string path)
        {
            if (IsMove)
            {
                string target;
                int prefixLength = Match(path, out target);
                if (target == null) return path;
                Relocated = true;
                return target + path.Substring(prefixLength);
            }
            return Includes(path) ? after + path.Substring(before.Length) : path;
        }

        void UpdateHistory(List<FolderVisit> history)
        {
            foreach (var visit in history)
            {
                if (IsMove && !Includes(visit.Path)) continue;
                visit.Path = Map(visit.Path);
                visit.Anchor = Map(visit.Anchor);
                visit.FocusedPath = Map(visit.FocusedPath);
                visit.RangeOrigin = Map(visit.RangeOrigin);
                for (int i = 0; i < visit.Selected.Length; i++) visit.Selected[i] = Map(visit.Selected[i]);
            }
        }

        public void Update(FolderTab tab)
        {
            UpdateHistory(tab.Back);
            UpdateHistory(tab.Forward);
            // A move removes a row from its parent. Only relocate selections
            // inside a folder that itself changed path.
            if (IsMove && !Includes(tab.Path))
            {
                if (Includes(tab.PendingRenameReveal)) tab.PendingRenameReveal = null;
                return;
            }
            tab.PendingRenameReveal = Map(tab.PendingRenameReveal);
            tab.Path = Map(tab.Path);
            tab.Anchor = Map(tab.Anchor);
            tab.FocusedPath = Map(tab.FocusedPath);
            tab.RangeOrigin = Map(tab.RangeOrigin);
            tab.NextAfterRemoval = Map(tab.NextAfterRemoval);
            tab.PreviousAfterRemoval = Map(tab.PreviousAfterRemoval);
            for (int i = 0; i < tab.Selected.Length; i++) tab.Selected[i] = Map(tab.Selected[i]);
        }
    }
}
