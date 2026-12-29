using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace TabExplorer
{
    static partial class Actions
    {
        internal static async Task CheckLocalBatch(string root, Action<bool,string> verify)
        {
            string src = Directory.CreateDirectory(Path.Combine(root, "batch-src")).FullName;
            string dst = Directory.CreateDirectory(Path.Combine(root, "batch-dst")).FullName;
            var folders = Enumerable.Range(0, 16).Select(i =>
                Directory.CreateDirectory(Path.Combine(src, "写真" + i)).FullName).ToArray();
            string file = Path.Combine(src, "動画.bin");
            string nested = Path.Combine(folders[0], "内容.bin");
            File.WriteAllText(file, "independent");
            File.WriteAllText(nested, "nested");
            var marker = System.Text.Encoding.UTF8.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
            SetTestStream(file, ZoneSuffix, marker);
            SetTestStream(nested, ZoneSuffix, marker);
            var paths = folders.Concat(new[] { file }).ToArray();
            var ids = paths.Select(ItemIdentity).ToArray();
            var outputs = paths.Select(p => Path.Combine(dst, Path.GetFileName(p))).ToArray();
            verify(ids.All(id => id != null) && ValidateTransfer(paths, dst, true), "batch has local identities");
            var job = new TransferJob(null, 0, paths[0], true);
            var receipt = new MoveReceipt(paths.Length) { TrackUndo = true };
            verify(await Transfer(paths, dst, true, false, receipt, job: job) && job.Finalizing &&
                receipt.Completed == paths.Length && outputs.Select(ItemIdentity).SequenceEqual(ids),
                "local batch preserves every folder and file identity");
            string movedChild = Path.Combine(outputs[0], "内容.bin");
            using (var first = OpenZone(movedChild, ItemIdentity(movedChild), false, false))
            using (var last = OpenZone(outputs[16], ids[16], false, false))
                verify(ReadZone(first, marker.Length).SequenceEqual(marker) &&
                    ReadZone(last, marker.Length).SequenceEqual(marker), "nested and sibling download markers preserved");
            var undo = new MoveReceipt(paths.Length);
            await UndoPaths(new PathUndo(paths, dst, receipt), undo);
            verify(undo.Completed == paths.Length && paths.Select(ItemIdentity).SequenceEqual(ids) &&
                File.ReadAllText(nested) == "nested" && File.ReadAllText(file) == "independent",
                "local batch undo restores original objects");
            using (var stream = OpenZone(nested, ItemIdentity(nested), false, false))
                verify(ReadZone(stream, marker.Length).SequenceEqual(marker), "undo preserves download marker");

            // Exercise refusal without displaying a shell prompt on the test desktop.
            job = new TransferJob(null, 0, paths[0], true);
            job.BeginLocalMove(paths.Length);
            var untouched = new MoveReceipt(paths.Length) { TrackUndo = true };
            Func<bool> fallback = () => !MoveLocalBatch(paths, dst, untouched, job).HasValue &&
                untouched.Completed == 0 && paths.All(p => File.Exists(p) || Directory.Exists(p));
            using (var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
                verify(fallback(), "locked source leaves the entire batch for Windows");
            File.SetAttributes(file, FileAttributes.Hidden);
            verify(fallback(), "special attribute defers without moving earlier entries");
            File.SetAttributes(file, FileAttributes.Archive);
            File.WriteAllText(outputs[16], "keep");
            verify(fallback() && File.ReadAllText(outputs[16]) == "keep", "pre-existing file defers without overwrite");
            Directory.CreateDirectory(outputs[3]);
            verify(!ValidateTransfer(paths, dst, true), "merging folders use Windows");

            // Interleave a real destination conflict between planning and commit.
            var partial = new MoveReceipt(paths.Length) { TrackUndo = true };
            verify(!CommitLocalBatch(paths, outputs, ids, partial, job) && partial.WasInterrupted &&
                partial.Completed == 3 && partial.Remaining(paths).SequenceEqual(paths.Skip(3)) &&
                paths.Skip(3).Select(ItemIdentity).SequenceEqual(ids.Skip(3)) &&
                Directory.Exists(outputs[3]) && File.ReadAllText(outputs[16]) == "keep",
                "late conflict stops exactly at the first occupied name");
            var back = new MoveReceipt(paths.Length);
            await UndoPaths(new PathUndo(paths, dst, partial), back);
            verify(back.Completed == 3 && paths.Select(ItemIdentity).SequenceEqual(ids) &&
                Directory.Exists(outputs[3]), "undo after collision never touches the competing folder");
            var single = new MoveReceipt(1) { TrackUndo = true };
            verify(!CommitLocalBatch(new[] { file }, new[] { outputs[16] }, new[] { ids[16] }, single, job) &&
                single.Completed == 0 && File.ReadAllText(outputs[16]) == "keep" &&
                File.ReadAllText(file) == "independent", "late file collision cannot replace data");
            Directory.Move(paths[0], Path.Combine(src, "saved"));
            Directory.CreateDirectory(paths[0]);
            verify(!CommitLocalBatch(paths, outputs, ids, single, job) && single.Completed == 0 &&
                !Directory.Exists(outputs[0]) && Directory.Exists(paths[0]) &&
                File.ReadAllText(Path.Combine(src, "saved", "内容.bin")) == "nested",
                "source replacement after planning is never adopted");
        }
    }
}
