using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Drawing.Imaging;
using QRCoder;

namespace XrayManager
{
    internal static class Native
    {
        public const int SW_RESTORE = 9;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        public static void TryBringExistingToFront()
        {
            IntPtr h = FindWindow(null, AppConstants.WindowTitle);
            if (h != IntPtr.Zero)
            {
                if (IsIconic(h))
                    ShowWindow(h, SW_RESTORE);
                SetForegroundWindow(h);
            }
        }
    }

    internal static class AppConstants
    {
        public const string WindowTitle = "V2Ray 管理";
        public const string MutexName = @"Local\XrayManager";
        public const int ListenPort = 38443;
        public const string DefaultUuid = "d1cbb185-839d-4334-9a4e-6870056e7193";
        public const string DefaultName = "默认";
        public const string FallbackLanIp = "192.168.1.1";
        public const int ApiPort = 18443;
        public const string ApiListen = "127.0.0.1";
    }

    internal class Account
    {
        public string Id;
        public string Name;
        public bool Enabled;
        public string Created;

        public Account Clone()
        {
            Account a = new Account();
            a.Id = this.Id;
            a.Name = this.Name;
            a.Enabled = this.Enabled;
            a.Created = this.Created;
            return a;
        }
    }

    internal class AccountFile
    {
        public int version { get; set; }
        public List<AccountRecord> accounts { get; set; }
    }

    internal class AccountRecord
    {
        public string id { get; set; }
        public string name { get; set; }
        public bool enabled { get; set; }
        public string created { get; set; }
    }

    internal static class JsonUtil
    {
        public static string Escape(string s)
        {
            if (s == null)
                return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\t') sb.Append("\\t");
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }

    internal static class AccountStore
    {
        public static string FilePath
        {
            get { return Path.Combine(XrayService.InstallDir, "accounts.json"); }
        }

        public static List<Account> Load()
        {
            List<Account> list = new List<Account>();
            if (File.Exists(FilePath))
            {
                try
                {
                    string json = File.ReadAllText(FilePath, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    AccountFile file = ser.Deserialize<AccountFile>(json);
                    if (file != null && file.accounts != null)
                    {
                        for (int i = 0; i < file.accounts.Count; i++)
                        {
                            AccountRecord r = file.accounts[i];
                            if (r == null || string.IsNullOrEmpty(r.id))
                                continue;
                            Account a = new Account();
                            a.Id = r.id.Trim();
                            a.Name = string.IsNullOrEmpty(r.name) ? "未命名" : r.name.Trim();
                            a.Enabled = r.enabled;
                            a.Created = r.created;
                            list.Add(a);
                        }
                    }
                }
                catch
                {
                }
            }

            EnsureDefault(list);
            return list;
        }

        public static void EnsureDefault(List<Account> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Id, AppConstants.DefaultUuid, StringComparison.OrdinalIgnoreCase))
                    return;
            }
            Account def = new Account();
            def.Id = AppConstants.DefaultUuid;
            def.Name = AppConstants.DefaultName;
            def.Enabled = true;
            def.Created = "2026-12-02T10:13:04";
            list.Insert(0, def);
        }

