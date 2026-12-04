using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace XrayManager
{
    internal class AccessRecord
    {
        public string time { get; set; }
        public string accountId { get; set; }
        public string accountName { get; set; }
        public string email { get; set; }
        public string srcIp { get; set; }
        public string inbound { get; set; }
        public string route { get; set; }
        public string network { get; set; }
        public string target { get; set; }
        public int port { get; set; }

        [ScriptIgnore]
        public DateTime TimeValue;
    }

    internal class AccessCursor
    {
        public string path { get; set; }
        public long length { get; set; }
    }

    internal class AccessFile
    {
        public int version { get; set; }
        public string updated { get; set; }
        public string clearedAfter { get; set; }
        public AccessCursor cursor { get; set; }
        public List<AccessRecord> records { get; set; }
    }

    internal class OnlineRow
    {
        public string AccountId;
        public string Name;
        public bool Online;
        public string SrcIp;
        public string Route;
        public DateTime LastSeen;
        public bool HasSeen;
    }

    internal static class AccessService
    {
        public const int OnlineWindowSeconds = 120;
        public const int MaxHistory = 4000;
        public const long MaxLogBytes = 8L * 1024 * 1024;
        public const int MaxArchives = 4;

        private static readonly object Gate = new object();
        private static readonly Regex LineRe = new Regex(
            @"^(?<t>\d{4}/\d{2}/\d{2} \d{2}:\d{2}:\d{2}(?:\.\d+)?)\s+from\s+(?:tcp:|udp:)?(?<src>\S+)\s+accepted\s+(?<net>tcp|udp):(?<dest>\S+)\s+\[(?<via>[^\]]+)\](?:\s+email:\s*(?<email>.+))?\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static AccessFile _file;
        private static DateTime _clearedAfter = DateTime.MinValue;

        public static string LogPath
        {
            get { return Path.Combine(XrayService.InstallDir, "access.log"); }
        }

        public static string HistoryPath
        {
            get { return Path.Combine(XrayService.InstallDir, "access-history.json"); }
        }

        public static AccessFile Ingest(List<Account> accounts, List<Route> routes)
        {
            lock (Gate)
            {
                if (_file == null) Load();
                RotateIfNeeded();
                ReadNewLines(accounts, routes);
                try { Save(); } catch { }
                return _file;
            }
        }

        public static List<AccessRecord> GetRecords(string accountIdOrName)
        {
            lock (Gate)
            {
                if (_file == null) Load();
                List<AccessRecord> list = new List<AccessRecord>();
                if (_file.records == null) return list;
                for (int i = _file.records.Count - 1; i >= 0; i--)
                {
                    AccessRecord r = _file.records[i];
                    if (r == null) continue;
                    if (r.TimeValue < _clearedAfter) continue;
                    if (!string.IsNullOrEmpty(accountIdOrName)
                        && !string.Equals(r.accountId, accountIdOrName, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(r.accountName, accountIdOrName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    list.Add(r);
                }
                return list;
            }
        }

        public static List<OnlineRow> GetOnline(List<Account> accounts, List<Route> routes)
        {
            lock (Gate)
            {
                if (_file == null) Load();
                Dictionary<string, AccessRecord> last = new Dictionary<string, AccessRecord>(StringComparer.OrdinalIgnoreCase);
                if (_file.records != null)
                {
                    for (int i = 0; i < _file.records.Count; i++)
                    {
                        AccessRecord r = _file.records[i];
                        if (r == null || r.TimeValue < _clearedAfter) continue;
                        string key = !string.IsNullOrEmpty(r.accountId) ? r.accountId : ("name:" + (r.accountName ?? r.email ?? "unknown"));
                        last[key] = r;
                    }
                }

                List<OnlineRow> rows = new List<OnlineRow>();
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (accounts != null)
                {
                    for (int i = 0; i < accounts.Count; i++)
                    {
                        Account a = accounts[i];
                        OnlineRow row = new OnlineRow();
                        row.AccountId = a.Id;
                        row.Name = a.Name;
                        AccessRecord rec;
                        if (last.TryGetValue(a.Id, out rec) && rec != null)
                        {
                            FillOnline(row, rec);
                            seen.Add(a.Id);
                        }
                        rows.Add(row);
                    }
                }
                foreach (KeyValuePair<string, AccessRecord> kv in last)
                {
                    if (seen.Contains(kv.Key)) continue;
                    AccessRecord rec = kv.Value;
                    OnlineRow row = new OnlineRow();
                    row.AccountId = rec.accountId;
                    row.Name = string.IsNullOrEmpty(rec.accountName) ? "未知" : rec.accountName;
                    FillOnline(row, rec);
                    rows.Add(row);
                }
                rows.Sort(delegate(OnlineRow x, OnlineRow y)
                {
                    if (x.Online != y.Online) return x.Online ? -1 : 1;
                    return y.LastSeen.CompareTo(x.LastSeen);
                });
                return rows;
            }
        }

        public static void ClearHistory()
        {
            lock (Gate)
            {
                if (_file == null) Load();
                _clearedAfter = DateTime.Now;
                _file.clearedAfter = _clearedAfter.ToString("yyyy-MM-ddTHH:mm:ss");
                if (_file.records != null) _file.records.Clear();
                // Advance cursor so old log lines are not re-imported.
                try
                {
                    if (File.Exists(LogPath))
                    {
                        FileInfo fi = new FileInfo(LogPath);
                        if (_file.cursor == null) _file.cursor = new AccessCursor();
                        _file.cursor.path = LogPath;
                        _file.cursor.length = fi.Length;
                    }
                }
                catch
                {
                }
                Save();
            }
        }

        public static int RemoveSince(DateTime start, string srcIp)
        {
            lock (Gate)
            {
                if (_file == null) Load();
                int removed = 0;
                if (_file.records == null) return 0;
                for (int i = _file.records.Count - 1; i >= 0; i--)
                {
                    AccessRecord r = _file.records[i];
                    if (r == null || r.TimeValue < start) continue;
                    if (!string.IsNullOrEmpty(srcIp) && !string.Equals(r.srcIp, srcIp, StringComparison.OrdinalIgnoreCase))
                        continue;
                    _file.records.RemoveAt(i);
                    removed++;
                }
                Save();
                return removed;
            }
        }

        private static void FillOnline(OnlineRow row, AccessRecord rec)
        {
            row.HasSeen = rec.TimeValue > DateTime.MinValue;
            row.LastSeen = rec.TimeValue;
            row.SrcIp = rec.srcIp;
            row.Route = rec.route;
            row.Online = row.HasSeen && (DateTime.Now - rec.TimeValue).TotalSeconds <= OnlineWindowSeconds;
        }

        private static void Load()
        {
            _file = new AccessFile();
            _file.version = 1;
            _file.records = new List<AccessRecord>();
            _file.cursor = new AccessCursor();
            _clearedAfter = DateTime.MinValue;
            try
            {
                if (File.Exists(HistoryPath))
                {
                    string json = File.ReadAllText(HistoryPath, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    ser.MaxJsonLength = 20 * 1024 * 1024;
                    AccessFile loaded = ser.Deserialize<AccessFile>(json);
                    if (loaded != null)
                    {
                        _file = loaded;
                        if (_file.records == null) _file.records = new List<AccessRecord>();
                        if (_file.cursor == null) _file.cursor = new AccessCursor();
                        if (!string.IsNullOrEmpty(_file.clearedAfter))
                        {
                            DateTime c;
                            if (DateTime.TryParse(_file.clearedAfter, out c))
                                _clearedAfter = c;
                        }
                        for (int i = 0; i < _file.records.Count; i++)
                        {
                            AccessRecord r = _file.records[i];
                            if (r == null) continue;
                            r.TimeValue = ParseTime(r.time);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private static void Save()
        {
            if (_file == null) return;
            _file.version = 1;
            _file.updated = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
            if (_file.records != null && _file.records.Count > MaxHistory)
                _file.records.RemoveRange(0, _file.records.Count - MaxHistory);
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 20 * 1024 * 1024;
            string json = ser.Serialize(_file);
            string tmp = HistoryPath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Copy(tmp, HistoryPath, true);
            try { File.Delete(tmp); } catch { }
        }

        private static void ReadNewLines(List<Account> accounts, List<Route> routes)
        {
            if (!File.Exists(LogPath)) return;
            FileInfo fi = new FileInfo(LogPath);
            long len = fi.Length;
            long cursor = (_file.cursor != null) ? _file.cursor.length : 0;
            if (_file.cursor == null)
                _file.cursor = new AccessCursor();
            if (!string.Equals(_file.cursor.path, LogPath, StringComparison.OrdinalIgnoreCase))
                _file.cursor.path = LogPath;
            if (cursor > len)
                cursor = 0;
            if (len <= cursor) return;

            using (FileStream fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                fs.Seek(cursor, SeekOrigin.Begin);
                using (StreamReader reader = new StreamReader(fs, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        AccessRecord rec = ParseLine(line, accounts, routes);
                        if (rec == null) continue;
                        if (rec.TimeValue < _clearedAfter) continue;
                        _file.records.Add(rec);
                    }
                    cursor = fs.Position;
                }
            }
            if (_file.cursor == null) _file.cursor = new AccessCursor();
            _file.cursor.path = LogPath;
            _file.cursor.length = cursor;
            if (_file.records.Count > MaxHistory)
                _file.records.RemoveRange(0, _file.records.Count - MaxHistory);
        }

        public static AccessRecord ParseLine(string line, List<Account> accounts, List<Route> routes)
        {
            if (string.IsNullOrEmpty(line)) return null;
            Match m = LineRe.Match(line);
            if (!m.Success) return null;
            AccessRecord rec = new AccessRecord();
            rec.TimeValue = ParseTime(m.Groups["t"].Value);
            rec.time = rec.TimeValue.ToString("yyyy-MM-dd HH:mm:ss");
            rec.srcIp = HostFromEndpoint(m.Groups["src"].Value);
            rec.network = m.Groups["net"].Value;
            string target;
            int port;
            SplitHostPort(m.Groups["dest"].Value, out target, out port);
            rec.target = target;
            rec.port = port;
            rec.inbound = InboundFromVia(m.Groups["via"].Value);
            rec.route = RouteName(rec.inbound, routes);
            rec.email = m.Groups["email"].Success ? m.Groups["email"].Value.Trim() : "";
            ResolveAccount(rec, accounts);
            if (string.IsNullOrEmpty(rec.target)) return null;
            return rec;
        }

        private static void ResolveAccount(AccessRecord rec, List<Account> accounts)
        {
            if (accounts == null) return;
            string email = rec.email ?? "";
            string uuid = null;
            int at = email.IndexOf("@xray.local", StringComparison.OrdinalIgnoreCase);
            if (at > 0) uuid = email.Substring(0, at);
            for (int i = 0; i < accounts.Count; i++)
            {
                Account a = accounts[i];
                if (!string.IsNullOrEmpty(uuid) && string.Equals(a.Id, uuid, StringComparison.OrdinalIgnoreCase))
                {
                    rec.accountId = a.Id;
                    rec.accountName = a.Name;
                    return;
                }
                if (!string.IsNullOrEmpty(email) && string.Equals(a.Name, email, StringComparison.OrdinalIgnoreCase))
                {
                    rec.accountId = a.Id;
                    rec.accountName = a.Name;
                    return;
                }
                if (!string.IsNullOrEmpty(email) && string.Equals(a.Id, email, StringComparison.OrdinalIgnoreCase))
                {
                    rec.accountId = a.Id;
                    rec.accountName = a.Name;
                    return;
                }
            }
            rec.accountName = string.IsNullOrEmpty(email) ? "未知" : email;
        }

        public static string RouteName(string inbound, List<Route> routes)
        {
            if (string.Equals(inbound, "vless-in", StringComparison.OrdinalIgnoreCase))
                return "跟随本机规则";
            if (routes != null && !string.IsNullOrEmpty(inbound) && inbound.StartsWith("vless-", StringComparison.OrdinalIgnoreCase))
            {
                string id = inbound.Substring(6);
                for (int i = 0; i < routes.Count; i++)
                {
                    if (string.Equals(routes[i].Id, id, StringComparison.OrdinalIgnoreCase))
                        return routes[i].Name;
                }
            }
            return string.IsNullOrEmpty(inbound) ? "-" : inbound;
        }

        private static string InboundFromVia(string via)
        {
            if (string.IsNullOrEmpty(via)) return "";
            string s = via.Trim();
            int cut = s.IndexOf("->", StringComparison.Ordinal);
            if (cut < 0) cut = s.IndexOf(">>", StringComparison.Ordinal);
            if (cut >= 0) s = s.Substring(0, cut);
            s = s.Trim();
            int sp = s.IndexOf(' ');
            if (sp > 0) s = s.Substring(0, sp);
            return s;
        }

        private static string HostFromEndpoint(string ep)
        {
            if (string.IsNullOrEmpty(ep)) return "";
            if (ep.StartsWith("["))
            {
                int end = ep.IndexOf(']');
                if (end > 1) return ep.Substring(1, end - 1);
            }
            int c = ep.LastIndexOf(':');
            if (c > 0) return ep.Substring(0, c);
            return ep;
        }

        private static void SplitHostPort(string dest, out string host, out int port)
        {
            host = dest ?? "";
            port = 0;
            if (string.IsNullOrEmpty(dest)) return;
            if (dest.StartsWith("["))
            {
                int end = dest.IndexOf(']');
                if (end > 1)
                {
                    host = dest.Substring(1, end - 1);
                    if (end + 2 < dest.Length)
                        int.TryParse(dest.Substring(end + 2), out port);
                }
                return;
            }
            int c = dest.LastIndexOf(':');
            if (c > 0)
            {
                host = dest.Substring(0, c);
                int.TryParse(dest.Substring(c + 1), out port);
            }
        }

        public static DateTime ParseTime(string s)
        {
            if (string.IsNullOrEmpty(s)) return DateTime.MinValue;
            DateTime t;
            string[] formats = new string[] {
                "yyyy/MM/dd HH:mm:ss.FFFFFF",
                "yyyy/MM/dd HH:mm:ss",
                "yyyy-MM-dd HH:mm:ss",
                "yyyy-MM-ddTHH:mm:ss"
            };
            if (DateTime.TryParseExact(s, formats, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out t))
                return t;
            if (DateTime.TryParse(s, out t)) return t;
            return DateTime.MinValue;
        }

        public static string FormatLastSeen(DateTime t)
        {
            if (t <= DateTime.MinValue) return "尚未出现";
            if (t.Date == DateTime.Today)
                return "今天 " + t.ToString("HH:mm:ss");
            return t.ToString("MM-dd HH:mm:ss");
        }

        private static void RotateIfNeeded()
        {
            try
            {
                if (!File.Exists(LogPath)) return;
                FileInfo fi = new FileInfo(LogPath);
                if (fi.Length < MaxLogBytes) return;
                string archive = Path.Combine(XrayService.InstallDir,
                    "access-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
                try
                {
                    File.Move(LogPath, archive);
                }
                catch
                {
                    File.Copy(LogPath, archive, true);
                }
                RestartLogger();
                if (_file.cursor == null) _file.cursor = new AccessCursor();
                _file.cursor.path = LogPath;
                _file.cursor.length = File.Exists(LogPath) ? new FileInfo(LogPath).Length : 0;
                TrimArchives();
            }
            catch
            {
            }
        }

        private static void RestartLogger()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = XrayService.XrayExe;
                psi.Arguments = "api restartlogger --server=" + AppConstants.ApiListen + ":" + AppConstants.ApiPort;
                psi.WorkingDirectory = XrayService.InstallDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return;
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit(4000);
                }
            }
            catch
            {
            }
        }

        private static void TrimArchives()
        {
            try
            {
                string[] files = Directory.GetFiles(XrayService.InstallDir, "access-*.log");
                if (files.Length <= MaxArchives) return;
                Array.Sort(files);
                int drop = files.Length - MaxArchives;
                for (int i = 0; i < drop; i++)
                {
                    try { File.Delete(files[i]); } catch { }
                }
            }
            catch
            {
            }
        }
    }
}
