using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace XrayManager
{
    internal class RequestCountPart
    {
        public string accountId { get; set; }
        public string accountName { get; set; }
        public string route { get; set; }
        public int count { get; set; }
    }

    internal class RequestCountItem
    {
        public string target { get; set; }
        public int count { get; set; }
        public List<RequestCountPart> parts { get; set; }
    }

    internal class RequestCountFile
    {
        public int version { get; set; }
        public string updated { get; set; }
        public bool backfilled { get; set; }
        public AccessCursor cursor { get; set; }
        public List<RequestCountItem> items { get; set; }
    }

    internal class RequestCountRow
    {
        public string Target;
        public int Count;
        public string MainAccount;
        public string MainRoute;
    }

    internal class RequestCountSnapshot
    {
        public int Total;
        public int TargetCount;
        public List<RequestCountRow> Rows;

        public RequestCountSnapshot()
        {
            Rows = new List<RequestCountRow>();
        }
    }

    internal static class RequestCountService
    {
        public const int MaxRowsShown = 2000;
        public const int MaxTargets = 20000;

        private static readonly object Gate = new object();
        private static RequestCountFile _file;
        private static Dictionary<string, RequestCountItem> _map;
        private static bool _dirty;

        public static string FilePath
        {
            get { return Path.Combine(XrayService.InstallDir, "request-counts.json"); }
        }

        public static void Ingest(List<Account> accounts, List<Route> routes)
        {
            lock (Gate)
            {
                EnsureLoaded();
                if (!_file.backfilled)
                {
                    Backfill(accounts, routes);
                    _file.backfilled = true;
                    _dirty = true;
                }
                ReadNewLines(accounts, routes);
                if (_dirty)
                {
                    try { Save(); } catch { }
                }
            }
        }

        public static RequestCountSnapshot Query(string accountName, string routeName)
        {
            lock (Gate)
            {
                EnsureLoaded();
                RequestCountSnapshot snap = new RequestCountSnapshot();
                bool filterAcc = !string.IsNullOrEmpty(accountName);
                bool filterRoute = !string.IsNullOrEmpty(routeName);
                if (_file.items == null)
                    return snap;

                for (int i = 0; i < _file.items.Count; i++)
                {
                    RequestCountItem it = _file.items[i];
                    if (it == null || string.IsNullOrEmpty(it.target) || it.parts == null)
                        continue;

                    int n = 0;
                    Dictionary<string, int> accTot = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    Dictionary<string, int> routeTot = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    for (int p = 0; p < it.parts.Count; p++)
                    {
                        RequestCountPart part = it.parts[p];
                        if (part == null || part.count <= 0) continue;
                        if (filterAcc && !NameMatches(part.accountName, part.accountId, accountName))
                            continue;
                        if (filterRoute && !string.Equals(part.route ?? "", routeName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        n += part.count;
                        string an = string.IsNullOrEmpty(part.accountName) ? "未知" : part.accountName;
                        string rn = string.IsNullOrEmpty(part.route) ? "-" : part.route;
                        if (!accTot.ContainsKey(an)) accTot[an] = 0;
                        accTot[an] += part.count;
                        if (!routeTot.ContainsKey(rn)) routeTot[rn] = 0;
                        routeTot[rn] += part.count;
                    }
                    if (n <= 0) continue;
                    snap.Total += n;
                    snap.TargetCount++;
                    RequestCountRow row = new RequestCountRow();
                    row.Target = it.target;
                    row.Count = n;
                    row.MainAccount = TopKey(accTot);
                    row.MainRoute = TopKey(routeTot);
                    snap.Rows.Add(row);
                }
                snap.Rows.Sort(delegate(RequestCountRow a, RequestCountRow b)
                {
                    int c = b.Count.CompareTo(a.Count);
                    if (c != 0) return c;
                    return string.Compare(a.Target, b.Target, StringComparison.OrdinalIgnoreCase);
                });
                if (snap.Rows.Count > MaxRowsShown)
                    snap.Rows.RemoveRange(MaxRowsShown, snap.Rows.Count - MaxRowsShown);
                return snap;
            }
        }

        public static void Clear()
        {
            lock (Gate)
            {
                EnsureLoaded();
                _file.items = new List<RequestCountItem>();
                _map = new Dictionary<string, RequestCountItem>(StringComparer.OrdinalIgnoreCase);
                if (_file.cursor == null) _file.cursor = new AccessCursor();
                _file.cursor.path = AccessService.LogPath;
                try
                {
                    if (File.Exists(AccessService.LogPath))
                        _file.cursor.length = new FileInfo(AccessService.LogPath).Length;
                }
                catch
                {
                }
                _file.backfilled = true;
                _dirty = true;
                Save();
            }
        }

        private static void EnsureLoaded()
        {
            if (_file != null && _map != null) return;
            _file = new RequestCountFile();
            _file.version = 1;
            _file.items = new List<RequestCountItem>();
            _file.cursor = new AccessCursor();
            _file.backfilled = false;
            _map = new Dictionary<string, RequestCountItem>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(FilePath))
                {
                    string json = File.ReadAllText(FilePath, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    ser.MaxJsonLength = 40 * 1024 * 1024;
                    RequestCountFile loaded = ser.Deserialize<RequestCountFile>(json);
                    if (loaded != null)
                    {
                        _file = loaded;
                        if (_file.items == null) _file.items = new List<RequestCountItem>();
                        if (_file.cursor == null) _file.cursor = new AccessCursor();
                    }
                }
            }
            catch
            {
            }
            RebuildMap();
        }

        private static void RebuildMap()
        {
            _map = new Dictionary<string, RequestCountItem>(StringComparer.OrdinalIgnoreCase);
            if (_file.items == null) _file.items = new List<RequestCountItem>();
            for (int i = 0; i < _file.items.Count; i++)
            {
                RequestCountItem it = _file.items[i];
                if (it == null || string.IsNullOrEmpty(it.target)) continue;
                if (it.parts == null) it.parts = new List<RequestCountPart>();
                string key = NormalizeTarget(it.target);
                if (!_map.ContainsKey(key))
                    _map[key] = it;
            }
        }

        private static void Save()
        {
            if (_file == null) return;
            TrimIfNeeded();
            _file.version = 1;
            _file.updated = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 40 * 1024 * 1024;
            string json = ser.Serialize(_file);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Copy(tmp, FilePath, true);
            try { File.Delete(tmp); } catch { }
            _dirty = false;
        }

        private static void TrimIfNeeded()
        {
            if (_file.items == null || _file.items.Count <= MaxTargets) return;
            _file.items.Sort(delegate(RequestCountItem a, RequestCountItem b)
            {
                int ac = a == null ? 0 : a.count;
                int bc = b == null ? 0 : b.count;
                return ac.CompareTo(bc);
            });
            int drop = _file.items.Count - MaxTargets;
            _file.items.RemoveRange(0, drop);
            RebuildMap();
        }

        private static void Backfill(List<Account> accounts, List<Route> routes)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> logs = new List<string>();
            try
            {
                string[] archives = Directory.GetFiles(XrayService.InstallDir, "access-*.log");
                Array.Sort(archives);
                for (int i = 0; i < archives.Length; i++)
                    logs.Add(archives[i]);
            }
            catch
            {
            }
            if (File.Exists(AccessService.LogPath))
                logs.Add(AccessService.LogPath);

            for (int i = 0; i < logs.Count; i++)
                ReadLogFile(logs[i], accounts, routes, seen, true);

            try
            {
                List<AccessRecord> recs = AccessService.GetRecords(null);
                for (int i = 0; i < recs.Count; i++)
                {
                    AccessRecord rec = recs[i];
                    string fp = Fingerprint(rec);
                    if (seen.Contains(fp)) continue;
                    seen.Add(fp);
                    AddRecord(rec);
                }
            }
            catch
            {
            }

            if (_file.cursor == null) _file.cursor = new AccessCursor();
            _file.cursor.path = AccessService.LogPath;
            try
            {
                _file.cursor.length = File.Exists(AccessService.LogPath) ? new FileInfo(AccessService.LogPath).Length : 0;
            }
            catch
            {
                _file.cursor.length = 0;
            }
        }

        private static void ReadNewLines(List<Account> accounts, List<Route> routes)
        {
            if (!File.Exists(AccessService.LogPath)) return;
            FileInfo fi = new FileInfo(AccessService.LogPath);
            long len = fi.Length;
            long cursor = (_file.cursor != null) ? _file.cursor.length : 0;
            if (_file.cursor == null)
                _file.cursor = new AccessCursor();
            if (!string.Equals(_file.cursor.path, AccessService.LogPath, StringComparison.OrdinalIgnoreCase))
            {
                // Directory may have moved; keep the offset if the copied log is at least as long.
                _file.cursor.path = AccessService.LogPath;
            }
            if (cursor > len)
                cursor = 0;
            if (len <= cursor) return;
            ReadLogFileFrom(AccessService.LogPath, accounts, routes, null, false, cursor);
        }

        private static void ReadLogFile(string path, List<Account> accounts, List<Route> routes, HashSet<string> seen, bool track)
        {
            ReadLogFileFrom(path, accounts, routes, seen, track, 0);
        }

        private static void ReadLogFileFrom(string path, List<Account> accounts, List<Route> routes, HashSet<string> seen, bool track, long start)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            long pos = start;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (start > 0)
                    {
                        if (start > fs.Length) return;
                        fs.Seek(start, SeekOrigin.Begin);
                    }
                    using (StreamReader reader = new StreamReader(fs, Encoding.UTF8))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            AccessRecord rec = AccessService.ParseLine(line, accounts, routes);
                            if (rec == null) continue;
                            if (track && seen != null)
                            {
                                string fp = Fingerprint(rec);
                                if (seen.Contains(fp)) continue;
                                seen.Add(fp);
                            }
                            AddRecord(rec);
                        }
                    }
                    pos = fs.Position;
                }
            }
            catch
            {
                return;
            }
            if (string.Equals(path, AccessService.LogPath, StringComparison.OrdinalIgnoreCase))
            {
                if (_file.cursor == null) _file.cursor = new AccessCursor();
                _file.cursor.path = AccessService.LogPath;
                _file.cursor.length = pos;
                _dirty = true;
            }
        }

        private static void AddRecord(AccessRecord rec)
        {
            if (rec == null || string.IsNullOrEmpty(rec.target)) return;
            string key = NormalizeTarget(rec.target);
            if (string.IsNullOrEmpty(key)) return;
            RequestCountItem item;
            if (!_map.TryGetValue(key, out item) || item == null)
            {
                item = new RequestCountItem();
                item.target = key;
                item.count = 0;
                item.parts = new List<RequestCountPart>();
                _map[key] = item;
                _file.items.Add(item);
            }
            item.count++;
            string accId = rec.accountId ?? "";
            string accName = string.IsNullOrEmpty(rec.accountName) ? "未知" : rec.accountName;
            string route = string.IsNullOrEmpty(rec.route) ? "-" : rec.route;
            RequestCountPart part = null;
            for (int i = 0; i < item.parts.Count; i++)
            {
                RequestCountPart p = item.parts[i];
                if (p == null) continue;
                bool accOk = string.Equals(p.accountId ?? "", accId, StringComparison.OrdinalIgnoreCase)
                    || (accId.Length == 0 && string.Equals(p.accountName ?? "", accName, StringComparison.OrdinalIgnoreCase));
                if (accOk && string.Equals(p.route ?? "", route, StringComparison.OrdinalIgnoreCase))
                {
                    part = p;
                    break;
                }
            }
            if (part == null)
            {
                part = new RequestCountPart();
                part.accountId = accId;
                part.accountName = accName;
                part.route = route;
                part.count = 0;
                item.parts.Add(part);
            }
            part.count++;
            if (string.IsNullOrEmpty(part.accountName) || part.accountName == "未知")
                part.accountName = accName;
            _dirty = true;
        }

        private static string NormalizeTarget(string target)
        {
            if (string.IsNullOrEmpty(target)) return "";
            string s = target.Trim();
            if (s.Length == 0) return "";
            bool ipLike = true;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!(char.IsDigit(c) || c == '.' || c == ':' || c == '[' || c == ']'))
                {
                    ipLike = false;
                    break;
                }
            }
            if (ipLike) return s;
            return s.ToLowerInvariant();
        }

        private static string Fingerprint(AccessRecord rec)
        {
            if (rec == null) return "";
            return (rec.time ?? "") + "|" + (rec.srcIp ?? "") + "|" + (rec.target ?? "") + "|" + rec.port + "|" + (rec.inbound ?? "") + "|" + (rec.email ?? "");
        }

        private static bool NameMatches(string name, string id, string filter)
        {
            if (string.Equals(name, filter, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(id, filter, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string TopKey(Dictionary<string, int> map)
        {
            string best = "-";
            int bestN = -1;
            foreach (KeyValuePair<string, int> kv in map)
            {
                if (kv.Value > bestN)
                {
                    bestN = kv.Value;
                    best = kv.Key;
                }
            }
            return best;
        }
    }
}
