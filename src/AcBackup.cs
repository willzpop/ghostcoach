// Backups of your Assetto Corsa mods, Custom Shaders Patch and Content Manager, with every backup kept as a snapshot you
// can go back to.
//  * What's included: mod cars and tracks (Kunos' own content is left out: Steam can always restore it), CSP (dxgi.dll and
//    the extension folder), apps, weather and post-processing filters, your AC settings (Documents\Assetto Corsa\cfg),
//    Content Manager's settings and data, and Content Manager itself if you tell GhostCoach where it is.
//  * Storage: each file is stored once, compressed, named by its content (blobs\xx\<sha1>.gz). A snapshot is a list of
//    files with their hashes, so a new backup only adds files that changed and costs almost nothing otherwise.
//  * The backup folder is meant to be inside Google Drive for desktop's "My Drive", which uploads it to Google Drive.
//  * Restoring puts every file back as it was; files added since then are moved aside to a "restore leftovers" folder,
//    never deleted.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class BackupFile
    {
        public string Root, Rel, Hash;
        public long Size, MTime;     // MTime = last write time, UTC ticks
    }

    public class BackupSnapshot
    {
        public string Id = "", When = "", Label = "";
        public long TotalBytes;
        public int FileCount;
        public Dictionary<string, string> Roots = new Dictionary<string, string>();   // root name -> folder on the PC when backed up
        public List<string> Summary = new List<string>();
        public List<BackupFile> Files = new List<BackupFile>();
    }

    public class AcBackup
    {
        public string AcDir, CmExeDir, Dest;
        public Action<string> Log = delegate { };
        public Action<string> Progress = delegate { };
        public volatile bool Cancel;

        public const string FolderName = "GhostCoach AC Backup";
        string Store { get { return Path.Combine(Dest, FolderName); } }
        static JavaScriptSerializer Ser() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        public static string DocsCfg { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Assetto Corsa", "cfg"); } }
        public static string CmData { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcTools Content Manager"); } }

        /// Google Drive for desktop's "My Drive" folder, or null when it isn't installed / signed in.
        public static string GoogleDrive()
        {
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!d.IsReady) continue;
                        string p = Path.Combine(d.RootDirectory.FullName, "My Drive");
                        if (Directory.Exists(p)) return p;
                    }
                    catch { }
                }
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                foreach (var p in new[] { Path.Combine(home, "My Drive"), Path.Combine(home, "Google Drive", "My Drive"), Path.Combine(home, "Google Drive") })
                    if (Directory.Exists(p)) return p;
            }
            catch { }
            return null;
        }

        /// Content Manager's own folder (where "Content Manager.exe" is), from the usual places; null if not found.
        public static string FindCm(string acDir)
        {
            var places = new List<string>();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (acDir != null) places.Add(acDir);
            places.Add(Path.Combine(home, "Desktop")); places.Add(Path.Combine(home, "Downloads")); places.Add(Path.Combine(home, "Documents"));
            places.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            foreach (var p in places)
            {
                try
                {
                    if (!Directory.Exists(p)) continue;
                    foreach (var f in Directory.EnumerateFiles(p, "Content Manager*.exe", SearchOption.TopDirectoryOnly)) return Path.GetDirectoryName(f);
                    foreach (var sub in Directory.EnumerateDirectories(p))
                        if (Path.GetFileName(sub).IndexOf("content manager", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            Directory.EnumerateFiles(sub, "Content Manager*.exe").Any()) return sub;
                }
                catch { }
            }
            return null;
        }

        Dictionary<string, string> Roots()
        {
            var r = new Dictionary<string, string>();
            if (AcDir != null && Directory.Exists(AcDir)) r["ac"] = AcDir;
            if (Directory.Exists(DocsCfg)) r["cfg"] = DocsCfg;
            if (Directory.Exists(CmData)) r["cmdata"] = CmData;
            if (!string.IsNullOrEmpty(CmExeDir) && Directory.Exists(CmExeDir) && (AcDir == null || !CmExeDir.StartsWith(AcDir, StringComparison.OrdinalIgnoreCase))) r["cm"] = CmExeDir;
            return r;
        }

        // ---------------- what's included ----------------
        static readonly Regex Author = new Regex("\"author\"\\s*:\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);

        /// Kunos' own car or track (ships with the game or its DLC, so Steam can restore it).
        public static bool IsKunos(string dir, bool track)
        {
            try
            {
                var files = new List<string>();
                if (track)
                {
                    string ui = Path.Combine(dir, "ui");
                    if (Directory.Exists(ui)) files.AddRange(Directory.EnumerateFiles(ui, "ui_track.json", SearchOption.AllDirectories).Take(3));
                }
                else files.Add(Path.Combine(dir, "ui", "ui_car.json"));
                foreach (var f in files)
                {
                    if (!File.Exists(f)) continue;
                    var m = Author.Match(File.ReadAllText(f));
                    if (m.Success) return m.Groups[1].Value.IndexOf("kunos", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { }
            return false;     // no info: treat it as a mod, so it's backed up
        }

        /// Every file the backup covers right now: (root, path relative to it).
        public List<KeyValuePair<string, string>> Scope(out List<string> summary)
        {
            var list = new List<KeyValuePair<string, string>>();
            summary = new List<string>();
            foreach (var kv in Roots())
            {
                string root = kv.Key, dir = kv.Value;
                Action<string> addTree = sub =>
                {
                    string p = sub.Length == 0 ? dir : Path.Combine(dir, sub);
                    if (!Directory.Exists(p)) return;
                    foreach (var f in Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories))
                        list.Add(new KeyValuePair<string, string>(root, f.Substring(dir.Length).TrimStart('\\')));
                };
                if (root == "ac")
                {
                    foreach (var f in new[] { "dxgi.dll", "acs.exe.config" }) if (File.Exists(Path.Combine(dir, f))) list.Add(new KeyValuePair<string, string>(root, f));
                    addTree("extension"); addTree("apps"); addTree(@"content\weather"); addTree(@"system\cfg\ppfilters");
                    int cars = 0, tracks = 0;
                    foreach (var kind in new[] { "cars", "tracks" })
                    {
                        string cd = Path.Combine(dir, "content", kind);
                        if (!Directory.Exists(cd)) continue;
                        foreach (var item in Directory.EnumerateDirectories(cd))
                        {
                            if (IsKunos(item, kind == "tracks")) continue;
                            addTree(item.Substring(dir.Length).TrimStart('\\'));
                            if (kind == "cars") cars++; else tracks++;
                        }
                    }
                    summary.Add(cars + " mod cars, " + tracks + " mod tracks");
                    summary.Add(Directory.Exists(Path.Combine(dir, "extension")) ? "Custom Shaders Patch" : "no CSP installed");
                    summary.Add("apps, weather, post-processing filters");
                }
                else if (root == "cfg") { addTree(""); summary.Add("AC settings (Documents\\Assetto Corsa\\cfg)"); }
                else if (root == "cmdata")
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        string n = Path.GetFileName(sub);
                        if (n.Equals("Temporary", StringComparison.OrdinalIgnoreCase) || n.Equals("Logs", StringComparison.OrdinalIgnoreCase)) continue;
                        addTree(n);
                    }
                    foreach (var f in Directory.EnumerateFiles(dir)) list.Add(new KeyValuePair<string, string>(root, Path.GetFileName(f)));
                    summary.Add("Content Manager settings and data");
                }
                else if (root == "cm") { addTree(""); summary.Add("Content Manager (" + dir + ")"); }
            }
            return list;
        }

        // ---------------- hashing with a cache (so unchanged files aren't read again) ----------------
        class Cached { public long Size, MTime; public string Hash; }
        static string IndexFile { get { return Path.Combine(Config.Dir, "ac_backup_index.json"); } }
        Dictionary<string, Cached> _index;

        void LoadIndex()
        {
            _index = new Dictionary<string, Cached>();
            try { if (File.Exists(IndexFile)) _index = Ser().Deserialize<Dictionary<string, Cached>>(File.ReadAllText(IndexFile)) ?? _index; } catch { }
        }
        void SaveIndex() { try { Directory.CreateDirectory(Config.Dir); File.WriteAllText(IndexFile, Ser().Serialize(_index)); } catch { } }

        static string Sha1(string path)
        {
            using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
            using (var h = SHA1.Create())
                return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        string BlobPath(string hash) { return Path.Combine(Store, "blobs", hash.Substring(0, 2), hash + ".gz"); }
        string SnapDir { get { return Path.Combine(Store, "snapshots"); } }

        // ---------------- backup ----------------
        public BackupSnapshot Backup(string label)
        {
            Cancel = false;
            if (string.IsNullOrEmpty(Dest)) throw new InvalidOperationException("Choose a backup folder first.");
            Directory.CreateDirectory(Path.Combine(Store, "blobs")); Directory.CreateDirectory(SnapDir);
            try
            {
                File.WriteAllText(Path.Combine(Store, "READ ME.txt"),
                    "GhostCoach backup of Assetto Corsa mods, Custom Shaders Patch and Content Manager.\r\n\r\n" +
                    "The 'blobs' folders aren't meant to be opened by hand. Every file is stored once, compressed, and named by its\r\n" +
                    "content, so a file that's in ten backups takes the space of one, and a new backup only adds files that changed.\r\n" +
                    "The 'snapshots' folder lists, for each backup, which file goes where.\r\n\r\n" +
                    "'" + PlainFolder + "' is an ordinary copy of the newest backup you can open and copy files from by hand.\r\n" +
                    "It's replaced by every new backup; older backups are only in the blobs.\r\n\r\n" +
                    "To get files back, open GhostCoach, pick Assetto Corsa at the top, find the backup in the list and press Restore. Don't move or rename\r\n" +
                    "anything in here, or GhostCoach can't put the files back.\r\n");
            }
            catch { }
            LoadIndex();
            Progress("Listing files...");
            List<string> summary;
            var scope = Scope(out summary);
            var roots = Roots();
            var snap = new BackupSnapshot { Id = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture), When = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                Label = label ?? "", Roots = roots, Summary = summary };
            long total = 0, newBytes = 0; int newFiles = 0, i = 0, skipped = 0;
            foreach (var kv in scope)
            {
                if (Cancel) throw new OperationCanceledException();
                i++;
                string full = Path.Combine(roots[kv.Key], kv.Value);
                FileInfo fi;
                try { fi = new FileInfo(full); if (!fi.Exists) continue; } catch { continue; }
                long mt = fi.LastWriteTimeUtc.Ticks;
                string key = kv.Key + "|" + kv.Value;
                Cached c;
                string hash;
                try
                {
                    if (_index.TryGetValue(key, out c) && c.Size == fi.Length && c.MTime == mt) hash = c.Hash;
                    else { hash = Sha1(full); _index[key] = new Cached { Size = fi.Length, MTime = mt, Hash = hash }; }
                    string blob = BlobPath(hash);
                    if (!File.Exists(blob))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(blob));
                        string tmp = blob + ".part";
                        using (var src = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
                        using (var dst = new FileStream(tmp, FileMode.Create))
                        using (var gz = new GZipStream(dst, CompressionLevel.Fastest))
                            src.CopyTo(gz);
                        if (File.Exists(blob)) File.Delete(tmp); else File.Move(tmp, blob);
                        newFiles++; newBytes += fi.Length;
                    }
                }
                catch (Exception ex) { skipped++; if (skipped <= 5) Log("Backup: skipped " + full + " (" + ex.Message + ")"); continue; }
                snap.Files.Add(new BackupFile { Root = kv.Key, Rel = kv.Value, Size = fi.Length, MTime = mt, Hash = hash });
                total += fi.Length;
                if (i % 200 == 0) { Progress(string.Format(CultureInfo.InvariantCulture, "Backing up: {0:N0} of {1:N0} files, {2:N0} MB new so far", i, scope.Count, newBytes / 1048576.0)); if (i % 5000 == 0) SaveIndex(); }
            }
            snap.TotalBytes = total; snap.FileCount = snap.Files.Count;
            SaveSnapshot(snap);
            SaveIndex();
            string plainNote = "";
            if (PlainCopy)
            {
                try { plainNote = Mirror(snap, roots); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log("Backup: the plain copy could not be updated: " + ex.Message); }
            }
            string msg = string.Format(CultureInfo.InvariantCulture, "Backup {0} done: {1:N0} files ({2:N0} MB), {3:N0} new or changed ({4:N0} MB stored){5}.",
                snap.When, snap.FileCount, total / 1048576.0, newFiles, newBytes / 1048576.0, skipped > 0 ? ", " + skipped + " files couldn't be read (is AC running?)" : "") + plainNote;
            Progress(msg); Log(msg);
            return snap;
        }

        // ---------------- plain copy of the latest backup ----------------
        /// Also keep the latest backup as ordinary files you can open (takes about as much space again as the files themselves).
        public bool PlainCopy = true;
        public const string PlainFolder = "Latest backup (plain files)";

        static string PlainRootName(string root)
        {
            switch (root)
            {
                case "ac": return "Assetto Corsa";
                case "cfg": return "Documents - Assetto Corsa - cfg";
                case "cmdata": return "Content Manager data";
                case "cm": return "Content Manager";
                default: return root;
            }
        }

        public string PlainPath { get { return string.IsNullOrEmpty(Dest) ? null : Path.Combine(Store, PlainFolder); } }

        /// Makes the plain copy from the newest backup now, without backing up again.
        public void MakePlainCopy()
        {
            Cancel = false;
            var newest = Directory.Exists(SnapDir) ? Directory.GetFiles(SnapDir, "*.json.gz").OrderByDescending(x => x).FirstOrDefault() : null;
            if (newest == null) throw new InvalidOperationException("There's no backup yet: press Back up now first.");
            var snap = LoadSnapshot(Path.GetFileName(newest).Replace(".json.gz", ""));
            string msg = "Backup of " + snap.When + ":" + Mirror(snap, Roots());
            Progress(msg); Log(msg);
        }

        /// Makes the plain folder match the snapshot: copies new or changed files, removes files the snapshot doesn't have.
        /// Only touches files inside the plain folder.
        string Mirror(BackupSnapshot snap, Dictionary<string, string> roots)
        {
            string top = Path.Combine(Store, PlainFolder);
            Directory.CreateDirectory(top);
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int copied = 0, i = 0;
            foreach (var f in snap.Files)
            {
                if (Cancel) throw new OperationCanceledException();
                i++;
                string dst = Path.Combine(top, PlainRootName(f.Root), f.Rel);
                keep.Add(dst);
                try
                {
                    var di = new FileInfo(dst);
                    if (di.Exists && di.Length == f.Size && di.LastWriteTimeUtc.Ticks == f.MTime) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    string tmp = dst + ".part";
                    string src = roots.ContainsKey(f.Root) ? Path.Combine(roots[f.Root], f.Rel) : null;
                    bool fromSrc = false;
                    if (src != null)
                    {
                        var si = new FileInfo(src);
                        if (si.Exists && si.Length == f.Size && si.LastWriteTimeUtc.Ticks == f.MTime)
                        {
                            using (var a = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
                            using (var b = new FileStream(tmp, FileMode.Create)) a.CopyTo(b);
                            fromSrc = true;
                        }
                    }
                    if (!fromSrc)
                    {
                        using (var bs = File.OpenRead(BlobPath(f.Hash)))
                        using (var gz = new GZipStream(bs, CompressionMode.Decompress))
                        using (var b = new FileStream(tmp, FileMode.Create)) gz.CopyTo(b);
                    }
                    if (di.Exists) { di.IsReadOnly = false; File.Delete(dst); }
                    File.Move(tmp, dst);
                    File.SetLastWriteTimeUtc(dst, new DateTime(f.MTime, DateTimeKind.Utc));
                    copied++;
                }
                catch (Exception ex) { Log("Plain copy: could not write " + dst + ": " + ex.Message); }
                if (i % 500 == 0) Progress(string.Format(CultureInfo.InvariantCulture, "Updating the plain copy: {0:N0} of {1:N0} files", i, snap.Files.Count));
            }
            int removed = 0;
            foreach (var f in Directory.EnumerateFiles(top, "*", SearchOption.AllDirectories).ToList())
            {
                if (keep.Contains(f)) continue;
                try { var fi = new FileInfo(f); fi.IsReadOnly = false; fi.Delete(); removed++; } catch { }
            }
            foreach (var d in Directory.EnumerateDirectories(top, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length).ToList())
                try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
            return string.Format(CultureInfo.InvariantCulture, " Plain copy updated: {0:N0} files copied, {1:N0} removed.", copied, removed);
        }

        void SaveSnapshot(BackupSnapshot s)
        {
            string f = Path.Combine(SnapDir, s.Id + ".json.gz");
            string tmp = f + ".part";
            using (var fs = new FileStream(tmp, FileMode.Create))
            using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            {
                var b = Encoding.UTF8.GetBytes(Ser().Serialize(s));
                gz.Write(b, 0, b.Length);
            }
            if (File.Exists(f)) File.Delete(f);
            File.Move(tmp, f);
        }

        public BackupSnapshot LoadSnapshot(string id)
        {
            string f = Path.Combine(SnapDir, id + ".json.gz");
            using (var fs = File.OpenRead(f))
            using (var gz = new GZipStream(fs, CompressionMode.Decompress))
            using (var r = new StreamReader(gz, Encoding.UTF8))
                return Ser().Deserialize<BackupSnapshot>(r.ReadToEnd());
        }

        /// Snapshots in the backup folder, newest first (without their file lists).
        public List<BackupSnapshot> List()
        {
            var l = new List<BackupSnapshot>();
            if (string.IsNullOrEmpty(Dest) || !Directory.Exists(SnapDir)) return l;
            foreach (var f in Directory.GetFiles(SnapDir, "*.json.gz").OrderByDescending(x => x))
            {
                try { var s = LoadSnapshot(Path.GetFileName(f).Replace(".json.gz", "")); s.Files = null; l.Add(s); }
                catch (Exception ex) { Log("Backup list: could not read " + Path.GetFileName(f) + ": " + ex.Message); }
            }
            return l;
        }

        // ---------------- restore ----------------
        /// Puts everything back as it was in the snapshot. Files that weren't there then are moved to leftoversDir.
        public void Restore(string id, string leftoversDir)
        {
            Cancel = false;
            var snap = LoadSnapshot(id);
            var roots = Roots();
            foreach (var r in snap.Roots.Keys)
                if (!roots.ContainsKey(r)) { if (Directory.Exists(snap.Roots[r])) roots[r] = snap.Roots[r]; else Log("Restore: " + snap.Roots[r] + " no longer exists, its files are skipped."); }
            LoadIndex();
            var want = new Dictionary<string, BackupFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in snap.Files) want[f.Root + "|" + f.Rel] = f;

            // 1) files in today's scope that the snapshot didn't have: moved aside (e.g. a mod installed later, a newer CSP's extra files)
            List<string> summary;
            int moved = 0, written = 0, same = 0, i = 0;
            foreach (var kv in Scope(out summary))
            {
                if (Cancel) throw new OperationCanceledException();
                // (only in places this backup covered: a folder added to the backup later is left alone)
                if (want.ContainsKey(kv.Key + "|" + kv.Value) || !roots.ContainsKey(kv.Key) || !snap.Roots.ContainsKey(kv.Key)) continue;
                string src = Path.Combine(roots[kv.Key], kv.Value), dst = Path.Combine(leftoversDir, kv.Key, kv.Value);
                try { Directory.CreateDirectory(Path.GetDirectoryName(dst)); if (File.Exists(dst)) File.Delete(dst); File.Move(src, dst); moved++; }
                catch (Exception ex) { Log("Restore: could not move aside " + src + ": " + ex.Message); }
            }
            // 2) every file of the snapshot, written back where it differs
            foreach (var f in snap.Files)
            {
                if (Cancel) throw new OperationCanceledException();
                i++;
                if (!roots.ContainsKey(f.Root)) continue;
                string full = Path.Combine(roots[f.Root], f.Rel);
                try
                {
                    var fi = new FileInfo(full);
                    if (fi.Exists && fi.Length == f.Size && (fi.LastWriteTimeUtc.Ticks == f.MTime || Sha1(full) == f.Hash)) { same++; continue; }
                    string blob = BlobPath(f.Hash);
                    if (!File.Exists(blob)) { Log("Restore: the backup is missing a file for " + f.Rel + " (still uploading to Google Drive?)."); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    string tmp = full + ".ghostcoach-restore";
                    using (var bs = File.OpenRead(blob))
                    using (var gz = new GZipStream(bs, CompressionMode.Decompress))
                    using (var o = new FileStream(tmp, FileMode.Create))
                        gz.CopyTo(o);
                    if (fi.Exists) { fi.IsReadOnly = false; File.Delete(full); }
                    File.Move(tmp, full);
                    File.SetLastWriteTimeUtc(full, new DateTime(f.MTime, DateTimeKind.Utc));
                    _index[f.Root + "|" + f.Rel] = new Cached { Size = f.Size, MTime = f.MTime, Hash = f.Hash };
                    written++;
                }
                catch (Exception ex) { Log("Restore: could not write " + full + ": " + ex.Message); }
                if (i % 200 == 0) Progress(string.Format(CultureInfo.InvariantCulture, "Restoring: {0:N0} of {1:N0} files", i, snap.Files.Count));
            }
            SaveIndex();
            string msg = string.Format(CultureInfo.InvariantCulture, "Restored the backup of {0}: {1:N0} files put back, {2:N0} already the same, {3:N0} newer files moved to {4}.",
                snap.When, written, same, moved, leftoversDir);
            Progress(msg); Log(msg);
        }

        /// Deletes a snapshot, then every stored file no remaining snapshot uses. Returns MB freed.
        public double Delete(string id)
        {
            File.Delete(Path.Combine(SnapDir, id + ".json.gz"));
            var used = new HashSet<string>();
            foreach (var f in Directory.GetFiles(SnapDir, "*.json.gz"))
                foreach (var b in LoadSnapshot(Path.GetFileName(f).Replace(".json.gz", "")).Files) used.Add(b.Hash);
            long freed = 0;
            foreach (var blob in Directory.EnumerateFiles(Path.Combine(Store, "blobs"), "*.gz", SearchOption.AllDirectories).ToList())
            {
                string h = Path.GetFileName(blob).Replace(".gz", "");
                if (used.Contains(h)) continue;
                try { freed += new FileInfo(blob).Length; File.Delete(blob); } catch { }
            }
            return freed / 1048576.0;
        }
    }
}
