using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace XrayManager
{
    internal class TrafficCounters
    {
        public long uplink { get; set; }
        public long downlink { get; set; }
        public long lastUp { get; set; }
        public long lastDown { get; set; }
        public long sessionBaseUp { get; set; }
        public long sessionBaseDown { get; set; }
    }

    internal class TrafficFile
    {
        public int version { get; set; }
        public string updated { get; set; }
        public Dictionary<string, TrafficCounters> users { get; set; }
        public Dictionary<string, TrafficCounters> inbounds { get; set; }
    }

    internal class TrafficRow
    {
        public string Key;
        public string Name;
        public long Up;
        public long Down;
        public long SessionUp;
        public long SessionDown;

        public long Total
        {
            get { return Up + Down; }
        }

        public long SessionTotal
        {
            get { return SessionUp + SessionDown; }
        }
    }

    internal class TrafficSnapshot
    {
        public bool ApiOk;
        public string Message;
        public DateTime Time;
        public List<TrafficRow> Users = new List<TrafficRow>();
        public List<TrafficRow> Inbounds = new List<TrafficRow>();
        public long UserTotal;
        public long InboundTotal;
        public long UserSession;
        public long InboundSession;
    }

    internal static class TrafficStore
    {
        public static string FilePath
        {
            get { return Path.Combine(XrayService.InstallDir, "traffic-stats.json"); }
        }

        public static string UserEmail(string uuid)
        {
            if (string.IsNullOrEmpty(uuid)) return "unknown@xray.local";
            return uuid.Trim().ToLowerInvariant() + "@xray.local";
        }

        public static string FormatBytes(long n)
        {
            if (n < 0) n = 0;
            if (n < 1024) return n.ToString() + " B";
            double kb = n / 1024.0;
            if (n < 1024L * 1024L) return kb.ToString("0.0") + " KB";
            double mb = n / (1024.0 * 1024.0);
            if (n < 1024L * 1024L * 1024L) return mb.ToString(mb >= 10 ? "0.0" : "0.00") + " MB";
            double gb = n / (1024.0 * 1024.0 * 1024.0);
            if (n < 1024L * 1024L * 1024L * 1024L) return gb.ToString(gb >= 10 ? "0.0" : "0.00") + " GB";
            double tb = n / (1024.0 * 1024.0 * 1024.0 * 1024.0);
            return tb.ToString("0.00") + " TB";
        }

        public static TrafficFile Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    string json = File.ReadAllText(FilePath, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    TrafficFile f = ser.Deserialize<TrafficFile>(json);
                    if (f != null)
                    {
                        if (f.users == null) f.users = new Dictionary<string, TrafficCounters>();
                        if (f.inbounds == null) f.inbounds = new Dictionary<string, TrafficCounters>();
                        return f;
                    }
                }
            }
            catch
            {
            }
            TrafficFile fresh = new TrafficFile();
            fresh.version = 1;
            fresh.users = new Dictionary<string, TrafficCounters>();
            fresh.inbounds = new Dictionary<string, TrafficCounters>();
            return fresh;
        }

        public static void Save(TrafficFile file)
        {
            if (file == null) return;
            file.version = 1;
            file.updated = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
            JavaScriptSerializer ser = new JavaScriptSerializer();
            string json = ser.Serialize(file);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Copy(tmp, FilePath, true);
            try { File.Delete(tmp); } catch { }
        }

        public static void Reset(TrafficFile file, Dictionary<string, long> current)
        {
            if (file.users == null) file.users = new Dictionary<string, TrafficCounters>();
            if (file.inbounds == null) file.inbounds = new Dictionary<string, TrafficCounters>();
            ResetMap(file.users, "user:", current);
            ResetMap(file.inbounds, "inbound:", current);
            Save(file);
        }

        private static void ResetMap(Dictionary<string, TrafficCounters> map, string prefix, Dictionary<string, long> current)
        {
            foreach (KeyValuePair<string, TrafficCounters> kv in map)
            {
                TrafficCounters c = kv.Value;
                if (c == null) continue;
                c.uplink = 0;
                c.downlink = 0;
                long up = Get(current, prefix + kv.Key + ":up");
                long down = Get(current, prefix + kv.Key + ":down");
                c.lastUp = up;
                c.lastDown = down;
                c.sessionBaseUp = up;
                c.sessionBaseDown = down;
            }
        }

        public static void ApplyCurrent(TrafficFile file, Dictionary<string, long> current, string key, bool isUser)
        {
            Dictionary<string, TrafficCounters> map = isUser ? file.users : file.inbounds;
            string prefix = isUser ? "user:" : "inbound:";
            TrafficCounters c;
            if (!map.TryGetValue(key, out c) || c == null)
            {
                c = new TrafficCounters();
                map[key] = c;
            }
            long up = Get(current, prefix + key + ":up");
            long down = Get(current, prefix + key + ":down");
            Accumulate(c, true, up);
            Accumulate(c, false, down);
        }

        private static void Accumulate(TrafficCounters c, bool up, long now)
        {
            long last = up ? c.lastUp : c.lastDown;
            long delta;
            if (now < last)
            {
                // Xray restarted (counters reset).
                delta = now;
                if (up) c.sessionBaseUp = 0;
                else c.sessionBaseDown = 0;
            }
            else
            {
                delta = now - last;
            }
            if (delta < 0) delta = 0;
            if (up)
            {
                c.uplink += delta;
                c.lastUp = now;
            }
            else
            {
                c.downlink += delta;
                c.lastDown = now;
            }
        }

        public static long SessionValue(TrafficCounters c, bool up, long now)
        {
            if (c == null) return now < 0 ? 0 : now;
            long bas = up ? c.sessionBaseUp : c.sessionBaseDown;
            if (now < bas) return now < 0 ? 0 : now;
            return now - bas;
        }

        public static long Get(Dictionary<string, long> map, string key)
        {
            long v;
            if (map != null && map.TryGetValue(key, out v))
                return v;
            return 0;
        }
    }

    internal static class TrafficApi
    {
        public static Dictionary<string, long> Query()
        {
            Dictionary<string, long> map = new Dictionary<string, long>();
            string output;
            string error;
            int code = RunStatsQuery(out output, out error);
            if (code != 0 && string.IsNullOrEmpty(output))
                throw new InvalidOperationException(string.IsNullOrEmpty(error) ? ("统计查询失败，退出码 " + code) : error);
            Parse(output ?? "", map);
            return map;
        }

        public static bool TryQuery(out Dictionary<string, long> map, out string error)
        {
            map = new Dictionary<string, long>();
            try
            {
                if (!XrayService.IsXrayRunning() || !XrayService.IsApiListening())
                {
                    error = XrayService.IsXrayRunning() ? "统计 API 未在监听。请确认 Xray 已按新配置启动。" : "Xray 未运行，显示的是已保存的累计值。";
                    return false;
                }
                map = Query();
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static int RunStatsQuery(out string output, out string error)
        {
            output = "";
            error = "";
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = XrayService.XrayExe;
            psi.Arguments = "api statsquery --server=" + AppConstants.ApiListen + ":" + AppConstants.ApiPort;
            psi.WorkingDirectory = XrayService.InstallDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            using (Process p = Process.Start(psi))
            {
                if (p == null)
                    throw new InvalidOperationException("无法启动 xray api");
                StringBuilder so = new StringBuilder();
                StringBuilder se = new StringBuilder();
                p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data != null) so.AppendLine(e.Data);
                };
                p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data != null) se.AppendLine(e.Data);
                };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(5000))
                {
                    try { p.Kill(); } catch { }
                    throw new InvalidOperationException("查询统计超时");
                }
                output = so.ToString();
                error = se.ToString();
                return p.ExitCode;
            }
        }

        public static void Parse(string json, Dictionary<string, long> map)
        {
            if (string.IsNullOrEmpty(json) || map == null) return;
            int i = 0;
            while (true)
            {
                int nameAt = json.IndexOf("\"name\"", i, StringComparison.Ordinal);
                if (nameAt < 0) break;
                int objEnd = json.IndexOf('}', nameAt);
                if (objEnd < 0) objEnd = json.Length;
                string name = ExtractJsonString(json, json.IndexOf(':', nameAt) + 1);
                i = nameAt + 6;
                if (name == null) continue;
                int valAt = json.IndexOf("\"value\"", nameAt, objEnd - nameAt, StringComparison.Ordinal);
                long value = 0;
                if (valAt >= 0)
                    value = ExtractJsonNumber(json, json.IndexOf(':', valAt) + 1);
                AddStat(map, name, value);
            }
        }

        private static void AddStat(Dictionary<string, long> map, string name, long value)
        {
            if (string.IsNullOrEmpty(name)) return;
            string[] parts = name.Split(new string[] { ">>>" }, StringSplitOptions.None);
            if (parts.Length < 4) return;
            if (!string.Equals(parts[2], "traffic", StringComparison.OrdinalIgnoreCase)) return;
            string kind = parts[0];
            string id = parts[1];
            string dir = parts[3].ToLowerInvariant();
            string key = null;
            if (string.Equals(kind, "user", StringComparison.OrdinalIgnoreCase))
            {
                string uuid = id;
                int at = id.IndexOf('@');
                if (at > 0) uuid = id.Substring(0, at);
                key = "user:" + uuid.ToLowerInvariant() + (dir.IndexOf("up") >= 0 ? ":up" : ":down");
            }
            else if (string.Equals(kind, "inbound", StringComparison.OrdinalIgnoreCase))
            {
                key = "inbound:" + id + (dir.IndexOf("up") >= 0 ? ":up" : ":down");
            }
            if (key != null) map[key] = value;
        }

        private static string ExtractJsonString(string json, int start)
        {
            if (start < 0) return null;
            int i = start;
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            if (i >= json.Length || json[i] != '"') return null;
            i++;
            StringBuilder sb = new StringBuilder();
            while (i < json.Length)
            {
                char c = json[i++];
                if (c == '\\' && i < json.Length)
                {
                    sb.Append(json[i++]);
                    continue;
                }
                if (c == '"') break;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static long ExtractJsonNumber(string json, int start)
        {
            if (start < 0) return 0;
            int i = start;
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            if (i < json.Length && json[i] == '"')
            {
                i++;
                int j = i;
                while (j < json.Length && json[j] != '"') j++;
                long v;
                long.TryParse(json.Substring(i, j - i), out v);
                return v;
            }
            int k = i;
            if (k < json.Length && (json[k] == '-' || json[k] == '+')) k++;
            while (k < json.Length && char.IsDigit(json[k])) k++;
            long n = 0;
            long.TryParse(json.Substring(i, k - i), out n);
            return n;
        }
    }

    internal static class TrafficService
    {
        private static readonly object Gate = new object();
        private static TrafficFile _file;

        public static TrafficSnapshot Refresh(List<Account> accounts, List<Route> routes)
        {
            lock (Gate)
            {
                if (_file == null) _file = TrafficStore.Load();
                Dictionary<string, long> current;
                string err;
                bool ok = TrafficApi.TryQuery(out current, out err);
                if (!ok && current == null) current = new Dictionary<string, long>();

                if (ok)
                {
                    if (accounts != null)
                    {
                        for (int i = 0; i < accounts.Count; i++)
                            TrafficStore.ApplyCurrent(_file, current, accounts[i].Id.ToLowerInvariant(), true);
                    }
                    ApplyInbound(_file, current, "vless-in");
                    if (routes != null)
                    {
                        for (int i = 0; i < routes.Count; i++)
                            ApplyInbound(_file, current, "vless-" + routes[i].Id);
                    }
                    try { TrafficStore.Save(_file); }
                    catch { }
                }

                TrafficSnapshot snap = new TrafficSnapshot();
                snap.ApiOk = ok;
                snap.Message = err ?? "";
                snap.Time = DateTime.Now;
                if (accounts != null)
                {
                    for (int i = 0; i < accounts.Count; i++)
                    {
                        Account a = accounts[i];
                        string key = a.Id.ToLowerInvariant();
                        TrafficRow row = BuildRow(key, a.Name, true, current);
                        snap.Users.Add(row);
                        snap.UserTotal += row.Total;
                        snap.UserSession += row.SessionTotal;
                    }
                }
                snap.Inbounds.Add(BuildRow("vless-in", "跟随本机规则 (38443)", false, current));
                if (routes != null)
                {
                    for (int i = 0; i < routes.Count; i++)
                    {
                        Route r = routes[i];
                        string label = r.Name + " (" + r.Port + ")";
                        snap.Inbounds.Add(BuildRow("vless-" + r.Id, label, false, current));
                    }
                }
                for (int i = 0; i < snap.Inbounds.Count; i++)
                {
                    snap.InboundTotal += snap.Inbounds[i].Total;
                    snap.InboundSession += snap.Inbounds[i].SessionTotal;
                }
                return snap;
            }
        }

        public static void Clear(List<Account> accounts, List<Route> routes)
        {
            lock (Gate)
            {
                if (_file == null) _file = TrafficStore.Load();
                Dictionary<string, long> current;
                string err;
                TrafficApi.TryQuery(out current, out err);
                if (current == null) current = new Dictionary<string, long>();
                // Ensure keys exist so reset applies to all displayed rows.
                if (accounts != null)
                {
                    for (int i = 0; i < accounts.Count; i++)
                        TrafficStore.ApplyCurrent(_file, current, accounts[i].Id.ToLowerInvariant(), true);
                }
                ApplyInbound(_file, current, "vless-in");
                if (routes != null)
                {
                    for (int i = 0; i < routes.Count; i++)
                        ApplyInbound(_file, current, "vless-" + routes[i].Id);
                }
                TrafficStore.Reset(_file, current);
            }
        }

        private static void ApplyInbound(TrafficFile file, Dictionary<string, long> current, string tag)
        {
            TrafficStore.ApplyCurrent(file, current, tag, false);
        }

        private static TrafficRow BuildRow(string key, string name, bool isUser, Dictionary<string, long> current)
        {
            Dictionary<string, TrafficCounters> map = isUser ? _file.users : _file.inbounds;
            TrafficCounters c;
            if (!map.TryGetValue(key, out c) || c == null)
                c = new TrafficCounters();
            string prefix = isUser ? "user:" : "inbound:";
            string upKey = prefix + key + ":up";
            string downKey = prefix + key + ":down";
            long nowUp = (current != null && current.ContainsKey(upKey)) ? current[upKey] : c.lastUp;
            long nowDown = (current != null && current.ContainsKey(downKey)) ? current[downKey] : c.lastDown;
            TrafficRow row = new TrafficRow();
            row.Key = key;
            row.Name = name;
            row.Up = c.uplink;
            row.Down = c.downlink;
            row.SessionUp = TrafficStore.SessionValue(c, true, nowUp);
            row.SessionDown = TrafficStore.SessionValue(c, false, nowDown);
            return row;
        }
    }
}
