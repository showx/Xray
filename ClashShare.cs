using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace XrayManager
{
    internal static class ClashConfig
    {
        public const string GroupName = "线路选择";

        public static List<Route> EnabledRoutes(List<Route> routes)
        {
            List<Route> list = new List<Route>();
            if (routes == null) return list;
            for (int i = 0; i < routes.Count; i++)
            {
                if (routes[i] != null && routes[i].Enabled)
                    list.Add(routes[i]);
            }
            return list;
        }

        public static string Build(Account acc, List<Route> routes, string serverIp)
        {
            if (acc == null) throw new ArgumentException("account");
            if (string.IsNullOrEmpty(serverIp)) serverIp = XrayService.GetLanIPv4();
            List<Route> enabled = EnabledRoutes(routes);
            if (enabled.Count == 0)
                throw new InvalidOperationException("当前没有已启用的线路。");

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# 由 V2Ray 管理 生成，供 Clash Meta / Clash Verge / Clash for Android 导入");
            sb.AppendLine("# 账号：" + acc.Name);
            sb.AppendLine("# 策略组仅含本账号的 VLESS 节点，请在「" + GroupName + "」中切换线路");
            sb.AppendLine("mixed-port: 7890");
            sb.AppendLine("allow-lan: false");
            sb.AppendLine("mode: rule");
            sb.AppendLine("log-level: info");
            sb.AppendLine("ipv6: false");
            sb.AppendLine();
            sb.AppendLine("proxies:");
            for (int i = 0; i < enabled.Count; i++)
            {
                Route r = enabled[i];
                sb.AppendLine("  - name: " + Quote(r.Name));
                sb.AppendLine("    type: vless");
                sb.AppendLine("    server: " + serverIp);
                sb.AppendLine("    port: " + r.Port);
                sb.AppendLine("    uuid: " + acc.Id);
                sb.AppendLine("    encryption: none");
                sb.AppendLine("    tls: false");
                sb.AppendLine("    udp: false");
                sb.AppendLine("    network: tcp");
            }
            sb.AppendLine();
            sb.AppendLine("proxy-groups:");
            sb.AppendLine("  - name: " + Quote(GroupName));
            sb.AppendLine("    type: select");
            sb.AppendLine("    proxies:");
            for (int i = 0; i < enabled.Count; i++)
                sb.AppendLine("      - " + Quote(enabled[i].Name));
            sb.AppendLine();
            sb.AppendLine("rules:");
            sb.AppendLine("  - MATCH," + GroupName);
            return sb.ToString().Replace("\r\n", "\n");
        }

        public static string Quote(string s)
        {
            if (s == null) s = "";
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        public static string SafeFileName(string accountName)
        {
            string raw = "clash-" + (string.IsNullOrEmpty(accountName) ? "account" : accountName);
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
            if (name.Length == 0) name = "clash";
            return name + ".yaml";
        }
    }

    internal class ClashSubSettings
    {
        public int version { get; set; }
        public int port { get; set; }
        public string secret { get; set; }
        public string bind { get; set; }
    }

    internal static class ClashSubStore
    {
        public const int DefaultPort = 18765;
        public const string RunValueName = "XrayClashSub";
        public const string MutexName = @"Local\XrayManager-ClashSub";

        public static string FilePath
        {
            get { return Path.Combine(XrayService.InstallDir, "clash-sub.json"); }
        }

        public static string PidPath
        {
            get { return Path.Combine(XrayService.InstallDir, "clash-sub.pid"); }
        }

        public static string VbsPath
        {
            get { return Path.Combine(XrayService.InstallDir, "start-clash-sub.vbs"); }
        }

        public static ClashSubSettings LoadOrCreate(string bindIp)
        {
            ClashSubSettings s = TryLoad();
            bool changed = false;
            if (s == null)
            {
                s = new ClashSubSettings();
                s.version = 1;
                s.port = DefaultPort;
                s.secret = NewSecret();
                s.bind = bindIp;
                changed = true;
            }
            if (s.port < 1024 || s.port > 65535)
            {
                s.port = DefaultPort;
                changed = true;
            }
            if (string.IsNullOrEmpty(s.secret) || s.secret.Length < 32)
            {
                s.secret = NewSecret();
                changed = true;
            }
            if (!string.IsNullOrEmpty(bindIp) && !string.Equals(s.bind, bindIp, StringComparison.Ordinal))
            {
                s.bind = bindIp;
                changed = true;
            }
            if (changed) Save(s);
            return s;
        }

        public static ClashSubSettings TryLoad()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                string json = File.ReadAllText(FilePath, Encoding.UTF8);
                System.Web.Script.Serialization.JavaScriptSerializer ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                return ser.Deserialize<ClashSubSettings>(json);
            }
            catch
            {
                return null;
            }
        }

        public static void Save(ClashSubSettings s)
        {
            System.Web.Script.Serialization.JavaScriptSerializer ser = new System.Web.Script.Serialization.JavaScriptSerializer();
            string json = ser.Serialize(s);
            File.WriteAllText(FilePath, json, new UTF8Encoding(false));
        }

        public static string NewSecret()
        {
            byte[] buf = new byte[24];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(buf);
            }
            StringBuilder sb = new StringBuilder(buf.Length * 2);
            for (int i = 0; i < buf.Length; i++)
                sb.Append(buf[i].ToString("x2"));
            return sb.ToString();
        }

        public static string BuildUrl(string bindIp, int port, string secret, string accountId)
        {
            return "http://" + bindIp + ":" + port + "/s/" + secret + "/" + accountId + ".yaml";
        }

        public static string PathFor(string secret, string accountId)
        {
            return "/s/" + secret + "/" + accountId + ".yaml";
        }

        public static void EnsureAutostart()
        {
            string exe = Path.Combine(XrayService.InstallDir, "V2RayManager.exe");
            string vbs = VbsPath;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Set sh = CreateObject(\"Wscript.Shell\")");
            sb.AppendLine("sh.Run \"\"\"" + exe + "\"\" --sub-server\", 0, False");
            File.WriteAllText(vbs, sb.ToString(), Encoding.ASCII);
            try
            {
                RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                if (key != null)
                {
                    string value = "wscript.exe \"" + vbs + "\"";
                    key.SetValue(RunValueName, value, RegistryValueKind.String);
                    key.Close();
                }
            }
            catch
            {
            }
        }
    }

    internal static class ClashSubProcess
    {
        public static bool IsRunning()
        {
            int pid = ReadPid();
            if (pid > 0)
            {
                try
                {
                    Process p = Process.GetProcessById(pid);
                    if (p != null && !p.HasExited)
                    {
                        string name = p.ProcessName;
                        p.Dispose();
                        if (string.Equals(name, "V2RayManager", StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
                catch
                {
                }
            }
            ClashSubSettings s = ClashSubStore.TryLoad();
            if (s != null && s.port > 0 && XrayService.IsTcpListening(s.port))
                return true;
            return false;
        }

        public static string EnsureRunning()
        {
            string ip = XrayService.GetLanIPv4();
            ClashSubSettings settings = ClashSubStore.LoadOrCreate(ip);
            if (IsRunning() && XrayService.IsTcpListening(settings.port))
                return null;
            Stop();
            settings = ClashSubStore.LoadOrCreate(ip);
            if (IsPortTaken(settings.port) && !XrayService.IsTcpListening(settings.port))
            {
                // fall through to start; may fail and we retry another port
            }
            if (IsPortTaken(settings.port))
            {
                settings.port = FindFreePort(ip, settings.port);
                ClashSubStore.Save(settings);
            }

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = Path.Combine(XrayService.InstallDir, "V2RayManager.exe");
            if (!File.Exists(psi.FileName))
                psi.FileName = Application.ExecutablePath;
            psi.Arguments = "--sub-server";
            psi.WorkingDirectory = XrayService.InstallDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            Process proc = Process.Start(psi);
            if (proc != null) proc.Dispose();

            DateTime deadline = DateTime.Now.AddSeconds(6);
            while (DateTime.Now < deadline)
            {
                if (XrayService.IsTcpListening(settings.port))
                {
                    ClashSubStore.EnsureAutostart();
                    return null;
                }
                Thread.Sleep(200);
            }
            return "订阅服务启动后未能监听端口 " + settings.port + "。";
        }

        public static void Stop()
        {
            int pid = ReadPid();
            if (pid > 0)
            {
                try
                {
                    Process p = Process.GetProcessById(pid);
                    if (p != null && !p.HasExited)
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                    if (p != null) p.Dispose();
                }
                catch
                {
                }
            }
            try
            {
                if (File.Exists(ClashSubStore.PidPath))
                    File.Delete(ClashSubStore.PidPath);
            }
            catch
            {
            }
        }

        private static int ReadPid()
        {
            try
            {
                if (!File.Exists(ClashSubStore.PidPath)) return 0;
                string t = File.ReadAllText(ClashSubStore.PidPath, Encoding.ASCII).Trim();
                int pid;
                if (int.TryParse(t, out pid)) return pid;
            }
            catch
            {
            }
            return 0;
        }

        private static bool IsPortTaken(int port)
        {
            return XrayService.IsTcpListening(port);
        }

        private static int FindFreePort(string ip, int start)
        {
            int p = start + 1;
            if (p < 1025) p = ClashSubStore.DefaultPort + 1;
            for (int i = 0; i < 30; i++)
            {
                int tryPort = p + i;
                if (tryPort > 65000) tryPort = 20000 + i;
                if (!XrayService.IsTcpListening(tryPort))
                    return tryPort;
            }
            return start;
        }
    }

    internal static class ClashSubServer
    {
        public static void RunStandalone()
        {
            bool createdNew = false;
            Mutex mutex = null;
            TcpListener listener = null;
            try
            {
                try { File.AppendAllText(Path.Combine(XrayService.InstallDir, "clash-sub.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " start\r\n", Encoding.UTF8); } catch { }
                mutex = new Mutex(true, ClashSubStore.MutexName, out createdNew);
                if (!createdNew)
                    return;

                string ip = XrayService.GetLanIPv4();
                ClashSubSettings settings = ClashSubStore.LoadOrCreate(ip);
                IPAddress addr;
                if (!IPAddress.TryParse(settings.bind, out addr))
                    addr = IPAddress.Parse(ip);

                listener = new TcpListener(addr, settings.port);
                listener.Start();
                File.WriteAllText(ClashSubStore.PidPath, Process.GetCurrentProcess().Id.ToString(), Encoding.ASCII);

                while (true)
                {
                    TcpClient client = null;
                    try
                    {
                        client = listener.AcceptTcpClient();
                        TcpClient captured = client;
                        ThreadPool.QueueUserWorkItem(delegate { HandleClient(captured, settings.secret); });
                    }
                    catch (SocketException)
                    {
                        if (client != null) try { client.Close(); } catch { }
                        break;
                    }
                    catch
                    {
                        if (client != null) try { client.Close(); } catch { }
                    }
                }
            }
            finally
            {
                if (listener != null)
                {
                    try { listener.Stop(); } catch { }
                }
                try
                {
                    if (File.Exists(ClashSubStore.PidPath))
                        File.Delete(ClashSubStore.PidPath);
                }
                catch
                {
                }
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

        // In-process one-shot server used by self-test. Returns when stop is set, after serving.
        public static void RunInProcess(string bindIp, int port, string secret, ManualResetEvent ready, ManualResetEvent stop)
        {
            TcpListener listener = new TcpListener(IPAddress.Parse(bindIp), port);
            listener.Start();
            if (ready != null) ready.Set();
            while (stop == null || !stop.WaitOne(0))
            {
                if (listener.Pending())
                {
                    TcpClient client = listener.AcceptTcpClient();
                    HandleClient(client, secret);
                }
                else
                {
                    Thread.Sleep(20);
                }
            }
            listener.Stop();
        }

        private static void HandleClient(TcpClient client, string secret)
        {
            NetworkStream stream = null;
            try
            {
                client.ReceiveTimeout = 4000;
                client.SendTimeout = 4000;
                stream = client.GetStream();
                byte[] buf = new byte[8192];
                int n = 0;
                int got = 0;
                while (got < buf.Length)
                {
                    n = stream.Read(buf, got, buf.Length - got);
                    if (n <= 0) break;
                    got += n;
                    if (IndexOf(buf, got, new byte[] { 13, 10, 13, 10 }) >= 0)
                        break;
                }
                string req = Encoding.ASCII.GetString(buf, 0, got);
                string method = "GET";
                string path = "/";
                ParseRequest(req, out method, out path);

                byte[] body = null;
                string status = "404 Not Found";
                string contentType = "text/plain; charset=utf-8";

                if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
                {
                    status = "405 Method Not Allowed";
                    body = Encoding.UTF8.GetBytes("method not allowed");
                }
                else
                {
                    string uuid;
                    if (TryMatchPath(path, secret, out uuid))
                    {
                        Account acc = FindAccount(uuid);
                        if (acc != null)
                        {
                            try
                            {
                                string yaml = ClashConfig.Build(acc, RouteStore.Load(), XrayService.GetLanIPv4());
                                body = Encoding.UTF8.GetBytes(yaml);
                                status = "200 OK";
                                contentType = "text/yaml; charset=utf-8";
                            }
                            catch (Exception ex)
                            {
                                status = "409 Conflict";
                                body = Encoding.UTF8.GetBytes(ex.Message);
                            }
                        }
                    }
                    else
                    {
                        body = Encoding.UTF8.GetBytes("not found");
                    }
                }

                if (body == null) body = Encoding.UTF8.GetBytes("not found");
                StringBuilder hdr = new StringBuilder();
                hdr.Append("HTTP/1.1 " + status + "\r\n");
                hdr.Append("Content-Type: " + contentType + "\r\n");
                hdr.Append("Content-Length: " + (string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase) ? 0 : body.Length) + "\r\n");
                hdr.Append("Cache-Control: no-store\r\n");
                hdr.Append("Connection: close\r\n");
                if (status.StartsWith("200"))
                    hdr.Append("Content-Disposition: attachment; filename=\"clash.yaml\"\r\n");
                hdr.Append("\r\n");
                byte[] hb = Encoding.ASCII.GetBytes(hdr.ToString());
                stream.Write(hb, 0, hb.Length);
                if (!string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
                    stream.Write(body, 0, body.Length);
                stream.Flush();
            }
            catch
            {
            }
            finally
            {
                try { if (stream != null) stream.Close(); } catch { }
                try { client.Close(); } catch { }
            }
        }

        private static void ParseRequest(string req, out string method, out string path)
        {
            method = "GET";
            path = "/";
            if (string.IsNullOrEmpty(req)) return;
            int lineEnd = req.IndexOf("\r\n");
            string line = lineEnd >= 0 ? req.Substring(0, lineEnd) : req;
            string[] parts = line.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                method = parts[0];
                path = parts[1];
                int q = path.IndexOf('?');
                if (q >= 0) path = path.Substring(0, q);
            }
        }

        private static bool TryMatchPath(string path, string secret, out string uuid)
        {
            uuid = null;
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(secret))
                return false;
            string prefix = "/s/" + secret + "/";
            if (path.Length <= prefix.Length)
                return false;
            if (!StartsWithOrdinal(path, prefix))
                return false;
            string rest = path.Substring(prefix.Length);
            if (rest.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
                rest = rest.Substring(0, rest.Length - 5);
            if (rest.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
                rest = rest.Substring(0, rest.Length - 4);
            if (rest.Length < 8) return false;
            for (int i = 0; i < rest.Length; i++)
            {
                char c = rest[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F') || c == '-';
                if (!ok) return false;
            }
            uuid = rest;
            return true;
        }

        private static bool StartsWithOrdinal(string s, string prefix)
        {
            if (s.Length < prefix.Length) return false;
            return string.Compare(s, 0, prefix, 0, prefix.Length, StringComparison.Ordinal) == 0;
        }

        private static Account FindAccount(string uuid)
        {
            List<Account> list = AccountStore.Load();
            return AccountStore.Find(list, uuid);
        }

        private static int IndexOf(byte[] buf, int len, byte[] needle)
        {
            if (needle.Length == 0 || len < needle.Length) return -1;
            int last = len - needle.Length;
            for (int i = 0; i <= last; i++)
            {
                bool ok = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (buf[i + j] != needle[j]) { ok = false; break; }
                }
                if (ok) return i;
            }
            return -1;
        }
    }
}
