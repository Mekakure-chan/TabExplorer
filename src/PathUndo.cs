using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace TabExplorer
{
    abstract class UndoBatch
    {
        internal readonly string[] Paths;
        internal readonly string Action;
        internal abstract int Count { get; }
        protected UndoBatch(string action, string[] paths) { Action = action; Paths = paths; }
    }

    // A successful operation without a safe inverse must not silently undo
    // an unrelated earlier operation. No file names or contents are retained.
    sealed class UndoBoundary : UndoBatch
    {
        internal UndoBoundary(string action) : base(action, new string[0]) { }
        internal override int Count { get { return 0; } }
    }

    sealed class PathUndo : UndoBatch
    {
        internal readonly string[] Current;
        internal readonly string[] Identity;
        internal readonly bool Rename, DirectoryRename;
        internal readonly Dictionary<int,string> OriginalIds;
        internal int Unavailable;
        internal bool CrossDrive;
        internal override int Count { get { return Identity.Count(id => id != null); } }

        internal PathUndo(string source, string target, string identity, bool directory)
            : base("名前の変更", new[]{source})
        {
            Current = new[]{target};
            Identity = new[]{identity};
            Rename = true;
            DirectoryRename = directory;
            if (identity == null) Unavailable++;
        }

        internal PathUndo(string[] sources, string destination, MoveReceipt receipt)
            : base("移動", (string[])sources.Clone())
        {
            OriginalIds = receipt.OriginalIds;
            Current = new string[sources.Length];
            Identity = new string[sources.Length];
            string parent = MainWindow.PathKey(destination);
            for (int i = 0; i < sources.Length; i++)
            {
                string target = receipt.DestinationAt(i);
                if (Actions.DifferentDrive(sources[i], destination))
                {
                    if (receipt.MergedAt(i) || !String.IsNullOrEmpty(target))
                    {
                        CrossDrive = true;
                        Unavailable++;
                    }
                    continue;
                }
                // A merged destination is owned by the user, even if the entire source disappeared.
                if (receipt.MergedAt(i)) { Unavailable++; continue; }
                if (String.IsNullOrEmpty(target)) continue;
                if (!String.Equals(MainWindow.PathKey(Path.GetDirectoryName(target) ?? ""), parent,
                                   StringComparison.OrdinalIgnoreCase)) { Unavailable++; continue; }
                Current[i] = target;
                Identity[i] = receipt.IdentityAt(i);
                if (Identity[i] == null) Unavailable++;
            }
            Unavailable = Math.Max(Unavailable, receipt.Completed - Count);
        }
    }

    static partial class Actions
    {
        [StructLayout(LayoutKind.Sequential)]
        struct FileInformation
        {
            internal uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
            internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, byte[] data, uint size);

        // Open the link itself and never follow a replacement junction.
        static SafeFileHandle OpenUndoItem(string path, uint access)
        {
            const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
            return CreateFile(path, access, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
                              FileMode.Open, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        }
        static string IdentityOf(SafeFileHandle handle)
        {
            FileInformation f;
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out f)) return null;
            return FileIdentity(f);
        }
        static string FileIdentity(FileInformation f)
        {
            if (f.IndexHigh == 0 && f.IndexLow == 0) return null;
            return String.Format("{0:X8}{1:X8}{2:X8}", f.Volume, f.IndexHigh, f.IndexLow);
        }
        internal static string ItemIdentity(string path)
        {
            if (String.IsNullOrEmpty(path)) return null;
            using (var handle = OpenUndoItem(path, 0)) return IdentityOf(handle);
        }

        // Capture only the entry being edited, off the UI thread. The listing's
        // creation time also guards the interval before the worker opens it.
        internal static string RenameIdentity(string path, long created, bool folder)
        {
            using (var h = OpenUndoItem(path, 0))
            {
                FileInformation f;
                if (h.IsInvalid || !GetFileInformationByHandle(h, out f) ||
                    ((long)f.CreationHigh << 32 | f.CreationLow) != created ||
                    ((f.Attributes & (uint)FileAttributes.Directory) != 0) != folder) return null;
                return FileIdentity(f);
            }
        }

        internal static string RenameChecked(string source, string target, string expected, bool folder)
        {
            const uint DeleteAccess = 0x10000;
            using (var h = OpenUndoItem(source, DeleteAccess))
            {
                if (h.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                FileInformation f;
                if (!GetFileInformationByHandle(h, out f))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                string identity = FileIdentity(f);
                if (identity == null || identity != expected ||
                    ((f.Attributes & (uint)FileAttributes.Directory) != 0) != folder)
                    throw new InvalidOperationException("変更元を確認できません。一覧を更新して選び直してください。");
                int error = RenameHandle(h, target);
                if (error != 0) throw new System.ComponentModel.Win32Exception(error);
                return identity;
            }
        }

        // Rename the verified handle, without ReplaceIfExists, so a concurrent
        // replacement of either name can never overwrite an existing file.
        static int RenameHandle(SafeFileHandle handle, string destination)
        {
            const int FileRenameInfo = 3;
            int lengthOffset = 2 * IntPtr.Size;
            byte[] name = System.Text.Encoding.Unicode.GetBytes(destination);
            byte[] data = new byte[lengthOffset + 4 + name.Length + 2];
            BitConverter.GetBytes(name.Length).CopyTo(data, lengthOffset);
            name.CopyTo(data, lengthOffset + 4);
            return SetFileInformationByHandle(handle, FileRenameInfo, data, (uint)data.Length)
                ? 0 : Marshal.GetLastWin32Error();
        }

        internal static Task UndoPaths(PathUndo batch, MoveReceipt result)
        {
            var done = new TaskCompletionSource<bool>();
            var thread = new Thread(delegate() {
                try
                {
                    for (int i = 0; i < batch.Paths.Length; ++i)
                    {
                        if (batch.Identity[i] == null || DifferentDrive(batch.Paths[i],batch.Current[i])) continue;
                        string current = batch.Current[i], original = batch.Paths[i];
                        const uint DeleteAccess = 0x10000;
                        using (var handle = OpenUndoItem(current, DeleteAccess))
                        {
                            if (handle.IsInvalid)
                            {
                                if (MissingFromExistingFolder(current)) batch.Identity[i] = null;
                                continue;
                            }
                            string id = IdentityOf(handle);
                            if (id == null) continue;
                            if (id != batch.Identity[i]) { batch.Identity[i] = null; continue; }
                            bool caseOnly = batch.Rename && String.Equals(current, original, StringComparison.OrdinalIgnoreCase);
                            if (!caseOnly && !MissingFromExistingFolder(original)) continue;
                            int error = RenameHandle(handle, original);
                            if (error == 0) result.Record(i, original);
                        }
                    }
                    done.SetResult(true);
                }
                catch (Exception ex) { done.TrySetException(ex); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return done.Task;
        }

        internal static void ReturnAcrossVolumes(PathUndo batch, MoveReceipt result, List<int> indexes)
        {
            var op = (IFileOperation)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09")));
            try
            {
                const uint RenameOnCollision = 0x8;
                op.SetOperationFlags(RenameOnCollision);
                foreach (int i in indexes)
                {
                    string current = batch.Current[i], original = batch.Paths[i];
                    if (DifferentDrive(current,original) || !MissingFromExistingFolder(original) || ItemIdentity(current) != batch.Identity[i]) continue;
                    string parent = Path.GetDirectoryName(original);
                    ValidateTransfer(new[]{current}, parent, true);
                    IntPtr source = IntPtr.Zero, target = IntPtr.Zero;
                    try
                    {
                        source = Item(current);
                        target = Item(parent);
                        op.MoveItem(source, target, Path.GetFileName(original), new MoveItemProgress(result, i));
                    }
                    finally
                    {
                        if (source != IntPtr.Zero) Marshal.Release(source);
                        if (target != IntPtr.Zero) Marshal.Release(target);
                    }
                }
                // As with a forward move, retain only confirmed per-item outcomes on cancellation.
                op.PerformOperations();
            }
            finally { Marshal.FinalReleaseComObject(op); }
        }
    }

    sealed partial class MainWindow
    {
        readonly List<UndoBatch> undoHistory = new List<UndoBatch>();
        UndoBatch LastUndo { get { return undoHistory.LastOrDefault(); } }

        void RememberUndo(UndoBatch batch)
        {
            if (batch is UndoBoundary && LastUndo is UndoBoundary)
                undoHistory.RemoveAt(undoHistory.Count - 1);
            undoHistory.Add(batch);
            while (undoHistory.Count > 1 &&
                   (undoHistory.Count > 20 || undoHistory.Sum(b => (long)b.Paths.Length) > 5000))
                undoHistory.RemoveAt(0);
        }

        async Task<string[]> ReversePaths(PathUndo batch)
        {
            var result = new MoveReceipt(batch.Paths.Length) { TrackUndo = true };
            var change = batch.Rename ? new PathRename(batch.Current[0], batch.Paths[0], batch.DirectoryRename)
                                      : new PathRename(batch.Current.Where((path,i) => batch.Identity[i] != null).ToArray());
            if (batch.Rename) pendingRename = change;
            else pendingMoves.Add(change);
            try
            {
                await PausePathReads(change);
                await Actions.UndoPaths(batch, result);
            }
            finally
            {
                if (batch.Rename) pendingRename = null;
                else pendingMoves.Remove(change);
                for (int i = 0; i < batch.Paths.Length; i++)
                {
                    string path = result.DestinationAt(i);
                    if (String.IsNullOrEmpty(path)) continue;
                    if (!batch.Rename) change.SetMove(batch.Current[i], path);
                    batch.Identity[i] = null;
                    MarkDriveChanged(batch.Current[i]);
                }
                if (!batch.Rename && batch.OriginalIds.Count > 0)
                    FollowReturnedIds(batch, result);
                if (!batch.Rename || result.Completed > 0) FollowPathChange(change);
                else ResumeUnchangedPaths(change);
                if (!batch.Rename) RememberMoves(result);
            }
            // Watcher notifications are debounced. Reconcile both parents before
            // announcing completion so a new selection uses the restored rows.
            if (!batch.Rename && result.Completed > 0 && !IsDisposed)
            {
                var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < batch.Paths.Length; i++)
                {
                    string restored = result.DestinationAt(i);
                    if (String.IsNullOrEmpty(restored)) continue;
                    parents.Add(PathKey(Path.GetDirectoryName(batch.Current[i])));
                    parents.Add(PathKey(Path.GetDirectoryName(restored)));
                }
                await Task.WhenAll(Panes.Where(p => p.Live && parents.Contains(PathKey(p.Tab.Path)))
                    .Select(p => p.ReloadAsync(true, true)));
            }
            return Enumerable.Range(0, batch.Paths.Length).Select(result.DestinationAt)
                .Where(path => !String.IsNullOrEmpty(path)).ToArray();
        }

        // Carry the ID change back through a chain of earlier renames. Never
        // adopt a file by path alone, or if the shell chose a different name.
        void FollowReturnedIds(PathUndo batch, MoveReceipt result)
        {
            var map = new Dictionary<string,string>();
            foreach (var source in batch.OriginalIds)
            {
                string returned = result.IdentityAt(source.Key);
                if (returned != null && String.Equals(result.DestinationAt(source.Key),
                    batch.Paths[source.Key], StringComparison.OrdinalIgnoreCase))
                    map[source.Value] = returned;
            }
            if (map.Count == 0) return;
            foreach (var older in undoHistory.OfType<PathUndo>())
            {
                if (older == batch) break;
                for (int i = 0; i < older.Identity.Length; i++)
                {
                    string id;
                    if (older.Identity[i] != null && map.TryGetValue(older.Identity[i], out id))
                        older.Identity[i] = id;
                }
            }
        }

        void ResumeUnchangedPaths(PathRename change)
        {
            foreach (var pane in Panes)
                if (pane.Live && change.AffectsListing(pane.Tab.Path)) pane.Reload(true);
            if (preview != null && !preview.IsDisposed) preview.ResumeAfterRename();
        }
    }
}
