using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Diagnostics;
using System.IO.Compression;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace TabExplorer
{
    // Only the stable release of this repository. No credentials, URL from
    // release notes, background polling, or application data in the request.
    [DataContract]
    sealed class ReleaseUpdate
    {
        const string Project = "Mekakure-chan/TabExplorer";
        internal const string Page = "https://github.com/" + Project + "/releases/latest";
        const string Api = "https://api.github.com/repos/" + Project + "/releases/latest";
        [DataMember(IsRequired=true)] string tag_name { get; set; }
        [DataMember(IsRequired=true)] bool draft { get; set; }
        [DataMember(IsRequired=true)] bool prerelease { get; set; }
        [DataMember] Asset[] assets { get; set; }
        [DataContract]
        sealed class Asset
        {
            [DataMember] internal string name { get; set; }
            [DataMember] internal string digest { get; set; }
            [DataMember] internal string browser_download_url { get; set; }
            [DataMember] internal long size { get; set; }
            [DataMember] internal string state { get; set; }
        }
        Asset package;
        internal string Number { get { return tag_name.Substring(1); } }
        internal long Size { get { return package.size; } }
        internal string PageForVersion { get { return "https://github.com/" + Project + "/releases/tag/" + tag_name; } }

        internal static ReleaseUpdate Parse(Stream stream, string installed)
        {
            var r = (ReleaseUpdate)new DataContractJsonSerializer(typeof(ReleaseUpdate)).ReadObject(stream);
            Version version;
            if (r == null || r.draft || r.prerelease || String.IsNullOrEmpty(r.tag_name) ||
                !System.Text.RegularExpressions.Regex.IsMatch(r.tag_name, @"\Av[0-9]{1,4}\.[0-9]{1,4}(\.[0-9]{1,4})?\z") ||
                !Version.TryParse(r.Number, out version)) throw new InvalidDataException();
            if (version <= new Version(installed)) return null;
            string file = "TabExplorer-" + r.Number + "-win-x64.zip";
            var candidates = (r.assets ?? new Asset[0]).Where(a => a != null && a.name == file).ToArray();
            if (candidates.Length != 1) throw new InvalidDataException();
            var a1 = r.package = candidates[0];
            if (a1.state != "uploaded" || a1.size < 1 || a1.size > 256L * 1024 * 1024 ||
                a1.browser_download_url != "https://github.com/" + Project + "/releases/download/" + r.tag_name + "/" + file ||
                a1.digest == null || !System.Text.RegularExpressions.Regex.IsMatch(a1.digest, @"\Asha256:[0-9a-f]{64}\z"))
                throw new InvalidDataException();
            return r;
        }

        static void Fetch(string url, Stream output, long length, CancellationToken token, IProgress<int> progress)
        {
            var uri = new Uri(url);
            for (int redirects = 0; redirects < 4; redirects++)
            {
                token.ThrowIfCancellationRequested();
                if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                    (uri.Host != "api.github.com" && uri.Host != "github.com" && uri.Host != "release-assets.githubusercontent.com"))
                    throw new InvalidDataException();
                var req = (HttpWebRequest)WebRequest.Create(uri);
                req.UserAgent = "TabExplorer-Update";
                req.AllowAutoRedirect = false;
                req.Timeout = req.ReadWriteTimeout = 20000;
                req.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
                using (token.Register(req.Abort))
                using (var response = (HttpWebResponse)req.GetResponse())
                {
                    int code = (int)response.StatusCode;
                    if (code == 302 || code == 301 || code == 307 || code == 308)
                    {
                        uri = new Uri(uri, response.Headers["Location"]);
                        continue;
                    }
                    if (code != 200) throw new InvalidDataException();
                    long limit = length == 0 ? 1024 * 1024 : length;
                    using (var input = response.GetResponseStream())
                    {
                        byte[] buf = new byte[65536];
                        int n, previous = -1;
                        while ((n = input.Read(buf, 0, buf.Length)) != 0)
                        {
                            token.ThrowIfCancellationRequested();
                            if (output.Length + n > limit) throw new InvalidDataException();
                            output.Write(buf, 0, n);
                            int pct = (int)(output.Length * 100 / limit);
                            if (progress != null && previous != pct) progress.Report(previous = pct);
                        }
                    }
                    if (length > 0 && output.Length != length) throw new InvalidDataException();
                    output.Position = 0;
                    return;
                }
            }
            throw new InvalidDataException();
        }

        internal static ReleaseUpdate Check(string installed, CancellationToken token)
        {
            using (var data = new MemoryStream())
            {
                Fetch(Api, data, 0, token, null);
                return Parse(data, installed);
            }
        }
        internal static string Hash(Stream file)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
        }
        internal void Verify(Stream file)
        {
            file.Position = 0;
            if (file.Length != Size || Hash(file) != package.digest.Substring(7)) throw new InvalidDataException();
            file.Position = 0;
        }
        internal UpdatePackage Download(CancellationToken token, IProgress<int> progress)
        {
            string temp = Path.Combine(Path.GetTempPath(), "TabExplorer-" + Guid.NewGuid().ToString("N") + ".zip");
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                65536, FileOptions.DeleteOnClose))
            {
                Fetch(package.browser_download_url, file, Size, token, progress);
                Verify(file);
                token.ThrowIfCancellationRequested();
                return UpdatePackage.Prepare(file, System.Windows.Forms.Application.ExecutablePath, Number, token);
            }
        }
    }

    sealed class UpdatePackage : IDisposable
    {
        // Extract only known package files. Never enumerate, copy or delete
        // arbitrary contents of the installation directory or user profile.
        internal static IEnumerable<string> Names()
        {
            foreach (var name in new[] { "TabExplorer.exe.config", "TabWebP.dll", "libwebp-LICENSE.txt", "使い方.md",
                "Sumi/LICENSE.txt", "Sumi/NOTICE.txt", "Sumi/third-party.txt", "Sumi/WebView2Loader.dll",
                "Sumi/Microsoft.Web.WebView2.Core.dll", "Sumi/SumiWorker.exe", "Sumi/web/index.html", "Sumi/web/run.js" })
                yield return name;
            foreach (string model in new[] { "medium", "thick" })
                foreach (int scale in new[] { 2, 3, 4 })
                {
                    string dir = "Sumi/web/models/esrgan-" + model + "-1.0.0/x" + scale + "/";
                    yield return dir + "model.json";
                    int shards = model == "medium" ? 1 : 7;
                    for (int i = 1; i <= shards; i++) yield return dir + "group1-shard" + i + "of" + shards + ".bin";
                }
            yield return "TabExplorer.exe"; // commit the launcher last
        }
        sealed class Change
        {
            internal string Target, Next, Old, Before, After;
        }
        readonly List<Change> changes = new List<Change>();
        readonly string stage;
        string extracting;
        internal readonly string Backup;

        UpdatePackage(string root)
        {
            string id = Guid.NewGuid().ToString("N");
            stage = Path.Combine(root, ".update-" + id);
            Backup = Path.Combine(root, "TabExplorer-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + id.Substring(0, 6));
            if (Directory.Exists(stage) || Directory.Exists(Backup)) throw new IOException();
            Directory.CreateDirectory(stage);
        }

        static string FileHash(string path)
        {
            using (var file = File.OpenRead(path)) return ReleaseUpdate.Hash(file);
        }
        static void CheckTarget(string path, string root)
        {
            for (string p = path; p != null; p = Path.GetDirectoryName(p))
            {
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) throw new IOException("リンク先には更新できません。");
                if (p == root) return;
            }
            throw new IOException();
        }

        internal static UpdatePackage Prepare(Stream file, string executable, string version, CancellationToken token)
        {
            if (!String.Equals(Path.GetFileName(executable), "TabExplorer.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            string root = Path.GetDirectoryName(executable);
            CheckTarget(executable, root);
            var plan = new UpdatePackage(root);
            try
            {
                using (var zip = new ZipArchive(file, ZipArchiveMode.Read, true))
                {
                    var names = Names().ToArray();
                    if (zip.Entries.Count != names.Length || zip.Entries.Any(e => !names.Contains(e.FullName)) ||
                        zip.Entries.Select(e => e.FullName).Distinct().Count() != names.Length)
                        throw new InvalidDataException();
                    long total = 0;
                    foreach (string name in names)
                    {
                        token.ThrowIfCancellationRequested();
                        var entry = zip.GetEntry(name);
                        if (entry.Length < 1 || entry.Length > 128 * 1024 * 1024 ||
                            (total += entry.Length) > 384 * 1024 * 1024) throw new InvalidDataException();
                        string target = Path.Combine(root, name.Replace('/', '\\'));
                        CheckTarget(target, root);
                        string before = FileHash(target);
                        // Compare in place. Unchanged model files account for most
                        // of the download and need no staging writes or backups.
                        if (name != "TabExplorer.exe" && new FileInfo(target).Length == entry.Length)
                        {
                            using (var existing = entry.Open())
                                if (ReleaseUpdate.Hash(existing) == before) continue;
                        }
                        string next = Path.Combine(plan.stage, plan.changes.Count + ".tmp");
                        using (var output = new FileStream(next, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            plan.extracting = next;
                            using (var input = entry.Open())
                            {
                                byte[] buffer = new byte[65536];
                                int n;
                                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    token.ThrowIfCancellationRequested();
                                    if (output.Length + n > entry.Length) throw new InvalidDataException();
                                    output.Write(buffer, 0, n);
                                }
                                if (output.Length != entry.Length) throw new InvalidDataException();
                            }
                            output.Flush(true);
                        }
                        string after = FileHash(next);
                        if (name == "TabExplorer.exe" && FileVersionInfo.GetVersionInfo(next).ProductVersion != version)
                            throw new InvalidDataException();
                        if (before == after) File.Delete(next);
                        else plan.changes.Add(new Change { Target = target, Before = before, Next = next, After = after,
                            Old = Path.Combine(plan.Backup, name.Replace('/', '\\')) });
                        plan.extracting = null;
                    }
                }
                if (plan.changes.Count == 0 || !String.Equals(plan.changes.Last().Target, executable, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                return plan;
            }
            catch { plan.Dispose(); throw; }
        }

        const string JournalName = ".tabexplorer-pending";
        // Keep the journal open without read sharing for the whole commit.
        // The executable is always last, so its hash is the commit decision.
        FileStream BeginCommit()
        {
            string root = Path.GetDirectoryName(stage);
            string tmp = Path.Combine(stage, "pending.tmp");
            var data = new MemoryStream();
            using (var w = new BinaryWriter(data))
            {
                w.Write(root);
                w.Write(Path.GetFileName(stage));
                w.Write(Path.GetFileName(Backup));
                w.Write(changes.Count);
                foreach (var c in changes)
                {
                    w.Write(c.Target.Substring(root.TrimEnd('\\').Length + 1));
                    w.Write(c.Before);
                    w.Write(c.After);
                }
            }
            byte[] bytes = ProtectedData.Protect(data.ToArray(), null, DataProtectionScope.CurrentUser);
            var handle = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.Delete);
            try
            {
                handle.Write(bytes, 0, bytes.Length);
                handle.Flush(true);
                File.Move(tmp, Path.Combine(root, JournalName));
                return handle;
            }
            catch { handle.Dispose(); File.Delete(tmp); throw; }
        }

        internal static void Recover(string executable)
        {
            string root = Path.GetDirectoryName(executable);
            string journal = Path.Combine(root, JournalName);
            if (!File.Exists(journal)) return;
            CheckTarget(journal, root);
            using (var handle = new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.Delete))
            {
                if (handle.Length > 65536) throw new InvalidDataException();
                var bytes = new BinaryReader(handle).ReadBytes((int)handle.Length);
                var list = new List<Change>();
                string dir, backup;
                using (var r = new BinaryReader(new MemoryStream(
                    ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser))))
                {
                    if (!String.Equals(root, r.ReadString(), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException();
                    string a = r.ReadString(), b = r.ReadString();
                    if (!System.Text.RegularExpressions.Regex.IsMatch(a, @"\A\.update-[a-f0-9]{32}\z") ||
                        !System.Text.RegularExpressions.Regex.IsMatch(b, @"\ATabExplorer-backup-[0-9]{8}-[0-9]{6}-[a-f0-9]{6}\z"))
                        throw new InvalidDataException();
                    dir = Path.Combine(root, a);
                    backup = Path.Combine(root, b);
                    var names = new HashSet<string>(Names().Select(n => n.Replace('/', '\\')));
                    int count = r.ReadInt32();
                    if (count < 1 || count > names.Count) throw new InvalidDataException();
                    for (int i = 0; i < count; i++)
                    {
                        string name = r.ReadString();
                        if (!names.Remove(name)) throw new InvalidDataException();
                        list.Add(new Change { Target = Path.Combine(root, name), Old = Path.Combine(backup, name),
                            Next = Path.Combine(dir, i + ".tmp"), Before = r.ReadString(), After = r.ReadString() });
                    }
                }
                var launcher = list.Last();
                if (!String.Equals(launcher.Target, executable, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                CheckTarget(executable, root);
                bool committed = FileHash(executable) == launcher.After;
                var rollback = new Stack<Change>();
                foreach (var c in list)
                {
                    CheckTarget(c.Target, root);
                    string hash = FileHash(c.Target);
                    if (hash == (committed ? c.After : c.Before)) continue;
                    if (committed || hash != c.After) throw new InvalidDataException();
                    CheckTarget(c.Old, root);
                    if (FileHash(c.Old) != c.Before) throw new InvalidDataException();
                    rollback.Push(c);
                }
                foreach (var c in rollback)
                {
                    if (FileHash(c.Target) != c.After || FileHash(c.Old) != c.Before) throw new IOException();
                    File.Replace(c.Old, c.Target, null);
                }
                foreach (var c in list)
                {
                    if (!File.Exists(c.Next)) continue;
                    CheckTarget(c.Next, root);
                    if (FileHash(c.Next) == c.After) File.Delete(c.Next);
                }
                if (Directory.Exists(dir))
                {
                    CheckTarget(dir, root);
                    if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
                }
                File.Delete(journal);
            }
        }


        internal void Apply()
        {
            using (BeginCommit())
            {
                ApplyChanges();
                ClearJournal();
            }
        }
        void ClearJournal()
        {
            try { File.Delete(Path.Combine(Path.GetDirectoryName(stage), JournalName)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        void ApplyChanges()
        {
            var replaced = new Stack<Change>();
            try
            {
                foreach (var c in changes)
                {
                    CheckTarget(c.Target, Path.GetDirectoryName(stage));
                    CheckTarget(c.Next, stage);
                    if (FileHash(c.Next) != c.After || FileHash(c.Target) != c.Before) throw new IOException();
                    Directory.CreateDirectory(Path.GetDirectoryName(c.Old));
                    CheckTarget(Path.GetDirectoryName(c.Old), Backup);
                    if (File.Exists(c.Old)) throw new IOException();
                    File.Replace(c.Next, c.Target, c.Old);
                    replaced.Push(c);
                }
            }
            catch
            {
                bool complete = true;
                foreach (var c in replaced)
                {
                    try
                    {
                        if (FileHash(c.Target) != c.After || FileHash(c.Old) != c.Before) { complete = false; continue; }
                        File.Replace(c.Old, c.Target, null);
                    }
                    catch { complete = false; }
                }
                if (complete) ClearJournal();
                if (!complete) throw new IOException("更新前のファイルを確認してください。\n" + Backup);
                throw new IOException("更新できませんでした。フォルダーが書き込み可能か、ファイルが使用中でないか確認してください。");
            }
        }
        public void Dispose()
        {
            if (extracting != null) try { File.Delete(extracting); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            foreach (var c in changes) try { File.Delete(c.Next); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { Directory.Delete(stage); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