        public static void Save(List<Account> list)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\r\n  \"version\": 1,\r\n  \"accounts\": [\r\n");
            for (int i = 0; i < list.Count; i++)
            {
                Account a = list[i];
                if (i > 0)
                    sb.Append(",\r\n");
                sb.Append("    {\r\n");
                sb.Append("      \"id\": \"" + JsonUtil.Escape(a.Id) + "\",\r\n");
                sb.Append("      \"name\": \"" + JsonUtil.Escape(a.Name) + "\",\r\n");
                sb.Append("      \"enabled\": " + (a.Enabled ? "true" : "false") + ",\r\n");
                sb.Append("      \"created\": \"" + JsonUtil.Escape(a.Created ?? "") + "\"\r\n");
                sb.Append("    }");
            }
            sb.Append("\r\n  ]\r\n}\r\n");

            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(FilePath))
                File.Copy(FilePath, FilePath + ".bak", true);
            File.Copy(tmp, FilePath, true);
            File.Delete(tmp);
        }

        public static Account Find(List<Account> list, string id)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    return list[i];
            }
            return null;
        }
    }


    internal class Route
    {
        public string Id;
        public string Name;
        public int Port;
        public int Socks;
        public string Group;
        public bool Enabled;
    }

    internal static class RouteStore
    {
        public static string FilePath
        {
            get { return Path.Combine(XrayService.InstallDir, "routes.json"); }
        }

        public static List<Route> Defaults()
        {
            List<Route> list = new List<Route>();
            list.Add(Make("sg", "新加坡", 10081, 18081, "线路-新加坡", true));
            list.Add(Make("us", "美国", 10082, 18082, "线路-美国", true));
            list.Add(Make("hk", "香港", 10083, 18083, "线路-香港", true));
            list.Add(Make("jp", "日本", 10084, 18084, "线路-日本", true));
            list.Add(Make("auto", "自动选择", 10085, 18085, "自动选择", true));
            return list;
        }

        private static Route Make(string id, string name, int port, int socks, string group, bool enabled)
        {
            Route r = new Route();
            r.Id = id; r.Name = name; r.Port = port; r.Socks = socks; r.Group = group; r.Enabled = enabled;
            return r;
        }

        public static List<Route> Load()
        {
            if (!File.Exists(FilePath))
            {
                List<Route> fresh = Defaults();
                Save(fresh);
                return fresh;
            }
            try
            {
                string json = File.ReadAllText(FilePath, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                RouteFile file = ser.Deserialize<RouteFile>(json);
                List<Route> list = new List<Route>();
                if (file != null && file.routes != null)
                {
                    for (int i = 0; i < file.routes.Count; i++)
                    {
                        RouteRecord rec = file.routes[i];
                        if (rec == null || string.IsNullOrEmpty(rec.id)) continue;
                        Route r = new Route();
                        r.Id = rec.id;
                        r.Name = rec.name;
                        r.Port = rec.port;
                        r.Socks = rec.socks;
                        r.Group = rec.group;
                        r.Enabled = rec.enabled;
                        list.Add(r);
                    }
                }
                if (list.Count == 0) list = Defaults();
                return list;
            }
            catch
            {
                return Defaults();
            }
        }

        public static void Save(List<Route> list)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\r\n  \"version\": 1,\r\n  \"routes\": [\r\n");
            for (int i = 0; i < list.Count; i++)
            {
                Route r = list[i];
                if (i > 0) sb.Append(",\r\n");
                sb.Append("    {\r\n");
                sb.Append("      \"id\": \"" + JsonUtil.Escape(r.Id) + "\",\r\n");
                sb.Append("      \"name\": \"" + JsonUtil.Escape(r.Name) + "\",\r\n");
                sb.Append("      \"port\": " + r.Port + ",\r\n");
                sb.Append("      \"socks\": " + r.Socks + ",\r\n");
                sb.Append("      \"group\": \"" + JsonUtil.Escape(r.Group) + "\",\r\n");
                sb.Append("      \"enabled\": " + (r.Enabled ? "true" : "false") + "\r\n");
                sb.Append("    }");
            }
            sb.Append("\r\n  ]\r\n}\r\n");
            File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
        }
    }

    internal class RouteFile
    {
        public int version { get; set; }
        public List<RouteRecord> routes { get; set; }
    }

    internal class RouteRecord
    {
        public string id { get; set; }
        public string name { get; set; }
        public int port { get; set; }
        public int socks { get; set; }
        public string group { get; set; }
        public bool enabled { get; set; }
    }

    internal static class ConfigWriter
    {
        public static string ConfigPath
        {
            get { return XrayService.ConfigPath; }
        }

        public static string Build(List<Account> accounts)
        {
            List<Route> routes = RouteStore.Load();
            StringBuilder clients = new StringBuilder();
            int n = 0;
            for (int i = 0; i < accounts.Count; i++)
            {
                if (!accounts[i].Enabled)
                    continue;
                if (n > 0)
                    clients.Append(",\n");
                clients.Append("          {\n");
                clients.Append("            \"id\": \"" + JsonUtil.Escape(accounts[i].Id) + "\",\n");
                clients.Append("            \"level\": 0,\n");
                clients.Append("            \"email\": \"" + JsonUtil.Escape(TrafficStore.UserEmail(accounts[i].Id)) + "\"\n");
                clients.Append("          }");
                n++;
            }

            StringBuilder moreIn = new StringBuilder();
            StringBuilder moreOut = new StringBuilder();
            StringBuilder moreRule = new StringBuilder();
            for (int i = 0; i < routes.Count; i++)
            {
                Route r = routes[i];
                if (!r.Enabled) continue;
                string inTag = "vless-" + r.Id;
                string outTag = "clash-" + r.Id;
                moreIn.Append(",\n    {\n");
                moreIn.Append("      \"tag\": \"" + JsonUtil.Escape(inTag) + "\",\n");
                moreIn.Append("      \"listen\": \"0.0.0.0\",\n");
                moreIn.Append("      \"port\": " + r.Port + ",\n");
                moreIn.Append("      \"protocol\": \"vless\",\n");
                moreIn.Append("      \"settings\": {\n");
                moreIn.Append("        \"clients\": [\n");
                moreIn.Append(clients.ToString());
                moreIn.Append("\n        ],\n");
                moreIn.Append("        \"decryption\": \"none\"\n");
                moreIn.Append("      },\n");
                moreIn.Append("      \"streamSettings\": { \"network\": \"tcp\" },\n");
                moreIn.Append("      \"sniffing\": { \"enabled\": true, \"destOverride\": [\"http\", \"tls\", \"quic\"] }\n");
                moreIn.Append("    }");
                moreOut.Append("    {\n");
                moreOut.Append("      \"tag\": \"" + JsonUtil.Escape(outTag) + "\",\n");
                moreOut.Append("      \"protocol\": \"socks\",\n");
                moreOut.Append("      \"settings\": { \"servers\": [ { \"address\": \"127.0.0.1\", \"port\": " + r.Socks + " } ] }\n");
                moreOut.Append("    },\n");
                moreRule.Append("      { \"type\": \"field\", \"inboundTag\": [ \"" + JsonUtil.Escape(inTag) + "\" ], \"outboundTag\": \"" + JsonUtil.Escape(outTag) + "\" },\n");
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"stats\": {},\n");
            sb.Append("  \"api\": {\n");
            sb.Append("    \"tag\": \"api\",\n");
            sb.Append("    \"listen\": \"" + AppConstants.ApiListen + ":" + AppConstants.ApiPort + "\",\n");
            sb.Append("    \"services\": [ \"StatsService\" ]\n");
            sb.Append("  },\n");
            sb.Append("  \"policy\": {\n");
            sb.Append("    \"levels\": {\n");
            sb.Append("      \"0\": {\n");
            sb.Append("        \"statsUserUplink\": true,\n");
            sb.Append("        \"statsUserDownlink\": true\n");
            sb.Append("      }\n");
            sb.Append("    },\n");
            sb.Append("    \"system\": {\n");
            sb.Append("      \"statsInboundUplink\": true,\n");
            sb.Append("      \"statsInboundDownlink\": true\n");
            sb.Append("    }\n");
            sb.Append("  },\n");
            sb.Append("  \"log\": {\n");
            sb.Append("    \"loglevel\": \"warning\",\n");
            sb.Append("    \"access\": \"" + JsonUtil.Escape(Path.Combine(XrayService.InstallDir, "access.log")) + "\",\n");
            sb.Append("    \"error\": \"" + JsonUtil.Escape(Path.Combine(XrayService.InstallDir, "error.log")) + "\"\n");
            sb.Append("  },\n");
            sb.Append("  \"inbounds\": [\n");
            sb.Append("    {\n");
            sb.Append("      \"tag\": \"vless-in\",\n");
            sb.Append("      \"listen\": \"0.0.0.0\",\n");
            sb.Append("      \"port\": 38443,\n");
            sb.Append("      \"protocol\": \"vless\",\n");
            sb.Append("      \"settings\": {\n");
            sb.Append("        \"clients\": [\n");
            sb.Append(clients.ToString());
            sb.Append("\n        ],\n");
            sb.Append("        \"decryption\": \"none\"\n");
            sb.Append("      },\n");
            sb.Append("      \"streamSettings\": { \"network\": \"tcp\" },\n");
            sb.Append("      \"sniffing\": { \"enabled\": true, \"destOverride\": [\"http\", \"tls\", \"quic\"] }\n");
            sb.Append("    }");
            sb.Append(moreIn.ToString());
            sb.Append("\n  ],\n");
            sb.Append("  \"outbounds\": [\n");
            sb.Append(moreOut.ToString());
            sb.Append("    {\n");
            sb.Append("      \"tag\": \"clash-upstream\",\n");
            sb.Append("      \"protocol\": \"socks\",\n");
            sb.Append("      \"settings\": { \"servers\": [ { \"address\": \"127.0.0.1\", \"port\": 7897 } ] }\n");
            sb.Append("    },\n");
            sb.Append("    { \"tag\": \"direct\", \"protocol\": \"freedom\" },\n");
            sb.Append("    { \"tag\": \"block\", \"protocol\": \"blackhole\" }\n");
            sb.Append("  ],\n");
            sb.Append("  \"routing\": {\n");
            sb.Append("    \"domainStrategy\": \"AsIs\",\n");
            sb.Append("    \"rules\": [\n");
            sb.Append(moreRule.ToString());
            sb.Append("      { \"type\": \"field\", \"ip\": [\"geoip:private\"], \"outboundTag\": \"direct\" }\n");
            sb.Append("    ]\n");
            sb.Append("  }\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        public static bool ConfigContainsUuid(string uuid)
        {
            if (!File.Exists(ConfigPath))
                return false;
            string text = File.ReadAllText(ConfigPath, Encoding.UTF8);
            return text.IndexOf(uuid, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    internal class ApplyResult
    {
        public bool Ok;
        public string Message;
    }

    internal static class XrayService
    {
        public static string InstallDir
        {
            get
            {
                string dir = null;
                try
                {
                    dir = Path.GetDirectoryName(Application.ExecutablePath);
                }
                catch
                {
                }
                if (string.IsNullOrEmpty(dir))
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Xray");
                return dir;
            }
        }

        public static string XrayExe
        {
            get { return Path.Combine(InstallDir, "xray.exe"); }
        }

        public static string ConfigPath
        {
            get { return Path.Combine(InstallDir, "config.json"); }
        }

        public static bool IsXrayRunning()
        {
            Process[] procs = Process.GetProcessesByName("xray");
            bool any = procs.Length > 0;
            for (int i = 0; i < procs.Length; i++)
                procs[i].Dispose();
            return any;
        }

        public static bool IsClashRunning()
        {
            return HasProcess("clash-verge") || HasProcess("verge-mihomo");
        }

        private static bool HasProcess(string name)
        {
            Process[] procs = Process.GetProcessesByName(name);
            bool any = procs.Length > 0;
            for (int i = 0; i < procs.Length; i++)
                procs[i].Dispose();
            return any;
        }

        public static bool IsPortListening()
        {
            return IsTcpListening(AppConstants.ListenPort);
        }

        public static bool IsApiListening()
        {
            return IsLocalListening(AppConstants.ApiPort);
        }

        public static bool IsLocalListening(int port)
        {
            try
            {
                System.Net.Sockets.TcpClient c = new System.Net.Sockets.TcpClient();
                IAsyncResult ar = c.BeginConnect("127.0.0.1", port, null, null);
                bool ok = ar.AsyncWaitHandle.WaitOne(300);
                if (ok)
                {
                    try { c.EndConnect(ar); } catch { ok = false; }
                }
                try { c.Close(); } catch { }
                return ok;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsTcpListening(int port)
        {
            try
            {
                IPGlobalProperties props = IPGlobalProperties.GetIPGlobalProperties();
                IPEndPoint[] listeners = props.GetActiveTcpListeners();
                for (int i = 0; i < listeners.Length; i++)
                {
                    if (listeners[i].Port == port)
                        return true;
                }
            }
            catch
            {
            }
            return false;
        }

        public static bool IsTcpListeningOn(string ip, int port)
        {
            try
            {
                IPAddress addr;
                if (!IPAddress.TryParse(ip, out addr))
                    return false;
                IPGlobalProperties props = IPGlobalProperties.GetIPGlobalProperties();
                IPEndPoint[] listeners = props.GetActiveTcpListeners();
                for (int i = 0; i < listeners.Length; i++)
                {
                    if (listeners[i].Port == port && listeners[i].Address.Equals(addr))
                        return true;
                }
            }
            catch
            {
            }
            return false;
        }

        public static bool WaitForApi(int timeoutMs)
        {
            DateTime d = DateTime.Now.AddMilliseconds(timeoutMs);
            while (DateTime.Now < d)
            {
                if (IsApiListening()) return true;
                Thread.Sleep(200);
            }
            return IsApiListening();
        }

        public static string GetLanIPv4()
        {
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic.OperationalStatus != OperationalStatus.Up)
                        continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;
                    IPInterfaceProperties props = nic.GetIPProperties();
                    bool hasGateway = false;
                    foreach (GatewayIPAddressInformation g in props.GatewayAddresses)
                    {
                        if (g.Address != null && g.Address.AddressFamily == AddressFamily.InterNetwork
                            && !g.Address.Equals(IPAddress.Any))
                        {
                            hasGateway = true;
                            break;
                        }
                    }
                    if (!hasGateway)
                        continue;
                    foreach (UnicastIPAddressInformation ip in props.UnicastAddresses)
                    {
                        if (ip.Address.AddressFamily != AddressFamily.InterNetwork)
                            continue;
                        string s = ip.Address.ToString();
                        if (s.StartsWith("127.") || s.StartsWith("169.254."))
                            continue;
                        return s;
                    }
                }
            }
            catch
            {
            }
            return AppConstants.FallbackLanIp;
        }

        public static string BuildShareLink(string uuid, string remark)
        {
            return BuildShareLink(uuid, remark, AppConstants.ListenPort);
        }

        public static string BuildShareLink(string uuid, string remark, int port)
        {
            string ip = GetLanIPv4();
            string name = string.IsNullOrEmpty(remark) ? "V2Ray" : remark;
            return "vless://" + uuid + "@" + ip + ":" + port
                + "?encryption=none&security=none&type=tcp#" + Uri.EscapeDataString(name);
        }

        public static string BuildImportHint(Account acc)
        {
            string ip = GetLanIPv4();
            string link = BuildShareLink(acc.Id, acc.Name);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("把下面这一整行复制到 v2rayN：");
            sb.AppendLine("打开 v2rayN → 服务器 → 从剪贴板导入批量 URL");
            sb.AppendLine();
            sb.AppendLine(link);
            sb.AppendLine();
            sb.AppendLine("也可以手动添加 [VLESS] 服务器：");
            sb.AppendLine("地址：" + ip);
            sb.AppendLine("端口：38443");
            sb.AppendLine("UUID：" + acc.Id);
            sb.AppendLine("加密：none    传输：tcp    安全：none");
            sb.AppendLine("备注：" + acc.Name);
            return sb.ToString();
        }

        public static string Start()
        {
            if (IsXrayRunning())
                return "already";
            if (!File.Exists(XrayExe))
                return "missing-exe";
            if (!File.Exists(ConfigPath))
                return "missing-config";

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = XrayExe;
            psi.Arguments = "run -c \"" + ConfigPath + "\"";
            psi.WorkingDirectory = InstallDir;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            Process p = Process.Start(psi);
            if (p != null)
                p.Dispose();
            return "started";
        }

        public static string Stop()
        {
            Process[] procs = Process.GetProcessesByName("xray");
            if (procs.Length == 0)
                return "not-running";

            for (int i = 0; i < procs.Length; i++)
            {
                try
                {
                    procs[i].Kill();
                    procs[i].WaitForExit(5000);
                }
                catch
                {
                }
                finally
                {
                    procs[i].Dispose();
                }
            }
            return "stopped";
        }

        public static bool WaitFor(bool running, int timeoutMs)
        {
            DateTime until = DateTime.Now.AddMilliseconds(timeoutMs);
            while (DateTime.Now < until)
            {
                bool ok = running
                    ? (IsXrayRunning() && IsPortListening())
                    : (!IsXrayRunning() && !IsPortListening());
                if (ok)
                    return true;
                Thread.Sleep(200);
            }
            return running ? (IsXrayRunning() && IsPortListening()) : (!IsXrayRunning() && !IsPortListening());
        }

        public static string TestConfigFile(string path)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = XrayExe;
            psi.Arguments = "run -test -c \"" + path + "\"";
            psi.WorkingDirectory = InstallDir;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            Process p = Process.Start(psi);
            string output = "";
            if (p != null)
            {
                output = (p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd());
                p.WaitForExit(15000);
                int code = p.HasExited ? p.ExitCode : -1;
                if (!p.HasExited)
                {
                    try { p.Kill(); } catch { }
                    p.Dispose();
                    return "配置校验超时";
                }
                p.Dispose();
                if (code != 0)
                    return "配置校验失败：" + output.Trim();
            }
            return null;
        }

        public static ApplyResult ApplyAccounts(List<Account> accounts)
        {
            ApplyResult result = new ApplyResult();
            string cfg = ConfigPath;
            string tmp = Path.Combine(InstallDir, "config.apply.json");
            string bak = cfg + ".bak";
            bool wasRunning = IsXrayRunning();

            try
            {
                string json = ConfigWriter.Build(accounts);
                File.WriteAllText(tmp, json, new UTF8Encoding(false));

                JavaScriptSerializer ser = new JavaScriptSerializer();
                object parsed = ser.DeserializeObject(File.ReadAllText(tmp, Encoding.UTF8));
                if (parsed == null)
                {
                    result.Message = "生成的配置不是有效的 JSON。";
                    return result;
                }

                string testErr = TestConfigFile(tmp);
                if (testErr != null)
                {
                    result.Message = testErr;
                    return result;
                }

                if (File.Exists(cfg))
                    File.Copy(cfg, bak, true);
                File.Copy(tmp, cfg, true);
                File.Delete(tmp);

                if (wasRunning)
                {
                    Stop();
                    if (!WaitFor(false, 6000))
                    {
                        // still try start
                    }
                    Start();
                    if (!WaitFor(true, 8000))
                    {
                        if (File.Exists(bak))
                        {
                            File.Copy(bak, cfg, true);
                            Stop();
                            WaitFor(false, 4000);
                            Start();
                            WaitFor(true, 8000);
                        }
                        result.Message = "新配置已写入，但 Xray 重启后未能正常监听，已尝试回滚到上一份配置。";
                        return result;
                    }
                }

                result.Ok = true;
                result.Message = wasRunning ? "账号已更新，服务已重新加载。" : "账号已保存。启动 Xray 后生效。";
                return result;
            }
            catch (Exception ex)
            {
                try
                {
                    if (File.Exists(bak) && wasRunning)
                    {
                        File.Copy(bak, cfg, true);
                        if (!IsXrayRunning())
                        {
                            Start();
                            WaitFor(true, 8000);
                        }
                    }
                }
                catch
                {
                }
                result.Message = "保存失败：" + ex.Message + "。已尝试回滚。";
                return result;
            }
            finally
            {
                try
                {
                    if (File.Exists(tmp))
                        File.Delete(tmp);
                }
                catch
                {
                }
            }
        }
    }

    internal static class SelfTest
    {
        public static int RunAccess(string logPath, string outDir)
        {
            StringBuilder sb = new StringBuilder();
            int failures = 0;
            int clientPid = 0;
            DateTime testStart = DateTime.Now;
            try
            {
                if (!Directory.Exists(outDir))
                    Directory.CreateDirectory(outDir);
                sb.AppendLine("V2Ray 管理 访问监控自检  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                List<Account> accounts = AccountStore.Load();
                Account acc = AccountStore.Find(accounts, AppConstants.DefaultUuid);
                if (acc == null)
                {
                    sb.AppendLine("FAIL default account missing");
                    File.WriteAllText(logPath, sb.ToString() + "SELF_TEST_ACCESS_FAILED\n", Encoding.UTF8);
                    return 1;
                }
                List<Route> routes = RouteStore.Load();
                string cfg = File.Exists(XrayService.ConfigPath) ? File.ReadAllText(XrayService.ConfigPath, Encoding.UTF8) : "";
                bool need = cfg.IndexOf("\"quic\"", StringComparison.Ordinal) < 0
                    || cfg.IndexOf("access.log", StringComparison.OrdinalIgnoreCase) < 0
                    || cfg.IndexOf("destOverride", StringComparison.Ordinal) < 0;
                if (need)
                {
                    ApplyResult apply = XrayService.ApplyAccounts(accounts);
                    sb.AppendLine("Apply sniff/access config: ok=" + apply.Ok + " msg=" + apply.Message);
                    if (!apply.Ok) failures++;
                    if (!XrayService.WaitFor(true, 8000) || !XrayService.WaitForApi(8000))
                    {
                        sb.AppendLine("FAIL xray/api not up after apply");
                        failures++;
                    }
                }
                else
                    sb.AppendLine("Config already has sniffing and access log");

                cfg = File.ReadAllText(XrayService.ConfigPath, Encoding.UTF8);
                sb.AppendLine("access.log in config=" + (cfg.IndexOf("access.log", StringComparison.OrdinalIgnoreCase) >= 0));
                sb.AppendLine("sniff http/tls=" + (cfg.IndexOf("\"http\"", StringComparison.Ordinal) >= 0 && cfg.IndexOf("\"tls\"", StringComparison.Ordinal) >= 0));
                sb.AppendLine("sniff quic=" + (cfg.IndexOf("\"quic\"", StringComparison.Ordinal) >= 0));
                sb.AppendLine("API listen=" + XrayService.IsApiListening() + " LAN exposed=" + XrayService.IsTcpListeningOn(XrayService.GetLanIPv4(), AppConstants.ApiPort));
                if (XrayService.IsTcpListeningOn(XrayService.GetLanIPv4(), AppConstants.ApiPort)) failures++;
                if (cfg.IndexOf("0.0.0.0:" + AppConstants.ApiPort) >= 0) failures++;

                AccessService.Ingest(accounts, routes);
                int before = CountTarget(AccessService.GetRecords(acc.Id), "google");
                sb.AppendLine("History before google-like=" + before + " total=" + AccessService.GetRecords(null).Count);

                string clientCfg = Path.Combine(outDir, "vless-client.json");
                WriteClientConfig(clientCfg, AppConstants.DefaultUuid, 10081, 19890);
                clientPid = StartClient(clientCfg);
                sb.AppendLine("Client pid=" + clientPid + " socks=" + WaitPort(19890, 8000));
                if (!WaitPort(19890, 8000)) failures++;
                else
                {
                    int code; long bytes; string curlErr;
                    bool fetched = CurlViaSocks(19890, "https://www.google.com/", out code, out bytes, out curlErr);
                    sb.AppendLine("Google via SG: ok=" + fetched + " http=" + code + " bytes=" + bytes + " err=" + curlErr);
                    if (!fetched)
                    {
                        fetched = CurlViaSocks(19890, "https://www.gstatic.com/generate_204", out code, out bytes, out curlErr);
                        sb.AppendLine("gstatic via SG: ok=" + fetched + " http=" + code + " bytes=" + bytes + " err=" + curlErr);
                    }
                    if (!fetched) failures++;
                    Thread.Sleep(1200);
                }
                KillPid(clientPid); clientPid = 0;

                AccessService.Ingest(accounts, routes);
                List<AccessRecord> recs = AccessService.GetRecords(acc.Id);
                int after = CountTarget(recs, "google") + CountTarget(recs, "gstatic");
                AccessRecord hit = FindTargetSince(recs, testStart.AddSeconds(-5), "google");
                if (hit == null) hit = FindTargetSince(recs, testStart.AddSeconds(-5), "gstatic");
                sb.AppendLine("History after google/gstatic=" + after);
                if (hit != null)
                    sb.AppendLine("Hit target=" + hit.target + " route=" + hit.route + " src=" + hit.srcIp + " time=" + hit.time);
                else
                {
                    sb.AppendLine("FAIL no google/gstatic record after test");
                    failures++;
                }
                if (hit != null && hit.route != null && hit.route.IndexOf("新加坡") < 0)
                {
                    sb.AppendLine("WARN expected route 新加坡, got " + hit.route);
                }

                List<OnlineRow> online = AccessService.GetOnline(accounts, routes);
                OnlineRow me = null;
                for (int i = 0; i < online.Count; i++)
                {
                    if (string.Equals(online[i].AccountId, acc.Id, StringComparison.OrdinalIgnoreCase))
                        me = online[i];
                }
                bool seen = me != null && me.HasSeen && (DateTime.Now - me.LastSeen).TotalSeconds <= AccessService.OnlineWindowSeconds;
                sb.AppendLine("Default account onlineOrRecent=" + seen + " online=" + (me != null && me.Online) + " last=" + (me != null ? me.LastSeen.ToString("HH:mm:ss") : "null") + " src=" + (me != null ? me.SrcIp : "") + " route=" + (me != null ? me.Route : ""));
                if (!seen) failures++;

                int removed = AccessService.RemoveSince(testStart.AddSeconds(-5), "127.0.0.1");
                sb.AppendLine("Removed self-test records from 127.0.0.1: " + removed);
                sb.AppendLine("Accounts remain=" + AccountStore.Load().Count);
                sb.AppendLine("Xray running=" + XrayService.IsXrayRunning() + " api=" + XrayService.IsApiListening());
                sb.AppendLine(failures == 0 ? "SELF_TEST_ACCESS_OK" : "SELF_TEST_ACCESS_FAILED count=" + failures);
            }
            catch (Exception ex)
            {
                failures++;
                sb.AppendLine("EXCEPTION " + ex);
                sb.AppendLine("SELF_TEST_ACCESS_FAILED");
                try { if (!XrayService.IsXrayRunning()) XrayService.Start(); } catch { }
            }
            finally
            {
                KillPid(clientPid);
                try
                {
                    string leftover = Path.Combine(outDir, "vless-client.json");
                    if (File.Exists(leftover)) File.Delete(leftover);
                    leftover = Path.Combine(outDir, "curl.out");
                    if (File.Exists(leftover)) File.Delete(leftover);
                }
                catch { }
            }
            File.WriteAllText(logPath, sb.ToString(), Encoding.UTF8);
            return failures == 0 ? 0 : 1;
        }

        private static int CountTarget(List<AccessRecord> recs, string needle)
        {
            int n = 0;
            if (recs == null || string.IsNullOrEmpty(needle)) return 0;
            for (int i = 0; i < recs.Count; i++)
            {
                if (recs[i].target != null && recs[i].target.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    n++;
            }
            return n;
        }

        private static AccessRecord FindTargetSince(List<AccessRecord> recs, DateTime since, string needle)
        {
            if (recs == null) return null;
            for (int i = 0; i < recs.Count; i++)
            {
                AccessRecord r = recs[i];
                if (r.TimeValue < since) continue;
                if (r.target != null && r.target.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    return r;
            }
            return null;
        }

        public static int RunStats(string logPath, string outDir)
        {
            StringBuilder sb = new StringBuilder();
            int failures = 0;
            int clientPid = 0;
            string clientCfg = Path.Combine(outDir, "vless-client.json");
            try
            {
                if (!Directory.Exists(outDir))
                    Directory.CreateDirectory(outDir);
                sb.AppendLine("V2Ray 管理 流量统计自检  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                List<Account> accounts = AccountStore.Load();
                Account acc = AccountStore.Find(accounts, AppConstants.DefaultUuid);
                if (acc == null)
                {
                    sb.AppendLine("FAIL default account missing");
                    failures++;
                    sb.AppendLine("SELF_TEST_STATS_FAILED count=" + failures);
                    File.WriteAllText(logPath, sb.ToString(), Encoding.UTF8);
                    return 1;
                }
                List<Route> routes = RouteStore.Load();
                ApplyResult apply = XrayService.ApplyAccounts(accounts);
                sb.AppendLine("Apply stats config: ok=" + apply.Ok + " msg=" + apply.Message);
                if (!apply.Ok) failures++;
                bool apiUp = XrayService.WaitForApi(8000);
                sb.AppendLine("API 127.0.0.1:" + AppConstants.ApiPort + " listen=" + apiUp + " xray=" + XrayService.IsXrayRunning());
                if (!apiUp) failures++;
                // API must not listen on LAN
                bool lanApi = XrayService.IsTcpListeningOn(XrayService.GetLanIPv4(), AppConstants.ApiPort);
                sb.AppendLine("LAN API exposed=" + lanApi);
                if (lanApi) failures++;

                string cfg = File.ReadAllText(XrayService.ConfigPath, Encoding.UTF8);
                bool hasEmail = acc != null && cfg.IndexOf(TrafficStore.UserEmail(acc.Id), StringComparison.OrdinalIgnoreCase) >= 0;
                bool noNameEmail = acc != null && cfg.IndexOf("\"email\": \"" + acc.Name + "\"", StringComparison.Ordinal) < 0;
                sb.AppendLine("Stable email in config=" + hasEmail + " remark-email-absent=" + noNameEmail);
                if (!hasEmail) failures++;
                if (cfg.IndexOf("StatsService") < 0 || cfg.IndexOf("statsUserUplink") < 0 || cfg.IndexOf("statsInboundUplink") < 0)
                {
                    sb.AppendLine("FAIL stats fields missing");
                    failures++;
                }
                if (cfg.IndexOf("0.0.0.0:" + AppConstants.ApiPort) >= 0)
                {
                    sb.AppendLine("FAIL api bound to 0.0.0.0");
                    failures++;
                }

                TrafficSnapshot before = TrafficService.Refresh(accounts, routes);
                long beforeUser = FindRow(before.Users, acc != null ? acc.Name : "") != null ? FindRow(before.Users, acc.Name).Total : 0;
                long beforeSg = FindRow(before.Inbounds, "新加坡") != null ? FindRow(before.Inbounds, "新加坡").Total : 0;
                sb.AppendLine("Before userTotal=" + beforeUser + " sg=" + beforeSg);

                WriteClientConfig(clientCfg, AppConstants.DefaultUuid, 10081, 19890);
                clientPid = StartClient(clientCfg);
                sb.AppendLine("Client pid=" + clientPid);
                bool clientUp = WaitPort(19890, 8000);
                sb.AppendLine("Client socks 19890=" + clientUp);
                if (!clientUp) failures++;
                else
                {
                    int code; long bytes; string curlErr;
                    bool fetched = CurlViaSocks(19890, "https://www.google.com/", out code, out bytes, out curlErr);
                    sb.AppendLine("Google via SG: ok=" + fetched + " http=" + code + " bytes=" + bytes + " err=" + curlErr);
                    if (!fetched || bytes < 1)
                    {
                        bool fetched2 = CurlViaSocks(19890, "https://www.gstatic.com/generate_204", out code, out bytes, out curlErr);
                        sb.AppendLine("gstatic via SG: ok=" + fetched2 + " http=" + code + " bytes=" + bytes + " err=" + curlErr);
                        if (fetched2 && bytes >= 0 && (code == 204 || code == 200 || bytes > 0))
                            fetched = true;
                    }
                    if (!fetched) failures++;
                    Thread.Sleep(800);
                }
                KillPid(clientPid); clientPid = 0;

                TrafficSnapshot after = TrafficService.Refresh(accounts, routes);
                long afterUser = FindRow(after.Users, acc.Name) != null ? FindRow(after.Users, acc.Name).Total : 0;
                long afterSg = FindRow(after.Inbounds, "新加坡") != null ? FindRow(after.Inbounds, "新加坡").Total : 0;
                sb.AppendLine("After userTotal=" + afterUser + " sg=" + afterSg + " apiOk=" + after.ApiOk);
                bool incUser = afterUser > beforeUser;
                bool incSg = afterSg > beforeSg;
                sb.AppendLine("Increased user=" + incUser + " sg=" + incSg);
                if (!incUser || !incSg) failures++;

                long savedUser = afterUser;
                bool wasRunning = XrayService.IsXrayRunning();
                XrayService.Stop();
                XrayService.WaitFor(false, 8000);
                XrayService.Start();
                bool restored = XrayService.WaitFor(true, 8000) && XrayService.WaitForApi(8000);
                sb.AppendLine("Restart xray restored=" + restored);
                if (!restored) failures++;
                Thread.Sleep(500);
                TrafficSnapshot afterRe = TrafficService.Refresh(accounts, routes);
                long reUser = FindRow(afterRe.Users, acc.Name) != null ? FindRow(afterRe.Users, acc.Name).Total : 0;
                long reSg = FindRow(afterRe.Inbounds, "新加坡") != null ? FindRow(afterRe.Inbounds, "新加坡").Total : 0;
                sb.AppendLine("After restart user=" + reUser + " sg=" + reSg + " sessionUser=" + (FindRow(afterRe.Users, acc.Name) != null ? FindRow(afterRe.Users, acc.Name).SessionTotal : -1));
                if (reUser < savedUser)
                {
                    sb.AppendLine("FAIL cumulative dropped after restart");
                    failures++;
                }
                else
                    sb.AppendLine("Cumulative kept after restart");

                // cleanup leftover temp account if any (should not have been added)
                List<Account> afterAcc = AccountStore.Load();
                bool extra = false;
                for (int i = 0; i < afterAcc.Count; i++)
                {
                    // only remove leftover self-test accounts; keep any user-created ones
                    if (afterAcc[i].Name != null && afterAcc[i].Name.IndexOf("自检") >= 0)
                    {
                        afterAcc.RemoveAt(i);
                        i--;
                        extra = true;
                    }
                }
                if (extra)
                {
                    AccountStore.Save(afterAcc);
                    XrayService.ApplyAccounts(afterAcc);
                    sb.AppendLine("Removed leftover self-test account");
                }
                sb.AppendLine("Accounts remain=" + AccountStore.Load().Count);
                sb.AppendLine(failures == 0 ? "SELF_TEST_STATS_OK" : "SELF_TEST_STATS_FAILED count=" + failures);
            }
            catch (Exception ex)
            {
                failures++;
                sb.AppendLine("EXCEPTION " + ex);
                sb.AppendLine("SELF_TEST_STATS_FAILED");
                try { if (!XrayService.IsXrayRunning()) XrayService.Start(); } catch { }
            }
            finally
            {
                KillPid(clientPid);
            }
            File.WriteAllText(logPath, sb.ToString(), Encoding.UTF8);
            return failures == 0 ? 0 : 1;
        }

        private static TrafficRow FindRow(List<TrafficRow> rows, string namePrefix)
        {
            if (rows == null || string.IsNullOrEmpty(namePrefix)) return null;
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Name != null && rows[i].Name.StartsWith(namePrefix, StringComparison.Ordinal))
                    return rows[i];
            }
            return null;
        }

        private static void WriteClientConfig(string path, string uuid, int serverPort, int localPort)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\n  \"log\": { \"loglevel\": \"warning\" },\n");
            sb.Append("  \"inbounds\": [{ \"listen\": \"127.0.0.1\", \"port\": " + localPort + ", \"protocol\": \"socks\", \"settings\": { \"udp\": false }, \"tag\": \"socks-in\" }],\n");
            sb.Append("  \"outbounds\": [{\n");
            sb.Append("    \"protocol\": \"vless\",\n");
            sb.Append("    \"settings\": { \"vnext\": [{ \"address\": \"127.0.0.1\", \"port\": " + serverPort + ", \"users\": [{ \"id\": \"" + uuid + "\", \"encryption\": \"none\" }] }] },\n");
            sb.Append("    \"streamSettings\": { \"network\": \"tcp\", \"security\": \"none\" }\n");
            sb.Append("  }]\n}\n");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private static int StartClient(string cfg)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = XrayService.XrayExe;
            psi.Arguments = "run -c \"" + cfg + "\"";
            psi.WorkingDirectory = XrayService.InstallDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            Process p = Process.Start(psi);
            return p == null ? 0 : p.Id;
        }

        private static bool WaitPort(int port, int timeoutMs)
        {
            DateTime d = DateTime.Now.AddMilliseconds(timeoutMs);
            while (DateTime.Now < d)
            {
                if (XrayService.IsLocalListening(port)) return true;
                Thread.Sleep(200);
            }
            return false;
        }

        private static void KillPid(int pid)
        {
            if (pid <= 0) return;
            try
            {
                Process p = Process.GetProcessById(pid);
                if (p != null && !p.HasExited)
                {
                    p.Kill();
                    p.WaitForExit(4000);
                }
                if (p != null) p.Dispose();
            }
            catch { }
        }

        private static bool CurlViaSocks(int socksPort, string url, out int code, out long bytes, out string err)
        {
            code = 0; bytes = 0; err = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "curl.exe";
                psi.Arguments = "-sS -L --max-time 20 --connect-timeout 12 -o \"" + Path.Combine(XrayService.InstallDir, "stats-selftest", "curl.out") + "\" -w \"%{http_code} %{size_download}\" -x socks5h://127.0.0.1:" + socksPort + " \"" + url + "\"";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string so = p.StandardOutput.ReadToEnd();
                    string se = p.StandardError.ReadToEnd();
                    p.WaitForExit(25000);
                    err = se;
                    string[] parts = (so ?? "").Trim().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 1) int.TryParse(parts[0], out code);
                    if (parts.Length >= 2) long.TryParse(parts[1], out bytes);
                    if (bytes <= 0)
                    {
                        string outFile = Path.Combine(XrayService.InstallDir, "stats-selftest", "curl.out");
                        if (File.Exists(outFile))
                            bytes = new FileInfo(outFile).Length;
                    }
                    return p.ExitCode == 0 && (code == 200 || code == 204 || code == 301 || code == 302 || bytes > 0);
                }
            }
            catch (Exception ex)
            {
                err = ex.Message;
                return false;
            }
        }

        public static int RunClash(string logPath, string outDir)
        {
            StringBuilder sb = new StringBuilder();
            int failures = 0;
            ManualResetEvent ready = null;
            ManualResetEvent stop = null;
            Thread serverThread = null;
            try
            {
                if (!Directory.Exists(outDir))
                    Directory.CreateDirectory(outDir);
                sb.AppendLine("V2Ray 管理 Clash 配置自检  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("InstallDir=" + XrayService.InstallDir);
                string lan = XrayService.GetLanIPv4();
                sb.AppendLine("LanIP=" + lan);

                List<Account> accounts = AccountStore.Load();
                Account acc = AccountStore.Find(accounts, AppConstants.DefaultUuid);
                if (acc == null && accounts.Count > 0) acc = accounts[0];
                if (acc == null)
                {
                    sb.AppendLine("FAIL no account");
                    failures++;
                }
                List<Route> routes = RouteStore.Load();
                string yaml = acc == null ? "" : ClashConfig.Build(acc, routes, lan);
                string yamlPath = Path.Combine(outDir, "clash-default.yaml");
                File.WriteAllText(yamlPath, yaml, new UTF8Encoding(false));
                sb.AppendLine("Wrote " + yamlPath + " bytes=" + yaml.Length);

                if (acc != null)
                {
                    if (yaml.IndexOf("type: vless") < 0) { sb.AppendLine("FAIL missing type vless"); failures++; }
                    if (yaml.IndexOf("encryption: none") < 0) { sb.AppendLine("FAIL missing encryption"); failures++; }
                    if (yaml.IndexOf("network: tcp") < 0) { sb.AppendLine("FAIL missing network"); failures++; }
                    if (yaml.IndexOf("tls: false") < 0) { sb.AppendLine("FAIL missing tls false"); failures++; }
                    if (yaml.IndexOf("uuid: " + acc.Id) < 0) { sb.AppendLine("FAIL missing uuid"); failures++; }
                    if (yaml.IndexOf("server: " + lan) < 0) { sb.AppendLine("FAIL missing server"); failures++; }
                    if (yaml.IndexOf("name: " + ClashConfig.Quote(ClashConfig.GroupName)) < 0) { sb.AppendLine("FAIL missing group"); failures++; }
                    if (yaml.IndexOf("mode: rule") < 0) { sb.AppendLine("FAIL missing mode"); failures++; }
                    if (yaml.IndexOf("  - MATCH," + ClashConfig.GroupName) < 0) { sb.AppendLine("FAIL missing MATCH rule"); failures++; }
                    if (yaml.IndexOf("tun:") >= 0 || yaml.IndexOf("dns:") >= 0) { sb.AppendLine("FAIL unexpected tun/dns"); failures++; }

                    List<Route> enabled = ClashConfig.EnabledRoutes(routes);
                    if (enabled.Count < 1) { sb.AppendLine("FAIL no enabled routes"); failures++; }
                    int proxyCount = 0;
                    for (int i = 0; i < enabled.Count; i++)
                    {
                        Route r = enabled[i];
                        bool hasName = yaml.IndexOf("name: " + ClashConfig.Quote(r.Name)) >= 0;
                        bool hasPort = yaml.IndexOf("port: " + r.Port) >= 0;
                        sb.AppendLine("Route " + r.Name + " port=" + r.Port + " nameInYaml=" + hasName + " portInYaml=" + hasPort);
                        if (!hasName || !hasPort) failures++;
                        proxyCount++;
                    }
                    sb.AppendLine("Enabled proxies expected=" + proxyCount);

                    string[] banned = new string[] { "DIRECT", "REJECT", "PROXY", "GLOBAL" };
                    for (int b = 0; b < banned.Length; b++)
                    {
                        if (ContainsBannedName(yaml, banned[b]))
                        {
                            sb.AppendLine("FAIL banned name present: " + banned[b]);
                            failures++;
                        }
                    }

                    // in-process subscription fetch
                    int port = 19876;
                    for (int p = 0; p < 20; p++)
                    {
                        if (!XrayService.IsTcpListening(port)) break;
                        port++;
                    }
                    string secret = ClashSubStore.NewSecret();
                    ready = new ManualResetEvent(false);
                    stop = new ManualResetEvent(false);
                    int listenPort = port;
                    serverThread = new Thread(delegate()
                    {
                        try { ClashSubServer.RunInProcess(lan, listenPort, secret, ready, stop); }
                        catch (Exception ex) { sb.AppendLine("server thread: " + ex.Message); }
                    });
                    serverThread.IsBackground = true;
                    serverThread.Start();
                    if (!ready.WaitOne(4000))
                    {
                        sb.AppendLine("FAIL in-process server not ready");
                        failures++;
                    }
                    else
                    {
                        string url = ClashSubStore.BuildUrl(lan, listenPort, secret, acc.Id);
                        sb.AppendLine("Fetch " + url.Replace(secret, "<secret>"));
                        string fetched = HttpGet(url);
                        bool same = fetched != null && NormalizeNl(fetched) == NormalizeNl(yaml);
                        sb.AppendLine("Fetch bytes=" + (fetched == null ? -1 : fetched.Length) + " match=" + same);
                        if (!same) failures++;

                        string bad = "http://" + lan + ":" + listenPort + "/s/deadbeef/" + acc.Id + ".yaml";
                        string badBody = HttpGetAllowError(bad);
                        sb.AppendLine("Bad path body=" + (badBody == null ? "null" : badBody.Replace("\r", " ").Replace("\n", " ")));
                    }
                }

                sb.AppendLine(failures == 0 ? "SELF_TEST_CLASH_OK" : "SELF_TEST_CLASH_FAILED count=" + failures);
            }
            catch (Exception ex)
            {
                failures++;
                sb.AppendLine("EXCEPTION " + ex);
                sb.AppendLine("SELF_TEST_CLASH_FAILED");
            }
            finally
            {
                try { if (stop != null) stop.Set(); } catch { }
                try { if (serverThread != null && serverThread.IsAlive) serverThread.Join(2000); } catch { }
                try { if (ready != null) ready.Close(); } catch { }
                try { if (stop != null) stop.Close(); } catch { }
            }
            File.WriteAllText(logPath, sb.ToString(), Encoding.UTF8);
            return failures == 0 ? 0 : 1;
        }

        private static string NormalizeNl(string s)
        {
            return (s ?? "").Replace("\r\n", "\n").Replace("\r", "\n");
        }

        private static bool ContainsBannedName(string yaml, string name)
        {
            string[] patterns = new string[] {
                "- " + name, "- \"" + name + "\"", "name: " + name, "name: \"" + name + "\"", "," + name, name + ",", " " + name + "\n", " " + name + "\r"
            };
            string n = "\n" + yaml + "\n";
            for (int i = 0; i < patterns.Length; i++)
            {
                if (n.IndexOf(patterns[i], StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        private static string HttpGet(string url)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = 5000;
                req.ReadWriteTimeout = 5000;
                req.Proxy = null;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    using (Stream stream = resp.GetResponseStream())
                    using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        if (resp.StatusCode != HttpStatusCode.OK) return null;
                        return reader.ReadToEnd();
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        private static string HttpGetAllowError(string url)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = 5000;
                req.ReadWriteTimeout = 5000;
                req.Proxy = null;
                try
                {
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream stream = resp.GetResponseStream())
                    using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        return ((int)resp.StatusCode) + " " + reader.ReadToEnd();
                    }
                }
                catch (WebException wx)
                {
                    if (wx.Response != null)
                    {
                        using (Stream stream = wx.Response.GetResponseStream())
                        using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            HttpWebResponse r = wx.Response as HttpWebResponse;
                            int code = r == null ? 0 : (int)r.StatusCode;
                            return code + " " + reader.ReadToEnd();
                        }
                    }
                    return "err " + wx.Message;
                }
            }
            catch (Exception ex)
            {
                return "err " + ex.Message;
            }
        }

        public static int RunQr(string logPath, string outDir)
        {

            StringBuilder sb = new StringBuilder();
            int failures = 0;
            try
            {
                if (!Directory.Exists(outDir))
                    Directory.CreateDirectory(outDir);
                sb.AppendLine("V2Ray 管理 二维码自检  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("InstallDir=" + XrayService.InstallDir);
                sb.AppendLine("LanIP=" + XrayService.GetLanIPv4());
                sb.AppendLine("OutDir=" + outDir);

                List<Account> accounts = AccountStore.Load();
                Account acc = AccountStore.Find(accounts, AppConstants.DefaultUuid);
                if (acc == null && accounts.Count > 0) acc = accounts[0];
                if (acc == null)
                {
                    sb.AppendLine("FAIL no account");
                    failures++;
                }
                List<Route> routes = RouteStore.Load();
                int wrote = 0;
                StringBuilder manifest = new StringBuilder();
                if (acc != null)
                {
                    for (int i = 0; i < routes.Count; i++)
                    {
                        Route r = routes[i];
                        if (!r.Enabled) continue;
                        string link = XrayService.BuildShareLink(acc.Id, acc.Name + "-" + r.Name, r.Port);
                        bool lok = link.StartsWith("vless://") && link.IndexOf(acc.Id) >= 0
                            && link.IndexOf(":" + r.Port + "?") >= 0
                            && link.IndexOf("encryption=none") >= 0
                            && link.IndexOf("security=none") >= 0
                            && link.IndexOf("type=tcp") >= 0
                            && string.Equals(link, XrayService.BuildShareLink(acc.Id, acc.Name + "-" + r.Name, r.Port), StringComparison.Ordinal);
                        string file = Path.Combine(outDir, "qr-" + r.Id + ".png");
                        try
                        {
                            QrHelper.SavePng(link, file, 480);
                            FileInfo fi = new FileInfo(file);
                            sb.AppendLine("QR " + r.Name + " port=" + r.Port + " bytes=" + fi.Length + " linkOk=" + lok);
                            sb.AppendLine("  file=" + file);
                            sb.AppendLine("  link=" + link);
                            manifest.AppendLine(file + "	" + link);
                            if (!lok || fi.Length < 200) failures++;
                            else wrote++;
                        }
                        catch (Exception ex)
                        {
                            failures++;
                            sb.AppendLine("FAIL generate " + r.Name + " " + ex.Message);
                        }
                    }
                }
                File.WriteAllText(Path.Combine(outDir, "expected.txt"), manifest.ToString(), new UTF8Encoding(false));
                sb.AppendLine("Generated=" + wrote);
                if (wrote < 1)
                {
                    sb.AppendLine("FAIL need at least one QR");
                    failures++;
                }
                sb.AppendLine(failures == 0 ? "SELF_TEST_QR_OK" : "SELF_TEST_QR_FAILED count=" + failures);
            }
            catch (Exception ex)
            {
                failures++;
                sb.AppendLine("EXCEPTION " + ex);
                sb.AppendLine("SELF_TEST_QR_FAILED");
            }
            File.WriteAllText(logPath, sb.ToString(), Encoding.UTF8);
            return failures == 0 ? 0 : 1;
        }

        public static int Run(string logPath)
        {
            StringBuilder sb = new StringBuilder();
            int failures = 0;
            try
            {
                sb.AppendLine("V2Ray 管理 自检  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("InstallDir=" + XrayService.InstallDir);
                sb.AppendLine("LanIP=" + XrayService.GetLanIPv4());
                sb.AppendLine("Initial Xray=" + XrayService.IsXrayRunning() + " Listen=" + XrayService.IsPortListening() + " Clash=" + XrayService.IsClashRunning());

                bool wasRunning = XrayService.IsXrayRunning();
                List<Account> list = AccountStore.Load();
                AccountStore.Save(list);
                sb.AppendLine("Default present in store=" + (AccountStore.Find(list, AppConstants.DefaultUuid) != null));

                ApplyResult seed = XrayService.ApplyAccounts(list);
                sb.AppendLine("Seed apply: ok=" + seed.Ok + " msg=" + seed.Message);
                if (!seed.Ok) failures++;
                if (!ConfigWriter.ConfigContainsUuid(AppConstants.DefaultUuid))
                {
                    sb.AppendLine("FAIL default UUID missing after seed");
                    failures++;
                }

                Account test = new Account();
                test.Id = Guid.NewGuid().ToString();
                test.Name = "自检临时账号";
                test.Enabled = true;
                test.Created = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
                list.Add(test);
                AccountStore.Save(list);
                ApplyResult add = XrayService.ApplyAccounts(list);
                bool addOk = add.Ok && ConfigWriter.ConfigContainsUuid(test.Id) && XrayService.WaitFor(true, 8000);
                sb.AppendLine("Add account: ok=" + add.Ok + " inConfig=" + ConfigWriter.ConfigContainsUuid(test.Id) + " listen=" + XrayService.IsPortListening() + " msg=" + add.Message);
                if (!addOk) failures++;

                string link = XrayService.BuildShareLink(test.Id, test.Name);
                bool linkOk = link.StartsWith("vless://")
                    && link.IndexOf(test.Id) >= 0
                    && link.IndexOf(":38443?") >= 0
                    && link.IndexOf("encryption=none") >= 0
                    && link.IndexOf("security=none") >= 0
                    && link.IndexOf("type=tcp") >= 0
                    && link.IndexOf("#") >= 0;
                sb.AppendLine("Share link: " + link);
                sb.AppendLine("Share link format ok=" + linkOk);
                if (!linkOk) failures++;

                test.Enabled = false;
                AccountStore.Save(list);
                ApplyResult dis = XrayService.ApplyAccounts(list);
                bool disOk = dis.Ok && !ConfigWriter.ConfigContainsUuid(test.Id) && ConfigWriter.ConfigContainsUuid(AppConstants.DefaultUuid) && XrayService.IsPortListening();
                sb.AppendLine("Disable: ok=" + dis.Ok + " testRemoved=" + (!ConfigWriter.ConfigContainsUuid(test.Id)) + " defaultKept=" + ConfigWriter.ConfigContainsUuid(AppConstants.DefaultUuid) + " listen=" + XrayService.IsPortListening());
                if (!disOk) failures++;

                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(list[i].Id, test.Id, StringComparison.OrdinalIgnoreCase))
                        list.RemoveAt(i);
                }
                AccountStore.Save(list);
                ApplyResult del = XrayService.ApplyAccounts(list);
                bool delOk = del.Ok && !ConfigWriter.ConfigContainsUuid(test.Id) && ConfigWriter.ConfigContainsUuid(AppConstants.DefaultUuid) && XrayService.IsPortListening();
                sb.AppendLine("Delete: ok=" + del.Ok + " testRemoved=" + (!ConfigWriter.ConfigContainsUuid(test.Id)) + " defaultKept=" + ConfigWriter.ConfigContainsUuid(AppConstants.DefaultUuid) + " listen=" + XrayService.IsPortListening());
                if (!delOk) failures++;

                List<Route> routes = RouteStore.Load();
                int listenOk = 0;
                for (int i = 0; i < routes.Count; i++)
                {
                    if (!routes[i].Enabled) continue;
                    bool up = XrayService.IsTcpListening(routes[i].Port);
                    sb.AppendLine("Route " + routes[i].Name + " port=" + routes[i].Port + " listen=" + up);
                    if (up) listenOk++;
                    string lnk = XrayService.BuildShareLink(AppConstants.DefaultUuid, routes[i].Name, routes[i].Port);
                    bool lok = lnk.StartsWith("vless://") && lnk.IndexOf(":" + routes[i].Port + "?") >= 0
                        && lnk.IndexOf("encryption=none") >= 0 && lnk.IndexOf("security=none") >= 0 && lnk.IndexOf("type=tcp") >= 0;
                    sb.AppendLine("  link ok=" + lok);
                    if (!lok) failures++;
                }
                sb.AppendLine("Enabled route ports listening: " + listenOk);
                if (listenOk < 2)
                {
                    sb.AppendLine("FAIL need at least two route ports listening");
                    failures++;
                }

                if (wasRunning && !XrayService.IsXrayRunning())
                {
                    XrayService.Start();
                    bool restored = XrayService.WaitFor(true, 8000);
                    sb.AppendLine("Restore running=" + restored);
                    if (!restored) failures++;
                }

                sb.AppendLine("Final Xray=" + XrayService.IsXrayRunning() + " Listen=" + XrayService.IsPortListening() + " Clash=" + XrayService.IsClashRunning() + " DefaultInConfig=" + ConfigWriter.ConfigContainsUuid(AppConstants.DefaultUuid));
                sb.AppendLine(failures == 0 ? "SELF_TEST_OK" : "SELF_TEST_FAILED count=" + failures);
            }
            catch (Exception ex)
            {
                failures++;
                sb.AppendLine("EXCEPTION " + ex);
                sb.AppendLine("SELF_TEST_FAILED");
                try
                {
                    if (!XrayService.IsXrayRunning())
                        XrayService.Start();
                }
                catch
                {
                }
            }
            File.WriteAllText(logPath, sb.ToString(), Encoding.UTF8);
            return failures == 0 ? 0 : 1;
        }
    }

    internal class PromptForm : Form
    {
        private readonly TextBox _box;
        public string Value
        {
            get { return _box.Text.Trim(); }
        }

        public PromptForm(string title, string label, string initial)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(380, 160);
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9.75f);
            BackColor = Color.White;

            Label l = new Label();
            l.AutoSize = true;
            l.Text = label;
            l.Location = new Point(16, 16);
            Controls.Add(l);

            _box = new TextBox();
            _box.SetBounds(16, 44, 348, 28);
            _box.Text = initial ?? "";
            _box.MaxLength = 40;
            Controls.Add(_box);

            Button ok = new Button();
            ok.Text = "确定";
            ok.SetBounds(188, 110, 80, 32);
            ok.DialogResult = DialogResult.OK;
            ok.BackColor = Color.FromArgb(15, 81, 92);
            ok.ForeColor = Color.White;
            ok.FlatStyle = FlatStyle.Flat;
            ok.FlatAppearance.BorderSize = 0;
            Controls.Add(ok);

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.SetBounds(284, 110, 80, 32);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }
    }

    internal class QrShareItem
    {
        public string AccountName;
        public string RouteName;
        public string Link;

        public string Caption
        {
            get { return RouteName; }
        }

        public string SafeFileName
        {
            get
            {
                string raw = (AccountName ?? "account") + "-" + (RouteName ?? "route");
                char[] bad = Path.GetInvalidFileNameChars();
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < raw.Length; i++)
                {
                    char c = raw[i];
                    bool ok = true;
                    for (int j = 0; j < bad.Length; j++)
                    {
                        if (c == bad[j]) { ok = false; break; }
                    }
                    sb.Append(ok ? c : '_');
                }
                string name = sb.ToString().Trim();
                if (name.Length == 0) name = "vless";
                return name;
            }
        }
    }

    internal static class QrHelper
    {
        public static Bitmap Create(string content, int minSize)
        {
            if (string.IsNullOrEmpty(content))
                throw new ArgumentException("empty qr content");
            QRCodeGenerator gen = new QRCodeGenerator();
            try
            {
                // Q 级纠错更耐屏幕反光和取景抖动；内容是字节模式的 vless 链接。
                QRCodeData data = gen.CreateQrCode(content, QRCodeGenerator.ECCLevel.Q);
                try
                {
                    int modules = data.ModuleMatrix.Count;
                    int ppm = 12;
                    if (modules > 0 && modules * ppm < minSize)
                        ppm = (int)Math.Ceiling((double)minSize / modules);
                    if (ppm < 8) ppm = 8;
                    if (ppm > 20) ppm = 20;
                    QRCode qr = new QRCode(data);
                    return qr.GetGraphic(ppm, Color.Black, Color.White, true);
                }
                finally
                {
                    data.Dispose();
                }
            }
            finally
            {
                gen.Dispose();
            }
        }

        public static void SavePng(string content, string path, int minSize)
        {
            using (Bitmap bmp = Create(content, minSize))
            {
                bmp.Save(path, ImageFormat.Png);
            }
        }
    }

    internal class QrViewerForm : Form
    {
        private readonly List<QrShareItem> _items;
        private int _index;
        private readonly PictureBox _picture;
        private readonly Label _titleLabel;
        private readonly Label _hintLabel;
        private readonly TextBox _linkBox;
        private readonly Button _btnPrev;
        private readonly Button _btnNext;
        private readonly ListBox _list;
        private Bitmap _current;

        public QrViewerForm(List<QrShareItem> items, int startIndex)
        {
            if (items == null || items.Count == 0)
                throw new ArgumentException("items");
            _items = items;
            if (startIndex < 0 || startIndex >= items.Count) startIndex = 0;
            _index = startIndex;

            Text = "扫码导入";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = true;
            ShowInTaskbar = false;
            Font = new Font("Microsoft YaHei UI", 9.75f);
            BackColor = Color.White;

            bool many = items.Count > 1;
            int left = many ? 150 : 16;
            ClientSize = new Size(left + 520, 720);

            Label head = new Label();
            head.AutoSize = true;
            head.Text = "用手机打开 v2rayNG、Shadowrocket、Clash Meta 或 v2rayN 扫下面的码即可导入";
            head.ForeColor = Color.FromArgb(71, 85, 105);
            head.Location = new Point(left, 12);
            Controls.Add(head);

            _titleLabel = new Label();
            _titleLabel.SetBounds(left, 36, 500, 32);
            _titleLabel.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            _titleLabel.ForeColor = Color.FromArgb(15, 81, 92);
            _titleLabel.Text = "";
            Controls.Add(_titleLabel);

            _hintLabel = new Label();
            _hintLabel.SetBounds(left, 70, 500, 22);
            _hintLabel.ForeColor = Color.FromArgb(71, 85, 105);
            Controls.Add(_hintLabel);

            if (many)
            {
                Label listTitle = new Label();
                listTitle.AutoSize = true;
                listTitle.Text = "线路";
                listTitle.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
                listTitle.ForeColor = Color.FromArgb(100, 116, 139);
                listTitle.Location = new Point(16, 16);
                Controls.Add(listTitle);

                _list = new ListBox();
                _list.SetBounds(16, 40, 122, 580);
                _list.Font = new Font("Microsoft YaHei UI", 10f);
                for (int i = 0; i < items.Count; i++)
                    _list.Items.Add(items[i].RouteName);
                _list.SelectedIndexChanged += delegate
                {
                    if (_list.SelectedIndex >= 0 && _list.SelectedIndex != _index)
                        ShowIndex(_list.SelectedIndex);
                };
                Controls.Add(_list);
            }
            else
            {
                _list = null;
            }

            Panel frame = new Panel();
            frame.SetBounds(left, 100, 496, 496);
            frame.BackColor = Color.White;
            frame.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(frame);

            _picture = new PictureBox();
            _picture.SetBounds(8, 8, 478, 478);
            _picture.SizeMode = PictureBoxSizeMode.Zoom;
            _picture.BackColor = Color.White;
            frame.Controls.Add(_picture);

            _linkBox = new TextBox();
            _linkBox.SetBounds(left, 604, 496, 44);
            _linkBox.Multiline = true;
            _linkBox.ReadOnly = true;
            _linkBox.BorderStyle = BorderStyle.FixedSingle;
            _linkBox.BackColor = Color.FromArgb(248, 250, 252);
            _linkBox.Font = new Font("Consolas", 8.5f);
            Controls.Add(_linkBox);

            int by = 660;
            _btnPrev = MakeBtn("上一条线路", left, by, 110);
            _btnNext = MakeBtn("下一条线路", left + 116, by, 110);
            _btnPrev.Click += delegate { ShowIndex(_index - 1); };
            _btnNext.Click += delegate { ShowIndex(_index + 1); };
            _btnPrev.Visible = many;
            _btnNext.Visible = many;

            Button save = MakeBtn("保存图片", many ? left + 236 : left, by, 100);
            save.BackColor = Color.FromArgb(15, 81, 92);
            save.ForeColor = Color.White;
            save.Click += delegate { SaveCurrent(); };

            Button copy = MakeBtn("复制链接", many ? left + 342 : left + 110, by, 100);
            copy.BackColor = Color.FromArgb(29, 78, 216);
            copy.ForeColor = Color.White;
            copy.Click += delegate
            {
                try
                {
                    Clipboard.SetText(_items[_index].Link);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "复制失败：" + ex.Message, "扫码导入", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };

            Button close = MakeBtn("关闭", many ? left + 448 : left + 220, by, 80);
            close.Click += delegate { Close(); };
            CancelButton = close;

            ShowIndex(_index);
        }

        private Button MakeBtn(string text, int x, int y, int w)
        {
            Button b = new Button();
            b.Text = text;
            b.SetBounds(x, y, w, 32);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.UseVisualStyleBackColor = true;
            Controls.Add(b);
            return b;
        }

        private void ShowIndex(int index)
        {
            if (index < 0 || index >= _items.Count) return;
            _index = index;
            QrShareItem it = _items[index];
            _titleLabel.Text = "账号：" + it.AccountName + "    线路：" + it.RouteName;
            if (_items.Count > 1)
                _hintLabel.Text = "第 " + (index + 1) + " / " + _items.Count + " 条线路，请分别扫码（一条码对应一条线路）";
            else
                _hintLabel.Text = "二维码内容与「复制 v2rayN 链接」完全一致";
            _linkBox.Text = it.Link;
            if (_list != null && _list.SelectedIndex != index)
                _list.SelectedIndex = index;
            _btnPrev.Enabled = index > 0;
            _btnNext.Enabled = index < _items.Count - 1;
            Bitmap next = QrHelper.Create(it.Link, 480);
            Bitmap old = _current;
            _current = next;
            _picture.Image = _current;
            if (old != null) old.Dispose();
        }

        private void SaveCurrent()
        {
            QrShareItem it = _items[_index];
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "保存二维码图片";
                dlg.Filter = "PNG 图片 (*.png)|*.png";
                dlg.FileName = "vless-" + it.SafeFileName + ".png";
                dlg.AddExtension = true;
                dlg.OverwritePrompt = true;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    QrHelper.SavePng(it.Link, dlg.FileName, 720);
                    MessageBox.Show(this, "已保存到：\r\n" + dlg.FileName, "扫码导入", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "保存失败：" + ex.Message, "扫码导入", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_picture != null) _picture.Image = null;
                if (_current != null)
                {
                    _current.Dispose();
                    _current = null;
                }
            }
            base.Dispose(disposing);
        }
    }

    internal class MainForm : Form
    {
        private readonly Label _xrayDot;
        private readonly Label _xrayText;
        private readonly Label _clashDot;
        private readonly Label _clashText;
        private readonly Label _clashHint;
        private readonly Label _addressValue;
        private readonly Button _btnStart;
        private readonly Button _btnStop;
        private readonly CheckBox _chkAutostart;
        private readonly Label _autostartHint;
        private bool _syncingAutostart;
        private readonly ListView _list;
        private readonly Button _btnAdd;
        private readonly Button _btnRename;
        private readonly Button _btnToggle;
        private readonly Button _btnDelete;
        private readonly Button _btnCopy;
        private readonly Button _btnCopyHelp;
        private readonly Label _feedback;
        private readonly System.Windows.Forms.Timer _timer;
        private List<Account> _accounts = new List<Account>();
        private List<Route> _routes = new List<Route>();
        private ListView _routeList;
        private Button _btnRouteToggle;
        private Button _btnRouteCopy;
        private Button _btnRouteCopyAll;
        private Button _btnRouteQr;
        private Button _btnRouteQrAll;
        private Button _btnClashCopy;
        private Button _btnClashSave;
        private Button _btnClashSub;
        private Button _btnClashSubQr;
        private ListView _trafficUsers;
        private ListView _trafficRoutes;
        private Label _trafficTotal;
        private Label _trafficHint;
        private Label _trafficTime;
        private Button _btnTrafficClear;
        private TrafficSnapshot _lastTraffic;
        private ListView _onlineList;
        private ListView _accessList;
        private ComboBox _accessFilter;
        private Label _accessHint;
        private Label _accessCount;
        private Button _btnAccessClear;
        private ListView _countList;
        private ComboBox _countAccountFilter;
        private ComboBox _countRouteFilter;
        private Label _countHint;
        private Label _countTotal;
        private Button _btnCountClear;
        private int _countSortCol = 1;
        private bool _countSortDesc = true;
        private SplitContainer _mainSplit;
        private double _splitRatio = 0.58;
        private bool _updatingSplit;
        private bool _busy;

        public MainForm()
        {
            Text = AppConstants.WindowTitle;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1080, 680);
            ClientSize = new Size(1280, 760);
            AutoScroll = false;
            BackColor = Color.FromArgb(244, 246, 248);
            Font = new Font("Microsoft YaHei UI", 9.5f);
            DoubleBuffered = true;

            try
            {
                string ico = Path.Combine(XrayService.InstallDir, "V2RayManager.ico");
                if (File.Exists(ico))
                    Icon = new Icon(ico);
            }
            catch
            {
            }

            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 66;
            header.BackColor = Color.FromArgb(15, 81, 92);

            Label title = new Label();
            title.AutoSize = true;
            title.Text = "V2Ray 管理";
            title.ForeColor = Color.White;
            title.Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
            title.Location = new Point(18, 6);
            header.Controls.Add(title);

            Label subtitle = new Label();
            subtitle.AutoSize = false;
            subtitle.SetBounds(20, 38, 1240, 22);
            subtitle.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            subtitle.Text = "启动服务，生成导入配置，并查看流量、在线状态、访问记录和请求次数";
            subtitle.ForeColor = Color.FromArgb(196, 223, 227);
            subtitle.AutoEllipsis = true;
            header.Controls.Add(subtitle);

            Panel body = new Panel();
            body.Dock = DockStyle.Fill;
            body.Padding = new Padding(10, 8, 10, 8);
            body.BackColor = Color.FromArgb(244, 246, 248);
            Controls.Add(body);
            Controls.Add(header);

            _mainSplit = new SplitContainer();
            _mainSplit.Dock = DockStyle.Fill;
            _mainSplit.SplitterWidth = 8;
            _mainSplit.Panel1MinSize = 50;
            _mainSplit.Panel2MinSize = 50;
            _mainSplit.BackColor = Color.FromArgb(226, 232, 240);
            body.Controls.Add(_mainSplit);
            _mainSplit.Panel1.BackColor = Color.FromArgb(244, 246, 248);
            _mainSplit.Panel2.BackColor = Color.FromArgb(244, 246, 248);
            _mainSplit.Panel1.Padding = new Padding(0, 0, 6, 0);
            _mainSplit.Panel2.Padding = new Padding(6, 0, 0, 0);

            TableLayoutPanel left = new TableLayoutPanel();
            left.Dock = DockStyle.Fill;
            left.ColumnCount = 1;
            left.RowCount = 5;
            left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 120f));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 0f));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 76f));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 48f));
            _mainSplit.Panel1.Controls.Add(left);

            Panel topCard = MakeCard();
            topCard.Dock = DockStyle.Fill;
            topCard.Margin = new Padding(0, 0, 0, 6);
            left.Controls.Add(topCard, 0, 0);

            TableLayoutPanel topGrid = new TableLayoutPanel();
            topGrid.Dock = DockStyle.Fill;
            topGrid.ColumnCount = 3;
            topGrid.RowCount = 1;
            topGrid.Padding = new Padding(8, 4, 8, 4);
            topGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38f));
            topGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37f));
            topGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            topCard.Controls.Add(topGrid);

            Panel statusPane = new Panel();
            statusPane.Dock = DockStyle.Fill;
            statusPane.Margin = new Padding(0, 0, 8, 0);
            topGrid.Controls.Add(statusPane, 0, 0);
            Label statusTitle = SectionTitle("当前状态");
            statusTitle.Location = new Point(4, 4);
            statusPane.Controls.Add(statusTitle);
            _xrayDot = MakeDot(8, 28);
            _xrayText = MakeValue("Xray 服务    检查中…", 28, 24, 260);
            _xrayText.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            statusPane.Controls.Add(_xrayDot);
            statusPane.Controls.Add(_xrayText);
            _clashDot = MakeDot(8, 52);
            _clashText = MakeValue("Clash Verge    检查中…", 28, 48, 260);
            _clashText.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            statusPane.Controls.Add(_clashDot);
            statusPane.Controls.Add(_clashText);
            statusPane.Resize += delegate
            {
                int w = statusPane.ClientSize.Width - 32;
                if (w < 80) w = 80;
                _xrayText.Width = w;
                _clashText.Width = w;
            };

            Panel addrPane = new Panel();
            addrPane.Dock = DockStyle.Fill;
            addrPane.Margin = new Padding(0, 0, 8, 0);
            topGrid.Controls.Add(addrPane, 1, 0);
            Label addrTitle = SectionTitle("当前局域网地址（自动检测）");
            addrTitle.Location = new Point(4, 4);
            addrPane.Controls.Add(addrTitle);
            _addressValue = new Label();
            _addressValue.AutoSize = true;
            _addressValue.Font = new Font("Cascadia Mono", 12f, FontStyle.Bold);
            _addressValue.ForeColor = Color.FromArgb(15, 81, 92);
            _addressValue.Location = new Point(4, 26);
            _addressValue.Text = XrayService.GetLanIPv4() + ":" + AppConstants.ListenPort;
            addrPane.Controls.Add(_addressValue);
            _chkAutostart = new CheckBox();
            _chkAutostart.SetBounds(4, 52, 300, 22);
            _chkAutostart.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            _chkAutostart.Text = "开机自启动（登录后自动打开 Xray、订阅服务和管理窗口）";
            _chkAutostart.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            _chkAutostart.ForeColor = Color.FromArgb(15, 23, 42);
            _chkAutostart.AutoEllipsis = true;
            _chkAutostart.Checked = Autostart.IsEnabled();
            _chkAutostart.CheckedChanged += delegate { OnAutostartChanged(); };
            addrPane.Controls.Add(_chkAutostart);
            _autostartHint = new Label();
            _autostartHint.SetBounds(4, 74, 300, 28);
            _autostartHint.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            _autostartHint.Font = new Font("Microsoft YaHei UI", 8f);
            _autostartHint.ForeColor = Color.FromArgb(71, 85, 105);
            _autostartHint.Text = Autostart.StatusHint();
            addrPane.Controls.Add(_autostartHint);
            addrPane.Resize += delegate
            {
                int w = addrPane.ClientSize.Width - 8;
                if (w < 80) w = 80;
                _chkAutostart.Width = w;
                _autostartHint.Width = w;
            };

            Panel btnPane = new Panel();
            btnPane.Dock = DockStyle.Fill;
            btnPane.Margin = new Padding(0);
            topGrid.Controls.Add(btnPane, 2, 0);
            _btnStart = MakeButton("启动", 0, 0, 100, Color.FromArgb(21, 128, 61));
            _btnStop = MakeButton("停止", 0, 0, 100, Color.FromArgb(185, 28, 28));
            _btnStart.Click += delegate { OnStart(); };
            _btnStop.Click += delegate { OnStop(); };
            btnPane.Controls.Add(_btnStart);
            btnPane.Controls.Add(_btnStop);
            btnPane.Resize += delegate
            {
                int gap = 8;
                int bw = (btnPane.ClientSize.Width - gap) / 2;
                if (bw < 70) bw = 70;
                int y = (btnPane.ClientSize.Height - 36) / 2;
                if (y < 8) y = 8;
                _btnStart.SetBounds(0, y, bw, 36);
                _btnStop.SetBounds(bw + gap, y, btnPane.ClientSize.Width - bw - gap, 36);
            };

            _clashHint = new Label();
            _clashHint.Dock = DockStyle.Fill;
            _clashHint.Margin = new Padding(0, 0, 0, 6);
            _clashHint.AutoSize = false;
            _clashHint.Height = 28;
            _clashHint.Font = new Font("Microsoft YaHei UI", 9f);
            _clashHint.ForeColor = Color.FromArgb(180, 83, 9);
            _clashHint.BackColor = Color.FromArgb(255, 247, 237);
            _clashHint.Padding = new Padding(8, 4, 8, 4);
            _clashHint.Text = "Clash Verge 没有在运行。其他设备现在无法翻墙，请先打开 Clash Verge。";
            _clashHint.Visible = false;
            _clashHint.VisibleChanged += delegate
            {
                TableLayoutPanel host = _clashHint.Parent as TableLayoutPanel;
                if (host == null) return;
                if (_clashHint.Visible)
                    host.RowStyles[1] = new RowStyle(SizeType.Absolute, 30f);
                else
                    host.RowStyles[1] = new RowStyle(SizeType.Absolute, 0f);
            };
            left.Controls.Add(_clashHint, 0, 1);

            TableLayoutPanel mid = new TableLayoutPanel();
            mid.Dock = DockStyle.Fill;
            mid.Margin = new Padding(0, 0, 0, 6);
            mid.ColumnCount = 2;
            mid.RowCount = 1;
            mid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            mid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            left.Controls.Add(mid, 0, 2);

            Panel accCard = MakeCard();
            accCard.Dock = DockStyle.Fill;
            accCard.Margin = new Padding(0, 0, 6, 0);
            mid.Controls.Add(accCard, 0, 0);
            Label accTitle = SectionTitle("账号管理（给朋友用 v2rayN 导入）");
            accTitle.AutoSize = false;
            accTitle.Dock = DockStyle.Top;
            accTitle.Height = 24;
            accTitle.Padding = new Padding(10, 6, 8, 0);
            accTitle.AutoEllipsis = true;

            TableLayoutPanel accBtns = new TableLayoutPanel();
            accBtns.Dock = DockStyle.Bottom;
            accBtns.Height = 72;
            accBtns.ColumnCount = 4;
            accBtns.RowCount = 2;
            accBtns.Padding = new Padding(6, 2, 6, 6);
            accBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            accBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            accBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            accBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            accBtns.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            accBtns.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            _btnAdd = MakeSmallButton("添加账号", 0, 0, 80);
            _btnRename = MakeSmallButton("重命名", 0, 0, 80);
            _btnToggle = MakeSmallButton("停用", 0, 0, 80);
            _btnDelete = MakeSmallButton("删除", 0, 0, 80);
            _btnCopy = MakeSmallButton("复制 v2rayN 链接", 0, 0, 80);
            _btnCopy.BackColor = Color.FromArgb(29, 78, 216);
            _btnCopy.ForeColor = Color.White;
            _btnCopyHelp = MakeSmallButton("复制导入说明", 0, 0, 80);
            _btnCopyHelp.BackColor = Color.FromArgb(15, 81, 92);
            _btnCopyHelp.ForeColor = Color.White;
            DockFillButton(_btnAdd);
            DockFillButton(_btnRename);
            DockFillButton(_btnToggle);
            DockFillButton(_btnDelete);
            DockFillButton(_btnCopy);
            DockFillButton(_btnCopyHelp);
            accBtns.Controls.Add(_btnAdd, 0, 0);
            accBtns.Controls.Add(_btnRename, 1, 0);
            accBtns.Controls.Add(_btnToggle, 2, 0);
            accBtns.Controls.Add(_btnDelete, 3, 0);
            accBtns.Controls.Add(_btnCopy, 0, 1);
            accBtns.SetColumnSpan(_btnCopy, 2);
            accBtns.Controls.Add(_btnCopyHelp, 2, 1);
            accBtns.SetColumnSpan(_btnCopyHelp, 2);
            _btnAdd.Click += delegate { OnAdd(); };
            _btnRename.Click += delegate { OnRename(); };
            _btnToggle.Click += delegate { OnToggle(); };
            _btnDelete.Click += delegate { OnDelete(); };
            _btnCopy.Click += delegate { OnCopyLink(); };
            _btnCopyHelp.Click += delegate { OnCopyHelp(); };

            _list = new ListView();
            _list.Dock = DockStyle.Fill;
            _list.Margin = new Padding(0);
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.GridLines = true;
            _list.MultiSelect = false;
            _list.HideSelection = false;
            _list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _list.Columns.Add("备注", 120);
            _list.Columns.Add("状态", 60);
            _list.Columns.Add("UUID", 200);
            _list.SelectedIndexChanged += delegate { SyncAccountButtons(); };
            _list.DoubleClick += delegate { OnCopyLink(); };
            HookListFill(_list);
            Panel accListHost = new Panel();
            accListHost.Dock = DockStyle.Fill;
            accListHost.Padding = new Padding(10, 2, 10, 4);
            accListHost.Controls.Add(_list);
            accCard.Controls.Add(accListHost);
            accCard.Controls.Add(accBtns);
            accCard.Controls.Add(accTitle);

            Panel routeCard = MakeCard();
            routeCard.Dock = DockStyle.Fill;
            routeCard.Margin = new Padding(6, 0, 0, 0);
            mid.Controls.Add(routeCard, 1, 0);
            Label routeTitle = SectionTitle("线路（按国家/地区出口，给 v2rayN 选服务器）");
            routeTitle.AutoSize = false;
            routeTitle.Dock = DockStyle.Top;
            routeTitle.Height = 24;
            routeTitle.Padding = new Padding(10, 6, 8, 0);
            routeTitle.AutoEllipsis = true;

            TableLayoutPanel routeBtns = new TableLayoutPanel();
            routeBtns.Dock = DockStyle.Bottom;
            routeBtns.Height = 72;
            routeBtns.ColumnCount = 6;
            routeBtns.RowCount = 2;
            routeBtns.Padding = new Padding(6, 2, 6, 6);
            for (int i = 0; i < 6; i++)
                routeBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16.66f));
            routeBtns.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            routeBtns.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            _btnRouteToggle = MakeSmallButton("停用", 0, 0, 80);
            _btnRouteCopy = MakeSmallButton("复制 v2rayN 链接", 0, 0, 80);
            _btnRouteCopy.BackColor = Color.FromArgb(29, 78, 216);
            _btnRouteCopy.ForeColor = Color.White;
            _btnRouteCopyAll = MakeSmallButton("复制该账号全部线路", 0, 0, 80);
            _btnRouteCopyAll.BackColor = Color.FromArgb(15, 81, 92);
            _btnRouteCopyAll.ForeColor = Color.White;
            _btnRouteQr = MakeSmallButton("显示二维码", 0, 0, 80);
            _btnRouteQr.BackColor = Color.FromArgb(15, 81, 92);
            _btnRouteQr.ForeColor = Color.White;
            _btnRouteQrAll = MakeSmallButton("显示全部线路二维码", 0, 0, 80);
            _btnRouteQrAll.BackColor = Color.FromArgb(29, 78, 216);
            _btnRouteQrAll.ForeColor = Color.White;
            DockFillButton(_btnRouteToggle);
            DockFillButton(_btnRouteCopy);
            DockFillButton(_btnRouteCopyAll);
            DockFillButton(_btnRouteQr);
            DockFillButton(_btnRouteQrAll);
            routeBtns.Controls.Add(_btnRouteToggle, 0, 0);
            routeBtns.SetColumnSpan(_btnRouteToggle, 2);
            routeBtns.Controls.Add(_btnRouteCopy, 2, 0);
            routeBtns.SetColumnSpan(_btnRouteCopy, 2);
            routeBtns.Controls.Add(_btnRouteCopyAll, 4, 0);
            routeBtns.SetColumnSpan(_btnRouteCopyAll, 2);
            routeBtns.Controls.Add(_btnRouteQr, 0, 1);
            routeBtns.SetColumnSpan(_btnRouteQr, 3);
            routeBtns.Controls.Add(_btnRouteQrAll, 3, 1);
            routeBtns.SetColumnSpan(_btnRouteQrAll, 3);
            _btnRouteToggle.Click += delegate { OnToggleRoute(); };
            _btnRouteCopy.Click += delegate { OnCopyRouteLink(); };
            _btnRouteCopyAll.Click += delegate { OnCopyAllRoutes(); };
            _btnRouteQr.Click += delegate { OnShowRouteQr(false); };
            _btnRouteQrAll.Click += delegate { OnShowRouteQr(true); };

            _routeList = new ListView();
            _routeList.Dock = DockStyle.Fill;
            _routeList.View = View.Details;
            _routeList.FullRowSelect = true;
            _routeList.GridLines = true;
            _routeList.MultiSelect = false;
            _routeList.HideSelection = false;
            _routeList.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _routeList.Columns.Add("线路", 100);
            _routeList.Columns.Add("状态", 50);
            _routeList.Columns.Add("端口", 60);
            _routeList.Columns.Add("Clash 组", 140);
            _routeList.SelectedIndexChanged += delegate { SyncRouteButtons(); };
            _routeList.DoubleClick += delegate { OnCopyRouteLink(); };
            HookListFill(_routeList);
            Panel routeListHost = new Panel();
            routeListHost.Dock = DockStyle.Fill;
            routeListHost.Padding = new Padding(10, 2, 10, 4);
            routeListHost.Controls.Add(_routeList);
            routeCard.Controls.Add(routeListHost);
            routeCard.Controls.Add(routeBtns);
            routeCard.Controls.Add(routeTitle);

            Panel clashCard = MakeCard();
            clashCard.Dock = DockStyle.Fill;
            clashCard.Margin = new Padding(0, 0, 0, 6);
            left.Controls.Add(clashCard, 0, 3);
            Label clashTitle = SectionTitle("Clash 配置（朋友用 Clash 导入，策略组里只有 VLESS）");
            clashTitle.AutoSize = false;
            clashTitle.Dock = DockStyle.Top;
            clashTitle.Height = 22;
            clashTitle.Padding = new Padding(10, 4, 8, 0);
            clashTitle.AutoEllipsis = true;
            TableLayoutPanel clashBtns = new TableLayoutPanel();
            clashBtns.Dock = DockStyle.Fill;
            clashBtns.ColumnCount = 4;
            clashBtns.RowCount = 1;
            clashBtns.Padding = new Padding(8, 4, 8, 8);
            clashBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            clashBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            clashBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            clashBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            _btnClashCopy = MakeSmallButton("复制 Clash 配置", 0, 0, 80);
            _btnClashCopy.BackColor = Color.FromArgb(15, 81, 92);
            _btnClashCopy.ForeColor = Color.White;
            _btnClashSave = MakeSmallButton("保存 Clash 配置", 0, 0, 80);
            _btnClashSave.BackColor = Color.FromArgb(29, 78, 216);
            _btnClashSave.ForeColor = Color.White;
            _btnClashSub = MakeSmallButton("复制订阅链接", 0, 0, 80);
            _btnClashSub.BackColor = Color.FromArgb(15, 81, 92);
            _btnClashSub.ForeColor = Color.White;
            _btnClashSubQr = MakeSmallButton("显示订阅二维码", 0, 0, 80);
            _btnClashSubQr.BackColor = Color.FromArgb(29, 78, 216);
            _btnClashSubQr.ForeColor = Color.White;
            DockFillButton(_btnClashCopy);
            DockFillButton(_btnClashSave);
            DockFillButton(_btnClashSub);
            DockFillButton(_btnClashSubQr);
            clashBtns.Controls.Add(_btnClashCopy, 0, 0);
            clashBtns.Controls.Add(_btnClashSave, 1, 0);
            clashBtns.Controls.Add(_btnClashSub, 2, 0);
            clashBtns.Controls.Add(_btnClashSubQr, 3, 0);
            _btnClashCopy.Click += delegate { OnCopyClashConfig(); };
            _btnClashSave.Click += delegate { OnSaveClashConfig(); };
            _btnClashSub.Click += delegate { OnCopyClashSub(); };
            _btnClashSubQr.Click += delegate { OnShowClashSubQr(); };
            clashCard.Controls.Add(clashBtns);
            clashCard.Controls.Add(clashTitle);

            Panel foot = new Panel();
            foot.Dock = DockStyle.Fill;
            foot.Margin = new Padding(0);
            left.Controls.Add(foot, 0, 4);
            _feedback = new Label();
            _feedback.SetBounds(2, 0, 600, 18);
            _feedback.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            _feedback.TextAlign = ContentAlignment.MiddleLeft;
            _feedback.ForeColor = Color.FromArgb(21, 128, 61);
            _feedback.AutoEllipsis = true;
            _feedback.Text = "";
            foot.Controls.Add(_feedback);
            Label note = new Label();
            note.SetBounds(2, 18, 600, 28);
            note.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top | AnchorStyles.Bottom;
            note.Font = new Font("Microsoft YaHei UI", 8.5f);
            note.ForeColor = Color.FromArgb(71, 85, 105);
            note.Text = "v2rayN 请用「复制链接」或「显示二维码」。Clash 请用配置或订阅。右侧可看流量、在线、访问记录和请求次数。\r\n关闭本窗口不会停止 Xray，也不会停止已启动的订阅服务。";
            foot.Controls.Add(note);
            foot.Resize += delegate
            {
                int w = foot.ClientSize.Width - 4;
                if (w < 80) w = 80;
                _feedback.Width = w;
                note.Width = w;
            };

            TabControl sideTabs = new TabControl();
            sideTabs.Dock = DockStyle.Fill;
            sideTabs.Font = new Font("Microsoft YaHei UI", 9.5f);
            _mainSplit.Panel2.Controls.Add(sideTabs);

            TabPage tabTraffic = new TabPage("流量统计");
            tabTraffic.BackColor = Color.White;
            tabTraffic.Padding = new Padding(8);
            sideTabs.TabPages.Add(tabTraffic);

            TabPage tabAccess = new TabPage("在线与访问");
            tabAccess.BackColor = Color.White;
            tabAccess.Padding = new Padding(8);
            sideTabs.TabPages.Add(tabAccess);

            TabPage tabCounts = new TabPage("请求次数");
            tabCounts.BackColor = Color.White;
            tabCounts.Padding = new Padding(8);
            sideTabs.TabPages.Add(tabCounts);

            TableLayoutPanel trafficLayout = new TableLayoutPanel();
            trafficLayout.Dock = DockStyle.Fill;
            trafficLayout.ColumnCount = 1;
            trafficLayout.RowCount = 6;
            trafficLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            trafficLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));
            trafficLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
            trafficLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 42f));
            trafficLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 42f));
            trafficLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 70f));
            trafficLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
            tabTraffic.Controls.Add(trafficLayout);

            Panel trafficHead = new Panel();
            trafficHead.Dock = DockStyle.Fill;
            trafficHead.Margin = new Padding(0);
            Label trafficTitle = SectionTitle("流量统计");
            trafficTitle.Location = new Point(0, 2);
            trafficHead.Controls.Add(trafficTitle);
            _trafficTime = new Label();
            _trafficTime.AutoSize = true;
            _trafficTime.Text = "尚未刷新";
            _trafficTime.ForeColor = Color.FromArgb(100, 116, 139);
            _trafficTime.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _trafficTime.Location = new Point(300, 2);
            trafficHead.Controls.Add(_trafficTime);
            trafficHead.Resize += delegate
            {
                _trafficTime.Left = trafficHead.ClientSize.Width - _trafficTime.Width - 4;
            };
            trafficLayout.Controls.Add(trafficHead, 0, 0);

            _trafficHint = new Label();
            _trafficHint.Dock = DockStyle.Fill;
            _trafficHint.Margin = new Padding(0, 0, 0, 2);
            _trafficHint.Font = new Font("Microsoft YaHei UI", 8.5f);
            _trafficHint.ForeColor = Color.FromArgb(71, 85, 105);
            _trafficHint.Text = "累计流量会保存到本机，Xray 重启后不会清零。本次是当前 Xray 启动以来的增量。";
            trafficLayout.Controls.Add(_trafficHint, 0, 1);

            Panel userPane = new Panel();
            userPane.Dock = DockStyle.Fill;
            userPane.Margin = new Padding(0, 0, 0, 6);
            Label userTitle = SectionTitle("按账号");
            userTitle.Dock = DockStyle.Top;
            userTitle.AutoSize = false;
            userTitle.Height = 20;
            _trafficUsers = MakeTrafficList(0, 0, 200, 100);
            _trafficUsers.Dock = DockStyle.Fill;
            HookListFill(_trafficUsers);
            userPane.Controls.Add(_trafficUsers);
            userPane.Controls.Add(userTitle);
            trafficLayout.Controls.Add(userPane, 0, 2);

            Panel tRoutePane = new Panel();
            tRoutePane.Dock = DockStyle.Fill;
            tRoutePane.Margin = new Padding(0, 0, 0, 4);
            Label trafficRouteTitle = SectionTitle("按线路");
            trafficRouteTitle.Dock = DockStyle.Top;
            trafficRouteTitle.AutoSize = false;
            trafficRouteTitle.Height = 20;
            _trafficRoutes = MakeTrafficList(0, 0, 200, 100);
            _trafficRoutes.Dock = DockStyle.Fill;
            HookListFill(_trafficRoutes);
            tRoutePane.Controls.Add(_trafficRoutes);
            tRoutePane.Controls.Add(trafficRouteTitle);
            trafficLayout.Controls.Add(tRoutePane, 0, 3);

            _trafficTotal = new Label();
            _trafficTotal.Dock = DockStyle.Fill;
            _trafficTotal.Margin = new Padding(0);
            _trafficTotal.Font = new Font("Microsoft YaHei UI", 9f);
            _trafficTotal.ForeColor = Color.FromArgb(30, 41, 59);
            _trafficTotal.Text = "正在读取流量…";
            trafficLayout.Controls.Add(_trafficTotal, 0, 4);

            _btnTrafficClear = MakeSmallButton("清零统计", 0, 0, 140);
            _btnTrafficClear.BackColor = Color.FromArgb(185, 28, 28);
            _btnTrafficClear.ForeColor = Color.White;
            _btnTrafficClear.Click += delegate { OnClearTraffic(); };
            _btnTrafficClear.Width = 140;
            _btnTrafficClear.Height = 30;
            _btnTrafficClear.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            Panel trafficClearHost = new Panel();
            trafficClearHost.Dock = DockStyle.Fill;
            trafficClearHost.Margin = new Padding(0);
            trafficClearHost.Controls.Add(_btnTrafficClear);
            _btnTrafficClear.Location = new Point(0, 2);
            trafficLayout.Controls.Add(trafficClearHost, 0, 5);

            TableLayoutPanel accessLayout = new TableLayoutPanel();
            accessLayout.Dock = DockStyle.Fill;
            accessLayout.ColumnCount = 1;
            accessLayout.RowCount = 6;
            accessLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            accessLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
            accessLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));
            accessLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 34f));
            accessLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));
            accessLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 66f));
            accessLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
            tabAccess.Controls.Add(accessLayout);

            _accessHint = new Label();
            _accessHint.Dock = DockStyle.Fill;
            _accessHint.Margin = new Padding(0);
            _accessHint.Font = new Font("Microsoft YaHei UI", 8.5f);
            _accessHint.ForeColor = Color.FromArgb(71, 85, 105);
            _accessHint.Text = "最近 2 分钟有连接视为在线。访问记录只显示域名或 IP（HTTPS 的 SNI），看不到网页内容。";
            accessLayout.Controls.Add(_accessHint, 0, 0);

            Label onlineTitle = SectionTitle("在线状态");
            onlineTitle.Dock = DockStyle.Fill;
            onlineTitle.AutoSize = false;
            onlineTitle.Margin = new Padding(0);
            accessLayout.Controls.Add(onlineTitle, 0, 1);

            _onlineList = new ListView();
            _onlineList.Dock = DockStyle.Fill;
            _onlineList.Margin = new Padding(0, 0, 0, 6);
            _onlineList.View = View.Details;
            _onlineList.FullRowSelect = true;
            _onlineList.GridLines = true;
            _onlineList.MultiSelect = false;
            _onlineList.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _onlineList.Columns.Add("账号", 88);
            _onlineList.Columns.Add("状态", 50);
            _onlineList.Columns.Add("来源 IP", 100);
            _onlineList.Columns.Add("线路", 80);
            _onlineList.Columns.Add("最后出现", 110);
            HookListFill(_onlineList);
            accessLayout.Controls.Add(_onlineList, 0, 2);

            Panel visitHead = new Panel();
            visitHead.Dock = DockStyle.Fill;
            visitHead.Margin = new Padding(0);
            Label visitTitle = SectionTitle("访问记录");
            visitTitle.Location = new Point(0, 4);
            visitHead.Controls.Add(visitTitle);
            Label filterLbl = new Label();
            filterLbl.AutoSize = true;
            filterLbl.Text = "账号";
            filterLbl.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            visitHead.Controls.Add(filterLbl);
            _accessFilter = new ComboBox();
            _accessFilter.DropDownStyle = ComboBoxStyle.DropDownList;
            _accessFilter.Width = 144;
            _accessFilter.Height = 24;
            _accessFilter.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _accessFilter.SelectedIndexChanged += AccessFilterChanged;
            visitHead.Controls.Add(_accessFilter);
            visitHead.Resize += delegate
            {
                _accessFilter.Left = visitHead.ClientSize.Width - _accessFilter.Width;
                _accessFilter.Top = 1;
                filterLbl.Left = _accessFilter.Left - filterLbl.Width - 6;
                filterLbl.Top = 5;
            };
            accessLayout.Controls.Add(visitHead, 0, 3);

            _accessList = new ListView();
            _accessList.Dock = DockStyle.Fill;
            _accessList.Margin = new Padding(0, 0, 0, 4);
            _accessList.View = View.Details;
            _accessList.FullRowSelect = true;
            _accessList.GridLines = true;
            _accessList.MultiSelect = false;
            _accessList.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _accessList.Columns.Add("时间", 126);
            _accessList.Columns.Add("账号", 72);
            _accessList.Columns.Add("线路", 78);
            _accessList.Columns.Add("目标", 138);
            HookListFill(_accessList);
            accessLayout.Controls.Add(_accessList, 0, 4);

            Panel accessFoot = new Panel();
            accessFoot.Dock = DockStyle.Fill;
            accessFoot.Margin = new Padding(0);
            _btnAccessClear = MakeSmallButton("清空访问记录", 0, 2, 140);
            _btnAccessClear.BackColor = Color.FromArgb(185, 28, 28);
            _btnAccessClear.ForeColor = Color.White;
            _btnAccessClear.Click += delegate { OnClearAccess(); };
            accessFoot.Controls.Add(_btnAccessClear);
            _accessCount = new Label();
            _accessCount.AutoSize = true;
            _accessCount.ForeColor = Color.FromArgb(100, 116, 139);
            _accessCount.Location = new Point(150, 8);
            _accessCount.Text = "";
            accessFoot.Controls.Add(_accessCount);
            accessLayout.Controls.Add(accessFoot, 0, 5);

            TableLayoutPanel countLayout = new TableLayoutPanel();
            countLayout.Dock = DockStyle.Fill;
            countLayout.ColumnCount = 1;
            countLayout.RowCount = 4;
            countLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            countLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
            countLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
            countLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            countLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42f));
            tabCounts.Controls.Add(countLayout);

            _countHint = new Label();
            _countHint.Dock = DockStyle.Fill;
            _countHint.Margin = new Padding(0);
            _countHint.Font = new Font("Microsoft YaHei UI", 8.5f);
            _countHint.ForeColor = Color.FromArgb(71, 85, 105);
            _countHint.Text = "按目标（域名或 IP，不含端口）累计请求次数，数据来自访问日志并单独保存。只统计目标地址，不记录网页内容，也不会解密 HTTPS。清空访问记录不会清零这里的次数。";
            countLayout.Controls.Add(_countHint, 0, 0);

            Panel countFilters = new Panel();
            countFilters.Dock = DockStyle.Fill;
            countFilters.Margin = new Padding(0, 0, 0, 4);
            Label countAccLbl = new Label();
            countAccLbl.AutoSize = true;
            countAccLbl.Text = "按账号";
            countAccLbl.Location = new Point(0, 6);
            countFilters.Controls.Add(countAccLbl);
            _countAccountFilter = new ComboBox();
            _countAccountFilter.DropDownStyle = ComboBoxStyle.DropDownList;
            _countAccountFilter.SetBounds(52, 2, 160, 24);
            _countAccountFilter.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            _countAccountFilter.SelectedIndexChanged += CountFilterChanged;
            countFilters.Controls.Add(_countAccountFilter);
            Label countRouteLbl = new Label();
            countRouteLbl.AutoSize = true;
            countRouteLbl.Text = "按线路";
            countRouteLbl.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            countFilters.Controls.Add(countRouteLbl);
            _countRouteFilter = new ComboBox();
            _countRouteFilter.DropDownStyle = ComboBoxStyle.DropDownList;
            _countRouteFilter.Width = 168;
            _countRouteFilter.Height = 24;
            _countRouteFilter.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            _countRouteFilter.SelectedIndexChanged += CountFilterChanged;
            countFilters.Controls.Add(_countRouteFilter);
            countFilters.Resize += delegate
            {
                int midX = countFilters.ClientSize.Width / 2;
                countRouteLbl.Left = midX;
                countRouteLbl.Top = 6;
                _countRouteFilter.Left = midX + 46;
                _countRouteFilter.Top = 2;
                int rw = countFilters.ClientSize.Width - _countRouteFilter.Left;
                if (rw < 80) rw = 80;
                _countRouteFilter.Width = rw;
            };
            countLayout.Controls.Add(countFilters, 0, 1);

            _countList = new ListView();
            _countList.Dock = DockStyle.Fill;
            _countList.Margin = new Padding(0, 0, 0, 4);
            _countList.View = View.Details;
            _countList.FullRowSelect = true;
            _countList.GridLines = true;
            _countList.MultiSelect = false;
            _countList.HeaderStyle = ColumnHeaderStyle.Clickable;
            _countList.Columns.Add("目标", 196);
            _countList.Columns.Add("次数", 70);
            _countList.Columns.Add("主要账号", 80);
            _countList.Columns.Add("主要线路", 84);
            _countList.ColumnClick += CountColumnClick;
            HookListFill(_countList);
            countLayout.Controls.Add(_countList, 0, 2);

            Panel countFoot = new Panel();
            countFoot.Dock = DockStyle.Fill;
            countFoot.Margin = new Padding(0);
            _btnCountClear = MakeSmallButton("清零次数", 0, 4, 120);
            _btnCountClear.BackColor = Color.FromArgb(185, 28, 28);
            _btnCountClear.ForeColor = Color.White;
            _btnCountClear.Click += delegate { OnClearCounts(); };
            countFoot.Controls.Add(_btnCountClear);
            _countTotal = new Label();
            _countTotal.SetBounds(130, 4, 300, 36);
            _countTotal.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            _countTotal.ForeColor = Color.FromArgb(71, 85, 105);
            _countTotal.Text = "次数累计单独保存。只有点「清零次数」并确认后才会归零。";
            countFoot.Controls.Add(_countTotal);
            countFoot.Resize += delegate
            {
                int w = countFoot.ClientSize.Width - 130;
                if (w < 80) w = 80;
                _countTotal.Width = w;
            };
            countLayout.Controls.Add(countFoot, 0, 3);

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 2000;
            _timer.Tick += delegate { RefreshStatus(); };
            Shown += delegate
            {
                if (_mainSplit.Width > 40)
                {
                    int d = (int)(_splitRatio * _mainSplit.Width);
                    int min1 = 200;
                    int max = _mainSplit.Width - 200 - _mainSplit.SplitterWidth;
                    if (max > min1)
                    {
                        if (d < min1) d = min1;
                        if (d > max) d = max;
                        try { _mainSplit.SplitterDistance = d; } catch { }
                    }
                    try
                    {
                        _mainSplit.Panel1MinSize = 520;
                        _mainSplit.Panel2MinSize = 380;
                    }
                    catch
                    {
                    }
                }
                _accounts = AccountStore.Load();
                AccountStore.Save(_accounts);
                _routes = RouteStore.Load();
                BindAccounts();
                BindRoutes();
                EnsureStatsConfig();
                RefreshStatus();
                _timer.Start();
            };
            _mainSplit.SplitterMoved += delegate
            {
                if (_updatingSplit || _mainSplit.Width <= 0) return;
                _splitRatio = (double)_mainSplit.SplitterDistance / _mainSplit.Width;
            };
            _mainSplit.Resize += delegate
            {
                if (_updatingSplit || _mainSplit.Width <= 40) return;
                int d = (int)(_splitRatio * _mainSplit.Width);
                int min1 = _mainSplit.Panel1MinSize;
                int max = _mainSplit.Width - _mainSplit.Panel2MinSize - _mainSplit.SplitterWidth;
                if (max <= min1) return;
                if (d < min1) d = min1;
                if (d > max) d = max;
                _updatingSplit = true;
                try { _mainSplit.SplitterDistance = d; } catch { }
                _updatingSplit = false;
            };
            FormClosing += delegate { _timer.Stop(); };
        }


        private static Panel MakeCard()
        {
            Panel p = new Panel();
            p.BackColor = Color.White;
            p.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Color.FromArgb(226, 232, 240)))
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
                }
            };
            p.Resize += delegate { p.Invalidate(); };
            return p;
        }

        private static Panel MakeCard(int x, int y, int w, int h)
        {
            Panel p = MakeCard();
            p.SetBounds(x, y, w, h);
            return p;
        }

        private static Label SectionTitle(string text)
        {
            Label l = new Label();
            l.AutoSize = true;
            l.Text = text;
            l.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            l.ForeColor = Color.FromArgb(100, 116, 139);
            return l;
        }

        private static Label MakeDot(int x, int y)
        {
            Label l = new Label();
            l.SetBounds(x, y, 14, 14);
            l.Text = "";
            l.BackColor = Color.Silver;
            return l;
        }

        private static Label MakeValue(string text, int x, int y, int w)
        {
            Label l = new Label();
            l.SetBounds(x, y, w, 22);
            l.Text = text;
            l.Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
            l.ForeColor = Color.FromArgb(30, 41, 59);
            return l;
        }

        private Button MakeButton(string text, int x, int y, int w, Color back)
        {
            Button b = new Button();
            b.SetBounds(x, y, w, 36);
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = back;
            b.ForeColor = Color.White;
            b.Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
            b.Cursor = Cursors.Hand;
            return b;
        }

        private Button MakeSmallButton(string text, int x, int y, int w)
        {
            Button b = new Button();
            b.SetBounds(x, y, w, 30);
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            b.BackColor = Color.FromArgb(248, 250, 252);
            b.ForeColor = Color.FromArgb(30, 41, 59);
            b.Font = new Font("Microsoft YaHei UI", 9f);
            b.Cursor = Cursors.Hand;
            return b;
        }

        private static ListView MakeTrafficList(int x, int y, int w, int h)
        {
            ListView list = new ListView();
            list.SetBounds(x, y, w, h);
            list.View = View.Details;
            list.FullRowSelect = true;
            list.GridLines = true;
            list.MultiSelect = false;
            list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            list.Columns.Add("名称", 132);
            list.Columns.Add("上行", 72);
            list.Columns.Add("下行", 72);
            list.Columns.Add("累计", 76);
            list.Columns.Add("本次", 68);
            return list;
        }

        private static void DockFillButton(Button b)
        {
            b.Dock = DockStyle.Fill;
            b.Margin = new Padding(2);
            b.Height = 30;
        }

        private static void HookListFill(ListView list)
        {
            list.Resize += delegate { FillListColumns(list); };
        }

        private static void FillListColumns(ListView list)
        {
            if (list == null)
                return;
            try
            {
                if (list.IsDisposed || list.Columns.Count == 0)
                    return;
                int w = list.ClientSize.Width - 4;
                if (w < 80) return;
                int sum = 0;
                for (int i = 0; i < list.Columns.Count; i++)
                    sum += list.Columns[i].Width;
                if (sum <= 0) return;
                int used = 0;
                for (int i = 0; i < list.Columns.Count; i++)
                {
                    int nw;
                    if (i == list.Columns.Count - 1)
                        nw = w - used;
                    else
                        nw = (int)((double)w * list.Columns[i].Width / sum);
                    if (nw < 36) nw = 36;
                    if (i == list.Columns.Count - 1 && nw < 36)
                        nw = 36;
                    list.Columns[i].Width = nw;
                    used += nw;
                }
            }
            catch
            {
            }
        }

        private void SetDot(Label dot, Color color)
        {
            dot.BackColor = Color.Transparent;
            Bitmap bmp = new Bitmap(14, 14);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.White);
                using (SolidBrush br = new SolidBrush(color))
                    g.FillEllipse(br, 1, 1, 11, 11);
            }
            if (dot.Image != null)
                dot.Image.Dispose();
            dot.Image = bmp;
        }

        private Account SelectedAccount()
        {
            if (_list.SelectedItems.Count == 0)
                return null;
            return _list.SelectedItems[0].Tag as Account;
        }

        private void BindAccounts()
        {
            string keepId = null;
            Account sel = SelectedAccount();
            if (sel != null)
                keepId = sel.Id;

            _list.BeginUpdate();
            _list.Items.Clear();
            for (int i = 0; i < _accounts.Count; i++)
            {
                Account a = _accounts[i];
                ListViewItem item = new ListViewItem(a.Name);
                item.SubItems.Add(a.Enabled ? "启用" : "停用");
                item.SubItems.Add(a.Id);
                item.Tag = a;
                if (!a.Enabled)
                    item.ForeColor = Color.FromArgb(148, 163, 184);
                _list.Items.Add(item);
                if (keepId != null && string.Equals(a.Id, keepId, StringComparison.OrdinalIgnoreCase))
                    item.Selected = true;
            }
            if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0)
                _list.Items[0].Selected = true;
            _list.EndUpdate();
            SyncAccountButtons();
        }

        private void SyncAccountButtons()
        {
            Account a = SelectedAccount();
            bool has = a != null && !_busy;
            _btnRename.Enabled = has;
            _btnToggle.Enabled = has;
            _btnDelete.Enabled = has;
            _btnCopy.Enabled = has;
            _btnCopyHelp.Enabled = has;
            _btnAdd.Enabled = !_busy;
            if (a != null)
                _btnToggle.Text = a.Enabled ? "停用" : "启用";
            else
                _btnToggle.Text = "停用";
        }

        private void ShowFeedback(string text, bool ok)
        {
            _feedback.ForeColor = ok ? Color.FromArgb(21, 128, 61) : Color.FromArgb(185, 28, 28);
            _feedback.Text = text;
        }

        private void SyncAutostartCheckbox()
        {
            if (_chkAutostart == null)
                return;
            bool on = Autostart.IsEnabled();
            if (_chkAutostart.Checked != on)
            {
                _syncingAutostart = true;
                _chkAutostart.Checked = on;
                _syncingAutostart = false;
            }
            if (_autostartHint != null)
                _autostartHint.Text = Autostart.StatusHint();
        }

        private void OnAutostartChanged()
        {
            if (_syncingAutostart)
                return;
            try
            {
                if (_chkAutostart.Checked)
                {
                    string err;
                    if (!Autostart.Enable(out err))
                    {
                        MessageBox.Show(this, "开启开机自启动失败：" + err, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        _syncingAutostart = true;
                        _chkAutostart.Checked = false;
                        _syncingAutostart = false;
                        ShowFeedback("开启开机自启动失败：" + err, false);
                    }
                    else
                    {
                        ShowFeedback("已开启开机自启动：" + Environment.UserName + " 登录后会自动启动 Xray、订阅服务和管理窗口。", true);
                    }
                }
                else
                {
                    Autostart.Disable();
                    ShowFeedback("已关闭开机自启动。登录后不会自动启动本套程序。", true);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "修改开机自启动失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                ShowFeedback("修改开机自启动失败：" + ex.Message, false);
            }
            if (_autostartHint != null)
                _autostartHint.Text = Autostart.StatusHint();
        }

        private bool ApplyAndNotify()
        {
            ApplyResult r = XrayService.ApplyAccounts(_accounts);
            if (r.Ok)
            {
                AccountStore.Save(_accounts);
                ShowFeedback(r.Message, true);
            }
            else
            {
                ShowFeedback(r.Message, false);
                MessageBox.Show(this, r.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            BindAccounts();
            BindRoutes();
            RefreshStatus();
            return r.Ok;
        }

        private void OnAdd()
        {
            if (_busy) return;
            using (PromptForm dlg = new PromptForm("添加账号", "给这个账号起个备注（例如朋友的名字）：", ""))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return;
                string name = dlg.Value;
                if (name.Length == 0)
                {
                    MessageBox.Show(this, "请填写备注名称。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Account a = new Account();
                a.Id = Guid.NewGuid().ToString();
                a.Name = name;
                a.Enabled = true;
                a.Created = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
                _accounts.Add(a);
                _busy = true;
                try
                {
                    if (ApplyAndNotify())
                        ShowFeedback("已添加「" + name + "」。请选中它，再点「复制 v2rayN 链接」。", true);
                    else
                    {
                        _accounts.Remove(a);
                        AccountStore.Save(_accounts);
                    }
                }
                finally
                {
                    _busy = false;
                    SyncAccountButtons();
                }
            }
        }

        private void OnRename()
        {
            Account a = SelectedAccount();
            if (a == null || _busy) return;
            using (PromptForm dlg = new PromptForm("重命名账号", "新的备注名称：", a.Name))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return;
                string name = dlg.Value;
                if (name.Length == 0)
                {
                    MessageBox.Show(this, "请填写备注名称。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                string old = a.Name;
                a.Name = name;
                _busy = true;
                try
                {
                    if (!ApplyAndNotify())
                        a.Name = old;
                }
                finally
                {
                    _busy = false;
                    SyncAccountButtons();
                }
            }
        }

        private void OnToggle()
        {
            Account a = SelectedAccount();
            if (a == null || _busy) return;
            if (a.Enabled)
            {
                string msg = "停用后，这个账号将不能再连上。";
                if (string.Equals(a.Id, AppConstants.DefaultUuid, StringComparison.OrdinalIgnoreCase))
                    msg = "这是默认账号。停用后，已经发出去的原链接将无法再连接。确定停用吗？";
                if (MessageBox.Show(this, msg, AppConstants.WindowTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                    return;
                a.Enabled = false;
            }
            else
            {
                a.Enabled = true;
            }
            _busy = true;
            try
            {
                if (!ApplyAndNotify())
                    a.Enabled = !a.Enabled;
            }
            finally
            {
                _busy = false;
                SyncAccountButtons();
                SyncRouteButtons();
            }
        }

        private void OnDelete()
        {
            Account a = SelectedAccount();
            if (a == null || _busy) return;
            if (string.Equals(a.Id, AppConstants.DefaultUuid, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "默认账号不能删除，以免已经发出去的链接失效。如需暂时不用，可以点「停用」。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this, "确定删除账号「" + a.Name + "」吗？删除后该链接将不能再连上。", AppConstants.WindowTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
            int idx = _accounts.IndexOf(a);
            _accounts.Remove(a);
            _busy = true;
            try
            {
                if (!ApplyAndNotify())
                {
                    if (idx < 0) idx = _accounts.Count;
                    _accounts.Insert(idx, a);
                    AccountStore.Save(_accounts);
                    BindAccounts();
                }
            }
            finally
            {
                _busy = false;
                SyncAccountButtons();
                SyncRouteButtons();
            }
        }

        private void OnCopyLink()
        {
            Account a = SelectedAccount();
            if (a == null) return;
            try
            {
                Clipboard.SetText(XrayService.BuildShareLink(a.Id, a.Name));
                ShowFeedback("已复制「" + a.Name + "」的 v2rayN 链接，发给朋友后在 v2rayN 里从剪贴板导入即可。", true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "复制失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }


        private Route SelectedRoute()
        {
            if (_routeList == null || _routeList.SelectedItems.Count == 0)
                return null;
            return _routeList.SelectedItems[0].Tag as Route;
        }

        private void BindRoutes()
        {
            if (_routeList == null) return;
            string keep = null;
            Route sel = SelectedRoute();
            if (sel != null) keep = sel.Id;
            _routeList.BeginUpdate();
            _routeList.Items.Clear();
            for (int i = 0; i < _routes.Count; i++)
            {
                Route r = _routes[i];
                ListViewItem item = new ListViewItem(r.Name);
                item.SubItems.Add(r.Enabled ? "启用" : "停用");
                item.SubItems.Add(r.Port.ToString());
                item.SubItems.Add(r.Group);
                item.Tag = r;
                if (!r.Enabled) item.ForeColor = Color.FromArgb(148, 163, 184);
                _routeList.Items.Add(item);
                if (keep != null && keep == r.Id) item.Selected = true;
            }
            if (_routeList.SelectedItems.Count == 0 && _routeList.Items.Count > 0)
                _routeList.Items[0].Selected = true;
            _routeList.EndUpdate();
            SyncRouteButtons();
        }

        private void SyncRouteButtons()
        {
            Route r = SelectedRoute();
            bool has = r != null && !_busy;
            if (_btnRouteToggle != null)
            {
                _btnRouteToggle.Enabled = has;
                _btnRouteToggle.Text = (r != null && r.Enabled) ? "停用" : "启用";
            }
            if (_btnRouteCopy != null) _btnRouteCopy.Enabled = has;
            if (_btnRouteCopyAll != null) _btnRouteCopyAll.Enabled = !_busy && _accounts.Count > 0;
            if (_btnRouteQr != null) _btnRouteQr.Enabled = has && AccountForLink() != null;
            if (_btnRouteQrAll != null) _btnRouteQrAll.Enabled = !_busy && AccountForLink() != null;
            bool clashOk = !_busy && AccountForLink() != null;
            if (_btnClashCopy != null) _btnClashCopy.Enabled = clashOk;
            if (_btnClashSave != null) _btnClashSave.Enabled = clashOk;
            if (_btnClashSub != null) _btnClashSub.Enabled = clashOk;
            if (_btnClashSubQr != null) _btnClashSubQr.Enabled = clashOk;
        }

        private Account AccountForLink()
        {
            Account a = SelectedAccount();
            if (a != null) return a;
            for (int i = 0; i < _accounts.Count; i++)
            {
                if (string.Equals(_accounts[i].Id, AppConstants.DefaultUuid, StringComparison.OrdinalIgnoreCase))
                    return _accounts[i];
            }
            return _accounts.Count > 0 ? _accounts[0] : null;
        }

        private void OnToggleRoute()
        {
            Route r = SelectedRoute();
            if (r == null || _busy) return;
            r.Enabled = !r.Enabled;
            _busy = true;
            try
            {
                RouteStore.Save(_routes);
                if (!ApplyAndNotify())
                {
                    r.Enabled = !r.Enabled;
                    RouteStore.Save(_routes);
                }
            }
            finally
            {
                _busy = false;
                SyncRouteButtons();
            }
        }

        private void OnCopyRouteLink()
        {
            Route r = SelectedRoute();
            Account a = AccountForLink();
            if (r == null || a == null) return;
            try
            {
                string remark = a.Name + "-" + r.Name;
                Clipboard.SetText(XrayService.BuildShareLink(a.Id, remark, r.Port));
                ShowFeedback("已复制「" + remark + "」的 v2rayN 链接（端口 " + r.Port + "）。朋友在 v2rayN 里从剪贴板导入即可。", true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "复制失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnCopyAllRoutes()
        {
            Account a = AccountForLink();
            if (a == null) return;
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < _routes.Count; i++)
            {
                if (!_routes[i].Enabled) continue;
                sb.AppendLine(XrayService.BuildShareLink(a.Id, a.Name + "-" + _routes[i].Name, _routes[i].Port));
            }
            if (sb.Length == 0)
            {
                MessageBox.Show(this, "当前没有已启用的线路。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                Clipboard.SetText(sb.ToString().Trim());
                ShowFeedback("已复制账号「" + a.Name + "」的全部已启用线路，可在 v2rayN 里一次性从剪贴板导入。", true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "复制失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnShowRouteQr(bool allRoutes)
        {
            Account a = AccountForLink();
            if (a == null)
            {
                MessageBox.Show(this, "请先添加或选择一个账号。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            List<QrShareItem> items = new List<QrShareItem>();
            int start = 0;
            if (allRoutes)
            {
                Route selected = SelectedRoute();
                for (int i = 0; i < _routes.Count; i++)
                {
                    if (!_routes[i].Enabled) continue;
                    if (selected != null && selected.Id == _routes[i].Id)
                        start = items.Count;
                    items.Add(MakeShareItem(a, _routes[i]));
                }
                if (items.Count == 0)
                {
                    MessageBox.Show(this, "当前没有已启用的线路。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
            }
            else
            {
                Route r = SelectedRoute();
                if (r == null)
                {
                    MessageBox.Show(this, "请先选择一条线路。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                items.Add(MakeShareItem(a, r));
            }
            try
            {
                using (QrViewerForm dlg = new QrViewerForm(items, start))
                {
                    dlg.ShowDialog(this);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "生成二维码失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static QrShareItem MakeShareItem(Account a, Route r)
        {
            QrShareItem it = new QrShareItem();
            it.AccountName = a.Name;
            it.RouteName = r.Name;
            it.Link = XrayService.BuildShareLink(a.Id, a.Name + "-" + r.Name, r.Port);
            return it;
        }

        private bool TryBuildClashYaml(out string yaml)
        {
            yaml = null;
            Account a = AccountForLink();
            if (a == null)
            {
                MessageBox.Show(this, "请先添加或选择一个账号。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            try
            {
                yaml = ClashConfig.Build(a, _routes, XrayService.GetLanIPv4());
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
        }

        private string EnsureClashSubUrl()
        {
            Account a = AccountForLink();
            if (a == null)
            {
                MessageBox.Show(this, "请先添加或选择一个账号。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            if (ClashConfig.EnabledRoutes(_routes).Count == 0)
            {
                MessageBox.Show(this, "当前没有已启用的线路。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            string err = ClashSubProcess.EnsureRunning();
            if (err != null)
            {
                MessageBox.Show(this, "无法启动本机订阅服务：\r\n" + err, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            string ip = XrayService.GetLanIPv4();
            ClashSubSettings s = ClashSubStore.LoadOrCreate(ip);
            return ClashSubStore.BuildUrl(ip, s.port, s.secret, a.Id);
        }

        private void OnCopyClashConfig()
        {
            string yaml;
            if (!TryBuildClashYaml(out yaml)) return;
            try
            {
                Clipboard.SetText(yaml.Replace("\n", "\r\n"));
                ShowFeedback("已复制账号「" + AccountForLink().Name + "」的 Clash 配置。朋友在 Clash 里从剪贴板导入新配置即可。", true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "复制失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnSaveClashConfig()
        {
            string yaml;
            if (!TryBuildClashYaml(out yaml)) return;
            Account a = AccountForLink();
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "保存 Clash 配置";
                dlg.Filter = "Clash 配置 (*.yaml)|*.yaml|所有文件 (*.*)|*.*";
                dlg.FileName = ClashConfig.SafeFileName(a.Name);
                dlg.AddExtension = true;
                dlg.OverwritePrompt = true;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(dlg.FileName, yaml.Replace("\n", "\r\n"), new UTF8Encoding(false));
                    ShowFeedback("已保存 Clash 配置：" + dlg.FileName, true);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "保存失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void OnCopyClashSub()
        {
            string url = EnsureClashSubUrl();
            if (string.IsNullOrEmpty(url)) return;
            try
            {
                Clipboard.SetText(url);
                ShowFeedback("已复制账号「" + AccountForLink().Name + "」的 Clash 订阅链接。朋友在同一局域网用「从 URL 导入」即可。", true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "复制失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnShowClashSubQr()
        {
            string url = EnsureClashSubUrl();
            if (string.IsNullOrEmpty(url)) return;
            Account a = AccountForLink();
            QrShareItem it = new QrShareItem();
            it.AccountName = a.Name;
            it.RouteName = "Clash 订阅";
            it.Link = url;
            List<QrShareItem> items = new List<QrShareItem>();
            items.Add(it);
            try
            {
                using (QrViewerForm dlg = new QrViewerForm(items, 0))
                {
                    dlg.ShowDialog(this);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "生成二维码失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnCopyHelp()
        {
            Account a = SelectedAccount();
            if (a == null) return;
            try
            {
                Clipboard.SetText(XrayService.BuildImportHint(a));
                ShowFeedback("已复制导入说明，可连同链接一起发给朋友。", true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "复制失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void RefreshStatus()
        {
            bool xray = XrayService.IsXrayRunning();
            bool listening = XrayService.IsPortListening();
            bool clash = XrayService.IsClashRunning();

            if (xray && listening)
            {
                SetDot(_xrayDot, Color.FromArgb(22, 163, 74));
                _xrayText.Text = "Xray 服务    运行中";
                _xrayText.ForeColor = Color.FromArgb(21, 128, 61);
            }
            else if (xray)
            {
                SetDot(_xrayDot, Color.FromArgb(217, 119, 6));
                _xrayText.Text = "Xray 服务    正在启动…";
                _xrayText.ForeColor = Color.FromArgb(180, 83, 9);
            }
            else
            {
                SetDot(_xrayDot, Color.FromArgb(220, 38, 38));
                _xrayText.Text = "Xray 服务    已停止";
                _xrayText.ForeColor = Color.FromArgb(185, 28, 28);
            }

            if (clash)
            {
                SetDot(_clashDot, Color.FromArgb(22, 163, 74));
                _clashText.Text = "Clash Verge    运行中";
                _clashText.ForeColor = Color.FromArgb(21, 128, 61);
                _clashHint.Visible = false;
            }
            else
            {
                SetDot(_clashDot, Color.FromArgb(217, 119, 6));
                _clashText.Text = "Clash Verge    未运行";
                _clashText.ForeColor = Color.FromArgb(180, 83, 9);
                _clashHint.Visible = true;
            }

            _addressValue.Text = XrayService.GetLanIPv4() + ":" + AppConstants.ListenPort;

            if (!_busy)
            {
                _btnStart.Enabled = !xray;
                _btnStop.Enabled = xray;
                SyncAccountButtons();
                SyncRouteButtons();
            }
            SyncAutostartCheckbox();
            RefreshTraffic();
            RefreshAccess();
        }

        private void RefreshTraffic()
        {
            if (_trafficUsers == null) return;
            try
            {
                TrafficSnapshot snap = TrafficService.Refresh(_accounts, _routes);
                _lastTraffic = snap;
                BindTrafficList(_trafficUsers, snap.Users);
                BindTrafficList(_trafficRoutes, snap.Inbounds);
                _trafficTime.Text = snap.Time.ToString("HH:mm:ss") + (snap.ApiOk ? "  已刷新" : "  离线累计");
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("账号累计合计：" + TrafficStore.FormatBytes(snap.UserTotal) + "    本次：" + TrafficStore.FormatBytes(snap.UserSession));
                sb.AppendLine("线路累计合计：" + TrafficStore.FormatBytes(snap.InboundTotal) + "    本次：" + TrafficStore.FormatBytes(snap.InboundSession));
                sb.AppendLine();
                sb.AppendLine("口径说明：账号合计和线路合计是同一批流量的两种分法，不要再加在一起。");
                sb.AppendLine("线路含「跟随本机规则」和各国出口。");
                if (!string.IsNullOrEmpty(snap.Message))
                    sb.AppendLine(snap.Message);
                _trafficTotal.Text = sb.ToString();
                if (_trafficHint != null && !snap.ApiOk && !string.IsNullOrEmpty(snap.Message))
                    _trafficHint.ForeColor = Color.FromArgb(180, 83, 9);
                else if (_trafficHint != null)
                    _trafficHint.ForeColor = Color.FromArgb(71, 85, 105);
            }
            catch (Exception ex)
            {
                if (_trafficTotal != null)
                    _trafficTotal.Text = "读取流量失败：" + ex.Message;
            }
        }

        private static void BindTrafficList(ListView list, List<TrafficRow> rows)
        {
            list.BeginUpdate();
            list.Items.Clear();
            if (rows != null)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    TrafficRow r = rows[i];
                    ListViewItem item = new ListViewItem(r.Name);
                    item.SubItems.Add(TrafficStore.FormatBytes(r.Up));
                    item.SubItems.Add(TrafficStore.FormatBytes(r.Down));
                    item.SubItems.Add(TrafficStore.FormatBytes(r.Total));
                    item.SubItems.Add(TrafficStore.FormatBytes(r.SessionTotal));
                    list.Items.Add(item);
                }
            }
            list.EndUpdate();
        }

        private void OnClearTraffic()
        {
            DialogResult d = MessageBox.Show(this,
                "将清零界面上显示的累计流量和本次流量。\r\n不会删除账号或线路，也不会停止 Xray。\r\n确定要清零吗？",
                AppConstants.WindowTitle,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (d != DialogResult.Yes) return;
            try
            {
                TrafficService.Clear(_accounts, _routes);
                RefreshTraffic();
                ShowFeedback("已清零累计流量。之后产生的流量会重新累计。", true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "清零失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void RefreshAccess()
        {
            if (_onlineList == null) return;
            try
            {
                AccessService.Ingest(_accounts, _routes);
                List<OnlineRow> online = AccessService.GetOnline(_accounts, _routes);
                _onlineList.BeginUpdate();
                _onlineList.Items.Clear();
                int onlineCount = 0;
                for (int i = 0; i < online.Count; i++)
                {
                    OnlineRow r = online[i];
                    if (r.Online) onlineCount++;
                    ListViewItem item = new ListViewItem(string.IsNullOrEmpty(r.Name) ? "未知" : r.Name);
                    item.SubItems.Add(r.Online ? "在线" : "离线");
                    item.SubItems.Add(string.IsNullOrEmpty(r.SrcIp) ? "-" : r.SrcIp);
                    item.SubItems.Add(string.IsNullOrEmpty(r.Route) ? "-" : r.Route);
                    item.SubItems.Add(r.HasSeen ? AccessService.FormatLastSeen(r.LastSeen) : "尚未出现");
                    if (r.Online)
                    {
                        item.ForeColor = Color.FromArgb(21, 128, 61);
                    }
                    _onlineList.Items.Add(item);
                }
                _onlineList.EndUpdate();
                SyncAccessFilter();
                BindAccessList();
                RefreshCounts();
                if (_accessHint != null)
                    _accessHint.Text = "最近 2 分钟有连接视为在线（当前 " + onlineCount + " 人在线）。只显示域名或 IP，看不到网页内容。";
            }
            catch (Exception ex)
            {
                if (_accessCount != null)
                    _accessCount.Text = "读取失败：" + ex.Message;
            }
        }

        private void SyncAccessFilter()
        {
            if (_accessFilter == null) return;
            string keep = _accessFilter.SelectedIndex > 0 ? Convert.ToString(_accessFilter.SelectedItem) : "全部账号";
            _accessFilter.SelectedIndexChanged -= AccessFilterChanged;
            _accessFilter.Items.Clear();
            _accessFilter.Items.Add("全部账号");
            for (int i = 0; i < _accounts.Count; i++)
                _accessFilter.Items.Add(_accounts[i].Name);
            int sel = 0;
            for (int i = 0; i < _accessFilter.Items.Count; i++)
            {
                if (string.Equals(Convert.ToString(_accessFilter.Items[i]), keep, StringComparison.Ordinal))
                    sel = i;
            }
            _accessFilter.SelectedIndex = sel;
            _accessFilter.SelectedIndexChanged += AccessFilterChanged;
        }

        private void AccessFilterChanged(object sender, EventArgs e)
        {
            BindAccessList();
        }

        private void BindAccessList()
        {
            if (_accessList == null) return;
            string filter = null;
            if (_accessFilter != null && _accessFilter.SelectedIndex > 0)
                filter = Convert.ToString(_accessFilter.SelectedItem);
            List<AccessRecord> recs = AccessService.GetRecords(filter);
            _accessList.BeginUpdate();
            _accessList.Items.Clear();
            int max = recs.Count;
            if (max > 800) max = 800;
            for (int i = 0; i < max; i++)
            {
                AccessRecord r = recs[i];
                string when = r.TimeValue > DateTime.MinValue ? r.TimeValue.ToString("MM-dd HH:mm:ss") : r.time;
                ListViewItem item = new ListViewItem(when);
                item.SubItems.Add(string.IsNullOrEmpty(r.accountName) ? "未知" : r.accountName);
                item.SubItems.Add(string.IsNullOrEmpty(r.route) ? "-" : r.route);
                string dest = r.target ?? "";
                if (r.port > 0) dest = dest + ":" + r.port;
                item.SubItems.Add(dest);
                _accessList.Items.Add(item);
            }
            _accessList.EndUpdate();
            if (_accessCount != null)
            {
                string more = recs.Count > max ? "，列表显示最近 " + max + " 条" : "";
                _accessCount.Text = "共 " + recs.Count + " 条" + more;
            }
        }

        private void OnClearAccess()
        {
            DialogResult d = MessageBox.Show(this,
                "将清空访问记录列表，之后只显示新的访问。\r\n不会删除账号，也不会清零流量累计或请求次数。\r\n确定要清空吗？",
                AppConstants.WindowTitle,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (d != DialogResult.Yes) return;
            try
            {
                AccessService.ClearHistory();
                RefreshAccess();
                ShowFeedback("已清空访问记录。新的访问会继续记录。", true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "清空失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void CountFilterChanged(object sender, EventArgs e)
        {
            BindCountList();
        }

        private void CountColumnClick(object sender, ColumnClickEventArgs e)
        {
            if (_countSortCol == e.Column)
                _countSortDesc = !_countSortDesc;
            else
            {
                _countSortCol = e.Column;
                _countSortDesc = (e.Column == 1);
            }
            BindCountList();
        }

        private void RefreshCounts()
        {
            try
            {
                RequestCountService.Ingest(_accounts, _routes);
                SyncCountFilters();
                BindCountList();
            }
            catch (Exception ex)
            {
                if (_countTotal != null)
                    _countTotal.Text = "读取请求次数失败：" + ex.Message;
            }
        }

        private void SyncCountFilters()
        {
            SyncOneCountFilter(_countAccountFilter, true);
            SyncOneCountFilter(_countRouteFilter, false);
        }

        private void SyncOneCountFilter(ComboBox box, bool accounts)
        {
            if (box == null) return;
            string all = accounts ? "全部账号" : "全部线路";
            string keep = box.SelectedIndex > 0 ? Convert.ToString(box.SelectedItem) : all;
            box.SelectedIndexChanged -= CountFilterChanged;
            box.Items.Clear();
            box.Items.Add(all);
            if (accounts)
            {
                if (_accounts != null)
                {
                    for (int i = 0; i < _accounts.Count; i++)
                        box.Items.Add(_accounts[i].Name);
                }
            }
            else
            {
                box.Items.Add("跟随本机规则");
                if (_routes != null)
                {
                    for (int i = 0; i < _routes.Count; i++)
                        box.Items.Add(_routes[i].Name);
                }
            }
            int sel = 0;
            for (int i = 0; i < box.Items.Count; i++)
            {
                if (string.Equals(Convert.ToString(box.Items[i]), keep, StringComparison.Ordinal))
                {
                    sel = i;
                    break;
                }
            }
            box.SelectedIndex = sel;
            box.SelectedIndexChanged += CountFilterChanged;
        }

        private void BindCountList()
        {
            if (_countList == null) return;
            string acc = null;
            string route = null;
            if (_countAccountFilter != null && _countAccountFilter.SelectedIndex > 0)
                acc = Convert.ToString(_countAccountFilter.SelectedItem);
            if (_countRouteFilter != null && _countRouteFilter.SelectedIndex > 0)
                route = Convert.ToString(_countRouteFilter.SelectedItem);
            RequestCountSnapshot snap = RequestCountService.Query(acc, route);
            if (_countSortCol != 1 || !_countSortDesc)
                SortCountRows(snap.Rows, _countSortCol, _countSortDesc);
            _countList.BeginUpdate();
            _countList.Items.Clear();
            for (int i = 0; i < snap.Rows.Count; i++)
            {
                RequestCountRow r = snap.Rows[i];
                ListViewItem item = new ListViewItem(r.Target ?? "");
                item.SubItems.Add(r.Count.ToString());
                item.SubItems.Add(string.IsNullOrEmpty(r.MainAccount) ? "-" : r.MainAccount);
                item.SubItems.Add(string.IsNullOrEmpty(r.MainRoute) ? "-" : r.MainRoute);
                _countList.Items.Add(item);
            }
            _countList.EndUpdate();
            if (_countTotal != null)
            {
                string more = snap.TargetCount > snap.Rows.Count ? "，列表显示次数最多的 " + snap.Rows.Count + " 个" : "";
                _countTotal.Text = "共 " + snap.TargetCount + " 个目标，合计 " + snap.Total + " 次" + more + "。清空访问记录不会清零；只有「清零次数」才会归零。";
            }
        }

        private static void SortCountRows(List<RequestCountRow> rows, int col, bool desc)
        {
            if (rows == null) return;
            rows.Sort(delegate(RequestCountRow a, RequestCountRow b)
            {
                int c = 0;
                if (col == 1) c = a.Count.CompareTo(b.Count);
                else if (col == 2) c = string.Compare(a.MainAccount ?? "", b.MainAccount ?? "", StringComparison.OrdinalIgnoreCase);
                else if (col == 3) c = string.Compare(a.MainRoute ?? "", b.MainRoute ?? "", StringComparison.OrdinalIgnoreCase);
                else c = string.Compare(a.Target ?? "", b.Target ?? "", StringComparison.OrdinalIgnoreCase);
                if (c == 0) c = b.Count.CompareTo(a.Count);
                return desc ? -c : c;
            });
        }

        private void OnClearCounts()
        {
            DialogResult d = MessageBox.Show(this,
                "将清零所有目标的请求次数累计，此操作不可恢复。\r\n不会清空访问记录，也不会清零流量。\r\n确定要清零吗？",
                AppConstants.WindowTitle,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (d != DialogResult.Yes) return;
            try
            {
                RequestCountService.Clear();
                RefreshCounts();
                ShowFeedback("已清零请求次数。之后的请求会重新累计。", true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "清零失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }


        private void EnsureStatsConfig()
        {
            try
            {
                if (XrayService.IsApiListening())
                    return;
                string cfg = File.Exists(XrayService.ConfigPath) ? File.ReadAllText(XrayService.ConfigPath, Encoding.UTF8) : "";
                bool need = cfg.IndexOf("StatsService", StringComparison.OrdinalIgnoreCase) < 0
                    || cfg.IndexOf(AppConstants.ApiListen + ":" + AppConstants.ApiPort, StringComparison.Ordinal) < 0
                    || cfg.IndexOf("statsUserUplink", StringComparison.Ordinal) < 0
                    || cfg.IndexOf("@xray.local", StringComparison.OrdinalIgnoreCase) < 0
                    || cfg.IndexOf("\"quic\"", StringComparison.Ordinal) < 0
                    || cfg.IndexOf("access.log", StringComparison.OrdinalIgnoreCase) < 0;
                if (!need && !XrayService.IsXrayRunning())
                    return;
                if (!need)
                    return;
                ApplyResult r = XrayService.ApplyAccounts(_accounts);
                if (!r.Ok)
                    ShowFeedback("已尝试开启流量统计：" + r.Message, false);
            }
            catch (Exception ex)
            {
                ShowFeedback("开启流量统计失败：" + ex.Message, false);
            }
        }

        private void OnStart()
        {
            if (_busy) return;
            _busy = true;
            _btnStart.Enabled = false;
            _btnStop.Enabled = false;
            try
            {
                string result = XrayService.Start();
                if (result == "already")
                    MessageBox.Show(this, "Xray 已经在运行，无需重复启动。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                else if (result == "missing-exe" || result == "missing-config")
                    MessageBox.Show(this, "找不到 Xray 程序或配置文件，请检查：\r\n" + XrayService.InstallDir, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                else if (!XrayService.WaitFor(true, 6000))
                    MessageBox.Show(this, "已尝试启动，但未能确认 Xray 正在监听。请稍后再看状态，或查看 error.log。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "启动失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _busy = false;
                RefreshStatus();
            }
        }

        private void OnStop()
        {
            if (_busy) return;
            _busy = true;
            _btnStart.Enabled = false;
            _btnStop.Enabled = false;
            try
            {
                string result = XrayService.Stop();
                if (result == "not-running")
                    MessageBox.Show(this, "Xray 当前没有在运行。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                else if (!XrayService.WaitFor(false, 6000))
                    MessageBox.Show(this, "已发出停止命令，但进程可能还在退出。请稍后再看状态。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "停止失败：" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _busy = false;
                RefreshStatus();
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool selfTest = false;
            bool selfTestQr = false;
            bool selfTestClash = false;
            bool selfTestStats = false;
            bool selfTestAccess = false;
            bool subServer = false;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--self-test", StringComparison.OrdinalIgnoreCase))
                        selfTest = true;
                    if (string.Equals(args[i], "--self-test-qr", StringComparison.OrdinalIgnoreCase))
                        selfTestQr = true;
                    if (string.Equals(args[i], "--self-test-clash", StringComparison.OrdinalIgnoreCase))
                        selfTestClash = true;
                    if (string.Equals(args[i], "--self-test-stats", StringComparison.OrdinalIgnoreCase))
                        selfTestStats = true;
                    if (string.Equals(args[i], "--self-test-access", StringComparison.OrdinalIgnoreCase))
                        selfTestAccess = true;
                    if (string.Equals(args[i], "--sub-server", StringComparison.OrdinalIgnoreCase))
                        subServer = true;
                }
            }

            if (subServer)
            {
                try
                {
                    ClashSubServer.RunStandalone();
                }
                catch (Exception ex)
                {
                    try
                    {
                        File.WriteAllText(Path.Combine(XrayService.InstallDir, "clash-sub.log"), "FATAL " + ex, Encoding.UTF8);
                    }
                    catch
                    {
                    }
                    Environment.ExitCode = 1;
                }
                return;
            }

            if (selfTestAccess)
            {
                string logPath = Path.Combine(XrayService.InstallDir, "manager-self-test-access.log");
                string outDir = Path.Combine(XrayService.InstallDir, "access-selftest");
                try
                {
                    Environment.ExitCode = SelfTest.RunAccess(logPath, outDir);
                }
                catch (Exception ex)
                {
                    File.WriteAllText(logPath, "FATAL " + ex, Encoding.UTF8);
                    Environment.ExitCode = 1;
                }
                return;
            }

            if (selfTestStats)
            {
                string logPath = Path.Combine(XrayService.InstallDir, "manager-self-test-stats.log");
                string outDir = Path.Combine(XrayService.InstallDir, "stats-selftest");
                try
                {
                    Environment.ExitCode = SelfTest.RunStats(logPath, outDir);
                }
                catch (Exception ex)
                {
                    File.WriteAllText(logPath, "FATAL " + ex, Encoding.UTF8);
                    Environment.ExitCode = 1;
                }
                return;
            }

            if (selfTestClash)
            {
                string logPath = Path.Combine(XrayService.InstallDir, "manager-self-test-clash.log");
                string outDir = Path.Combine(XrayService.InstallDir, "clash-selftest");
                try
                {
                    Environment.ExitCode = SelfTest.RunClash(logPath, outDir);
                }
                catch (Exception ex)
                {
                    File.WriteAllText(logPath, "FATAL " + ex, Encoding.UTF8);
                    Environment.ExitCode = 1;
                }
                return;
            }

            if (selfTestQr)
            {
                string logPath = Path.Combine(XrayService.InstallDir, "manager-self-test-qr.log");
                string outDir = Path.Combine(XrayService.InstallDir, "qr-selftest");
                try
                {
                    Environment.ExitCode = SelfTest.RunQr(logPath, outDir);
                }
                catch (Exception ex)
                {
                    File.WriteAllText(logPath, "FATAL " + ex, Encoding.UTF8);
                    Environment.ExitCode = 1;
                }
                return;
            }

            if (selfTest)
            {
                string logPath = Path.Combine(XrayService.InstallDir, "manager-self-test.log");
                try
                {
                    Environment.ExitCode = SelfTest.Run(logPath);
                }
                catch (Exception ex)
                {
                    File.WriteAllText(logPath, "FATAL " + ex, Encoding.UTF8);
                    Environment.ExitCode = 1;
                }
                return;
            }

            bool createdNew = false;
            Mutex mutex = null;
            try
            {
                mutex = new Mutex(true, AppConstants.MutexName, out createdNew);
                if (!createdNew)
                {
                    Native.TryBringExistingToFront();
                    MessageBox.Show("V2Ray 管理窗口已经在运行，不用重复打开。", AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try
                {
                    Application.Run(new MainForm());
                }
                catch (Exception ex)
                {
                    try
                    {
                        File.WriteAllText(Path.Combine(XrayService.InstallDir, "manager-ui-error.log"),
                            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + ex, Encoding.UTF8);
                    }
                    catch
                    {
                    }
                    MessageBox.Show("窗口启动失败：\r\n" + ex.Message, AppConstants.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                if (mutex != null)
                {
                    if (createdNew)
                    {
                        try { mutex.ReleaseMutex(); } catch { }
                    }
                    mutex.Dispose();
                }
            }
        }
    }
}
