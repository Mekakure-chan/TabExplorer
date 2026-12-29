using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace TabExplorer
{
    // A PIDL belongs to the exact item returned by PostDeleteItem. Never look up
    // deleted files by their name or the time of the deletion.
    sealed class RecycleBatch : UndoBatch
    {
        [DllImport("shell32.dll")]
        static extern int SHGetIDListFromObject(IntPtr item, out IntPtr id);
        [DllImport("shell32.dll")]
        static extern uint ILGetSize(IntPtr id);

        internal readonly byte[][] Ids;
        internal override int Count { get { return Ids.Count(id => id != null); } }

        internal RecycleBatch(string[] paths) : base("削除", paths)
        {
            Ids = new byte[paths.Length][];
        }

        internal void Capture(int index, IntPtr item)
        {
            IntPtr id = IntPtr.Zero;
            try
            {
                if (SHGetIDListFromObject(item, out id) < 0 || id == IntPtr.Zero) return;
                int size = checked((int)ILGetSize(id));
                if (size <= 2) return;
                var data = new byte[size];
                Marshal.Copy(id, data, 0, size);
                Ids[index] = data;
            }
            finally { Marshal.FreeCoTaskMem(id); }
        }
    }

    static partial class Actions
    {
        [DllImport("shell32.dll")]
        static extern int SHCreateItemFromIDList(byte[] id, ref Guid iid, out IntPtr item);

        [DllImport("shell32.dll")]
        static extern int SHGetNameFromIDList(byte[] id, uint format, out IntPtr name);

        // Drop a stale ID only if its backing file is definitely gone. An offline
        // drive or an access error should leave the operation available for retry.
        static bool RemovedFromBin(byte[] id)
        {
            const uint FileSystemPath = 0x80058000;
            IntPtr name = IntPtr.Zero;
            try
            {
                if (SHGetNameFromIDList(id, FileSystemPath, out name) < 0 || name == IntPtr.Zero) return false;
                return MissingFromExistingFolder(Marshal.PtrToStringUni(name));
            }
            finally { Marshal.FreeCoTaskMem(name); }
        }

        internal static bool MissingFromExistingFolder(string path)
        {
            try { File.GetAttributes(path); }
            catch (FileNotFoundException) { return Directory.Exists(Path.GetDirectoryName(path)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return false;
        }

        // All items in a deletion came from one file list and share the same parent.
        internal static Task<string[]> RestoreDeleted(RecycleBatch batch)
        {
            var result = new TaskCompletionSource<string[]>();
            var thread = new Thread(delegate() {
                try { result.SetResult(RestoreFromBin(batch)); }
                catch (Exception ex) { result.SetException(ex); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return result.Task;
        }

        static string[] RestoreFromBin(RecycleBatch batch)
        {
            var restored = new List<string>();
            var receipt = new MoveReceipt(batch.Paths.Length);
            var op = (IFileOperation)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09")));
            IntPtr target = IntPtr.Zero;
            try
            {
                var iid = typeof(IMovedShellItem).GUID;
                // Skip occupied paths below. If a name appears between the check
                // and the move, let the shell pick a free name instead of overwriting.
                const uint RenameOnCollision = 0x8;
                op.SetOperationFlags(RenameOnCollision);
                for (int i = 0; i < batch.Paths.Length; i++)
                {
                    string path = batch.Paths[i];
                    if (batch.Ids[i] == null) continue;
                    if (RemovedFromBin(batch.Ids[i])) { batch.Ids[i] = null; continue; }
                    if (!MissingFromExistingFolder(path)) continue;
                    if (target == IntPtr.Zero) target = Item(Path.GetDirectoryName(path));
                    IntPtr source = IntPtr.Zero;
                    try
                    {
                        if (SHCreateItemFromIDList(batch.Ids[i], ref iid, out source) < 0) continue;
                        op.MoveItem(source, target, Path.GetFileName(path), new MoveItemProgress(receipt, i));
                    }
                    finally { if (source != IntPtr.Zero) Marshal.Release(source); }
                }
                // A cancelled batch can still contain successful moves.
                // Only per-item shell receipts remove entries from the undo list.
                if (target != IntPtr.Zero) op.PerformOperations();
                for (int i = 0; i < batch.Paths.Length; i++)
                {
                    var actual = receipt.DestinationAt(i);
                    if (String.IsNullOrEmpty(actual)) continue;
                    batch.Ids[i] = null;
                    restored.Add(actual);
                }
                return restored.ToArray();
            }
            finally
            {
                if (target != IntPtr.Zero) Marshal.Release(target);
                Marshal.FinalReleaseComObject(op);
            }
        }
    }

    sealed partial class MainWindow
    {
        bool recycling, restoring, undoRequested;
        PathRename requestedMove;
        // Copies initiated after Ctrl+Z must not make the pending move look
        // concurrent, or be discarded while its two listings are refreshed.
        TaskCompletionSource<bool> moveUndo;
        void BeginMoveUndo()
        {
            if (moveUndo == null)
                moveUndo = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        void EndMoveUndo()
        {
            var pending = moveUndo;
            moveUndo = null;
            if (pending != null) pending.TrySetResult(true);
        }

        async Task RecycleItems(Entry[] items, Entry singleFile)
        {
            var batch = new RecycleBatch(items.Select(item => item.Path).ToArray());
            recycling = true;
            try { await TransferAsync(batch.Paths, null, false, true, singleFile: singleFile, deleted: batch); }
            finally { recycling = false; }
            bool undo = undoRequested;
            undoRequested = false;
            if (batch.Count == 0) return;
            RememberUndo(batch);
            string moved = batch.Count == items.Length ? batch.Count.ToString() : batch.Count + " / " + items.Length;
            SetResult(moved + " 件をごみ箱へ移動　Ctrl+Z で元に戻す", moved + " 件　Ctrl+Z で戻す");
            if (undo) UndoLast();
        }

        async void UndoLast()
        {
            if (closing || restoring || MovingTab != null || dropPane != null) return;
            if (recycling) { undoRequested = true; return; }
            if (IsTransferring)
            {
                // A shortcut during one active move belongs only to that move.
                // A cancellation must never undo the preceding action.
                if (operations == 1 && pendingMoves.Count == 1)
                {
                    requestedMove = pendingMoves[0];
                    if (transfers.RequestLocalUndo())
                    {
                        BeginMoveUndo();
                        OperationMessage = "取り消し受付済み　移動処理の完了後に元の場所に戻します";
                    }
                }
                return;
            }
            if (undoHistory.Count == 0) { TabHint("元に戻せる操作はありません"); return; }
            var batch = LastUndo;
            if (batch is UndoBoundary)
            {
                undoHistory.Remove(batch);
                string next = LastUndo != null && LastUndo.Count > 0 ?
                    "　次の Ctrl+Z は「" + LastUndo.Action + "」を元に戻します" : "";
                TabHint(batch.Action + "は取り消せません" + next);
                return;
            }
            var paths = batch as PathUndo;
            if (paths != null && paths.Count == 0)
            {
                undoHistory.Remove(batch);
                TabHint(paths.CrossDrive ? "ドライブ間の移動は取り消せません" : "結合したフォルダーや識別できない項目は元に戻せません");
                return;
            }
            if (paths != null && !paths.Rename) BeginMoveUndo();
            restoring = true;
            operations++;
            OperationMessage = batch.Action + "を元に戻しています…";
            try
            {
                int requested = batch.Count;
                var pane = Active;
                var tab = pane.Tab;
                var restored = paths == null ? await Actions.RestoreDeleted((RecycleBatch)batch) :
                                               await ReversePaths(paths);
                if (batch.Count == 0) undoHistory.Remove(batch);
                if (restored.Length > 0)
                {
                    CapacityAfterTransfer(restored, null, false, true);
                    if (paths == null && Active == pane && pane.Tab == tab && !address.Focused && !filter.Focused &&
                        String.Equals(FolderAddress.TrimEndSeparators(tab.Path), Path.GetDirectoryName(restored[0]),
                                      StringComparison.OrdinalIgnoreCase) && !pane.Selection().Except(restored, StringComparer.OrdinalIgnoreCase).Any())
                    {
                        var matches = SearchTerms.NameFilter(tab.Filter ?? "");
                        var visible = restored.Where(path => matches(Path.GetFileName(path))).ToArray();
                        if (visible.Length != 0)
                        {
                            tab.Selected = visible;
                            tab.FocusedPath = tab.Anchor = visible[0];
                            tab.AnchorY = 0;
                            pane.Reload(false);
                        }
                    }
                }
                int stale = requested - restored.Length - batch.Count;
                string message = restored.Length == 0 ? "" : batch.Action + "を元に戻しました（" + restored.Length + " 件）";
                if (stale > 0) message += (paths == null ? "　ごみ箱にない項目 " : "　消失・入れ替わりで対象外 ") + stale + " 件";
                if (paths != null && paths.Unavailable > 0) message += "　結合など対象外 " + paths.Unavailable + " 件";
                if (batch.Count > 0) message += "　未復元 " + batch.Count + " 件。元の場所・同名の項目・使用中のファイルを確認して Ctrl+Z で再試行";
                string detail = message.Trim();
                if (batch.Count == 0 && restored.Length > 0)
                    detail += "　" + (restored.Length == 1 ? restored[0] : Path.GetDirectoryName(restored[0]));
                SetResult(detail, message.Trim());
            }
            catch (Exception ex)
            {
                if (batch.Count == 0) undoHistory.Remove(batch);
                OperationMessage = "復元できませんでした　" + ex.Message;
            }
            finally { operations--; restoring = false; EndMoveUndo(); }
        }
    }
}
