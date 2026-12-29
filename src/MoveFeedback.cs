using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TabExplorer
{
    sealed partial class MainWindow
    {
        // Only track this window's own file drop. Don't open another app's clipboard
        // or request delayed data when painting a row or opening a menu.
        uint cutSequence;
        HashSet<string> cutPaths;
        internal bool IsCut(string path) { return cutPaths != null && cutPaths.Contains(path); }

        void PublishFiles(string[] paths, bool cut)
        {
            if (paths.Length == 0) return;
            Actions.ToClipboard(paths, cut);
            cutSequence = Actions.GetClipboardSequenceNumber();
            cutPaths = cut ? new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase) : null;
            foreach (var pane in Panes) if (pane.Live) pane.List.Invalidate();
            if (!IsTransferring && !retrySequence.HasValue && compactResult != null) OperationMessage = "";
            else RefreshSummary();
        }

        void ClipboardChanged()
        {
            if (cutPaths == null && !retrySequence.HasValue && !pasteHintSequence.HasValue) return;
            uint current = Actions.GetClipboardSequenceNumber();
            bool retireRetry = retrySequence.HasValue && retrySequence.Value != current;
            if (retireRetry) retrySequence = null;
            if (cutPaths != null && cutSequence != current)
            {
                cutPaths = null;
                foreach (var pane in Panes) if (pane.Live) pane.List.Invalidate();
            }
            // A rejected destination describes this clipboard snapshot only.
            bool retireHint = pasteHintSequence.HasValue && pasteHintSequence.Value != current;
            if ((retireRetry || retireHint) && !IsTransferring) OperationMessage = "";
            else RefreshSummary();
        }

        string PasteLabel(string fallback)
        {
            return cutPaths != null && cutSequence == Actions.GetClipboardSequenceNumber()
                ? cutPaths.Count.ToString("N0") + "件をここに移動" : fallback;
        }

        // Reuse the same suffix rule as tab search, including aliases and
        // folders whose immediate parents also happen to have the same name.
        internal static string ContextTitle(FolderTab tab, IEnumerable<FolderTab> candidates)
        {
            var others = candidates.Where(t => t.Title.Equals(tab.Title, StringComparison.OrdinalIgnoreCase)
                && !SamePlace(t.Path, tab.Path)).Distinct().ToList();
            if (others.Count == 0) return tab.Title;
            others.Add(tab);
            return TabSearch.LocationLabelsForTabs(others)[tab] + " › " + tab.Title;
        }

        internal void UpdatePaneTitles()
        {
            if (!ready || closing || placing) return;
            var tabs = Panes.Where(p => p.Visible).Select(p => p.Tab).ToArray();
            foreach (var p in Panes)
                if (p.Visible) p.UpdateContextTitle(ContextTitle(p.Tab, tabs));
        }

        string ResultDestination(string dest, string[] sources)
        {
            var target = new FolderTab(dest);
            var peers = Panes.Where(p => p.Live).Select(p => new FolderTab(p.Tab.Path)).ToList();
            string parent = Path.GetDirectoryName(FolderAddress.TrimEndSeparators(sources[0]));
            if (!String.IsNullOrEmpty(parent)) peers.Add(new FolderTab(parent));
            return ContextTitle(target, peers);
        }

        FolderVisit recentMove;
        internal static FolderVisit MovedVisit(MoveReceipt receipt, int count, string dest)
        {
            if (receipt == null || receipt.Completed == 0 || receipt.Completed > MoveReceipt.Limit) return null;
            var paths = new List<string>();
            for (int i = 0; i < count; i++)
            {
                string path = receipt.DestinationAt(i);
                if (String.IsNullOrEmpty(path) || receipt.MergedAt(i)) continue;
                string parent = Path.GetDirectoryName(FolderAddress.TrimEndSeparators(path));
                if (parent != null && SamePlace(parent, dest)) paths.Add(path);
            }
            if (paths.Count == 0) return null;
            return new FolderVisit(dest) { Selected = paths.ToArray(), Anchor = paths[0], FocusedPath = paths[0] };
        }

        void RevealRecentMove()
        {
            var visit = recentMove;
            if (visit == null) { ShowMoveHistory(this); return; }
            if (WorkspaceBusy()) return;
            FlushFilter();
            var target = Panes.Where(p => p.Live && SamePlace(visit.Path, p.Tab.Path)
                && String.IsNullOrEmpty(p.Tab.Filter)).OrderByDescending(p => p == Active).FirstOrDefault();
            OperationMessage = "";
            if (target == null) Active.AddTab(visit.Path, true, visit);
            else
            {
                target.FocusFiles();
                visit.Restore(target.Tab);
                target.Reload(false);
            }
        }
    }
}
