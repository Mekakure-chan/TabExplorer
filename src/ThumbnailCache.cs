using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Media.Imaging;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace TabExplorer
{
    public sealed class CacheSettings
    {
        public bool Disk = true;
        public int MemoryMB = 128, DiskMB = 2048;
        public string Location = "";
        public string[] Excluded = new string[0];
        internal static string[] MapExclusions(string[] paths, PathRename change)
        {
            return paths.Select(change.Map).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        internal void FollowPaths(PathRename change)
        {
            // Readers take an immutable snapshot without waiting for the database.
            var paths = Excluded;
            if (paths.Length != 0 && paths.Any(change.Includes))
                Volatile.Write(ref Excluded, MapExclusions(paths, change));
        }
        internal void Normalize()
        {
            MemoryMB = Math.Max(16, Math.Min(512, MemoryMB));
            DiskMB = Math.Max(256, Math.Min(32768, DiskMB));
            Location = (Location ?? "").Trim();
            var paths = Volatile.Read(ref Excluded);
            var clean = (paths ?? new string[0]).Where(x => !String.IsNullOrWhiteSpace(x)).ToArray();
            Interlocked.CompareExchange(ref Excluded, clean, paths);
        }
    }

    // Shared by all panes and the selection strip. Only worker threads take gate.
    // The renderer owns the returned bitmap. Cache entries are immutable compressed pixels
    // or a short list of file names, never UI objects, file handles or full-size previews.
    sealed class ThumbnailCache : IDisposable
    {
        sealed class Record
        {
            public string Parent;
            public long Stamp, Bytes, Born;
            public byte[] Data;
            public bool Unsaved;
            public LinkedListNode<string> Node;
        }
        readonly object gate = new object();
        readonly string profile;
        readonly Dictionary<string, Record> memory = new Dictionary<string, Record>();
        readonly LinkedList<string> lru = new LinkedList<string>();
        readonly Dictionary<string, Record> pending = new Dictionary<string, Record>();
        sealed class EncodingJob
        {
            public string Key, Parent;
            public long Stamp, Bytes;
            public Task<byte[]> Work;
        }
        readonly Queue<EncodingJob> encodes = new Queue<EncodingJob>();
        readonly HashSet<string> touched = new HashSet<string>();
        readonly ConcurrentQueue<Tuple<string,string,string[]>> changes = new ConcurrentQueue<Tuple<string,string,string[]>>();
        int drainScheduled;
        readonly Timer timer;
        CacheSettings settings;
        ThumbnailStore db;
        string file, problem = "";
        bool stopped, failed, timed, more, lowSpace;
        DateTime spaceCheck, retryAfter;
        int retrySeconds;
        long generation;
        readonly HashSet<string> reading = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // A damaged leading picture should not be decoded once for every pane.
        sealed class FailedCover
        {
            public string Parent;
            public long Stamp, Bytes;
            public DateTime RetryAt;
        }
        readonly Dictionary<string, FailedCover> unreadable = new Dictionary<string, FailedCover>();
        long used;
        internal long Originals, Scans, MemoryHits, DiskHits, Writes, Checks;
        internal string DatabasePath { get { return file; } }

        public ThumbnailCache(string folder, CacheSettings options)
        {
            profile = Path.GetFullPath(folder);
            timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
            SetOptions(options);
        }

        static string Digest(string s)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "");
        }
        static string Key(string volume, string path)
        {
            return Digest(volume + "|" + path.TrimEnd('\\').ToUpperInvariant());
        }
        internal static bool Within(string path, string folder)
        {
            string root = folder.TrimEnd('\\') + "\\";
            return (path.TrimEnd('\\') + "\\").StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
        static extern bool GetVolumeInformation(string root, StringBuilder name, int capacity,
            out uint serial, out uint component, out uint flags, StringBuilder fs, int fsSize);

        // Once per listing, not once per file. Never cache a remote volume or guess its identity.
        internal static string Volume(string path)
        {
            try
            {
                string root = Path.GetPathRoot(path);
                uint serial, component, flags;
                if (root.Length != 3 || new DriveInfo(root).DriveType != DriveType.Fixed ||
                    !GetVolumeInformation(root, null, 0, out serial, out component, out flags, null, 0)) return null;
                return serial.ToString("X8");
            }
            catch (Exception) { return null; }
        }

        void SetOptions(CacheSettings options)
        {
            settings = options;
            settings.Normalize();
            failed = lowSpace = false;
            retrySeconds = 0;
            retryAfter = DateTime.MinValue;
            spaceCheck = DateTime.MinValue;
            problem = "";
            file = Path.Combine(profile, "Cache", "v1", "thumbnails.db");
            if (settings.Location.Length == 0) return;
            try
            {
                if (!Path.IsPathRooted(settings.Location) || Path.GetPathRoot(settings.Location).Length != 3)
                    throw new ArgumentException();
                file = Path.Combine(Path.GetFullPath(settings.Location),
                    "TabExplorerCache-" + Digest(profile).Substring(0, 16), "v1", "thumbnails.db");
            }
            catch (Exception)
            {
                failed = true;
                retryAfter = DateTime.MaxValue;
                problem = "保存先が無効です。標準の保存先に戻してください。";
            }
        }
        bool Allowed(string path)
        {
            return !Within(path, Path.GetDirectoryName(file)) && !Volatile.Read(ref settings.Excluded).Any(x => Within(path, x));
        }
        bool SpaceAvailable()
        {
            if (DateTime.UtcNow >= spaceCheck)
            {
                lowSpace = new DriveInfo(Path.GetPathRoot(file)).AvailableFreeSpace < 1073741824L;
                spaceCheck = DateTime.UtcNow.AddMinutes(1);
            }
            return !lowSpace;
        }
        void Disconnect()
        {
            if (db != null) db.Dispose();
            db = null;
        }
        void DeleteDatabase()
        {
            Disconnect();
            if (!File.Exists(file)) return;
            if ((File.GetAttributes(Path.GetDirectoryName(file)) & FileAttributes.ReparsePoint) != 0 ||
                !File.Exists(file + ".owner") || File.ReadAllText(file + ".owner") != Digest(profile))
                throw new IOException("保存先を確認できません。");
            foreach (string extra in new[] { "-journal", "-wal", "-shm", "" })
                File.Delete(file + extra);
        }
        void Error(Exception e)
        {
            Disconnect();
            var sql = e as ThumbnailStore.Error;
            if (!failed && sql != null && (sql.Code == 11 || sql.Code == 26))
            {
                try
                {
                    DeleteDatabase();
                    db = new ThumbnailStore(file, settings.DiskMB);
                    problem = "破損したキャッシュを作り直しました。";
                    return;
                }
                catch (Exception) { }
            }
            failed = true;
            retrySeconds = retrySeconds == 0 ? 5 : Math.Min(300, retrySeconds * 2);
            retryAfter = DateTime.UtcNow.AddSeconds(retrySeconds);
            problem = "ディスク保存を休止中です。" + retrySeconds + "秒後以降の利用時に再試行します。";
        }
        bool Open()
        {
            if (db != null) return true;
            if (!settings.Disk || stopped || (failed && DateTime.UtcNow < retryAfter)) return false;
            try
            {
                if (Volume(file) == null || !Path.IsPathRooted(file)) throw new IOException();
                if (!SpaceAvailable() && !File.Exists(file)) return false;
                string folder = Path.GetDirectoryName(file);
                Directory.CreateDirectory(folder);
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new IOException();
                if (!File.Exists(file + ".owner"))
                {
                    if (File.Exists(file)) throw new IOException();
                    File.WriteAllText(file + ".owner", Digest(profile));
                }
                if (File.ReadAllText(file + ".owner") != Digest(profile)) throw new IOException();
                db = new ThumbnailStore(file, settings.DiskMB);
                failed = false;
                problem = "";
                more = true;
                Schedule();
            }
            catch (Exception e) { Error(e); }
            return db != null;
        }

        void RemoveMemory(string key)
        {
            Record record;
            if (!memory.TryGetValue(key, out record)) return;
            lru.Remove(record.Node);
            memory.Remove(key);
            used -= record.Data.Length + 512;
        }
        void Retain(string key, Record record)
        {
            RemoveMemory(key);
            record.Node = lru.AddLast(key);
            memory[key] = record;
            used += record.Data.Length + 512;
            while (used > settings.MemoryMB * 1048576L || lru.Count > 20000) RemoveMemory(lru.First.Value);
        }
        byte[] Get(string key, Entry item, bool fullSize = false)
        {
            long stamp = item.Modified, bytes = item.Cover ? -1 : item.Size;
            Record rec;
            if (memory.TryGetValue(key, out rec) && rec.Stamp == stamp && rec.Bytes == bytes &&
                (bytes >= 0 || ThumbnailStore.Day - rec.Born < (rec.Data.Length == 1 ? 1 : 30)))
            {
                if (fullSize && rec.Data[0] == 1) return null;
                lru.Remove(rec.Node);
                lru.AddLast(rec.Node);
                MemoryHits++;
                if (rec.Unsaved && !pending.ContainsKey(key)) SaveLater(key,rec);
                return rec.Data;
            }
            if (pending.ContainsKey(key) || !Open()) return null;
            try
            {
                long born, last;
                byte[] data = db.Get(key, stamp, bytes, out born, out last);
                if (data == null || (fullSize && data[0] == 1) ||
                    bytes < 0 && ThumbnailStore.Day - born >= (data.Length == 1 ? 1 : 30)) return null;
                Retain(key, new Record { Data = data, Stamp = stamp, Bytes = bytes, Born = born,
                    Parent = Key(item.Volume, Path.GetDirectoryName(item.Path)) });
                DiskHits++;
                if (last < ThumbnailStore.Day) { touched.Add(key); Schedule(); }
                return data;
            }
            catch (Exception e) { Error(e); return null; }
        }
        void Put(string key, string parent, long stamp, long bytes, byte[] data)
        {
            var rec = new Record { Data = data, Stamp = stamp, Bytes = bytes, Born = ThumbnailStore.Day, Parent = parent };
            Retain(key, rec);
            SaveLater(key,rec);
        }
        void SaveLater(string key, Record rec)
        {
            rec.Unsaved = settings.Disk;
            if (!rec.Unsaved || !Open()) return;
            pending[key] = rec;
            if (pending.Count >= 64) Commit();
            else Schedule();
        }
        void Schedule()
        {
            if (timed || stopped) return;
            timer.Change(1500, Timeout.Infinite);
            timed = true;
        }
        void Commit()
        {
            try
            {
                if (db == null || !SpaceAvailable()) return;
                if (pending.Count + touched.Count != 0)
                {
                    db.Batch(() => {
                        foreach (var p in pending)
                            if (p.Value == null) db.Remove(p.Key);
                            else db.Put(p.Key, p.Value.Parent, p.Value.Stamp, p.Value.Bytes, p.Value.Data);
                        foreach (string k in touched) db.Touch(k);
                    });
                    foreach (var record in pending.Values) if (record != null) record.Unsaved = false;
                    retrySeconds = 0;
                    Writes += pending.Count;
                }
                more = db.Trim(false);
                if (more) Schedule();
            }
            catch (Exception e) { Error(e); }
            finally { pending.Clear(); touched.Clear(); }
        }
        internal void Flush()
        {
            lock (gate)
            {
                timed = false;
                if (stopped) return;
                FinishImages(true);
                Drain();
                if (more || pending.Count + touched.Count != 0) Commit();
            }
        }
        internal void Changed(string folder, HashSet<string> paths, string volume)
        {
            if (volume == null) return;
            var images = paths == null ? null : paths.Where(p => Pictures.IsImageExtension(Path.GetExtension(p))).ToArray();
            if (images != null && images.Length == 0) return;
            QueueChanges(folder, images, volume);
        }
        internal void CoversChanged(string folder, List<string> covers, string volume)
        {
            if (volume != null) QueueChanges(folder, covers.ToArray(), volume);
        }
        void QueueChanges(string folder, string[] paths, string volume)
        {
            changes.Enqueue(Tuple.Create(volume, folder, paths));
            // A burst across panes needs just one worker waiting for SQLite.
            if (Interlocked.CompareExchange(ref drainScheduled, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(_ => {
                do
                {
                    lock (gate)
                    {
                        if (stopped) return;
                        Drain();
                    }
                    Interlocked.Exchange(ref drainScheduled, 0);
                }
                while (!changes.IsEmpty && Interlocked.CompareExchange(ref drainScheduled, 1, 0) == 0);
            });
        }
        void Drain()
        {
            Tuple<string,string,string[]> batch;
            while (changes.TryDequeue(out batch))
            {
                // Match the original event ordering even if an encoder was still busy.
                FinishImages(true);
                if (!Allowed(batch.Item2)) continue;
                if (batch.Item3 != null && (reading.Contains(batch.Item2) || batch.Item3.Any(reading.Contains)))
                    generation++;
                // A notification in details view should not create a database on its own.
                bool onDisk = db != null || (settings.Disk && !failed && File.Exists(file));
                if (!onDisk && memory.Count == 0 && unreadable.Count == 0 && reading.Count == 0) continue;
                string folderKey = Key(batch.Item1, batch.Item2);
                if (batch.Item3 == null)
                {
                    Commit();
                    ForgetFolder(folderKey);
                    try { if (onDisk && Open()) db.RemoveFolder(folderKey); }
                    catch (Exception e) { Error(e); }
                    continue;
                }
                foreach (string name in batch.Item3.Concat(new[] { batch.Item2 }))
                {
                    string key = Key(batch.Item1, name);
                    Invalidate(key, onDisk);
                }
            }
        }

        void Invalidate(string key, bool onDisk)
        {
            unreadable.Remove(key);
            RemoveMemory(key);
            if (onDisk && Open()) pending[key] = null;
            if (pending.Count >= 64) Commit();
            else if (pending.Count != 0) Schedule();
        }

        // Workers may wait for the SAME file. They never hold the database lock
        // while enumerating a directory, opening a source or decoding pixels.
        void EnterRead(string path, CancellationToken token)
        {
            lock (gate)
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (stopped) throw new OperationCanceledException();
                    if (reading.Add(path)) return;
                    Monitor.Wait(gate, 100);
                }
            }
        }
        void LeaveRead(string path)
        {
            lock (gate)
            {
                reading.Remove(path);
                Monitor.PulseAll(gate);
            }
        }
        internal Bitmap Read(Entry row, Size tile, CancellationToken token, out Size content)
        {
            // An uncached read would also open the original and could hydrate a placeholder.
            if (row.Offline)
            {
                token.ThrowIfCancellationRequested();
                content = Size.Empty;
                return null;
            }
            bool force, allowed;
            long epoch;
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                if (stopped) throw new OperationCanceledException();
                FinishImages(false);
                Drain();
                epoch = generation;
                force = row.ForcePicture;
                row.ForcePicture = false;
                allowed = row.Volume != null && Allowed(row.Path);
            }
            if (!allowed)
                return row.Cover ? Pictures.ReadCover(row.Path, tile, Pane.FileNames, token, out content)
                                 : Pictures.ReadThumbnail(row.Path, tile, out content);
            if (!row.Cover)
                using (var source = ImageFor(row, tile, force, token, epoch))
                    return Pictures.Center(source, tile, out content);

            EnterRead(row.Path,token);
            try
            {
                string key = Key(row.Volume, row.Path);
                byte[] cached;
                lock (gate) cached = force || stopped || epoch != generation ? null : Get(key, row);
                List<string> names = null;
                if (cached != null)
                {
                    names = Encoding.UTF8.GetString(cached).Split(new[]{'\n'}, StringSplitOptions.RemoveEmptyEntries).ToList();
                    if (names.Count > Pictures.CoverLimit || names.Any(n => n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                        !Pictures.IsImageExtension(Path.GetExtension(n)))) names = null;
                }
                FileInfo candidate = null;
                if (names != null && names.Count > 0)
                {
                    candidate = new FileInfo(Path.Combine(row.Path,names[0]));
                    if (!Eligible(candidate)) { candidate = null; names = null; }
                }
                if (names == null)
                {
                    cached = null;
                    names = Scan(row, key, epoch, token);
                }
                Func<string, Size, Bitmap> load = (path, bounds) => {
                    Interlocked.Increment(ref Checks);
                    var child = candidate != null && candidate.FullName == path ? candidate : new FileInfo(path);
                    if (!Eligible(child)) throw new IOException();
                    return ImageFor(Entry.From(child, row.Volume), bounds, force, token, epoch, true);
                };
                var result = Pictures.ReadCover(row.Path, tile, Pane.FileNames, token, out content, names, load);
                // Only extend a legacy four-name list if all four candidates failed.
                if (result != null || cached == null || names.Count != 4 || cached[cached.Length-2] == '\n') return result;
                var extra = Scan(row,key,epoch,token).Except(names,StringComparer.OrdinalIgnoreCase).ToList();
                return Pictures.ReadCover(row.Path,tile,Pane.FileNames,token,out content,extra,load);
            }
            finally { LeaveRead(row.Path); }
        }
        List<string> Scan(Entry row, string key, long epoch, CancellationToken token)
        {
            Interlocked.Increment(ref Scans);
            var names = Pictures.CoverNames(row.Path, Pane.FileNames, token);
            token.ThrowIfCancellationRequested();
            // An extra empty field marks an exhaustive four-item list. Empty
            // folders keep their one-byte representation and shorter expiry.
            byte[] list = Encoding.UTF8.GetBytes(String.Join("\n", names) + (names.Count == 4 ? "\n\n" : "\n"));
            lock (gate)
                if (!stopped && epoch == generation)
                    Put(key, Key(row.Volume, Path.GetDirectoryName(row.Path)), row.Modified, -1, list);
            return names;
        }
        static bool Eligible(FileInfo child)
        {
            return child.Exists && (child.Attributes & (FileAttributes.Hidden | FileAttributes.System |
                FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0;
        }
        static readonly ImageCodecInfo jpeg = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
        static byte[] Encode(Bitmap source, string extension, bool small)
        {
            using (var output = new MemoryStream())
            {
                if (small) output.WriteByte(1); // 192px variant. PNG and JPEG never start with 01.
                if (jpeg != null && (extension.Equals(".jpg",StringComparison.OrdinalIgnoreCase) ||
                                     extension.Equals(".jpeg",StringComparison.OrdinalIgnoreCase)))
                {
                    using (var options = new EncoderParameters(1))
                    {
                        options.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 88L);
                        source.Save(output, jpeg, options);
                    }
                }
                else source.Save(output, ImageFormat.Png);
                return output.ToArray();
            }
        }
        // A single encoder can run concurrently with the next source read. It never
        // touches the database or gate. Limit outstanding pixel buffers to four.
        void QueueImage(string key, Entry item, FileInfo info, Bitmap source, bool small)
        {
            if (encodes.Count >= 4) FinishImages(true);
            var job = new EncodingJob { Key = key, Parent = Key(item.Volume, info.DirectoryName),
                Stamp = item.Modified, Bytes = item.Size };
            string ext = info.Extension;
            var copy = source.Clone(new Rectangle(Point.Empty,source.Size),PixelFormat.Format32bppPArgb);
            Func<byte[]> encode = () => {
                using (copy)
                {
                    try { return Encode(copy, ext, small); }
                    catch (Exception) { return null; } // Leave a failed encoding uncached.
                }
            };
            try
            {
                job.Work = encodes.Count == 0 ? Task.Run(encode) :
                    encodes.Last().Work.ContinueWith(_ => encode(), TaskScheduler.Default);
            }
            catch { copy.Dispose(); throw; }
            encodes.Enqueue(job);
            Schedule();
        }
        void FinishImages(bool wait)
        {
            while (encodes.Count != 0 && (wait || encodes.Peek().Work.IsCompleted))
            {
                var job = encodes.Dequeue();
                var data = job.Work.GetAwaiter().GetResult();
                if (data != null) Put(job.Key, job.Parent, job.Stamp, job.Bytes, data);
            }
        }
        Bitmap ImageFor(Entry item, Size bounds, bool force, CancellationToken token, long epoch, bool cover = false)
        {
            EnterRead(item.Path,token);
            try
            {
                string key = Key(item.Volume, item.Path);
                bool small = Math.Max(bounds.Width,bounds.Height) <= 192;
                byte[] bytes;
                lock (gate)
                {
                    if (stopped) throw new OperationCanceledException();
                    if (encodes.Any(job => job.Key == key)) FinishImages(true);
                    // Ctrl+F5 explicitly rejects the previous pixels, even if this
                    // decode fails. A successful encode replaces the queued deletion.
                    if (force && epoch == generation)
                        Invalidate(key, db != null || (settings.Disk && File.Exists(file)));
                    bytes = force || epoch != generation ? null : Get(key, item, !small);
                    FailedCover retry;
                    if (cover && !force && bytes == null && unreadable.TryGetValue(key, out retry) &&
                        retry.Stamp == item.Modified && retry.Bytes == item.Size && DateTime.UtcNow < retry.RetryAt)
                        throw new IOException();
                    unreadable.Remove(key);
                }
                if (bytes != null)
                {
                    try
                    {
                        int skip = bytes[0] == 1 ? 1 : 0;
                        if (bytes.Length <= skip) throw new InvalidDataException();
                        using (var stream = new MemoryStream(bytes, skip, bytes.Length - skip, false))
                        {
                            // Cache PNGs include transparent WebP thumbnails. Decode directly
                            // into the final PArgb surface, avoiding an intermediate GDI+ image.
                            if (bytes[skip] == 0x89)
                            {
                                var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
                                var frame = decoder.Frames[0];
                                if (frame.PixelWidth > 256 || frame.PixelHeight > 256)
                                    throw new InvalidDataException();
                                var pixels = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Pbgra32, null, 0);
                                return FitPixels(pixels, bounds);
                            }
                            using (var source = new Bitmap(stream)) return Fit(source, bounds);
                        }
                    }
                    // Treat an unreadable cached image as a miss, and rebuild from source.
                    catch (IOException) { }
                    catch (InvalidDataException) { }
                    catch (FileFormatException) { }
                    catch (NotSupportedException) { }
                    catch (InvalidOperationException) { }
                    catch (ArgumentException) { }
                    catch (ExternalException) { }
                }
                token.ThrowIfCancellationRequested();
                Interlocked.Increment(ref Originals);
                Size original;
                Bitmap decoded;
                try { decoded = Pictures.ReadImage(item.Path, small ? new Size(192,192) : new Size(256,256), out original); }
                catch (Exception ex)
                {
                    // Sharing and range locks say nothing about the image format.
                    // The next cover request should retry as soon as the file is free.
                    if (ex is IOException && (ex.HResult == unchecked((int)0x80070020) ||
                                              ex.HResult == unchecked((int)0x80070021))) throw;
                    if (!cover || !(ex is FileFormatException || ex is NotSupportedException ||
                        ex is ArgumentException || ex is COMException || ex is IOException)) throw;
                    lock (gate)
                        if (!stopped && epoch == generation)
                        {
                            if (unreadable.Count >= 512) unreadable.Clear();
                            unreadable[key] = new FailedCover { Parent = Key(item.Volume, Path.GetDirectoryName(item.Path)),
                                Stamp = item.Modified, Bytes = item.Size, RetryAt = DateTime.UtcNow.AddSeconds(30) };
                        }
                    throw;
                }
                using (var source = decoded)
                {
                    token.ThrowIfCancellationRequested();
                    var info = new FileInfo(item.Path);
                    if (info.Exists && info.LastWriteTimeUtc.Ticks == item.Modified && info.Length == item.Size)
                    {
                        // Clear, reconfiguration or a watcher may have invalidated this
                        // work while the file was open. Never put that data back.
                        lock (gate)
                        {
                            if (stopped) throw new OperationCanceledException();
                            if (epoch == generation)
                            {
                                try { QueueImage(key, item, info, source, small && (original.Width>192 || original.Height>192)); }
                                catch (ExternalException) { /* An encoder failure must not hide a valid original. */ }
                            }
                        }
                    }
                    return Fit(source, bounds);
                }
            }
            finally { LeaveRead(item.Path); }
        }
        static Bitmap Fit(Bitmap image, Size bounds)
        {
            if (image.Width <= bounds.Width && image.Height <= bounds.Height)
                return image.Clone(new Rectangle(Point.Empty,image.Size), PixelFormat.Format32bppPArgb);
            var src = image.LockBits(new Rectangle(Point.Empty,image.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var pixels = BitmapSource.Create(image.Width, image.Height, 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32, null, src.Scan0, src.Stride*image.Height, src.Stride);
                return FitPixels(pixels, bounds);
            }
            finally { image.UnlockBits(src); }
        }
        static Bitmap FitPixels(BitmapSource pixels, Size bounds)
        {
            int width = pixels.PixelWidth, height = pixels.PixelHeight;
            double scale = Math.Min(1, Math.Min((double)bounds.Width / width, (double)bounds.Height / height));
            int w = Math.Max(1, (int)Math.Round(width*scale)), h = Math.Max(1, (int)Math.Round(height*scale));
            if (scale < 1)
                pixels = new TransformedBitmap(pixels, new System.Windows.Media.ScaleTransform((double)w/width, (double)h/height));
            var output = new Bitmap(w,h,PixelFormat.Format32bppPArgb);
            try
            {
                var dest = output.LockBits(new Rectangle(Point.Empty,output.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try { pixels.CopyPixels(System.Windows.Int32Rect.Empty, dest.Scan0, dest.Stride*h, dest.Stride); }
                finally { output.UnlockBits(dest); }
                return output;
            }
            catch { output.Dispose(); throw; }
        }
        void ForgetFolder(string folderKey)
        {
            // Match ThumbnailStore.RemoveFolder, including records restored from disk.
            generation++;
            RemoveMemory(folderKey);
            foreach (var key in memory.Where(p => p.Value.Parent == folderKey).Select(p => p.Key).ToArray())
                RemoveMemory(key);
            foreach (var key in unreadable.Where(p => p.Value.Parent == folderKey).Select(p => p.Key).ToArray())
                unreadable.Remove(key);
        }
        void ForgetMemory() { generation++; memory.Clear(); unreadable.Clear(); lru.Clear(); used = 0; }
        internal sealed class Usage
        {
            internal string Disk, Memory, Details;
        }

        internal static string UsageSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1048576) return (bytes / 1024.0).ToString("N1") + " KB";
            return (bytes / 1048576.0).ToString("N1") + " MB";
        }

        public string Status() { return ReadUsage().Details; }
        internal Usage ReadUsage()
        {
            lock (gate)
            {
                string disk = settings.Disk ? "未作成" : "オフ";
                string amount = disk;
                try
                {
                    if (settings.Disk && (db != null || File.Exists(file)))
                    {
                        if (Open())
                        {
                            amount = UsageSize(db.Used);
                            disk = String.Format("{0} 使用（ファイル {1}）　{2:N0} 件",
                                amount, UsageSize(db.FileBytes), db.Count);
                        }
                        else disk = amount = "取得できません";
                    }
                }
                catch (Exception e) { Error(e); disk = amount = "取得できません"; }
                var usage = new Usage { Disk = amount, Memory = UsageSize(used) };
                usage.Details = String.Format("ディスク　{0}\r\nメモリ　{1}　　再利用　メモリ {2:N0} 回 ／ ディスク {3:N0} 回\r\n元画像の読み込み {4:N0} 回　　表紙のフォルダー走査 {5:N0} 回\r\n{6}",
                    disk, usage.Memory, MemoryHits, DiskHits, Originals, Scans,
                    lowSpace ? "空き容量が 1 GB 未満のため保存を休止中です。" : problem);
                return usage;
            }
        }
        internal string Problem { get { return problem; } }
        public void Configure(CacheSettings options, bool clearOld = false)
        {
            lock (gate)
            {
                if (stopped) return;
                if (!String.IsNullOrWhiteSpace(options.Location))
                {
                    string target = Path.GetFullPath(options.Location);
                    if (Volume(target) == null || !Directory.Exists(target)) throw new IOException("使用できるローカルフォルダーを指定してください。");
                    options.Location = target;
                }
                Drain();
                FinishImages(true);
                Commit();
                Disconnect();
                ForgetMemory();
                if (clearOld) DeleteDatabase();
                SetOptions(options);
                if (settings.Disk && Open()) Schedule();
            }
        }
        public void Clear()
        {
            lock (gate)
            {
                FinishImages(true);
                pending.Clear();
                touched.Clear();
                ForgetMemory();
                if (!stopped) DeleteDatabase();
                failed = false;
                retrySeconds = 0;
                retryAfter = DateTime.MinValue;
                problem = "";
            }
        }
        public void ClearFolder(string folder)
        {
            lock (gate)
            {
                string volume = Volume(folder);
                if (volume == null) return;
                Drain();
                FinishImages(true);
                Commit();
                string folderKey = Key(volume, folder);
                ForgetFolder(folderKey);
                if (!File.Exists(file)) return;
                if (!settings.Disk) throw new IOException("ディスク保存をオンにするか、全件消去を使用してください。");
                if (Open()) db.RemoveFolder(folderKey);
                else if (failed) throw new IOException(problem);
            }
        }
        public void Clean()
        {
            lock (gate)
            {
                Drain();
                FinishImages(true);
                Commit();
                if (Open() && db.Trim(true)) { more = true; Schedule(); }
            }
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (stopped) return;
                Drain();
                FinishImages(true);
                stopped = true;
                Monitor.PulseAll(gate);
                timer.Dispose();
                Commit();
                Disconnect();
                ForgetMemory();
            }
        }
    }
}
